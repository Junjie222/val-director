"""Reduce the recorded extras of a completed replay export to small optional layers.

One pass over events and one over movement feed every layer in this file. Each layer is
reduced on its own: an odd row is dropped with a count, and a layer that cannot be reduced
is withheld with its reason while the others are still written. Nothing is guessed: a value
the replay does not hold is null or its row is absent, and each file says what it rests on.
No player names, account ids or other identities are written.
"""
# Embedded Python does not add a script directory to its isolated search path.
import sys as _sys
from pathlib import Path as _Path
_sys.path.insert(0, str(_Path(__file__).resolve().parent))

import argparse
import bisect
import collections
import gzip
import hashlib
import json
import math
import re
from pathlib import Path

from build_stream_match import Budget, MAX_LINE, load, need, sha, source_stream
from build_stream_recorded_effects import recorded_package, roster_owners

MANIFEST_SCHEMA = 'mvm-replay-layers-manifest-1'
STREAM_LIMIT = 8 << 30
REDUCED, EMPTY, WITHHELD = 'reduced', 'empty', 'withheld'
ODD = (KeyError, TypeError, ValueError, AttributeError, IndexError, OverflowError)
EFFECT_RPCS = ('MulticastPlayContinuousEffect', 'MulticastPlayOneShotEffect', 'MulticastStopContinuousEffect')
ACTOR_GUID_RE = re.compile(rb'"actor_net_guid"\s*:\s*(\d+)')


def guid(value):
    value = value.get('net_guid') if isinstance(value, dict) else value
    return value if type(value) is int and 0 < value < 2**31 else 0


def number(value):
    if type(value) not in (int, float) or not math.isfinite(value) or abs(value) > 1e9:
        raise ValueError('not a finite number')
    return value


def xyz(value, scale=1):
    return tuple(number(value[axis]) * scale for axis in 'xyz')


def angle(value):
    return round((number(value) + 180) % 360 - 180, 3)


def turn(value):
    """Rotation as (yaw, pitch). The network leaves a rotation out when it is zero."""
    return (0.0, 0.0) if value is None else (angle(value['yaw']), angle(value['pitch']))


def cm(point):
    return [round(value, 2) for value in point]


def at(point):
    return dict(zip('xyz', cm(point))) if point else dict.fromkeys('xyz')


def leaf(path):
    return path.rsplit('/', 1)[-1].split('.')[0]


class Actor:
    """One recorded lifetime of one actor."""
    __slots__ = ('guid', 'time', 'packet', 'line', 'channel', 'path', 'static', 'location', 'rotation', 'scale', 'velocity', 'close')

    def __init__(self, row, line):
        self.guid, self.time, self.packet, self.line, self.channel = row['actor_net_guid'], row['time_ms'], row['packet_id'], line, row.get('channel')
        self.static = not row.get('replication_class_path')
        self.path = row.get('replication_class_path') or row.get('actor_path') or (row.get('archetype_path') or '').replace('Default__', '')
        self.location = xyz(row['location']) if row.get('location') else None
        self.rotation, self.scale, self.velocity = row.get('rotation'), row.get('scale'), row.get('velocity')
        self.close = None

    def end(self, duration):
        return self.close[0] if self.close else duration


class World:
    """Who is who: actor lifetimes, the roster, and which player stands behind a creature."""
    NEEDLES = (b'"actor_spawned"', b'"actor_closed"', b'"Instigator"', b'CurrentEquippable')

    def __init__(self, match):
        self.match, self.duration, self.replay = match, match['duration_ms'], match['source_replay_sha256']
        _, _, self.native = roster_owners(match)
        self.primary = {player['index']: player['character_guid'] for player in match['players']}
        self.possessed = [(begin, end, pawn, player['index']) for player in match['players']
                          for begin, end, pawn, *_ in player.get('possessing_other_pawn') or []]
        self.turns = [row[key] for row in match.get('rounds') or [] for key in ('start_ms', 'end_phase_ms') if row.get(key) is not None]
        self.planted = [row['time_ms'] for row in match.get('spike_plants') or []]
        self.actors, self.instigators, self.held = {}, {}, collections.defaultdict(list)
        self.tracks = {}
        self.door_guids = set()

    def observe(self, row, line):
        kind, actor = row['type'], guid(row.get('actor_net_guid'))
        if kind == 'actor_spawned':
            if actor:
                life = Actor(row, line)
                self.actors.setdefault(actor, []).append(life)
                if life.static and 'Door' in leaf(life.path): self.door_guids.add(actor)
                else: self.door_guids.discard(actor)
        elif kind == 'actor_closed':
            lives = self.actors.get(actor)
            if lives and lives[-1].close is None:
                lives[-1].close = (row['time_ms'], row['packet_id'], line)
        elif kind == 'export_group_received':
            payload = row.get('payload') or {}
            if row.get('is_actor') and guid(payload.get('Instigator')):
                self.instigators.setdefault(actor, guid(payload['Instigator']))
            if 'AresInventory' in (row.get('export_group_path') or ''):
                for field in ('CurrentEquippable', 'NewCurrentEquippable'):
                    if field in payload:
                        self.held[guid(payload.get('Character')) or actor].append((row['time_ms'], guid(payload[field])))
                        break

    def actor(self, key, time=None):
        lives = self.actors.get(key) or [None]
        return next((life for life in reversed(lives) if life and (time is None or life.time <= time)), lives[0])

    def path(self, key, time=None):
        found = self.actor(key, time)
        return found.path if found else ''

    def player_of(self, key, time):
        """(player index, creature guid): the creature is set when the player acted through another pawn."""
        origin = key
        for _ in range(5):
            if key in self.native:
                return self.native[key].player, origin if origin != key else None
            holders = {player for begin, end, pawn, player in self.possessed if pawn == key and begin <= time <= end}
            if len(holders) == 1:
                return holders.pop(), origin
            key = self.instigators.get(key, 0)
        return None, origin

    def holding(self, pawn, time):
        rows = self.held.get(pawn) or []
        index = bisect.bisect_right(rows, time, key=lambda row: row[0])
        return rows[index - 1][1] if index else 0

    def position(self, key, time):
        """Where an actor was, and what that rests on."""
        track = self.tracks.get(key)
        if track and track[0][0] <= time:
            row = track[bisect.bisect_right(track, time, key=lambda item: item[0]) - 1]
            return row[1:4], 'recorded_motion'
        found = self.actor(key, time)
        return (found.location, 'recorded_spawn') if found and found.location else (None, 'not_recorded')

    def cleared(self, time, *others, reach=250):
        """Whether the game itself clears the map then: a round starts or is decided, or one of the other moments."""
        return any(abs(time - turn) <= reach for turn in (*self.turns, *others))


class Layer:
    """A layer sees the rows its needles name. `lost` counts what it had to leave out, by reason."""
    name = file = pack = schema = basis = ''  # `pack` is the file's place in a replay pack
    MATCH_KEY = 'source_match_sha256'
    LIMIT = (16 << 20) - 1  # what the app reads of one file
    NEEDLES = ()

    def __init__(self, world):
        self.world, self.lost = world, collections.Counter()

    def observe(self, row, line): pass
    def reduce(self): raise NotImplementedError

    @staticmethod
    def count(data): raise NotImplementedError  # all zero: the replay holds nothing for this layer

    def finish(self):
        body = self.reduce()
        return {'schema': self.schema, 'source_replay_sha256': self.world.replay, 'duration_ms': self.world.duration,
                'basis': self.basis} | body | {'left_out': dict(sorted(self.lost.items()))}


