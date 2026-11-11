"""Reduce recorded ability actor lifecycles and equipment to an mvm-ability-data-1 desktop layer.

Reads only a completed decoded event stream and its validated match data. Positions and
rotations are recorded spawn transforms; no motion, ownership, realm membership or visual
is inferred. A channel close is a lifecycle boundary, not a destruction cause.

Rotation-less actors whose class the app has reviewed (smoke zones and similar radial
effects) are offered again in an mvm-ability-presentation-1 supplement, with their recorded
position and lifetime, a labelled neutral orientation and owner links taken from the
recorded Instigator. The supplement is withheld on its own when the app reader would
refuse it; the whole layer is withheld, with a reason, when a replay-content limit is hit.

This is NOT build_stream_abilities.py, which keeps typed flash/wall observations as
evidence only. Nothing here decodes a replay, reads game files, or produces meshes,
materials, rigs, clips or native VFX bindings. Layer files keep the two-space CRLF JSON
of the first installed layer, so equal inputs give equal bytes on every platform.
"""
import sys
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parent))

import argparse
import collections
import gzip
import hashlib
import json
import math
import re
import shutil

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
MAX_OWNERS, MAX_ACTORS = 4096, 1024
CLOSED, BOUND = 'recorded_actor_channel_closed', 'replay_end_bound_not_a_destruction'
KINDS = ('equipment', 'iso_orb', 'iso_shield', 'iso_arena', 'iso_cover', 'projectile', 'ability_pawn', 'world_object')
EFFECT_RPCS = ('MulticastPlayContinuousEffect', 'MulticastPlayOneShotEffect')
NEEDLES = (b'"actor_spawned"', b'"actor_closed"', b'"valorant_shot_received"', b'"Instigator"', b'CurrentEquippable',
           b'"MulticastPlayContinuousEffect"', b'"MulticastPlayOneShotEffect"')
