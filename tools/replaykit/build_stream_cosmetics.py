"""Reduce a schema 8/9 event export to the recorded weapon appearance layer (mvm-source-cosmetics-1).

Every gun actor names its skin, level, chroma and buddy once at spawn; a decoder that also describes
Ability_Melee_Base supplies the same for knives. Older decodes without those rows simply carry no knife
appearance. Nothing is guessed: a tuple key exists only when all three asset paths were recorded.
Equipment intervals and actor lifetimes come from the weapon-state layer of the same match, so both
layers always agree. Not in a replay at all: player cards, titles and sprays.

  build_stream_cosmetics.py --export DIR --match match-data.json --weapon-state weapon-state-data.json --out NEWDIR
"""
# Embedded Python does not add a script directory to its isolated search path.
import sys as _sys
from pathlib import Path as _Path
_sys.path.insert(0, str(_Path(__file__).resolve().parent))

import argparse
import collections
import gzip
import hashlib
import json
from pathlib import Path

GUNS = '/Game/Equippables/Guns/'
MELEE = '/Game/Equippables/Melee/'
# layer field -> replicated property
FIELDS = {'primary': 'OwningPrimaryDataAsset', 'skin': 'SkinDataAsset', 'level': 'SkinLevelDataAsset',
          'chroma': 'ChromaDataAsset', 'charm': 'CharmDataAsset', 'charm_level': 'CharmLevelDataAsset'}
ATTACHMENTS = 'AttachmentDataAssets'
IDENTITY = ('skin', 'level', 'chroma')


def need(condition, message):
    if not condition:
        raise ValueError(message)


def sha_file(path):
    digest = hashlib.sha256()
    with Path(path).open('rb') as stream:
        for block in iter(lambda: stream.read(1 << 20), b''):
            digest.update(block)
    return digest.hexdigest()


def package(path):
    """/Game/A/B.Default__B_C -> /Game/A/B; anything that is not a game package stays unresolved."""
    if not isinstance(path, str):
        return None
    path = path.split('.', 1)[0]
    return path if path.startswith('/Game/') else None


def tuple_key(skin, level, chroma):
    return hashlib.sha256('\n'.join((skin, level, chroma)).encode('utf-8')).hexdigest()[:20]


def reference(value):
    """(guid, package) of a replicated object reference; schema 8 carries only the guid."""
    if isinstance(value, dict):
        guid, path = value.get('net_guid'), package(value.get('path'))
    else:
        guid, path = value, None
    return (guid, path) if type(guid) is int and 0 <= guid < 2**31 else None


def fill(intervals):
    """Closed intervals without holes: the time between two of them is a known 'nothing recorded' (actor 0)."""
    out = []
    for row in intervals:
        start, end, actor = row['start_ms'], row['end_ms'], row['actor_guid']
        need(start <= end and (not out or start > out[-1]['end_ms']), 'weapon-state equipment order')
        if out and start > out[-1]['end_ms'] + 1:
            out.append({'start_ms': out[-1]['end_ms'] + 1, 'end_ms': start - 1, 'actor_guid': 0})
        out.append({'start_ms': start, 'end_ms': end, 'actor_guid': actor})
    return out


def appearance_rows(event_path):
    """(line number, event) of the rows that can carry an appearance; other lines are only counted."""
    opener = gzip.open if event_path.suffix == '.gz' else open
    number = 0
    with opener(event_path, 'rb') as stream:
        for number, line in enumerate(iter(lambda: stream.readline(16 << 20), b''), 1):
            need(len(line) < 16 << 20, 'event line exceeds 16 MiB bounded-reader limit')
            if b'/Game/Equippables/' not in line or b'"export_group_received"' not in line:
                continue
            event = json.loads(line)
            group = event.get('export_group_path') or ''
            if event['type'] == 'export_group_received' and event.get('is_actor') and group.startswith((GUNS, MELEE)):
                yield number, event
    yield number, None


