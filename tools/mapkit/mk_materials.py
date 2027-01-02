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
             record (mapkit scenes) or the TexTool match (straight, premultiplied, or alpha-weighted with matching alpha, <= 4/255).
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
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

from mk_common import HERE, TASK5, game_ref_to_logical, log, map_identity, object_name, plain_path, read_json, sha256, write_json
from mk_export import index_exports

TEXTOOL = Path(os.environ.get('MVM_TEXTOOL', str(HERE / 'TexTool' / 'bin' / 'Release' / 'net10.0-windows' / 'TexTool.exe')))
LAYER_FOLDERS = dict(mra='source-mra', normals='source-normals', alpha='source-alpha', textures='source-textures', colour='source-colour',
                     alpha_textures='source-alpha-textures', emissive='source-emissive')
MATCH_LIMIT = 4.0
_TEXTOOL_SHA_CACHE = {}


def _io_workers(count):
    return min(8, max(1, os.cpu_count() or 4), count)


def _textool_dll_sha256():
    dll = TEXTOOL.with_suffix('.dll')
    st = dll.stat()
    key = (str(dll), st.st_mtime_ns, st.st_size)
    cached = _TEXTOOL_SHA_CACHE.get(key)
    if cached is None:
        cached = sha256(dll)
        _TEXTOOL_SHA_CACHE[key] = cached
    return cached


def _sha256_many(paths, cache):
    missing = [p for p in dict.fromkeys(paths) if str(p) not in cache]
    if not missing:
        return
    if len(missing) >= 8:
        with ThreadPoolExecutor(max_workers=_io_workers(len(missing))) as pool:
            for p, h in zip(missing, pool.map(sha256, missing)):
                cache[str(p)] = h
    else:
        for p in missing:
            cache[str(p)] = sha256(p)


