"""Reduce recorded ability actor lifecycles and equipment to an mvm-ability-data-1 desktop layer.

Reads only a completed decoded event stream and its validated match data. Positions and
rotations are recorded spawn transforms; no motion, ownership or visual is inferred.
Realm intervals need both a recorded Iso arena effect and recorded positions in that arena. A channel close is a lifecycle boundary, not a destruction cause.

The network leaves a spawn rotation out when it is zero, so an actor without one is placed
with zero rotation and says so in rotation_basis; the audit still lists its spawn as the
witness. Owner links from the recorded Instigator go into an mvm-ability-presentation-1
supplement. The supplement is withheld on its own when the app reader would refuse it; the
whole layer is withheld, with a reason, when a replay-content limit is hit.

This is NOT build_stream_abilities.py, which keeps typed flash/wall observations as
evidence only. Nothing here decodes a replay, reads game files, or produces meshes,
materials, rigs, clips or native VFX bindings. Layer files keep the two-space CRLF JSON
of the first installed layer, so equal inputs give equal bytes on every platform.
"""
import sys
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parent))

import argparse
import array
import bisect
import collections
import gzip
import hashlib
import json
import math
import re
import shutil
import struct

from build_stream_match import Budget, MAX_LINE, need, sha, source_stream


SCHEMA = 'mvm-ability-data-1'
PRESENTATION_SCHEMA = 'mvm-ability-presentation-1'
AUDIT_SCHEMA = 'mvm-ability-port-audit-2'
EVIDENCE_SCHEMA = 'mvm-ability-reduction-evidence-1'
MANIFEST_SCHEMA = 'mvm-source-ability-layer-manifest-1'
SCHEMAS = (8, 9)
LAYER, AUDIT, EVIDENCE = 'ability-data.json', 'ability-port-audit.json', 'ability-reduction-evidence.json'
PRESENTATION = 'ability_presentation/ability-presentation.json'
WITNESSES = ('witnesses/ability-port-audit.json', 'witnesses/ability-reduction-evidence.json',
             'witnesses/match-data.json', 'witnesses/original-ability-data.json')
# The app's own read limits: AbilityData.Load and ReplayAbilityPresentation.Load.
LAYER_LIMIT = 8 << 20
PRESENTATION_LIMIT = 4 << 20
WITNESS_LIMIT = 16 << 20
STREAM_LIMIT = 8 << 30
MAX_OWNERS = 4096
CLOSED, BOUND = 'recorded_actor_channel_closed', 'replay_end_bound_not_a_destruction'
WHILE_IN_ARENA = '/FXC_Sequoia_X_WhileInArena'
ARENA_REACH_CM = 6000  # the arena's own sky is 42 m wide; both arenas are kilometres away from any map
NO_REALMS, REALMS = 'absent_not_inferred', 'recorded_arena_effect_and_recorded_positions'
KINDS = ('equipment', 'iso_orb', 'iso_shield', 'iso_arena', 'iso_cover', 'projectile', 'ability_pawn', 'world_object')
EFFECT_RPCS = ('MulticastPlayContinuousEffect', 'MulticastPlayOneShotEffect')
NEEDLES = (b'"actor_spawned"', b'"actor_closed"', b'"valorant_shot_received"', b'"Instigator"', b'CurrentEquippable',
           b'"MulticastPlayContinuousEffect"', b'"MulticastPlayOneShotEffect"')
NEEDLES_RE = re.compile(b'|'.join(re.escape(n) for n in NEEDLES))
SPAWN_FIELDS = ('time_ms', 'actor_net_guid', 'archetype_path', 'replication_class_path', 'location', 'rotation', 'scale')
ZERO = {'pitch': 0, 'yaw': 0, 'roll': 0}
RECORDED_ROTATION, OMITTED_ROTATION = 'recorded_spawn_rotation', 'omitted_by_the_network_means_zero'
OMITTED = 'decoded spawn rotation absent; kept in the layer with zero rotation'
# Listed on purpose: a held or attached helper of a later agent must never stand in the world as an object.
WORLD = ('GameObject_', 'Patch_', 'Zone_', 'Actor_', 'Intention_', 'Path_')
WORN = ('Ability_', 'Equippable', 'Equip_', 'Gun_', 'Comp_')
LIMITATIONS = [
    'Spawn transforms and channel lifetimes only; no ability motion, particle simulation or native visual is produced.',
    'EffectContext and Instigator links are recorded relationships, not independent proof of object ownership.',
    'Realm membership needs a recorded arena effect on the player and recorded positions inside a live arena; Iso effect events are absent.',
    'A spawn rotation the network left out is zero; such actors are placed with zero rotation and labelled.',
]


class Withheld(ValueError):
    """A replay-content limit: no layer is produced and the receipt states why."""


