"""Made-up exports for the recorded extras; no real match data."""
import gzip
import json
from pathlib import Path
import tempfile
import unittest

import build_stream_layers as layers

REPLAY = 'a' * 64
SKILL = '/Game/Characters/Fixture/S0/Ability_Q/'
ZERO = {'x': 0, 'y': 0, 'z': 0}


def v(x, y, z): return {'x': x, 'y': y, 'z': z}
def ref(key, path=None): return {'net_guid': key, 'path': path}


class Export:
    """Events in the order they are added; every call returns the row so a test can spoil it."""
    def __init__(self, players=2, duration=60_000):
        self.events, self.movement = [], []
        self.match = {'source_replay_sha256': REPLAY, 'duration_ms': duration, 'kills': [],
                      'rounds': [{'number': 1, 'start_ms': 0, 'end_ms': 29_999}, {'number': 2, 'start_ms': 30_000, 'end_ms': duration}],
                      'players': [{'index': i, 'character_guid': 100 + i, 'possessing_other_pawn': []} for i in range(players)]}

    def row(self, kind, time, actor, /, **fields):
        row = {'type': kind, 'time_ms': time, 'packet_id': time, 'actor_net_guid': actor, 'object_net_guid': (actor or 0) + 5000, 'channel': 7} | fields
        self.events.append(row)
        return row

    def spawn(self, time, actor, path, location=ZERO, rotation=None, velocity=ZERO, **fields):
        return self.row('actor_spawned', time, actor, replication_class_path=path, actor_path=None, archetype_path=None,
                        location=location, rotation=rotation, velocity=velocity, scale=None, **fields)

    def close(self, time, actor): return self.row('actor_closed', time, actor, reason='destroyed')

    def export(self, time, actor, group, payload, is_actor=True):
        return self.row('export_group_received', time, actor, export_group_path=group, class_path=group, is_actor=is_actor, payload=payload)

    def rpc(self, time, actor, name, payload, cls='/Script/ShooterGame.EffectManagerComponent'):
        return self.row('rpc_received', time, actor, class_path=cls, function_name=name, payload=payload)

    def flies(self, time, actor, location, velocity=ZERO, rotation=None):
        return self.export(time, actor, 'X', {'ReplicatedMovement': {'location': location, 'rotation': rotation, 'linear_velocity': velocity}})

    def moves(self, time, actor, location, yaw=0, pitch=0):
        self.movement.append({'type': 'remote_character_movement', 'time_ms': time, 'actor_net_guid': 2,
                              'shooter_character_net_guid': actor, 'position': location, 'yaw': yaw, 'pitch': pitch})

    def write(self, root):
        for name, rows in (('events', self.events), ('movement', self.movement)):
            with gzip.open(root / (name + '.ndjson.gz'), 'wt', encoding='utf-8') as stream:
                stream.writelines(json.dumps(row, separators=(',', ':')) + '\n' for row in rows)
        (root / 'manifest.json').write_text(json.dumps({'schema_version': 9, 'source_sha256': REPLAY,
            'counts': {'events': len(self.events), 'movement': len(self.movement)}}), encoding='utf-8')
        (root / 'match-data.json').write_text(json.dumps(self.match), encoding='utf-8')


class LayerCase(unittest.TestCase):
    def setUp(self):
        self.folder = tempfile.TemporaryDirectory()
        self.addCleanup(self.folder.cleanup)
        self.x = Export()

    def build(self):
        root = Path(self.folder.name)
        self.x.write(root)
        self.receipt = layers.build(root, root / 'match-data.json', root / 'out')
        self.data = {name: json.loads((root / 'out' / entry['file']).read_text(encoding='ascii'))
                     for name, entry in self.receipt['layers'].items() if 'file' in entry}
        return self.data