SPAWN_FIELDS = ('time_ms', 'actor_net_guid', 'archetype_path', 'replication_class_path', 'location', 'rotation', 'scale')
# Mirrors ReplayAbilityPresentation.AllowedPolicy in the app: classes reviewed for a missing spawn rotation.
RADIAL = {
    '/Game/Characters/Smonk/S0/Ability_E/MapTargetSmoke/GameObject_Smonk_NewSmoke',
    '/Game/Characters/Smonk/S0/Ability_E/MapTargetSmoke/GameObject_Smonk_NewSmoke_PDS',
    '/Game/Characters/Smonk/S0/Ability_Q/DebuffKnife/DecayLauncher/GameObject_Smonk_Q_DecayExplosion',
    '/Game/Characters/Wraith/S0/Ability_4/Zone_Wraith_4_Smoke',
    '/Game/Characters/Wushu/S0/Ability_4/GameObject_Wushu_4_SmokeZone',
    '/Game/Characters/Hunter/S0/Ability_Q/GameObject_Hunter_Q_SonarPing',
    '/Game/Characters/Hunter/S0/Ability_4/GameObject_Hunter_4_ExplosiveBolt_Explosion',
}
BILLBOARD = {
    '/Game/Characters/Vampire/S0/Ability_Q/GameObject_Vampire_Q_Heal_HealPool_High',
    '/Game/Characters/Vampire/S0/Ability_Q/GameObject_Vampire_Q_Heal_HealPool_AutoActivate',
    '/Game/Characters/Vampire/S0/Ability_4/GameObject_Vampire_4_NearsightAOE_Source',
}
LIMITATIONS = [
    'Spawn transforms and channel lifetimes only; no ability motion, particle simulation or native visual is produced.',
    'EffectContext and Instigator links are recorded relationships, not independent proof of object ownership.',
    'Realm membership and Iso effect events are absent, never inferred from positions.',
    'Actors without a decoded spawn rotation are omitted from the layer; only app-reviewed classes return in the presentation supplement.',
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


def considered(path, archetype):
    return (('/Characters/' in path or 'Sequoia_X_ArenaCover' in archetype) and
            not path.endswith('_PC') and not path.endswith('BaseReplayController'))


def kind_of(path, archetype):
    """Kinds follow class-name prefixes; anything else stays equipment and is not world-drawn."""
    leaf = path.rsplit('/', 1)[-1]
    if leaf == 'GameObject_Sequoia_E_Orb': return 'iso_orb'
    if leaf == 'GameObject_Sequoia_E_Shield': return 'iso_shield'
    if leaf == 'Actor_Sequoia_X_StandardArena': return 'iso_arena'
    if 'Sequoia_X_ArenaCover' in archetype: return 'iso_cover'
    if leaf.startswith('Projectile_'): return 'projectile'
    if leaf.startswith('Pawn_'): return 'ability_pawn'
    if leaf.startswith(('GameObject_', 'Patch_')): return 'world_object'
    return 'equipment'


def policy(path):
    if path in BILLBOARD:
        return 'inferred neutral billboard local frame'
    return 'inferred neutral radial local frame' if path in RADIAL else None


def observe(path, expected_events, pawns, statistics):
    """One bounded streaming pass; only rows that can matter are parsed."""
    opener = gzip.open if path.suffix == '.gz' else open
    budget, hasher = Budget(), hashlib.sha256()
    spawns, classes, closes, inventory = {}, {}, collections.defaultdict(list), collections.defaultdict(list)
    contexts, names, instigators, reused = collections.defaultdict(set), {}, {}, False
    total, count = 0, 0
    with opener(path, 'rb') as stream:
        for count, line in enumerate(iter(lambda: stream.readline(MAX_LINE + 1), b''), 1):
            total += len(line)
            need(len(line) <= MAX_LINE and total <= STREAM_LIMIT, 'events exceed bounded ability scan limit')
            need(count <= expected_events, 'export event count differs from manifest')
            hasher.update(line)
            if count % 4096 == 0:
                budget.check()
            if not any(needle in line for needle in NEEDLES):
                continue
            row = json.loads(line)
            kind = row.get('type')
            if kind == 'actor_spawned':
                actor = row['actor_net_guid']
                if actor in classes:
                    reused = True
                    continue
                class_path, archetype = row.get('replication_class_path') or '', row.get('archetype_path') or ''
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
                    context = guid(named((row.get('payload') or {}).get('FunctionObjectValues'), 'FXC.EffectContext'))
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
                names=names, instigators=instigators, reused=reused, lines=count)