def refuse(condition, reason):
    if not condition:
        raise Withheld(reason)


def pin(value):
    return isinstance(value, str) and re.fullmatch('[0-9a-f]{64}', value) is not None


def digest(data):
    return hashlib.sha256(data).hexdigest()


def numeric(value):
    return type(value) in (int, float) and math.isfinite(value)


def vector(value, axes):
    return isinstance(value, dict) and all(numeric(value.get(axis)) for axis in axes)


def identity(value):
    """The app reads actor identities as positive 32-bit integers."""
    return type(value) is int and 0 < value < 2**31


def guid(value):
    """Object references are bare GUIDs in schema 8 and {net_guid, path} in schema 9."""
    if isinstance(value, dict):
        value = value.get('net_guid')
    return value if type(value) is int else 0


def named(values, name):
    for entry in values or []:
        if (entry.get('Name') or {}).get('TagName') == name:
            return entry.get('Value')
    return None


def encode(value):
    return (json.dumps(value, indent=2, allow_nan=False) + '\n').replace('\n', '\r\n').encode('utf-8')


def bounded_bytes(path, limit, label):
    with Path(path).open('rb') as stream:
        data = stream.read(limit + 1)
    need(2 <= len(data) < limit, 'desktop byte limit exceeded: ' + label)
    return data


def roster(match):
    """Every pawn a player controlled: the primary pawn, later generations, and pawns possessed for a while."""
    pawns = {}
    for player in match['players']:
        pawns[player['character_guid']] = player['index']
        for generation in player.get('actor_generations') or []:
            pawns[generation['character_guid']] = player['index']
        for possessed in player.get('possessing_other_pawn') or []:
            pawns[possessed[2]] = player['index']
    primary = {player['index']: player['character_guid'] for player in match['players']}
    possessions = [(primary[player['index']], interval[2], interval[0], interval[1])
                   for player in match['players'] for interval in player.get('possessing_other_pawn') or []]
    return pawns, primary, possessions


def read_tracks(path, players, wanted):
    """The wanted players of player-tracks.bin as {index: (times, x, y, z)} with positions in 1/100 cm."""
    tracks, size = {}, Path(path).stat().st_size
    with Path(path).open('rb') as stream:
        header = stream.read(16 + players * 16)
        need(len(header) == 16 + players * 16 and header[:8] == b'MVMTRK1\0' and
             struct.unpack_from('<II', header, 8) == (1, players), 'player track header')
        for index in wanted:
            _, count, offset = struct.unpack_from('<iiq', header, 16 + index * 16)
            need(count >= 0 and len(header) <= offset and offset + count * 20 <= size, 'player track bounds')
            columns = []
            for column in (0, 2, 3, 4):
                values = array.array('i')
                stream.seek(offset + column * count * 4)
                values.fromfile(stream, count)
                if sys.byteorder == 'big':
                    values.byteswap()
                columns.append(values)
            tracks[index] = columns
    return tracks


def realm_intervals(arenas, plays, tracks, primary):
    """The run of recorded positions inside the nearest live arena around each recorded arena effect."""
    rows, notes = {}, []
    for time, player in sorted(plays):
        times, xs, ys, zs = tracks[player]
        def nearest(index):
            here = [(math.dist((xs[index] / 100, ys[index] / 100, zs[index] / 100), arena['location_source_cm']), arena['actor_guid'])
                    for arena in arenas if arena['start_ms'] <= times[index] < arena['end_ms_exclusive']]
            distance, actor = min(here, default=(math.inf, 0))
            return actor if distance <= ARENA_REACH_CM else 0
        first = bisect.bisect_left(times, time - 100)
        while first < len(times) and times[first] <= time + 1000 and not nearest(first):
            first += 1
        if first == len(times) or times[first] > time + 1000:
            notes.append({'player_index': player, 'time_ms': time, 'reason': 'arena effect recorded, but no recorded position inside a live arena'})
            continue
        arena, last = nearest(first), first
        while last + 1 < len(times) and nearest(last + 1) == arena:
            last += 1
        rows.setdefault((times[first], player), {
            'player_index': player, 'character_guid': primary[player], 'arena_guid': arena, 'start_ms': times[first],
            'end_ms_inclusive': times[last], 'sample_count': last - first + 1})
    return [rows[key] for key in sorted(rows)], notes


def considered(path, archetype):
    return (('/Characters/' in path or 'Sequoia_X_ArenaCover' in archetype) and
            not path.endswith('_PC') and not path.endswith('BaseReplayController'))