class MotionTests(LayerCase):
    def tracks(self): return {row['actor_guid']: row for row in self.build()['ability_motion']['tracks']}

    def test_projectile_in_hundredths_starts_at_its_spawn_and_ends_in_centimetres(self):
        self.x.spawn(1000, 500, SKILL + 'Projectile_A', v(1000, -2000, 300), {'pitch': 350, 'yaw': 190, 'roll': 0}, v(1500, 0, 0))
        self.x.flies(1100, 500, v(11.5, -20, 3), v(1500, 0, 0))
        self.x.flies(1200, 500, v(13, -20, 2.5), v(1500, 0, 0), {'pitch': 0, 'yaw': 10, 'roll': 0})
        row = self.tracks()[500]
        self.assertEqual(row['source'], 'replicated_movement')
        self.assertEqual(row['rows'], [[1000, 1000, -2000, 300, -170, -10], [1100, 1150, -2000, 300, 0, 0], [1200, 1300, -2000, 250, 10, 0]])
        self.assertEqual(self.receipt['layers']['ability_motion']['counts'], {'tracks': 1, 'samples': 3})

    def test_a_class_that_sends_centimetres_is_recognised_by_its_spawn(self):
        for i in range(3):
            self.x.spawn(1000, 500 + i, SKILL + 'Zone_B', v(4000 + i, 100, 0))
            self.x.flies(1100, 500 + i, v(4010, 100, 0))
        self.assertEqual({row['rows'][-1][1] for row in self.tracks().values()}, {4010})
        self.assertEqual(self.data['ability_motion']['units'], {'1': 3})

    def test_a_position_that_fits_neither_unit_is_left_out_with_its_reason(self):
        self.x.spawn(1000, 500, SKILL + 'Projectile_A', v(1000, 0, 0))
        self.x.flies(1100, 500, v(700, 700, 0))
        self.x.spawn(1000, 501, SKILL + 'Projectile_A', v(1000, 0, 0))
        self.x.flies(1100, 501, v(10, 0, 0))
        self.assertEqual(list(self.tracks()), [501])
        self.assertEqual(self.data['ability_motion']['left_out'], {'position_does_not_fit_the_spawn_in_either_unit': 1})

    def path(self, time, actor, *points):
        return self.x.rpc(time, actor, 'MulticastSetPath', {'NetworkedProjectilePath': [
            {'ElapsedSeconds': seconds, 'Location': v(*at), 'Velocity': ZERO} for seconds, at in points]}, '/Script/ShooterGame.PrecalculatedProjectileMovementComponent')

    def test_a_projectile_sent_with_its_whole_path_flies_it_until_it_stops(self):
        for i in range(4): self.x.spawn(1000, 500 + i, SKILL + 'Projectile_Curve', v(1000, 0, 100))
        for i in range(4): self.x.flies(1000, 500 + i, v(10, 0, 1))
        curve = (0, (1000, 0, 100)), (.05, (1080, 5, 100)), (.1, (1140, 45, 104)), (.15, (1150, 120, 108))
        for i in range(2): self.path(1000, 500 + i, *curve)
        self.path(1000, 502, (0, (9000, 0, 100)), (.05, (9080, 5, 100)))
        self.path(1000, 503, (0, (1000, 0, 100)), (.05, (1080, 5, 100)), (.05, (1090, 5, 100)))
        self.x.rpc(1125, 501, 'MulticastStopProjectile', {})
        tracks = self.tracks()
        self.assertEqual(tracks[500]['source'], 'replicated_movement')
        self.assertEqual(tracks[500]['rows'], [[1000, 1000, 0, 100, None, None], [1050, 1080, 5, 100, None, None], [1100, 1140, 45, 104, None, None], [1150, 1150, 120, 108, None, None]])
        self.assertEqual(tracks[501]['rows'][-2:], [[1100, 1140, 45, 104, None, None], [1125, 1145, 82.5, 106, None, None]])
        # A path that belongs elsewhere is no path; one that goes back in time leaves the movement updates.
        self.assertNotIn(502, tracks)
        self.assertEqual(tracks[503]['rows'], [[1000, 1000, 0, 100, 0, 0]])
        self.assertEqual(self.data['ability_motion']['left_out'], {'path_does_not_start_at_the_spawn': 1, 'row_not_readable': 1})

    def test_creatures_come_from_movement_and_players_and_dropped_guns_stay_out(self):
        self.x.spawn(1, 100, '/Game/Characters/Fixture/Fixture_PC')
        self.x.spawn(1000, 500, SKILL + 'Pawn_Drone', v(10, 20, 30))
        self.x.spawn(1000, 600, '/Game/Weapons/WeaponPickups/EquippablePickupProjectile', ZERO)
        self.x.flies(1100, 500, v(0, 0, 0))
        self.x.flies(1100, 600, v(0, 0, 0))
        self.x.moves(900, 100, v(1, 1, 1))
        for i in range(6): self.x.moves(1100 + i * 10, 500, v(10 + max(i - 3, 0), 20, 30), yaw=350, pitch=5)
        self.x.moves(1150, 500, v(99, 20, 30), yaw=350, pitch=5)
        tracks = self.tracks()
        self.assertEqual(list(tracks), [500])
        # Resting rows in the middle go; of two updates in one millisecond the last stands.
        self.assertEqual(tracks[500]['rows'], [[1100, 10, 20, 30, -10, 5], [1130, 10, 20, 30, -10, 5], [1140, 11, 20, 30, -10, 5], [1150, 99, 20, 30, -10, 5]])

    def test_an_odd_row_costs_only_itself_and_too_many_rows_only_this_layer(self):
        self.x.spawn(1000, 500, SKILL + 'Projectile_A', v(100, 0, 0))
        self.x.flies(1100, 500, v(1, 0, 0))
        self.x.flies(1150, 500, v(None, 0, 0))
        self.x.flies(1200, 500, v(2, 0, 0))
        self.x.flies(99_000, 500, v(2, 0, 0))
        self.assertEqual(len(self.tracks()[500]['rows']), 3)
        self.assertEqual(self.data['ability_motion']['left_out'], {'row_not_readable': 1})
        self.assertEqual(self.receipt['odd_rows'], {'outside_replay_time': 1})

    def test_more_rows_than_the_layer_holds_withholds_it_and_nothing_else(self):
        limit, layers.AbilityMotion.MAX_ROWS = layers.AbilityMotion.MAX_ROWS, 2
        self.addCleanup(setattr, layers.AbilityMotion, 'MAX_ROWS', limit)
        self.x.spawn(1000, 500, SKILL + 'Projectile_A', v(100, 0, 0))
        for i in range(4): self.x.flies(1100 + i, 500, v(1, 0, 0))
        self.build()
        self.assertEqual(self.receipt['layers']['ability_motion'], {'status': 'withheld', 'reason': 'more recorded positions than one layer holds'})

    def test_a_replay_without_abilities_has_an_empty_layer_and_no_file(self):
        self.build()
        self.assertEqual(self.data, {})
        self.assertEqual({entry['status'] for entry in self.receipt['layers'].values()}, {'empty'})

    def test_an_export_of_another_replay_or_a_cut_one_is_refused(self):
        self.x.match['source_replay_sha256'] = 'b' * 64
        with self.assertRaisesRegex(ValueError, 'different replays'): self.build()


class DeathTests(LayerCase):
    def hit(self, time, victim, montage='/Game/Characters/_Core/Death/3P/Anims/TP_Fixture.TP_Fixture', **fields):
        return self.x.rpc(time, victim, 'MulticastNotifyDamage_Point', {'Character': ref(victim), 'DamageKilledTarget': True,
            'DamageDirection': v(0, 1, 0), 'DamageImpactLocation': v(5, 6, 7), 'DamageImpactNormal': v(0, 0, 1), 'DamagedBone': 'Head',
            'DeathAnimMontage': ref(77 if montage else 0, montage), 'RegionalDamage': 'regional_damage__headshot', 'NetTimestamp': 1.5} | fields)

    def kill(self, time, killer, victim, line=None):
        self.x.match['kills'].append({'time_ms': time, 'killer': killer, 'victim': victim, 'evidence': {'fatal_damage': {'event_line': line}}})

    def test_the_fatal_call_gives_montage_direction_and_impact(self):
        self.hit(4990, 101)
        self.kill(5000, 0, 1)
        data = self.build()['deaths']
        self.assertEqual(data['count'], 1)
        row = data['records'][0]
        self.assertEqual({key: row[key] for key in ('kill_index', 'time_ms', 'fatal_rpc_time_ms', 'victim_guid', 'killer_guid', 'montage_guid', 'regional', 'exact_native_asset_match')},
                         {'kill_index': 0, 'time_ms': 5000, 'fatal_rpc_time_ms': 4990, 'victim_guid': 101, 'killer_guid': 100, 'montage_guid': 77, 'regional': 'headshot', 'exact_native_asset_match': True})
        self.assertEqual((row['damage_direction_ue'], row['damage_impact_cm_ue']), ([0, 1, 0], [5, 6, 7]))
        self.assertIn('match_data_sha256', data)

    def test_a_kill_without_its_call_or_with_two_is_counted_not_guessed(self):
        self.hit(4000, 101); self.kill(5000, 0, 1)
        self.hit(8000, 101); self.hit(8050, 101); self.kill(8020, 0, 1)
        self.hit(9000, 101); self.kill(9000, None, 1)
        self.hit(9500, 100, montage=None); self.hit(9500, 100); self.kill(9500, 1, 0, line=5)
        data = self.build()['deaths']
        self.assertEqual([(row['kill_index'], row['montage_object_path'], row['exact_native_asset_match']) for row in data['records']], [(3, None, False)])
        self.assertEqual(data['left_out'], {'kill_without_a_known_killer': 1, 'more_than_one_fatal_damage_call': 1, 'no_fatal_damage_call_recorded': 1})

    def test_a_player_with_a_new_body_keeps_the_first_id_in_the_row(self):
        self.x.match['players'][1]['actor_generations'] = [{'character_guid': 101, 'start_ms': 0, 'end_ms': 999}, {'character_guid': 151, 'start_ms': 1000, 'end_ms': 60_000}]
        self.hit(5000, 151); self.kill(5000, 0, 1)
        self.assertEqual(self.build()['deaths']['records'][0]['victim_guid'], 101)


