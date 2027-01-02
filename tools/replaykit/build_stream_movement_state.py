"""Preserve decoded movement-mode bytes, without claiming validated native packing.

Exact canonical pawn lifetimes produce a generation-aware v2 layer. Unknown
mode bytes remain raw observations, never coerced into walking/jump.
"""
import sys
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parent))
import argparse
import json
from build_stream_match import Budget, load, need, pc_class, sha, source_stream, stream

MAX_ROWS = 10000
MAX_STREAM = 8 << 30


def build(export, match_path, out, root):
    root = Path(root).resolve()
    export, match_path, out = (Path(p).resolve() for p in (export, match_path, out))
    need(root.is_dir() and root.parent != root, 'explicit non-volume root required')
    need(all(p.is_relative_to(root) for p in (export, match_path, out)) and out != root, 'path escapes owned root')
    need(not out.exists(), 'output directory must be new')
    need(match_path.stat().st_size <= 16 << 20 and (export/'manifest.json').stat().st_size <= 4 << 20, 'input metadata limit')
    manifest, match = load(export/'manifest.json'), load(match_path)
    duration = match['duration_ms']
    need(type(duration) is int and duration >= 0, 'match duration')
    need(manifest.get('schema_version') in (8,9) and manifest.get('parse_status') == 'completed' and
         manifest.get('total_diagnostic_count',0) == 0, 'completed diagnostic-free export required')
    need(match.get('schema') == 'mvm-match-data-1' and match['source_replay_sha256'] == manifest['source_sha256'] and
         duration == manifest['duration_ms'], 'match/export identity mismatch')
    players = match['players']
    need(1 <= len(players) <= 10 and [p['index'] for p in players] == list(range(len(players))), '1 to 10 indexed match players required')
    roster = [p['character_guid'] for p in players]
    need(all(type(g) is int and 0 < g < 2**31 for g in roster) and len(set(roster)) == len(players), 'unique primary roster required')
    mapping = canonical_players(match)
    generations = {g['character_guid']:(p['character_guid'],g['start_ms'],g['end_ms']) for p in mapping for g in p['actor_generations']}
    rows, stats, budget = [], {}, Budget()
    unknown_actors, dropped = 0, dict(invalid=0, outside_pawn_lifetime=0, repeated_time=0)
    from build_stream_match import iter_event_lines
    for ln, line in iter_event_lines(source_stream(export,'events.ndjson'),stats,budget,max_bytes=MAX_STREAM):
        if b'"export_group_received"' not in line[:48] or b'ReplicatedMovementMode' not in line:
            continue
        event = json.loads(line)
        payload = event.get('payload')
        if event.get('type') != 'export_group_received' or not isinstance(payload,dict) or 'ReplicatedMovementMode' not in payload:
            continue
        actor = event.get('actor_net_guid')
        if actor not in generations:
            unknown_actors += 1
            continue
        # An odd row costs only itself; the receipt counts it.
        time, packet, mode = event.get('time_ms'), event.get('packet_id'), payload['ReplicatedMovementMode']
        if not (event.get('is_actor') is True and pc_class(event.get('export_group_path')) and
                type(time) is int and 0 <= time <= duration and type(packet) is int and 0 <= packet < 2**31 and
                type(mode) is int and 0 <= mode <= 255):
            dropped['invalid'] += 1
            continue
        if not generations[actor][1] <= time <= generations[actor][2]:
            dropped['outside_pawn_lifetime'] += 1
            continue
        rows.append(dict(actor=actor,time_ms=time,mode_raw=mode,packet=packet,line=ln))
        need(len(rows) <= MAX_ROWS, 'movement observation limit')
    need(stats['lines'] == manifest['counts']['events'], 'export event count mismatch')
    budget.check()
    # The last mode recorded in one millisecond is the one the app would show.
    last = {(r['actor'],r['time_ms']):r['mode_raw'] for r in rows}
    kept = [r for r in rows if last[r['actor'],r['time_ms']] == r['mode_raw']]
    dropped['repeated_time'], rows = len(rows)-len(kept), kept
    reasons = [] if rows else ['No decoded player movement-mode observations are available.']
    payload = dict(schema='mvm-recorded-movement-modes-2',players=mapping,source_replay_sha256=match['source_replay_sha256'],
        match_data_sha256=sha(match_path),duration_ms=duration,mode_packing_validated=False,raw_fields=rows,
        interpretation='Raw recorded bytes only. Base walking/falling labels are candidates; jump intent and native packing remain unverified.')
    encoded = (json.dumps(payload,separators=(',',':'))+'\n').encode()
    need(len(encoded) <= 2 << 20, 'desktop movement layer byte limit')
    out.mkdir(parents=True)
    evidence = out/'movement-observations.json'; evidence.write_bytes(encoded)
    receipt = dict(schema='mvm-movement-reduction-1',status='unavailable' if reasons else 'ready',reasons=reasons,
        source_replay_sha256=match['source_replay_sha256'],match_data_sha256=sha(match_path),
        source_events=stats,source_manifest_sha256=sha(export/'manifest.json'),producer_sha256=sha(Path(__file__)),
        observed_rows=len(rows),dropped_rows=dropped,non_roster_mode_observations=unknown_actors,
        evidence=dict(file=evidence.name,sha256=sha(evidence)))
    if not reasons:
        layer=out/'movement-state-data.json'; layer.write_bytes(encoded)
        receipt['layer']=dict(file=layer.name,sha256=sha(layer))
        supplemental=dict(schema='mvm-replay-supplemental-layers-1',
            source_replay_sha256=match['source_replay_sha256'],match_data_sha256=sha(match_path),
            layers={'movement_state':receipt['layer']})
        (out/'supplemental-layers.json').write_text(json.dumps(supplemental,indent=1)+'\n',encoding='utf-8')
    (out/'manifest.json').write_text(json.dumps(receipt,indent=1)+'\n',encoding='utf-8')
    return receipt