def kind_of(path, archetype):
    """Kinds follow class-name prefixes; the builder and both validators share this one rule."""
    leaf = path.rsplit('/', 1)[-1]
    if leaf == 'GameObject_Sequoia_E_Orb': return 'iso_orb'
    if leaf == 'GameObject_Sequoia_E_Shield': return 'iso_shield'
    if leaf == 'Actor_Sequoia_X_StandardArena': return 'iso_arena'
    if 'Sequoia_X_ArenaCover' in archetype: return 'iso_cover'
    if leaf.startswith('Projectile_'): return 'projectile'
    if leaf.startswith(('Pawn_', 'AIPawn_')): return 'ability_pawn'
    # Ability_, Equippable_ and any name not listed above are held, so they are kept but not world-drawn.
    return 'world_object' if leaf.startswith(WORLD) else 'equipment'


def observe(path, expected_events, pawns, statistics):
    """One bounded streaming pass; only rows that can matter are parsed."""
    opener = gzip.open if path.suffix == '.gz' else open
    budget, hasher = Budget(), hashlib.sha256()
    spawns, classes, closes, inventory = {}, {}, collections.defaultdict(list), collections.defaultdict(list)
    contexts, names, instigators, reused = collections.defaultdict(set), {}, {}, []
    arena_plays = []
    total, count = 0, 0
    needles_search = NEEDLES_RE.search
    with opener(path, 'rb') as stream:
        for count, line in enumerate(iter(lambda: stream.readline(MAX_LINE + 1), b''), 1):
            total += len(line)
            need(len(line) <= MAX_LINE and total <= STREAM_LIMIT, 'events exceed bounded ability scan limit')
            need(count <= expected_events, 'export event count differs from manifest')
            hasher.update(line)
            if count % 4096 == 0:
                budget.check()
            if needles_search(line) is None:
                continue
            row = json.loads(line)
            kind = row.get('type')
            if kind == 'actor_spawned':
                actor = row['actor_net_guid']
                class_path, archetype = row.get('replication_class_path') or '', row.get('archetype_path') or ''
                if actor in classes:
                    if considered(class_path, archetype):
                        reused.append({key: row.get(key) for key in SPAWN_FIELDS})
                    continue
                classes[actor] = class_path or archetype.replace('Default__', '')
                if considered(class_path, archetype):
                    spawns[actor] = {key: row.get(key) for key in SPAWN_FIELDS}
            elif kind == 'actor_closed':
                closes[row['actor_net_guid']].append(row['time_ms'])
            elif kind == 'export_group_received':
                payload = row.get('payload') or {}
                actor = row['actor_net_guid']
                if row.get('is_actor') and guid(payload.get('Instigator')) and actor not in instigators:
                    instigators[actor] = guid(payload['Instigator'])
                if 'AresInventory' in (row.get('export_group_path') or '') and (
                        'CurrentEquippable' in payload or 'NewCurrentEquippable' in payload):
                    character = guid(payload.get('Character')) or actor
                    if character in pawns:
                        field = 'CurrentEquippable' if 'CurrentEquippable' in payload else 'NewCurrentEquippable'
                        inventory[character].append((row['time_ms'], guid(payload[field])))
            elif kind == 'rpc_received':
                if row.get('function_name') in EFFECT_RPCS and row['actor_net_guid'] in pawns:
                    payload = row.get('payload') or {}
                    if str(payload.get('EffectContainerPackagePath')).endswith(WHILE_IN_ARENA):
                        arena_plays.append((row['time_ms'], pawns[row['actor_net_guid']]))
                    context = guid(named(payload.get('FunctionObjectValues'), 'FXC.EffectContext'))
                    if context > 0:
                        contexts[context].add(row['actor_net_guid'])
            elif kind == 'valorant_shot_received':
                equip = (row.get('shot') or {}).get('equippable') or {}
                if equip.get('class_path') and equip.get('name'):
                    names.setdefault(equip['class_path'].split('.')[0], equip['name'])
    need(count == expected_events, 'export event count differs from manifest')
    budget.check()
    statistics.update(events=count, uncompressed_bytes=total, uncompressed_sha256=hasher.hexdigest(),
                      file_sha256=sha(path), completed=True)
    return dict(spawns=spawns, classes=classes, closes=closes, inventory=inventory, contexts=contexts,
                names=names, instigators=instigators, arena_plays=arena_plays, reused=reused, lines=count)