def png_size(data):
    return struct.unpack_from('>II', data, 16) if data[:8] == b'\x89PNG\r\n\x1a\n' else None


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
    """Runs TexTool once per (command, tag); a finished report is reused when its job (items + TexTool build) is identical."""
    work.mkdir(parents=True, exist_ok=True)
    job, report = work / f'{tag}-job.json', work / f'{tag}-report.json'
    if not TEXTOOL.exists():
        raise SystemExit(f'TexTool.exe missing: build it with {HERE / "TexTool" / "build.ps1"}')
    text = json.dumps(dict(items=items, textool=_textool_dll_sha256()), indent=0, sort_keys=True)
    if report.exists() and job.exists() and job.read_text(encoding='utf-8') == text and all(Path(i['dst']).exists() for i in items if 'dst' in i):
        doc = read_json(report)
    else:
        for p in (job, report):
            if p.exists():
                p.rename(p.with_name(p.name + f'.stale-{int(os.path.getmtime(p))}'))
        job.write_text(text, encoding='utf-8')
        r = subprocess.run([str(TEXTOOL), command, plain_path(job), plain_path(report)], capture_output=True, text=True, errors='replace')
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
        mv = memoryview(data)
        raw_images = doc.get('images') or []
        views = doc.get('bufferViews') or []
        blobs = []
        for im in raw_images:
            v = views[im['bufferView']]
            start = bin_at + v.get('byteOffset', 0)
            blobs.append(mv[start:start + v['byteLength']])
        if len(blobs) >= 32:
            with ThreadPoolExecutor(max_workers=_io_workers(len(blobs))) as pool:
                hashes = list(pool.map(lambda b: hashlib.sha256(b).hexdigest(), blobs))
        else:
            hashes = [hashlib.sha256(b).hexdigest() for b in blobs]
        self.images = []
        for i, (im, blob, digest) in enumerate(zip(raw_images, blobs, hashes)):
            is_png = blob[:8] == b'\x89PNG\r\n\x1a\n'
            self.images.append(dict(index=i, name=im.get('name'), sha256=digest, size=png_size(blob), png=is_png,
                                    color_type=blob[25] if is_png else None))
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
        self._props_cache = {}
        for stem, e in self.index['json'].items():
            self.by_basename.setdefault(stem.rsplit('/', 1)[-1], []).append(e)

    def _read_props(self, path):
        cached = self._props_cache.get(path)
        if cached is None and path not in self._props_cache:
            cached = read_json(path)
            self._props_cache[path] = cached
        return cached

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
        return self._read_props(e['path']) if e else None

    def inherited_scalar(self, mi_logical, name, depth=12):
        """Walks MI -> parent MIs -> base Material (CachedExpressionData defaults) for a scalar parameter.
        Returns (value, source, chain): chain lists every properties file read, hash-pinned."""
        stem, chain = mi_logical, []
        for _ in range(depth):
            e = self.index['props'].get(stem.lower())
            if e is None:
                return None, f'chain broken at {stem}', chain
            p = self._read_props(e['path'])
            chain.append(dict(package=stem, properties=rel(e['path']), sha256=e['sha256']))
            if p.get('Type') == 'Material':
                ced = p.get('CachedExpressionData') or {}
                names = [x['Name'] for x in ((ced.get('RuntimeEntries') or {}).get('ParameterInfoSet') or [])]
                values = ced.get('ScalarValues') or []
                if name in names and len(names) == len(values):
                    return values[names.index(name)], f'{p.get("Name")} default', chain
                return None, f'{p.get("Name")} has no {name}', chain
            for v in (p.get('Properties') or {}).get('ScalarParameterValues') or []:
                if (v.get('ParameterInfo') or {}).get('Name') == name:
                    return v.get('ParameterValue'), f'{p.get("Name")} override', chain
            parent = ((p.get('Properties') or {}).get('Parent') or {}).get('ObjectPath')
            if not parent:
                return None, f'{p.get("Name")} has no parent', chain
            stem = game_ref_to_logical(parent)
        return None, 'chain too deep', chain

    def inherited_texture(self, mi_logical, name, depth=12):
        """Like inherited_scalar for a texture parameter: MI TextureParameterValues -> parents -> the base Material's
        CachedExpressionData TextureValues (named by the RuntimeEntries group of the same length). Returns (ref, source, chain)."""
        stem, chain = mi_logical, []
        for _ in range(depth):
            e = self.index['props'].get(stem.lower())
            if e is None:
                return None, f'chain broken at {stem}', chain
            p = self._read_props(e['path'])
            chain.append(dict(package=stem, properties=rel(e['path']), sha256=e['sha256']))
            if p.get('Type') == 'Material':
                ced = p.get('CachedExpressionData') or {}
                values = ced.get('TextureValues') or []
                for key, group in ced.items():
                    names = [x['Name'] for x in ((group or {}).get('ParameterInfoSet') or [])] if key.startswith('RuntimeEntries') and isinstance(group, dict) else []
                    if name in names and len(names) == len(values):
                        return values[names.index(name)].get('AssetPathName'), f'{p.get("Name")} default', chain
                return None, f'{p.get("Name")} has no {name}', chain
            for v in (p.get('Properties') or {}).get('TextureParameterValues') or []:
                if (v.get('ParameterInfo') or {}).get('Name') == name:
                    return (v.get('ParameterValue') or {}).get('ObjectPath'), f'{p.get("Name")} override', chain
            parent = ((p.get('Properties') or {}).get('Parent') or {}).get('ObjectPath')
            if not parent:
                return None, f'{p.get("Name")} has no parent', chain
            stem = game_ref_to_logical(parent)
        return None, 'chain too deep', chain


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
    matched = {}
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
        matched[name] = (r, e, how)
    mi_paths = list(dict.fromkeys(e['path'] for _, e, _ in matched.values()))
    if len(mi_paths) >= 16:
        with ThreadPoolExecutor(max_workers=_io_workers(len(mi_paths))) as pool:
            mi_docs = dict(zip(mi_paths, pool.map(read_json, mi_paths)))
    else:
        mi_docs = {p: read_json(p) for p in mi_paths}
    for name, (r, e, how) in matched.items():
        mi = mi_docs[e['path']]
        params = mi.get('Parameters') or {}
        r.update(mi=e['path'], mi_sha256=e['sha256'], mi_how=how, mi_logical=e['path'].replace('\\', '/').rsplit('/export/', 1)[1][:-5] if '/export/' in e['path'].replace('\\', '/') else None,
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
    sets = {k: {} for k in ('mra', 'normals', 'normals_inherited', 'alpha', 'textures', 'colour', 'colour_any_alpha', 'alpha_textures', 'emissive')}
    for r in resolved:
        name, p, t = r['name'], r['params'], r['textures']
        opaque_gltf = r['alpha_modes'] == ['OPAQUE']
        # mra
        mra_ref = t.get('MRA') or t.get('PM_SpecularMasks')
        stand_in = t.get('PM_Diffuse')  # the scene can draw layer A of a blend instead; the top-level MRA then belongs to the other layer
        other_layer = bool(stand_in) and any(e['ref'] and e['ref'] == t.get('Diffuse A') != stand_in for e in r.get('base', {}).values())
        why = [w for w, bad in (('no MRA texture', not mra_ref), ('glTF not OPAQUE', not opaque_gltf), ('BlendMode != 0', r['blend'] != 0),
                                ('no HasTopSpecularMasks', not r['has_top']['specular']), ('it belongs to the blend layer that is not drawn', other_layer)) if bad]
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
        elif nref and r['nmint_a'] is None and r.get('mi_logical'):
            # The NMINT question (TRANSFER-REPORT): does NMINT A = 1 hold through the parent chain? Recorded for every normal-bearing
            # MI that does not set it; a candidate only when everything else in the rule holds.
            value, source, chain = src.inherited_scalar(r['mi_logical'], 'NMINT A')
            r['nmint_inherited'] = dict(value=value, source=source)
            if value == 1 and not base_why:
                sets['normals_inherited'][name] = dict(ref=nref, png=npng, nmint_source=source, chain=chain)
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
            # TexTool provenance (scenes without an assembler record): straight, premultiplied, or alpha-weighted after a premultiplied
            # resize (Pillow RGBA) where the alpha channel itself also matches.
            aw = lambda x: x['MeanRgbDiffAlphaWeighted'] if x.get('MeanRgbDiffAlphaWeighted') is not None and x['MeanAlphaDiff'] <= MATCH_LIMIT else float('inf')
            close_pre = larger and all(min(x['MeanRgbDiff'], x['MeanRgbDiffIfPremultiplied'], aw(x)) <= MATCH_LIMIT for x in m)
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
            if all(w.startswith('source alpha is 255') for w in cwhy):
                sets['colour_any_alpha'][name] = info  # the Pearl colour rule without the data-alpha condition (comparison only)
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
                   Candidates=[dict(Material=n, MaterialExport=rel(rows[n]['mi']), MaterialSha256=rows[n]['mi_sha256'], Normal=e['ref'], NormalExport=rel(e['png']['path']), NormalSha256=e['png']['sha256'],
                                   NmintSource=e['nmint_source'], NmintChain=e['chain']) for n, e in sorted(sets['normals_inherited'].items())]))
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
                    nmint=nmint_summary(resolved),
                    materials={n: dict(mi=rel(r['mi']) if r.get('mi') else None, how=r.get('mi_how'), blend=r.get('blend'), translucent=r.get('translucent'), alpha_modes=r['alpha_modes'],
                                       shading_override=r.get('shading_override'), nmint_a=r.get('nmint_a'), nmint_inherited=r.get('nmint_inherited'), decisions=r['decisions'], refusals=r['refusals'],
                                       base=[dict(image=b['image_name'], source=rel(b['source']) if b['source'] else None, source_sha256=b['source_sha256'], key=b['key'],
                                                  match={k: v for k, v in (matches.get(f'{n}|{b["image"]}') or {}).items() if k != 'Key'}) for b in (r.get('base') or {}).values()])
                               for n, r in rows.items()})
    write_json(target / 'materials-evidence.json', evidence)
    log(f'{tag}:', {k: v.get('count') for k, v in products.items()}, 'rule sets', evidence['counts'])
    return evidence


