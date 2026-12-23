"""Recorded footsteps, jumps and landings of the players, as one small layer for the app's sound mix.

Every row is one sound event the replay itself carries (time, player, place, surface number). Nothing is
derived from the movement track. The surface names are not in the replay, so only the number is kept.
"""
import argparse
import json
import sys
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parent))
from build_stream_match import Budget, load, need, sha, source_stream, stream
from build_stream_movement_state import canonical_players

SCHEMA = 'mvm-recorded-movement-sounds-1'
FILE = 'movement-sounds.json'
KINDS = ('footstep', 'jump_launch', 'jump_land')
MAX_ROWS, MAX_BYTES, MAX_STREAM = 60000, 8 << 20, 8 << 30
finite = lambda v: type(v) in (int, float) and abs(v) < 1e7


def build(export, match_path, out, root):
    root = Path(root).resolve()
    export, match_path, out = (Path(p).resolve() for p in (export, match_path, out))
    need(root.is_dir() and root.parent != root, 'explicit non-volume root required')
    need(all(p.is_relative_to(root) for p in (export, match_path, out)) and out != root, 'path escapes owned root')
    need(not out.exists(), 'output directory must be new')
    manifest, match = load(export/'manifest.json'), load(match_path)
    duration = match['duration_ms']
    need(manifest.get('schema_version') in (8, 9) and manifest.get('parse_status') == 'completed', 'completed export required')
    need(match.get('schema') == 'mvm-match-data-1' and match['source_replay_sha256'] == manifest['source_sha256'] and
         type(duration) is int and duration == manifest['duration_ms'], 'match/export identity mismatch')
    owners = {g['character_guid']: (p['index'], g['start_ms'], g['end_ms']) for p in canonical_players(match) for g in p['actor_generations']}
    rows, seen, stats, budget = [], set(), {}, Budget()
    skipped = dict(no_player=0, outside_life=0, repeated=0, unreadable=0)
    for event in stream(source_stream(export, 'events.ndjson'), stats, budget):
        need(stats['bytes'] <= MAX_STREAM, 'event stream byte limit')
        if event.get('type') != 'valorant_footstep_received': continue
        # One damaged row costs one sound, never the replay.
        place, time, kind, surface = event.get('location') or {}, event.get('time_ms'), event.get('kind'), event.get('surface')
        at = [place.get(k) for k in 'xyz'] if isinstance(place, dict) else []
        if kind not in KINDS or type(time) is not int or not 0 <= time <= duration or len(at) != 3 or not all(map(finite, at)):
            skipped['unreadable'] += 1; continue
        owner = owners.get(event.get('character_net_guid'))
        if owner is None: skipped['no_player'] += 1; continue
        if not owner[1] <= time <= owner[2]: skipped['outside_life'] += 1; continue
        row = (time, owner[0], KINDS.index(kind), surface if type(surface) is int and 0 <= surface < 256 else -1, *(round(v) for v in at))
        if row in seen: skipped['repeated'] += 1; continue
        seen.add(row); rows.append(row)
        need(len(rows) <= MAX_ROWS, 'movement sound limit')
    need(stats['lines'] == manifest['counts']['events'], 'export event count mismatch')
    budget.check()
    rows.sort()
    counts = {k: sum(r[2] == i for r in rows) for i, k in enumerate(KINDS)}
    reasons = [] if rows else ['This replay holds no recorded footsteps.']
    receipt = dict(schema='mvm-movement-sounds-reduction-1', status='ready' if rows else 'unavailable', reasons=reasons,
        source_replay_sha256=match['source_replay_sha256'], match_data_sha256=sha(match_path), counts=counts, skipped=skipped,
        source_events=stats, producer_sha256=sha(Path(__file__)))
    out.mkdir(parents=True)
    if rows:
        data = dict(schema=SCHEMA, source_replay_sha256=match['source_replay_sha256'], match_data_sha256=sha(match_path), duration_ms=duration,
            kinds=list(KINDS), columns=['time_ms', 'player', 'kind', 'surface', 'x', 'y', 'z'], units='Unreal centimetres; surface is the number in the replay, -1 when absent',
            counts=counts, rows=rows)
        encoded = (json.dumps(data, separators=(',', ':'))+'\n').encode()
        need(len(encoded) <= MAX_BYTES, 'movement sound layer byte limit')
        (out/FILE).write_bytes(encoded)
        receipt['layer'] = dict(file=FILE, sha256=sha(out/FILE))
        validate_layer(out/FILE, match, receipt['match_data_sha256'])
        (out/'supplemental-layers.json').write_text(json.dumps(dict(schema='mvm-replay-supplemental-layers-1', source_replay_sha256=match['source_replay_sha256'],
            match_data_sha256=receipt['match_data_sha256'], layers={'movement_sounds': receipt['layer']}), indent=1)+'\n', encoding='utf-8')
    (out/'manifest.json').write_text(json.dumps(receipt, indent=1)+'\n', encoding='utf-8')
    return receipt


def validate_layer(path, match, match_sha):
    need(Path(path).stat().st_size <= MAX_BYTES, 'movement sound layer size')
    data = load(path); rows = data.get('rows')
    need(data.get('schema') == SCHEMA and data.get('source_replay_sha256') == match['source_replay_sha256'] and
         data.get('match_data_sha256') == match_sha and data.get('duration_ms') == match['duration_ms'] and
         data.get('kinds') == list(KINDS), 'movement sound layer identity')
    need(isinstance(rows, list) and 0 < len(rows) <= MAX_ROWS, 'movement sound layer rows')
    last = 0
    for r in rows:
        need(isinstance(r, list) and len(r) == 7 and all(type(v) is int for v in r) and last <= r[0] <= data['duration_ms'] and
             0 <= r[1] < len(match['players']) and 0 <= r[2] < len(KINDS) and -1 <= r[3] < 256 and all(abs(v) < 1e7 for v in r[4:]), 'movement sound row')
        last = r[0]
    return data


if __name__ == '__main__':
    p = argparse.ArgumentParser(description=__doc__)
    for name in ('export', 'match', 'out', 'root'): p.add_argument('--'+name, required=True, type=Path)
    a = p.parse_args()
    print(json.dumps(build(a.export, a.match, a.out, a.root), indent=1))