class AbilityMotion(Layer):
    """Positions of every recorded creature and projectile, one row per change."""
    name, file, schema = 'ability_motion', 'ability-motion.json', 'mvm-ability-motion-2'
    pack = 'source-ability-motion/ability-motion.json'
    basis = ('Rows are [time_ms, x, y, z, yaw, pitch] in the replay\'s centimetres and degrees. Creatures come from their movement '
             'updates, projectiles from ReplicatedMovement after their spawn; the unit of the latter is checked against the spawn. A '
             'projectile the game sends its whole path for at the launch follows that path until it stops; its angles are null.')
    NEEDLES = (b'"ReplicatedMovement"', b'"MulticastSetPath"', b'"MulticastStopProjectile"')
    LIMIT = (32 << 20) - 1
    MAX_ROWS, SLACK_CM = 1_000_000, 300

    def __init__(self, world):
        super().__init__(world)
        self.moved, self.replicated, self.paths, self.stops, self.rows = {}, {}, {}, {}, 0

    def keep(self, store, actor, row):
        self.rows += 1
        need(self.rows <= self.MAX_ROWS, 'more recorded positions than one layer holds')
        track = store.setdefault(actor, [])
        if track and row[0] <= track[-1][0]:
            if row[0] == track[-1][0]: track[-1] = row
            else: self.lost['position_out_of_order'] += 1
        else:
            track.append(row)

    def follow(self, actor, launched, points):
        """The path the game worked out at the launch, in centimetres; a new one replaces what was still ahead."""
        if not actor: return
        rows = [(launched + round(number(point['ElapsedSeconds']) * 1000), *xyz(point['Location'])) for point in points]
        if len(rows) < 2 or rows[0][0] < launched or any(later[0] <= sooner[0] for sooner, later in zip(rows, rows[1:])):
            raise ValueError('not a path')
        self.rows += len(rows)
        need(self.rows <= self.MAX_ROWS, 'more recorded positions than one layer holds')
        self.paths[actor] = [row for row in self.paths.get(actor, ()) if row[0] < rows[0][0]] + rows

    def flown(self, actor):
        """That path until the projectile stopped or the replay ends."""
        rows, end = self.paths[actor], min(self.stops.get(actor, self.world.duration), self.world.duration)
        kept = [row for row in rows if row[0] <= end]
        if kept and len(kept) < len(rows) and kept[-1][0] < end:
            a, b = kept[-1], rows[len(kept)]
            share = (end - a[0]) / (b[0] - a[0])
            kept.append((end, *(p + (q - p) * share for p, q in zip(a[1:], b[1:]))))
        return [(row[0], *cm(row[1:]), None, None) for row in kept]

    def observe(self, row, line):
        name, actor = row.get('function_name'), guid(row.get('actor_net_guid'))
        if name == 'MulticastSetPath':
            return self.follow(actor, row['time_ms'], row['payload']['NetworkedProjectilePath'])
        if name == 'MulticastStopProjectile':
            self.stops.setdefault(actor, row['time_ms'])
            return
        movement = (row.get('payload') or {}).get('ReplicatedMovement')
        if not movement or not row.get('is_actor') or 'EquippablePickup' in self.world.path(actor):
            return
        speed = math.dist(xyz(movement['linear_velocity']), (0, 0, 0)) if movement.get('linear_velocity') else 0
        self.keep(self.replicated, actor, (row['time_ms'], *xyz(movement['location']), *turn(movement.get('rotation')), speed))

    def move(self, row):
        actor = guid(row.get('shooter_character_net_guid'))
        if actor and actor not in self.world.native:
            self.keep(self.moved, actor, (row['time_ms'], *xyz(row['position']), angle(row['yaw']), angle(row['pitch'])))

    def misses(self, actor, scale):
        """Centimetres by which the first position misses what the spawn allows."""
        first, spawn = self.replicated[actor][0], self.world.actor(actor)
        speed = max(first[6], math.dist(xyz(spawn.velocity), (0, 0, 0)) if spawn.velocity else 0)
        reach = self.SLACK_CM + 1.5 * speed * max(first[0] - spawn.time, 0) / 1000
        return max(math.dist([value * scale for value in first[1:4]], spawn.location) - reach, 0)

    def scales(self):
        votes = collections.defaultdict(collections.Counter)
        for actor in self.replicated:
            spawn = self.world.actor(actor)
            if spawn and spawn.location:
                fits = [scale for scale in (1, 100) if not self.misses(actor, scale)]
                votes[spawn.path][fits[0] if len(fits) == 1 else None] += 1
        # 100 is the unit of nearly every class; it also stands where both units fit (an actor at the origin).
        return {path: 1 if count[1] > count[100] else 100 for path, count in votes.items()}

    @staticmethod
    def thin(rows):
        """A resting actor keeps the first and last row of its rest."""
        return [row for index, row in enumerate(rows) if not 0 < index < len(rows) - 1 or
                row[1:] != rows[index - 1][1:] or row[1:] != rows[index + 1][1:]]

    @staticmethod
    def count(data):
        return {'tracks': len(data['tracks']), 'samples': sum(len(track['rows']) for track in data['tracks'])}

    def reduce(self):
        scales, tracks, units = self.scales(), [], collections.Counter()
        for actor in sorted(self.moved.keys() | self.replicated.keys() | self.paths.keys()):
            spawn = self.world.actor(actor)
            if not spawn or not spawn.path.startswith('/Game/') or len(self.world.actors[actor]) > 1:
                self.lost['actor_without_one_recorded_spawn'] += 1
                continue
            if actor in self.moved:
                source, rows = 'movement', [(row[0], *cm(row[1:4]), *row[4:6]) for row in self.moved[actor]]
            elif actor in self.paths:
                if spawn.location and math.dist(self.paths[actor][0][1:], spawn.location) > self.SLACK_CM:
                    self.lost['path_does_not_start_at_the_spawn'] += 1
                    continue
                source, rows = 'replicated_movement', self.flown(actor)
            else:
                if not spawn.location or self.misses(actor, scales[spawn.path]):
                    self.lost['position_does_not_fit_the_spawn_in_either_unit'] += 1
                    continue
                source, scale = 'replicated_movement', scales[spawn.path]
                units[scale] += 1
                rows = [(row[0], *cm([value * scale for value in row[1:4]]), *row[4:6]) for row in self.replicated[actor]]
                if spawn.time < rows[0][0]:
                    rows.insert(0, (spawn.time, *cm(spawn.location), *turn(spawn.rotation)))
            self.world.tracks[actor] = rows = self.thin(rows)
            tracks.append({'actor_guid': actor, 'class_path': spawn.path, 'source': source, 'rows': rows})
        return {'coordinates': 'ue_source_cm', 'units': {str(scale): count for scale, count in sorted(units.items())}, 'tracks': tracks}


class Deaths(Layer):
    """The animation and impact the game itself chose for each kill."""
    name, file, schema = 'deaths', 'death-data.json', 'mvm-death-data-1'
    pack = 'source-deaths/death-data.json'
    basis = 'Each row is the fatal damage call of one kill in the match data, found by its own line or, failing that, alone within 100 ms.'
    MATCH_KEY = 'match_data_sha256'
    NEEDLES = (b'"DamageKilledTarget":true',)
    REACH_MS = 100

    def __init__(self, world):
        super().__init__(world)
        self.fatal = collections.defaultdict(list)

    def observe(self, row, line):
        payload = row['payload']
        victim = guid(payload.get('Character')) or guid(row['actor_net_guid'])
        if victim in self.world.native:
            self.fatal[self.world.native[victim].player].append((row['time_ms'], line, row['packet_id'], payload))

    @staticmethod
    def vector(value):
        try: return list(xyz(value))
        except ODD: return None

    def record(self, index, kill, time, packet, payload):
        montage, regional = payload.get('DeathAnimMontage') or {}, payload.get('RegionalDamage')
        path, stamp = montage.get('path'), payload.get('NetTimestamp')
        path = path if isinstance(path, str) and path.startswith('/Game/') else None
        return {'kill_index': index, 'time_ms': kill['time_ms'], 'victim_player': kill['victim'], 'killer_player': kill['killer'],
                'victim_guid': self.world.primary[kill['victim']], 'killer_guid': self.world.primary[kill['killer']],
                'fatal_rpc_time_ms': time, 'packet_id': packet, 'montage_guid': guid(montage), 'montage_object_path': path,
                'regional': str(regional or '').removeprefix('regional_damage__') or None, 'bone': payload.get('DamagedBone'),
                'native_net_timestamp': stamp if type(stamp) in (int, float) else None,
                'damage_direction_ue': self.vector(payload.get('DamageDirection')),
                'damage_impact_cm_ue': self.vector(payload.get('DamageImpactLocation')),
                'damage_impact_normal_ue': self.vector(payload.get('DamageImpactNormal')),
                'exact_native_asset_match': bool(path and guid(montage)), 'provenance': {'status': 'recorded', 'candidate_count': 1}}

    @staticmethod
    def count(data):
        return {'recorded': len(data['records'])}

    def reduce(self):
        records, seen = [], set()
        for index, kill in enumerate(self.world.match['kills']):
            victim, killer, time = kill.get('victim'), kill.get('killer'), kill['time_ms']
            if victim not in self.world.primary or killer not in self.world.primary:
                self.lost['kill_without_a_known_killer'] += 1
                continue
            known = ((kill.get('evidence') or {}).get('fatal_damage') or {}).get('event_line')
            near = [row for row in self.fatal[victim] if abs(row[0] - time) <= self.REACH_MS]
            found = [row for row in near if row[1] == known] or near
            if len(found) != 1 or (victim, time) in seen:
                self.lost['no_fatal_damage_call_recorded' if not found else 'more_than_one_fatal_damage_call'] += 1
                continue
            seen.add((victim, time))
            records.append(self.record(index, kill, found[0][0], found[0][2], found[0][3]))
        return {'count': len(records), 'records': records}