def nmint_summary(resolved):
    """The NMINT question: where NMINT A comes from for every MI that binds a Normal texture."""
    out = {}
    for r in resolved:
        if not r['textures'].get('Normal'):
            continue
        if r['nmint_a'] is not None:
            key = 'set on the MI: 1' if r['nmint_a'] == 1 else 'set on the MI: other value'
        else:
            inh = r.get('nmint_inherited') or {}
            key = f'inherited: {inh.get("value")} ({inh.get("source")})' if inh.get('value') is not None else f'unresolved: {inh.get("source")}'
        out[key] = out.get(key, 0) + 1
    return dict(sorted(out.items(), key=lambda kv: -kv[1]))


def rel(path):
    try:
        return os.path.relpath(path, TASK5)
    except ValueError:
        return str(path)


def write_manifest(path, doc):
    path.parent.mkdir(parents=True, exist_ok=True)
    payload = json.dumps(doc, indent=1).encode('utf-8')
    with open(path, 'xb') as f:
        f.write(payload)
    return dict(file=f'{path.parent.name}/{path.name}', sha256=hashlib.sha256(payload).hexdigest(), count=len(doc['Bindings']))


# ------------------------------------------------------------------------------------------------------------------ verify
MANIFESTS = dict(mra='source-mra-bindings.json', normals='source-normal-bindings.json', alpha='source-alpha-bindings.json', textures='source-texture-bindings.json',
                 colour='source-colour-bindings.json', alpha_textures='source-alpha-texture-bindings.json')


