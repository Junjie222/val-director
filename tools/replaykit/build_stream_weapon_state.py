"""Reduce schema 8 or 9 plain/gzip events to a bounded, partial weapon-state layer.

Source-observed equipment, actor lifetimes, named native ammo components and
owner-checked native state observation edges populate the desktop contract.
Shot fields never become animation/reload states. No historical assets needed.
Run from the workspace root with --export DIR --match match-data.json --out NEWDIR.
"""
# Embedded Python does not add a script directory to its isolated search path.
import sys as _sys
from pathlib import Path as _Path
_sys.path.insert(0, str(_Path(__file__).resolve().parent))

import argparse
import collections
import ctypes
import gzip
import hashlib
import json
import os
from pathlib import Path
import re
from build_stream_match import payload_guids
import native_weapon_states


INVENTORY = '/Script/ShooterGame.AresInventory'
AMMO = '/Script/ShooterGame.AmmoComponent'
STATE = '/Script/ShooterGame.EquippableStateMachineComponent'
ZOOM = '/Script/ShooterGame.ZoomMultiplierComponent'
ZOOM_NUMBERS, ZOOM_WHOLE = ('TargetFov', 'TotalTransitionTimeDuration'), ('SourceZoomLevel', 'TargetZoomLevel', 'TransitionState')
ROLES = {'MagazineAmmo', 'ReserveAmmo'}
LIMIT = 512 << 20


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


