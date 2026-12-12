#!/usr/bin/env python3
"""Score unprompted work in a fresh, isolated headless round. Never contacts Jev."""
import argparse
import json
from contextlib import contextmanager
from pathlib import Path
import time

import native_simulator as sim
from throw_audit import ActionClient, ControlError, carrier_items, snapshot, write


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
        own.update(stage['vesselInstanceId'] for stage in assembly.get('stages', []))
        own.discard(None)
        if own & resources:
            raise AssertionError(f'Duplicate resource reservation: {own & resources}')
        resources.update(own)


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
        args.output.mkdir(parents=True, exist_ok=False)
        fixture = None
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
                if not control['roundId']:
                    break
                team = control['autonomy']
                new_events = [e for e in team['events'] if e['sequence'] not in events]
                sample = dict(team, elapsedSeconds=time.monotonic()-started, events=new_events)
                trace.write(json.dumps(sample, separators=(',', ':')) + '\n')
                trace.flush()
                validate(team)
                if fixture:
                    credited |= any(row['instanceId'] == fixture['itemInstanceId'] for row in team['partners'])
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
                for event in new_events:
                    events[event['sequence']] = event
                    if event['outcome'] == 'succeeded':
                        successful.add(event['player'])
                    print(f"{time.monotonic()-started:5.1f} P{event['player']} {event['job']} {event['outcome']} {event['reason']}", flush=True)
                deliveries = sum(e['outcome'] == 'succeeded' and e['action'] == 'deliver_completed_dishes' for e in events.values())
                if deliveries > last_checked:
                    frame = snapshot(port - 1, ready['sessionId'], args.output / 'latest.json')
                    score = server_score(frame)
                    observations.append(score)
                    last_checked = deliveries
                    if fixture:
                        held = carrier_items(frame, 'Player 1')
                        if not any(o['unityInstanceId'] == fixture['itemInstanceId'] for o in held):
                            raise AssertionError('Player 1 lost the supplied ingredient')
                    if score['TotalSuccessfulDeliveries'] >= args.deliveries and len(successful) == len(team['agents']):
                        break
                time.sleep(.25)
        client.stop()
        time.sleep(.5)
        state = client.status()['autonomy']
        stopped = state['stopped'] and all(not a['claimed'] and a['job'] is None for a in state['agents'])
        served = observations[-1]['TotalSuccessfulDeliveries'] if observations else 0
        passed = (served >= args.deliveries and overlap and stopped and (paused or not args.pause)
                  and (not fixture or credited) and len(successful) == len(state['agents']))
        report = dict(passed=passed, scene=ready['scene'], mode=state['mode'], seconds=time.monotonic()-started,
                      bridgeSha256=process['bridgeSha256'], session=ready['sessionId'], deliveries=served,
                      overlap=overlap, successfulPlayers=sorted(successful), paused=paused, stopped=stopped,
                      partnerCredited=credited, scores=observations, events=list(events.values()))
        write(args.output / 'report.json', report)
        print(json.dumps({k: v for k, v in report.items() if k not in ('events', 'scores')}))
        return passed


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--runtime', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--level')
    parser.add_argument('--partner-ingredient', help='Give human P1 one raw portion in an auto-assist trial')
    parser.add_argument('--pause', action='store_true')
    parser.add_argument('--timeout', type=float, default=140)
    parser.add_argument('--deliveries', type=int, default=3)
    raise SystemExit(0 if audit(parser.parse_args()) else 1)
