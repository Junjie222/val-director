"""mapkit materials: every material binding the Studio uses, for any map scene, in the file formats the app already reads for
Pearl (stdlib only; image decoding by TexTool, which uses the app's own WPF/WIC decoder).

Stages:
    materials          scene GLB + the map's exported material instances -> <out>/materials/
                           source-mra/             MRA maps (layer "mra")
                           source-normals/         tangent-space normal maps (layer "normals")
                           source-alpha/           alpha roles for glTF-OPAQUE materials whose MI is Masked/Translucent (layer "alpha")
                           source-textures/        hi-res base colour (layer "textures")
                           source-colour/          straight-RGB base colour for opaque materials with data alpha (layer "colour")
                           source-alpha-textures/  hi-res base colour of Masked/Translucent materials, alpha kept (layer "alpha_textures")
                           source-emissive/        emissive.json + masks for the path tracer (layer "emissive")
                       and materials-evidence.json (every scene material, every rule decision and refusal)
    materials-verify   re-reads the products with the app loaders' rules -> materials/verification.json, materials/map-pack-layers.json
    materials-compare  validation map only: the same stage on the app's Pearl scene, compared with the app's source-* data

Rules (map-agnostic; Pearl's passes are the reference, see README "Materials"):
  identity   A scene material (glTF name) binds its exported MI JSON: mapkit scenes through extras.mvmSourceMaterial, other scenes
             by file name (several different exports of one name refuse). Texture references resolve to the export's PNG.
  mra        mra-pass-20261016: glTF OPAQUE, MI BlendMode 0, HasTopSpecularMasks, MI binds MRA (or PM_SpecularMasks).
  normals    material-normal-expansion-20261016 (the WallPanelA rule): MI Textures.Normal, BlendMode 0, glTF OPAQUE, not
             IsTranslucent, Scalars "NMINT A" == 1 on the MI itself, HasTopNormals, MSM_AresEnvironment override; plus the app
             loader's size limit (16..2048 px) and a non-flat map (Pearl's hand selection dropped flat "Blank" maps). Pearl's
             pass then hand-picked 7 of its eligible materials; here every eligible material binds. MIs that inherit
             NMINT A = 1 from a parent (not set on the MI) are listed as candidates only: the app loader re-checks the MI.
  alpha      glass-pass-20261016: glTF OPAQUE + MI BlendMode 1 (cutout at OpacityMaskClipValue) or 2 (sorted blend); the
             embedded base-colour image has alpha below 255. (mapkit scenes encode MASK/BLEND in the GLB, so this is usually empty.)
  textures   texture-pass-20261017: the source PNG reduced to the GLB image size differs by <= 4/255 mean RGB (TexTool match:
             integer factors = the pass's box mean, other factors = exact area average). Source must be larger.
  colour     fidelity-audit-20261018: opaque (MI BlendMode 0, not translucent, glTF OPAQUE), the GLB image is that exact source
             texture (logical name), and the source alpha is data (< 255) - a reduced copy may carry premultiplied RGB. The
             Pearl pass proved provenance by a pixel-exact PIL Lanczos resize; here provenance is the mapkit assembler's resize
             record (mapkit scenes) or the TexTool match (straight or premultiplied, <= 4/255).
  alpha_textures  production-pass-20261018: MI BlendMode 1/2 with the GLB carrying that role (MASK/BLEND), exact logical texture.
  emissive   pathtrace-pass-20261017/build_emissive_data.py: MSM_Unlit -> mode 2 (DiffuseColor), switch "Use Alpha As Emissive"
             -> mode 1 (mask = the diffuse alpha, resized like Pillow BILINEAR to <= 512), Colors.EmissiveColor -> mode 3.
  Layers are written disjoint with the app's precedence (textures < colour < alpha_textures): a material lands in the last
  layer whose rule it meets; the evidence keeps every rule's full set."""
import hashlib
import json
import os
import shutil
import struct
import subprocess
from pathlib import Path

from mk_common import HERE, TASK5, game_ref_to_logical, log, map_identity, object_name, read_json, sha256, write_json
from mk_export import index_exports

TEXTOOL = Path(os.environ.get('MVM_TEXTOOL', str(HERE / 'TexTool' / 'bin' / 'Release' / 'net10.0-windows' / 'TexTool.exe')))
LAYER_FOLDERS = dict(mra='source-mra', normals='source-normals', alpha='source-alpha', textures='source-textures', colour='source-colour',
                     alpha_textures='source-alpha-textures', emissive='source-emissive')
