"""Stage a per-replay data pack the Studio can open next to the bundled first replay.

A replay pack is one folder:
  replay-manifest.json            schema mvm-replay-pack-1 (identity, map, recording player, conventions, per-layer SHA-256 pins, counts)
  replay.vrf                      a verified copy of the owned replay (original never modified)
  source-match/                   match-data.json, player-tracks.bin, gunfire.json, manifest.json  (required)
  source-abilities/ability-data.json, source-cosmetics/cosmetic-data.json, source-weapon-state/weapon-state-data.json,
  source-weapon-state/weapon-inspections.json, source-movement-state/movement-state-data.json,
  source-effects/native-muzzle-profiles.json                                                         (each optional)

Counts written to the manifest are DERIVED from the staged files by this script; the app re-derives them on load and refuses the
layer on any mismatch (identity/consistency check, not independent evidence). Optional layers that are absent are switched off
by the app (fail-soft) and listed under "absent_layers" with the reason given here.

  python -B stage_replay_pack.py <new-pack-dir> --replay <vrf> --match <source-match dir> --map-codename Rook --map-name Corrode
      [--abilities f] [--cosmetics f] [--weapon-state f] [--inspections f] [--movement-state f] [--muzzle f]
      [--eye-offset-cm 67.1285 --pov-fov 103 --convention-basis "..."] [--absent layer=reason ...] [--title ...] [--mode ...]
"""
import argparse, collections, hashlib, json, pathlib, shutil
def sha(p): return hashlib.sha256(pathlib.Path(p).read_bytes()).hexdigest()
def load(p): return json.loads(pathlib.Path(p).read_text(encoding='utf-8'))
def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('out'); ap.add_argument('--replay', required=True); ap.add_argument('--match', required=True)
    ap.add_argument('--map-codename', required=True); ap.add_argument('--map-name', required=True); ap.add_argument('--map-package')
    for n in ('abilities', 'cosmetics', 'weapon-state', 'inspections', 'movement-state', 'muzzle'): ap.add_argument('--'+n)
    ap.add_argument('--eye-offset-cm', type=float); ap.add_argument('--pov-fov', type=float); ap.add_argument('--convention-basis', default='')
    ap.add_argument('--absent', action='append', default=[]); ap.add_argument('--title'); ap.add_argument('--mode', default='')
    ap.add_argument('--recording-basis', default='')
    a = ap.parse_args(); out = pathlib.Path(a.out).resolve()
    if out.exists(): raise SystemExit('pack folder must be new: '+str(out))
    # a UE package path (/Game/Maps/<Code>/<Code>); Git Bash rewrites a leading '/' into its install folder unless MSYS_NO_PATHCONV=1
    if a.map_package is not None and not a.map_package.startswith('/Game/'): raise SystemExit(f'--map-package must be a /Game/... package path, got {a.map_package!r} (from Git Bash set MSYS_NO_PATHCONV=1)')
    match_dir = pathlib.Path(a.match); md = load(match_dir/'match-data.json'); mf = load(match_dir/'manifest.json')
    replay_sha = md['source_replay_sha256']; duration = md['duration_ms']
    assert sha(a.replay) == replay_sha, 'replay file does not match the match data'
    for n in ('match-data.json', 'player-tracks.bin', 'gunfire.json'): assert mf['outputs'][n]['sha256'] == sha(match_dir/n), n
    out.mkdir(parents=True)
    def put(src, rel):
        dst = out/rel; dst.parent.mkdir(parents=True, exist_ok=True); shutil.copyfile(src, dst); h = sha(dst); assert h == sha(src); return {'file': rel, 'sha256': h, 'source': str(pathlib.Path(src).resolve())}
    replay = put(a.replay, 'replay.vrf'); replay['bytes'] = (out/'replay.vrf').stat().st_size
    match = {n: put(match_dir/n, 'source-match/'+n) for n in ('match-data.json', 'player-tracks.bin', 'gunfire.json', 'manifest.json')}
    gf = load(match_dir/'gunfire.json'); ev = collections.Counter(e['kind'] for e in md['events'])
    rec = [p for p in md['players'] if p['is_recording_player']]
    counts = {'players': len(md['players']), 'rounds': len(md['rounds']), 'kills': len(md['kills']), 'self_kills': sum(k['killer'] == k['victim'] for k in md['kills']),
              'events': dict(ev), 'track_samples': md['counts']['track_samples'], 'weapon_windows': len(md['supported_segments']),
              'shots': gf['count'], 'impacts': sum(len(s['impacts']) for s in gf['events'])}
    layers = {'match': match}; absent = dict(x.split('=', 1) for x in a.absent)
    def layer(name, path, rel, schema, extra):
        if not path: absent.setdefault(name, 'not staged'); return
        d = load(path); assert d['schema'] == schema and d['source_replay_sha256'] == replay_sha, (name, 'identity')
        if 'duration_ms' in d: assert d['duration_ms'] == duration, (name, 'duration')
        layers[name] = put(path, rel) | {'counts': extra(d)}
    layer('abilities', a.abilities, 'source-abilities/ability-data.json', 'mvm-ability-data-1', lambda d: {'objects': len(d['objects']), 'equipment': len(d['equipment']), 'realms': len(d['realm_intervals']), 'kinds': dict(collections.Counter(o['kind'] for o in d['objects']))})
    layer('cosmetics', a.cosmetics, 'source-cosmetics/cosmetic-data.json', 'mvm-source-cosmetics-1', lambda d: {'asset_tuples': len(d['asset_tuples']), 'weapons': len(d['weapons']), 'roster': [p['character_guid'] for p in d['players']]})
    layer('weapon_state', a.weapon_state, 'source-weapon-state/weapon-state-data.json', 'mvm-recorded-weapon-state-1', lambda d: {'weapons': len(d['weapons']), 'reloads': sum(len(w['reloads']) for w in d['weapons'])})
    layer('inspections', a.inspections, 'source-weapon-state/weapon-inspections.json', 'mvm-recorded-inspection-1', lambda d: {'effects': d['effect_count'], 'start_groups': d['distinct_start_group_count'], 'classes': d['native_class_count']})
    layer('movement_state', a.movement_state, 'source-movement-state/movement-state-data.json', 'mvm-recorded-movement-modes-1', lambda d: {'rows': len(d['raw_fields'])})
    layer('muzzle', a.muzzle, 'source-effects/native-muzzle-profiles.json', 'mvm-native-muzzle-profiles-1', lambda d: {'shots': len(d['shots'])})
    for k in ('cosmetics',):
        if k in layers: assert layers[k]['counts']['roster'] == [p['character_guid'] for p in md['players']], 'cosmetic roster must follow the match roster'
    manifest = {'schema': 'mvm-replay-pack-1', 'id': replay_sha[:8], 'title': a.title or md.get('replay_build', ''), 'mode': a.mode,
                'replay': replay, 'replay_sha256': replay_sha, 'replay_bytes': replay['bytes'], 'build': md.get('replay_build'), 'duration_ms': duration,
                'map': {'codename': a.map_codename, 'name': a.map_name, 'package': a.map_package},
                'recording_player': {'character_guid': rec[0]['character_guid'] if rec else None, 'agent': (rec[0]['agent_name'] if rec else None), 'basis': a.recording_basis or md.get('recording_player_basis')},
                'conventions': {'eye_offset_cm': a.eye_offset_cm, 'pov_horizontal_fov': a.pov_fov, 'basis': a.convention_basis} if a.eye_offset_cm is not None else None,
                'first_person_clip': None, 'counts': counts, 'layers': layers, 'absent_layers': absent,
                'tools': {'stager': {'file': str(pathlib.Path(__file__).resolve()), 'sha256': sha(__file__)}}}
    (out/'replay-manifest.json').write_text(json.dumps(manifest, indent=1)+'\n', encoding='utf-8')
    print(json.dumps({'pack': str(out), 'layers': sorted(layers), 'absent': absent, 'counts': counts, 'bytes': sum(f.stat().st_size for f in out.rglob('*') if f.is_file())}, indent=1))
if __name__ == '__main__': main()
