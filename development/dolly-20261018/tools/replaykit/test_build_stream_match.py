"""Portable schema-8 fixtures; no decoder, app or real match export."""
import contextlib
import hashlib
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

import build_stream_match


ROOT = next(p for p in Path(__file__).resolve().parents if (p / 'AGENTS.md').is_file())


class PhaseControllerTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(dir=ROOT / '.local' / 'tmp')
        self.addCleanup(self.temp.cleanup)
        self.base = Path(self.temp.name)
        self.export = self.base / 'export'
        self.export.mkdir()
        self.vrf = self.base / 'source.vrf'
        self.vrf.write_bytes(b'independent fixture source')
        self.envelope = self.base / 'envelope.ndjson'
        self.envelope.write_text(json.dumps({'time_ms': 0, 'group': 'roundStarted', 'observed_uint32_words': [0]}) + '\n')

    def build(self, controllers=(99,), omit_phase=None, identity_case=None, phase_case=None, lifecycle_case=None, death_case=None):
        events, movement = [], []
        for i in range(10):
            guid, state = 1000 + i, 2000 + i
            path = '/Game/Characters/Agent{0}/Agent{0}_PC.Agent{0}_PC_C'.format(i)
            pawn_payload = {'PlayerState': state, 'Controller': 3000 + i}
            state_payload = {'SpawnedCharacter': guid, 'PossessedCharacter': guid}
            if i == 0 and identity_case in ('missing_forward', 'possessed_only', 'component_possession_only'):
                pawn_payload.pop('PlayerState')
            if identity_case == 'conflicting_forward_reverse' and i in (0, 1):
                state_payload['SpawnedCharacter'] = 1001 - i
            if identity_case == 'two_states_one_pawn' and i == 1:
                state_payload['SpawnedCharacter'] = 1000
            if identity_case == 'possessed_only' and i == 0:
                state_payload.pop('SpawnedCharacter')
            if identity_case == 'component_possession_only' and i == 0:
                state_payload.pop('PossessedCharacter')
            events.extend([
                {'type': 'actor_spawned', 'time_ms': 0, 'actor_net_guid': guid,
                 'replication_class_path': path, 'location': {'x': 0, 'y': 0, 'z': 100}},
                {'type': 'export_group_received', 'time_ms': 0, 'actor_net_guid': guid,
                 'object_net_guid': guid, 'export_group_path': path,
                 'payload': pawn_payload},
                {'type': 'export_group_received', 'time_ms': 0, 'actor_net_guid': state,
                 'object_net_guid': state, 'export_group_path': '/Script/ShooterGame.AresPlayerState',
                 'payload': state_payload},
            ])
            if i == 0 and identity_case == 'missing_pc_export':
                events.pop(-2)  # Source spawn/state remain; no decoded PC group exists.
            if i == 0 and identity_case == 'component_possession_only':
                events.append({'type':'export_group_received','time_ms':0,'actor_net_guid':state,
                    'object_net_guid':state+500,'export_group_path':'/Script/ShooterGame.ProxyComponent',
                    'payload':{'PossessedCharacter':guid}})
            for tick, time_ms in ((1, 100), (2, 200)):
                movement.append({'shooter_character_net_guid': guid, 'time_ms': time_ms,
                                 'position': {'x': i, 'y': tick, 'z': 100}, 'timestamp': tick,
                                 'yaw': 0, 'pitch': 0, 'raw_yaw': 0, 'raw_pitch': 0})
        if lifecycle_case:
            events.append({'type':'actor_closed','time_ms':200,'actor_net_guid':1000,'channel':77,
                'reason':'dormancy' if lifecycle_case=='dormancy' else 'destroyed'})
            if lifecycle_case!='uncorroborated':
                events.append({'type':'export_group_received','time_ms':250,'actor_net_guid':2000,'object_net_guid':2000,
                    'export_group_path':'/Script/ShooterGame.AresPlayerState','payload':{'SpawnedCharacter':0,'PossessedCharacter':0}})
            if lifecycle_case=='reopened':
                events.append({'type':'actor_spawned','time_ms':300,'actor_net_guid':1000,
                    'replication_class_path':'/Game/Characters/Agent0/Agent0_PC.Agent0_PC_C','location':{'x':0,'y':0,'z':100}})
            if lifecycle_case=='movement_after_close':
                movement.append({'shooter_character_net_guid':1000,'time_ms':300,'position':{'x':0,'y':3,'z':100},
                    'timestamp':3,'yaw':0,'pitch':0,'raw_yaw':0,'raw_pitch':0})
        sequence=((1,3),) if phase_case=='final_buy' else ((1,3),(50,4)) if phase_case=='final_combat' else ((1,3),(50,4),(500,3),(550,4),(900,5)) if phase_case=='missing_mid_end' else ((1,3),(50,4),(900,5))
        if phase_case=='missing_mid_end':
            self.envelope.write_text(''.join(json.dumps({'time_ms':t,'group':'roundStarted','observed_uint32_words':[i]})+'\n' for i,t in enumerate((0,500))))
        for controller in controllers:
            for time_ms, phase in sequence:
                if phase != omit_phase:
                    events.append({'type': 'rpc_received', 'time_ms': time_ms,
                                   'actor_net_guid': controller, 'function_name': 'ClientGamePhaseBegin',
                                   'payload': {'NewPhase': phase}})
        if death_case:
            with self.envelope.open('a') as stream:
                stream.write(json.dumps(dict(time_ms=92,group='characterDeath',observed_uint32_words=[1000,1001],source_chunk_offset=999))+'\n')
            events.append(dict(type='rpc_received',time_ms=100,packet_id=55,actor_net_guid=1001,function_name='MulticastNotifyDamage_Point',
                payload=dict(DamageKilledTarget=True,KillCreditPlayerState=2000,DamagerPlayerState=2000,
                    RegionalDamage='regional_damage__headshot',DamagedBone='Head',EquippableUsed={'NetGuid':0})))
            if death_case=='rpc':
                events.append(dict(type='rpc_received',time_ms=101,packet_id=56,actor_net_guid=1000,function_name='MulticastNotifyKilledEnemy',
                    payload=dict(KillerCharacter=1000,KilledCharacter=1001,MultikillLevel=1)))
        for name, rows in (('events.ndjson', events), ('movement.ndjson', movement)):
            (self.export / name).write_text(''.join(json.dumps(row) + '\n' for row in rows))
        manifest = {'schema_version': 8, 'parse_status': 'completed', 'total_diagnostic_count': 0,
                    'source_sha256': hashlib.sha256(self.vrf.read_bytes()).hexdigest(),
                    'duration_ms': 1000, 'replay_build': 'fixture', 'parser_version': 'fixture',
                    'counts': {'events': len(events), 'movement': len(movement)}}
        (self.export / 'manifest.json').write_text(json.dumps(manifest))
        out = self.base / 'match'
        args = ['build_stream_match.py', '--export', str(self.export), '--vrf', str(self.vrf),
                '--envelope-events', str(self.envelope), '--out', str(out)]
        with patch.object(sys, 'argv', args), contextlib.redirect_stdout(io.StringIO()):
            build_stream_match.main()
        return json.loads((out / 'match-data.json').read_text())

    def test_source_identifies_phase_controller_without_fixed_actor_guid(self):
        try:
            match = self.build(controllers=(99,))
        except ValueError as error:
            self.fail('source-derived controller 99 must build: ' + str(error))
        self.assertEqual(match['phase_controller_actor_guid'], 99)
        self.assertEqual(match['counts']['players'], 10)
        self.assertEqual(match['counts']['track_samples'], 20)
        self.assertEqual(match['rounds'][0]['start_ms'], 1)
        self.assertEqual(match['rounds'][0]['combat_start_ms'], 50)
        self.assertEqual(match['rounds'][0]['end_phase_ms'], 900)

    def test_two_complete_controllers_are_unsupported_instead_of_guessing(self):
        with self.assertRaisesRegex(ValueError, 'unsupported replay layout: ambiguous phase controller'):
            self.build(controllers=(99, 100))
        self.assertFalse((self.base / 'match' / 'manifest.json').exists())

    def test_missing_phase_stream_is_explicitly_unsupported(self):
        with self.assertRaisesRegex(ValueError, 'unsupported replay layout: no complete phase controller'):
            self.build(controllers=())

    def test_incomplete_round_is_explicitly_unsupported(self):
        with self.assertRaisesRegex(ValueError, 'unsupported replay layout: no complete phase controller'):
            self.build(controllers=(99,), omit_phase=4)

    def test_primary_without_forward_player_state_uses_unique_explicit_spawned_character(self):
        try:
            match = self.build(identity_case='missing_forward')
        except ValueError as error:
            self.fail('unique source SpawnedCharacter must join the primary pawn: ' + str(error))
        self.assertEqual(len(match['players']), 10)
        self.assertEqual(match['players'][0]['character_guid'], 1000)
        self.assertEqual(match['players'][0]['player_state_guid'], 2000)
        self.assertEqual(match['counts']['track_samples'], 20)

    def test_forward_and_reverse_primary_identity_conflict_is_rejected(self):
        with self.assertRaises(ValueError):
            self.build(identity_case='conflicting_forward_reverse')
        self.assertFalse((self.base / 'match' / 'manifest.json').exists())

    def test_primary_without_pc_export_uses_spawn_class_and_unique_explicit_state(self):
        try:
            match = self.build(identity_case='missing_pc_export')
        except ValueError as error:
            self.fail('spawn class plus unique source SpawnedCharacter must join without PC export: ' + str(error))
        self.assertEqual(len(match['players']), 10)
        self.assertEqual(match['players'][0]['character_guid'], 1000)
        self.assertEqual(match['players'][0]['player_state_guid'], 2000)
        self.assertIsNone(match['players'][0]['controller_guid'])

    def test_two_player_states_cannot_claim_the_same_spawned_primary(self):
        with self.assertRaises(ValueError):
            self.build(identity_case='two_states_one_pawn')
        self.assertFalse((self.base / 'match' / 'manifest.json').exists())

    def test_possession_without_spawned_character_cannot_create_primary_identity(self):
        with self.assertRaises(ValueError):
            self.build(identity_case='possessed_only')
        self.assertFalse((self.base / 'match' / 'manifest.json').exists())

    def test_component_possession_cannot_corrobate_a_direct_state_join(self):
        with self.assertRaises(ValueError):
            self.build(identity_case='component_possession_only')

    def test_final_buy_round_is_right_censored_without_fabricated_phases(self):
        match=self.build(phase_case='final_buy')
        self.assertIsNone(match['rounds'][0]['combat_start_ms'])
        self.assertIsNone(match['rounds'][0]['end_phase_ms'])
        self.assertEqual(match['rounds'][0]['phase_completeness'],'right_censored_at_source_eof')
        self.assertEqual(match['rounds'][0]['end_ms'],1000)
        self.assertEqual(match['kills'],[])

    def test_final_combat_round_is_right_censored_without_invented_end(self):
        match=self.build(phase_case='final_combat')
        self.assertEqual(match['rounds'][0]['combat_start_ms'],50)
        self.assertIsNone(match['rounds'][0]['end_phase_ms'])

    def test_missing_phase_before_later_round_remains_unsupported(self):
        with self.assertRaises(ValueError):self.build(phase_case='missing_mid_end')

    def test_terminal_destroyed_caps_availability_without_adding_death(self):
        match=self.build(lifecycle_case='terminal')
        player=match['players'][0]
        self.assertEqual(player['actor_lifecycle']['destroyed_ms'],200)
        self.assertEqual(player['actor_lifecycle']['available_until_ms'],199)
        self.assertTrue(all(kind==0 or end<200 for start,end,kind in player['pov_bands']))
        self.assertEqual(player['track_samples'],2)
        self.assertEqual(player['deaths'],0)
        self.assertEqual(match['kills'],[])

    def test_primary_close_without_direct_clear_is_unsupported(self):
        with self.assertRaises(ValueError):self.build(lifecycle_case='uncorroborated')

    def test_dormant_primary_close_is_not_treated_as_destroyed(self):
        with self.assertRaises(ValueError):self.build(lifecycle_case='dormancy')

    def test_primary_reopen_remains_unsupported(self):
        with self.assertRaises(ValueError):self.build(lifecycle_case='reopened')

    def test_recorded_movement_after_destroyed_close_is_unsupported(self):
        with self.assertRaises(ValueError):self.build(lifecycle_case='movement_after_close')

    def test_missing_kill_rpc_uses_unique_source_fatal_time_and_native_headshot(self):
        match=self.build(death_case='fallback')
        self.assertEqual(len(match['kills']),1)
        kill=match['kills'][0]
        self.assertEqual(kill['time_ms'],100)
        self.assertEqual(kill['vrf_character_death_ms'],92)
        self.assertTrue(kill['headshot'])
        self.assertEqual(kill['bone'],'Head')
        self.assertIsNone(kill['multikill_level'])
        self.assertIsNone(kill['evidence']['rpc'])
        self.assertEqual(kill['evidence']['fatal_damage']['packet_id'],55)


if __name__ == '__main__':
    unittest.main()
