"""Wrap a built map scene (tools/mapkit assemble output) as a Studio map pack (mvm-map-pack-1).

  python -B make_map_pack.py <new-pack-dir> --scene <scene.glb> --codename Rook --name Corrode [--leaves N] [--note "..."] [--layers layers.json]

The scene GLB is hard-linked into the pack folder when it is on the same volume (no extra disk), else copied; the original is never
modified. --layers optionally names a JSON object of map layers (see README: sun, fog, ibl, lightmaps, volume, mra, normals, alpha,
textures, colour, alpha_textures, lamps, emissive) whose files are already inside the pack folder; without it the map renders flat
(base colour). A real pack of a codename replaces any placeholder pack of the same codename in the Studio.

The manifest's play_area (native cm) is DERIVED from the scene: the world-space bounds of every mesh primitive's POSITION accessor
min/max through its node transforms, converted with the app's axes (glTF metres (x, y, z) -> native cm (100x, -100z, 100y)), plus a
10 m margin. The Studio says a recorded position is off the map only outside this box (e.g. an ultimate arena).
scene.triangle_cap is the importer cap for this scene: the app default (3,200,000) unless the scene's counted triangles (indices / 3 per
placed primitive) exceed it, then that count rounded up to 100,000 (the app accepts at most 8,000,000).
"""
import argparse, hashlib, json, os, pathlib, shutil, struct
def sha(p):
    h = hashlib.sha256()
    with open(p, 'rb') as f:
        for b in iter(lambda: f.read(1 << 22), b''): h.update(b)
    return h.hexdigest()
def mat_mul(a, b): return [sum(a[r+4*k]*b[k+4*c] for k in range(4)) for c in range(4) for r in range(4)]  # column-major 4x4
def local(n):
    if 'matrix' in n: return [float(v) for v in n['matrix']]
    tx, ty, tz = n.get('translation', [0, 0, 0]); x, y, z, w = n.get('rotation', [0, 0, 0, 1]); sx, sy, sz = n.get('scale', [1, 1, 1])
    r = [1-2*(y*y+z*z), 2*(x*y+z*w), 2*(x*z-y*w), 2*(x*y-z*w), 1-2*(x*x+z*z), 2*(y*z+x*w), 2*(x*z+y*w), 2*(y*z-x*w), 1-2*(x*x+y*y)]
    return [r[0]*sx, r[1]*sx, r[2]*sx, 0, r[3]*sy, r[4]*sy, r[5]*sy, 0, r[6]*sz, r[7]*sz, r[8]*sz, 0, tx, ty, tz, 1]
def play_area(glb, margin_cm=1000.0):
    b = pathlib.Path(glb).read_bytes(); assert b[:4] == b'glTF'; n = struct.unpack_from('<I', b, 12)[0]; g = json.loads(b[20:20+n])
    lo, hi = [float('inf')]*3, [float('-inf')]*3; tri = [0]
    def walk(i, parent):
        node = g['nodes'][i]; m = mat_mul(parent, local(node))
        for prim in (g['meshes'][node['mesh']]['primitives'] if 'mesh' in node else []):
            acc = g['accessors'][prim['attributes']['POSITION']]; mn, mx = acc['min'], acc['max']
            tri[0] += (g['accessors'][prim['indices']]['count'] if 'indices' in prim else acc['count']) // 3
            for cx in (mn[0], mx[0]):
                for cy in (mn[1], mx[1]):
                    for cz in (mn[2], mx[2]):
                        w = [m[0]*cx+m[4]*cy+m[8]*cz+m[12], m[1]*cx+m[5]*cy+m[9]*cz+m[13], m[2]*cx+m[6]*cy+m[10]*cz+m[14]]
                        nat = (100*w[0], -100*w[2], 100*w[1])
                        for k in range(3): lo[k] = min(lo[k], nat[k]); hi[k] = max(hi[k], nat[k])
        for c in node.get('children', []): walk(c, m)
    ident = [1.0, 0, 0, 0, 0, 1.0, 0, 0, 0, 0, 1.0, 0, 0, 0, 0, 1.0]
    for root in g['scenes'][g.get('scene', 0)]['nodes']: walk(root, ident)
    assert all(v != float('inf') for v in lo), 'scene has no mesh positions'
    return {'min_cm': [round(v-margin_cm, 1) for v in lo], 'max_cm': [round(v+margin_cm, 1) for v in hi],
            'basis': 'derived: scene mesh bounds (POSITION accessor min/max through node transforms) in native cm plus a 10 m margin'}, tri[0]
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
    area, triangles = play_area(target); cap = 3200000 if triangles <= 3200000 else -(-triangles // 100000) * 100000
    if cap > 8000000: raise SystemExit(f'scene has {triangles} triangles; the app accepts at most 8,000,000')
    scene_entry = {'file': 'scene.glb', 'sha256': digest, 'source': str(scene), 'linked': how, 'triangles_indexed': triangles, 'triangle_cap': cap}
    if a.leaves is not None: scene_entry['leaves'] = a.leaves
    manifest = {'schema': 'mvm-map-pack-1', 'codename': a.codename, 'name': a.name, 'placeholder': False, 'note': a.note, 'scene': scene_entry, 'layers': layers, 'play_area': area,
                'tools': {'wrapper': {'file': str(pathlib.Path(__file__).resolve()), 'sha256': sha(__file__)}}}
    (out/'map-manifest.json').write_text(json.dumps(manifest, indent=1)+'\n', encoding='utf-8')
    print(json.dumps({'pack': str(out), 'scene_sha256': digest, 'bytes': target.stat().st_size, 'linked': how, 'layers': sorted(layers)}))
if __name__ == '__main__': main()