class DroppedWeapons(Layer):
    """Guns on the ground or thrown: where, how long, and who held them last."""
    name, file, schema = 'dropped_weapons', 'dropped-weapons.json', 'mvm-dropped-weapons-1'
    pack = 'source-dropped-weapons/dropped-weapons.json'
    basis = 'Recorded pickup actors: spawn, ReplicatedMovement, the gun they hold and the last owner. The spike is in its own layer.'
    NEEDLES = (b'/WeaponPickups/Equippable',)
    KINDS = {'EquippableGroundPickup': 'ground', 'EquippablePickupProjectile': 'projectile'}
    ROTATION = ('pitch', 'yaw', 'roll')

    def __init__(self, world):
        super().__init__(world)
        self.rows = collections.defaultdict(list)

    def observe(self, row, line):
        if row['type'] == 'export_group_received' and row.get('is_actor') and row.get('payload'):
            self.rows[guid(row['actor_net_guid'])].append((row['time_ms'], row['packet_id'], line, row['payload']))

    @staticmethod
    def stamp(time, packet, line): return {'time_ms': time, 'packet_id': packet, 'source_index': line}

    def rotation(self, value): return {axis: number(value[axis]) for axis in self.ROTATION} if value else dict.fromkeys(self.ROTATION, 0)

    def sample(self, kind, stamp, location, scale, rotation, velocity):
        return {'kind': kind, 'location_raw': dict(zip('xyz', location)), 'location_scale_to_cm': scale,
                'location_cm': {axis: value * scale for axis, value in zip('xyz', location)}, 'rotation_deg': self.rotation(rotation),
                'linear_velocity_cm_s': dict(zip('xyz', xyz(velocity))) if velocity else None, 'angular_velocity': None, 'scale': None} | stamp

    def describe(self, life, last):
        """One pickup actor, or None when it holds the spike or nothing known."""
        start, end = self.stamp(life.time, life.packet, life.line), self.stamp(*life.close) if life.close else None
        rows = [row for row in self.rows[life.guid] if life.line < row[2] < (life.close[2] if life.close else math.inf)]
        updates = {name: [self.stamp(*row[:3]) | {'guid': guid(row[3][name])} for row in rows if name in row[3]] for name in ('MyEquippable', 'LastOwner')}
        held = next((row['guid'] for row in updates['MyEquippable'] if row['guid']), 0)
        path = self.world.path(held, life.time) if held else ''
        if not path.startswith('/Game/'):
            self.lost['pickup_without_a_known_weapon'] += 1
            return None
        if leaf(path) == 'BombEquippable': return None
        samples = [self.sample('spawn', start, life.location, 1, life.rotation, life.velocity)]
        for row in rows:
            movement = row[3].get('ReplicatedMovement')
            if movement and movement.get('location'):
                samples.append(self.sample('replicated_movement', self.stamp(*row[:3]), xyz(movement['location']), 100, movement.get('rotation'), movement.get('linear_velocity')))
        # One hundredth is checked, not assumed: a gun lands within its throw of the spawn.
        if len(samples) > 1 and math.dist(samples[1]['location_cm'].values(), life.location) > 300 + 3 * max(samples[1]['time_ms'] - life.time, 0):
            self.lost['position_does_not_fit_the_spawn'] += 1
            return None
        kind = self.KINDS[leaf(life.path)]
        return {'id': f'{life.guid}:{life.packet}:{life.channel}:{life.line}', 'actor_guid': life.guid, 'kind': kind, 'channel': life.channel,
                'spawn': start | {'location_cm': samples[0]['location_cm'], 'rotation_deg': samples[0]['rotation_deg']}, 'close': end,
                'coverage_end_ms': last, 'lifecycle_complete': end is not None, 'coverage_censored': end is None, 'first_observation': start,
                'samples': samples, 'equippable_updates': updates['MyEquippable'], 'last_owner_updates': updates['LastOwner'], 'unresolved_observations': [],
                'weapon_class_path': path, 'render_pose_evidence_complete': kind == 'ground' or len(samples) > 1,
                'appearance': {'status': 'default_class_mesh_exact_cosmetic_unavailable', 'asset_tuple': None, 'appearance_observation': None,
                               'sample_time_ms': life.time, 'sample_packet_id': life.packet, 'sampling_basis': 'actor_spawn_clock'}}

    @staticmethod
    def count(data):
        return {'actors': len(data['actors']), 'chains': len(data['chains']), 'movement_samples': sum(len(row['samples']) - 1 for row in data['actors'])}

    def reduce(self):
        duration, actors = self.world.duration, []
        for lives in self.world.actors.values():
            for life in lives:
                if leaf(life.path) not in self.KINDS: continue
                if not life.location: self.lost['pickup_without_a_position'] += 1
                elif row := self.describe(life, duration): actors.append(row)
        actors.sort(key=lambda row: row['spawn']['source_index'])
        held = lambda row: next(item['guid'] for item in row['equippable_updates'] if item['guid'])
        landed = {(held(row), row['spawn']['time_ms']): row for row in actors if row['kind'] == 'ground'}
        chains = []
        for thrown in actors:
            ground = landed.get((held(thrown), thrown['close']['time_ms'])) if thrown['kind'] == 'projectile' and thrown['close'] else None
            if ground:
                owner = next((item['guid'] for item in ground['last_owner_updates'] if item['guid']), None)
                chains.append({'projectile_actor_id': thrown['id'], 'ground_actor_id': ground['id'], 'equippable_guid': held(thrown),
                               'last_owner_guid': owner, 'transition_time_ms': ground['spawn']['time_ms']})
        return {'extraction': {'complete': True, 'coverage_end_ms': duration, 'outcome': 'traversal_completed'},
                'coordinates': {'spawn_location_scale_to_cm': 1, 'replicated_movement_location_scale_to_cm': 100,
                                'linear_velocity_scale_to_cm_s': 1, 'movement_location_scale_validated': True},
                'counts': self.count({'actors': actors, 'chains': chains}), 'actors': actors, 'chains': chains, 'orphans': []}


class Inspections(Layer):
    """When a player inspected which weapon, from the inspect effects the game played on them."""
    name, file, schema = 'inspections', 'weapon-inspections.json', 'mvm-recorded-inspection-1'
    pack = 'source-weapon-state/weapon-inspections.json'
    basis = 'Recorded play and stop of effects named _Inspect on a player; the weapon is the one that player held at the start.'
    NEEDLES = (b'_Inspect', b'"MulticastStopContinuousEffect"')

    def __init__(self, world):
        super().__init__(world)
        self.open, self.done = {}, []

    def observe(self, row, line):
        call, payload, pawn = row.get('function_name'), row.get('payload') or {}, guid(row['actor_net_guid'])
        if pawn not in self.world.native or call not in ('MulticastPlayContinuousEffect', 'MulticastStopContinuousEffect'): return
        key = pawn, guid(row['object_net_guid']), payload['EffectId'], payload.get('SourceId') or ''
        if call == 'MulticastStopContinuousEffect':
            start = self.open.pop(key, None)
            if start: self.done.append((key, start, (row['time_ms'], row['packet_id'], line, payload.get('StopMovementTime'))))
            return
        package, reason = recorded_package(payload)
        if '_Inspect' not in (package or ''):
            self.open.pop(key, None)
            return
        if key in self.open: self.lost['never_stopped'] += 1
        self.open[key] = (row['time_ms'], row['packet_id'], line, payload.get('StartMovementTime'), package)

    @staticmethod
    def count(data):
        return {'effects': len(data['effects']), 'classes': len({row['package'] for row in data['effects']}),
                'start_groups': len({(row['player'], row['weaponActor'], row['startReplayMs']) for row in data['effects']})}

    def reduce(self):
        effects, seen = [], set()
        self.lost['never_stopped'] += len(self.open)
        for (pawn, component, effect, source), start, stop in sorted(self.done, key=lambda item: item[1][2]):
            weapon = self.world.holding(pawn, start[0])
            path, owner = self.world.path(weapon, start[0]) if weapon else '', self.world.native[pawn]
            if stop[0] <= start[0] or not path.startswith('/Game/'):
                self.lost['stopped_at_once' if path else 'held_weapon_not_recorded'] += 1
                continue
            if (pawn, component, effect, source, start[0]) in seen:
                self.lost['started_twice_at_once'] += 1
                continue
            seen.add((pawn, component, effect, source, start[0]))
            effects.append({'effectId': effect, 'player': owner.player, 'characterGuid': owner.stable_guid, 'weaponActor': weapon, 'weaponClass': path,
                            'startReplayMs': start[0], 'stopReplayMs': stop[0], 'classPath': start[4] + '.' + leaf(start[4]) + '_C', 'package': start[4],
                            'startMovementTime': start[3], 'stopMovementTime': stop[3], 'nativeGroupActor': pawn, 'nativeGroupObject': component,
                            'sourceId': source, 'startPacket': start[1], 'stopPacket': stop[1], 'playEventLine': start[2], 'stopEventLine': stop[2]})
        self.lost += collections.Counter()
        counts = self.count({'effects': effects})
        return {'effect_count': counts['effects'], 'distinct_start_group_count': counts['start_groups'], 'native_class_count': counts['classes'], 'effects': effects}