def reduce_abilities(found, match, match_bytes, tracks, *, events_sha256, manifest_sha256, generator_sha256):
    """Turn one traversal's observations into the layer files, as bytes keyed by relative name.

    Each file pins the ones before it, so the order here is the order of the hash chain.
    """
    source, duration = match['source_replay_sha256'], match['duration_ms']
    pawns, primary, possessions = roster(match)
    closes, contexts, instigators = found['closes'], found['contexts'], found['instigators']
    files = {}
    evidence = {'schema': EVIDENCE_SCHEMA, 'source_replay_sha256': source, 'duration_ms': duration,
                'source_events_uncompressed_sha256': events_sha256, 'source_manifest_sha256': manifest_sha256,
                'counts': {'lines': found['lines'], 'actor_spawned': len(found['classes'])},
                'instigators': {str(k): v for k, v in sorted(instigators.items())}}
    files[EVIDENCE] = encode(evidence)

    # A player's own character is never an ability object; a pawn possessed for a while (a drone) is.
    characters = set(primary.values()) | {generation['character_guid'] for player in match['players']
                                          for generation in player.get('actor_generations') or []}
    objects, skipped = [], []
    for spawn in found['spawns'].values():
        path, archetype = spawn.get('replication_class_path') or '', spawn.get('archetype_path') or ''
        actor, start, location = spawn['actor_net_guid'], spawn['time_ms'], spawn.get('location')
        if actor in characters:
            continue
        kind, rotation = kind_of(path, archetype), spawn.get('rotation')
        later = [time for time in closes.get(actor, []) if time >= start] if '/Characters/' in path else []
        end = min(later, default=duration + 1)
        lifetime = {'start_ms': start, 'end_ms_exclusive': end, 'end_recorded': bool(later),
                    'end_basis': CLOSED if later else BOUND}
        # The app reads the recorded spawn of every listed row, so each one carries it.
        witness = lambda reason: skipped.append({'actor_guid': actor, 'kind': kind, 'reason': reason, 'source_spawn': spawn} | lifetime)
        if not vector(location, 'xyz'):
            spawn = spawn | {'location': None}
            witness('no finite recorded spawn location')
            continue
        if end <= start:
            witness('empty recorded lifecycle interval')
            continue
        omitted = rotation is None
        if omitted:
            witness(OMITTED)
            rotation = dict(ZERO)
        elif not vector(rotation, ('pitch', 'yaw', 'roll')):
            witness('decoded spawn rotation is not finite')
            continue
        # A possessed pawn (an agent's after-death form) counts as its player's primary pawn for the association.
        owners = sorted({primary[pawns[pawn]] for pawn in contexts.get(actor, ())})
        objects.append({'actor_guid': actor, 'class_path': path, 'archetype_path': archetype, 'kind': kind} | lifetime | {
                        'location_source_cm': [location[axis] for axis in 'xyz'], 'rotation_source_deg': rotation,
                        'rotation_basis': OMITTED_ROTATION if omitted else RECORDED_ROTATION, 'scale_source': spawn.get('scale'),
                        'position_basis': 'recorded_spawn_transform_only_no_undecoded_motion_invented',
                        'effect_context_character_guid': owners[0] if len(owners) == 1 else 0,
                        'association_basis': 'recorded_effect_context_on_character' if len(owners) == 1 else 'unresolved'})
    repeated = [{'actor_guid': spawn['actor_net_guid'], 'start_ms': spawn['time_ms'],
                 'reason': 'actor id spawned again; only its first lifetime is kept'} for spawn in found['reused']]
    objects.sort(key=lambda row: (row['start_ms'], row['actor_guid']))

    equipment = []
    for pawn, player in pawns.items():
        sequence, last = [], None
        for time, actor in sorted(found['inventory'].get(pawn, []), key=lambda item: item[0]):
            if actor != last:
                sequence.append((time, actor))
                last = actor
        for index, (time, actor) in enumerate(sequence):
            cls = found['classes'].get(actor, '')
            name = found['names'].get(cls) or cls.rsplit('/', 1)[-1] or f'#{actor}'
            if not name.startswith(('Ability_', 'Equippable_')) or name == 'Ability_Melee_Base':
                continue
            end = sequence[index + 1][0] if index + 1 < len(sequence) else duration + 1
            if time < end:
                equipment.append({'player_index': player, 'character_guid': primary[player], 'actor_guid': actor,
                                  'class_name': name, 'start_ms': time, 'end_ms_exclusive': end})
    equipment.sort(key=lambda row: (row['start_ms'], row['player_index']))
    refuse(objects or equipment, 'No recorded ability actor lifecycle or ability equipment interval was decoded.')

    arenas = [row for row in objects if row['kind'] == 'iso_arena']
    realms, unplaced = realm_intervals(arenas, found['arena_plays'], tracks({player for _, player in found['arena_plays']}), primary) if arenas and found['arena_plays'] else ([], [])
    empty_arenas = len({row['actor_guid'] for row in arenas} - {row['arena_guid'] for row in realms})
    limits = ['Actor close is a recorded lifecycle boundary, not a destruction cause.',
              'World positions and rotations are recorded spawn transforms only; no continuous ability motion or native particle simulation is reconstructed.',
              'EffectContext association is a recorded character RPC relationship, not independent proof of object ownership.',
              'Realm membership is staged only where a recorded arena effect and recorded positions inside a live arena agree.',
              f'{sum(row["reason"] == OMITTED for row in skipped)} spawn rotations were left out by the network, which it does for zero; those actors are placed with zero rotation.',
              'Kinds follow class-name prefixes. Ability_, Equippable_, Gun_ and Comp_ actors are equipment and are not world-drawn.',
              'Cooked meshes, textures, materials, ability rigs, clips and native VFX bindings are not produced by this layer.']
    kinds = dict(collections.Counter(row['kind'] for row in objects))
    audit = {'schema': AUDIT_SCHEMA, 'source_replay_sha256': source,
             'source_reduction_sha256': digest(files[EVIDENCE]),
             'source_events_uncompressed_sha256': events_sha256, 'source_manifest_sha256': manifest_sha256,
             'generator_sha256': generator_sha256, 'pawn_to_player': {str(k): v for k, v in sorted(pawns.items())},
             'counts': {'objects': len(objects), 'equipment': len(equipment), 'realms': len(realms), 'kinds': kinds},
             'unlisted_kind_classes': sorted({row['class_path'] for row in objects if row['kind'] == 'equipment' and
                                              not row['class_path'].rsplit('/', 1)[-1].startswith(WORN)}),
             'skipped_objects': skipped, 'unplaced_realm_effects': unplaced, 'repeated_spawns': repeated, 'limits': limits}
    files[AUDIT] = encode(audit)
    data = {'schema': SCHEMA, 'source_replay_sha256': source, 'duration_ms': duration,
            'source_events_sha256': events_sha256, 'source_match_data_sha256': digest(match_bytes),
            'source_audit_sha256': digest(files[AUDIT]),
            'coordinates': 'location_source_cm and rotation_source_deg are raw UE X,Y,Z; viewer uses X,-Y,Z',
            'objects': objects, 'equipment': equipment, 'realm_intervals': realms, 'iso_effect_events': [],
            'coverage': {'equipped_classes': sorted({row['class_name'] for row in equipment}),
                         'world_classes': dict(collections.Counter(row['class_path'] for row in objects if row['kind'] != 'equipment')),
                         'realm_membership': REALMS if realms else NO_REALMS, 'iso_arena_actors_without_membership': empty_arenas}, 'limits': limits}
    refuse(len({row['actor_guid'] for row in objects}) == len(objects), 'Recorded ability actor identities are not unique.')
    refuse(all(type(row['start_ms']) is int and 0 <= row['start_ms'] < row['end_ms_exclusive'] <= duration + 1
               for row in objects + equipment), 'A recorded ability interval lies outside the replay.')
    files[LAYER] = encode(data)
    refuse(len(files[LAYER]) < LAYER_LIMIT, 'The reduced ability layer exceeds the desktop byte limit.')

    # Presentation supplement: owner links from the recorded Instigator. Every actor is already in the layer.
    primaries = set(primary.values())
    known = {row['actor_guid']: row['start_ms'] for row in objects}
    owners = []
    for actor, start in sorted(known.items()):
        pawn = instigators.get(actor, 0)
        if not pawn:
            continue
        link = {'actor_guid': actor, 'instigator_pawn_guid': pawn, 'owner_actor_guid': 0}
        holder = [owner for owner, possessed, begin, finish in possessions if possessed == pawn and begin <= start <= finish]
        if pawn in primaries:
            owners.append(link | {'context_character_guid': pawn, 'basis': 'recorded Instigator primary character GUID'})
        elif len(holder) == 1:
            owners.append(link | {'context_character_guid': holder[0],
                                  'basis': 'recorded Instigator pawn linked by recorded possession interval'})
        else:
            owners.append(link | {'context_character_guid': 0,
                                  'basis': 'recorded Instigator pawn; no primary character link recorded'})
    witnesses = dict(zip(WITNESSES, (files[AUDIT], files[EVIDENCE], match_bytes, files[LAYER])))
    presentation = {'schema': PRESENTATION_SCHEMA, 'source_replay_sha256': source,
                    'source_ability_data_sha256': digest(files[LAYER]), 'duration_ms': duration,
                    'sources': [{'file': relative, 'sha256': digest(data)} for relative, data in witnesses.items()],
                    'owners': owners, 'actors': []}
    files[PRESENTATION] = encode(presentation)
    for relative, data in witnesses.items():
        files['ability_presentation/' + relative] = data
    return files


