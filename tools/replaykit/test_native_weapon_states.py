"""Native state contracts using tiny source-shaped schema 9 fixtures."""
import contextlib
import gzip
import io
import json
from pathlib import Path
import tempfile
import unittest

import build_stream_weapon_state as builder
import native_weapon_states


ROOT = Path(__file__).resolve().parents[2]
SHA = 'c' * 64
STATE = '/Script/ShooterGame.EquippableStateMachineComponent'


def state(time, name='IdleState', guid=30, component=21, role='EquippableStateMachine',
          clock=100.5, **changes):
    payload = {'CurrentState': {'net_guid': guid, 'path': name}}
    if clock is not None:
        payload['AuthStartWorldTime'] = clock
    row = dict(type='export_group_received', time_ms=time, packet_id=time,
               actor_net_guid=20, object_net_guid=component, outer_net_guid=20,
               object_path=role, export_group_path=STATE, was_decoded=True,
               is_deleted=False, payload=payload)
    row.update(changes)
    return row


class NativeWeaponStateTests(unittest.TestCase):
    def build(self, rows, schema=9):
        temp = ROOT / '.local/tmp'
        temp.mkdir(parents=True, exist_ok=True)
        self.temporary = tempfile.TemporaryDirectory(prefix='native-states-', dir=temp)
        self.addCleanup(self.temporary.cleanup)
        base = Path(self.temporary.name)
        export = base / 'export'
        export.mkdir()
        events = [dict(type='actor_spawned', time_ms=1, packet_id=1, actor_net_guid=20,
                       replication_class_path='/Game/Equippables/Guns/Test/Test'),
                  dict(type='export_group_received', time_ms=2, packet_id=2, actor_net_guid=100,
                       export_group_path=builder.INVENTORY,
                       payload={'CurrentEquippable': {'net_guid': 20, 'path': None} if schema == 9 else 20}),
                  *rows,
                  dict(type='actor_closed', time_ms=40, packet_id=40, actor_net_guid=20)]
        with gzip.open(export / 'events.ndjson.gz', 'wt', encoding='utf-8') as stream:
            for event in events:
                stream.write(json.dumps(event) + '\n')
        (export / 'manifest.json').write_text(json.dumps(dict(
            schema_version=schema, source_sha256=SHA, duration_ms=50,
            parse_status='completed', counts={'events': len(events)})), encoding='utf-8')
        match = base / 'match.json'
        match.write_text(json.dumps(dict(schema='mvm-match-data-1', source_replay_sha256=SHA,
            duration_ms=50, players=[dict(index=i, character_guid=100+i) for i in range(10)])), encoding='utf-8')
        out = base / 'weapon'
        with contextlib.redirect_stdout(io.StringIO()):
            report = builder.build(export, match, out, ROOT)
        self.product = json.loads((out / 'weapon-state-data.json').read_text(encoding='utf-8'))
        self.report = report
        return self.product['weapons'][0]

    def test_observed_main_states_restore_equip_reload_and_melee_without_world_clock_conversion(self):
        weapon = self.build([state(3, 'ReadyingState', 29), state(7),
            state(10, 'ReloadState', 31, clock=103.0), state(20, 'IdleState', 30, clock=104.0),
            state(25, 'AnimTriggeredState1', 32, clock=105.0)])
        self.assertEqual([(s['name'], s['start_ms'], s['end_ms_exclusive']) for s in weapon['main_states']],
            [('ReadyingState', 3, 7), ('IdleState', 7, 10), ('ReloadState', 10, 20),
             ('IdleState', 20, 25), ('AnimTriggeredState1', 25, 40)])
        reload, = weapon['reloads']
        self.assertEqual((reload['start_ms'], reload['end_ms_exclusive'], reload['fxc']), (10, 20, None))
        self.assertIn('observation', reload['source'])
        self.assertEqual(weapon['main_states'][2]['auth_start_world_time'], 103.0)
        self.assertEqual(weapon['main_states'][2]['component_guid'], 21)
        self.assertGreater(weapon['main_states'][2]['event_line'], 0)
        self.assertIn('observation', self.product['state_basis'])
        self.assertEqual(self.report['counts']['reloads'], 1)

    def test_sparse_fields_and_same_millisecond_use_last_source_edge(self):
        weapon = self.build([state(3), state(4, payload={}), state(5, payload={'TransitionContext': 7}),
            state(6, 'ReloadState', 31), state(6, 'IdleState', 30), state(7),
            state(9, payload={'AuthStartWorldTime': 101.0}), state(10, clock=None)])
        self.assertEqual([(s['name'], s['start_ms'], s['end_ms_exclusive']) for s in weapon['main_states']],
                         [('IdleState', 3, 9), ('IdleState', 9, 40)])
        self.assertEqual(weapon['main_states'][1]['auth_start_world_time'], 101.0)
        self.assertEqual(weapon['reloads'], [])

    def test_unresolved_or_zero_reference_breaks_reload_without_guessing_name(self):
        weapon = self.build([state(3, 'ReloadState', 31), state(7, None, 35),
                             state(11, 'ReloadState', 31), state(13, None, 0)])
        self.assertEqual([(r['start_ms'], r['end_ms_exclusive']) for r in weapon['reloads']], [(3, 7), (11, 13)])
        self.assertEqual([(s['name'], s['state_guid']) for s in weapon['main_states']],
                         [('ReloadState', 31), (None, 35), ('ReloadState', 31), (None, 0)])

    def test_zoom_role_is_separate_and_unknown_machine_is_not_main(self):
        weapon = self.build([state(3), state(5, 'ZoomedState', 90, component=22, role='ZoomStateMachine'),
                             state(6, 'ReloadState', 91, component=23, role='ProjectileStateMachine')])
        self.assertEqual([s['name'] for s in weapon['main_states']], ['IdleState'])
        self.assertEqual([s['name'] for s in weapon['zoom_states']], ['ZoomedState'])
        self.assertEqual(weapon['reloads'], [])
        self.assertEqual(weapon['zoom_updates'], [])

    def test_conflicting_owner_or_role_component_withholds_channel(self):
        for conflicting in (state(7, 'ReloadState', outer_net_guid=99),
                            state(7, 'ReloadState', component=22), state(7, was_decoded=False)):
            with self.subTest(conflicting=conflicting):
                weapon = self.build([state(3), conflicting])
                self.assertEqual(weapon['main_states'], [])
                self.assertEqual(weapon['reloads'], [])

    def test_undeclared_schema8_state_guid_does_not_invent_reload_semantics(self):
        weapon = self.build([state(3, payload={'CurrentState': 31})], schema=8)
        self.assertEqual(weapon['main_states'][0]['name'], None)
        self.assertEqual(weapon['main_states'][0]['state_guid'], 31)
        self.assertEqual(weapon['reloads'], [])

    def test_deleted_component_stops_last_known_state(self):
        weapon = self.build([state(3, 'ReloadState', 31), state(9, is_deleted=True, payload={})])
        self.assertEqual([(r['start_ms'], r['end_ms_exclusive']) for r in weapon['reloads']], [(3, 9)])
        self.assertIsNone(weapon['main_states'][-1]['name'])

    def test_unpaired_final_reload_is_labeled_as_right_censored_at_native_close(self):
        weapon = self.build([state(3, 'ReloadState', 31)])
        self.assertEqual(weapon['reloads'][0]['end_ms_exclusive'], 40)
        self.assertIn('censored', weapon['reloads'][0]['end_basis'])

    def test_clock_only_restart_preserves_the_exact_native_state_identity(self):
        weapon = self.build([state(3, 'AnimTriggeredState1', 31),
                             state(9, payload={'AuthStartWorldTime': 101.0})])
        self.assertEqual([(s['name'], s['state_guid'], s['start_ms']) for s in weapon['main_states']],
                         [('AnimTriggeredState1', 31, 3), ('AnimTriggeredState1', 31, 9)])

    def test_invalid_reference_or_clock_withholds_stale_state(self):
        for invalid in (state(7, guid=True), state(7, clock=float('nan')),
                        state(7, clock=float('inf')), state(7, guid=0)):
            with self.subTest(invalid=invalid):
                self.assertEqual(self.build([state(3, 'ReloadState', 31), invalid])['main_states'], [])

    def test_full_path_suffix_does_not_supply_a_semantic_reload_name(self):
        weapon = self.build([state(3, '/Some/Unproven/ReloadState', 31)])
        self.assertEqual(len(weapon['main_states']), 1)
        self.assertIsNone(weapon['main_states'][0]['name'])
        self.assertEqual(weapon['reloads'], [])

    def test_state_outside_actor_lifetime_withholds_channel(self):
        self.assertEqual(self.build([state(3), state(41, 'ReloadState', 31)])['main_states'], [])
        self.assertEqual(self.report['counts']['outside_native_state_lifetime'], 1)

    def test_component_shared_by_actors_withholds_both_owners(self):
        reducer = native_weapon_states.NativeWeaponStates()
        reducer.observe(state(3), 1)
        reducer.observe(state(4, actor_net_guid=40, outer_net_guid=40), 2)
        for actor in (20, 40):
            self.assertEqual(reducer.for_weapon(actor, 1, 50)['main_states'], [])

    def test_native_row_limit_stops_before_unbounded_buffer_growth(self):
        reducer = native_weapon_states.NativeWeaponStates(max_rows=1)
        reducer.observe(state(3), 1)
        with self.assertRaisesRegex(ValueError, 'bounded reducer limit'):
            reducer.observe(state(4), 2)

    def test_helper_dependency_pin_matches_the_producer_that_ran(self):
        self.build([state(3)])
        self.assertEqual(self.report['builder']['dependencies'],
            {'native_weapon_states.py': builder.sha_file(Path(native_weapon_states.__file__))})


if __name__ == '__main__':
    unittest.main()
