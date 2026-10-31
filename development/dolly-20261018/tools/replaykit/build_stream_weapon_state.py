"""Reduce schema-8 plain/gzip events to a bounded, partial weapon-state layer.

Only source-observed equipment, actor lifetimes and named native ammo components
populate the desktop contract. Shot fields are retained as observations, never
converted into animation/reload states. No historical builders or assets needed.
Run from the workspace root with --export DIR --match match-data.json --out NEWDIR.
"""
import argparse
import collections
import ctypes
import gzip
import hashlib
import json
import os
from pathlib import Path


INVENTORY = '/Script/ShooterGame.AresInventory'
AMMO = '/Script/ShooterGame.AmmoComponent'
STATE = '/Script/ShooterGame.EquippableStateMachineComponent'
ROLES = {'MagazineAmmo', 'ReserveAmmo'}
LIMIT = 200 << 20


def need(condition, message):
    if not condition:
        raise ValueError(message)


def sha_file(path):
    digest = hashlib.sha256()
    with path.open('rb') as stream:
        for block in iter(lambda: stream.read(1 << 20), b''):
            digest.update(block)
    return digest.hexdigest()


def working_set():
    if os.name == 'nt':
        class Counters(ctypes.Structure):
            _fields_ = [('cb', ctypes.c_ulong), ('PageFaultCount', ctypes.c_ulong)] + [
                (name, ctypes.c_size_t) for name in ('PeakWorkingSetSize', 'WorkingSetSize',
                'QuotaPeakPagedPoolUsage', 'QuotaPagedPoolUsage', 'QuotaPeakNonPagedPoolUsage',
                'QuotaNonPagedPoolUsage', 'PagefileUsage', 'PeakPagefileUsage')]
        counters = Counters()
        counters.cb = ctypes.sizeof(counters)
        current = ctypes.windll.kernel32.GetCurrentProcess
        current.restype = ctypes.c_void_p
        query = ctypes.windll.psapi.GetProcessMemoryInfo
        query.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_ulong]
        need(query(current(), ctypes.byref(counters), counters.cb), 'cannot measure process working set')
        return counters.PeakWorkingSetSize
    import resource
    return resource.getrusage(resource.RUSAGE_SELF).ru_maxrss * 1024


def bounded_path(value, root):
    path = Path(value).resolve()
    need(path.is_relative_to(root), 'path must stay inside repository: ' + str(path))
    return path


def equipment_edges(rows):
    # A replay millisecond can contain several packets. Last source observation
    # wins at that millisecond, matching the desktop's last-at-time lookup.
    at_time = {row['time_ms']: row for row in rows}
    result = []
    for time in sorted(at_time):
        row = at_time[time]
        if not result or result[-1]['actor_guid'] != row['actor_guid']:
            result.append(row)
    return result


