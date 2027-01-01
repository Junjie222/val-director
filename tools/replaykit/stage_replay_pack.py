"""Stage a per-replay data pack the Studio can open next to the bundled first replay.

A replay pack is one folder:
  replay-manifest.json            schema mvm-replay-pack-1 (identity, map, recording player, conventions, per-layer SHA-256 pins, counts)
  replay.vrf                      a verified copy of the owned replay (original never modified)
  source-match/                   match-data.json, player-tracks.bin, gunfire.json, manifest.json  (required)
  source-abilities/ability-data.json, source-cosmetics/cosmetic-data.json, source-weapon-state/weapon-state-data.json,
  source-weapon-state/weapon-inspections.json, source-movement-state/movement-state-data.json,
  source-effects/native-muzzle-profiles.json                                                         (each optional)
  source-abilities/ability_presentation/  ability-presentation.json and its pinned witnesses (optional; needs the ability layer)

Counts written to the manifest are DERIVED from the staged files by this script; the app re-derives them on load and refuses the
layer on any mismatch (identity/consistency check, not independent evidence). Optional layers that are absent are switched off
by the app (fail-soft) and listed under "absent_layers" with the reason given here.

  python -B stage_replay_pack.py <new-pack-dir> --replay <vrf> --match <source-match dir> --map-codename Rook --map-name Corrode
      [--abilities f [--ability-presentation f]] [--cosmetics f] [--weapon-state f] [--inspections f] [--movement-state f] [--muzzle f]
      [--deaths f] [--dropped-weapons f] [--recorded-effects f] [--audio resolved-session.json]
      [--supplemental-layers receipt.json]
      [--eye-offset-cm 67.1285 --pov-fov 103 --convention-basis "..."] [--absent layer=reason ...] [--title ...] [--mode ...]
"""
# Embedded Python does not add a script directory to its isolated search path.
import sys as _sys
from pathlib import Path as _Path
_sys.path.insert(0, str(_Path(__file__).resolve().parent))

import argparse, collections, hashlib, json, math, pathlib, shutil, struct
from build_stream_recorded_effects import validate_layer as validate_recorded_effects
from build_stream_layers import LAYERS as EXTRA_LAYERS, validate_layer as validate_extra
from build_stream_abilities_layer import (WITNESSES as ABILITY_WITNESSES, validate_layer as validate_abilities,
                                          validate_presentation as validate_ability_presentation)
def sha(p):
    digest = hashlib.sha256()
    with pathlib.Path(p).open('rb') as stream:
        for block in iter(lambda: stream.read(1 << 20), b''): digest.update(block)
    return digest.hexdigest()
def load(p): return json.loads(pathlib.Path(p).read_text(encoding='utf-8'))
def require(ok, reason):
    if not ok: raise ValueError(reason)

def inside(root, relative):
    # Resolve symlinks as well as '..'; copied audio must retain the loader's
    # exact relative reference graph, with no access outside its source folder.
    require(isinstance(relative, str) and relative and not pathlib.PureWindowsPath(relative).is_absolute(), 'audio dependency escapes source folder')
    path = pathlib.Path(relative)
    require(not path.is_absolute(), 'audio dependency escapes source folder')
    full = (root / path).resolve()
    require(full.is_relative_to(root.resolve()), 'audio dependency escapes source folder: ' + relative)
    return full