def build(export, match_path, weapon_path, out):
    export, match_path, weapon_path, out = (Path(p).resolve() for p in (export, match_path, weapon_path, out))
    need(not out.exists(), 'output directory must be new: ' + str(out))
    manifest = json.loads((export / 'manifest.json').read_text(encoding='utf-8'))
    match = json.loads(match_path.read_text(encoding='utf-8'))
    state = json.loads(weapon_path.read_text(encoding='utf-8'))
    replay, duration = manifest['source_sha256'], manifest['duration_ms']
    need(manifest['schema_version'] in (8, 9) and manifest['parse_status'].lower() == 'completed', 'complete schema 8 or 9 export required')
    need(match['schema'] == 'mvm-match-data-1' and state['schema'] == 'mvm-recorded-weapon-state-1', 'match and weapon-state layers required')
    need(all(d['source_replay_sha256'] == replay and d['duration_ms'] == duration for d in (match, state)), 'replay identity mismatch')
    roster = [p['character_guid'] for p in match['players']]
    need([p['character_guid'] for p in state['players']] == roster, 'weapon-state roster differs from the match')
    event_path = export / 'events.ndjson.gz'
    if not event_path.is_file():
        event_path = export / 'events.ndjson'
    need(event_path.is_file(), 'events.ndjson[.gz] required')
    actors = {w['actor_guid']: w for w in state['weapons']}
    # The fields of an actor accumulate: a later partial row changes only what it names.
    known, states, owners, classes = {}, collections.defaultdict(list), collections.defaultdict(list), {}
    counts = collections.Counter()
    for number, event in appearance_rows(event_path):
        if event is None:
            need(number == manifest['counts']['events'], 'stream event count differs from manifest')
            counts['event_rows'] = number
            break
        payload, guid = event.get('payload') or {}, event['actor_net_guid']
        owner = reference(payload.get('Owner')) if 'Owner' in payload else None
        seen = {name: reference(payload[prop]) for name, prop in FIELDS.items() if prop in payload}
        items = payload.get(ATTACHMENTS)
        if not seen and owner is None and not isinstance(items, list):
            continue
        actor = actors.get(guid)
        time, packet = event['time_ms'], event.get('packet_id', 0)
        if actor is None or not actor['spawn_ms'] <= time < actor['close_ms']:
            counts['rows_outside_a_recorded_lifetime'] += 1
            continue
        classes[guid] = package(event['export_group_path'])
        if owner is not None:
            row = {'time_ms': time, 'guid': owner[0]}
            if not owners[guid] or owners[guid][-1]['guid'] != row['guid']:
                owners[guid].append(row)
        mark = {'observed_ms': time, 'packet': packet, 'wire_line': number}
        fields = known.setdefault(guid, {})
        changed = False
        for name, value in seen.items():
            if value is None:
                counts['unreadable_references'] += 1
                continue
            fields[name] = {'guid': value[0], 'path': value[1], **mark}
            changed = True
        if isinstance(items, list):
            resolved = [(i, reference(v)) for i, v in enumerate(items)]
            fields['attachments'] = {'resolved_items': [{'index': i, 'value': {'guid': v[0], 'path': v[1]}, **mark}
                                                        for i, v in resolved if v is not None]}
            changed = True
        if not changed:
            continue
        row = {'time_ms': time, 'packet': packet}
        paths = [fields.get(name, {}).get('path') for name in IDENTITY]
        if all(paths):
            row['asset_tuple_key'] = tuple_key(*paths)
        else:
            counts['appearances_without_a_full_identity'] += 1
        row['fields'] = dict(fields)
        # The last observation of a millisecond wins, as in the weapon-state layer.
        if states[guid] and states[guid][-1]['time_ms'] == time:
            states[guid].pop()
        states[guid].append(row)
    tuples, weapons = {}, []
    for guid in sorted(states):
        weapons.append({'actor_guid': guid, 'class_path': classes[guid], 'spawn_ms': actors[guid]['spawn_ms'],
                        'close_ms': actors[guid]['close_ms'], 'appearance_states': states[guid], 'owner_updates': owners[guid]})
        for row in states[guid]:
            if 'asset_tuple_key' in row:
                paths = [row['fields'][name]['path'] for name in IDENTITY]
                entry = tuples.setdefault(row['asset_tuple_key'], {'key': row['asset_tuple_key'], **dict(zip(IDENTITY, paths)),
                    'class_path': classes[guid], 'primary': (row['fields'].get('primary') or {}).get('path'), 'weapon_guids': []})
                if guid not in entry['weapon_guids']:
                    entry['weapon_guids'].append(guid)
    need(weapons, 'no weapon appearance rows were decoded')
    charms = {row['fields']['charm_level']['path'] for rows in states.values() for row in rows
              if (row['fields'].get('charm_level') or {}).get('path')}
    held = {i['actor_guid'] for p in state['players'] for i in p['equipment_intervals']} & actors.keys()
    guns = {g for g in held if (actors[g].get('class_path') or '').startswith(GUNS)}
    knives = {g for g in held if (actors[g].get('class_path') or '').startswith(MELEE)}
    counts.update({'weapons': len(weapons), 'asset_tuples': len(tuples), 'buddies': len(charms),
                   'held_guns': len(guns), 'held_guns_with_appearance': len(guns & states.keys()),
                   'held_knives': len(knives), 'held_knives_with_appearance': len(knives & states.keys())})
    absent = {}
    if knives and not knives & states.keys():
        absent['knife_skins'] = 'This decode carries no knife appearance rows; knives use their default look.'
    if not any('attachments' in row['fields'] for rows in states.values() for row in rows):
        absent['attachments'] = 'This decode carries no weapon attachment lists; each gun uses its standard attachments.'
    product = {'schema': 'mvm-source-cosmetics-1', 'source_replay_sha256': replay, 'duration_ms': duration,
        'players': [{'index': p['index'], 'character_guid': p['character_guid'], 'equipment_intervals': fill(p['equipment_intervals'])}
                    for p in state['players']],
        'weapons': weapons, 'asset_tuples': [tuples[k] for k in sorted(tuples)],
        'appearance_basis': 'Object references replicated by the weapon actor itself; a key needs skin, level and chroma.',
        'absent_channels': absent}
    encoded = (json.dumps(product, indent=1, ensure_ascii=True) + '\n').encode('utf-8')
    need(len(encoded) < 32 << 20, 'cosmetics file outside desktop byte limit')
    summary = {'schema': 'mvm-stream-cosmetics-build-1', 'source_replay_sha256': replay, 'duration_ms': duration,
        'builder': {'path': 'tools/replaykit/build_stream_cosmetics.py', 'sha256': sha_file(__file__)},
        'inputs': {'export_manifest': sha_file(export / 'manifest.json'), 'match': sha_file(match_path), 'weapon_state': sha_file(weapon_path)},
        'counts': dict(sorted(counts.items())), 'absent_channels': absent,
        'output': {'file': 'cosmetic-data.json', 'sha256': hashlib.sha256(encoded).hexdigest(), 'bytes': len(encoded)}}
    out.mkdir(parents=True)
    (out / 'cosmetic-data.json').write_bytes(encoded)
    (out / 'manifest.json').write_text(json.dumps(summary, indent=1) + '\n', encoding='utf-8', newline='\n')
    print(json.dumps(summary['counts'] | {'output_sha256': summary['output']['sha256']}))
    return summary


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    for name in ('export', 'match', 'weapon-state', 'out'):
        parser.add_argument('--' + name, required=True)
    args = parser.parse_args()
    build(args.export, args.match, args.weapon_state, args.out)


if __name__ == '__main__':
    main()