def validate_layer(path, match, match_sha256):
    """Validate the desktop contract of this reduction and return the pack manifest counts.

    The shape is what AbilityData.Load reads; the stricter rules (kinds, lifetimes, roster
    links, empty realms) are this reduction's own and do not describe hand-made layers.
    """
    data = json.loads(bounded_bytes(path, LAYER_LIMIT, LAYER))
    duration = match['duration_ms']
    need(isinstance(data, dict) and data.get('schema') == SCHEMA and
         data.get('source_replay_sha256') == match['source_replay_sha256'] and data.get('duration_ms') == duration and
         pin(match_sha256) and data.get('source_match_data_sha256') == match_sha256 and
         pin(data.get('source_audit_sha256')) and pin(data.get('source_events_sha256')),
         'ability layer source identity mismatch')
    _, primary, _ = roster(match)
    primaries = set(primary.values())
    objects, equipment = data.get('objects'), data.get('equipment')
    need(isinstance(objects, list) and isinstance(equipment, list) and (objects or equipment),
         'ability layer has no recorded actors or equipment')
    realms = data.get('realm_intervals')
    need(isinstance(realms, list) and data.get('iso_effect_events') == [],
         'ability layer claims Iso events this reduction never produces')
    seen, previous = set(), (-1, -1)
    for row in objects:
        need(isinstance(row, dict), 'ability layer actor must be an object')
        actor, start, end = row.get('actor_guid'), row.get('start_ms'), row.get('end_ms_exclusive')
        class_path, archetype, recorded = row.get('class_path'), row.get('archetype_path'), row.get('end_recorded')
        need(identity(actor) and actor not in seen and isinstance(class_path, str) and isinstance(archetype, str) and
             considered(class_path, archetype) and row.get('kind') == kind_of(class_path, archetype),
             'ability layer invalid actor identity, class or kind')
        need(type(start) is int and type(end) is int and 0 <= start < end <= duration + 1 and (start, actor) > previous and
             type(recorded) is bool and row.get('end_basis') == (CLOSED if recorded else BOUND) and
             (recorded or end == duration + 1), 'ability layer invalid actor order or lifetime')
        location = row.get('location_source_cm')
        need(isinstance(location, list) and len(location) == 3 and all(numeric(v) for v in location) and
             vector(row.get('rotation_source_deg'), ('pitch', 'yaw', 'roll')) and
             (row.get('rotation_basis') == RECORDED_ROTATION or
              row.get('rotation_basis') == OMITTED_ROTATION and row['rotation_source_deg'] == ZERO),
             'ability layer invalid spawn transform')
        context = row.get('effect_context_character_guid')
        need(type(context) is int and (context == 0 and row.get('association_basis') == 'unresolved' or
             context in primaries and row.get('association_basis') == 'recorded_effect_context_on_character'),
             'ability layer invalid effect-context association')
        seen.add(actor)
        previous = (start, actor)
    previous = (-1, -1)
    for row in equipment:
        need(isinstance(row, dict), 'ability layer equipment must be an object')
        player, start, end, name = (row.get(key) for key in ('player_index', 'start_ms', 'end_ms_exclusive', 'class_name'))
        need(type(player) is int and player in primary and primary[player] == row.get('character_guid') and
             identity(row.get('actor_guid')) and isinstance(name, str) and
             name.startswith(('Ability_', 'Equippable_')) and name != 'Ability_Melee_Base',
             'ability layer invalid equipment identity')
        need(type(start) is int and type(end) is int and 0 <= start < end <= duration + 1 and (start, player) >= previous,
             'ability layer invalid equipment order or interval')
        previous = (start, player)
    arenas = {row['actor_guid']: row for row in objects if row['kind'] == 'iso_arena'}
    previous = (-1, -1)
    for row in realms:
        need(isinstance(row, dict) and all(type(row.get(key)) is int for key in (
            'player_index', 'character_guid', 'arena_guid', 'start_ms', 'end_ms_inclusive', 'sample_count')),
            'ability layer realm must hold whole numbers')
        arena = arenas.get(row['arena_guid'])
        need(primary.get(row['player_index']) == row['character_guid'] and arena is not None and row['sample_count'] > 0 and
             arena['start_ms'] <= row['start_ms'] <= row['end_ms_inclusive'] < arena['end_ms_exclusive'] and
             (row['start_ms'], row['player_index']) > previous, 'ability layer invalid realm membership')
        previous = (row['start_ms'], row['player_index'])
    kinds = dict(collections.Counter(row['kind'] for row in objects))
    coverage = data.get('coverage')
    need(isinstance(coverage, dict) and coverage.get('realm_membership') == (REALMS if realms else NO_REALMS) and
         coverage.get('equipped_classes') == sorted({row['class_name'] for row in equipment}) and
         coverage.get('world_classes') == dict(collections.Counter(
             row['class_path'] for row in objects if row['kind'] != 'equipment')) and
         coverage.get('iso_arena_actors_without_membership') == len(set(arenas) - {row['arena_guid'] for row in realms}),
         'ability layer coverage summary differs from its rows')
    return {'objects': len(objects), 'equipment': len(equipment), 'realms': len(realms), 'kinds': kinds}