class Spike(Layer):
    """The spike's whole story: carried, on the ground, planted, defused, exploded."""
    name, file, schema = 'spike', 'spike.json', 'mvm-spike-1'
    pack = 'source-spike/spike.json'
    basis = ('Recorded spike calls, pickup actors and the planted spike. Positions are the replay\'s centimetres. A creature_guid is set when '
             'the player acted through another pawn. A plant that was not completed has no recorded spot.')
    NEEDLES = (b'Comp_BombEvents', b'/WeaponPickups/Equippable')
    SITES = {0: 'A', 1: 'B', 2: 'C'}

    def __init__(self, world):
        super().__init__(world)
        self.calls, self.pickups = [], collections.defaultdict(list)

    def observe(self, row, line):
        if row['type'] == 'rpc_received' and 'Comp_BombEvents' in (row.get('class_path') or ''):
            self.calls.append((row['time_ms'], line, row['function_name'], row.get('payload') or {}))
        elif row['type'] == 'export_group_received' and row.get('is_actor') and row.get('payload'):
            self.pickups[guid(row['actor_net_guid'])].append((row['time_ms'], line, row['payload']))

    def lives(self, name):
        return sorted((life for lives in self.world.actors.values() for life in lives if leaf(life.path) == name), key=lambda life: life.line)

    def ground(self):
        """Every stay of the spike on the ground; a throw is joined to the spot where it landed."""
        rows, flights = [], {}
        for life in sorted((life for name in DroppedWeapons.KINDS for life in self.lives(name)), key=lambda life: life.line):
            updates = [row for row in self.pickups[life.guid] if life.line < row[1] < (life.close[2] if life.close else math.inf)]
            held = next((guid(row[2]['MyEquippable']) for row in updates if guid(row[2].get('MyEquippable'))), 0)
            if not held or leaf(self.world.path(held, life.time)) != 'BombEquippable': continue
            if not life.location:
                self.lost['dropped_without_a_position'] += 1
                continue
            yaw, pitch = turn(life.rotation)
            path = [[life.time, *cm(life.location), yaw, pitch]]
            for time, _, payload in updates:
                movement = payload.get('ReplicatedMovement')
                if movement and movement.get('location') and time > path[-1][0]:
                    path.append([time, *cm(xyz(movement['location'], 100)), *turn(movement.get('rotation'))])
            end = life.end(self.world.duration)
            if leaf(life.path) == 'EquippablePickupProjectile':
                last = path[-1]
                row = {'start_ms': end, 'end_ms': end, 'x': last[1], 'y': last[2], 'z': last[3], 'yaw': last[4], 'thrown_ms': life.time, 'landed': False, 'flight': path}
                flights[held, end] = row
            else:
                row = flights.get((held, life.time)) or {'thrown_ms': None, 'flight': []}
                row |= {'start_ms': life.time, 'end_ms': end, 'landed': True, 'yaw': yaw} | at(life.location)
                if row['flight']: continue
            rows.append(row)
        return sorted(rows, key=lambda row: row['start_ms'])

    def person(self, payload, field, time):
        player, creature = self.world.player_of(guid(payload.get(field)), time)
        if player is None: self.lost['player_not_known'] += 1
        return {'player': player, 'creature_guid': creature}

    @staticmethod
    def count(data):
        return {name: len(data[name]) for name in ('carried', 'dropped', 'plants', 'defuses', 'exploded')}

    def reduce(self):
        world, dropped = self.world, self.ground()
        events = self.calls + [(life.close[0], life.close[2], 'SpikeGone', {}) for life in self.lives('BombEquippable') if life.close]
        planted, blasts = self.lives('TimedBomb'), self.lives('BombDetonationActor_TwoStage')
        carried, plants, defuses, exploded, open_, spot = [], [], [], [], {}, None

        def finish(kind, rows, time, **fields):
            row = open_.pop(kind, None)
            if row and row['player'] is not None and time > row['start_ms']: rows.append(row | {'end_ms': time} | fields)
            return row

        for time, _, name, payload in sorted(events, key=lambda row: (row[0], row[2] == 'SpikeGone', row[1])):
            site = self.SITES.get(payload.get('PlantSite', 0))
            if name == 'BombPickedUpRPC':
                finish('carry', carried, time)
                open_['carry'] = {'player': self.person(payload, 'NewBombHolder', time)['player'], 'start_ms': time}
            elif name in ('BombDroppedRPC', 'BombCarrierKilledRPC', 'SpikeGone'):
                finish('carry', carried, time)
                if name == 'BombCarrierKilledRPC': finish('plant', plants, time, completed=False)
            elif name == 'BombPlantStartRPC':
                finish('plant', plants, time, completed=False)
                open_['plant'] = self.person(payload, 'Planter', time) | {'start_ms': time, 'site': site} | at(None) | {'yaw': None}
            elif name == 'BombPlantCancelRPC': finish('plant', plants, time, completed=False)
            elif name == 'BombPlantedRPC':
                spot = xyz(payload['PlantLocation']) if payload.get('PlantLocation') else None
                bomb = next((life for life in planted if abs(life.time - time) <= 500), None)
                spot = spot or (bomb.location if bomb else None)
                where = at(spot) | {'yaw': turn(bomb.rotation)[0] if bomb else None, 'site': site, 'completed': True}
                if not finish('plant', plants, time, **where):
                    who = self.person(payload, 'BombPlanter', time)
                    if who['player'] is not None: plants.append(who | {'start_ms': None, 'end_ms': time} | where)
                finish('carry', carried, time)
            elif name == 'BombDefuseStartRPC':
                finish('defuse', defuses, time, completed=False)
                open_['defuse'] = self.person(payload, 'Defuser', time) | {'start_ms': time, 'half_ms': None}
            elif name == 'BombDefuseCheckpointReachedRPC' and 'defuse' in open_: open_['defuse']['half_ms'] = time
            elif name == 'BombDefusedRPC':
                if not finish('defuse', defuses, time, completed=True):
                    who = self.person(payload, 'DefusingCharacter', time)
                    if who['player'] is not None: defuses.append(who | {'start_ms': None, 'half_ms': None, 'end_ms': time, 'completed': True})
            elif name == 'BombDefuseStopRPC': finish('defuse', defuses, time, completed=False)
            elif name == 'BombExplodedRPC':
                finish('defuse', defuses, time, completed=False)
                blast = next((life for life in blasts if abs(life.time - time) <= 500), None)
                exploded.append({'time_ms': time} | at(blast.location if blast and blast.location else spot))
        for kind, rows in (('carry', carried), ('plant', plants), ('defuse', defuses)):
            finish(kind, rows, world.duration, **({} if kind == 'carry' else {'completed': False}))
        self.lost += collections.Counter()
        return {'coordinates': 'ue_source_cm', 'carried': carried, 'dropped': dropped, 'plants': plants, 'defuses': defuses, 'exploded': exploded}