def canonical_players(match):
    duration=match['duration_ms']; result=[]; seen=set()
    for p in match['players']:
        end=(p.get('actor_lifecycle') or {}).get('available_until_ms',duration)
        spans=p.get('actor_generations') or [dict(character_guid=p['character_guid'],start_ms=0,end_ms=end)]
        need(spans and spans[0]['character_guid']==p['character_guid'], 'generation primary identity')
        previous=-1; clean=[]
        for g in spans:
            actor,start,end=(g[k] for k in ('character_guid','start_ms','end_ms'))
            need(type(actor) is int and 0<actor<2**31 and actor not in seen and
                 type(start) is int and type(end) is int and previous<start<=end<=duration,
                 'invalid, duplicate or overlapping canonical generation')
            seen.add(actor); previous=end
            clean.append(dict(character_guid=actor,start_ms=start,end_ms=end))
        result.append(dict(index=p['index'],character_guid=p['character_guid'],actor_generations=clean))
    return result


def validate_layer(path, match, match_sha):
    path=Path(path)
    need(path.stat().st_size <= 2 << 20, 'movement layer size')
    data=load(path); version=data.get('schema')
    need(version in ('mvm-recorded-movement-modes-1','mvm-recorded-movement-modes-2') and
         data.get('source_replay_sha256') == match['source_replay_sha256'] and
         data.get('match_data_sha256') == match_sha and data.get('duration_ms') == match['duration_ms'] and
         data.get('mode_packing_validated') is False, 'movement layer identity')
    rows=data.get('raw_fields'); roster={p['character_guid'] for p in match['players']}
    need(isinstance(rows,list) and 0 < len(rows) <= MAX_ROWS and 1<=len(roster)==len(match['players'])<=10, 'movement layer rows')
    if version.endswith('-2'):
        mapping=canonical_players(match)
        need(data.get('players')==mapping,'movement canonical generation mapping')
        spans={g['character_guid']:(g['start_ms'],g['end_ms']) for p in mapping for g in p['actor_generations']}
    else:
        need({r['actor'] for r in rows} == roster,'movement layer roster')
        spans={g:(0,match['duration_ms']) for g in roster}
    states={}
    for r in rows:
        need(all(type(r.get(k)) is int for k in ('actor','time_ms','mode_raw','packet','line')) and
             r['actor'] in spans and spans[r['actor']][0] <= r['time_ms'] <= spans[r['actor']][1] and
             0<=r['mode_raw']<=255 and (version.endswith('-2') or r['mode_raw'] in (1,3)) and
             0 <= r['packet'] < 2**31 and r['line'] > 0, 'movement layer observation')
        key=(r['actor'],r['time_ms'])
        need(key not in states or states[key]==r['mode_raw'],'conflicting movement timestamp')
        states[key]=r['mode_raw']
    need(len({r['line'] for r in rows}) == len(rows), 'movement duplicate source line')
    return {'rows':len(rows)}


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    for name in ('export','match','out','root'): parser.add_argument('--'+name,required=True)
    args=parser.parse_args()
    print(json.dumps(build(args.export,args.match,args.out,args.root),indent=1))

if __name__ == '__main__': main()