def zoom_updates(rows, spawn_ms, close_ms):
    """Recorded field-of-view changes of one weapon. Rows carry changes only; the earlier target is where a change starts."""
    state, started, result = {}, None, []
    for time, change in rows:
        if not spawn_ms <= time < close_ms:
            continue
        if any(key in change for key in ('TargetFov', 'TargetZoomLevel')) or started is None:
            started = time
            if 'TargetFov' in change:
                state['SourceFov'] = state.get('TargetFov', change['TargetFov'])
        state |= change
        result.append({'time_ms': time, 'transition_start_ms': started, 'fields': {key: state.get(key) for key in (
            'SourceFov', 'TargetFov', 'SourceFov1P', 'TargetFov1P', *ZOOM_WHOLE[:2], 'TotalTransitionTimeDuration', 'TransitionState')}})
    return result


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
    need(manifest['schema_version'] in (8, 9) and manifest['parse_status'].lower() == 'completed', 'complete schema 8 or 9 export required')
    need(match['schema'] == 'mvm-match-data-1' and match['source_replay_sha256'] == replay_sha and match['duration_ms'] == duration, 'match/export identity mismatch')
    players = match['players']
    need(1 <= len(players) <= 10 and [p['index'] for p in players] == list(range(len(players))), '1 to 10 indexed match players required')
    roster = [p['character_guid'] for p in players]
    need(len(set(roster)) == len(players) and all(type(g) is int and 0 < g < 2**31 for g in roster), 'unique int32 match GUIDs required')
    generations = {p['character_guid']: p.get('actor_generations') or [
        {'character_guid': p['character_guid'], 'start_ms': 0, 'end_ms': duration}] for p in players}
    native_guids = set()
    for root_guid, pawns in generations.items():
        need(pawns[0]['character_guid'] == root_guid, 'weapon roster generation identity')
        previous_end = -1
        for pawn in pawns:
            guid, start, end = (pawn[k] for k in ('character_guid', 'start_ms', 'end_ms'))
            need(type(guid) is int and 0 < guid < 2**31 and guid not in native_guids and
                 previous_end < start <= end <= duration, 'invalid weapon roster generation bounds')
            previous_end = end
            native_guids.add(guid)
    event_path = export / 'events.ndjson.gz'
    if not event_path.is_file():
        event_path = export / 'events.ndjson'
    need(event_path.is_file(), 'events.ndjson[.gz] required')
    spawned, closed = {}, {}
    ammo = collections.defaultdict(list)
    shots = collections.defaultdict(list)
    zooms = collections.defaultdict(list)
    inventory = {g: [] for g in native_guids}
    counts = collections.Counter()
    types = collections.Counter()
    native_states = native_weapon_states.NativeWeaponStates()
    digest = hashlib.sha256()
    peak = working_set()
    opener = gzip.open if event_path.suffix == '.gz' else open
    line_number = 0
    EXPORT_NEEDLES_SEARCH = re.compile(b'AresInventory|AmmoComponent|ZoomMultiplierComponent|EquippableStateMachineComponent').search
    with opener(event_path, 'rb') as stream:
        for line_number, line in enumerate(iter(lambda: stream.readline(16 << 20), b''), 1):
            need(len(line) < 16 << 20, 'event line exceeds 16 MiB bounded-reader limit')
            digest.update(line)
            if line_number % 4096 == 0:
                peak = max(peak, working_set())
                need(peak <= memory_limit, 'weapon reduction exceeded working-set budget')
            tpos = line.find(b'"type":"')
            if tpos >= 0:
                tend = line.find(b'"', tpos + 8)
                raw_kind = line[tpos + 8:tend] if tend > tpos else b''
                if raw_kind == b'rpc_received':
                    types['rpc_received'] += 1
                    continue
                if raw_kind == b'export_group_received' and EXPORT_NEEDLES_SEARCH(line) is None:
                    types['export_group_received'] += 1
                    continue
            event = json.loads(line)
            kind, time = event['type'], event['time_ms']
            types[kind] += 1
            if type(time) is not int or not 0 <= time <= duration:
                counts['dropped_rows_outside_replay_time'] += 1
                continue
            actor, packet = event.get('actor_net_guid'), event.get('packet_id', 0)
            if kind == 'actor_spawned':
                if actor in spawned:
                    counts['dropped_repeated_actor_spawns'] += 1
                    continue
                spawned[actor] = {'time_ms': time, 'packet': packet, 'event_line': line_number,
                                  'class_path': event.get('replication_class_path')}
            elif kind == 'actor_closed':
                closed.setdefault(actor, {'time_ms': time, 'packet': packet, 'event_line': line_number,
                                          'reason': event.get('reason')})
            elif kind == 'export_group_received':
                path = event.get('export_group_path')
                if path == INVENTORY:
                    payload = event.get('payload') or {}
                    if manifest['schema_version'] == 9:
                        payload = payload_guids(payload)
                    counts['inventory_rows'] += 1
                    character = payload.get('Character') or actor
                    field = 'CurrentEquippable' if 'CurrentEquippable' in payload else 'NewCurrentEquippable'
                    if character in inventory and field in payload:
                        guid = payload[field]
                        if type(guid) is not int or not 0 <= guid < 2**31:
                            counts['dropped_invalid_equipment_rows'] += 1
                            continue
                        inventory[character].append({'time_ms': time, 'actor_guid': guid,
                            'field': field, 'packet': packet, 'event_line': line_number})
                        counts[field + '_observations'] += 1
                elif path == AMMO:
                    payload = event.get('payload') or {}
                    if manifest['schema_version'] == 9:
                        payload = payload_guids(payload)
                    counts['ammo_component_rows'] += 1
                    if 'AuthResourceAmount' in payload:
                        role, value = event.get('object_path'), payload['AuthResourceAmount']
                        if role in ROLES:
                            if type(value) is not int or not -2**31 <= value < 2**31:
                                counts['dropped_invalid_ammo_rows'] += 1
                                continue
                            ammo[actor].append({'time_ms': time, 'role': role, 'value': value,
                                'component_guid': event['object_net_guid'], 'packet': packet, 'event_line': line_number})
                            counts['named_ammo_observations'] += 1
                        else:
                            counts['unknown_ammo_roles'] += 1
                elif path == ZOOM:
                    payload = event.get('payload') or {}
                    if manifest['schema_version'] == 9:
                        payload = payload_guids(payload)
                    if payload:
                        change = {key: payload[key] for key in ZOOM_NUMBERS if native_weapon_states.number(payload.get(key))}
                        change |= {key: payload[key] for key in ZOOM_WHOLE if native_weapon_states.integer(payload.get(key), -2**31)}
                        if change:
                            zooms[actor].append((time, change))
                elif path == STATE:
                    counts['decoded_native_state_rows'] += 1
                    native_states.observe(event, line_number)
            elif kind == 'valorant_shot_received':
                counts['shot_events'] += 1
                shot = event.get('shot') or {}
                if manifest['schema_version'] == 9:
                    shot = payload_guids(shot)
                equippable = shot.get('equippable') or {}
                guid = equippable.get('net_guid')
                if type(guid) is int and 0 < guid < 2**31:
                    shots[guid].append({'time_ms': time, 'packet': packet, 'event_line': line_number,
                        **{key: shot.get(key) for key in ('effect_id', 'ammo_remaining', 'firing_state',
                           'firing_player_state', 'effect_equippable', 'start_movement_time')},
                        'equippable_basis': 'parser resolved equippable context; no cosmetic or owner inference'})
    need(line_number == manifest['counts']['events'], 'stream event count differs from manifest')
    counts['event_rows'] = line_number
    emitted_players = []
    equipped = set()
    for player in players:
        root_guid = player['character_guid']
        pawns = generations[root_guid]
        observations = []
        intervals = []
        for pawn in pawns:
            guid, start, end = (pawn[k] for k in ('character_guid', 'start_ms', 'end_ms'))
            edges = equipment_edges(row for row in inventory[guid] if start <= row['time_ms'] <= end)
            for i, edge in enumerate(edges):
                until = edges[i+1]['time_ms'] - 1 if i+1 < len(edges) else end
                intervals.append({'start_ms': edge['time_ms'], 'end_ms': until, 'actor_guid': edge['actor_guid']})
                if len(pawns) > 1:
                    edge['character_guid'] = guid
                if edge['actor_guid']:
                    equipped.add(edge['actor_guid'])
            observations.extend(edges)
        emitted_players.append({'index': player['index'], 'character_guid': root_guid,
            'equipment_intervals': intervals, 'equipment_observations': observations})
    candidates = equipped | set(ammo) | set(shots) | {g for g, s in spawned.items() if (s['class_path'] or '').startswith('/Game/Equippables/')}
    weapons = []
    for guid in sorted(candidates & spawned.keys()):
        spawn = spawned[guid]
        close = closed.get(guid)
        end = close['time_ms'] if close else duration + 1
        if spawn['time_ms'] >= end:
            counts['nonpositive_lifetime_actors_omitted'] += 1
            continue
        updates = sorted((a for a in ammo[guid] if spawn['time_ms'] <= a['time_ms'] < end),
                         key=lambda a: (a['time_ms'], a['packet'], a['event_line']))
        counts['dropped_ammo_rows_outside_lifetime'] += len(ammo[guid]) - len(updates)
        states = native_states.for_weapon(guid, spawn['time_ms'], end, close)
        weapons.append({'actor_guid': guid, 'class_path': spawn['class_path'],
            'spawn_ms': spawn['time_ms'], 'close_ms': end,
            'spawn_observation': spawn, 'close_observation': close,
            'close_basis': 'native actor_closed' if close else 'right-censored at export duration + 1; no native close observed',
            **states, 'zoom_updates': zoom_updates(zooms.get(guid, ()), spawn['time_ms'], end),
            'ammo_updates': updates, 'shot_observations': sorted(shots[guid], key=lambda s: (s['time_ms'], s['packet'], s['event_line']))})
    absent = {
        'native_animation_timing': 'State and reload windows use replay observation edges, not native world-clock conversion or recovered montage playheads.',
        'inspections': 'No native paired FXC start/stop identity reduction is supplied.',
        'cosmetics_and_ownership': 'No skin/chroma/level, player owner or team is inferred.'}
    if not any(w['main_states'] for w in weapons):
        absent['main_states'] = 'No uniquely owner-matched native main-state observations survived; inventory and shots do not supply them.'
    if not any(w['zoom_updates'] for w in weapons):
        absent['zoom_projection'] = 'No recorded zoom field-of-view change survived.'
    if not any(w['zoom_states'] for w in weapons):
        absent['zoom_states'] = 'No uniquely owner-matched native ZoomStateMachine observations survived.'
    if not any(w['reloads'] for w in weapons):
        absent['reloads'] = 'No exact native ReloadState observation windows survived; ammo increases are not reload evidence.'
    product = {'schema': 'mvm-recorded-weapon-state-1', 'source_replay_sha256': replay_sha,
        'duration_ms': duration, 'players': emitted_players, 'weapons': weapons,
        'equipment_basis': 'Decoded AresInventory CurrentEquippable when present, otherwise NewCurrentEquippable; explicit zero clears; last source observation at the same replay millisecond wins.',
        'ammo_basis': 'Only decoded AmmoComponent.AuthResourceAmount with explicit object_path MagazineAmmo or ReserveAmmo.',
        'shot_basis': 'Additional observations only; ammo_remaining is not converted to an ammo role, reload interval or animation state.',
        'zoom_basis': 'Recorded ZoomMultiplierComponent changes; SourceFov is the previous recorded TargetFov, first-person values are not recorded.',
        'state_basis': native_weapon_states.STATE_BASIS,
        'absent_channels': absent}
    encoded = (json.dumps(product, indent=1, ensure_ascii=True) + '\n').encode('utf-8')
    need(2 < len(encoded) < 128 << 20, 'weapon-state file outside desktop byte limit')
    peak = max(peak, working_set())
    need(peak <= memory_limit, 'weapon reduction exceeded working-set budget')
    counts.update(native_states.counts)
    counts.update({'weapons': len(weapons), 'reloads': sum(len(w['reloads']) for w in weapons),
                   'main_states': sum(len(w['main_states']) for w in weapons),
                   'zoom_updates': sum(len(w['zoom_updates']) for w in weapons),
                   'zoom_states': sum(len(w['zoom_states']) for w in weapons),
                   'equipment_intervals': sum(len(p['equipment_intervals']) for p in emitted_players),
                   'ammo_updates': sum(len(w['ammo_updates']) for w in weapons), 'shot_observations': sum(len(w['shot_observations']) for w in weapons)})
    summary = {'schema': 'mvm-stream-weapon-state-build-1', 'source_replay_sha256': replay_sha, 'duration_ms': duration,
        'builder': {'path': 'tools/replaykit/build_stream_weapon_state.py', 'sha256': sha_file(Path(__file__)),
                    'dependencies': {'native_weapon_states.py': sha_file(Path(native_weapon_states.__file__))}},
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
    parser.add_argument('--max-working-set-mib', type=int, default=512)
    args = parser.parse_args()
    root = Path(args.repo_root).resolve()
    need(root.is_dir() and root != Path(root.anchor), '--repo-root must identify an existing owned directory')
    temporary = root / '.local/tmp'
    temporary.mkdir(parents=True, exist_ok=True)
    os.environ['TEMP'] = os.environ['TMP'] = str(temporary)
    need(0 < args.max_working_set_mib <= 512, 'working-set budget must be 1..512 MiB')
    build(args.export, args.match, args.out, root, args.max_working_set_mib << 20)


if __name__ == '__main__':
    main()