class Blinds(Layer):
    """Who could not see, when, and through what."""
    name, file, schema = 'blinds', 'blinds.json', 'mvm-blinds-1'
    pack = 'source-blinds/blinds.json'
    basis = ('Recorded flash and nearsight hits on players. end_basis says whether the end itself was recorded or is the recorded duration '
             'added to the start.')
    NEEDLES = (b'BlindManagerComponent', b'"valorant_flash_player_hit"', b'"valorant_nearsight_player_')
    ENDED, LASTS, LIFE = 'recorded_end', 'recorded_duration', 'causing_actor_closed'

    def __init__(self, world):
        super().__init__(world)
        self.flashes, self.nearsights, self.ended, self.ends, self.active = [], [], [], {}, collections.defaultdict(list)

    def observe(self, row, line):
        kind = row['type']
        if kind == 'valorant_flash_player_hit':
            self.flashes.append((row['time_ms'], guid(row['target_character_net_guid']), guid(row['causing_actor_net_guid']) or guid(row.get('flash_actor_net_guid')),
                                 row.get('flash_kind'), row.get('blind_id'), row.get('initial_duration_seconds')))
        elif kind == 'valorant_nearsight_player_hit':
            self.nearsights.append((row['time_ms'], guid(row['target_character_net_guid']), guid(row['nearsight_actor_net_guid']),
                                    row.get('nearsight_kind'), row.get('effect_id'), row.get('configured_duration_seconds')))
        elif kind == 'valorant_nearsight_player_effect_ended':
            self.ends[row['effect_id'], row['applied_time_ms'], guid(row['target_character_net_guid'])] = row['time_ms']
            self.ended.append((row['applied_time_ms'], guid(row['target_character_net_guid']), guid(row['nearsight_actor_net_guid']),
                               row.get('nearsight_kind'), row['effect_id'], None))
        elif kind == 'export_group_received' and 'BlindManagerComponent' in (row.get('export_group_path') or '') and 'ActiveBlinds' in (row.get('payload') or {}):
            self.active[guid(row['actor_net_guid'])].append((row['time_ms'], {blind.get('BlindId') for blind in row['payload']['ActiveBlinds'] or []}))

    @staticmethod
    def count(data):
        return {kind: sum(row['kind'] == kind for row in data['blinds']) for kind in ('flash', 'nearsight')}

    def reduce(self):
        world, rows = self.world, []
        # An end names its own start, so a nearsight whose hit is not in the replay still counts.
        hit = {(row[0], row[1], row[4]) for row in self.nearsights}
        self.nearsights += [row for row in self.ended if (row[0], row[1], row[4]) not in hit]
        for kind, hits in (('flash', self.flashes), ('nearsight', self.nearsights)):
            for time, target, cause, source, key, seconds in hits:
                if target not in world.native: continue  # a creature or decoy was hit
                if kind == 'flash': ended = next((when for when, blinds in self.active[target] if when > time and key not in blinds), None)
                else: ended = self.ends.get((key, time, target))
                lasts = time + round(number(seconds) * 1000) if seconds is not None else None
                actor = world.actor(cause, time)
                # A recorded end long after the duration belongs to something else; the duration then stands.
                if ended is not None and (kind == 'nearsight' or lasts is None or ended <= lasts + 250): end, basis = ended, self.ENDED
                elif lasts is not None: end, basis = lasts, self.LASTS
                elif actor and actor.close: end, basis = actor.close[0], self.LIFE
                else: end = None
                if end is None or end <= time:
                    self.lost['end_not_recorded'] += 1
                    continue
                owner, _ = world.player_of(cause, time)
                rows.append({'player': world.native[target].player, 'start_ms': time, 'end_ms': min(end, world.duration), 'kind': kind, 'end_basis': basis,
                             'cause': source if isinstance(source, str) else None, 'actor_guid': cause or None, 'actor_class': actor.path if actor else None, 'by_player': owner})
        rows.sort(key=lambda row: (row['start_ms'], row['player']))
        return {'blinds': rows}


class WorldEffects(Layer):
    """Effects the game played on something other than a player's own character, and where projectiles stopped."""
    name, file, schema = 'world_effects', 'world-effects.json', 'mvm-world-effects-1'
    pack = 'source-world-effects/world-effects.json'
    basis = ('Recorded effect plays and stops on projectiles, zones, creatures, pickups and the spike. x, y, z is where the actor was then, with '
             'position_basis; offset_cm is the recorded translation. end_ms is the recorded stop or, when stopped is false, the end of the actor.')
    NEEDLES = (b'EffectManagerComponent', b'"MulticastStopProjectile"')
    MAX_ROWS = 100_000

    def __init__(self, world):
        super().__init__(world)
        self.effects, self.open, self.stops = [], {}, []

    def observe(self, row, line):
        call, actor, payload = row.get('function_name'), guid(row['actor_net_guid']), row.get('payload') or {}
        if row['type'] != 'rpc_received' or actor in self.world.native or not actor: return
        if call == 'MulticastStopProjectile': self.stops.append((row['time_ms'], actor))
        if call not in EFFECT_RPCS: return
        key = actor, guid(row['object_net_guid']), payload.get('EffectId'), payload.get('SourceId')
        if call == 'MulticastStopContinuousEffect':
            effect = self.open.pop(key, None)
            if effect: effect['end_ms'], effect['stopped'] = row['time_ms'], True
            return
        package, reason = recorded_package(payload)
        if not package:
            self.lost[reason] += 1
            return
        need(len(self.effects) < self.MAX_ROWS, 'more recorded effects than one layer holds')
        once, offset = call == 'MulticastPlayOneShotEffect', payload.get('Translation')
        effect = {'actor_guid': actor, 'effect': package, 'play': 'one_shot' if once else 'continuous', 'start_ms': row['time_ms'], 'end_ms': None, 'stopped': False}
        if offset and any(offset.values()): effect['offset_cm'] = cm(xyz(offset))
        if payload.get('AllianceFilter') not in (None, 'alliance_any'): effect['alliance'] = payload['AllianceFilter']
        self.effects.append(effect)
        if not once: self.open[key] = effect

    def place(self, actor, time):
        point, basis = self.world.position(actor, time)
        return at(point) | {'position_basis': basis}

    @staticmethod
    def count(data):
        return {'one_shots': sum(row['play'] == 'one_shot' for row in data['effects']), 'continuous': sum(row['play'] == 'continuous' for row in data['effects']),
                'projectile_stops': len(data['projectile_stops'])}

    def reduce(self):
        world, rows = self.world, []
        for effect in self.effects:
            actor = world.actor(effect['actor_guid'], effect['start_ms'])
            if not actor or leaf(actor.path) == 'BaseReplayController':
                self.lost['actor_not_recorded'] += not actor
                continue
            if effect['play'] == 'continuous' and not effect['stopped']: effect['end_ms'] = actor.end(world.duration)
            effect |= {'class_path': actor.path, 'player': world.player_of(actor.guid, effect['start_ms'])[0]}
            rows.append(effect | self.place(actor.guid, effect['start_ms']))
        stops = [{'actor_guid': actor, 'class_path': world.path(actor, time), 'time_ms': time} | self.place(actor, time) for time, actor in self.stops]
        self.lost += collections.Counter()
        return {'coordinates': 'ue_source_cm', 'effects': rows, 'projectile_stops': stops}