def materials_verify(out, map_path, tag='materials'):
    """Re-reads every material layer with the app loaders' rules (SourceMraBindings, SourceNormalBindings, SourceAlphaBindings,
    SourceTextureBindings, GpuPathTracer.LoadEmissive); writes <tag>/verification.json and, when all pass, <tag>/map-pack-layers.json."""
    out = Path(out)
    target = out / tag
    handoff = target / 'map-pack-layers.json'
    handoff.unlink(missing_ok=True)
    ev = read_json(target / 'materials-evidence.json')
    scene_sha = ev['scene']['sha256']
    checks = []

    def check(name, ok, detail=None):
        checks.append(dict(check=name, passed=bool(ok), detail=detail))
        return ok

    def safe(folder, file):
        return file == Path(file).name and not Path(file).is_absolute() and (target / folder / file).exists()

    def load(layer):
        path = target / LAYER_FOLDERS[layer] / MANIFESTS[layer]
        if not path.exists():
            if layer in ev['products']:
                check(f'{layer}: manifest exists', False)
            return None
        raw = path.read_bytes()
        digest = hashlib.sha256(raw).hexdigest()
        sha_cache[str(path)] = digest
        doc = json.loads(raw.decode('utf-8-sig'))
        check(f'{layer}: manifest hash equals the evidence and SceneSha256 is the scene', digest == ev['products'][layer]['sha256'] and doc['SceneSha256'] == scene_sha)
        names = [b['Material'] for b in doc['Bindings']]
        check(f'{layer}: no duplicate material and count = {len(names)}', len(set(names)) == len(names) == ev['products'][layer]['count'])
        return doc
    file_hashes, sha_cache = {}, {}

    def files_ok(layer, doc, file_key, sha_key):
        folder = LAYER_FOLDERS[layer]
        to_hash = [target / folder / b[file_key] for b in doc['Bindings'] if safe(folder, b[file_key])]
        _sha256_many(to_hash, sha_cache)
        bad, conflicts = [], []
        for b in doc['Bindings']:
            f = b[file_key]
            path = target / folder / f
            if not safe(folder, f) or sha_cache.get(str(path)) != b[sha_key]:
                bad.append(f)
            if file_hashes.setdefault(f, b[sha_key]) != b[sha_key]:
                conflicts.append(f)
        check(f'{layer}: every file inside the layer folder with its pinned hash', not bad, bad[:5])
        check(f'{layer}: one hash per file name (SourceTextureBindings shares the name table across layers)', not conflicts, conflicts[:5])

    def png_dims(path):
        with open(path, 'rb') as f:
            return png_size(f.read(33))

    def read_mi_bytes(path):
        raw = path.read_bytes()
        return hashlib.sha256(raw).hexdigest(), json.loads(raw.decode('utf-8-sig'))

    def mi_ok(layer, doc, rule):
        folder = LAYER_FOLDERS[layer]
        safe_paths = list(dict.fromkeys(target / folder / b['MaterialFile'] for b in doc['Bindings'] if safe(folder, b['MaterialFile'])))
        if len(safe_paths) >= 16:
            with ThreadPoolExecutor(max_workers=_io_workers(len(safe_paths))) as pool:
                loaded = dict(zip((str(p) for p in safe_paths), pool.map(read_mi_bytes, safe_paths)))
        else:
            loaded = {str(p): read_mi_bytes(p) for p in safe_paths}
        for key, (digest, _) in loaded.items():
            sha_cache[key] = digest
        bad = []
        for b in doc['Bindings']:
            path = target / folder / b['MaterialFile']
            entry = loaded.get(str(path))
            if entry is None or entry[0] != b['MaterialSha256']:
                bad.append(b['Material'] + ' (hash)')
                continue
            mi = entry[1]
            why = rule(b, mi.get('Textures') or {}, mi.get('Parameters') or {})
            if why:
                bad.append(f'{b["Material"]}: {why}')
        check(f'{layer}: every MI file hash-pinned and still meets the loader rule', not bad, bad[:5])
    d = load('mra')
    if d:
        mi_ok('mra', d, lambda b, t, p: None if (t.get('MRA') or t.get('PM_SpecularMasks')) == b['Mra'] and p.get('BlendMode') == 0 and p.get('HasTopSpecularMasks') else 'rule')
        files_ok('mra', d, 'MraFile', 'MraSha256')
        dims = [png_dims(target / 'source-mra' / b['MraFile']) for b in d['Bindings']]
        check('mra: every map 2..4096 px', all(2 <= w <= 4096 and 2 <= h <= 4096 for w, h in dims))
    d = load('normals')
    if d:
        mi_ok('normals', d, lambda b, t, p: None if t.get('Normal') == b['Normal'] and p.get('BlendMode') == 0 and (p.get('Scalars') or {}).get('NMINT A') == 1 and p.get('HasTopNormals')
              and not p.get('IsTranslucent') and overrides(p).get('ShadingModel') == 'EMaterialShadingModel::MSM_AresEnvironment' else 'rule')
        files_ok('normals', d, 'NormalFile', 'NormalSha256')
        dims = [png_dims(target / 'source-normals' / b['NormalFile']) for b in d['Bindings']]
        check('normals: every map 16..2048 px (SourceNormalBindings refuses the whole layer otherwise)', all(16 <= w <= 2048 and 16 <= h <= 2048 for w, h in dims))
    roles = {}
    d = load('alpha')
    if d:
        def alpha_rule(b, t, p):
            clip = overrides(p).get('OpacityMaskClipValue')
            want = {'Masked': 1, 'Translucent': 2}.get(b['Mode'])
            return None if want and p.get('BlendMode') == want and clip is not None and abs(clip - b['Clip']) <= 1e-9 and 0 < b['Clip'] < 1 else 'rule'
        mi_ok('alpha', d, alpha_rule)
        roles = {b['Material']: b['Mode'] == 'Translucent' for b in d['Bindings']}
    for layer in ('textures', 'colour', 'alpha_textures'):
        d = load(layer)
        if not d:
            continue
        files_ok(layer, d, 'File', 'Sha256')
        if layer == 'colour':
            check('colour: every binding EffectiveBlendMode 0 and not translucent', all(b['EffectiveBlendMode'] == 0 and not b['IsTranslucent'] for b in d['Bindings']))
        if layer == 'alpha_textures':
            bad = [b['Material'] for b in d['Bindings'] if b['EffectiveBlendMode'] not in (1, 2) or
                   (any(x['GlbAlphaMode'] == 'OPAQUE' for x in b['Provenance']) and roles.get(b['Material']) != (b['EffectiveBlendMode'] == 2))]
            check('alpha_textures: mode 1/2, and an OPAQUE glTF entry has its alpha role', not bad, bad[:5])
    # Alpha roles the scene itself carries (a mapkit scene encodes MASK/BLEND; the alpha layer only covers glTF OPAQUE entries).
    scene = Scene(ev['scene']['file'])
    if check('scene: the GLB is the evidence scene', scene.sha256 == scene_sha):
        from mk_assemble import BLEND_NUM, Materials
        native_materials = Materials(Sources(out, f'map-{map_identity(map_path)[0].lower()}-').index)
        blend_numbers = {name: number for number, name in BLEND_NUM.items()}
        roles, bad_mask, bad_blend, opaque_alpha = {}, [], [], []
        for m in scene.materials:
            r = ev['materials'].get(m['name']) or {}
            if not r.get('mi'):
                continue
            # CUE's parameter summary can report Opaque for an MI whose cooked parent is Masked.
            # The assembler resolves the cooked override/parent chain; validate that same native state here.
            package = m.get('package')
            logical = package[:-7] if package and package.endswith('.uasset') else None
            if not logical:
                exported = r['mi'].replace('\\', '/')
                logical = exported.rsplit('/export/', 1)[-1][:-5] if '/export/' in exported else None
            native = native_materials.chain_state(logical) if logical else {}
            blend = blend_numbers.get(native.get('blend'), r.get('blend'))
            key = f'{m["alpha_mode"]} / effective BlendMode {blend}'
            roles[key] = roles.get(key, 0) + 1
            if m['alpha_mode'] == 'MASK':
                clip = native.get('clip')
                if clip is None:
                    clip = overrides(read_json(TASK5 / r['mi']).get('Parameters') or {}).get('OpacityMaskClipValue')
                cut = m['cutoff'] if m['cutoff'] is not None else 0.5
                if blend != 1 or clip is None or abs(cut - clip) > 1e-6:
                    bad_mask.append(dict(material=m['name'], cutoff=cut, clip=clip, blend=blend))
            elif m['alpha_mode'] == 'BLEND' and blend not in (1, 2, 5):
                bad_blend.append(dict(material=m['name'], blend=blend))
            elif m['alpha_mode'] == 'OPAQUE' and blend in (1, 2):
                opaque_alpha.append(m['name'])
        check('scene: every glTF MASK has MI BlendMode 1 and alphaCutoff = OpacityMaskClipValue', not bad_mask, dict(roles=roles, refused=bad_mask[:5]))
        check('scene: every glTF BLEND has MI BlendMode 1, 2 or 5 (alpha composite)', not bad_blend, bad_blend[:5])
        bound = set(ev['rule_sets']['alpha'])
        unexplained = [n for n in opaque_alpha if n not in bound and not isinstance((ev['materials'][n]['decisions'] or {}).get('alpha'), list)]
        check('scene: every glTF OPAQUE entry whose MI is Masked/Translucent is in the alpha layer or refused with a reason', not unexplained,
              dict(opaque_with_alpha_mi=len(opaque_alpha), in_alpha_layer=sum(1 for n in opaque_alpha if n in bound), unexplained=unexplained[:5]))
    em = target / 'source-emissive' / 'emissive.json'
    if em.exists():
        raw = em.read_bytes()
        em_sha = hashlib.sha256(raw).hexdigest()
        sha_cache[str(em)] = em_sha
        doc = json.loads(raw.decode('utf-8-sig'))
        check('emissive: hash equals the evidence', em_sha == ev['products']['emissive']['sha256'])
        mask_paths = [target / 'source-emissive' / v['Mask'] for v in doc['Materials'].values() if v['Mode'] == 1 and safe('source-emissive', v['Mask'])]
        _sha256_many(mask_paths, sha_cache)
        bad = []
        for n, v in doc['Materials'].items():
            mult = v['Mult']
            if v['Mode'] not in (1, 2, 3) or len(mult) != 3 or any(not (0 <= x <= 100) for x in mult):
                bad.append(n)
            if v['Mode'] == 1 and (not safe('source-emissive', v['Mask']) or sha_cache.get(str(target / 'source-emissive' / v['Mask'])) != v['MaskSha256']):
                bad.append(n + ' mask')
        check('emissive: modes 1..3, Mult 0..100, masks hash-pinned (GpuPathTracer.LoadEmissive)', not bad, bad[:5])
    elif 'emissive' in ev['products']:
        check('emissive: manifest exists', False)
    passed = all(c['passed'] for c in checks)
    doc = dict(schema='mapkit-materials-verification/1', map=map_path, scene_sha256=scene_sha, passed=sum(c['passed'] for c in checks), total=len(checks), checks=checks)
    write_json(target / 'verification.json', doc, overwrite=True)
    log(f'{tag}-verify: {doc["passed"]}/{doc["total"]}')
    for c in checks:
        if not c['passed']:
            log('  FAILED', c['check'], c['detail'])
    if passed:
        layers, copy, files = {}, {}, {}
        folder_files = []
        for layer, p in ev['products'].items():
            spec = dict(file=p['file'], sha256=p['sha256'])
            if layer != 'emissive':
                spec['count'] = p['count']
            layers[layer] = spec
            folder = p['file'].split('/')[0]
            copy[folder + '/'] = str(target / folder)
            for f in sorted((target / folder).iterdir()):
                folder_files.append((folder, f))
        _sha256_many([f for _, f in folder_files], sha_cache)
        for folder, f in folder_files:
            files[f'{folder}/{f.name}'] = dict(bytes=f.stat().st_size, sha256=sha_cache[str(f)])
        write_json(handoff, dict(schema='mapkit-material-layers/1', map=map_path, scene_sha256=scene_sha, copy_into_pack=copy, layers=layers,
                   files_total=dict(count=len(files), bytes=sum(f['bytes'] for f in files.values())), files=files,
                   note='Hard-link (or copy) each folder into the map pack under the same name and merge `layers` into the pack manifest (mvm-map-pack-1). '
                        'Every manifest names this scene (SceneSha256): wrap the pack on that scene. Layers are disjoint (textures < colour < alpha_textures).'), overwrite=True)
        log('material layers ->', handoff)
    return doc