def validate_presentation(path, layer_path, match, match_sha256):
    """Recheck what ReplayAbilityPresentation.Load requires, against the pinned layer and match.

    The witness closure is exactly the four files this reduction writes. Returns the pack
    manifest counts. The layer itself is validated separately by validate_layer.
    """
    path = Path(path)
    raw, layer_raw = bounded_bytes(path, PRESENTATION_LIMIT, 'ability-presentation.json'), bounded_bytes(layer_path, LAYER_LIMIT, LAYER)
    value, layer = json.loads(raw), json.loads(layer_raw)
    duration, replay = match['duration_ms'], match['source_replay_sha256']
    need(isinstance(value, dict) and value.get('schema') == PRESENTATION_SCHEMA and
         value.get('source_replay_sha256') == replay and value.get('duration_ms') == duration and
         value.get('source_ability_data_sha256') == digest(layer_raw), 'ability presentation source identity mismatch')
    sources = value.get('sources')
    need(isinstance(sources, list) and all(isinstance(source, dict) for source in sources) and
         [source.get('file') for source in sources] == list(WITNESSES), 'ability presentation witness closure differs')
    witness = {}
    for source in sources:
        file = path.parent / source['file']
        need(file.is_file() and not file.is_symlink(), 'ability presentation witness is missing: ' + source['file'])
        witness[source['file']] = bounded_bytes(file, WITNESS_LIMIT, source['file'])
        need(digest(witness[source['file']]) == source.get('sha256'), 'ability presentation witness changed: ' + source['file'])
    audit_raw, evidence_raw, match_raw, original_raw = (witness[name] for name in WITNESSES)
    need(digest(match_raw) == match_sha256 and original_raw == layer_raw,
         'ability presentation match or layer witness differs from the pinned products')
    audit, evidence = json.loads(audit_raw), json.loads(evidence_raw)
    need(isinstance(audit, dict) and audit.get('schema') == AUDIT_SCHEMA and audit.get('source_replay_sha256') == replay and
         isinstance(evidence, dict) and evidence.get('schema') == EVIDENCE_SCHEMA and
         evidence.get('source_replay_sha256') == replay and audit.get('source_reduction_sha256') == digest(evidence_raw) and
         layer.get('source_audit_sha256') == digest(audit_raw), 'ability presentation audit or reduction witness differs')
    omitted = {}
    for item in audit['skipped_objects']:
        spawn = item.get('source_spawn') if isinstance(item, dict) else None
        need(isinstance(spawn, dict) and 'rotation' in spawn and 'location' in spawn,
             'ability audit has an omission without the spawn witness the app reads')
        if spawn['rotation'] is not None or not isinstance(spawn['location'], dict):
            continue
        actor, start, end = item.get('actor_guid'), item.get('start_ms'), item.get('end_ms_exclusive')
        need(identity(actor) and actor not in omitted and type(start) is int and type(end) is int and
             type(item.get('end_recorded')) is bool and vector(spawn['location'], 'xyz'), 'ability audit omission witness is invalid')
        omitted[actor] = (spawn.get('replication_class_path'), spawn.get('archetype_path'), start, end,
                          item['end_recorded'], [spawn['location'][axis] for axis in 'xyz'])
    instigators = evidence.get('instigators')
    need(isinstance(instigators, dict) and all(re.fullmatch('[1-9][0-9]{0,9}', key) and identity(pawn)
                                               for key, pawn in instigators.items()), 'ability Instigator witness is invalid')
    instigators = {int(key): pawn for key, pawn in instigators.items()}
    players = match['players']
    primaries = {player['character_guid'] for player in players}
    need(len(primaries) == len(players) and all(
        isinstance(player.get('possessing_other_pawn'), list) and all(
            isinstance(interval, list) and len(interval) >= 3 and all(type(v) is int for v in interval[:3])
            for interval in player['possessing_other_pawn']) for player in players),
        'match possession witness is missing or invalid')
    _, _, possessions = roster(match)
    need(omitted and instigators and primaries,
         'no rotation-less recorded actor or recorded Instigator is available; the app reader requires both')
    known = {row['actor_guid']: row['start_ms'] for row in layer['objects']}
    actors, owners = value.get('actors'), value.get('owners')
    need(actors == [] and isinstance(owners, list) and len(owners) <= MAX_OWNERS,
         'ability presentation repeats layer actors or exceeds the app bound')
    for row in layer['objects']:
        if row['rotation_basis'] == OMITTED_ROTATION:
            need(omitted.get(row['actor_guid']) == (row['class_path'], row['archetype_path'], row['start_ms'], row['end_ms_exclusive'],
                                                    row['end_recorded'], row['location_source_cm']),
                 'zero-rotation ability actor differs from its recorded omission witness')
    seen = set()
    for row in owners:
        need(isinstance(row, dict), 'ability owner link must be an object')
        actor, pawn, owner, context, basis = (row.get(key) for key in (
            'actor_guid', 'instigator_pawn_guid', 'owner_actor_guid', 'context_character_guid', 'basis'))
        need(identity(actor) and actor not in seen and actor in known and identity(pawn) and owner == 0 and
             type(owner) is int and type(context) is int and isinstance(basis, str) and basis.strip() and
             pawn == instigators.get(actor), 'ability owner link differs from its recorded Instigator witness')
        need(context == 0 or context in primaries and (pawn == context or any(
            holder == context and possessed == pawn and begin <= known[actor] <= finish
            for holder, possessed, begin, finish in possessions)),
            'ability owner link lacks recorded character or possession proof')
        seen.add(actor)
    return {'actors': 0, 'owners': len(owners)}


