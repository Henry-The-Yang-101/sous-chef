"""Offline mode selection and native score/coordination audit contracts."""
import contextlib
import io
import os
from pathlib import Path
import runpy
import sys
import tempfile
import unittest
from unittest.mock import patch

SCRIPTS = Path(__file__).resolve().parents[1] / 'scripts'
sys.path.insert(0, str(SCRIPTS))
from autonomy_audit import active_batch, server_score, used_handoff, validate


class ModeTests(unittest.TestCase):
    def launch(self, *options):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / 'run_bepinex.sh').touch()
            with patch.dict(os.environ, {'SOUS_CHEF_MODE': 'auto'}), \
                    patch.object(sys, 'argv', ['launch', '--game', str(root / 'Game.app'), *options]), \
                    patch('subprocess.run') as process, patch('os.chdir'), patch('os.execve') as run:
                process.return_value.returncode = 1
                runpy.run_path(str(SCRIPTS / 'launch.py'), run_name='__main__')
                run.assert_called_once()
                _, arguments, env = run.call_args.args
                return env['SOUS_CHEF_MODE'], arguments[2:]

    def test_default_launch_ignores_inherited_mode_and_keeps_game_flags(self):
        self.assertEqual(self.launch('-batchmode', '--au'), ('assistant', ['-batchmode', '--au']))

    def test_explicit_modes_are_consumed_by_launcher(self):
        self.assertEqual(self.launch('--auto', '-nographics'), ('auto', ['-nographics']))
        self.assertEqual(self.launch('--auto-assist'), ('auto-assist', []))
        with contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
            self.launch('--auto', '--auto-assist')


class AutonomyAuditTests(unittest.TestCase):
    @staticmethod
    def actor(player, job, vessel=None):
        return dict(player=player, job=job, heldId=None, targetId=None, reservations=[],
                    action={'details': {'assembly': {'baseInstanceId': vessel, 'stages': [
                        {'vesselInstanceId': vessel}]}}})

    def test_cross_seat_claims_are_unique(self):
        first, second = self.actor(1, 'ticket1', 42), self.actor(2, 'ticket2', 44)
        state = dict(mode='auto', agents=[first, second], error=None, stopped=False)
        validate(state)
        first['reservations'] = [42, 55]
        for field, value in [('heldId', 42), ('targetId', 42), ('job', 'ticket1'), ('reservations', [55])]:
            with self.subTest(field=field), self.assertRaisesRegex(AssertionError, 'Duplicate'):
                validate({**state, 'agents': [first, {**second, field: value}]})
        with self.assertRaisesRegex(AssertionError, 'Duplicate'):
            validate({**state, 'agents': [first, self.actor(2, 'ticket2', 42)]})
        with self.assertRaisesRegex(AssertionError, 'Wrong controlled players'):
            validate({**state, 'mode': 'auto-assist'})
        validate({**state, 'mode': 'auto-assist', 'agents': [second]})

    def test_authoritative_delivery_count_only(self):
        monitor = {'type': 'ClientTeamMonitor', 'fields': {
            'ServerTeamMonitor.m_score': {'fields': {'Stats.TotalSuccessfulDeliveries': 5}}}}
        component = {'adapters': {'flow': {'fields': {'m_teamMonitor': monitor}}}}
        frame = {'role': 'host', 'objects': [{'components': [component]}]}
        with self.assertRaises(RuntimeError):
            server_score(frame)
        monitor['type'] = 'ServerTeamMonitor'
        self.assertEqual(server_score(frame), {'TotalSuccessfulDeliveries': 5})
        with self.assertRaises(RuntimeError):
            server_score({**frame, 'role': 'client'})

    def test_spoiling_requires_an_owned_active_batch(self):
        chef = self.actor(1, 'ticket')
        chef['action']['details']['assembly']['stages'] = [{'operation': 'cook', 'vesselInstanceId': 5}]
        team = {'agents': [chef]}
        state = {'CookingStateMessage.m_cookingState': 'Progressing', 'CookingStateMessage.m_cookingProgress': 1}
        contents = ['food']
        def component(kind, **data):
            return {'type': kind, 'adapters': {kind: {'fields': data}}}
        frame = {'objects': [{'unityInstanceId': 5, 'components': [
            component('ServerCookingHandler', m_ServerData={'fields': state}),
            component('ServerIngredientContainer', m_contents=contents)]}]}
        self.assertIsNone(active_batch(frame, team))
        chef['reservations'] = [5]
        self.assertEqual(active_batch(frame, team), 5)
        chef['heldId'] = 5
        self.assertIsNone(active_batch(frame, team))
        chef['heldId'] = None
        state['CookingStateMessage.m_cookingState'] = 'Completed'
        self.assertIsNone(active_batch(frame, team))
        state['CookingStateMessage.m_cookingState'] = 'Progressing'
        contents.clear()
        self.assertIsNone(active_batch(frame, team))

    def test_handoff_requires_exact_portion_and_verified_successor(self):
        chef = self.actor(2, 'ticket')
        decisions = chef['action']['details']['assembly']['decisions'] = []
        team = {'agents': [chef]}
        handoff = {'itemInstanceId': 1, 'boardInstanceId': 3}
        decisions.append(dict(reason='prepare_component', sourceInstanceId=1, destinationInstanceId=3))
        self.assertFalse(used_handoff(team, handoff))
        decisions.append(dict(reason='preparation_verified', sourceInstanceId=2, destinationInstanceId=4))
        self.assertFalse(used_handoff(team, handoff))
        decisions.append(dict(reason='preparation_verified', sourceInstanceId=2, destinationInstanceId=3))
        self.assertTrue(used_handoff(team, handoff))
        self.assertFalse(used_handoff(team, {**handoff, 'itemInstanceId': 5}))