# ----------------------------------------------------------------------------------------------------------------- compare
def compare_sets(ref, mine, keys, why_missing=None, why_extra=None):
    """ref/mine: {material: dict}. Returns counts, per-key equality on the common names, and the names on one side only."""
    common = sorted(set(ref) & set(mine))
    differing = []
    for n in common:
        d = {k: [ref[n].get(k), mine[n].get(k)] for k in keys if ref[n].get(k) != mine[n].get(k)}
        if d:
            differing.append(dict(material=n, differences=d))
    return dict(reference=len(ref), mine=len(mine), common=len(common), equal=len(common) - len(differing), differing=differing,
                only_reference={n: (why_missing(n) if why_missing else None) for n in sorted(set(ref) - set(mine))},
                only_mine={n: (why_extra(n) if why_extra else None) for n in sorted(set(mine) - set(ref))})


def materials_compare(out, map_path, app, tag='materials-compare'):
    """Validation map: compares each rule set of the materials stage (run on the app's own scene) with the app's built-in
    source-* manifests. Old audits of the Pearl passes, when present, explain names on one side only."""
    out, app = Path(out), Path(app)
    target = out / tag
    ev = read_json(target / 'materials-evidence.json')
    mats = ev['materials']
    decision = lambda layer: (lambda n: (mats.get(n) or {}).get('decisions', {}).get(layer) if n in mats else 'not a scene material')
    old = {}
    for name, rel_path in (('normal_audit', 'material-normal-expansion-20261016/normal-candidate-audit.json'), ('mra_audit', 'mra-pass-20261016/mra-candidate-audit.json')):
        p = TASK5 / rel_path
        if p.exists():
            old[name] = {r['name']: r for r in read_json(p)['rows']}
    def old_reason(n):
        r = (old.get('normal_audit') or {}).get(n)
        m = (old.get('mra_audit') or {}).get(n)
        if r and r.get('status') == 'conflicting_mi_exports':
            return 'old audit: conflicting MI exports (excluded then)'
        if m and m.get('png_status'):
            return f'old audit: MRA PNG {m["png_status"]}'
        if r is None:
            return 'old audit: no MI export found then'
        return None
    ref = lambda folder, manifest: {b['Material']: b for b in read_json(app / folder / manifest)['Bindings']}
    mine_manifest = lambda layer: {b['Material']: b for b in read_json(target / LAYER_FOLDERS[layer] / MANIFESTS[layer])['Bindings']} if (target / LAYER_FOLDERS[layer] / MANIFESTS[layer]).exists() else {}
    rows = {}
    m = mine_manifest('mra')
    rows['mra'] = compare_sets(ref('source-mra', 'source-mra-bindings.json'), m, ('MaterialSha256', 'Mra', 'MraFile', 'MraSha256'), decision('mra'), lambda n: old_reason(n))
    rows['mra']['manifest_byte_identical'] = sha256(app / 'source-mra' / 'source-mra-bindings.json') == sha256(target / 'source-mra' / 'source-mra-bindings.json') if m else False
    m = mine_manifest('normals')
    rows['normals'] = compare_sets(ref('source-normals', 'source-normal-bindings.json'), m, ('MaterialSha256', 'Normal', 'NormalFile', 'NormalSha256'), decision('normals'), lambda n: old_reason(n))
    if old.get('normal_audit'):
        old_eligible = {n for n, r in old['normal_audit'].items() if r.get('status') == 'eligible'}
        rows['normals']['old_audit_eligible'] = len(old_eligible)
        rows['normals']['old_eligible_not_bound_here'] = {n: decision('normals')(n) for n in sorted(old_eligible - set(m))}
        rows['normals']['bound_here_not_old_eligible'] = {n: old_reason(n) for n in sorted(set(m) - old_eligible)}
    alpha_ref = ref('source-alpha', 'source-alpha-bindings.json') | ref('source-alpha', 'source-alpha-additional-bindings.json')
    rows['alpha'] = compare_sets(alpha_ref, mine_manifest('alpha'), ('Mode', 'Clip', 'MaterialSha256'), decision('alpha'), lambda n: old_reason(n))
    rule = lambda layer: {n: dict(Sha256=mats[n]['base'][0]['source_sha256'] if mats[n]['base'] else None,
                                  MeanRgbDiff=(mats[n]['base'][0]['match'] or {}).get('MeanRgbDiff') if mats[n]['base'] else None) for n in ev['rule_sets'][layer]}
    tref = ref('source-textures', 'source-texture-bindings.json')
    rows['textures'] = compare_sets({n: dict(Sha256=b['Sha256'], MeanRgbDiff=b['MeanRgbDiff']) for n, b in tref.items()}, rule('textures'), ('Sha256', 'MeanRgbDiff'),
                                    decision('textures'), lambda n: f'old texture match: {(mats.get(n) or {}).get("base", [{}])[0].get("match", {}).get("MeanRgbDiff")} here; ' + str(old_reason(n)))
    cref = ref('source-colour', 'source-colour-bindings.json')
    rows['colour_rule_without_data_alpha_condition'] = compare_sets({n: dict(Sha256=b['Sha256']) for n, b in cref.items()}, rule('colour_any_alpha'), ('Sha256',), decision('colour'), lambda n: old_reason(n))
    affected = {n: dict(Sha256=b['Sha256']) for n, b in cref.items() if any(x.get('RgbPixelsAffected') for x in b.get('Provenance') or [])}
    rows['colour_vs_pearl_affected'] = compare_sets(affected, rule('colour'), ('Sha256',), decision('colour'), lambda n: old_reason(n))
    rows['alpha_textures'] = compare_sets({n: dict(Sha256=b['Sha256']) for n, b in ref('source-alpha-textures', 'source-alpha-texture-bindings.json').items()}, rule('alpha_textures'), ('Sha256',),
                                          decision('alpha_textures'), lambda n: old_reason(n))
    em_ref = read_json(app / 'source-emissive' / 'emissive.json')['Materials']
    em_mine_path = target / 'source-emissive' / 'emissive.json'
    em_mine = read_json(em_mine_path)['Materials'] if em_mine_path.exists() else {}
    approx = lambda a, b: all(abs(x - y) <= 1e-6 * max(1, abs(x)) for x, y in zip(a, b)) and len(a) == len(b)
    em_rows = compare_sets({n: dict(Mode=v['Mode'], SourceTexture=v.get('SourceTexture')) for n, v in em_ref.items()},
                           {n: dict(Mode=v['Mode'], SourceTexture=v.get('SourceTexture')) for n, v in em_mine.items()}, ('Mode', 'SourceTexture'), lambda n: 'no emissive rule matched here' if n in mats else 'not resolved here')
    em_rows['mult_equal'] = sum(1 for n in em_ref if n in em_mine and approx(em_ref[n]['Mult'], em_mine[n]['Mult']))
    gray = [dict(key=n, a=str(target / 'source-emissive' / em_mine[n]['Mask']), b=str(app / 'source-emissive' / v['Mask'])) for n, v in em_ref.items() if v['Mode'] == 1 and n in em_mine and em_mine[n].get('Mask')]
    if gray:
        res = textool('gray', gray, out / f'{tag}-work', 'emissive-mask-compare')
        em_rows['masks_compared'] = len(res)
        em_rows['masks_pixel_identical'] = sum(1 for r in res.values() if r.get('Equal'))
        em_rows['masks_differing'] = {k: dict(DifferentPixels=r.get('DifferentPixels'), MaxDiff=r.get('MaxDiff')) for k, r in res.items() if not r.get('Equal')}
    rows['emissive'] = em_rows
    summary = {k: dict(reference=v['reference'], mine=v['mine'], common=v['common'], equal=v['equal'], only_reference=len(v['only_reference']), only_mine=len(v['only_mine']))
               for k, v in rows.items()}
    summary['emissive'].update(mult_equal=em_rows['mult_equal'], masks_pixel_identical=em_rows.get('masks_pixel_identical'), masks_compared=em_rows.get('masks_compared'))
    doc = dict(schema='mapkit-materials-compare/1', map=map_path, app=str(app), scene_sha256=ev['scene']['sha256'], summary=summary, rows=rows)
    write_json(out / tag / 'materials-compare.json', doc, overwrite=True)
    log('materials-compare:', json.dumps(summary, indent=1))
    return doc