class DropTests(LayerCase):
    PICKUPS, GUN = '/Game/Weapons/WeaponPickups/', '/Game/Equippables/Guns/Rifles/Fixture/FixtureRifle'

    def thrown(self, held=700, landed=True):
        self.x.spawn(100, 700, self.GUN)
        self.x.spawn(1000, 800, self.PICKUPS + 'EquippablePickupProjectile', v(100, 200, 300), {'pitch': 0, 'yaw': 45, 'roll': 0})
        self.x.export(1000, 800, self.PICKUPS + 'EquippablePickup', {'MyEquippable': ref(held), 'ReplicatedMovement': {'location': v(1.5, 2, 3), 'rotation': None, 'linear_velocity': v(500, 0, 0)}})
        self.x.close(1500, 800)
        if landed:
            self.x.spawn(1500, 801, self.PICKUPS + 'EquippableGroundPickup', v(400, 200, 250))
            self.x.export(1500, 801, self.PICKUPS + 'EquippablePickup', {'MyEquippable': ref(held), 'LastOwner': ref(100)})

    def test_a_thrown_gun_lands_as_one_chain_with_its_last_owner(self):
        self.thrown()
        data = self.build()['dropped_weapons']
        self.assertEqual(data['counts'], {'actors': 2, 'chains': 1, 'movement_samples': 1})
        flight, ground = data['actors']
        self.assertEqual((flight['kind'], flight['weapon_class_path'], flight['lifecycle_complete'], ground['lifecycle_complete']), ('projectile', self.GUN, True, False))
        self.assertEqual(flight['samples'][1]['location_cm'], v(150, 200, 300))
        self.assertEqual(ground['spawn']['rotation_deg'], {'pitch': 0, 'yaw': 0, 'roll': 0})
        self.assertEqual({key: data['chains'][0][key] for key in ('equippable_guid', 'last_owner_guid', 'transition_time_ms')},
                         {'equippable_guid': 700, 'last_owner_guid': 100, 'transition_time_ms': 1500})

    def test_the_spike_and_an_unknown_weapon_are_not_dropped_guns(self):
        self.x.spawn(50, 710, '/Game/GameModes/Bomb/BombEquippable')
        self.thrown(held=710)
        self.x.spawn(2000, 802, self.PICKUPS + 'EquippableGroundPickup', v(0, 0, 0))
        self.x.export(2000, 802, self.PICKUPS + 'EquippablePickup', {'MyEquippable': ref(999)})
        self.build()
        self.assertEqual(self.receipt['layers']['dropped_weapons'], {'status': 'empty', 'counts': {'actors': 0, 'chains': 0, 'movement_samples': 0}, 'left_out': {'pickup_without_a_known_weapon': 1}})

    def test_an_actor_id_used_again_keeps_both_lifetimes(self):
        self.thrown(landed=False)
        self.x.spawn(3000, 800, self.PICKUPS + 'EquippableGroundPickup', v(1, 2, 3))
        self.x.export(3000, 800, self.PICKUPS + 'EquippablePickup', {'MyEquippable': ref(700)})
        actors = self.build()['dropped_weapons']['actors']
        self.assertEqual([(row['kind'], len(row['samples'])) for row in actors], [('projectile', 2), ('ground', 1)])
        self.assertEqual(len({row['id'] for row in actors}), 2)


FXC = '/Game/Equippables/Guns/Rifles/Fixture/FXC/FXC_Fixture_Inspect'


def play(package, effect=9, **fields):
    return {'EffectContainer': ref(60, f'{package}.{package.rsplit("/", 1)[-1]}_C'), 'EffectContainerPackagePath': package, 'EffectId': effect, 'SourceId': 'S'} | fields


class InspectionTests(LayerCase):
    GUN = '/Game/Equippables/Guns/Rifles/Fixture/FixtureRifle'

    def hold(self, time, pawn, gun, path=None):
        if path: self.x.spawn(time, gun, path)
        self.x.export(time, pawn, '/Script/ShooterGame.AresInventory', {'CurrentEquippable': ref(gun)}, is_actor=False)

    def start(self, time, pawn=100, package=FXC, **fields): self.x.rpc(time, pawn, 'MulticastPlayContinuousEffect', play(package, **fields))
    def stop(self, time, pawn=100, effect=9): self.x.rpc(time, pawn, 'MulticastStopContinuousEffect', {'EffectId': effect, 'SourceId': 'S', 'StopMovementTime': 2.5})

    def test_play_and_stop_make_one_inspection_of_the_held_gun(self):
        self.hold(500, 100, 700, self.GUN)
        self.start(1000, StartMovementTime=0.5); self.stop(2000); self.stop(2100)
        self.hold(2500, 100, 701, self.GUN + 'Other')
        data = self.build()['inspections']
        self.assertEqual((data['effect_count'], data['distinct_start_group_count'], data['native_class_count']), (1, 1, 1))
        row = data['effects'][0]
        self.assertEqual({key: row[key] for key in ('player', 'characterGuid', 'weaponActor', 'weaponClass', 'startReplayMs', 'stopReplayMs', 'package')},
                         {'player': 0, 'characterGuid': 100, 'weaponActor': 700, 'weaponClass': self.GUN, 'startReplayMs': 1000, 'stopReplayMs': 2000, 'package': FXC})
        self.assertLess(row['playEventLine'], row['stopEventLine'])

    def test_other_effects_unfinished_ones_and_unknown_guns_are_left_out(self):
        self.start(900); self.stop(950)                       # nothing held yet
        self.hold(960, 100, 700, self.GUN)
        self.start(1000, package=FXC.replace('Inspect', 'Reload')); self.stop(1100)
        self.start(1200); self.stop(1200)                     # no duration
        self.start(1300)                                      # never stopped
        self.build()
        self.assertEqual(self.receipt['layers']['inspections']['status'], 'empty')
        self.assertEqual(self.receipt['layers']['inspections']['left_out'], {'held_weapon_not_recorded': 1, 'never_stopped': 1, 'stopped_at_once': 1})


