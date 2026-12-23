"""Synthetic ability-layer fixtures; no decoder, app, game file or real match export."""
import collections
import gzip
import hashlib
import json
import os
import struct
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

import build_stream_abilities_layer as producer

ROOT = Path(__file__).resolve().parents[2]
STAGER = Path(__file__).with_name('stage_replay_pack.py')
BUILD = '++Ares-Core+release-13.09'
SMOKE = '/Game/Characters/Wraith/S0/Ability_4/Zone_Wraith_4_Smoke'
POOL = '/Game/Characters/Vampire/S0/Ability_Q/GameObject_Vampire_Q_Heal_HealPool_High'
PROJECTILE = '/Game/Characters/Fixture/S0/Ability_Q/Projectile_Fixture_Q'
ABILITY = '/Game/Characters/Fixture/S0/Ability_E/Ability_Fixture_E'
INVENTORY = '/Script/ShooterGame.AresInventory'
TURN = dict(pitch=0, yaw=90, roll=0)


def digest(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def spawn(time, actor, path, rotation=None, archetype=None, location=(10, 20, 30)):
    return dict(type='actor_spawned', time_ms=time, packet_id=time, actor_net_guid=actor, channel=actor,
                archetype_path=archetype or 'Default__' + path.rsplit('/', 1)[-1] + '_C', replication_class_path=path,
                location=location and dict(zip('xyz', location)), rotation=rotation, scale=dict(x=1, y=1, z=1))


def close(time, actor):
    return dict(type='actor_closed', time_ms=time, packet_id=time, actor_net_guid=actor, reason='destroyed')


class AbilityLayerTests(unittest.TestCase):
    def setUp(self):
        temp = ROOT / '.local/tmp'
        temp.mkdir(parents=True, exist_ok=True)
        self.tmp = tempfile.TemporaryDirectory(prefix='ability-layer-test-', dir=temp)
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        self.export = self.root / 'export'
        self.export.mkdir()
        self.replay = self.root / 'fixture.vrf'
        self.replay.write_bytes(b'read-only ability fixture replay')
        self.source = digest(self.replay)
        self.match = {'schema': 'mvm-match-data-1', 'source_replay_sha256': self.source, 'duration_ms': 1000, 'replay_build': BUILD,
                      'players': [dict(index=i, character_guid=100 + i, possessing_other_pawn=[], is_recording_player=False)
                                  for i in range(10)],
                      'events': [], 'rounds': [], 'kills': [], 'counts': {'track_samples': 0}, 'supported_segments': []}
        # Player 1 controls a second pawn for a while, as an agent's after-death form does.
        self.match['players'][1]['possessing_other_pawn'] = [[300, 500, 190]]
        self.events = [
            spawn(0, 100, '/Game/Characters/Fixture/Fixture_PC', TURN),
            spawn(0, 2, '/Game/Characters/_Core/BaseReplayController'),
            spawn(1, 700, '/Game/Equippables/Guns/Test/Test', TURN),
            spawn(5, 600, ABILITY, TURN),
            spawn(10, 500, PROJECTILE, TURN),
            self.effect(12, 100, 500),
            spawn(20, 501, SMOKE),
            self.group(20, 501, {'Instigator': self.ref(101)}, is_actor=True),
            self.group(30, 100, {'CurrentEquippable': self.ref(600)}, INVENTORY),
            close(40, 500),
            self.group(50, 100, {'CurrentEquippable': self.ref(700)}, INVENTORY),
            close(60, 501),
            spawn(350, 502, POOL),
            self.group(350, 502, {'Instigator': self.ref(190)}, is_actor=True),
        ]
        self.schema = 9

    def ref(self, value):
        return {'net_guid': value, 'path': None}

    def group(self, time, actor, payload, path='/Game/Fixture/Fixture.Fixture_C', is_actor=False):
        return dict(type='export_group_received', time_ms=time, packet_id=time, actor_net_guid=actor, is_actor=is_actor,
                    export_group_path=path, payload=payload)

    def effect(self, time, pawn, context, function='MulticastPlayOneShotEffect'):
        return dict(type='rpc_received', time_ms=time, packet_id=time, actor_net_guid=pawn, function_name=function,
                    payload={'FunctionObjectValues': [{'Name': {'TagName': 'FXC.EffectContext'}, 'Value': self.ref(context)}]})

    def run_case(self, compressed=False, out='out', event_count=None):
        if self.schema == 8:
            for event in self.events:
                for key, value in list((event.get('payload') or {}).items()):
                    if isinstance(value, dict) and set(value) == {'net_guid', 'path'}:
                        event['payload'][key] = value['net_guid']
        (self.root / 'match.json').write_text(json.dumps(self.match))
        (self.export / 'manifest.json').write_text(json.dumps(dict(
            schema_version=self.schema, source_sha256=self.source, duration_ms=1000, replay_build=BUILD, parse_status='completed',
            total_diagnostic_count=0, counts={'events': len(self.events) if event_count is None else event_count})))
        raw = ''.join(json.dumps(event) + '\n' for event in self.events).encode()
        for name in ('events.ndjson', 'events.ndjson.gz'):
            (self.export / name).unlink(missing_ok=True)
        (self.export / ('events.ndjson.gz' if compressed else 'events.ndjson')).write_bytes(gzip.compress(raw) if compressed else raw)
        self.out = self.root / out
        self.match_sha = digest(self.root / 'match.json')
        return producer.build(self.export, self.root / 'match.json', self.out)

    def load(self, name):
        return json.loads((self.out / name).read_text(encoding='utf-8'))

    def files(self):
        return {path.relative_to(self.out).as_posix(): path.read_bytes() for path in self.out.rglob('*') if path.is_file()}

    def test_recorded_lifetimes_equipment_and_owner_links_are_reduced(self):
        report = self.run_case()
        self.assertEqual(report['status'], 'reduced')
        self.assertEqual(report['counts'], {'objects': 4, 'equipment': 1, 'realms': 0,
                                            'kinds': {'equipment': 1, 'projectile': 1, 'world_object': 2}})
        self.assertEqual(report['producer_sha256'], digest(producer.__file__))
        self.assertTrue(report['inputs']['events']['completed'])
        data = self.load('ability-data.json')
        self.assertEqual((data['schema'], data['source_match_data_sha256']), ('mvm-ability-data-1', self.match_sha))
        gear, projectile, smoke, pool = data['objects']
        self.assertEqual((gear['actor_guid'], gear['kind'], gear['end_ms_exclusive'], gear['end_recorded'], gear['end_basis']),
                         (600, 'equipment', 1001, False, 'replay_end_bound_not_a_destruction'))
        self.assertEqual((projectile['actor_guid'], projectile['kind'], projectile['start_ms'], projectile['end_ms_exclusive'],
                          projectile['end_recorded'], projectile['location_source_cm'], projectile['rotation_source_deg']),
                         (500, 'projectile', 10, 40, True, [10, 20, 30], TURN))
        self.assertEqual((projectile['effect_context_character_guid'], projectile['association_basis']),
                         (100, 'recorded_effect_context_on_character'))
        self.assertEqual([row['rotation_basis'] for row in data['objects']], ['recorded_spawn_rotation'] * 2 + ['omitted_by_the_network_means_zero'] * 2)
        self.assertEqual([(row['actor_guid'], row['start_ms'], row['end_ms_exclusive'], row['end_recorded'], row['location_source_cm'],
                           row['rotation_source_deg']) for row in (smoke, pool)],
                         [(501, 20, 60, True, [10, 20, 30], producer.ZERO), (502, 350, 1001, False, [10, 20, 30], producer.ZERO)])
        self.assertEqual((gear['effect_context_character_guid'], gear['association_basis']), (0, 'unresolved'))
        self.assertEqual(data['equipment'], [dict(player_index=0, character_guid=100, actor_guid=600,
                                                  class_name='Ability_Fixture_E', start_ms=30, end_ms_exclusive=50)])
        self.assertEqual((data['realm_intervals'], data['iso_effect_events']), ([], []))
        self.assertEqual(producer.validate_layer(self.out / 'ability-data.json', self.match, self.match_sha), report['counts'])
        audit = self.load('ability-port-audit.json')
        self.assertEqual(audit['generator_sha256'], report['producer_sha256'])
        self.assertEqual(audit['source_reduction_sha256'], digest(self.out / 'ability-reduction-evidence.json'))
        self.assertEqual(data['source_audit_sha256'], digest(self.out / 'ability-port-audit.json'))
        self.assertEqual([(row['actor_guid'], row['reason'], row['source_spawn']['rotation']) for row in audit['skipped_objects']],
                         [(501, producer.OMITTED, None), (502, producer.OMITTED, None)])

    def test_owner_links_cover_actors_without_a_recorded_rotation(self):
        report = self.run_case()
        self.assertEqual({key: report['presentation'][key] for key in ('status', 'counts')},
                         {'status': 'reduced', 'counts': {'actors': 0, 'owners': 2}})
        presentation = self.load(producer.PRESENTATION)
        self.assertEqual(presentation['source_ability_data_sha256'], digest(self.out / 'ability-data.json'))
        self.assertEqual(presentation['actors'], [])
        self.assertEqual([(row['actor_guid'], row['instigator_pawn_guid'], row['context_character_guid'], row['basis'])
                          for row in presentation['owners']],
                         [(501, 101, 101, 'recorded Instigator primary character GUID'),
                          (502, 190, 101, 'recorded Instigator pawn linked by recorded possession interval')])
        self.assertEqual([source['file'] for source in presentation['sources']], list(producer.WITNESSES))
        folder = self.out / 'ability_presentation'
        self.assertEqual((folder / 'witnesses/match-data.json').read_bytes(), (self.root / 'match.json').read_bytes())
        self.assertEqual((folder / 'witnesses/original-ability-data.json').read_bytes(), (self.out / 'ability-data.json').read_bytes())
        self.assertEqual(producer.validate_presentation(self.out / producer.PRESENTATION, self.out / 'ability-data.json',
                                                        self.match, self.match_sha), {'actors': 0, 'owners': 2})

    def test_any_class_without_a_rotation_is_kept_and_an_unlinked_instigator_stays_unclaimed(self):
        self.events += [spawn(400, 503, '/Game/Characters/Fixture/S0/Ability_C/GameObject_Fixture_Unreviewed'),
                        self.group(600, 502, {'Instigator': self.ref(100)}, is_actor=True),
                        spawn(700, 504, SMOKE), self.group(700, 504, {'Instigator': self.ref(190)}, is_actor=True)]
        self.run_case()
        presentation = self.load(producer.PRESENTATION)
        self.assertEqual([row['actor_guid'] for row in self.load('ability-data.json')['objects'] if row['rotation_source_deg'] == producer.ZERO],
                         [501, 502, 503, 504])
        self.assertNotIn(503, [row['actor_guid'] for row in presentation['owners']])
        links = {row['actor_guid']: row for row in presentation['owners']}
        # The first recorded Instigator stays; outside the possession interval no primary character is claimed.
        self.assertEqual(links[502]['instigator_pawn_guid'], 190)
        self.assertEqual((links[504]['context_character_guid'], links[504]['basis']),
                         (0, 'recorded Instigator pawn; no primary character link recorded'))

    def test_layer_files_are_crlf_two_space_json_and_deterministic(self):
        self.run_case()
        first = self.files()
        for name in ('ability-data.json', 'ability-port-audit.json', 'ability-reduction-evidence.json', producer.PRESENTATION):
            raw = first[name]
            self.assertTrue(raw.endswith(b'}\r\n') and raw.count(b'\r\n') == raw.count(b'\n') and b'\r\n  "schema"' in raw, name)
        self.run_case(out='again')
        self.assertEqual(self.files(), first)

    def test_schema8_gzip_reduces_the_same_rows(self):
        plain = self.run_case()
        self.schema = 8
        packed = self.run_case(compressed=True, out='packed')
        self.assertEqual((packed['status'], packed['counts'], packed['presentation']['counts']),
                         ('reduced', plain['counts'], plain['presentation']['counts']))
        self.assertEqual(packed['inputs']['events']['events'], len(self.events))

    def test_lifetime_uses_first_close_at_or_after_spawn_and_iso_cover_ignores_closes(self):
        cover = spawn(100, 800, '/Game/Maps/Fixture/Cover', TURN, archetype='Default__Sequoia_X_ArenaCover_C')
        self.events = [close(5, 500), close(900, 500), cover, close(200, 800)] + self.events
        self.run_case()
        rows = {row['actor_guid']: row for row in self.load('ability-data.json')['objects']}
        self.assertEqual((rows[500]['start_ms'], rows[500]['end_ms_exclusive'], rows[500]['end_recorded']), (10, 40, True))
        self.assertEqual((rows[800]['kind'], rows[800]['end_ms_exclusive'], rows[800]['end_recorded']), ('iso_cover', 1001, False))

    def arena(self, tracks):
        header, body = bytearray(b'MVMTRK1\0' + struct.pack('<II', 1, 10)), bytearray()
        for index in range(10):
            rows = tracks.get(index, [(0, 0, 0, 0)])
            header += struct.pack('<iiq', 100 + index, len(rows), 176 + len(body))
            times, xs, ys, zs = zip(*rows)
            for column in (times, times, [v * 100 for v in xs], [v * 100 for v in ys], [v * 100 for v in zs]):
                body += struct.pack(f'<{len(rows)}i', *column)
            body += bytes(5 * len(rows))
        (self.root / 'player-tracks.bin').write_bytes(header + body)
        path = '/Game/Characters/Sequoia/S0/Ability_X/Actor_Sequoia_X_StandardArena'
        play = lambda time, pawn: dict(type='rpc_received', time_ms=time, packet_id=time, actor_net_guid=pawn,
            function_name='MulticastPlayContinuousEffect', payload=dict(EffectContainerPackagePath='/Game/Characters/Sequoia/S0/Ability_X/FXC_Sequoia_X_WhileInArena'))
        self.events += [spawn(200, 801, path, location=(-50000, 0, -50000)), spawn(200, 802, path, location=(50000, 0, -50000)),
                        play(300, 103), play(300, 104), play(300, 105), close(700, 801), close(700, 802)]

    def test_realm_membership_needs_the_arena_effect_and_positions_in_the_nearest_live_arena(self):
        far = lambda time: (time, 0, 0, 0)
        self.arena({3: [far(100), far(299), (340, -50500, 0, -49900), (400, -50400, 10, -49900), (600, -50000, 0, -49900), far(640)],
                    4: [far(100), (301, 50010, 0, -49900), (690, 50010, 0, -49900), (710, 50010, 0, -49900)],
                    5: [far(100), far(1000)], 6: [(400, -50000, 0, -49900)]})
        report = self.run_case()
        data = self.load('ability-data.json')
        self.assertEqual([tuple(row.values()) for row in data['realm_intervals']],
                         [(4, 104, 802, 301, 690, 2), (3, 103, 801, 340, 600, 3)])
        self.assertEqual((report['counts']['realms'], data['coverage']['realm_membership'], data['coverage']['iso_arena_actors_without_membership']),
                         (2, producer.REALMS, 0))
        self.assertEqual([(row['player_index'], row['time_ms']) for row in self.load('ability-port-audit.json')['unplaced_realm_effects']], [(5, 300)])
        self.assertEqual(report['presentation']['status'], 'reduced')
        path, pristine = self.out / 'ability-data.json', data
        for change in (dict(arena_guid=501), dict(character_guid=104), dict(start_ms=100), dict(end_ms_inclusive=700), dict(sample_count=0)):
            with self.subTest(change=change):
                broken = json.loads(json.dumps(pristine))
                broken['realm_intervals'][1].update(change)
                path.write_text(json.dumps(broken), encoding='utf-8')
                with self.assertRaisesRegex(ValueError, 'realm membership'):
                    producer.validate_layer(path, self.match, self.match_sha)

    def test_a_seventy_minute_track_is_read_one_player_at_a_time(self):
        samples, path = 70 * 60 * 128, self.root / 'long-tracks.bin'
        with path.open('wb') as stream:
            stream.write(b'MVMTRK1\0' + struct.pack('<II', 1, 10) + b''.join(
                struct.pack('<iiq', 100 + index, samples, 176 + index * samples * 25) for index in range(10)))
            stream.seek(176 + 9 * samples * 25 + (samples - 1) * 4)
            stream.write(struct.pack('<i', 4_199_992))
            stream.truncate(176 + 10 * samples * 25)
        self.assertGreater(path.stat().st_size, 128 << 20)
        tracks = producer.read_tracks(path, 10, {9})
        self.assertEqual((list(tracks), len(tracks[9][0]), tracks[9][0][-1], tracks[9][3][-1]), ([9], samples, 4_199_992, 0))
        with self.assertRaisesRegex(ValueError, 'track header'):
            producer.read_tracks(path, 9, {1})

    def test_a_players_own_character_is_not_an_ability_object(self):
        self.match['players'][2]['actor_generations'] = [dict(character_guid=102, start_ms=0, end_ms=400), dict(character_guid=152, start_ms=500, end_ms=1000)]
        body = '/Game/Characters/Fixture/Fixture_NewBody'
        self.events += [spawn(3, 102, body), spawn(500, 152, body), spawn(300, 190, '/Game/Characters/Fixture/S0/Ability_E/Pawn_Fixture_Drone')]
        self.run_case()
        guids = {row['actor_guid'] for row in self.load('ability-data.json')['objects']}
        self.assertEqual(guids & {102, 152, 190}, {190})

    def test_kinds_follow_class_prefixes(self):
        expected = {'Projectile_A': 'projectile', 'Pawn_A': 'ability_pawn', 'GameObject_A': 'world_object', 'Patch_A': 'world_object',
                    'GameObject_Sequoia_E_Orb': 'iso_orb', 'GameObject_Sequoia_E_Shield': 'iso_shield',
                    'Actor_Sequoia_X_StandardArena': 'iso_arena', 'Ability_A': 'equipment', 'Zone_A': 'world_object',
                    'AIPawn_A': 'ability_pawn', 'Actor_A': 'world_object', 'Intention_A': 'world_object', 'Path_A': 'world_object',
                    'Equippable_A': 'equipment', 'Gun_A': 'equipment', 'Comp_A': 'equipment', 'NewPrefix_A': 'equipment'}
        self.events += [spawn(100 + i, 900 + i, '/Game/Characters/Fixture/S0/' + leaf, TURN) for i, leaf in enumerate(expected)]
        report = self.run_case()
        rows = self.load('ability-data.json')['objects']
        self.assertEqual({row['class_path'].rsplit('/', 1)[-1]: row['kind'] for row in rows if row['actor_guid'] >= 900}, expected)
        self.assertEqual(report['counts']['kinds'], dict(collections.Counter(row['kind'] for row in rows)))
        self.assertEqual(self.load('ability-data.json')['coverage']['iso_arena_actors_without_membership'], 1)
        self.assertEqual(self.load('ability-port-audit.json')['unlisted_kind_classes'], ['/Game/Characters/Fixture/S0/NewPrefix_A'])

    def test_equipment_uses_recorded_shot_names_generations_and_drops_melee_and_guns(self):
        self.match['players'][2]['actor_generations'] = [dict(character_guid=102, start_ms=0, end_ms=400),
                                                         dict(character_guid=152, start_ms=500, end_ms=1000)]
        self.events += [spawn(2, 610, '/Game/Characters/Fixture/S0/Ability_X/Equip_Fixture_X', TURN),
                        spawn(2, 611, '/Game/Equippables/Melee/Ability_Melee_Base', TURN),
                        dict(type='valorant_shot_received', time_ms=3, packet_id=3, shot=dict(equippable=dict(
                            class_path='/Game/Characters/Fixture/S0/Ability_X/Equip_Fixture_X.Equip_Fixture_X_C',
                            name='Equippable_Fixture_X'))),
                        self.group(600, 152, {'NewCurrentEquippable': self.ref(610)}, INVENTORY),
                        self.group(600, 152, {'NewCurrentEquippable': self.ref(610)}, INVENTORY),
                        self.group(650, 9999, {'Character': self.ref(152), 'CurrentEquippable': self.ref(611)}, INVENTORY),
                        self.group(700, 4242, {'CurrentEquippable': self.ref(610)}, INVENTORY)]
        self.run_case()
        rows = [row for row in self.load('ability-data.json')['equipment'] if row['player_index'] == 2]
        self.assertEqual(rows, [dict(player_index=2, character_guid=102, actor_guid=610, class_name='Equippable_Fixture_X',
                                     start_ms=600, end_ms_exclusive=650)])

    def test_lookalike_rows_are_not_promoted(self):
        self.events += [self.effect(13, 9999, 600), self.effect(14, 101, 600, 'MulticastPlayContinuousEffectAtLocation'),
                        self.group(15, 600, {'Instigator': self.ref(103)}),
                        self.group(16, 600, {'Note': 'CurrentEquippable "Instigator" "actor_spawned"'}),
                        self.effect(17, 101, 500), self.effect(18, 190, 500)]
        self.run_case()
        rows = {row['actor_guid']: row for row in self.load('ability-data.json')['objects']}
        self.assertEqual(rows[600]['effect_context_character_guid'], 0)
        # Two different characters named the same context: the association stays unresolved, never guessed.
        self.assertEqual((rows[500]['effect_context_character_guid'], rows[500]['association_basis']), (0, 'unresolved'))
        self.assertNotIn('600', self.load('ability-reduction-evidence.json')['instigators'])

    def test_a_repeated_actor_id_keeps_the_first_lifetime_and_notes_the_other(self):
        self.events += [spawn(800, 500, PROJECTILE, TURN), close(900, 500), spawn(810, 2, '/Game/Characters/_Core/BaseReplayController')]
        report = self.run_case()
        self.assertEqual(report['status'], 'reduced')
        self.assertEqual([(row['start_ms'], row['end_ms_exclusive']) for row in self.load('ability-data.json')['objects'] if row['actor_guid'] == 500],
                         [(10, 40)])
        self.assertEqual(self.load('ability-port-audit.json')['repeated_spawns'],
                         [dict(actor_guid=500, start_ms=800, reason='actor id spawned again; only its first lifetime is kept')])

    def test_replay_without_ability_rows_withholds_the_layer(self):
        self.events = self.events[:3]
        report = self.run_case()
        self.assertEqual((report['status'], sorted(self.files())), ('withheld', ['manifest.json']))
        self.assertIn('No recorded ability', report['reason'])

    def test_presentation_is_withheld_alone_when_the_app_reader_would_refuse_it(self):
        self.events = [event for event in self.events if event['actor_net_guid'] not in (501, 502)]
        report = self.run_case()
        self.assertEqual((report['status'], report['counts']['objects']), ('reduced', 2))
        self.assertEqual(report['presentation']['status'], 'withheld')
        self.assertIn('the app reader requires both', report['presentation']['reason'])
        self.assertFalse((self.out / 'ability_presentation').exists())
        self.assertEqual(producer.validate_layer(self.out / 'ability-data.json', self.match, self.match_sha), report['counts'])

    def test_a_dropped_actor_is_listed_with_its_spawn_and_costs_no_owner_link(self):
        self.events += [spawn(450, 505, '/Game/Characters/Fixture/S0/Ability_C/GameObject_Fixture_NoLocation', TURN, location=None),
                        spawn(460, 506, POOL), close(460, 506), spawn(470, 507, POOL, dict(pitch=0, yaw=None, roll=0))]
        report = self.run_case()
        self.assertEqual((report['status'], report['presentation']['counts']), ('reduced', {'actors': 0, 'owners': 2}))
        dropped = [row for row in self.load('ability-port-audit.json')['skipped_objects'] if row['reason'] != producer.OMITTED]
        self.assertEqual([(row['actor_guid'], row['reason']) for row in dropped],
                         [(505, 'no finite recorded spawn location'), (506, 'empty recorded lifecycle interval'),
                          (507, 'decoded spawn rotation is not finite')])
        self.assertTrue(all(set(producer.SPAWN_FIELDS) == set(row['source_spawn']) for row in dropped))
        self.assertFalse({505, 506, 507} & {row['actor_guid'] for row in self.load('ability-data.json')['objects']})

    def test_incomplete_traversal_or_foreign_match_is_refused_without_output(self):
        with self.assertRaisesRegex(ValueError, 'event count differs'):
            self.run_case(event_count=len(self.events) + 1)
        self.assertFalse(self.out.exists())
        with self.assertRaisesRegex(ValueError, 'event count differs'):
            self.run_case(event_count=len(self.events) - 1)
        self.match['source_replay_sha256'] = 'd' * 64
        with self.assertRaisesRegex(ValueError, 'identity mismatch'):
            self.run_case()
        self.assertFalse(self.out.exists())

    def test_output_directory_must_be_new(self):
        self.run_case()
        with self.assertRaisesRegex(ValueError, 'must be new'):
            self.run_case()

    def test_validate_layer_rejects_edited_rows(self):
        def first(key, value):
            return lambda data: data['objects'][0].update({key: value})
        cases = {
            'identity': lambda data: data.update(source_replay_sha256='e' * 64),
            'realm': lambda data: data['realm_intervals'].append(dict(player_index=0)),
            'kind': first('kind', 'world_object'), 'class': first('class_path', '/Game/Maps/Fixture/Unrelated'),
            'lifetime': first('end_ms_exclusive', 5), 'bound': first('end_ms_exclusive', 2000),
            'unrecorded end': first('end_ms_exclusive', 900), 'transform': first('location_source_cm', [0, 0, float('inf')]),
            'rotation': first('rotation_source_deg', None), 'rotation basis': first('rotation_basis', producer.OMITTED_ROTATION),
            'association': first('effect_context_character_guid', 4242),
            'duplicate': lambda data: data['objects'].append(dict(data['objects'][0])),
            'order': lambda data: data['objects'].reverse(),
            'equipment': lambda data: data['equipment'][0].update(character_guid=101),
            'equipment class': lambda data: data['equipment'][0].update(class_name='Ability_Melee_Base'),
            'coverage': lambda data: data['coverage'].update(equipped_classes=[]),
        }
        self.run_case()
        pristine = (self.out / 'ability-data.json').read_bytes()
        for name, mutate in cases.items():
            with self.subTest(name=name):
                (self.out / 'ability-data.json').write_bytes(pristine)
                data = json.loads(pristine)
                mutate(data)
                (self.out / 'ability-data.json').write_text(json.dumps(data), encoding='utf-8')
                with self.assertRaises(ValueError):
                    producer.validate_layer(self.out / 'ability-data.json', self.match, self.match_sha)
        (self.out / 'ability-data.json').write_bytes(pristine)
        with self.assertRaisesRegex(ValueError, 'source identity'):
            producer.validate_layer(self.out / 'ability-data.json', self.match, 'f' * 64)

    def test_validate_presentation_rejects_edited_rows_and_witnesses(self):
        self.run_case()
        path = self.out / producer.PRESENTATION
        pristine = {name: (self.out / name).read_bytes() for name in self.files()}
        check = lambda: producer.validate_presentation(path, self.out / 'ability-data.json', self.match, self.match_sha)
        cases = {
            'owner context': lambda value: value['owners'][0].update(context_character_guid=105),
            'owner instigator': lambda value: value['owners'][0].update(instigator_pawn_guid=105),
            'owner actor': lambda value: value['owners'][0].update(owner_actor_guid=7),
            'unknown owner': lambda value: value['owners'][0].update(actor_guid=4242),
            'actor row': lambda value: value['actors'].append(dict(actor_guid=500)),
            'witness list': lambda value: value['sources'].pop(),
            'layer pin': lambda value: value.update(source_ability_data_sha256='0' * 64),
        }
        for name, mutate in cases.items():
            with self.subTest(name=name):
                value = json.loads(pristine[producer.PRESENTATION])
                mutate(value)
                path.write_text(json.dumps(value), encoding='utf-8')
                with self.assertRaises(ValueError):
                    check()
        path.write_bytes(pristine[producer.PRESENTATION])
        self.assertEqual(check(), {'actors': 0, 'owners': 2})
        for relative in producer.WITNESSES:
            with self.subTest(witness=relative):
                witness = path.parent / relative
                witness.write_bytes(witness.read_bytes() + b' ')
                with self.assertRaisesRegex(ValueError, 'witness changed'):
                    check()
                witness.write_bytes(pristine['ability_presentation/' + relative])
        with self.assertRaisesRegex(ValueError, 'match or layer witness'):
            producer.validate_presentation(path, self.out / 'ability-data.json', self.match, 'f' * 64)

    def stage(self, *arguments):
        match = self.root / 'match'
        match.mkdir(exist_ok=True)
        (match / 'match-data.json').write_bytes((self.root / 'match.json').read_bytes())
        (match / 'player-tracks.bin').write_bytes(b'tracks')
        (match / 'gunfire.json').write_text(json.dumps({'count': 0, 'events': []}))
        (match / 'manifest.json').write_text(json.dumps({'outputs': {
            name: {'sha256': digest(match / name)} for name in ('match-data.json', 'player-tracks.bin', 'gunfire.json')}}))
        temp = str(ROOT / '.local/tmp')
        return subprocess.run([sys.executable, '-B', str(STAGER), str(self.root / 'pack'), '--replay', str(self.replay),
                               '--match', str(match), '--map-codename', 'Fixture', '--map-name', 'Fixture', *map(str, arguments)],
                              capture_output=True, text=True, env=os.environ | {'TEMP': temp, 'TMP': temp}, timeout=30)

    def test_stager_writes_the_manifest_entries_the_app_already_reads(self):
        self.run_case()
        data, presentation = self.load('ability-data.json'), self.load(producer.PRESENTATION)
        run = self.stage('--abilities', self.out / 'ability-data.json', '--ability-presentation', self.out / producer.PRESENTATION)
        self.assertEqual(run.returncode, 0, run.stdout + run.stderr)
        pack = self.root / 'pack'
        manifest = json.loads((pack / 'replay-manifest.json').read_text(encoding='utf-8'))
        # The same expressions, in the same key order, as the hand-run stager the app's packs were made with.
        expected = {'abilities': {
            'file': 'source-abilities/ability-data.json', 'sha256': digest(pack / 'source-abilities/ability-data.json'),
            'counts': {'objects': len(data['objects']), 'equipment': len(data['equipment']), 'realms': len(data['realm_intervals']),
                       'kinds': dict(collections.Counter(o['kind'] for o in data['objects']))}},
            'ability_presentation': {
            'file': 'source-abilities/ability_presentation/ability-presentation.json',
            'sha256': digest(pack / 'source-abilities/ability_presentation/ability-presentation.json'),
            'counts': {'actors': len(presentation['actors']), 'owners': len(presentation['owners'])}}}
        for name, entry in expected.items():
            self.assertEqual(json.dumps(manifest['layers'][name]), json.dumps(entry), name)
            self.assertNotIn(name, manifest['absent_layers'])
        self.assertEqual({path.relative_to(pack / 'source-abilities').as_posix(): path.read_bytes()
                          for path in (pack / 'source-abilities').rglob('*') if path.is_file()},
                         {name: raw for name, raw in self.files().items()
                          if name == 'ability-data.json' or name.startswith('ability_presentation/')})

    def test_stager_stages_a_layer_without_its_withheld_presentation(self):
        self.events = [event for event in self.events if event['actor_net_guid'] not in (501, 502)]
        self.run_case()
        run = self.stage('--abilities', self.out / 'ability-data.json', '--absent', 'ability_presentation=withheld for the fixture')
        self.assertEqual(run.returncode, 0, run.stdout + run.stderr)
        manifest = json.loads((self.root / 'pack/replay-manifest.json').read_text(encoding='utf-8'))
        self.assertEqual(list(manifest['layers']['abilities']), ['file', 'sha256', 'counts'])
        self.assertNotIn('ability_presentation', manifest['layers'])
        self.assertEqual(manifest['absent_layers']['ability_presentation'], 'withheld for the fixture')
        self.assertFalse((self.root / 'pack/source-abilities/ability_presentation').exists())

    def test_stager_refuses_a_presentation_without_its_valid_layer_and_witnesses(self):
        self.run_case()
        layer, presentation = self.out / 'ability-data.json', self.out / producer.PRESENTATION
        self.assertNotEqual(self.stage('--ability-presentation', presentation).returncode, 0)
        self.assertNotEqual(self.stage('--abilities', layer, '--ability-presentation', presentation,
                                       '--absent', 'abilities=declared missing').returncode, 0)
        witness = presentation.parent / 'witnesses/ability-port-audit.json'
        witness.write_bytes(witness.read_bytes() + b' ')
        self.assertNotEqual(self.stage('--abilities', layer, '--ability-presentation', presentation).returncode, 0)
        self.assertFalse((self.root / 'pack').exists())


if __name__ == '__main__':
    unittest.main()
