#!/usr/bin/env python3
"""Score unprompted work in a fresh, isolated headless round. Never contacts Jev."""
import argparse
import json
from contextlib import contextmanager
from pathlib import Path
import time

import native_simulator as sim
from throw_audit import ActionClient, ControlError, carrier_items, fields, snapshot, write


def server_score(frame):
    if frame.get('role') != 'host':
        raise RuntimeError('Expected the server host snapshot')
    for obj in frame['objects']:
        for component in obj.get('components', []):
            for adapter in component.get('adapters', {}).values():
                monitor = adapter.get('fields', {}).get('m_teamMonitor') or {}
                score = monitor.get('fields', {}).get('ServerTeamMonitor.m_score')
                if monitor.get('type') == 'ServerTeamMonitor' and score:
                    return {k.rsplit('.', 1)[-1]: v for k, v in score['fields'].items()}
    raise RuntimeError('No authoritative team score in snapshot')


def validate(team):
    if not team or team['error'] or team['stopped']:
        raise AssertionError(f'Autonomy unavailable: {team and team["error"]}')
    expected = {'auto': [1, 2], 'auto-assist': [2]}.get(team['mode'])
    if sorted(a['player'] for a in team['agents']) != expected:
        raise AssertionError('Wrong controlled players')
    jobs, resources = set(), set()
    for agent in team['agents']:
        job = agent['job']
        if job is not None:
            if job in jobs:
                raise AssertionError(f'Duplicate job: {job}')
            jobs.add(job)
        details = (agent['action'] or {}).get('details') or {}
        if details.get('observationError'):
            raise AssertionError(details['observationError'])
        assembly = details.get('assembly') or {}
        own = {agent['heldId'], agent['targetId'], assembly.get('baseInstanceId')}
        own.update(agent['reservations'])
        own.update(stage['vesselInstanceId'] for stage in assembly.get('stages', []))
        own.discard(None)
        if own & resources:
            raise AssertionError(f'Duplicate resource reservation: {own & resources}')
        resources.update(own)


def used_handoff(team, handoff):
    """Require a verified work result on the same board as the human portion."""
    for agent in team['agents']:
        details = (agent['action'] or {}).get('details') or {}
        pending = False
        for step in (details.get('assembly') or {}).get('decisions', []):
            if step['destinationInstanceId'] != handoff['boardInstanceId']:
                continue
            if step['reason'] == 'prepare_component':
                pending = step['sourceInstanceId'] == handoff['itemInstanceId']
            elif pending and step['reason'] == 'preparation_verified':
                return True
    return False


def cooking_states(frame):
    """Index native cooking progress and contents by vessel, including empty pots."""
    for obj in frame['objects']:
        handler = fields(obj, 'ServerCookingHandler').get('m_ServerData') or {}
        state = handler.get('fields') or {}
        container = fields(obj, 'ServerIngredientContainer')
        if state and 'm_contents' in container:
            yield (obj['unityInstanceId'], state['CookingStateMessage.m_cookingState'],
                   state['CookingStateMessage.m_cookingProgress'], bool(container['m_contents']))


def on_fire(frame):
    return any(fields(obj, 'ServerFlammable').get('m_onFire') for obj in frame['objects'])


def active_batch(frame, team):
    """Spoil only food currently cooking for a job, never an idle or held utensil."""
    owned = set()
    for agent in team['agents']:
        details = (agent['action'] or {}).get('details') or {}
        for stage in (details.get('assembly') or {}).get('stages', []):
            if stage['operation'] == 'cook' and stage['vesselInstanceId'] in agent['reservations']:
                owned.add(stage['vesselInstanceId'])
    owned.difference_update(agent['heldId'] for agent in team['agents'])
    return next((item for item, state, progress, loaded in cooking_states(frame)
                 if item in owned and loaded and state == 'Progressing' and progress > 0), None)


@contextmanager
def stop_on_error(client):
    try:
        yield
    except BaseException:
        client.stop()
        raise


