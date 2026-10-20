"""Wrap a built map scene (tools/mapkit assemble output) as a Studio map pack (mvm-map-pack-1).

  python -B make_map_pack.py <new-pack-dir> --scene <scene.glb> --codename Rook --name Corrode [--leaves N] [--note "..."] [--layers layers.json]

The scene GLB is hard-linked into the pack folder when it is on the same volume (no extra disk), else copied; the original is never
modified. --layers optionally names a JSON object of map layers (see README: sun, fog, ibl, lightmaps, volume, mra, normals, alpha,
textures, colour, alpha_textures, lamps, emissive) whose files are already inside the pack folder; without it the map renders flat
(base colour). A real pack of a codename replaces any placeholder pack of the same codename in the Studio.
"""
import argparse, hashlib, json, os, pathlib, shutil
def sha(p):
    h = hashlib.sha256()
    with open(p, 'rb') as f:
        for b in iter(lambda: f.read(1 << 22), b''): h.update(b)
    return h.hexdigest()
def main():
    ap = argparse.ArgumentParser(); ap.add_argument('out'); ap.add_argument('--scene', required=True); ap.add_argument('--codename', required=True); ap.add_argument('--name', required=True)
    ap.add_argument('--leaves', type=int); ap.add_argument('--note', default=''); ap.add_argument('--layers')
    a = ap.parse_args(); out = pathlib.Path(a.out).resolve(); scene = pathlib.Path(a.scene).resolve()
    if out.exists(): raise SystemExit('pack folder must be new: '+str(out))
    out.mkdir(parents=True); target = out/'scene.glb'
    try: os.link(scene, target); how = 'hardlink'
    except OSError: shutil.copyfile(scene, target); how = 'copy'
    digest = sha(target); assert digest == sha(scene)
    layers = json.loads(pathlib.Path(a.layers).read_text(encoding='utf-8')) if a.layers else {}
    for name, spec in layers.items():
        for part in ([spec] if 'file' in spec else [v for v in spec.values() if isinstance(v, dict)]):
            f = (out/part['file']).resolve(); assert str(f).startswith(str(out)+os.sep) and f.exists() and sha(f) == part['sha256'], (name, part['file'])
    scene_entry = {'file': 'scene.glb', 'sha256': digest, 'source': str(scene), 'linked': how}
    if a.leaves is not None: scene_entry['leaves'] = a.leaves
    manifest = {'schema': 'mvm-map-pack-1', 'codename': a.codename, 'name': a.name, 'placeholder': False, 'note': a.note, 'scene': scene_entry, 'layers': layers,
                'tools': {'wrapper': {'file': str(pathlib.Path(__file__).resolve()), 'sha256': sha(__file__)}}}
    (out/'map-manifest.json').write_text(json.dumps(manifest, indent=1)+'\n', encoding='utf-8')
    print(json.dumps({'pack': str(out), 'scene_sha256': digest, 'bytes': target.stat().st_size, 'linked': how, 'layers': sorted(layers)}))
if __name__ == '__main__': main()