# ------------------------------------------------------------------------------------------------------------- mra pairing
BLEND_LAYERS = 'ABCD'


def mra_layer_pairing(textures, inherited=None):
    """The layer-pairing rule for blend MIs (the same rule as replaykit make_map_pack --pair-blend-mra). The cooked top-level
    PM_Diffuse and PM_SpecularMasks/MRA of a vertex-blend MI can name different layers; the app pairs the bound MRA with the
    embedded base colour (PM_Diffuse), so the MRA should be the PM_Diffuse layer's.
    Returns (kind, layer, wanted MRA ref): single-layer (no Diffuse/MRA A..D), paired (top MRA is the PM_Diffuse layer's),
    mixed (top MRA is another layer's: pair it), ambiguous (several layers carry PM_Diffuse), no-diffuse-layer (none does),
    top-not-a-layer (the top MRA belongs to no layer). With inherited (name -> ref through the MI's parent chain), a
    no-diffuse-layer MI whose single PM_Diffuse layer X leaves "MRA X" to its parent becomes paired-inherited or
    mixed-inherited (evidence only: the make_map_pack rule does not resolve parents)."""
    t = textures or {}
    top, diffuse = t.get('MRA') or t.get('PM_SpecularMasks'), t.get('PM_Diffuse')
    if not any(t.get(f'Diffuse {x}') is not None or t.get(f'MRA {x}') is not None for x in BLEND_LAYERS):
        return 'single-layer', None, None
    layer = [x for x in BLEND_LAYERS if t.get(f'Diffuse {x}') is not None and t.get(f'Diffuse {x}') == diffuse and t.get(f'MRA {x}') is not None]
    if not layer and inherited:
        bare = [x for x in BLEND_LAYERS if t.get(f'Diffuse {x}') is not None and t.get(f'Diffuse {x}') == diffuse]
        if len(bare) == 1 and t.get(f'MRA {bare[0]}') is None:
            want = inherited(f'MRA {bare[0]}')
            want = f'{want.split(".")[0]}.{want.split(".")[0].rsplit("/", 1)[-1]}' if want else None
            if want and want.split('.')[0] == (top or '').split('.')[0]:
                return 'paired-inherited', bare[0], want
            if want and any(t.get(f'MRA {y}') == top for y in BLEND_LAYERS):
                return 'mixed-inherited', bare[0], want
    if len(layer) != 1:
        return ('ambiguous' if layer else 'no-diffuse-layer'), None, None
    x = layer[0]
    if top == t[f'MRA {x}']:
        return 'paired', x, top
    if not any(t.get(f'MRA {y}') == top for y in BLEND_LAYERS):
        return 'top-not-a-layer', x, None
    return 'mixed', x, t[f'MRA {x}']