def audit(args):
    if args.deliveries < 1 or args.timeout <= 0:
        raise ValueError('Require positive deliveries and timeout')
    if args.partner_handoff and (not args.partner_ingredient or args.deliveries < 2):
        raise ValueError('A handoff requires --partner-ingredient and at least two deliveries')
    runtime = args.runtime.resolve()
    port = sim.control_port(runtime)
    if runtime == sim.DEFAULT_RUNTIME.resolve() or port == 24703:
        raise RuntimeError('Use an isolated simulator with a separate port range')
    process = json.loads((runtime / 'process.json').read_text())
    initial = sim.read_status(runtime)
    if not initial.get('running') or initial.get('graphicsDevice') != 'Null':
        raise RuntimeError('Expected a running headless native simulator')
    with ActionClient(port, timeout=10) as client:
        if client.hello['sessionId'] != initial['sessionId'] or not client.status().get('autonomy'):
            raise RuntimeError('Expected an autonomous simulator on this control port')
        if client.hello.get('voicePort') is not None:
            raise AssertionError('Automatic modes should not activate the voice listener')
        args.output.mkdir(parents=True, exist_ok=False)
        fixture = handoff = None
        if args.partner_ingredient:
            if client.status()['autonomy']['mode'] != 'auto-assist':
                raise RuntimeError('A human checkpoint requires --auto-assist')
            sim.command(runtime, 'input-focus off')
        try:
            sim.command(runtime, 'load ' + args.level if args.level else 'reset')
            ready = sim.wait_ready(runtime, initial['generation'] + 1)
            if args.partner_ingredient:
                catalog = client.available_actions()
                human = next(p['objectInstanceId'] for p in catalog['players'] if p['playerId'] == 1)
                supply = next(d['objectInstanceId'] for d in catalog['targets'] if d.get('foodName') == args.partner_ingredient)
                sim.command(runtime, f'task-fixture ingredient {supply} {human}')
                fixture = json.loads((runtime / 'task-fixture.json').read_text())
                write(args.output / 'partner.json', fixture)
        finally:
            if args.partner_ingredient:
                sim.command(runtime, 'input-focus on')
        if ready['graphicsDevice'] != 'Null' or ready['sessionId'] != initial['sessionId']:
            raise RuntimeError('Expected same headless game after reset')
        started = time.monotonic()
        observations = []
        events = {}
        overlap = paused = credited = False
        reused = ignited = cleared = False
        spoiled = None
        cleaned = False
        next_batch_check = started
        finished_round = False
        round_id = client.status()['roundId']
        if not round_id:
            raise AssertionError('Missing round after simulator reset')
        successful = set()
        last_checked = 0
        baseline = server_score(snapshot(port - 1, ready['sessionId'], args.output / 'start.json'))
        if baseline['TotalSuccessfulDeliveries'] != 0:
            raise AssertionError('Expected a fresh round with no deliveries')
        try:
            client.claim()
        except ControlError as exc:
            if str(exc) != 'autonomous_mode_active':
                raise
        else:
            raise AssertionError('Manual claim took control during autonomous work')
        with stop_on_error(client), (args.output / 'trace.ndjson').open('w') as trace:
            while time.monotonic() - started < args.timeout:
                control = client.status()
                team = control['autonomy']
                if not control['roundId']:
                    finished_round = True
                    write(args.output / 'end-of-round.json', team)
                    if any(a['claimed'] or a['job'] or a['reservations'] for a in team['agents']):
                        raise AssertionError('An autonomous seat retained control, a job or a reservation after the round')
                    break
                if control['roundId'] != round_id:
                    raise AssertionError('Round changed during the audit')
                new_events = [e for e in team['events'] if e['sequence'] not in events]
                sample = dict(team, elapsedSeconds=time.monotonic()-started, events=new_events)
                trace.write(json.dumps(sample, separators=(',', ':')) + '\n')
                trace.flush()
                validate(team)
                if fixture:
                    observed = any(row['instanceId'] == fixture['itemInstanceId'] for row in team['partners'])
                    credited |= observed
                    if handoff and not observed:
                        reused |= used_handoff(team, handoff)
                running = [chef for chef in team['agents'] if (chef['action'] or {}).get('state') == 'running']
                if len(running) == len(team['agents']):
                    overlap = True
                    if args.pause and not paused:
                        sim.command(runtime, 'pause on')
                        try:
                            time.sleep(.4)
                            held = client.status()['autonomy']
                            if not all(agent['suspended'] and agent['claimed'] for agent in held['agents']):
                                raise AssertionError('Lost work while paused')
                            paused = True
                        finally:
                            sim.command(runtime, 'pause off')
                    if args.fire and not ignited:
                        cooker = next(t for t in client.available_actions()['targets'] if t['kind'] == 'cooking_station')
                        sim.command(runtime, f"task-fixture ignite {cooker['objectInstanceId']}")
                        ignited = True
                    if args.spoil and spoiled is None and time.monotonic() >= next_batch_check:
                        before = snapshot(port - 1, ready['sessionId'], args.output / 'before-spoil.json')
                        spoiled = active_batch(before, team)
                        if spoiled is not None:
                            sim.command(runtime, f'task-fixture burnt {spoiled}')
                            after = snapshot(port - 1, ready['sessionId'], args.output / 'spoiled.json')
                            if not any(item == spoiled and state == 'Ruined' and loaded
                                       for item, state, _, loaded in cooking_states(after)):
                                raise AssertionError('Native cooking state did not confirm the spoiled batch')
                            if on_fire(after):
                                ignited, cleared = True, False
                        next_batch_check = time.monotonic() + 1
                for event in new_events:
                    events[event['sequence']] = event
                    if event['outcome'] == 'succeeded':
                        successful.add(event['player'])
                        if ignited and event['action'] == 'put_out_fire':
                            after = snapshot(port - 1, ready['sessionId'], args.output / 'after-fire.json')
                            cleared = not on_fire(after)
                        if spoiled is not None and not cleaned and event['action'] == 'toss_burnt_food':
                            after = snapshot(port - 1, ready['sessionId'], args.output / 'after-cleanup.json')
                            cleaned = any(item == spoiled and state != 'Ruined' and not loaded
                                          for item, state, _, loaded in cooking_states(after))
                    print(f"{time.monotonic()-started:5.1f} P{event['player']} {event['job']} {event['outcome']} {event['reason']}", flush=True)
                deliveries = sum(e['outcome'] == 'succeeded' and e['action'] == 'deliver_completed_dishes' for e in events.values())
                if deliveries > last_checked:
                    frame = snapshot(port - 1, ready['sessionId'], args.output / 'latest.json')
                    score = server_score(frame)
                    if ignited:
                        cleared = not on_fire(frame)
                    observations.append(score)
                    last_checked = deliveries
                    if fixture and not handoff:
                        held = carrier_items(frame, 'Player 1')
                        if not any(o['unityInstanceId'] == fixture['itemInstanceId'] for o in held):
                            raise AssertionError('Player 1 lost the supplied ingredient')
                        if args.partner_handoff and credited:
                            sim.command(runtime, f"task-fixture handoff {human} {fixture['itemInstanceId']}")
                            handoff = json.loads((runtime / 'task-fixture.json').read_text())
                            write(args.output / 'handoff.json', handoff)
                    if (not args.full_round and score['TotalSuccessfulDeliveries'] >= args.deliveries and len(successful) == len(team['agents'])
                            and (not args.partner_handoff or reused) and (not (args.fire or ignited) or cleared)
                            and (not args.spoil or cleaned)):
                        break
                time.sleep(.25)
        client.stop()
        time.sleep(.5)
        state = client.status()['autonomy']
        stopped = state['stopped'] and all(not a['claimed'] and a['job'] is None for a in state['agents'])
        served = observations[-1]['TotalSuccessfulDeliveries'] if observations else 0
        passed = (served >= args.deliveries and overlap and stopped and (paused or not args.pause)
                  and (finished_round or not args.full_round)
                  and (not fixture or credited) and (not args.partner_handoff or reused)
                  and (not (args.fire or ignited) or cleared) and (not args.spoil or cleaned)
                  and len(successful) == len(state['agents']))
        report = dict(passed=passed, scene=ready['scene'], mode=state['mode'], seconds=time.monotonic()-started,
                      bridgeSha256=process['bridgeSha256'], session=ready['sessionId'], deliveries=served,
                      overlap=overlap, successfulPlayers=sorted(successful), paused=paused, stopped=stopped, finishedRound=finished_round,
                      partnerCredited=credited, handoffUsed=reused, fireCleared=cleared,
                      spoiledVessel=spoiled, spoiledBatchCleared=cleaned,
                      scores=observations, events=list(events.values()))
        write(args.output / 'report.json', report)
        print(json.dumps({k: v for k, v in report.items() if k not in ('events', 'scores')}))
        return passed


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--runtime', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--level')
    parser.add_argument('--partner-ingredient', help='Give human P1 one raw portion in an auto-assist trial')
    parser.add_argument('--partner-handoff', action='store_true', help='Let P1 leave that portion on a board after one delivery')
    parser.add_argument('--fire', action='store_true', help='Ignite one cooker during work and verify the kitchen is clear')
    parser.add_argument('--spoil', action='store_true', help='Ruin a cooking batch and verify disposal in the same vessel')
    parser.add_argument('--pause', action='store_true')
    parser.add_argument('--full-round', action='store_true',
                        help='Continue beyond the delivery target and require natural release at round end')
    parser.add_argument('--timeout', type=float, default=140)
    parser.add_argument('--deliveries', type=int, default=3)
    raise SystemExit(0 if audit(parser.parse_args()) else 1)