class SpikeTests(LayerCase):
    BOMB, CALLS = '/Game/GameModes/Bomb/BombEquippable', '/Game/GameModes/Components/Comp_BombEvents.Comp_BombEvents_C'

    def call(self, time, name, **payload): self.x.rpc(time, 36, name, payload or None, cls=self.CALLS)

    def pickup(self, time, actor, kind, location, **payload):
        self.x.spawn(time, actor, '/Game/Weapons/WeaponPickups/' + kind, location, {'pitch': 0, 'yaw': 90, 'roll': 0})
        self.x.export(time, actor, '/Game/Weapons/WeaponPickups/' + kind, {'MyEquippable': ref(700)} | payload)

    def spike(self): return self.build()['spike']

    def test_carried_thrown_landed_and_taken_again(self):
        self.x.spawn(10, 700, self.BOMB)
        self.call(1000, 'BombPickedUpRPC', NewBombHolder=ref(100))
        self.call(2000, 'BombDroppedRPC', OldBombHolder=ref(100))
        self.pickup(2000, 800, 'EquippablePickupProjectile', v(0, 0, 100))
        self.x.export(2500, 800, '/Game/Weapons/WeaponPickups/EquippablePickupProjectile', {'ReplicatedMovement': {'location': v(1, 0, .5), 'rotation': None, 'linear_velocity': ZERO}})
        self.x.close(3000, 800)
        self.pickup(3000, 801, 'EquippableGroundPickup', v(200, 0, 0))
        self.x.close(4000, 801)
        self.call(4000, 'BombPickedUpRPC', NewBombHolder=ref(101))
        self.call(5000, 'BombCarrierKilledRPC', OldCarrier=ref(101))
        data = self.spike()
        self.assertEqual(data['carried'], [{'player': 0, 'start_ms': 1000, 'end_ms': 2000}, {'player': 1, 'start_ms': 4000, 'end_ms': 5000}])
        self.assertEqual(len(data['dropped']), 1)
        row = data['dropped'][0]
        self.assertEqual([row[key] for key in ('thrown_ms', 'start_ms', 'end_ms', 'landed', 'x', 'y', 'z', 'yaw')], [2000, 3000, 4000, True, 200, 0, 0, 90])
        self.assertEqual(row['flight'], [[2000, 0, 0, 100, 90, 0], [2500, 100, 0, 50, 0, 0]])

    def test_plant_cancelled_then_completed_and_defused_on_the_second_try(self):
        self.x.spawn(10, 700, self.BOMB)
        self.call(1000, 'BombPickedUpRPC', NewBombHolder=ref(100))
        self.call(5000, 'BombPlantStartRPC', Planter=ref(100))
        self.call(6000, 'BombPlantCancelRPC')
        self.call(7000, 'BombPlantStartRPC', Planter=ref(100), PlantSite=1)
        self.x.close(11_000, 700)      # the carried spike goes in the same millisecond, before the call
        self.call(11_000, 'BombPlantedRPC', BombPlanter=ref(100), PlantLocation=v(1, 2, 3), PlantSite=1)
        self.x.spawn(11_000, 900, '/Game/GameModes/Bomb/TimedBomb', v(1, 2, 3), {'pitch': 0, 'yaw': 45, 'roll': 0})
        self.call(12_000, 'BombDefuseStartRPC', Defuser=ref(101))
        self.call(15_500, 'BombDefuseCheckpointReachedRPC', CheckpointNumber=1)
        self.call(16_000, 'BombDefuseStopRPC')
        self.call(17_000, 'BombDefuseStartRPC', Defuser=ref(101))
        self.call(20_500, 'BombDefusedRPC', DefusingCharacter=ref(101))
        self.call(20_500, 'BombDefuseStopRPC')
        data = self.spike()
        self.assertEqual([(row['start_ms'], row['end_ms'], row['site'], row['completed'], row['x'], row['yaw']) for row in data['plants']],
                         [(5000, 6000, 'A', False, None, None), (7000, 11_000, 'B', True, 1, 45)])
        self.assertEqual(data['defuses'], [{'player': 1, 'creature_guid': None, 'start_ms': 12_000, 'half_ms': 15_500, 'end_ms': 16_000, 'completed': False},
                                           {'player': 1, 'creature_guid': None, 'start_ms': 17_000, 'half_ms': None, 'end_ms': 20_500, 'completed': True}])
        self.assertEqual(data['carried'], [{'player': 0, 'start_ms': 1000, 'end_ms': 11_000}])

    def test_a_creature_that_defuses_counts_for_its_player_and_an_explosion_has_its_place(self):
        self.x.spawn(100, 500, SKILL + 'Pawn_Helper')
        self.x.export(100, 500, 'X', {'Instigator': ref(101)})
        self.call(2000, 'BombPlantedRPC', BombPlanter=ref(100), PlantLocation=v(1, 2, 3), PlantSite=2)
        self.call(3000, 'BombDefuseStartRPC', Defuser=ref(500))
        self.call(4000, 'BombExplodedRPC', PlantSite=2)
        self.x.spawn(4005, 901, '/Game/GameModes/Bomb/BombDetonationActor_TwoStage', v(1, 2, 13))
        data = self.spike()
        self.assertEqual([(row['player'], row['creature_guid'], row['completed'], row['end_ms']) for row in data['defuses']], [(1, 500, False, 4000)])
        self.assertEqual((data['plants'][0]['start_ms'], data['plants'][0]['site']), (None, 'C'))
        self.assertEqual(data['exploded'], [{'time_ms': 4000, 'x': 1, 'y': 2, 'z': 13}])