class MapObjects(Layer):
    """Things that belong to the map and change during a match: ultimate orbs, breakable walls, doors."""
    name, file, schema = 'map_objects', 'map-objects.json', 'mvm-map-objects-1'
    pack = 'source-map-objects/map-objects.json'
    basis = ('Recorded map actors. An orb goes when it is picked up, when the spike is planted and when the round is decided; picked_up_ms '
             'is the recorded call or, with pickup_basis orb_gone_during_round, its end away from those moments. broken_ms is set by the same rule. A door is listed only when the replay holds changes for it.')
    NEEDLES = (b'"OrbPickedUpRPC"', b'"MulticastNotifyDamage_', b'"MulticastNotifyHeal"', b'"MulticastPlayContinuousEffect"', b'"MulticastStopContinuousEffect"')
    MAX_CHANGES = 20_000
    # A wall or door of the level itself has no class or position in the replay, only its name; `breaks` holds [broken_ms, whole_again_ms or null]
    # from its recorded life, and `moves` holds [start_ms, stop_ms or null] of the effect a door plays while it moves.

    def __init__(self, world):
        super().__init__(world)
        self.taken, self.changes, self.life, self.moves = {}, collections.defaultdict(list), {}, {}

    @staticmethod
    def is_door(actor): return actor.static and 'Door' in leaf(actor.path)

    def observe(self, row, line):
        if row.get('function_name') == 'OrbPickedUpRPC':
            self.taken[guid(row['payload']['CollectableOrb'])] = (row['time_ms'], guid(row['payload'].get('OrbGatherer')))
            return
        actor, payload, call = self.world.actor(guid(row['actor_net_guid'])), row.get('payload'), row.get('function_name') or ''
        if payload and actor and actor.static:
            if call.startswith(('MulticastNotifyDamage_', 'MulticastNotifyHeal')): self.hurt(actor.guid, row['time_ms'], payload)
            elif call == 'MulticastPlayContinuousEffect':
                package = recorded_package(payload)[0] or ''
                if self.is_door(actor) or 'Door' in package:
                    self.moves.setdefault(actor.guid, []).append([row['time_ms'], None, payload['EffectId']])
            elif call == 'MulticastStopContinuousEffect':
                move = next((move for move in self.moves.get(actor.guid, []) if move[1] is None and move[2] == payload['EffectId']), None)
                if move: move[1] = row['time_ms']
            elif not call and self.is_door(actor):
                values = {key: value for key, value in row['payload'].items() if type(value) in (bool, int, float, str)}
                need(len(self.changes[actor.guid]) < self.MAX_CHANGES, 'more recorded door changes than one layer holds')
                if values: self.changes[actor.guid].append({'time_ms': row['time_ms'], 'part': leaf(row.get('export_group_path') or ''), 'values': values})

    def hurt(self, actor, time, payload):
        for change in payload.get('LifeChangeEvents') or payload.get('LifeChanges') or []:
            delta, left = number(change.get('DeltaLife') or 0), number(change.get('LifeResult') or 0)
            if not delta: continue  # something hit that has no life
            level, _, part = ((change.get('ChangedComponent') or {}).get('path') or '').partition(':')
            wall = self.life.setdefault(actor, {'level': level.split('.')[0] if part else None, 'breaks': []})
            broken = bool(wall['breaks']) and wall['breaks'][-1][1] is None
            if delta < 0 and left <= 0 and not broken: wall['breaks'].append([time, None])
            elif left > 0 and broken: wall['breaks'][-1][1] = time

    @staticmethod
    def count(data):
        return {'orbs': len(data['orbs']), 'orbs_picked_up': sum(row['picked_up_ms'] is not None for row in data['orbs']),
                'walls': len(data['walls']), 'walls_broken': sum(bool(row['breaks']) for row in data['walls']), 'doors': len(data['doors'])}

    def reduce(self):
        world, orbs, walls, doors = self.world, [], [], []
        for life in sorted((life for lives in world.actors.values() for life in lives), key=lambda life: life.line):
            base = {'actor_guid': life.guid, 'class_path': None if life.static else life.path, 'actor_name': leaf(life.path) if life.static else None} | at(life.location) | {'start_ms': life.time, 'end_ms': life.end(world.duration)}
            if leaf(life.path) == 'UltPointOrb':
                time, who = self.taken.get(life.guid, (None, 0))
                if time is not None and not life.time <= time <= base['end_ms'] + 1000: time, who = None, 0
                basis = 'recorded_call' if time is not None else None
                if time is None and life.close and not world.cleared(life.close[0], world.duration, *world.planted):
                    time, basis = life.close[0], 'orb_gone_during_round'
                orbs.append(base | {'picked_up_ms': time, 'pickup_basis': basis, 'player': world.player_of(who, time)[0] if who else None})
            elif life.guid in self.life and life.static:
                walls.append(base | {'yaw': None, 'pitch': None, 'roll': None, 'scale': None, 'broken_ms': None} | self.life[life.guid])
            elif 'Breakable' in life.path and '/Characters/' not in life.path:
                yaw, pitch = turn(life.rotation)
                broken = life.close[0] if life.close and not world.cleared(life.close[0], world.duration) else None
                walls.append(base | {'yaw': yaw, 'pitch': pitch, 'roll': angle((life.rotation or {}).get('roll') or 0),
                                     'scale': list(xyz(life.scale)) if life.scale else [1, 1, 1], 'broken_ms': broken, 'level': None, 'breaks': [[broken, None]] if broken is not None else []})
            elif self.changes.get(life.guid) or self.moves.get(life.guid):
                doors.append(base | {'changes': self.changes.get(life.guid, []), 'moves': [move[:2] for move in self.moves.get(life.guid, [])]})
        return {'coordinates': 'ue_source_cm', 'orbs': orbs, 'walls': walls, 'doors': doors}


class MovementSounds(Layer):
    """Footsteps, jumps and landings the replay itself carries."""
    name, file, schema = 'movement_sounds', 'movement-sounds.json', 'mvm-recorded-movement-sounds-1'
    pack = 'source-movement-sounds/movement-sounds.json'
    basis = ('Every row is one recorded sound event: time, player, kind, place in Unreal centimetres and the surface number, -1 when absent. '
             'Nothing comes from the movement track. The replay does not name the surfaces.')
    MATCH_KEY = 'match_data_sha256'
    LIMIT = (8 << 20) - 1
    NEEDLES = (b'"valorant_footstep_received"',)
    KINDS = ('footstep', 'jump_launch', 'jump_land')
    MAX_ROWS = 60_000

    def __init__(self, world):
        super().__init__(world)
        self.rows = set()

    def observe(self, row, line):
        owner, surface = self.world.native.get(guid(row.get('character_net_guid'))), row.get('surface')
        if owner is None: self.lost['no_player'] += 1
        elif not owner.contains(row['time_ms']): self.lost['outside_life'] += 1
        else:
            sound = (row['time_ms'], owner.player, self.KINDS.index(row['kind']), surface if type(surface) is int and 0 <= surface < 256 else -1, *map(round, xyz(row['location'])))
            if sound in self.rows: self.lost['repeated'] += 1
            need(len(self.rows) < self.MAX_ROWS, 'more recorded footsteps than one layer holds')
            self.rows.add(sound)

    @classmethod
    def count(cls, data):
        need(data['kinds'] == list(cls.KINDS) and data['rows'] == sorted(data['rows']), 'footstep rows')
        return {kind: sum(row[2] == index for row in data['rows']) for index, kind in enumerate(cls.KINDS)}

    def reduce(self):
        return {'kinds': list(self.KINDS), 'columns': ['time_ms', 'player', 'kind', 'surface', 'x', 'y', 'z'], 'rows': sorted(map(list, self.rows))}


class VoiceLines(Layer):
    """What the agents and the announcers say, and how fast the planted spike beeps."""
    name, file, schema = 'voice_lines', 'voice-lines.json', 'mvm-voice-lines-1'
    pack = 'source-voice-lines/voice-lines.json'
    basis = ('Recorded calls for a voice line: the sound event, who speaks, who hears it, and from how near when that is limited. A flag the replay leaves '
             'out is false. announcer names the side a line of the announcer is for. beeps are the recorded changes of the spike\'s beat, 0 slow to 4 '
             'about to go off, 5 stopped. The replay does not say in which language or with which of its variants a line was heard.')
    NEEDLES = (b'"TriggerVOLineTo', b'"MulticastBeep"')
    MAX_ROWS = 60_000

    def __init__(self, world):
        super().__init__(world)
        self.lines, self.beeps = [], []

    def observe(self, row, line):
        call, time, payload = row.get('function_name'), row['time_ms'], row.get('payload') or {}
        if row['type'] != 'rpc_received': return
        if call == 'MulticastBeep':
            state = payload.get('BombTickState', 0)
            if type(state) is int and 0 <= state <= 5: self.beeps.append((time, guid(row['actor_net_guid']), state))
            else: self.lost['beat_not_known'] += 1
            return
        if call not in ('TriggerVOLineToAll', 'TriggerVOLineToTeam'): return
        event = ((payload.get('Event') or {}).get('path') or '').replace(':', '.').rsplit('.', 1)[-1].rsplit('/', 1)[-1]
        if not event or len(event) > 128 or not event.replace('_', '').replace('-', '').isalnum() or not event.isascii():
            self.lost['sound_not_named'] += 1
            return
        if payload.get('ToSpecificAllies'):
            self.lost['only_some_players'] += 1
            return
        speaker, announcer = None, None
        if 'Announcer' in (component := payload.get('Component') or leaf(row.get('class_path') or '')):
            announcer = 'attackers' if 'Attack' in component else 'defenders' if 'Defen' in component else 'all'
        else:
            speaker = guid(row['actor_net_guid'])
        far, delay = payload.get('StartRange') or 0, payload.get('InitialDelay') or 0
        need(len(self.lines) < self.MAX_ROWS, 'more recorded voice lines than one layer holds')
        self.lines.append({'time_ms': time, 'event': event, 'player': speaker, 'announcer': announcer, 'self': bool(payload.get('ToSelf')), 'allies': bool(payload.get('ToAllies')),
                           'enemies': bool(payload.get('ToEnemies')), 'range_cm': round(number(far), 1) if far > 0 else None, 'delay_ms': round(min(max(number(delay), 0), 30) * 1000)})

    @staticmethod
    def count(data):
        said = [row['announcer'] is not None for row in data['lines']]
        return {'agent_lines': len(said) - sum(said), 'announcer_lines': sum(said), 'beeps': len(data['beeps'])}

    def reduce(self):
        rows = []
        for row in self.lines:
            if row['announcer'] is None:
                row['player'] = self.world.player_of(row['player'], row['time_ms'])[0]
                if row['player'] is None:
                    self.lost['speaker_not_known'] += 1
                    continue
            rows.append(row)
        beeps = [{'time_ms': time, 'actor_guid': actor, 'state': state} | at(self.world.position(actor, time)[0]) for time, actor, state in self.beeps]
        return {'coordinates': 'ue_source_cm', 'lines': rows, 'beeps': beeps}