def death_counts(d, md, match_sha):
    require(d.get('match_data_sha256') == match_sha, 'deaths match identity mismatch')
    rows = d['records']; require(len(rows) == d['count'] and len(rows) <= len(md['kills']), 'deaths record count mismatch')
    identities = set()
    for row in rows:
        index = row['kill_index']; require(type(index) is int and 0 <= index < len(md['kills']), 'death canonical kill index')
        kill = md['kills'][index]; victim = row['victim_player']; killer = row['killer_player']; t = row['time_ms']
        require((t, victim, killer) == (kill['time_ms'], kill['victim'], kill['killer']), 'death canonical kill association')
        require(row['victim_guid'] == md['players'][victim]['character_guid'] and row['killer_guid'] == md['players'][killer]['character_guid'], 'death player identity')
        identity = (victim, t); require(identity not in identities, 'duplicate death identity'); identities.add(identity)
        provenance = row['provenance']; require(provenance['status'] == 'recorded' and provenance['candidate_count'] == 1, 'death recorded provenance')
        require(0 <= row['fatal_rpc_time_ms'] <= md['duration_ms'] and abs(row['fatal_rpc_time_ms'] - t) <= 100 and row['packet_id'] >= 0 and row['montage_guid'] >= 0, 'death RPC time/identity')
    return {'recorded': len(rows)}

def drop_counts(d, md, match_sha):
    require(d.get('source_match_sha256') == match_sha, 'dropped weapons match identity mismatch')
    extraction = d['extraction']; duration = md['duration_ms']
    require(extraction.get('complete') is True and extraction.get('coverage_end_ms') == duration and extraction.get('outcome') == 'traversal_completed', 'dropped weapons incomplete coverage')
    units = d['coordinates']
    require(units.get('spawn_location_scale_to_cm') == 1 and units.get('replicated_movement_location_scale_to_cm') == 100 and units.get('linear_velocity_scale_to_cm_s') == 1 and units.get('movement_location_scale_validated') is True, 'dropped weapons units not validated')
    actors = d['actors']; require(len(actors) <= 10000 and len({a['id'] for a in actors}) == len(actors), 'dropped weapons actor identity/count')
    require(all(a['coverage_end_ms'] == duration for a in actors), 'dropped weapons actor coverage')
    derived = {'actors': len(actors), 'chains': len(d['chains']), 'movement_samples': sum(s['kind'] == 'replicated_movement' for a in actors for s in a['samples'])}
    require(all(d['counts'].get(key) == value for key, value in derived.items()), 'dropped weapons counts mismatch')
    return derived