MATCH_LIMIT = 4.0


def png_size(data):
    return struct.unpack('>II', data[16:24]) if data[:8] == b'\x89PNG\r\n\x1a\n' else None


def link_or_copy(src, dst):
    """Hard link (same volume, no extra disk) or byte copy; never overwrites."""
    dst = Path(dst)
    dst.parent.mkdir(parents=True, exist_ok=True)
    if dst.exists():
        raise FileExistsError(dst)
    try:
        os.link(src, dst)
    except OSError:
        shutil.copyfile(src, dst)


def textool(command, items, work, tag):
    """Runs TexTool once per (command, tag); a finished report is reused when its job is identical."""
    work.mkdir(parents=True, exist_ok=True)
    job, report = work / f'{tag}-job.json', work / f'{tag}-report.json'
    text = json.dumps(dict(items=items), indent=0, sort_keys=True)
    if report.exists() and job.exists() and job.read_text(encoding='utf-8') == text:
        doc = read_json(report)
    else:
        for p in (job, report):
            if p.exists():
                p.rename(p.with_name(p.name + f'.stale-{int(os.path.getmtime(p))}'))
        job.write_text(text, encoding='utf-8')
        if not TEXTOOL.exists():
            raise SystemExit(f'TexTool.exe missing: build it with {HERE / "TexTool" / "build.ps1"}')
        r = subprocess.run([str(TEXTOOL), command, str(job), str(report)], capture_output=True, text=True)
        if not report.exists():
            raise SystemExit(f'TexTool {command} failed: {r.stdout[-1000:]} {r.stderr[-1000:]}')
        doc = read_json(report)
    return {x.get('Key'): x for x in doc['Results']}


# ------------------------------------------------------------------------------------------------------------------- scene
class Scene:
    """The scene GLB's materials and embedded images (no geometry)."""

    def __init__(self, path):
        self.path = Path(path)
        data = self.path.read_bytes()
        self.sha256 = hashlib.sha256(data).hexdigest()
        length = struct.unpack_from('<I', data, 12)[0]
        doc = json.loads(data[20:20 + length])
        bin_at = 20 + length + 8
        self.images = []
        for i, im in enumerate(doc.get('images') or []):
            v = doc['bufferViews'][im['bufferView']]
            blob = data[bin_at + v.get('byteOffset', 0):bin_at + v.get('byteOffset', 0) + v['byteLength']]
            self.images.append(dict(index=i, name=im.get('name'), sha256=hashlib.sha256(blob).hexdigest(), size=png_size(blob), png=blob[:8] == b'\x89PNG\r\n\x1a\n',
                                    color_type=blob[25] if blob[:8] == b'\x89PNG\r\n\x1a\n' else None))
        self.materials = []
        for i, m in enumerate(doc.get('materials') or []):
            pbr = m.get('pbrMetallicRoughness') or {}
            bc = pbr.get('baseColorTexture')
            self.materials.append(dict(index=i, name=m.get('name') or '', alpha_mode=m.get('alphaMode', 'OPAQUE'), cutoff=m.get('alphaCutoff'),
                                       image=doc['textures'][bc['index']]['source'] if bc else None, factor=pbr.get('baseColorFactor'),
                                       unlit='KHR_materials_unlit' in (m.get('extensions') or {}), package=(m.get('extras') or {}).get('mvmSourceMaterial')))
        self.by_name = {}
        for m in self.materials:
            self.by_name.setdefault(m['name'], []).append(m)