class BlindTests(LayerCase):
    def flash(self, time, target, key, seconds=1.5):
        self.x.row('valorant_flash_player_hit', time, None, target_character_net_guid=target, target_subject='not-for-the-file', causing_actor_net_guid=500,
                   flash_kind='fixture_flash', blind_id=key, initial_duration_seconds=seconds)

    def near(self, time, target, effect, seconds=None):
        self.x.row('valorant_nearsight_player_hit', time, None, target_character_net_guid=target, nearsight_actor_net_guid=501,
                   nearsight_kind=None, effect_id=effect, configured_duration_seconds=seconds, duration_until_removed=seconds is None)

    def test_ends_are_recorded_or_the_recorded_duration(self):
        self.x.spawn(900, 500, SKILL + 'Projectile_Flash'); self.x.export(900, 500, 'X', {'Instigator': ref(101)})
        self.x.spawn(900, 501, SKILL + 'Projectile_Near')
        self.x.spawn(900, 502, SKILL + 'Pawn_Decoy')
        blinds = lambda time, *keys: self.x.export(time, 100, '/Script/ShooterGame.BlindManagerComponent', {'ActiveBlinds': [{'BlindId': key} for key in keys]}, is_actor=False)
        self.flash(1000, 100, 1); blinds(1000, 1); blinds(2000, 2); blinds(2500)
        self.flash(5000, 100, 7, 2)
        self.flash(5000, 502, 8)
        self.near(6000, 101, 40); self.x.row('valorant_nearsight_player_effect_ended', 6700, None, effect_id=40, applied_time_ms=6000, target_character_net_guid=101, nearsight_actor_net_guid=501)
        self.near(7000, 101, 41); self.x.close(7400, 501)
        self.x.row('valorant_nearsight_player_effect_ended', 8500, None, effect_id=42, applied_time_ms=8000, target_character_net_guid=101, nearsight_actor_net_guid=501)
        data = self.build()['blinds']
        self.assertEqual([(row['player'], row['start_ms'], row['end_ms'], row['kind'], row['end_basis'], row['by_player']) for row in data['blinds']], [
            (0, 1000, 2000, 'flash', 'recorded_end', 1), (0, 5000, 7000, 'flash', 'recorded_duration', 1),
            (1, 6000, 6700, 'nearsight', 'recorded_end', None), (1, 7000, 7400, 'nearsight', 'causing_actor_closed', None), (1, 8000, 8500, 'nearsight', 'recorded_end', None)])
        self.assertEqual(data['blinds'][0]['actor_class'], SKILL + 'Projectile_Flash')
        self.assertNotIn('not-for-the-file', json.dumps(data))


class WorldEffectTests(LayerCase):
    BOOM = '/Game/Characters/Fixture/S0/Ability_Q/FXC_Fixture_Boom'

    def test_plays_carry_place_owner_and_end_and_players_are_not_repeated(self):
        self.x.spawn(1000, 500, SKILL + 'Projectile_A', v(100, 0, 0)); self.x.export(1000, 500, 'X', {'Instigator': ref(101)})
        self.x.flies(1500, 500, v(3, 0, 0))
        self.x.rpc(1500, 500, 'MulticastPlayOneShotEffect', play(self.BOOM, Translation=ZERO, AllianceFilter='alliance_ally'))
        self.x.rpc(1500, 500, 'MulticastPlayContinuousEffect', play(self.BOOM, effect=3, Translation=v(0, 0, 20)))
        self.x.rpc(1700, 500, 'MulticastStopContinuousEffect', {'EffectId': 3, 'SourceId': 'S'})
        self.x.rpc(1500, 500, 'MulticastPlayContinuousEffect', play(self.BOOM, effect=4))
        self.x.rpc(1600, 100, 'MulticastPlayOneShotEffect', play(self.BOOM))
        self.x.rpc(1800, 500, 'MulticastStopProjectile', None)
        self.x.close(1900, 500)
        self.x.rpc(1950, 555, 'MulticastPlayOneShotEffect', play(self.BOOM))
        data = self.build()['world_effects']
        shown = [{key: row.get(key) for key in ('play', 'start_ms', 'end_ms', 'stopped', 'x', 'position_basis', 'player', 'offset_cm', 'alliance')} for row in data['effects']]
        base = {'start_ms': 1500, 'x': 300, 'position_basis': 'recorded_motion', 'player': 1, 'offset_cm': None, 'alliance': None}
        self.assertEqual(shown, [base | {'play': 'one_shot', 'end_ms': None, 'stopped': False, 'alliance': 'alliance_ally'},
                                 base | {'play': 'continuous', 'end_ms': 1700, 'stopped': True, 'offset_cm': [0, 0, 20]},
                                 base | {'play': 'continuous', 'end_ms': 1900, 'stopped': False}])
        self.assertEqual(data['projectile_stops'], [{'actor_guid': 500, 'class_path': SKILL + 'Projectile_A', 'time_ms': 1800, 'x': 300, 'y': 0, 'z': 0, 'position_basis': 'recorded_motion'}])
        self.assertEqual(data['left_out'], {'actor_not_recorded': 1})


class GroundPatchTests(LayerCase):
    FIRE, SLOW = SKILL + 'Patch_Fixture_Fire', SKILL + 'Patch_Fixture_Slow'

    @staticmethod
    def tile(key, x, distance=1.0, corners=4, edges=((1, 2),)):
        square = [v(x, 0, 5), v(x + 160, 0, 5), v(x + 160, 160, 6.25), v(x, 160, 5)][:corners]
        return {'ReplicationKey': key, 'Status': 1, 'IsActive': False, 'X': x // 160, 'Y': 0, 'TravelDistance': distance, 'Floor': 5, 'Ceiling': 51,
                'ConvexHullPoints': [{'Point': point} for point in square], 'ConvexHullCeilings': [{'Value': 51}] * corners,
                'ConvexHullTravelDistances': [{'Value': index / 2} for index in range(corners)], 'ExteriorSegments': [{'Begin': a, 'End': b} for a, b in edges]}

    @staticmethod
    def delta(*updates, gone=()): return {'FragmentDelta': {'ArrayKey': 1, 'BaseKey': 0, 'DeletedIds': list(gone), 'Updates': list(updates)}}

    def test_tiles_come_in_pieces_and_the_last_word_counts(self):
        self.x.spawn(1000, 500, self.FIRE, v(10, 20, 5)); self.x.export(1000, 500, 'X', {'Instigator': ref(101)})
        self.x.rpc(1015, 500, 'FragmentInfo', self.delta(self.tile(0, 0), self.tile(1, 160), self.tile(9, 480)))
        self.x.export(1040, 500, '/Script/DynamicVolume.GroundVolumeComponent', {'FinalCount': 3} | self.delta(self.tile(1, 160, 2.5), self.tile(2, 320), gone=[9]), is_actor=False)
        self.x.rpc(9000, 500, 'BeginFadeOut', None); self.x.close(12_000, 500)
        self.x.spawn(20_000, 500, self.FIRE, v(0, 0, 0)); self.x.rpc(20_010, 500, 'FragmentInfo', self.delta(self.tile(0, 0)))
        fire, again = self.build()['ground_patches']['patches']
        self.assertEqual({key: fire[key] for key in ('class_path', 'player', 'x', 'start_ms', 'end_ms', 'fade_ms', 'cells')},
                         {'class_path': self.FIRE, 'player': 1, 'x': 10, 'start_ms': 1000, 'end_ms': 12_000, 'fade_ms': 9000, 'cells': []})
        self.assertEqual([(tile['x'], tile['time_ms'], tile['distance']) for tile in fire['tiles']], [(0, 1015, 1), (1, 1015, 2.5), (2, 1040, 1)])
        self.assertEqual((fire['tiles'][0]['corners'][2], fire['tiles'][0]['edges']), ([160, 160, 6.25, 51, 1], [[1, 2]]))
        self.assertEqual((again['end_ms'], again['fade_ms'], len(again['tiles'])), (60_000, None, 1))
        self.assertEqual(self.receipt['layers']['ground_patches']['counts'], {'patches': 2, 'tiles': 4})

    def test_a_slow_records_a_grid(self):
        def node(status, distance=1, floor=400): return {'Status': status, 'Distance': distance, 'FloorZ': floor, 'CeilingZ': floor + 60, 'EdgePoint': False, 'Normal': v(0, 0, 1)}
        self.x.spawn(1000, 500, self.SLOW, v(10, 20, 400))
        self.x.rpc(1016, 500, 'NetMulticastUpdateNodeGrid', {'IsValid': True, 'LineSize': 2, 'MinX': -1, 'MinY': 0, 'MaxX': 0, 'MaxY': 1, 'Nodes': [node(4, 3.4e38), node(3, 0), node(2), node(0)]})
        self.x.rpc(7000, 500, 'MulticastBeginDissipate', None); self.x.close(8000, 500)
        patch, = self.build()['ground_patches']['patches']
        self.assertEqual((patch['cells'], patch['tiles'], patch['fade_ms']), ([[0, 0, 400, 460, 0, 3, 0, 0, 1], [-1, 1, 400, 460, 1, 2, 0, 0, 1]], [], 7000))

    def test_a_tile_that_makes_no_sense_costs_only_itself(self):
        self.x.spawn(1000, 500, self.FIRE)
        self.x.rpc(1015, 500, 'FragmentInfo', self.delta(self.tile(0, 0, corners=2, edges=()), self.tile(1, 160, edges=((0, 4),)), self.tile(2, 320)))
        self.x.rpc(1015, 501, 'FragmentInfo', self.delta(self.tile(0, 0)))
        data = self.build()['ground_patches']
        self.assertEqual((len(data['patches'][0]['tiles']), data['left_out']), (1, {'actor_not_recorded': 1, 'tile_not_readable': 2}))