def build(export, match_path, out):
    export, match_path, out = Path(export), Path(match_path), Path(out)
    need(not out.exists(), 'ability layer output directory must be new')
    manifest_bytes = bounded_bytes(export / 'manifest.json', 4 << 20, 'export manifest.json')
    match_bytes = bounded_bytes(match_path, (8 << 20) + 1, 'match-data.json')
    manifest, match = json.loads(manifest_bytes.decode('utf-8-sig')), json.loads(match_bytes.decode('utf-8-sig'))
    need(manifest.get('schema_version') in SCHEMAS and manifest.get('parse_status') == 'completed' and
         manifest.get('total_diagnostic_count') == 0, 'completed diagnostic-free schema 8 or 9 export required')
    source, duration = manifest.get('source_sha256'), match.get('duration_ms')
    need(pin(source) and match.get('schema') == 'mvm-match-data-1' and match.get('source_replay_sha256') == source and
         match.get('replay_build') == manifest.get('replay_build') and type(duration) is int and
         0 <= duration == manifest.get('duration_ms'), 'ability layer match/export identity mismatch')
    event_count = manifest.get('counts', {}).get('events')
    need(type(event_count) is int and event_count > 0, 'invalid export event count')
    pawns, _, _ = roster(match)
    match_sha256, statistics = digest(match_bytes), {'completed': False}
    found = observe(source_stream(export, 'events.ndjson'), event_count, pawns, statistics)
    report = dict(schema=MANIFEST_SCHEMA, source_replay_sha256=source, replay_build=manifest.get('replay_build'),
                  duration_ms=duration, parser_schema_version=manifest['schema_version'], producer_sha256=sha(Path(__file__)),
                  inputs={'match_sha256': match_sha256, 'export_manifest_sha256': digest(manifest_bytes), 'events': statistics},
                  limitations=LIMITATIONS)
    out.mkdir(parents=True)

    def write(files, names):
        for name in names:
            (out / name).parent.mkdir(parents=True, exist_ok=True)
            (out / name).write_bytes(files[name])
        return [{'file': name, 'sha256': digest(files[name]), 'bytes': len(files[name])} for name in names]

    def reason(prefix, error):
        return (prefix + ' '.join(str(error).split()))[:512]

    def finish():
        (out / 'manifest.json').write_text(json.dumps(report, indent=2, allow_nan=False) + '\n', encoding='ascii')
        return report

    # Only replay-content limits and a failed self-check withhold; a malformed stream still fails loudly.
    refused = (ValueError, KeyError, TypeError, AttributeError)
    try:
        files = reduce_abilities(found, match, match_bytes,
                                 lambda wanted: read_tracks(match_path.with_name('player-tracks.bin'), len(match['players']), wanted), events_sha256=statistics['uncompressed_sha256'],
                                 manifest_sha256=digest(manifest_bytes), generator_sha256=report['producer_sha256'])
    except Withheld as error:
        report.update(status='withheld', reason=reason('', error))
        return finish()
    pins = write(files, (LAYER, AUDIT, EVIDENCE))
    try:
        counts = validate_layer(out / LAYER, match, match_sha256)
    except refused as error:
        for name in (LAYER, AUDIT, EVIDENCE):
            (out / name).unlink()
        report.update(status='withheld', reason=reason('The reduced ability layer failed its own validation: ', error))
        return finish()
    report.update(status='reduced', counts=counts, output=pins[0], evidence=pins[1:])
    pins = write(files, (PRESENTATION, *('ability_presentation/' + relative for relative in WITNESSES)))
    try:
        actual = validate_presentation(out / PRESENTATION, out / LAYER, match, match_sha256)
        report['presentation'] = pins[0] | {'status': 'reduced', 'counts': actual, 'witnesses': pins[1:]}
    except refused as error:
        shutil.rmtree(out / 'ability_presentation')
        report['presentation'] = {'status': 'withheld', 'reason': reason('Presentation supplement withheld: ', error)}
    return finish()


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--export', type=Path, required=True)
    parser.add_argument('--match', type=Path, required=True)
    parser.add_argument('--out', type=Path, required=True)
    args = parser.parse_args()
    print(json.dumps(build(args.export, args.match, args.out)))