# ----------------------------------------------------------------------------------------------------------------- sources
class Sources:
    """Exported MI JSONs, PNGs and parent property chains of one pass (mapkit's export index, first finished job wins)."""

    def __init__(self, out, prefix):
        self.index = index_exports(out, prefix)
        self.by_basename = {}
        for stem, e in self.index['json'].items():
            self.by_basename.setdefault(stem.rsplit('/', 1)[-1], []).append(e)

    def material(self, name, package=None):
        """(entry, how) or (None, reason). entry = {path, sha256}."""
        if package:
            stem = package[:-7] if package.endswith('.uasset') else package
            e = self.index['json'].get(stem.lower())
            return (e, 'extras.mvmSourceMaterial') if e else (None, 'MI JSON not exported')
        found = self.by_basename.get(name.lower(), [])
        exact = [e for e in found if Path(e['path']).stem == name] or found
        hashes = {e['sha256'] for e in exact}
        if not exact:
            return None, 'no exported MI JSON of this name'
        if len(hashes) > 1:
            return None, f'{len(hashes)} different exports of this name'
        return exact[0], 'file name'

    def png(self, ref):
        if not isinstance(ref, str) or not ref:
            return None
        return self.index['png'].get(game_ref_to_logical(ref).lower())

    def props(self, logical_stem):
        e = self.index['props'].get(logical_stem.lower())
        return read_json(e['path']) if e else None

    def inherited_scalar(self, mi_logical, name, depth=12):
        """Walks MI -> parent MIs -> base Material (CachedExpressionData defaults) for a scalar parameter. Returns (value, source)."""
        stem = mi_logical
        for _ in range(depth):
            p = self.props(stem)
            if p is None:
                return None, f'chain broken at {stem}'
            if p.get('Type') == 'Material':
                ced = p.get('CachedExpressionData') or {}
                names = [x['Name'] for x in ((ced.get('RuntimeEntries') or {}).get('ParameterInfoSet') or [])]
                values = ced.get('ScalarValues') or []
                if name in names and names.index(name) < len(values):
                    return values[names.index(name)], f'{p.get("Name")} default'
                return None, f'{p.get("Name")} has no {name}'
            for v in (p.get('Properties') or {}).get('ScalarParameterValues') or []:
                if (v.get('ParameterInfo') or {}).get('Name') == name:
                    return v.get('ParameterValue'), f'{p.get("Name")} override'
            parent = ((p.get('Properties') or {}).get('Parent') or {}).get('ObjectPath')
            if not parent:
                return None, f'{p.get("Name")} has no parent'
            stem = game_ref_to_logical(parent)
        return None, 'chain too deep'


def overrides(params):
    return ((params.get('Properties') or {}).get('BasePropertyOverrides') or {})