class WallTests(LayerCase):
    SCREEN, FLAME, THROWN = SKILL + 'GameObject_Fixture_E_SmokeScreenManager', SKILL + 'GameObject_Fixture_Q_FlameWallManager', SKILL + 'Projectile_Fixture_Q_FlameWall'

    def lay(self, time, actor, *at): return self.x.rpc(time, actor, 'MulticastAddSmokeScreenPoint', {'Translation': v(*at), 'ProjectileLocation': v(0, 0, 900)})

    def test_a_screen_stands_on_its_recorded_points_and_is_switched(self):
        self.x.spawn(1000, 500, self.SCREEN, v(10, 20, 5)); self.x.export(1000, 500, 'X', {'Instigator': ref(101)})
        for index in range(3): self.lay(1040 + 40 * index, 500, 200 * index, 0, 5)
        self.lay(1160, 500, 400, 0, 5)
        self.x.export(2000, 500, 'X', {'WallActivated': True}); self.x.export(9000, 500, 'X', {'WallActivated': False, 'CurrentFuelLevel': 1})
        for index in range(2): self.lay(20_000 + 40 * index, 500, 0, 200 * index, 7)
        self.x.export(21_000, 500, 'X', {'WallActivated': True}); self.x.close(30_000, 500)
        first, again = self.build()['walls']['walls']
        self.assertEqual(first, {'actor_guid': 500, 'class_path': self.SCREEN, 'player': 1, 'start_ms': 1040, 'end_ms': 20_000, 'source': 'points',
                                 'points': [[1040, 0, 0, 5], [1080, 200, 0, 5], [1120, 400, 0, 5]], 'up': [[2000, True], [9000, False]]})
        self.assertEqual((again['points'], again['end_ms'], again['up']), ([[20_000, 0, 0, 7], [20_040, 0, 200, 7]], 30_000, [[21_000, True]]))
        self.assertEqual(self.receipt['layers']['walls']['counts'], {'walls': 2, 'points': 5})

    def test_a_flame_follows_what_its_owner_threw(self):
        for number, owner in ((500, 101), (600, 102)):
            self.x.spawn(1000, number, self.THROWN, v(1000, number, 300), None, v(3000, 0, 0)); self.x.export(1000, number, 'X', {'Instigator': ref(owner)})
            for step in range(1, 6): self.x.flies(1000 + 20 * step, number, v(10 + .6 * step, number / 100, 3), v(3000, 0, 0))
        self.x.spawn(1000, 501, self.FLAME, v(980, 500, 300)); self.x.export(1000, 501, 'X', {'Instigator': ref(101)}); self.x.close(12_000, 501)
        wall, = self.build()['walls']['walls']
        self.assertEqual((wall['source'], wall['start_ms'], wall['end_ms'], wall['up']), ('flight', 1000, 12_000, []))
        self.assertEqual(wall['points'], [[1000, 1000, 500, 300], [1040, 1120, 500, 300], [1080, 1240, 500, 300], [1100, 1300, 500, 300]])

    def test_a_tunnel_follows_what_laid_it_and_not_the_copy_that_is_only_seen(self):
        for number, name in ((500, 'Projectile_Fixture_C_Tunnel'), (600, 'Projectile_Fixture_C_Tunnel_Cosmetic')):
            self.x.spawn(1000, number, SKILL + name, v(1000, 500, 300), None, v(3000, 0, 0)); self.x.export(1000, number, 'X', {'Instigator': ref(101)})
            for step in range(1, 6): self.x.flies(1000 + 20 * step, number, v(10 + .6 * step, 5, 3), v(3000, 0, 0))
        self.x.spawn(1000, 501, SKILL + 'GameObject_Fixture_4_Tunnel', v(980, 500, 300)); self.x.export(1000, 501, 'X', {'Instigator': ref(101)}); self.x.close(8000, 501)
        wall, = self.build()['walls']['walls']
        self.assertEqual((wall['source'], wall['end_ms'], wall['points'][0], wall['points'][-1]), ('flight', 8000, [1000, 1000, 500, 300], [1100, 1300, 500, 300]))

    def unnamed(self, *thrown):
        for number, owner in thrown:
            self.x.spawn(1000, number, self.THROWN, v(1000, number, 300), None, v(3000, 0, 0)); self.x.export(1000, number, 'X', {'Instigator': ref(owner)})
            for step in range(1, 6): self.x.flies(1000 + 20 * step, number, v(10 + .6 * step, number / 100, 3), v(3000, 0, 0))
        self.x.spawn(1000, 501, self.FLAME, v(980, 500, 300)); self.x.close(12_000, 501); return self.build()

    def test_a_flame_nobody_is_named_for_follows_the_only_one_thrown_then(self):
        wall, = self.unnamed((500, 101))['walls']['walls']; self.assertEqual((wall['player'], wall['source'], len(wall['points'])), (1, 'flight', 4))

    def test_whose_flame_it_is_cannot_be_told_when_two_are_thrown_at_once(self):
        self.assertNotIn('walls', self.unnamed((500, 101), (600, 102))); self.assertEqual(self.receipt['layers']['walls']['left_out'], {'wall_without_a_recorded_line': 1})

    def test_a_wall_without_a_line_costs_only_itself(self):
        self.x.spawn(1000, 501, self.FLAME); self.lay(1000, 999, 0, 0, 0)
        self.x.spawn(2000, 502, self.SCREEN)
        for index in range(2): self.lay(2040 + index, 502, 200 * index, 0, 5)
        data = self.build()['walls']
        self.assertEqual(([wall['actor_guid'] for wall in data['walls']], data['left_out']), ([502], {'actor_not_recorded': 1, 'wall_without_a_recorded_line': 1}))


