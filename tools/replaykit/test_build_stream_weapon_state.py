"""CPU-only contract tests; all temporary files stay inside the active repository."""
import gzip
import hashlib
import contextlib
import io
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

import build_stream_weapon_state
import test_build_stream_match as fixtures


ROOT = Path(__file__).resolve().parents[2]
HELPER = Path(__file__).with_name('build_stream_weapon_state.py')
SHA = 'b' * 64


class StreamWeaponStateTests(unittest.TestCase):
    def test_installed_builder_can_write_to_a_separate_workspace(self):
        fixture = fixtures.PhaseControllerTests()
        fixture.setUp()
        self.addCleanup(fixture.doCleanups)
        fixture.build(schema=9)
        workspace = fixture.base.resolve()
        self.assertFalse(HELPER.resolve().is_relative_to(workspace))
        tool_hash = hashlib.sha256(HELPER.read_bytes()).hexdigest()
        match = workspace / 'match' / 'match-data.json'
        out = workspace / 'weapon-state'
        run = subprocess.run([sys.executable, '-B', str(HELPER), '--export', str(fixture.export),
                              '--match', str(match), '--out', str(out), '--repo-root', str(workspace)],
                             capture_output=True, text=True, timeout=30)
        self.assertEqual(run.returncode, 0, run.stdout + run.stderr)
        summary = json.loads((out / 'weapon-state-summary.json').read_text(encoding='utf-8'))
        self.assertEqual(summary['builder']['sha256'], tool_hash)
        self.assertEqual(hashlib.sha256(HELPER.read_bytes()).hexdigest(), tool_hash)
        self.assertFalse(Path(summary['builder']['path']).is_absolute())
        self.assertEqual(Path(summary['builder']['path']).name, HELPER.name)
        self.assertEqual(summary['inputs']['match']['sha256'], hashlib.sha256(match.read_bytes()).hexdigest())
        self.assertEqual((workspace / summary['inputs']['match']['path']).resolve(), match.resolve())
        self.assertEqual(summary['output']['sha256'], hashlib.sha256((out / 'weapon-state-data.json').read_bytes()).hexdigest())

    def test_replacement_inventory_does_not_cross_an_unavailable_generation(self):
        fixture=fixtures.PhaseControllerTests();fixture.setUp();self.addCleanup(fixture.doCleanups)
        fixture.build(lifecycle_case='replacement',schema=9)
        out=fixture.base/'weapon-state'
        with contextlib.redirect_stdout(io.StringIO()):
            build_stream_weapon_state.build(fixture.export,fixture.base/'match'/'match-data.json',out,ROOT)
        product=json.loads((out/'weapon-state-data.json').read_text())
        player=product['players'][0]
        self.assertEqual(player['character_guid'],1000)
        self.assertEqual(player['equipment_intervals'],[
            {'start_ms':110,'end_ms':199,'actor_guid':4000},
            {'start_ms':350,'end_ms':1000,'actor_guid':4000}])
        self.assertEqual([e['character_guid'] for e in player['equipment_observations']],[1000,1010])
        self.assertEqual(product['weapons'][0]['shot_observations'][0]['firing_player_state'],2000)

    def test_native_ammo_and_match_equipment_preserve_gaps_and_unavailable_states(self):
        # Inventing a state, accepting unknown ammo roles, or ignoring an explicit
        # unequip would each break this source-availability contract.
        temporary_root = ROOT / '.local/tmp'
        temporary_root.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix='weapon-state-test-', dir=temporary_root) as temp:
            case = Path(temp)
            export = case / 'export'
            export.mkdir()
            events = [
                {'type': 'actor_spawned', 'time_ms': 1, 'packet_id': 1, 'actor_net_guid': 20,
                 'replication_class_path': '/Game/Equippables/Guns/Test/Test'},
                {'type': 'export_group_received', 'time_ms': 2, 'packet_id': 2, 'actor_net_guid': 100,
                 'export_group_path': '/Script/ShooterGame.AresInventory',
                 'payload': {'CurrentEquippable': 20, 'NewCurrentEquippable': 999}},
                {'type': 'export_group_received', 'time_ms': 2, 'packet_id': 2, 'actor_net_guid': 20,
                 'object_net_guid': 21, 'object_path': 'MagazineAmmo',
                 'export_group_path': '/Script/ShooterGame.AmmoComponent', 'payload': {'AuthResourceAmount': 12}},
                {'type': 'export_group_received', 'time_ms': 3, 'packet_id': 3, 'actor_net_guid': 20,
                 'object_net_guid': 22, 'object_path': 'UnprovenRole',
                 'export_group_path': '/Script/ShooterGame.AmmoComponent', 'payload': {'AuthResourceAmount': 99}},
                {'type': 'valorant_shot_received', 'time_ms': 4, 'packet_id': 4,
                 'actor_net_guid': 2, 'object_net_guid': 24,
                 'shot': {'effect_id': 8, 'ammo_remaining': 11, 'firing_state': 99,
                          'firing_player_state': 42, 'equippable': {'net_guid': 20, 'class_path': '/Game/Equippables/Guns/Test/Test.Test_C'}}},
                {'type': 'export_group_received', 'time_ms': 10, 'packet_id': 4, 'actor_net_guid': 100,
                 'export_group_path': '/Script/ShooterGame.AresInventory', 'payload': {'NewCurrentEquippable': 0}},
                {'type': 'export_group_received', 'time_ms': 20, 'packet_id': 4, 'actor_net_guid': 100,
                 'export_group_path': '/Script/ShooterGame.AresInventory', 'payload': {'NewCurrentEquippable': 999}},
                *[{'type': 'export_group_received', 'time_ms': time, 'packet_id': 4, 'actor_net_guid': 20, 'object_net_guid': 25,
                   'object_path': 'ZoomMultiplier', 'export_group_path': '/Script/ShooterGame.ZoomMultiplierComponent', 'payload': change}
                  for time, change in ((3, {'SourceZoomLevel': -1, 'TargetFov': 103, 'TargetZoomLevel': -1}), (4, {}),
                      (12, {'TargetFov': 40.5, 'TargetZoomLevel': 0, 'TotalTransitionTimeDuration': 0.1, 'TransitionState': 0}),
                      (15, {'TransitionState': 1}), (30, {'SourceZoomLevel': 0, 'TargetFov': 103, 'TargetZoomLevel': -1,
                      'TotalTransitionTimeDuration': 0, 'TransitionState': 1}), (45, {'TargetFov': 50}))],
                # Odd rows: each costs only itself.
                {'type': 'actor_spawned', 'time_ms': 30, 'packet_id': 4, 'actor_net_guid': 20, 'replication_class_path': '/Game/Other'},
                {'type': 'actor_spawned', 'time_ms': 999, 'packet_id': 4, 'actor_net_guid': 30, 'replication_class_path': '/Game/Equippables/Late'},
                *[{'type': 'export_group_received', 'time_ms': time, 'packet_id': 5, 'actor_net_guid': 20, 'object_net_guid': 21,
                   'object_path': 'MagazineAmmo', 'export_group_path': '/Script/ShooterGame.AmmoComponent',
                   'payload': {'AuthResourceAmount': value}} for time, value in ((31, 'many'), (45, 3))],
                {'type': 'export_group_received', 'time_ms': 32, 'packet_id': 5, 'actor_net_guid': 100,
                 'export_group_path': '/Script/ShooterGame.AresInventory', 'payload': {'CurrentEquippable': -4}},
                {'type': 'actor_closed', 'time_ms': 40, 'packet_id': 5, 'actor_net_guid': 20, 'reason': 'destroyed'},
            ]
            with gzip.open(export / 'events.ndjson.gz', 'wt', encoding='utf-8', newline='\n') as stream:
                for event in events:
                    stream.write(json.dumps(event, separators=(',', ':')) + '\n')
            (export / 'manifest.json').write_text(json.dumps({
                'schema_version': 8, 'source_sha256': SHA, 'duration_ms': 50,
                'parse_status': 'completed', 'counts': {'events': len(events)}}), encoding='utf-8')
            players = [dict(index=i, character_guid=100+i, equipment=[]) for i in range(10)]
            players[0]['equipment'] = [[2, 20, 'Recorded'], [10, 0, 'None'], [20, 999, 'Unresolved']]
            match = case / 'match-data.json'
            match.write_text(json.dumps(dict(schema='mvm-match-data-1', source_replay_sha256=SHA,
                                            duration_ms=50, players=players)), encoding='utf-8')
            out = case / 'weapon-state'
            run = subprocess.run([sys.executable, '-B', str(HELPER), '--export', str(export),
                                  '--match', str(match), '--out', str(out), '--repo-root', str(ROOT)],
                                 capture_output=True, text=True)
            self.assertEqual(run.returncode, 0, run.stdout + run.stderr)
            product = json.loads((out / 'weapon-state-data.json').read_text(encoding='utf-8'))
            self.assertEqual(product['schema'], 'mvm-recorded-weapon-state-1')
            self.assertEqual(product['players'][0]['equipment_intervals'], [
                {'start_ms': 2, 'end_ms': 9, 'actor_guid': 20},
                {'start_ms': 10, 'end_ms': 19, 'actor_guid': 0},
                {'start_ms': 20, 'end_ms': 50, 'actor_guid': 999}])
            self.assertEqual([w['actor_guid'] for w in product['weapons']], [20])
            weapon = product['weapons'][0]
            self.assertEqual((weapon['spawn_ms'], weapon['close_ms']), (1, 40))
            self.assertEqual([(a['role'], a['value']) for a in weapon['ammo_updates']], [('MagazineAmmo', 12)])
            self.assertEqual(weapon['shot_observations'][0]['ammo_remaining'], 11)
            self.assertEqual([(z['time_ms'], z['transition_start_ms'], *z['fields'].values()) for z in weapon['zoom_updates']], [
                (3, 3, 103, 103, None, None, -1, -1, None, None), (12, 12, 103, 40.5, None, None, -1, 0, 0.1, 0),
                (15, 12, 103, 40.5, None, None, -1, 0, 0.1, 1), (30, 30, 40.5, 103, None, None, 0, -1, 0, 1)])
            for key in ('main_states', 'zoom_states', 'reloads'):
                self.assertEqual(weapon[key], [])
            summary = json.loads((out / 'weapon-state-summary.json').read_text(encoding='utf-8'))
            self.assertEqual(summary['counts']['unknown_ammo_roles'], 1)
            self.assertEqual({key: value for key, value in summary['counts'].items() if key.startswith('dropped_')}, {
                'dropped_repeated_actor_spawns': 1, 'dropped_rows_outside_replay_time': 1, 'dropped_invalid_ammo_rows': 1,
                'dropped_invalid_equipment_rows': 1, 'dropped_ammo_rows_outside_lifetime': 1})
            self.assertEqual(summary['equipment_actor_guids_without_spawn'], [999])
            self.assertEqual(summary['output']['sha256'], hashlib.sha256((out / 'weapon-state-data.json').read_bytes()).hexdigest())


if __name__ == '__main__':
    unittest.main()