# --------------------------------------------------------------------------------------------------------------- materials
def materials(out, map_path, scene_path=None, evidence_path=None, tag='materials', prefix=None):
    """Builds every material layer for the scene; returns the evidence document."""
    out = Path(out)
    code, _ = map_identity(map_path)
    scene_path = Path(scene_path or out / 'scene' / f'{code.lower()}-world.glb')
    if evidence_path is None and (out / 'scene' / f'{code.lower()}-world.evidence.json').exists() and scene_path == out / 'scene' / f'{code.lower()}-world.glb':
        evidence_path = out / 'scene' / f'{code.lower()}-world.evidence.json'
    target = out / tag
    if (target / 'materials-evidence.json').exists():
        log(f'{tag} exists:', target)
        return read_json(target / 'materials-evidence.json')
    if target.exists():
        n = 1
        while (out / f'{tag}.incomplete-{n}').exists():
            n += 1
        target.rename(out / f'{tag}.incomplete-{n}')
    work = out / f'{tag}-work'
    scene = Scene(scene_path)
    src = Sources(out, prefix or f'map-{code.lower()}-')
    provenance = {}
    if evidence_path:
        ev_scene = read_json(evidence_path)
        if ev_scene['summary']['sha256'] != scene.sha256:
            raise SystemExit('scene evidence belongs to another GLB')
        for im in ev_scene['images']:
            provenance[im['embedded_sha256']] = im
    log(f'{tag}: scene {scene.sha256[:12]} {len(scene.materials)} materials ({len(scene.by_name)} names), {len(scene.images)} images; '
        f'{len(src.index["json"])} exported JSONs; provenance {"assembler evidence" if provenance else "TexTool match"}')
    # ---- per-name records
    rows = {}
    for name in sorted(scene.by_name):
        entries = scene.by_name[name]
        packages = {m['package'] for m in entries}
        r = dict(name=name, entries=[m['index'] for m in entries], alpha_modes=sorted({m['alpha_mode'] for m in entries}),
                 images=sorted({m['image'] for m in entries if m['image'] is not None}), decisions={}, refusals={})
        e, how = src.material(name, next(iter(packages)) if len(packages) == 1 else None)
        if e is None:
            r['mi'] = None
            r['mi_reason'] = how
            rows[name] = r
            continue
        mi = read_json(e['path'])
        params = mi.get('Parameters') or {}
        r.update(mi=e['path'], mi_sha256=e['sha256'], mi_how=how, mi_logical=e['path'].replace('\\', '/').split('/export/', 1)[1][:-5] if '/export/' in e['path'].replace('\\', '/') else None,
                 textures=mi.get('Textures') or {}, blend=params.get('BlendMode'), translucent=params.get('IsTranslucent', False),
                 shading_override=overrides(params).get('ShadingModel'), clip=overrides(params).get('OpacityMaskClipValue'),
                 has_top=dict(diffuse=params.get('HasTopDiffuse'), normals=params.get('HasTopNormals'), specular=params.get('HasTopSpecularMasks'), emissive=params.get('HasTopEmissive')),
                 nmint_a=(params.get('Scalars') or {}).get('NMINT A'), params=params)
        rows[name] = r
    resolved = [r for r in rows.values() if r.get('mi')]
    log(f'{tag}: {len(resolved)}/{len(rows)} material names resolved to an exported MI')
    # ---- image facts (TexTool, app decoder)
    alpha_items = [dict(key=f'glb:{i["index"]}', glb=str(scene.path), image=i['index']) for i in scene.images]
    glb_alpha = textool('alpha', alpha_items, work, 'glb-alpha')
    match_items, normal_items, mra_items = [], [], []
    for r in resolved:
        for img in r['images']:
            im = scene.images[img]
            ref = next((v for k, v in r['textures'].items() if isinstance(v, str) and v.rsplit('.', 1)[-1] == im['name']), None)
            png = src.png(ref)
            r.setdefault('base', {})[img] = dict(image=img, image_name=im['name'], image_sha256=im['sha256'], ref=ref, source=png['path'] if png else None,
                                                 source_sha256=png['sha256'] if png else None, key=next((k for k, v in r['textures'].items() if v == ref), None))
            if png:
                match_items.append(dict(key=f'{r["name"]}|{img}', small=dict(glb=str(scene.path), image=img), big=png['path']))
        n = src.png(r['textures'].get('Normal'))
        if n:
            normal_items.append(dict(key=r['name'], png=n['path']))
    matches = textool('match', match_items, work, 'match') if match_items else {}
    normal_stats = textool('alpha', normal_items, work, 'normal-stats') if normal_items else {}
    # ---- rules
    sets = {k: {} for k in ('mra', 'normals', 'normals_inherited', 'alpha', 'textures', 'colour', 'alpha_textures', 'emissive')}
    for r in resolved:
        name, p, t = r['name'], r['params'], r['textures']
        opaque_gltf = r['alpha_modes'] == ['OPAQUE']
        # mra
        mra_ref = t.get('MRA') or t.get('PM_SpecularMasks')
        why = [w for w, bad in (('no MRA texture', not mra_ref), ('glTF not OPAQUE', not opaque_gltf), ('BlendMode != 0', r['blend'] != 0),
                                ('no HasTopSpecularMasks', not r['has_top']['specular'])) if bad]
        png = src.png(mra_ref) if mra_ref else None
        if mra_ref and not png:
            why.append('MRA PNG not exported')
        if not why:
            sets['mra'][name] = dict(ref=mra_ref, png=png)
        r['decisions']['mra'] = why or 'bound'
        # normals
        nref = t.get('Normal')
        npng = src.png(nref) if nref else None
        base_why = [w for w, bad in (('no Normal texture', not nref), ('BlendMode != 0', r['blend'] != 0), ('glTF not OPAQUE', not opaque_gltf),
                                     ('IsTranslucent', r['translucent']), ('no HasTopNormals', not r['has_top']['normals']),
                                     ('shading override not MSM_AresEnvironment', r['shading_override'] != 'EMaterialShadingModel::MSM_AresEnvironment')) if bad]
        if nref and not npng:
            base_why.append('normal PNG not exported')
        st = normal_stats.get(name) or {}
        if npng and st:
            if not (16 <= st.get('Width', 0) <= 2048 and 16 <= st.get('Height', 0) <= 2048):
                base_why.append(f'normal map {st.get("Width")}x{st.get("Height")} outside the app loader range 16..2048')
            elif all(c['Min'] == c['Max'] for c in st['Rgb'][:2]):
                base_why.append('flat normal map (constant R and G)')
        nwhy = list(base_why)
        if r['nmint_a'] != 1:
            nwhy.append('NMINT A not 1 on the MI' if r['nmint_a'] is not None else 'NMINT A not set on the MI')
        if not nwhy:
            sets['normals'][name] = dict(ref=nref, png=npng)
        elif not base_why and r['nmint_a'] is None and r.get('mi_logical'):
            value, source = src.inherited_scalar(r['mi_logical'], 'NMINT A')
            r['nmint_inherited'] = dict(value=value, source=source)
            if value == 1:
                sets['normals_inherited'][name] = dict(ref=nref, png=npng, nmint_source=source)
        r['decisions']['normals'] = nwhy or 'bound'
        # alpha (glTF OPAQUE but MI Masked/Translucent, embedded alpha < 255)
        emb = [glb_alpha.get(f'glb:{i}') or {} for i in r['images']]
        awhy = [w for w, bad in (('MI not Masked/Translucent', r['blend'] not in (1, 2)), ('glTF not OPAQUE', not opaque_gltf),
                                 ('no embedded base colour', not emb), ('embedded image has no alpha below 255', emb and not all(e.get('FrameHasAlpha') and e.get('AlphaMin', 255) < 255 for e in emb)),
                                 ('no OpacityMaskClipValue on the MI', r['clip'] is None), ('clip outside (0,1)', r['clip'] is not None and not 0 < r['clip'] < 1)) if bad]
        if not awhy:
            sets['alpha'][name] = dict(mode='Masked' if r['blend'] == 1 else 'Translucent', clip=r['clip'])
        r['decisions']['alpha'] = awhy or 'bound'
        # base colour family (textures / colour / alpha_textures)
        bases = list((r.get('base') or {}).values())
        if bases:
            ok_ident = all(b['source'] for b in bases) and len({b['source_sha256'] for b in bases}) == 1
            m = [matches.get(f'{name}|{b["image"]}') or {} for b in bases]
            b0 = bases[0]
            larger = all(x.get('Status') == 'compared' and x['Big'][0] * x['Big'][1] > x['Small'][0] * x['Small'][1] for x in m)
            close = larger and all(x['MeanRgbDiff'] <= MATCH_LIMIT for x in m)
            close_pre = larger and all(min(x['MeanRgbDiff'], x['MeanRgbDiffIfPremultiplied']) <= MATCH_LIMIT for x in m)
            prov = all(provenance.get(b['image_sha256'], {}).get('source_sha256') == b['source_sha256'] for b in bases) if provenance else close_pre
            src_alpha_min = min((x.get('BigAlphaMin', 255) for x in m), default=255)
            info = dict(source=b0['source'], source_sha256=b0['source_sha256'], ref=b0['ref'], key=b0['key'], matches=m, provenance=prov, source_alpha_min=src_alpha_min)
            twhy = [w for w, bad in (('base texture identity not unique', not ok_ident), ('source not larger than the GLB image', ok_ident and not larger),
                                     (f'mean RGB difference above {MATCH_LIMIT}/255', ok_ident and larger and not close)) if bad]
            if not twhy:
                sets['textures'][name] = info
            r['decisions']['textures'] = twhy or 'bound'
            cwhy = [w for w, bad in (('base texture identity not unique', not ok_ident), ('MI not opaque', r['blend'] != 0 or r['translucent']), ('glTF not OPAQUE', not opaque_gltf),
                                     ('has an alpha binding', name in sets['alpha']), ('source not larger than the GLB image', ok_ident and not larger),
                                     ('provenance not verified', ok_ident and larger and not prov), ('source alpha is 255 everywhere (no data alpha)', src_alpha_min == 255)) if bad]
            if not cwhy:
                sets['colour'][name] = info
            r['decisions']['colour'] = cwhy or 'bound'
            gl_modes = set(r['alpha_modes'])
            xwhy = [w for w, bad in (('base texture identity not unique', not ok_ident), ('MI not Masked/Translucent', r['blend'] not in (1, 2)),
                                     ('glTF role is not the MI role', r['blend'] in (1, 2) and gl_modes != {('MASK' if r['blend'] == 1 else 'BLEND')} and not (name in sets['alpha'] and gl_modes == {'OPAQUE'})),
                                     ('provenance not verified', ok_ident and not (prov if larger else True))) if bad]
            if not xwhy:
                sets['alpha_textures'][name] = info
            r['decisions']['alpha_textures'] = xwhy or 'bound'
        # emissive
        sm = r['shading_override']
        cols, scs, sws = p.get('Colors') or {}, p.get('Scalars') or {}, p.get('Switches') or {}
        rgb = lambda c: [c['R'], c['G'], c['B']]
        if sm == 'EMaterialShadingModel::MSM_Unlit':
            sets['emissive'][name] = dict(Mode=2, Mult=rgb(cols['DiffuseColor']) if 'DiffuseColor' in cols else [1, 1, 1])
        elif sws.get('Use Alpha As Emissive'):
            dref = (t.get('Diffuse') or t.get('PM_Diffuse') or '')
            dpng = src.png(dref)
            if dpng:
                sets['emissive'][name] = dict(Mode=1, Mult=rgb(cols.get('Emissive Mult', {'R': 1, 'G': 1, 'B': 1})), source=dpng['path'], SourceTexture=dref.split('.')[-1])
            else:
                r['refusals']['emissive'] = f'Use Alpha As Emissive but diffuse {dref} not exported'
        elif 'EmissiveColor' in cols:
            sets['emissive'][name] = dict(Mode=3, Mult=[x * scs.get('EmissiveMultiplier', 1) for x in rgb(cols['EmissiveColor'])])
    # emissive masks (mode 1)
    mask_items = [dict(key=n, png=e['source'], dst=str(target / 'source-emissive' / f'{n}-emissive-mask.png'), max=512) for n, e in sorted(sets['emissive'].items()) if e['Mode'] == 1]
    target.mkdir(parents=True, exist_ok=True)
    masks = textool('mask', mask_items, work, 'emissive-masks') if mask_items else {}
    # ---- write layers (disjoint with the app precedence textures < colour < alpha_textures)
    final_base = {}
    for layer in ('textures', 'colour', 'alpha_textures'):
        for n in sets[layer]:
            final_base[n] = layer
    products = {}

    def copy_mi(folder, name):
        r = rows[name]
        dst = target / folder / f'{name}.json'
        link_or_copy(r['mi'], dst)
        return dst.name

    # mra
    bindings, used = [], {}
    for name in sorted(sets['mra']):
        e = sets['mra'][name]
        fname = Path(e['png']['path']).name
        if used.get(fname, e['png']['sha256']) != e['png']['sha256']:
            rows[name]['refusals']['mra'] = f'MRA file name {fname} already bound to different bytes'
            continue
        if fname not in used:
            link_or_copy(e['png']['path'], target / 'source-mra' / fname)
            used[fname] = e['png']['sha256']
        bindings.append(dict(Material=name, MaterialFile=copy_mi('source-mra', name), MaterialSha256=rows[name]['mi_sha256'], Mra=e['ref'], MraFile=fname, MraSha256=e['png']['sha256']))
    if bindings:
        products['mra'] = write_manifest(target / 'source-mra' / 'source-mra-bindings.json', dict(SceneSha256=scene.sha256, Channels='R metallic, G roughness, B ambient occlusion (inferred from channel statistics)', Bindings=bindings))
    # normals
    bindings, used = [], {}
    for name in sorted(sets['normals']):
        e = sets['normals'][name]
        fname = Path(e['png']['path']).name
        if used.get(fname, e['png']['sha256']) != e['png']['sha256']:
            rows[name]['refusals']['normals'] = f'normal file name {fname} already bound to different bytes'
            continue
        if fname not in used:
            link_or_copy(e['png']['path'], target / 'source-normals' / fname)
            used[fname] = e['png']['sha256']
        bindings.append(dict(Material=name, MaterialFile=copy_mi('source-normals', name), MaterialSha256=rows[name]['mi_sha256'], Normal=e['ref'], NormalFile=fname,
                             NormalSha256=e['png']['sha256'], SourceMaterialExport=rel(rows[name]['mi']), SourceNormalExport=rel(e['png']['path'])))
    if bindings:
        products['normals'] = write_manifest(target / 'source-normals' / 'source-normal-bindings.json', dict(SceneSha256=scene.sha256,
                                             Rule='BlendMode 0, glTF OPAQUE, NMINT A 1, HasTopNormals, MSM_AresEnvironment; single consistent export; 16..2048 px, not flat', Bindings=bindings))
    if sets['normals_inherited']:
        write_json(target / 'normal-candidates-inherited-nmint.json', dict(SceneSha256=scene.sha256, Note='NOT a layer: these meet the normal rule except that NMINT A is inherited '
                   '(= 1) from a parent instead of set on the MI; the app loader re-checks Scalars["NMINT A"] on the MI and would refuse them.',
                   Candidates=[dict(Material=n, Normal=e['ref'], NormalExport=rel(e['png']['path']), NmintSource=e['nmint_source']) for n, e in sorted(sets['normals_inherited'].items())]))
    # alpha
    bindings = [dict(Material=n, Mode=e['mode'], Clip=e['clip'], MaterialFile=copy_mi('source-alpha', n), MaterialSha256=rows[n]['mi_sha256']) for n, e in sorted(sets['alpha'].items())]
    if bindings:
        products['alpha'] = write_manifest(target / 'source-alpha' / 'source-alpha-bindings.json', dict(SceneSha256=scene.sha256,
                                           Rule='glTF OPAQUE + MI BlendMode 1 (cutout at OpacityMaskClipValue) or 2 (sorted blend, texture alpha); embedded RGBA texture with alpha < 255', Bindings=bindings))
    # base colour layers
    for layer, folder in (('textures', 'source-textures'), ('colour', 'source-colour'), ('alpha_textures', 'source-alpha-textures')):
        bindings, used = [], {}
        for name in sorted(n for n, l in final_base.items() if l == layer):
            e = sets[layer][name]
            base = Path(e['source']).name
            fname = base if layer == 'textures' else f'{e["source_sha256"][:12]}-{base}'
            if used.get(fname, e['source_sha256']) != e['source_sha256']:
                rows[name]['refusals'][layer] = f'file name {fname} already bound to different bytes'
                continue
            if fname not in used:
                link_or_copy(e['source'], target / folder / fname)
                used[fname] = e['source_sha256']
            m0 = e['matches'][0] if e['matches'] else {}
            prov = [dict(MaterialIndex=i, GlbAlphaMode=scene.materials[i]['alpha_mode'], EmbeddedSize=list(scene.images[scene.materials[i]['image']]['size'] or []),
                         EmbeddedPngSha256=scene.images[scene.materials[i]['image']]['sha256'], ProvenanceVerified=e['provenance'],
                         ProvenanceBy='mapkit assembler resize record' if provenance else 'TexTool match')
                    for i in rows[name]['entries'] if scene.materials[i]['image'] is not None]
            if layer == 'textures':
                bindings.append(dict(Material=name, File=fname, Sha256=e['source_sha256'], GlbImageSha256=prov[0]['EmbeddedPngSha256'], GlbSize=m0.get('Small'), SourceSize=m0.get('Big'),
                                     MeanRgbDiff=m0.get('MeanRgbDiff'), MeanAlphaDiff=m0.get('MeanAlphaDiff'), Method=m0.get('Method')))
            elif layer == 'colour':
                bindings.append(dict(Material=name, File=fname, Sha256=e['source_sha256'], SourceSize=m0.get('Big'), SourcePath=rel(e['source']), MaterialSourcePath=rel(rows[name]['mi']),
                                     MaterialSha256=rows[name]['mi_sha256'], DiffuseReference=e['ref'], EffectiveBlendMode=0, IsTranslucent=False,
                                     AlphaRole='Retain original alpha as material data; opaque base colour uses straight RGB and alpha=1', LayerFormulaReproduced=False,
                                     SourceAlphaMin=e['source_alpha_min'], MeanRgbDiff=m0.get('MeanRgbDiff'), MeanRgbDiffIfPremultiplied=m0.get('MeanRgbDiffIfPremultiplied'), Provenance=prov))
            else:
                bindings.append(dict(Material=name, File=fname, Sha256=e['source_sha256'], EffectiveBlendMode=rows[name]['blend'], Clip=rows[name]['clip'], MaterialSha256=rows[name]['mi_sha256'],
                                     MaterialSourcePath=rel(rows[name]['mi']), SourcePath=rel(e['source']), DiffuseReference=e['ref'], SourceSize=m0.get('Big'), Provenance=prov,
                                     AlphaPolicy='Original source alpha retained; existing masked cutoff or sorted translucent blend applies. No force-opaque correction.'))
        if bindings:
            manifest = {'textures': 'source-texture-bindings.json', 'colour': 'source-colour-bindings.json', 'alpha_textures': 'source-alpha-texture-bindings.json'}[layer]
            rule = {'textures': f'source PNG reduced to the GLB embedded size has mean RGB difference <= {MATCH_LIMIT:g}/255 (box mean for integer factors, exact area average otherwise)',
                    'colour': 'Recovered MI opaque + exact logical texture + source hash + verified provenance; source alpha is data (< 255). Source PNG bytes preserved. Use straight RGB for opaque colour; preserve authored alpha roles separately.',
                    'alpha_textures': 'Source MI blend 1/2 with the same glTF role, exact logical diffuse identity, source hash and verified provenance. Original PNG bytes and source alpha preserved.'}[layer]
            products[layer] = write_manifest(target / folder / manifest, dict(SceneSha256=scene.sha256, Rule=rule, Bindings=bindings))
    # emissive
    em = {}
    for n, e in sorted(sets['emissive'].items()):
        row = dict(Mode=e['Mode'], Mult=e['Mult'])
        if e['Mode'] == 1:
            mk = masks.get(n) or {}
            if mk.get('Status') == 'error' or not mk.get('Max'):
                rows[n]['refusals']['emissive'] = 'mask failed' if mk.get('Status') == 'error' else 'empty mask'
                p = target / 'source-emissive' / f'{n}-emissive-mask.png'
                if p.exists():
                    p.rename(work / p.name)
                continue
            row.update(Mask=f'{n}-emissive-mask.png', MaskSha256=mk['Sha256'], SourceTexture=e['SourceTexture'])
        if any(not (0 <= x <= 100) for x in row['Mult']):
            rows[n]['refusals']['emissive'] = f'Mult {row["Mult"]} outside the tracer range 0..100'
            continue
        row['MaterialInstance'] = rel(rows[n]['mi'])
        em[n] = row
    if em:
        path = target / 'source-emissive' / 'emissive.json'
        path.parent.mkdir(parents=True, exist_ok=True)
        with open(path, 'x', encoding='utf-8') as f:
            f.write(json.dumps(dict(Note='source-emissive/: emissive parameters of the scene\'s materials from their recovered MI JSON, for the path tracer.', Materials=em), indent=1))
        products['emissive'] = dict(file=f'source-emissive/emissive.json', sha256=sha256(path), count=len(em), modes={m: sum(1 for r in em.values() if r['Mode'] == m) for m in (1, 2, 3)})
    # ---- evidence
    evidence = dict(schema='mapkit-materials/1', map=map_path, scene=dict(file=str(scene.path), sha256=scene.sha256, materials=len(scene.materials), names=len(scene.by_name), images=len(scene.images)),
                    rules=__doc__[__doc__.index('Rules'):].strip(), match_limit=MATCH_LIMIT, provenance='mapkit assembler evidence' if provenance else 'TexTool match',
                    exports=dict(jobs=src.index['jobs'], json=len(src.index['json']), png=len(src.index['png'])),
                    products=products, rule_sets={k: sorted(v) for k, v in sets.items()},
                    counts={k: len(v) for k, v in sets.items()} | dict(resolved_names=len(resolved), unresolved_names=len(rows) - len(resolved)),
                    unresolved={n: r['mi_reason'] for n, r in rows.items() if not r.get('mi')},
                    materials={n: dict(mi=rel(r['mi']) if r.get('mi') else None, how=r.get('mi_how'), blend=r.get('blend'), translucent=r.get('translucent'), alpha_modes=r['alpha_modes'],
                                       shading_override=r.get('shading_override'), nmint_a=r.get('nmint_a'), nmint_inherited=r.get('nmint_inherited'), decisions=r['decisions'], refusals=r['refusals'],
                                       base=[dict(image=b['image_name'], source=rel(b['source']) if b['source'] else None, key=b['key'],
                                                  match={k: v for k, v in (matches.get(f'{n}|{b["image"]}') or {}).items() if k != 'Key'}) for b in (r.get('base') or {}).values()])
                               for n, r in rows.items()})
    write_json(target / 'materials-evidence.json', evidence)
    log(f'{tag}:', {k: v.get('count') for k, v in products.items()}, 'rule sets', evidence['counts'])
    return evidence


def rel(path):
    try:
        return os.path.relpath(path, TASK5)
    except ValueError:
        return str(path)


def write_manifest(path, doc):
    path.parent.mkdir(parents=True, exist_ok=True)
    with open(path, 'x', encoding='utf-8', newline='\n') as f:
        json.dump(doc, f, indent=1)
    return dict(file=f'{path.parent.name}/{path.name}', sha256=sha256(path), count=len(doc['Bindings']))