class GroundPatches(Layer):
    """The exact ground that fire, slows, nets and the like cover."""
    name, file, schema = 'ground_patches', 'ground-patches.json', 'mvm-ground-patches-1'
    pack = 'source-ground-patches/ground-patches.json'
    basis = ('Recorded ground tiles of abilities that spread over the floor. A tile holds its corners on the floor, the ceiling above each and how far '
             'each is from the middle along the floor, in grid cells; edges are pairs of corners on the rim. A cell is one step of a recorded grid '
             'around the actor: column, row, floor, ceiling, distance, state (3 inside, 2 cut by something) and the floor normal. fade_ms is the recorded start of the fading, null when none was recorded.')
    NEEDLES = (b'DynamicVolume.GroundVolumeComponent', b'"FragmentInfo"', b'"NetMulticastUpdateNodeGrid"', b'"BeginFadeOut"', b'"MulticastBeginDissipate"')
    MAX_TILES, MAX_CORNERS, FADES = 200_000, 32, ('BeginFadeOut', 'MulticastBeginDissipate')

    def __init__(self, world):
        super().__init__(world)
        self.tiles, self.grids, self.fades, self.held = {}, {}, {}, 0

    def life(self, row):
        """The recorded lifetime a row belongs to; an actor's number is used again after its end."""
        found = self.world.actor(guid(row['actor_net_guid']), row['time_ms'])
        if found is None: self.lost['actor_not_recorded'] += 1
        return found

    @staticmethod
    def tile(update, time):
        points = [xyz(corner['Point']) for corner in update['ConvexHullPoints']]
        ceilings, far = ([number(entry['Value']) for entry in update[key]] for key in ('ConvexHullCeilings', 'ConvexHullTravelDistances'))
        if not 3 <= len(points) <= GroundPatches.MAX_CORNERS or not len(points) == len(ceilings) == len(far): raise ValueError('not a tile')
        edges = [[segment['Begin'], segment['End']] for segment in update.get('ExteriorSegments') or []]
        if any(type(index) is not int or not 0 <= index < len(points) for pair in edges for index in pair): raise ValueError('edge without a corner')
        return {'x': int(update['X']), 'y': int(update['Y']), 'time_ms': time, 'state': int(update['Status']), 'distance': round(number(update['TravelDistance']), 3),
                'corners': [cm(point) + [round(ceiling, 2), round(distance, 3)] for point, ceiling, distance in zip(points, ceilings, far)], 'edges': edges}

    def observe(self, row, line):
        call, payload = row.get('function_name'), row.get('payload') or {}
        if call in self.FADES or call == 'NetMulticastUpdateNodeGrid':
            life = self.life(row)
            if life and call in self.FADES: self.fades.setdefault(life.line, row['time_ms'])
            elif life and payload.get('IsValid'):
                width = payload['LineSize']
                if type(width) is not int or width < 1 or len(payload['Nodes']) % width: raise ValueError('not a grid')
                self.held += len(payload['Nodes'])
                need(self.held <= self.MAX_TILES, 'more recorded ground than one layer holds')
                self.grids[life.line] = [[payload['MinX'] + index % width, payload['MinY'] + index // width, round(number(node['FloorZ']), 2), round(number(node['CeilingZ']), 2),
                                          round(number(node['Distance']), 3), node['Status'], *(round(value, 4) for value in xyz(node['Normal']))]
                                         for index, node in enumerate(payload['Nodes']) if node['Status'] in (2, 3)]
            return
        delta = payload.get('FragmentDelta')
        if not delta or call not in (None, 'FragmentInfo') or not (life := self.life(row)): return
        tiles = self.tiles.setdefault(life.line, {})
        for key in delta.get('DeletedIds') or []: tiles.pop(key, None)
        for update in delta.get('Updates') or []:
            try: tile = self.tile(update, row['time_ms'])
            except ODD:
                self.lost['tile_not_readable'] += 1
                continue
            key = update['ReplicationKey']
            if key in tiles: tile['time_ms'] = tiles[key]['time_ms']
            else:
                self.held += 1
                need(self.held <= self.MAX_TILES, 'more recorded ground than one layer holds')
            tiles[key] = tile

    @staticmethod
    def count(data):
        return {'patches': len(data['patches']), 'tiles': sum(len(row['tiles']) + len(row['cells']) for row in data['patches'])}

    def reduce(self):
        world, rows = self.world, []
        for life in sorted((life for lives in world.actors.values() for life in lives), key=lambda life: life.line):
            tiles, cells = list(self.tiles.get(life.line, {}).values()), self.grids.get(life.line, [])
            if not tiles and not cells: continue
            end, fade = life.end(world.duration), self.fades.get(life.line)
            rows.append({'actor_guid': life.guid, 'class_path': life.path, 'player': world.player_of(life.guid, life.time)[0]} | at(life.location) |
                        {'yaw': turn(life.rotation)[0], 'start_ms': life.time, 'end_ms': end, 'fade_ms': fade if fade is not None and fade <= end else None, 'tiles': tiles, 'cells': cells})
        return {'coordinates': 'ue_source_cm', 'patches': rows}


class Walls(Layer):
    """Where the long walls of abilities stand (fire, toxic screen, water, the two sides of a tunnel), and when they are up."""
    name, file, schema = 'walls', 'walls.json', 'mvm-walls-1'
    pack = 'source-walls/walls.json'
    basis = ('The line a wall stands on, one point [time_ms, x, y, z] per step in the order it was laid. source "points": the replay names every point, on the floor. '
             'source "flight": the recorded flight of the projectile that lays the wall (of a tunnel: along its middle), in the air; the floor below it is not recorded. '
             'up holds [time_ms, true or false] for a wall its owner switches on and off, and is empty for one that stands from the start.')
    NEEDLES = (b'"MulticastAddSmokeScreenPoint"', b'"WallActivated"')
    MANAGER, THROWN = re.compile(r'GameObject_\w*(?:(?:Wall|SmokeScreen)Manager|Tunnel$)'), re.compile(r'Projectile_\w*(?:Wall|Tunnel$)')
    MAX_POINTS, STEP_CM, AGAIN_MS, TOGETHER_MS = 200_000, 100, 3000, 250

    def __init__(self, world):
        super().__init__(world)
        self.points, self.switches, self.held = collections.defaultdict(list), collections.defaultdict(list), 0

    def observe(self, row, line):
        payload = row.get('payload') or {}
        point = row.get('function_name') == 'MulticastAddSmokeScreenPoint'
        if not point and type(payload.get('WallActivated')) is not bool: return
        life = self.world.actor(guid(row.get('actor_net_guid')), row['time_ms'])
        if life is None:
            self.lost['actor_not_recorded'] += 1
        elif point:
            self.held += 1
            need(self.held <= self.MAX_POINTS, 'more recorded walls than one layer holds')
            self.points[life.line].append((row['time_ms'], *cm(xyz(payload['Translation']))))
        else:
            self.switches[life.line].append([row['time_ms'], payload['WallActivated']])

    def laid(self, line):
        """The walls one actor laid one after the other: taken back and thrown again, it is a new line. A point the replay repeats counts once."""
        walls = []
        for row in self.points.get(line, ()):
            if any(row[1:] == known[1:] for wall in walls[-1:] for known in wall): continue
            if walls and row[0] - walls[-1][-1][0] <= self.AGAIN_MS: walls[-1].append(row)
            else: walls.append([row])
        return walls

    def flown(self, life, player):
        """(player, the flight of what this player threw at the same moment, a point about every metre). A newer game does not say whose the wall
        is: then it is the one of the same agent thrown just then, if there is only one."""
        agent = life.path.split('/S0/')[0]
        thrown = [(other, by) for lives in self.world.actors.values() for other in lives if abs(other.time - life.time) <= self.TOGETHER_MS and self.THROWN.search(other.path)
                  for by in [self.world.player_of(other.guid, other.time)[0]] if (by == player if player is not None else other.path.split('/S0/')[0] == agent)]
        track = self.world.tracks.get(thrown[0][0].guid) if len(thrown) == 1 else None
        if not track: return player, []
        player = thrown[0][1]
        kept = [track[0][:4]]
        for row in track[1:-1]:
            if math.dist(row[1:4], kept[-1][1:]) >= self.STEP_CM: kept.append(row[:4])
        return player, kept + [track[-1][:4]] if track[-1][1:4] != kept[-1][1:] else kept

    @staticmethod
    def count(data): return {'walls': len(data['walls']), 'points': sum(len(row['points']) for row in data['walls'])}

    def reduce(self):
        world, rows = self.world, []
        for life in sorted((life for lives in world.actors.values() for life in lives if self.MANAGER.search(life.path)), key=lambda life: life.line):
            player, end = world.player_of(life.guid, life.time)[0], life.end(world.duration)
            walls, source = self.laid(life.line), 'points'
            if not walls:
                player, line = self.flown(life, player)
                walls, source = [line], 'flight'
            for index, wall in enumerate(walls):
                if len(wall) < 2:
                    self.lost['wall_without_a_recorded_line'] += 1
                    continue
                start, stop = wall[0][0], min(walls[index + 1][0][0], end) if index + 1 < len(walls) else end
                rows.append({'actor_guid': life.guid, 'class_path': life.path, 'player': player, 'start_ms': start, 'end_ms': stop, 'source': source, 'points': [list(row) for row in wall],
                             'up': [switch for switch in self.switches.get(life.line, ()) if start <= switch[0] <= stop]})
        return {'coordinates': 'ue_source_cm', 'walls': rows}