def mra_pairing(out, map_path, tag='materials', app=None, pack=None, prefix=None):
    """Read-only audit of an mra layer (and optionally the app's built-in one) with mra_layer_pairing. Writes
    <out>/<tag>/mra-pairing.json and never changes a layer. With pack (a map-pack folder), the pack's
    derived_layers.mra.changes must equal the mixed bindings found here (material, from, to, file hash)."""
    out = Path(out)
    code, _ = map_identity(map_path)
    src = Sources(out, prefix or f'map-{code.lower()}-')
    stem_by_sha = {}
    for stem, e in src.index['json'].items():
        stem_by_sha.setdefault(e['sha256'], stem)

    def audit(manifest):
        manifest = Path(manifest)
        doc = read_json(manifest)
        rows, counts = [], {}
        for b in doc['Bindings']:
            mi = manifest.parent / b['MaterialFile']
            raw = mi.read_bytes()
            if hashlib.sha256(raw).hexdigest() != b['MaterialSha256']:
                raise SystemExit(f'{mi} does not match its pinned hash')
            stem, chain = stem_by_sha.get(b['MaterialSha256']), {}

            def inherited(name):
                ref, source, files = src.inherited_texture(stem, name)
                chain.update(source=source, chain=files)
                return ref
            kind, layer, want = mra_layer_pairing(json.loads(raw.decode('utf-8-sig')).get('Textures'), inherited if stem else None)
            counts[kind] = counts.get(kind, 0) + 1
            if kind == 'single-layer':
                continue
            row = dict(material=b['Material'], kind=kind, layer=layer, bound=b['Mra'])
            if kind in ('mixed', 'mixed-inherited', 'paired-inherited'):
                png = src.png(want)
                row.update(want=want, want_file=Path(game_ref_to_logical(want)).name + '.png', want_exported=png is not None,
                           want_sha256=png['sha256'] if png else None)
            if kind.endswith('-inherited'):
                row.update(inherited_from=chain.get('source'), chain=chain.get('chain'))
            rows.append(row)
        return dict(manifest=str(manifest), manifest_sha256=sha256(manifest), bindings=len(doc['Bindings']), counts=counts,
                    mixed=sum(1 for r in rows if r['kind'] == 'mixed'), mixed_inherited=sum(1 for r in rows if r['kind'] == 'mixed-inherited'),
                    unresolved_mi_stem=sum(1 for b in doc['Bindings'] if b['MaterialSha256'] not in stem_by_sha), rows=rows)

    target = out / tag
    result = dict(schema='mapkit-mra-pairing/1', map=map_path, rule=' '.join(mra_layer_pairing.__doc__.split()),
                  layer=audit(target / LAYER_FOLDERS['mra'] / MANIFESTS['mra']))
    if app:
        result['app_builtin'] = audit(Path(app) / 'source-mra' / 'source-mra-bindings.json')
        result['app_builtin']['note'] = 'reported only: the built-in (Pearl) layer stays byte-identical'
    if pack:
        pm = read_json(Path(pack) / 'map-manifest.json')
        derived = (pm.get('derived_layers') or {}).get('mra') or {}
        theirs = sorted((c['material'], c['from'], c['to'], c.get('sha256')) for c in derived.get('changes') or [])
        mine = sorted((r['material'], r['bound'], r['want'], r['want_sha256']) for r in result['layer']['rows'] if r['kind'] == 'mixed')
        result['pack_cross_check'] = dict(pack=str(pack), pack_manifest_sha256=sha256(Path(pack) / 'map-manifest.json'),
                                          pack_mra_from_sha256=(derived.get('from') or {}).get('sha256'), layer_sha256=result['layer']['manifest_sha256'],
                                          same_source_layer=(derived.get('from') or {}).get('sha256') == result['layer']['manifest_sha256'],
                                          pack_changes=len(theirs), mixed_here=len(mine), equal=theirs == mine,
                                          only_pack=[list(x) for x in theirs if x not in mine], only_here=[list(x) for x in mine if x not in theirs])
    write_json(target / 'mra-pairing.json', result, overwrite=True)
    log('mra-pairing:', json.dumps(dict(layer=result['layer']['counts'], app=(result.get('app_builtin') or {}).get('counts'),
                                        pack={k: v for k, v in (result.get('pack_cross_check') or {}).items() if k in ('pack_changes', 'mixed_here', 'equal', 'same_source_layer')})))
    return result
