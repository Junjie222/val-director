"""Wrap a built map scene (tools/mapkit assemble output) as a Studio map pack (mvm-map-pack-1).

  python -B make_map_pack.py <new-pack-dir> --scene <scene.glb> --codename Rook --name Corrode [--leaves N] [--note "..."] [--layers layers.json]
                            [--mapkit <pass>/lighting/map-pack-layers.json <pass>/env/map-pack-layers.json <pass>/materials/map-pack-layers.json]
                            [--pair-blend-mra <pass>/export] [--sky-dome <pass>/scene/<code>-sky.glb --export-root <pass>/export]

The scene GLB is hard-linked into the pack folder when it is on the same volume (no extra disk), else copied; the original is never
modified. --layers optionally names a JSON object of map layers (see README: sun, fog, ibl, lightmaps, volume, mra, normals, alpha,
textures, colour, alpha_textures, lamps, emissive) whose files are already inside the pack folder; without it the map renders flat
(base colour). A real pack of a codename replaces any placeholder pack of the same codename in the Studio.
--mapkit names tools/mapkit layer handoffs (mapkit-{lighting,env,material}-layers/1): each folder of its copy_into_pack is hard-linked
(else copied) into the pack under that name, every file it lists is checked by size and SHA-256, its scene_sha256 (when present) must
equal the wrapped scene, and its layers are merged (a layer named twice is refused). The sources are recorded in layer_sources.
--pair-blend-mra re-pairs the "mra" layer of two-layer blend materials: the exporter's top-level textures of such an MI can mix
layers (PM_Diffuse = "Diffuse B" but PM_SpecularMasks = "MRA A"), which gives one layer's colour the other layer's roughness. For
those bindings only, the binding is pointed at the MRA of the PM_Diffuse layer ("MRA X", found by its package path under the export
root, linked into the pack's MRA folder) and names "MraParameter"; a layer MRA that was not exported drops the binding (default
roughness). The app accepts "MraParameter" only under that same rule. A new manifest (source-mra-bindings.paired.json) is written in
the pack; the mapkit manifest is untouched. Changes are recorded in derived_layers.mra.

--sky-dome adds the "sky_dome" layer from the tools/mapkit sky product (<code>-sky.glb and its <code>-sky.evidence.json beside it): the GLB
and the FULL-resolution source texture the GLB embeds at 384 px (named and hash-pinned in the evidence) are hard-linked into sky/, and
emissive_linear = DiffuseColor x Brightness of the dome's MI (read from its exported .properties.json under --export-root; a parameter the
MI does not override counts as 1). The multiplier rule is inferred from the parameter names of the unlit emissive base material; its graph
is not translated. The app draws the dome behind the world and in the tracer's camera-miss background; it lights nothing.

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
def link(src, dst):
    dst.parent.mkdir(parents=True, exist_ok=True)
    try: os.link(src, dst); return 'hardlink'
    except OSError: shutil.copyfile(src, dst); return 'copy'
def mapkit_layers(out, digest, files):
    layers, sources = {}, []
    for f in files:
        f = pathlib.Path(f).resolve(); h = json.loads(f.read_text(encoding='utf-8'))
        if not str(h.get('schema', '')).startswith('mapkit-'): raise SystemExit(f'{f}: not a mapkit layer handoff')
        if h.get('scene_sha256') not in (None, digest): raise SystemExit(f'{f}: its layers belong to scene {h["scene_sha256"]}, not {digest}')
        how = set()
        for dest, folder in h['copy_into_pack'].items():
            for src in sorted(pathlib.Path(folder).rglob('*')):
                if src.is_file(): how.add(link(src, out/dest/src.relative_to(folder)))
        for rel, e in h['files'].items():
            t = (out/rel).resolve(); assert str(t).startswith(str(out)+os.sep) and t.stat().st_size == e['bytes'] and sha(t) == e['sha256'], (f.name, rel)
        for name, spec in h['layers'].items():
            if name in layers: raise SystemExit(f'layer {name} is named twice')
            layers[name] = spec
        sources.append({'file': str(f), 'sha256': sha(f), 'schema': h['schema'], 'map': h.get('map'), 'layers': sorted(h['layers']), 'files': len(h['files']), 'linked': sorted(how)})
    return layers, sources
def pair_blend_mra(out, layers, export_root):
    spec = layers['mra']; manifest = (out/spec['file']).resolve(); folder = manifest.parent; m = json.loads(manifest.read_text(encoding='utf-8'))
    kept, changes = [], []
    for b in m['Bindings']:
        t = json.loads((folder/b['MaterialFile']).read_text(encoding='utf-8'))['Textures']; top = t.get('MRA') or t.get('PM_SpecularMasks'); diffuse = t.get('PM_Diffuse')
        layer = [x for x in 'ABCD' if t.get(f'Diffuse {x}') is not None and t.get(f'Diffuse {x}') == diffuse and t.get(f'MRA {x}') is not None]
        # only an unambiguous mix: exactly one layer carries PM_Diffuse, its MRA is not the top one, and the top MRA is another layer's
        if len(layer) != 1 or top == t[f'MRA {layer[0]}'] or not any(t.get(f'MRA {x}') == top for x in 'ABCD'): kept.append(b); continue
        x = layer[0]; want = t[f'MRA {x}']; rel = want.split('.')[0].replace('/Game/', 'ShooterGame/Content/', 1) + '.png'
        found = sorted(pathlib.Path(export_root).glob('*/export/' + rel))
        if not found: changes.append({'material': b['Material'], 'from': top, 'to': None, 'reason': f'MRA {x} of the PM_Diffuse layer was not exported; binding dropped'}); continue
        name = pathlib.Path(rel).name; target = folder/name; digest = sha(found[0])
        if target.exists():
            if sha(target) != digest: raise SystemExit(f'{name} in the pack differs from {found[0]}')
        else: link(found[0], target)
        nb = dict(b); nb.update({'Mra': want, 'MraFile': name, 'MraSha256': digest, 'MraParameter': f'MRA {x}', 'PairedFrom': top}); kept.append(nb)
        changes.append({'material': b['Material'], 'from': top, 'to': want, 'parameter': f'MRA {x}', 'file': name, 'sha256': digest})
    if not changes: return None
    new = dict(m); new['Bindings'] = kept; new['Paired'] = 'make_map_pack --pair-blend-mra: MRA of the PM_Diffuse layer for two-layer blends whose exported top-level textures mix layers'
    path = folder/'source-mra-bindings.paired.json'; path.write_text(json.dumps(new, indent=1) + '\n', encoding='utf-8')
    layers['mra'] = {'file': str(path.relative_to(out)).replace('\\', '/'), 'sha256': sha(path), 'count': len(kept)}
    return {'from': {'file': spec['file'], 'sha256': spec['sha256'], 'count': spec.get('count')}, 'changes': changes}
def sky_dome(out, glb, export_root):
    glb = pathlib.Path(glb).resolve(); ev = json.loads(glb.with_name(glb.stem + '.evidence.json').read_text(encoding='utf-8')); summary = ev['summary']
    if summary.get('product') != 'sky' or summary.get('sha256') != sha(glb): raise SystemExit(f'{glb}: not the mapkit sky product its evidence describes')
    if len(ev['materials']) != 1 or len(ev['images']) != 1: raise SystemExit('sky dome: expected one material and one image')
    mat, img = ev['materials'][0], ev['images'][0]
    if mat.get('shading') != 'MSM_Unlit' or mat.get('blend') != 'BLEND_Opaque': raise SystemExit(f'sky dome material {mat.get("name")} is not opaque unlit')
    tex = pathlib.Path(img['source']); digest = sha(tex)
    if digest != img['source_sha256']: raise SystemExit(f'{tex} changed since the sky was assembled')
    rel = mat['package'].rsplit('.', 1)[0] + '.properties.json'; found = sorted(pathlib.Path(export_root).glob('*/materials/' + rel))
    if not found: raise SystemExit(f'sky dome MI {rel} not found under {export_root}')
    props = json.loads(found[0].read_text(encoding='utf-8'))['Properties']
    scalars = {x['ParameterInfo']['Name']: x['ParameterValue'] for x in props.get('ScalarParameterValues') or []}
    vectors = {x['ParameterInfo']['Name']: x['ParameterValue'] for x in props.get('VectorParameterValues') or []}
    textures = {x['ParameterInfo']['Name']: x['ParameterValue']['ObjectName'] for x in props.get('TextureParameterValues') or []}
    if not any(tex.stem in v for v in textures.values()): raise SystemExit(f'sky dome MI does not bind {tex.stem}')
    colour = vectors.get('DiffuseColor', {'R': 1.0, 'G': 1.0, 'B': 1.0}); brightness = scalars.get('Brightness', 1.0)
    emissive = [round(colour[c] * brightness, 6) for c in 'RGB']
    b = glb.read_bytes(); n = struct.unpack_from('<I', b, 12)[0]; g = json.loads(b[20:20+n])
    triangles = sum((g['accessors'][p_['indices']]['count'] if 'indices' in p_ else g['accessors'][p_['attributes']['POSITION']]['count']) // 3 for m in g['meshes'] for p_ in m['primitives'])
    if triangles != summary['triangles']: raise SystemExit(f'sky dome GLB holds {triangles} triangles, its evidence {summary["triangles"]}')
    link(glb, out/'sky'/glb.name); link(tex, out/'sky'/tex.name)
    w, h = img['source_size']
    return {'mesh': {'file': f'sky/{glb.name}', 'sha256': summary['sha256'], 'triangles': triangles, 'source': str(glb)},
            'texture': {'file': f'sky/{tex.name}', 'sha256': digest, 'width': w, 'height': h, 'source': str(tex)},
            'emissive_linear': emissive, 'material': mat['name'], 'material_instance': str(found[0].resolve()),
            'parameters': {'DiffuseColor': [colour[c] for c in 'RGB'] if 'DiffuseColor' in vectors else None, 'Brightness': scalars.get('Brightness')},
            'rule': 'inferred: unlit emissive = sRGB-decoded texture x DiffuseColor x Brightness (parameter names of the base material; graph not translated); drawn behind the world, lights nothing'}
def main():
    ap = argparse.ArgumentParser(); ap.add_argument('out'); ap.add_argument('--scene', required=True); ap.add_argument('--codename', required=True); ap.add_argument('--name', required=True)
    ap.add_argument('--leaves', type=int); ap.add_argument('--note', default=''); ap.add_argument('--layers'); ap.add_argument('--mapkit', nargs='+', default=[]); ap.add_argument('--pair-blend-mra'); ap.add_argument('--sky-dome'); ap.add_argument('--export-root')
    a = ap.parse_args(); out = pathlib.Path(a.out).resolve(); scene = pathlib.Path(a.scene).resolve()
    if out.exists(): raise SystemExit('pack folder must be new: '+str(out))
    out.mkdir(parents=True); target = out/'scene.glb'
    try: os.link(scene, target); how = 'hardlink'
    except OSError: shutil.copyfile(scene, target); how = 'copy'
    digest = sha(target); assert digest == sha(scene)
    layers = json.loads(pathlib.Path(a.layers).read_text(encoding='utf-8')) if a.layers else {}
    kit, sources = mapkit_layers(out, digest, a.mapkit)
    for name in kit:
        if name in layers: raise SystemExit(f'layer {name} is named twice')
    layers.update(kit)
    if a.sky_dome:
        if not a.export_root: raise SystemExit('--sky-dome needs --export-root (the mapkit export folder holding the dome MI)')
        if 'sky_dome' in layers: raise SystemExit('layer sky_dome is named twice')
        layers['sky_dome'] = sky_dome(out, a.sky_dome, a.export_root)
    derived = {'mra': pair_blend_mra(out, layers, a.pair_blend_mra)} if a.pair_blend_mra and 'mra' in layers else {}
    derived = {k: v for k, v in derived.items() if v}
    for name, spec in layers.items():
        for part in ([spec] if 'file' in spec else [v for v in spec.values() if isinstance(v, dict) and 'file' in v]):
            f = (out/part['file']).resolve(); assert str(f).startswith(str(out)+os.sep) and f.exists() and sha(f) == part['sha256'], (name, part['file'])
    area, triangles = play_area(target); cap = 3200000 if triangles <= 3200000 else -(-triangles // 100000) * 100000
    if cap > 8000000: raise SystemExit(f'scene has {triangles} triangles; the app accepts at most 8,000,000')
    scene_entry = {'file': 'scene.glb', 'sha256': digest, 'source': str(scene), 'linked': how, 'triangles_indexed': triangles, 'triangle_cap': cap}
    if a.leaves is not None: scene_entry['leaves'] = a.leaves
    manifest = {'schema': 'mvm-map-pack-1', 'codename': a.codename, 'name': a.name, 'placeholder': False, 'note': a.note, 'scene': scene_entry, 'layers': layers, 'play_area': area,
                **({'layer_sources': sources} if sources else {}), **({'derived_layers': derived} if derived else {}), 'tools': {'wrapper': {'file': str(pathlib.Path(__file__).resolve()), 'sha256': sha(__file__)}}}
    (out/'map-manifest.json').write_text(json.dumps(manifest, indent=1)+'\n', encoding='utf-8')
    print(json.dumps({'pack': str(out), 'scene_sha256': digest, 'bytes': target.stat().st_size, 'linked': how, 'layers': sorted(layers)}))
if __name__ == '__main__': main()