class MapObjectTests(LayerCase):
    ORB, WALL = '/Game/GameObjects/CollectibleOrbs/UltPointOrb', '/Game/Environment/Fixture/Breakables/BP_Breakable_Fixture'

    def test_orbs_say_when_they_were_taken_or_cleared(self):
        self.x.match['rounds'][0]['end_phase_ms'] = 25_000
        self.x.match['spike_plants'] = [{'time_ms': 20_000}]
        for actor, end in ((500, 9000), (501, 12_000), (502, 20_000), (503, 24_990), (504, None)):
            self.x.spawn(5000, actor, self.ORB, v(actor, 0, 0))
            if end: self.x.close(end, actor)
        self.x.rpc(9000, 36, 'OrbPickedUpRPC', {'CollectableOrb': ref(500), 'OrbGatherer': ref(101)})
        orbs = self.build()['map_objects']['orbs']
        self.assertEqual([(row['picked_up_ms'], row['pickup_basis'], row['player']) for row in orbs],
                         [(9000, 'recorded_call', 1), (12_000, 'orb_gone_during_round', None)] + [(None, None, None)] * 3)
        self.assertEqual(self.receipt['layers']['map_objects']['counts']['orbs_picked_up'], 2)

    def test_a_wall_is_broken_only_when_it_goes_during_a_round(self):
        for actor, end in ((600, 10_000), (601, 30_000), (602, None)):
            self.x.spawn(100, actor, self.WALL, v(1, 2, 3), {'pitch': 0, 'yaw': 90, 'roll': 0})
            if end: self.x.close(end, actor)
        walls = self.build()['map_objects']['walls']
        self.assertEqual([(row['broken_ms'], row['end_ms'], row['yaw']) for row in walls], [(10_000, 10_000, 90), (None, 30_000, 90), (None, 60_000, 90)])

    def level(self, actor, name): self.x.spawn(100, actor, None, None)['actor_path'] = name

    def test_a_wall_of_the_level_breaks_and_is_whole_again(self):
        self.level(610, 'FixtureWall_2'); self.level(611, 'FixtureBox_1')
        def life(time, call, key, delta, left, actor=610):
            self.x.rpc(time, actor, call, {key: [{'DeltaLife': delta, 'LifeResult': left, 'ChangedComponent': ref(5, '/Game/Maps/Fixture/Fixture_Play.Fixture_Play:PersistentLevel.X.Health')}]})
        life(1000, 'MulticastNotifyDamage_Point', 'LifeChangeEvents', -40, 80)
        life(2000, 'MulticastNotifyDamage_Base', 'LifeChangeEvents', -80, 0)
        life(2100, 'MulticastNotifyDamage_Base', 'LifeChangeEvents', -1, 0)
        life(2200, 'MulticastNotifyDamage_Point', 'LifeChangeEvents', 0, 0, actor=611)
        life(30_000, 'MulticastNotifyHeal', 'LifeChanges', 120, 120)
        life(40_000, 'MulticastNotifyDamage_Point', 'LifeChangeEvents', -120, 0)
        walls = self.build()['map_objects']['walls']
        self.assertEqual([{key: row[key] for key in ('actor_guid', 'actor_name', 'level', 'breaks', 'x', 'class_path')} for row in walls],
                         [{'actor_guid': 610, 'actor_name': 'FixtureWall_2', 'level': '/Game/Maps/Fixture/Fixture_Play', 'breaks': [[2000, 30_000], [40_000, None]], 'x': None, 'class_path': None}])

    def test_a_moving_door_is_known_by_its_effect(self):
        self.level(620, 'FixtureLift_1')
        for time, effect in ((1000, 3), (5000, 4)): self.x.rpc(time, 620, 'MulticastPlayContinuousEffect', play('/Game/Environment/Fixture/SlidingDoor/FXC_Lift_Movement', effect=effect))
        self.x.rpc(2500, 620, 'MulticastStopContinuousEffect', {'EffectId': 3, 'SourceId': 'S'})
        self.x.rpc(6000, 620, 'MulticastPlayContinuousEffect', play('/Game/Environment/Fixture/FXC_Lamp', effect=5))
        self.assertEqual([(row['actor_name'], row['moves']) for row in self.build()['map_objects']['doors']], [('FixtureLift_1', [[1000, 2500], [5000, None]])])

    def test_a_door_is_listed_only_with_recorded_changes(self):
        for actor in (700, 701): self.x.spawn(100, actor, None)['actor_path'] = f'TimedDoor_{actor}'
        self.x.export(200, 700, '/Script/Fixture.EffectManagerComponent', {})
        self.x.export(250, 100, '/Script/Fixture.UnrelatedComponent', {'Unrelated': True})
        self.x.export(5000, 701, '/Game/Fixture/Door.Door_C', {'IsOpen': True, 'Mover': ref(3)})
        self.x.export(5500, 701, '/Game/Fixture/Door.Door_C', {'IsOpen': False, 'Instigator': ref(100)})
        self.assertEqual([(row['actor_guid'], row['changes']) for row in self.build()['map_objects']['doors']],
                         [(701, [{'time_ms': 5000, 'part': 'Door', 'values': {'IsOpen': True}},
                                 {'time_ms': 5500, 'part': 'Door', 'values': {'IsOpen': False}}])])


