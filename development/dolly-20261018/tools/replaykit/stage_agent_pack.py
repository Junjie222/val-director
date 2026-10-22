"""Stage an agent content pack (3P body + 1P arms) for agents the app's bundled source-players/source-pov packs do not hold.

Reads only local, previously exported assets (approved CUE4Parse exports in agent-vfx-pass-20261019/export-agents) and appearance
bakes made by the bodies-pass bake tool (TP_Core_IdlePose frame 0). Writes a new folder:

  agents-manifest.json            schema mvm-agent-pack-1: "players" entries in the source-players/players-manifest.json agent format
                                  and "pov" entries in the source-pov/pov-manifest.json agent format, paths relative to the pack
  players/<Code>.glb|-materials.glb|-skeleton.json, pov/<Code>.glb|-<material>.png|.mesh-info.json

  python -B stage_agent_pack.py <new-pack-dir> --bakes <bake-dir> Code [Code ...]

1P material rule (same as stage_pov_fidelity.py): base colour = the MI's Albedo texture, else PM_Diffuse. A slot without either, or
with an unlit shading model (e.g. Deadlock's glove-screen hologram), is omitted and listed under omitted_pov_materials; nothing is
substituted. 3P appearance = the bake GLB whose name starts with "<Code>-idle-frame0"; exactly one must exist. Never overwrites.
Does not reproduce native player shaders (MRAE, normal and emissive maps are exported but not bound).
"""
import argparse, hashlib, json, pathlib, re, shutil, struct
EXPORTS = pathlib.Path(r'C:\Users\USER\Documents\Codex\2026-10-13\task-5\agent-vfx-pass-20261019\export-agents')
def sha(p): return hashlib.sha256(pathlib.Path(p).read_bytes()).hexdigest()
def glb_json(p):
    b = pathlib.Path(p).read_bytes(); assert b[:4] == b'glTF'; n = struct.unpack('<I', b[12:16])[0]; return json.loads(b[20:20+n])
def package_file(root, package, suffix):
    path = package.split('.', 1)[0]; assert path.startswith('/Game/'), package
    f = root/'export/ShooterGame/Content'/(path[len('/Game/'):]+suffix); return f if f.exists() else None
def main():
    ap = argparse.ArgumentParser(); ap.add_argument('out'); ap.add_argument('--bakes', required=True); ap.add_argument('--exports', default=str(EXPORTS)); ap.add_argument('codes', nargs='+')
    a = ap.parse_args(); out = pathlib.Path(a.out).resolve(); bakes = pathlib.Path(a.bakes); exports = pathlib.Path(a.exports)
    if out.exists(): raise SystemExit('pack folder must be new: '+str(out))
    (out/'players').mkdir(parents=True); (out/'pov').mkdir()
    def copy(src, rel):
        dst = out/rel; shutil.copyfile(src, dst); h = sha(dst); assert h == sha(src); return {'file': rel, 'sha256': h, 'source': str(src)}
    players, pov, omitted, notes = [], [], [], {}
    for code in a.codes:
        root = exports/('agent-assets-'+code); models = root/'export/ShooterGame/Content/Characters'/code/'S0'
        tp = models/'3P/Models'/f'TP_{code}_S0_Skelmesh.glb'; fp = models/'1P/Models'/f'FP_{code}_S0_Skelmesh.glb'
        skeleton = root/'info/ShooterGame/Content/Characters'/code/'S0/3P/Models'/f'TP_{code}_S0_Skelmesh_Skeleton.skeleton.json'
        info_path = root/'info/ShooterGame/Content/Characters'/code/'S0/1P/Models'/f'FP_{code}_S0_Skelmesh.mesh-info.json'
        baked = sorted(bakes.glob(f'{code}-idle-frame0*-static.glb')); assert len(baked) == 1, (code, baked)
        for f in (tp, fp, skeleton, info_path): assert f.exists(), f
        proof = baked[0].with_name(baked[0].name.replace('-static.glb', '-proof.json'))
        if proof.exists():
            pj = json.loads(proof.read_text(encoding='utf-8')); assert pj['source_mesh_sha256'] == sha(tp), (code, 'bake was made from another mesh')
        players.append({'code': code, 'rig': copy(tp, f'players/{code}.glb'), 'appearance': copy(baked[0], f'players/{code}-materials.glb'), 'skeleton': copy(skeleton, f'players/{code}-skeleton.json'),
                        'appearance_proof': copy(proof, f'players/{code}-bake-proof.json') if proof.exists() else None})
        info = json.loads(info_path.read_text(encoding='utf-8')); slots = info.get('MaterialSlots') or []; rows = []
        for material in glb_json(fp).get('materials', []):
            name = material.get('name', ''); match = [s for s in slots if s.get('Material') and s['Material'].split('.', 1)[0].rsplit('/', 1)[-1] == name] or [s for s in slots if s.get('Slot') == name]
            assert match and len({s['Material'] for s in match}) == 1, (code, name)
            mi_path = package_file(root, match[0]['Material'], '.json'); mi = json.loads(mi_path.read_text(encoding='utf-8')) if mi_path else {}
            textures = mi.get('Textures', {}); props = mi.get('Parameters', {}).get('Properties', {}); overrides = props.get('BasePropertyOverrides') or {}
            shading = str(overrides.get('ShadingModel', ''))
            diffuse = textures.get('Albedo') or textures.get('PM_Diffuse'); texture = package_file(root, diffuse, '.png') if diffuse else None
            if 'MSM_Unlit' in shading or texture is None:
                omitted.append({'agent': code, 'material': name, 'reason': 'unlit shading model (hologram/screen); not reproduced' if 'MSM_Unlit' in shading else 'no exported Albedo/PM_Diffuse texture'}); continue
            safe = re.sub(r'[^A-Za-z0-9_.-]', '_', name)
            rows.append({'name': name, 'base_color': copy(texture, f'pov/{code}-{safe}.png'), 'double_sided': bool(material.get('doubleSided', False) or overrides.get('TwoSided', False) or overrides.get('bTwoSided', False)),
                         'source_material': match[0]['Material'], 'source_material_json': str(mi_path), 'base_color_parameter': 'Albedo' if textures.get('Albedo') else 'PM_Diffuse'})
        assert rows, (code, 'no drawable 1P material')
        pov.append({'code': code, 'rig': copy(fp, f'pov/{code}.glb'), 'materials': rows, 'source_package': info['SourcePackage'], 'mesh_info': copy(info_path, f'pov/{code}.mesh-info.json'), 'skeleton': info.get('SkeletonPath')})
    manifest = {'schema': 'mvm-agent-pack-1', 'scope': 'Private default S0 agent assets. Base colour only: native player shaders (MRAE, normal, emissive, overlays) are not reproduced; animation selection and phase stay inferred.',
                'players': players, 'pov': pov, 'omitted_pov_materials': omitted,
                'tools': {'stager': {'file': str(pathlib.Path(__file__).resolve()), 'sha256': sha(__file__)}}}
    (out/'agents-manifest.json').write_text(json.dumps(manifest, indent=1)+'\n', encoding='utf-8')
    print(json.dumps({'pack': str(out), 'players': [p['code'] for p in players], 'pov': [p['code'] for p in pov], 'omitted': omitted, 'bytes': sum(f.stat().st_size for f in out.rglob('*') if f.is_file())}, indent=1))
if __name__ == '__main__': main()