def build(export, match_path, out, root, memory_limit=LIMIT):
    export, match_path, out = (bounded_path(p, root) for p in (export, match_path, out))
    need(not out.exists(), 'output directory must be new: ' + str(out))
    manifest_path = export / 'manifest.json'
    manifest = json.loads(manifest_path.read_text(encoding='utf-8'))
    match = json.loads(match_path.read_text(encoding='utf-8'))
    replay_sha = manifest['source_sha256']
    duration = manifest['duration_ms']
    need(manifest['schema_version'] == 8 and manifest['parse_status'].lower() == 'completed', 'complete schema-8 export required')
    need(match['schema'] == 'mvm-match-data-1' and match['source_replay_sha256'] == replay_sha and match['duration_ms'] == duration, 'match/export identity mismatch')
    players = match['players']
    need(len(players) == 10 and [p['index'] for p in players] == list(range(10)), '10 indexed match players required')
    roster = [p['character_guid'] for p in players]
    need(len(set(roster)) == 10 and all(type(g) is int and 0 < g < 2**31 for g in roster), 'unique int32 match GUIDs required')
    event_path = export / 'events.ndjson.gz'
    if not event_path.is_file():
        event_path = export / 'events.ndjson'
    need(event_path.is_file(), 'events.ndjson[.gz] required')
    spawned, closed = {}, {}
    ammo = collections.defaultdict(list)
    shots = collections.defaultdict(list)
    inventory = {g: [] for g in roster}
    counts = collections.Counter()
    types = collections.Counter()
    digest = hashlib.sha256()
    peak = working_set()
    opener = gzip.open if event_path.suffix == '.gz' else open
    line_number = 0
    with opener(event_path, 'rb') as stream:
        for line_number, line in enumerate(iter(lambda: stream.readline(16 << 20), b''), 1):
            need(len(line) < 16 << 20, 'event line exceeds 16 MiB bounded-reader limit')
            digest.update(line)
            event = json.loads(line)
            kind, time = event['type'], event['time_ms']
            types[kind] += 1
            need(type(time) is int and 0 <= time <= duration, 'event replay timestamp out of bounds')
            actor, packet = event.get('actor_net_guid'), event.get('packet_id', 0)
            if kind == 'actor_spawned':
                need(actor not in spawned, 'actor GUID reused; lifecycle generations need a different schema')
                spawned[actor] = {'time_ms': time, 'packet': packet, 'event_line': line_number,
                                  'class_path': event.get('replication_class_path')}
            elif kind == 'actor_closed':
                closed.setdefault(actor, {'time_ms': time, 'packet': packet, 'event_line': line_number,
                                          'reason': event.get('reason')})
            elif kind == 'export_group_received':
                path = event.get('export_group_path')
                payload = event.get('payload') or {}
                if path == INVENTORY:
                    counts['inventory_rows'] += 1
                    character = payload.get('Character') or actor
                    field = 'CurrentEquippable' if 'CurrentEquippable' in payload else 'NewCurrentEquippable'
                    if character in inventory and field in payload:
                        guid = payload[field]
                        need(type(guid) is int and 0 <= guid < 2**31, 'invalid equipped actor GUID')
                        inventory[character].append({'time_ms': time, 'actor_guid': guid,
                            'field': field, 'packet': packet, 'event_line': line_number})
                        counts[field + '_observations'] += 1
                elif path == AMMO:
                    counts['ammo_component_rows'] += 1
                    if 'AuthResourceAmount' in payload:
                        role, value = event.get('object_path'), payload['AuthResourceAmount']
                        if role in ROLES:
                            need(type(value) is int and -2**31 <= value < 2**31, 'invalid native ammo integer')
                            ammo[actor].append({'time_ms': time, 'role': role, 'value': value,
                                'component_guid': event['object_net_guid'], 'packet': packet, 'event_line': line_number})
                            counts['named_ammo_observations'] += 1
                        else:
                            counts['unknown_ammo_roles'] += 1
                elif path == STATE:
                    counts['decoded_native_state_rows'] += 1
            elif kind == 'valorant_shot_received':
                counts['shot_events'] += 1
                shot = event.get('shot') or {}
                equippable = shot.get('equippable') or {}
                guid = equippable.get('net_guid')
                if type(guid) is int and 0 < guid < 2**31:
                    shots[guid].append({'time_ms': time, 'packet': packet, 'event_line': line_number,
                        **{key: shot.get(key) for key in ('effect_id', 'ammo_remaining', 'firing_state',
                           'firing_player_state', 'effect_equippable', 'start_movement_time')},
                        'equippable_basis': 'schema-8 parser resolved equippable context; no cosmetic or owner inference'})
            if line_number % 256 == 0:
                peak = max(peak, working_set())
                need(peak <= memory_limit, 'weapon reduction exceeded working-set budget')
    need(line_number == manifest['counts']['events'], 'stream event count differs from manifest')
    counts['event_rows'] = line_number
    emitted_players = []
    equipped = set()
    for player in players:
        edges = equipment_edges(inventory[player['character_guid']])
        intervals = []
        for i, edge in enumerate(edges):
            end = edges[i+1]['time_ms'] - 1 if i+1 < len(edges) else duration
            intervals.append({'start_ms': edge['time_ms'], 'end_ms': end, 'actor_guid': edge['actor_guid']})
            if edge['actor_guid']:
                equipped.add(edge['actor_guid'])
        emitted_players.append({'index': player['index'], 'character_guid': player['character_guid'],
            'equipment_intervals': intervals, 'equipment_observations': edges})
    candidates = equipped | set(ammo) | set(shots) | {g for g, s in spawned.items() if (s['class_path'] or '').startswith('/Game/Equippables/')}
    weapons = []
    for guid in sorted(candidates & spawned.keys()):
        spawn = spawned[guid]
        close = closed.get(guid)
        end = close['time_ms'] if close else duration + 1
        if spawn['time_ms'] >= end:
            counts['nonpositive_lifetime_actors_omitted'] += 1
            continue
        updates = sorted(ammo[guid], key=lambda a: (a['time_ms'], a['packet'], a['event_line']))
        need(all(spawn['time_ms'] <= a['time_ms'] < end for a in updates), 'ammo observed outside native actor lifetime')
        weapons.append({'actor_guid': guid, 'class_path': spawn['class_path'],
            'spawn_ms': spawn['time_ms'], 'close_ms': end,
            'spawn_observation': spawn, 'close_observation': close,
            'close_basis': 'native actor_closed' if close else 'right-censored at export duration + 1; no native close observed',
            'main_states': [], 'zoom_states': [], 'zoom_updates': [], 'reloads': [],
            'ammo_updates': updates, 'shot_observations': sorted(shots[guid], key=lambda s: (s['time_ms'], s['packet'], s['event_line']))})
    absent = {
        'main_states': 'Native owning-weapon state edges and identity joins require a validated wire probe; not reconstructed from inventory or shots.',
        'zoom_states_and_projection': 'Native zoom component transitions/FOV fields are not emitted by this reduction.',
        'reloads': 'Ammo increases do not establish reload timing, interruption or animation; no reload intervals are inferred.',
        'inspections': 'No native paired FXC start/stop identity reduction is supplied.',
        'cosmetics_and_ownership': 'No skin/chroma/level, player owner or team is inferred.'}
    product = {'schema': 'mvm-recorded-weapon-state-1', 'source_replay_sha256': replay_sha,
        'duration_ms': duration, 'players': emitted_players, 'weapons': weapons,
        'equipment_basis': 'Decoded AresInventory CurrentEquippable when present, otherwise NewCurrentEquippable; explicit zero clears; last source observation at the same replay millisecond wins.',
        'ammo_basis': 'Only decoded AmmoComponent.AuthResourceAmount with explicit object_path MagazineAmmo or ReserveAmmo.',
        'shot_basis': 'Additional observations only; ammo_remaining is not converted to an ammo role, reload interval or animation state.',
        'absent_channels': absent}
    encoded = (json.dumps(product, indent=1, ensure_ascii=True) + '\n').encode('utf-8')
    need(2 < len(encoded) < 32 << 20, 'weapon-state file outside desktop byte limit')
    peak = max(peak, working_set())
    need(peak <= memory_limit, 'weapon reduction exceeded working-set budget')
    counts.update({'weapons': len(weapons), 'reloads': 0, 'equipment_intervals': sum(len(p['equipment_intervals']) for p in emitted_players),
                   'ammo_updates': sum(len(w['ammo_updates']) for w in weapons), 'shot_observations': sum(len(w['shot_observations']) for w in weapons)})
    summary = {'schema': 'mvm-stream-weapon-state-build-1', 'source_replay_sha256': replay_sha, 'duration_ms': duration,
        'builder': {'path': str(Path(__file__).resolve().relative_to(root)), 'sha256': sha_file(Path(__file__))},
        'inputs': {'export_manifest': {'path': str(manifest_path.relative_to(root)), 'sha256': sha_file(manifest_path)},
                   'match': {'path': str(match_path.relative_to(root)), 'sha256': sha_file(match_path)},
                   'events': {'path': str(event_path.relative_to(root)), 'sha256': sha_file(event_path), 'uncompressed_sha256': digest.hexdigest()}},
        'roster': [[p['index'], p['character_guid']] for p in emitted_players], 'event_types': dict(types), 'counts': dict(counts),
        'equipment_actor_guids_without_spawn': sorted(equipped - spawned.keys()),
        'ammo_actor_guids_without_spawn': sorted(set(ammo) - spawned.keys()),
        'shot_actor_guids_without_spawn': sorted(set(shots) - spawned.keys()),
        'unsupported_exact_semantics': absent, 'wire_probe_used': False,
        'output': {'file': 'weapon-state-data.json', 'sha256': hashlib.sha256(encoded).hexdigest(), 'bytes': len(encoded)},
        'limits': {'working_set_budget_bytes': memory_limit, 'peak_working_set_bytes': peak, 'gzip_streamed': event_path.suffix == '.gz'}}
    out.mkdir(parents=True)
    (out / 'weapon-state-data.json').write_bytes(encoded)
    (out / 'weapon-state-summary.json').write_text(json.dumps(summary, indent=1) + '\n', encoding='utf-8')
    print(json.dumps(summary, indent=1))
    return summary


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--export', required=True)
    parser.add_argument('--match', required=True)
    parser.add_argument('--out', required=True)
    parser.add_argument('--repo-root', default=str(Path.cwd()))
    parser.add_argument('--max-working-set-mib', type=int, default=200)
    args = parser.parse_args()
    root = Path(args.repo_root).resolve()
    need((root / 'AGENTS.md').is_file(), '--repo-root must identify the active workspace boundary')
    temporary = root / '.local/tmp'
    temporary.mkdir(parents=True, exist_ok=True)
    os.environ['TEMP'] = os.environ['TMP'] = str(temporary)
    need(0 < args.max_working_set_mib <= 200, 'working-set budget must be 1..200 MiB')
    build(args.export, args.match, args.out, root, args.max_working_set_mib << 20)


if __name__ == '__main__':
    main()