def validate_pcm(path, info):
    require(path.stat().st_size <= 32 << 20, 'audio PCM clip byte limit')
    raw = path.read_bytes()
    require(info.get('sample_format') == 'Float32' and info.get('wave_format_tag') == 3 and info.get('bits_per_sample') == 32 and len(raw) >= 44 and raw[:4] == b'RIFF' and raw[8:12] == b'WAVE', 'audio PCM must be a catalogued Float32 WAV')
    end = struct.unpack_from('<I', raw, 4)[0] + 8
    require(end <= len(raw), 'audio PCM truncated WAV')
    at = 12; rate = channels = 0; samples = None; chunks = 0
    while at + 8 <= end:
        chunks += 1; require(chunks <= 4096, 'audio PCM chunk limit')
        kind = raw[at:at+4]; size = struct.unpack_from('<I', raw, at+4)[0]; start = at+8
        require(size <= end-start, 'audio PCM truncated chunk')
        if kind == b'fmt ':
            require(size >= 16, 'audio PCM format chunk')
            tag, channels, rate, _, align, bits = struct.unpack_from('<HHIIHH', raw, start)
            require(tag == 3 and bits == 32 and channels in (1, 2) and align == channels*4, 'audio PCM format/alignment')
        elif kind == b'data':
            require(samples is None, 'audio PCM duplicate data chunk'); samples = memoryview(raw)[start:start+size]
        at = start+size+(size & 1)
    require(samples is not None and len(samples) > 0 and channels in (1, 2) and 8000 <= rate <= 192000, 'audio PCM format/data missing')
    require(len(samples) % (channels*4) == 0 and info.get('sample_rate') == rate and info.get('channels') == channels and info.get('sample_data_bytes') == len(samples) and info.get('frame_count') == len(samples)//(channels*4) and info.get('pcm_data_sha256') == hashlib.sha256(samples).hexdigest(), 'audio PCM catalog/data pin mismatch')
    require(all(math.isfinite(v[0]) for v in struct.iter_unpack('<f', samples)), 'audio PCM nonfinite sample')

def audio_dependencies(session_path, session, replay_sha, build, duration):
    """Validate and enumerate pinned playback dependencies without resolving media.

    Source files retain their bytes and relative names. This validates packaging
    identity/closure; it does not claim native audio selection or mix parity.
    """
    root = pathlib.Path(session_path).resolve().parent
    dependencies = {}; byte_count = 0
    def pinned(base, relative, pin, json_file=False):
        nonlocal byte_count
        path = inside(base, relative)
        require(path.is_file(), 'audio dependency missing: ' + str(path))
        require(isinstance(pin, str) and len(pin) == 64 and all(c in '0123456789abcdefABCDEF' for c in pin) and sha(path) == pin.lower(), 'audio dependency pin mismatch: ' + str(path))
        require(path.is_relative_to(root), 'audio dependency escapes session folder')
        rel = path.relative_to(root).as_posix()
        if rel not in dependencies:
            byte_count += path.stat().st_size
            require(byte_count <= 1 << 30, 'audio dependency disk budget exceeded')
            dependencies[rel] = {'path': path, 'sha256': pin.lower(), 'bytes': path.stat().st_size}
        if json_file:
            require(path.stat().st_size <= 16 << 20, 'audio dependency JSON byte limit')
            return load(path), path
        return path
    def reference(base, ref): return pinned(base, ref['file'], ref['sha256'], True)
    capture, _ = reference(root, session['captured_events'])
    require(capture.get('schema') == 'mvm-native-audio-events-1' and capture.get('source_replay_sha256') == replay_sha and capture.get('source_replay_build') == build and capture.get('duration_ms') == duration, 'audio captured identity/duration mismatch')
    rate = session['timeline_sample_rate']
    require(type(rate) is int and 8000 <= rate <= 192000 and session['duration_frames'] == (duration * rate + 500) // 1000, 'audio timeline duration mismatch')
    for key in ('resolution_policy_id', 'listener_policy_id'): require(isinstance(session.get(key), str) and session[key], 'audio policy identity missing')
    bank, bank_path = reference(root, session['bank_catalog']); bank_root = bank_path.parent
    require(bank.get('schema') == 'native-replay-audio-bank/1' and bank.get('production_event_mapping_allowed') is True and bank.get('source_replay_sha256') == replay_sha and bank.get('source_replay_build', build) == build, 'audio bank replay/build identity mismatch')
    pairs = [('encoded_path', 'encoded_sha256'), ('pcm_path', 'pcm_file_sha256'), ('composite_graph_path', 'composite_graph_sha256'), ('source_metadata_path', 'source_metadata_sha256'), ('source_bank_path', 'source_bank_sha256'), ('source_event_metadata_path', 'source_event_metadata_sha256'), ('source_graph_path', 'source_graph_sha256')]
    def catalog_files(catalog, base):
        require(len(catalog.get('clips', [])) <= 4096, 'audio clip count limit')
        for item in catalog.get('clips', []) + catalog.get('event_variant_memberships', []) + catalog.get('native_event_composite_memberships', []):
            for path_key, pin_key in pairs:
                require((path_key in item) == (pin_key in item), 'audio dependency path/pin incomplete: ' + path_key)
                if path_key in item: pinned(base, item[path_key], item[pin_key])
        for clip in catalog.get('clips', []):
            validate_pcm(inside(base, clip['pcm_path']), clip)
    catalog_files(bank, bank_root)
    for ref in session.get('source_rule_files', []): reference(root, ref)
    if 'composite_source' in session:
        composite = session['composite_source']; bridge, _ = reference(root, composite['bridge'])
        require(composite['bridge']['sha256'] == '7b10d8c633c5da9b10d246ccc799fd08d4d1e505c4610d6ea5aba441db467cf5', 'audio unsupported composite bridge pin')
        mapping = {}
        for item in composite['artifact_map']:
            key = item['source_path'].replace('\\', '/'); value = item['file']
            require(key not in mapping or mapping[key] == value, 'audio ambiguous composite artifact map')
            inside(root, value); mapping[key] = value
        references = {}
        def collect(value):
            if isinstance(value, dict):
                ref = value.get('path', value.get('file'))
                if isinstance(ref, str) and isinstance(value.get('sha256'), str):
                    key = ref.replace('\\', '/'); pin = value['sha256']
                    require(key not in references or references[key] == pin, 'audio ambiguous composite source pin'); references[key] = pin
                for item in value.values(): collect(item)
            elif isinstance(value, list):
                for item in value: collect(item)
        collect(bridge)
        def mapped(ref):
            key = ref.get('path', ref.get('file')).replace('\\', '/')
            require(key in mapping, 'audio composite artifact map missing reference')
            return pinned(root, mapping[key], ref['sha256'], True)
        base_bridge, _ = mapped(bridge['base_source_bridge']); collect(base_bridge)
        catalog, catalog_path = mapped(bridge['composite_catalog'])
        for item in catalog.get('clips', []) + catalog.get('native_event_composite_memberships', []):
            for path_key, pin_key in pairs:
                if path_key in item:
                    key = item[path_key].replace('\\', '/'); pin = item[pin_key]
                    require(key not in references or references[key] == pin, 'audio ambiguous composite catalog pin'); references[key] = pin
        require(set(mapping) == set(references), 'audio composite artifact map coverage mismatch')
        for key, pin in references.items(): pinned(root, mapping[key], pin)
        catalog_files(catalog, catalog_path.parent)
    captured = capture['events']; resolved = session['events']
    require(len(captured) <= 100000 and len(resolved) <= 100000, 'audio event count limit')
    captured_ids = {e['event_id'] for e in captured}; resolved_ids = {e['event_id'] for e in resolved}
    require(len(captured_ids) == len(captured) and len(resolved_ids) == len(resolved) and resolved_ids <= captured_ids, 'audio captured/resolved event identity mismatch')
    playable = sum(e.get('resolution_status') == 'Reconstructed' for e in resolved)
    counts = {'captured': len(captured), 'playable': playable, 'unresolved': len(captured) - playable}
    require(all(session.get('counts', {}).get(key) == value for key, value in counts.items()), 'audio declared counts mismatch')
    return counts, dependencies

# Written and checked by build_stream_layers.py alone.
RECORDED_EXTRAS = ('ability_motion', 'spike', 'blinds', 'world_effects', 'map_objects', 'movement_sounds', 'voice_lines', 'ground_patches', 'walls')
SUPPLEMENTAL_LAYERS = ('abilities', 'cosmetics', 'weapon_state', 'inspections',
    'movement_state', 'muzzle', 'deaths', 'dropped_weapons', 'recorded_effects', *RECORDED_EXTRAS)


def supplemental_layers(path, replay_sha, match_sha):
    """Read an explicit, pinned rich-layer receipt; never discover unrelated data.

    This imports existing reductions, not inferred native evidence. Their usual
    schema/count checks still run during staging and the app validates on load.
    Native audio uses --audio because it owns a separate dependency graph.
    Receipt: {schema: mvm-replay-supplemental-layers-1, source_replay_sha256:
    <hex>, match_data_sha256: <hex>, layers: {deaths: {file: <relative>,
    sha256: <hex>}, ...}}. Paths are relative to the receipt, read-only,
    and cannot escape its folder. CLI layers cannot silently override receipts.
    """
    path = pathlib.Path(path).resolve()
    require(path.stat().st_size <= 1 << 20, 'supplemental manifest exceeds limit')
    data = load(path)
    require(data.get('schema') == 'mvm-replay-supplemental-layers-1', 'supplemental schema')
    require(data.get('source_replay_sha256') == replay_sha and
            data.get('match_data_sha256') == match_sha, 'supplemental replay/match identity')
    layers = data.get('layers')
    require(isinstance(layers, dict) and layers and set(layers) <= set(SUPPLEMENTAL_LAYERS),
            'supplemental layer names')
    resolved = {}
    for name, pin in layers.items():
        require(isinstance(pin, dict), 'supplemental layer pin')
        relative = pin.get('file')
        require(isinstance(relative, str) and relative and
                not pathlib.PureWindowsPath(relative).drive, 'supplemental relative path')
        source = inside(path.parent, relative)
        require(source.is_file() and source.stat().st_size <= 256 << 20,
                'supplemental layer missing or exceeds limit')
        require(sha(source) == pin.get('sha256'), 'supplemental layer hash mismatch')
        resolved[name] = source
    return resolved


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('out'); ap.add_argument('--replay', required=True); ap.add_argument('--match', required=True)
    ap.add_argument('--map-codename', required=True); ap.add_argument('--map-name', required=True); ap.add_argument('--map-package')
    for n in ('abilities', 'ability-presentation', 'cosmetics', 'weapon-state', 'inspections', 'movement-state', 'muzzle', 'deaths', 'dropped-weapons', 'recorded-effects', 'audio', *(name.replace('_', '-') for name in RECORDED_EXTRAS)): ap.add_argument('--'+n)
    ap.add_argument('--eye-offset-cm', type=float); ap.add_argument('--pov-fov', type=float); ap.add_argument('--convention-basis', default='')
    ap.add_argument('--absent', action='append', default=[]); ap.add_argument('--title'); ap.add_argument('--mode', default='')
    ap.add_argument('--recording-basis', default='')
    ap.add_argument('--supplemental-layers', help='Pinned per-replay rich-layer manifest; no extraction or inference')
    a = ap.parse_args(); out = pathlib.Path(a.out).resolve()
    if out.exists(): raise SystemExit('pack folder must be new: '+str(out))
    # a UE package path (/Game/Maps/<Code>/<Code>); Git Bash rewrites a leading '/' into its install folder unless MSYS_NO_PATHCONV=1
    if a.map_package is not None and not a.map_package.startswith('/Game/'): raise SystemExit(f'--map-package must be a /Game/... package path, got {a.map_package!r} (from Git Bash set MSYS_NO_PATHCONV=1)')
    match_dir = pathlib.Path(a.match); md = load(match_dir/'match-data.json'); mf = load(match_dir/'manifest.json')
    replay_sha = md['source_replay_sha256']; duration = md['duration_ms']
    assert sha(a.replay) == replay_sha, 'replay file does not match the match data'
    for n in ('match-data.json', 'player-tracks.bin', 'gunfire.json'): assert mf['outputs'][n]['sha256'] == sha(match_dir/n), n
    absent = dict(x.split('=', 1) for x in a.absent)
    match_sha = mf['outputs']['match-data.json']['sha256']
    if a.supplemental_layers:
        for name, source in supplemental_layers(a.supplemental_layers, replay_sha, match_sha).items():
            require(getattr(a, name) is None, 'supplemental layer duplicates explicit option: ' + name)
            require(name not in absent, 'supplemental layer also declared absent: ' + name)
            setattr(a, name, source)
    recorded_counts = validate_recorded_effects(a.recorded_effects, md, match_sha256=match_sha) if a.recorded_effects else None
    require(recorded_counts is None or 'recorded_effects' not in absent, 'recorded-effects layer is also declared absent')
    # The supplement is only this kit's reduction: it and its ability layer are checked against the app reader's rules.
    presentation_counts = None
    if a.ability_presentation:
        require(a.abilities and not {'abilities', 'ability_presentation'} & set(absent), 'ability presentation needs its staged ability layer')
        validate_abilities(a.abilities, md, match_sha)
        presentation_counts = validate_ability_presentation(a.ability_presentation, a.abilities, md, match_sha)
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
    layers = {'match': match}
    def layer(name, path, rel, schema, extra):
        if not path: absent.setdefault(name, 'not staged'); return
        d = load(path); assert (d['schema'] in schema if isinstance(schema, tuple) else d['schema'] == schema) and d['source_replay_sha256'] == replay_sha, (name, 'identity')
        if 'duration_ms' in d: assert d['duration_ms'] == duration, (name, 'duration')
        layers[name] = put(path, rel) | {'counts': extra(d)}
    layer('abilities', a.abilities, 'source-abilities/ability-data.json', 'mvm-ability-data-1', lambda d: {'objects': len(d['objects']), 'equipment': len(d['equipment']), 'realms': len(d['realm_intervals']), 'kinds': dict(collections.Counter(o['kind'] for o in d['objects']))})
    # Ability entries keep exactly the keys the app already reads from a hand-staged pack: file, sha256, counts.
    if 'abilities' in layers: layers['abilities'] = {key: layers['abilities'][key] for key in ('file', 'sha256', 'counts')}
    if presentation_counts is not None:
        folder = pathlib.Path(a.ability_presentation).resolve().parent
        for relative in ABILITY_WITNESSES: put(folder/relative, 'source-abilities/ability_presentation/'+relative)
        staged = put(a.ability_presentation, 'source-abilities/ability_presentation/ability-presentation.json')
        layers['ability_presentation'] = {'file': staged['file'], 'sha256': staged['sha256'], 'counts': presentation_counts}
    else: absent.setdefault('ability_presentation', 'not staged')
    layer('cosmetics', a.cosmetics, 'source-cosmetics/cosmetic-data.json', 'mvm-source-cosmetics-1', lambda d: {'asset_tuples': len(d['asset_tuples']), 'weapons': len(d['weapons']), 'roster': [p['character_guid'] for p in d['players']]})
    layer('weapon_state', a.weapon_state, 'source-weapon-state/weapon-state-data.json', 'mvm-recorded-weapon-state-1', lambda d: {'weapons': len(d['weapons']), 'reloads': sum(len(w['reloads']) for w in d['weapons'])})
    layer('inspections', a.inspections, 'source-weapon-state/weapon-inspections.json', 'mvm-recorded-inspection-1', lambda d: {'effects': d['effect_count'], 'start_groups': d['distinct_start_group_count'], 'classes': d['native_class_count']})
    layer('movement_state', a.movement_state, 'source-movement-state/movement-state-data.json', ('mvm-recorded-movement-modes-1', 'mvm-recorded-movement-modes-2'), lambda d: {'rows': len(d['raw_fields'])})
    layer('muzzle', a.muzzle, 'source-effects/native-muzzle-profiles.json', 'mvm-native-muzzle-profiles-1', lambda d: {'shots': len(d['shots'])})
    layer('deaths', a.deaths, 'source-deaths/death-data.json', 'mvm-death-data-1', lambda d: death_counts(d, md, match_sha))
    layer('dropped_weapons', a.dropped_weapons, 'source-dropped-weapons/dropped-weapons.json', 'mvm-dropped-weapons-1', lambda d: drop_counts(d, md, match_sha))
    for extra in EXTRA_LAYERS:
        if extra.name in RECORDED_EXTRAS:
            path = getattr(a, extra.name)
            layer(extra.name, path, extra.pack, extra.schema, lambda d: validate_extra(extra.name, path, md, match_sha))
    if recorded_counts is None:
        absent.setdefault('recorded_effects', 'not staged')
    else:
        layers['recorded_effects'] = put(a.recorded_effects, 'source-recorded-effects/recorded-effects.json') | {'counts': recorded_counts}
    if a.audio:
        audio = load(a.audio)
        require(audio.get('schema') == 'native-replay-audio-session/1' and audio.get('source_replay_sha256') == replay_sha and audio.get('source_replay_build') == md.get('replay_build'), 'audio replay/build identity mismatch')
        audio_counts, dependencies = audio_dependencies(a.audio, audio, replay_sha, md.get('replay_build'), duration)
        layers['native_audio'] = put(a.audio, 'source-native-audio/session.json') | {'counts': audio_counts, 'dependencies': [put(value['path'], 'source-native-audio/'+relative) | {'bytes': value['bytes']} for relative, value in sorted(dependencies.items())]}
    else: absent.setdefault('native_audio', 'not staged')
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