def reduce_abilities(found, match, match_bytes, *, events_sha256, manifest_sha256, generator_sha256):
    """Turn one traversal's observations into the layer files, as bytes keyed by relative name.

    Each file pins the ones before it, so the order here is the order of the hash chain.
    """
    refuse(not found['reused'], 'A decoded actor GUID is spawned more than once; GUID reuse is unsupported.')
    source, duration = match['source_replay_sha256'], match['duration_ms']
    pawns, primary, possessions = roster(match)
    closes, contexts, instigators = found['closes'], found['contexts'], found['instigators']
    files = {}
    evidence = {'schema': EVIDENCE_SCHEMA, 'source_replay_sha256': source, 'duration_ms': duration,
                'source_events_uncompressed_sha256': events_sha256, 'source_manifest_sha256': manifest_sha256,
                'counts': {'lines': found['lines'], 'actor_spawned': len(found['classes'])},
                'instigators': {str(k): v for k, v in sorted(instigators.items())}}
    files[EVIDENCE] = encode(evidence)

    objects, skipped = [], []
    for spawn in found['spawns'].values():
        path, archetype = spawn.get('replication_class_path') or '', spawn.get('archetype_path') or ''
        actor, start, location = spawn['actor_net_guid'], spawn['time_ms'], spawn.get('location')
        if not vector(location, 'xyz'):
            skipped.append({'actor_guid': actor, 'reason': 'no finite recorded spawn location'})
            continue
        later = [time for time in closes.get(actor, []) if time >= start] if '/Characters/' in path else []
        end = min(later, default=duration + 1)
        if end <= start:
            skipped.append({'actor_guid': actor, 'reason': 'empty recorded lifecycle interval'})
            continue
        kind, rotation = kind_of(path, archetype), spawn.get('rotation')
        lifetime = {'start_ms': start, 'end_ms_exclusive': end, 'end_recorded': bool(later),
                    'end_basis': CLOSED if later else BOUND}
        if not vector(rotation, ('pitch', 'yaw', 'roll')):
            skipped.append({'actor_guid': actor, 'kind': kind,
                            'reason': 'decoded spawn rotation absent; omitted from loader objects',
                            'source_spawn': spawn} | lifetime)
            continue
        # A possessed pawn (an agent's after-death form) counts as its player's primary pawn for the association.
        owners = sorted({primary[pawns[pawn]] for pawn in contexts.get(actor, ())})
        objects.append({'actor_guid': actor, 'class_path': path, 'archetype_path': archetype, 'kind': kind} | lifetime | {
                        'location_source_cm': [location[axis] for axis in 'xyz'], 'rotation_source_deg': rotation,
                        'rotation_basis': 'recorded_spawn_rotation', 'scale_source': spawn.get('scale'),
                        'position_basis': 'recorded_spawn_transform_only_no_undecoded_motion_invented',
                        'effect_context_character_guid': owners[0] if len(owners) == 1 else 0,
                        'association_basis': 'recorded_effect_context_on_character' if len(owners) == 1 else 'unresolved'})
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

    arenas = sum(row['kind'] == 'iso_arena' for row in objects)
    limits = ['Actor close is a recorded lifecycle boundary, not a destruction cause.',
              'World positions and rotations are recorded spawn transforms only; no continuous ability motion or native particle simulation is reconstructed.',
              'EffectContext association is a recorded character RPC relationship, not independent proof of object ownership.',
              'Realm membership is absent: no player-to-arena membership is staged and none is inferred from positions.',
              f'{sum("rotation absent" in row["reason"] for row in skipped)} spawn rotations are absent in the decoded export; those actors are omitted.',
              'Kinds follow class-name prefixes (Projectile_, Pawn_, GameObject_, Patch_, Iso specials). Other prefixes fall back to equipment and are not world-drawn.',
              'Cooked meshes, textures, materials, ability rigs, clips and native VFX bindings are not produced by this layer.']
    kinds = dict(collections.Counter(row['kind'] for row in objects))
    audit = {'schema': AUDIT_SCHEMA, 'source_replay_sha256': source,
             'source_reduction_sha256': digest(files[EVIDENCE]),
             'source_events_uncompressed_sha256': events_sha256, 'source_manifest_sha256': manifest_sha256,
             'generator_sha256': generator_sha256, 'pawn_to_player': {str(k): v for k, v in sorted(pawns.items())},
             'counts': {'objects': len(objects), 'equipment': len(equipment), 'realms': 0, 'kinds': kinds},
             'skipped_objects': skipped, 'limits': limits}
    files[AUDIT] = encode(audit)
    data = {'schema': SCHEMA, 'source_replay_sha256': source, 'duration_ms': duration,
            'source_events_sha256': events_sha256, 'source_match_data_sha256': digest(match_bytes),
            'source_audit_sha256': digest(files[AUDIT]),
            'coordinates': 'location_source_cm and rotation_source_deg are raw UE X,Y,Z; viewer uses X,-Y,Z',
            'objects': objects, 'equipment': equipment, 'realm_intervals': [], 'iso_effect_events': [],
            'coverage': {'equipped_classes': sorted({row['class_name'] for row in equipment}),
                         'world_classes': dict(collections.Counter(row['class_path'] for row in objects if row['kind'] != 'equipment')),
                         'realm_membership': 'absent_not_inferred', 'iso_arena_actors_without_membership': arenas}, 'limits': limits}
    refuse(len({row['actor_guid'] for row in objects}) == len(objects), 'Recorded ability actor identities are not unique.')
    refuse(all(type(row['start_ms']) is int and 0 <= row['start_ms'] < row['end_ms_exclusive'] <= duration + 1
               for row in objects + equipment), 'A recorded ability interval lies outside the replay.')
    files[LAYER] = encode(data)
    refuse(len(files[LAYER]) < LAYER_LIMIT, 'The reduced ability layer exceeds the desktop byte limit.')

    # Presentation supplement: reviewed rotation-less classes, plus owner links from the recorded Instigator.
    recovered = []
    for item in skipped:
        spawn = item.get('source_spawn')
        if not spawn or policy(spawn['replication_class_path']) is None:
            continue
        location = spawn['location']
        recovered.append({'actor_guid': item['actor_guid'], 'class_path': spawn['replication_class_path'],
                          'archetype_path': spawn['archetype_path'], 'start_ms': item['start_ms'],
                          'end_ms_exclusive': item['end_ms_exclusive'], 'end_recorded': item['end_recorded'],
                          'location_source_cm': [location[axis] for axis in 'xyz'],
                          'orientation_evidence': policy(spawn['replication_class_path']), 'anchor_only': False})
    primaries = set(primary.values())
    known = {row['actor_guid']: row['start_ms'] for row in objects} | {row['actor_guid']: row['start_ms'] for row in recovered}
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
                    'owners': owners, 'actors': recovered}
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
    need(data.get('realm_intervals') == [] and data.get('iso_effect_events') == [],
         'ability layer claims realm membership or Iso events this reduction never produces')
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
             vector(row.get('rotation_source_deg'), ('pitch', 'yaw', 'roll')), 'ability layer invalid spawn transform')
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
        need(type(player) is int and 0 <= player < 10 and primary.get(player) == row.get('character_guid') and
             identity(row.get('actor_guid')) and isinstance(name, str) and
             name.startswith(('Ability_', 'Equippable_')) and name != 'Ability_Melee_Base',
             'ability layer invalid equipment identity')
        need(type(start) is int and type(end) is int and 0 <= start < end <= duration + 1 and (start, player) >= previous,
             'ability layer invalid equipment order or interval')
        previous = (start, player)
    kinds = dict(collections.Counter(row['kind'] for row in objects))
    coverage = data.get('coverage')
    need(isinstance(coverage, dict) and coverage.get('realm_membership') == 'absent_not_inferred' and
         coverage.get('equipped_classes') == sorted({row['class_name'] for row in equipment}) and
         coverage.get('world_classes') == dict(collections.Counter(
             row['class_path'] for row in objects if row['kind'] != 'equipment')) and
         coverage.get('iso_arena_actors_without_membership') == kinds.get('iso_arena', 0),
         'ability layer coverage summary differs from its rows')
    return {'objects': len(objects), 'equipment': len(equipment), 'realms': 0, 'kinds': kinds}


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
    need(isinstance(actors, list) and len(actors) <= MAX_ACTORS and isinstance(owners, list) and len(owners) <= MAX_OWNERS,
         'ability presentation row count exceeds the app bound')
    for row in actors:
        need(isinstance(row, dict), 'recovered ability actor must be an object')
        actor, start, end, position = (row.get(key) for key in ('actor_guid', 'start_ms', 'end_ms_exclusive', 'location_source_cm'))
        class_path, archetype = row.get('class_path'), row.get('archetype_path')
        need(identity(actor) and actor not in known and type(start) is int and type(end) is int and
             0 <= start < end <= duration + 1 and isinstance(position, list) and len(position) == 3 and
             all(numeric(v) for v in position), 'recovered ability actor has invalid identity or bounds')
        need(isinstance(class_path, str) and policy(class_path) is not None and row.get('orientation_evidence') == policy(class_path) and
             row.get('anchor_only') is False, 'recovered ability actor uses an unreviewed missing-rotation policy')
        need(isinstance(archetype, str) and archetype.strip() and type(row.get('end_recorded')) is bool and
             omitted.get(actor) == (class_path, archetype, start, end, row['end_recorded'], position),
             'recovered ability actor differs from its recorded omission witness')
        known[actor] = start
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
    return {'actors': len(actors), 'owners': len(owners)}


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
        files = reduce_abilities(found, match, match_bytes, events_sha256=statistics['uncompressed_sha256'],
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