LAYERS = (AbilityMotion, Deaths, DroppedWeapons, Inspections, Spike, Blinds, WorldEffects, MapObjects, MovementSounds, VoiceLines, GroundPatches, Walls)


def lines(path, expected, statistics, budget, compact_events=False):
    if compact_events:
        from build_stream_match import iter_event_lines
        stream_stats = {}
        for count, line in iter_event_lines(path, stream_stats, budget, max_bytes=STREAM_LIMIT):
            yield count, line
        total_rows = stream_stats.get('lines', 0)
        need(expected is None or total_rows == expected, path.name + ' row count differs from its manifest')
        statistics.update(rows=total_rows, uncompressed_sha256=stream_stats['uncompressed_sha256'])
        return
    from build_stream_match import iter_ndjson_lines
    stream_stats = {}
    count = 0
    for count, line in enumerate(iter_ndjson_lines(path, stream_stats, budget, max_bytes=STREAM_LIMIT), 1):
        yield count, line
    need(expected is None or count == expected, path.name + ' row count differs from its manifest')
    statistics.update(rows=count, uncompressed_sha256=stream_stats['uncompressed_sha256'])


def reduce_export(export, match, statistics, match_path=None):
    """{layer name: (status, data or reason, counts)} for every layer in LAYERS."""
    manifest = load(export / 'manifest.json')
    need(manifest.get('schema_version') in (8, 9), 'unsupported export schema')
    need(manifest.get('source_sha256') == match['source_replay_sha256'], 'export and match are of different replays')
    world, budget, results = World(match), Budget(), {}
    layers = [layer(world) for layer in LAYERS]
    motion = next(layer for layer in layers if isinstance(layer, AbilityMotion))
    map_objects = next(layer for layer in layers if isinstance(layer, MapObjects))
    readers = [(world, World.NEEDLES)] + [(layer, layer.NEEDLES) for layer in layers if layer.NEEDLES]
    needles = tuple({needle for _, names in readers for needle in names})
    any_search = re.compile(b'|'.join(re.escape(n) for n in needles)).search
    reader_matchers = [(reader, re.compile(b'|'.join(re.escape(n) for n in names)).search) for reader, names in readers]
    actor_guid_search = ACTOR_GUID_RE.search

    def feed(reader, call, *args):
        if reader is not world and reader.name in results: return
        try: call(*args)
        except ODD as error:
            # Its own limit stops one layer; anything else costs one row.
            if 'more recorded' in str(error): results[reader.name] = (WITHHELD, str(error), {})
            else: (statistics['odd_rows'] if reader is world else reader.lost)['row_not_readable'] += 1

    statistics['odd_rows'] = collections.Counter()
    events = statistics.setdefault('events', {})
    for count, line in lines(source_stream(export, 'events.ndjson'), (manifest.get('counts') or {}).get('events'), events, budget, compact_events=True):
        matched = any_search(line) is not None
        door_export = False
        if not matched:
            if not world.door_guids or b'"export_group_received"' not in line: continue
            found_guid = actor_guid_search(line)
            if found_guid is None or int(found_guid.group(1)) not in world.door_guids: continue
            door_export = True
        row = json.loads(line)
        if type(row.get('time_ms')) is not int or not 0 <= row['time_ms'] <= world.duration:
            statistics['odd_rows']['outside_replay_time'] += 1
            continue
        if door_export:
            feed(map_objects, map_objects.observe, row, count)
        else:
            for reader, search in reader_matchers:
                if search(line) is not None or (reader is map_objects and world.door_guids and row.get('type') == 'export_group_received' and guid(row.get('actor_net_guid')) in world.door_guids):
                    feed(reader, reader.observe, row, count)
    nonprimary = match_path.parent / 'nonprimary-movement.ndjson.gz' if match_path is not None else None
    movement_path, movement_expected = (nonprimary, None) if nonprimary is not None and nonprimary.is_file() else (source_stream(export, 'movement.ndjson'), (manifest.get('counts') or {}).get('movement'))
    for count, line in lines(movement_path, movement_expected, statistics.setdefault('movement', {}), budget):
        start = line.find(b'"shooter_character_net_guid":') + 29
        text = line[start:line.find(b',', start)]
        if start > 28 and text.isdigit() and int(text) in world.native: continue
        row = json.loads(line)
        if type(row.get('time_ms')) is int and 0 <= row['time_ms'] <= world.duration: feed(motion, motion.move, row)
    for layer in layers:
        if layer.name in results: continue
        try: data = layer.finish()
        except ODD as error: results[layer.name] = (WITHHELD, str(error) or type(error).__name__, {})
        else: results[layer.name] = (REDUCED if any(layer.count(data).values()) else EMPTY, data, layer.count(data))
    budget.check()
    statistics['peak_working_set_bytes'] = budget.peak
    return results


def validate_layer(name, path, match, match_sha256):
    """Check one written layer against its match and count it again."""
    layer = next(layer for layer in LAYERS if layer.name == name)
    need(2 <= Path(path).stat().st_size <= layer.LIMIT, name + ' layer byte limit')
    data = load(path)
    need(data.get('schema') == layer.schema and data.get('source_replay_sha256') == match['source_replay_sha256'] and
         data.get('duration_ms') == match['duration_ms'] and data.get(layer.MATCH_KEY) == match_sha256, name + ' layer belongs to another match')
    counts = layer.count(data)
    need(any(counts.values()), name + ' layer is empty')
    return counts


def build(export, match_path, out):
    export, match_path, out = Path(export), Path(match_path), Path(out)
    need(not out.exists(), 'output folder must be new')
    match, statistics = load(match_path), {}
    results, match_sha = reduce_export(export, match, statistics, match_path=match_path), sha(match_path)
    out.mkdir(parents=True)
    layers = {}
    for layer in LAYERS:
        status, data, counts = results[layer.name]
        entry = {'status': status}
        if status == WITHHELD: entry['reason'] = data
        else: entry |= {'counts': counts, 'left_out': data['left_out']}
        if status == REDUCED:
            raw = (json.dumps(data | {layer.MATCH_KEY: match_sha}, separators=(',', ':'), allow_nan=False) + '\n').encode('ascii')
            if len(raw) > layer.LIMIT: entry = {'status': WITHHELD, 'reason': 'more recorded data than one layer holds'}
            else:
                (out / layer.file).write_bytes(raw)
                entry |= {'file': layer.file, 'bytes': len(raw), 'sha256': hashlib.sha256(raw).hexdigest()}
        layers[layer.name] = entry
    receipt = {'schema': MANIFEST_SCHEMA, 'source_replay_sha256': match['source_replay_sha256'], 'source_match_sha256': match_sha,
               'generator_sha256': sha(__file__), 'odd_rows': dict(statistics.pop('odd_rows'))} | statistics | {'layers': layers}
    (out / 'manifest.json').write_text(json.dumps(receipt, indent=1) + '\n', encoding='ascii', newline='\n')
    return receipt


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('export', 'match', 'out'): parser.add_argument('--' + name, type=Path, required=True)
    options = parser.parse_args()
    print(json.dumps(build(options.export, options.match, options.out)))


if __name__ == '__main__': main()