class MovementSoundTests(LayerCase):
    def step(self, time, actor, kind='footstep', surface=1, **more):
        return self.x.row('valorant_footstep_received', time, None, **{'character_net_guid': actor, 'kind': kind, 'surface': surface, 'location': v(10.4, -20.6, 3)} | more)

    def test_rows_are_recorded_events_in_time_order(self):
        self.step(500, 101); self.step(20, 100, 'jump_launch', 6); self.step(300, 100, 'jump_land', 6)
        layer = self.build()['movement_sounds']
        self.assertEqual(layer['rows'], [[20, 0, 1, 6, 10, -21, 3], [300, 0, 2, 6, 10, -21, 3], [500, 1, 0, 1, 10, -21, 3]])
        self.assertEqual(self.receipt['layers']['movement_sounds']['counts'], {'footstep': 1, 'jump_launch': 1, 'jump_land': 1})

    def test_later_pawn_belongs_to_its_player_only_while_it_lives(self):
        self.x.match['players'][0]['actor_generations'] = [{'character_guid': 100, 'start_ms': 0, 'end_ms': 400}, {'character_guid': 900, 'start_ms': 600, 'end_ms': 60_000}]
        self.step(700, 900); self.step(500, 900)
        layer = self.build()['movement_sounds']
        self.assertEqual([row[:3] for row in layer['rows']], [[700, 0, 0]]); self.assertEqual(layer['left_out'], {'outside_life': 1})

    def test_damaged_repeated_and_foreign_rows_cost_only_themselves(self):
        self.step(500, 101); self.step(500, 101); self.step(510, 7777); self.step(520, 101, location=None); self.step(530, 101, 'swim'); self.step(540, 101, surface=None)
        layer = self.build()['movement_sounds']
        self.assertEqual([(row[0], row[3]) for row in layer['rows']], [(500, 1), (540, -1)])
        self.assertEqual(layer['left_out'], {'no_player': 1, 'repeated': 1, 'row_not_readable': 2})

    def test_a_replay_without_steps_has_no_layer_and_a_shuffled_one_is_refused(self):
        self.build(); self.assertNotIn('file', self.receipt['layers']['movement_sounds'])
        self.x = Export(); self.step(500, 101); self.step(20, 100); self.folder = tempfile.TemporaryDirectory(); self.addCleanup(self.folder.cleanup); self.build()
        path, match = Path(self.folder.name) / 'out/movement-sounds.json', self.x.match
        path.write_text(json.dumps(self.data['movement_sounds'] | {'rows': self.data['movement_sounds']['rows'][::-1]}))
        with self.assertRaises(ValueError): layers.validate_layer('movement_sounds', path, match, layers.sha(Path(self.folder.name) / 'match-data.json'))


class VoiceLineTests(LayerCase):
    def say(self, time, actor, event='/Game/Audio/Play_VO_Made_Up.Play_VO_Made_Up', call='TriggerVOLineToAll', component='AudMadeVOComponent', **payload):
        self.x.rpc(time, actor, call, {'Event': ref(9, event), 'Component': component} | payload, '/Game/Audio/VOComponent/' + component)

    def test_a_line_names_its_sound_its_speaker_and_who_hears_it(self):
        self.say(500, 101, ToSelf=True, ToAllies=True, StartRange=2500.0, InitialDelay=0.25); self.say(600, 100, 'Play_VO_Other', 'TriggerVOLineToTeam', ToAllies=True)
        layer = self.build()['voice_lines']; first, second = layer['lines']
        self.assertEqual(first, {'time_ms': 500, 'event': 'Play_VO_Made_Up', 'player': 1, 'announcer': None, 'self': True, 'allies': True, 'enemies': False, 'range_cm': 2500.0, 'delay_ms': 250})
        self.assertEqual((second['event'], second['player'], second['self'], second['range_cm']), ('Play_VO_Other', 0, False, None))
        self.assertEqual(self.receipt['layers']['voice_lines']['counts'], {'agent_lines': 2, 'announcer_lines': 0, 'beeps': 0})

    def test_each_side_has_its_announcer(self):
        for time, name in ((500, 'AttackerAnnouncer'), (510, 'DefenderAnnouncer'), (520, 'AnnouncerVOComponent')): self.say(time, 5, component=name, ToSelf=True)
        self.assertEqual([(row['announcer'], row['player']) for row in self.build()['voice_lines']['lines']], [('attackers', None), ('defenders', None), ('all', None)])

    def test_lines_that_cannot_be_placed_are_counted(self):
        self.say(500, 7777); self.say(510, 101, None); self.say(520, 101, 'C:/x y'); self.say(530, 101, ToSpecificAllies=True); self.say(540, 101, InitialDelay='soon'); self.say(550, 101)
        layer = self.build()['voice_lines']; self.assertEqual([row['time_ms'] for row in layer['lines']], [550])
        self.assertEqual(layer['left_out'], {'only_some_players': 1, 'row_not_readable': 1, 'sound_not_named': 2, 'speaker_not_known': 1})

    def test_the_beat_of_the_spike_is_kept_with_its_place(self):
        self.x.spawn(400, 900, '/Game/GameModes/Bomb/TimedBomb', v(1, 2, 3))
        for time, payload in ((500, {}), (600, {'BombTickState': 1}), (700, {'BombTickState': 9})): self.x.rpc(time, 900, 'MulticastBeep', payload, '/Game/GameModes/Bomb/TimedBomb.TimedBomb_C')
        layer = self.build()['voice_lines']; self.assertEqual([(row['time_ms'], row['state'], row['x']) for row in layer['beeps']], [(500, 0, 1), (600, 1, 1)]); self.assertEqual(layer['left_out'], {'beat_not_known': 1})


class ValidationTests(LayerCase):
    def test_a_written_layer_counts_the_same_and_belongs_to_its_match(self):
        self.x.spawn(5000, 500, MapObjectTests.ORB, v(1, 2, 3))
        self.build()
        path, match = Path(self.folder.name) / 'out/map-objects.json', self.x.match
        key = self.receipt['source_match_sha256']
        self.assertEqual(layers.validate_layer('map_objects', path, match, key), self.receipt['layers']['map_objects']['counts'])
        for other, sha in ((match | {'duration_ms': 1}, key), (match, 'c' * 64)):
            with self.assertRaisesRegex(ValueError, 'another match'): layers.validate_layer('map_objects', path, other, sha)
        path.write_text(json.dumps(self.data['map_objects'] | {'orbs': []}))
        with self.assertRaisesRegex(ValueError, 'empty'): layers.validate_layer('map_objects', path, match, key)

    def test_every_layer_has_its_own_name_and_place(self):
        for field in ('name', 'file', 'pack', 'schema'):
            self.assertEqual(len({getattr(layer, field) for layer in layers.LAYERS}), 12, field)


if __name__ == "__main__": unittest.main()
