"""mapkit backdrop: the map elements the world scene leaves out on purpose because the Studio renderer cannot draw them yet,
inventoried with their native materials so the renderer change they need is stated from evidence (stdlib only).

Stage:
    backdrop   plan placements -> one small AgentAssetExport job (material parameter JSON + textures, LOD0 geometry) under
               run-locked.ps1 -> <out>/backdrop/export/<job>/, then <out>/backdrop/backdrop-evidence.json: every element, its
               placements (census transforms and component flags), mesh size, material chain, blend/shading and parameter
               names, distance from the world scene, and the renderer requirements derived from them.

Selection (map-agnostic, recorded in the evidence):
  * sky      every placement the plan classes 'sky' (mk_plan SKY_NAME: an authored sky dome/box/sphere mesh); the geometry
             stage already builds it as <code>-sky.glb.
  * vista    every static-mesh placement of a level the plan classes 'vfx' whose mesh lives under a VFX .../Vista/ folder (the
             art team's background effect meshes, e.g. Corrode's Supercell storm). Other VFX-level meshes (steam, sparks,
             cauldron overlays, wind streaks) are local gameplay-space effects, not backdrop, and stay out.
  Pearl has neither (no sky-class placement, no VFX vista mesh): its sky is the SkyLight cubemap only.

Requirements are derived per material from the exported parameters only (BlendMode, shading model, base-material flags,
parameter names); names that suggest animation or depth effects (Pan/Speed/Time, Depth Fade, Erode, Distort) are labelled
"inferred from parameter names" - the material graphs themselves are not translated here."""
import hashlib
import json
import math
import re
import time
from pathlib import Path

from mk_common import AGENT_EXPORT, Stopped, game_ref_to_logical, is_game_refusal, log, map_identity, material_item, non_retryable_refusal, object_name, read_json, run_native, sha256, \
    valorant_named_processes, valorant_running, write_json

VISTA_MESH = re.compile(r'(?i)/VFX/(.*/)?Vista/')
# The Studio's world pass far plane (GpuWorldRenderer: GL.Uniform1(farLoc,50000f), app units = UE cm) when this stage was written.
APP_FAR_CM = 50000.0
BLEND = {0: 'Opaque', 1: 'Masked', 2: 'Translucent', 3: 'Additive', 4: 'Modulate', 5: 'AlphaComposite', 6: 'AlphaHoldout'}
# RefractionDepthBias is an engine scalar every material carries; it says nothing about the graph.
IGNORED_PARAMETERS = {'RefractionDepthBias'}
HINTS = (('time-animated UVs or motion', re.compile(r'(?i)pan|speed|scroll|time|rotat|flow')), ('soft depth fade against the scene', re.compile(r'(?i)depth ?fade')),
         ('erosion / dissolve', re.compile(r'(?i)erode|erosion|dissolve|threshold')), ('distortion / refraction', re.compile(r'(?i)distort|refract')),
         ('fresnel / view-angle term', re.compile(r'(?i)fresnel')), ('camera-distance fade', re.compile(r'(?i)camera ?fade|distance ?fade|near ?fade|far ?fade')))


def select(out, map_path):
    plan = read_json(out / 'plan' / 'placements.json')
    rows = []
    for p in plan:
        kind = 'sky' if p['cls'] == 'sky' else 'vista' if p.get('level_cls') == 'vfx' and p.get('mesh') and VISTA_MESH.search(p['mesh']) else None
        if kind:
            rows.append(dict(p, kind=kind))
    return rows


def run_job(out, code, items, stage='backdrop', purpose=None):
    """One AgentAssetExport job for the items not exported yet; resumable (a finished folder is reused)."""
    target = out / stage
    text = json.dumps(items, sort_keys=True)
    name = f'map-{code.lower()}-{stage}-000-{hashlib.sha256(text.encode()).hexdigest()[:8]}'
    folder = target / 'export' / name
    if (folder / 'provenance.json').exists():
        return folder
    job = dict(schema='agent-asset-export-job/1', name=name, labels=dict(map=code, tool='mapkit', kind=stage),
               purpose=purpose or f'mapkit backdrop inventory for {code}: sky-dome and VFX vista meshes (LOD0 geometry) and their materials (parameter JSON and '
                       'textures), to state the renderer change they need. Private, offline, read-only.', items=items)
    job_path = target / 'jobs' / f'{name}.json'
    if not job_path.exists():
        write_json(job_path, job)
    if folder.exists():
        n = 1
        while (folder.parent / f'{name}.incomplete-{n}').exists():
            n += 1
        folder.rename(folder.parent / f'{name}.incomplete-{n}')
    folder.parent.mkdir(parents=True, exist_ok=True)
    fatal_refusal, code_, lines = None, None, []
    for attempt in range(7):
        code_, lines = run_native(AGENT_EXPORT, [job_path, folder, folder.parent.resolve()], 30)
        (target / f'export-run-{attempt + 1}.log').write_text('\n'.join(lines), encoding='utf-8')
        fatal_refusal = non_retryable_refusal(code_, lines)
        if fatal_refusal is not None:
            break
        if not is_game_refusal(code_, lines) or valorant_running():
            break
        if folder.exists() and not any(folder.iterdir()):
            folder.rmdir()
        waited = 0
        while valorant_named_processes() and not valorant_running() and waited < 1800:
            time.sleep(30)
            waited += 30
        log(f'{stage} export refused by a non-game VALORANT* process; waited {waited} s, retrying')
    if fatal_refusal is not None:
        raise SystemExit(f'{stage} export failed (exit {code_}): {fatal_refusal}; see {target}')
    if is_game_refusal(code_, lines) and valorant_running():
        raise Stopped('VALORANT is running. Close the game first.')
    if not (folder / 'provenance.json').exists():
        raise SystemExit(f'{stage} export failed (exit {code_}); see {target}')
    return folder


def index_folder(folder, index):
    prov = read_json(folder / 'provenance.json')
    for item in prov.get('Items', []):
        if item.get('Passed'):
            index['passed'].add(item['Path'])
        else:
            index['failed'].setdefault(item['Path'], item.get('Error'))
    for row in prov.get('Outputs', []):
        rel = row['Path']
        if rel.startswith('materials/') and rel.endswith('.properties.json'):
            index['props'].setdefault(rel[len('materials/'):-len('.properties.json')].lower(), dict(path=str(folder / rel), sha256=row['Sha256']))
        elif rel.startswith('export/'):
            stem, _, ext = rel[len('export/'):].rpartition('.')
            if ext in ('glb', 'json', 'png'):
                index[ext].setdefault(stem.lower(), dict(path=str(folder / rel), sha256=row['Sha256'], bytes=row['Bytes']))


def glb_stats(path):
    data = Path(path).read_bytes()
    n = int.from_bytes(data[12:16], 'little')
    doc = json.loads(data[20:20 + n])
    tris = 0
    for m in doc.get('meshes') or []:
        for pr in m['primitives']:
            acc = doc['accessors'][pr['indices']] if 'indices' in pr else doc['accessors'][pr['attributes']['POSITION']]
            tris += acc['count'] // 3
    attrs = sorted({a for m in doc.get('meshes') or [] for pr in m['primitives'] for a in pr['attributes']})
    return dict(triangles=tris, attributes=attrs, bytes=len(data))


def material_record(logical_stem, index):
    """MI JSON + parent chain (properties files) -> blend, shading, base-material flags, parameter names."""
    stem = logical_stem.lower()
    mi = index['json'].get(stem)
    rec = dict(material=object_name(logical_stem + '.uasset'), package=logical_stem, exported=bool(mi), chain=[])
    if not mi:
        rec['error'] = index['failed'].get(logical_stem + '.uasset') or 'not exported'
        return rec
    doc = read_json(mi['path'])
    prm = doc.get('Parameters') or {}
    rec.update(mi_json=mi['path'], mi_sha256=mi['sha256'], textures=doc.get('Textures') or {}, blend_mode=prm.get('BlendMode'),
               blend=BLEND.get(prm.get('BlendMode'), prm.get('BlendMode')), is_translucent=prm.get('IsTranslucent'),
               shading_override=((prm.get('Properties') or {}).get('BasePropertyOverrides') or {}).get('ShadingModel'),
               overrides=((prm.get('Properties') or {}).get('BasePropertyOverrides') or {}),
               scalars=prm.get('Scalars') or {}, colors={k: [v.get('R'), v.get('G'), v.get('B'), v.get('A')] for k, v in (prm.get('Colors') or {}).items()},
               switches=prm.get('Switches') or {})
    cur, base, names = stem, None, set(rec['scalars']) | set(rec['colors']) | set(rec['switches']) | set(rec['textures'])
    for _ in range(12):
        e = index['props'].get(cur)
        if not e:
            rec['chain'].append(dict(package=cur, missing=True))
            break
        p = read_json(e['path'])
        rec['chain'].append(dict(name=p.get('Name'), type=p.get('Type'), properties=e['path'], sha256=e['sha256']))
        if p.get('Type') == 'Material':
            base = p
            break
        parent = ((p.get('Properties') or {}).get('Parent') or {}).get('ObjectPath')
        if not parent:
            break
        cur = game_ref_to_logical(parent).lower()
    if base:
        bp = base.get('Properties') or {}
        rec['base'] = dict(name=base.get('Name'), blend=bp.get('BlendMode', 'EBlendMode::BLEND_Opaque (default)'), shading=bp.get('ShadingModel', 'EMaterialShadingModel::MSM_DefaultLit (default)'),
                           two_sided=bp.get('TwoSided', False), translucency_lighting=bp.get('TranslucencyLightingMode'), vertex_fog=bp.get('bVertexFog'),
                           disable_depth_test=bp.get('bDisableDepthTest', False), domain=bp.get('MaterialDomain', 'EMaterialDomain::MD_Surface (default)'),
                           sort_priority_offset=bp.get('SortPriorityOffset'), used_with=sorted(k for k, v in bp.items() if k.startswith('bUsedWith') and v is True))
        ced = base.get('CachedExpressionData') or {}
        for k, v in ced.items():
            if k.startswith('RuntimeEntries') and isinstance(v, dict):
                names |= {x.get('Name') for x in v.get('ParameterInfoSet') or [] if x.get('Name')}
    rec['parameter_names'] = sorted(n for n in names if n and n not in IGNORED_PARAMETERS)
    shading = rec['shading_override'] or (rec.get('base') or {}).get('shading') or ''
    rec['unlit'] = 'Unlit' in shading
    rec['hints'] = {label: sorted(n for n in rec['parameter_names'] if rx.search(n)) for label, rx in HINTS if any(rx.search(n) for n in rec['parameter_names'])}
    return rec


def requirements(el, mats, far_cm):
    req = []
    if el['max_distance_from_origin_cm'] > far_cm:
        req.append(f'draw range: placements reach {el["max_distance_from_origin_cm"]:,.0f} cm from the origin, beyond the world pass far plane '
                   f'({far_cm:,.0f} cm, near 1 cm): a background pass with its own depth range (or a camera-relative / reversed-Z projection), drawn before the world')
    exported = [m for m in mats if m.get('exported')]
    trans = [m for m in exported if m.get('blend') in ('Translucent', 'Additive', 'Modulate', 'AlphaComposite')]
    if trans:
        modes = sorted({(m.get('base') or {}).get('blend') or str(m.get('blend')) for m in trans})
        req.append(f'sorted translucency for {len(trans)} of {len(exported)} materials ({", ".join(modes)}), ordered by the placement TranslucencySortPriority '
                   f'{el["sort_priorities"]}; the app blends only glTF BLEND world materials, sorted by distance')
    if exported and all(m.get('unlit') for m in exported):
        req.append('unlit shading for every material: emissive colour from material parameters, no sun, sky light, lightmap or shadow')
    elif any(m.get('unlit') for m in exported):
        req.append('unlit shading for some materials')
    if not el['cast_shadow_any']:
        req.append('casts no shadow (CastShadow false on every placement): exclude from the sun shadow map and the tracer shadow rays')
    elif not all(p['cast_shadow'] for p in el['placements']):
        req.append(f'{sum(1 for p in el["placements"] if not p["cast_shadow"])} of {len(el["placements"])} placements cast no shadow')
    hints = sorted({h for m in exported for h in (m.get('hints') or {})})
    if hints:
        req.append('material graph features (inferred from parameter names; graphs not translated): ' + ', '.join(hints))
    if any(not (m.get('textures') or {}) for m in exported):
        req.append(f'{sum(1 for m in exported if not m.get("textures"))} materials bind no texture parameter on the MI: their look comes from the base graph '
                   '(textures referenced inside it) and colour parameters, so a base-colour GLB cannot represent them')
    return req


def backdrop(out, map_path):
    out = Path(out)
    code, _ = map_identity(map_path)
    target = out / 'backdrop'
    evidence_path = target / 'backdrop-evidence.json'
    if evidence_path.exists():
        log('backdrop exists:', evidence_path)
        return read_json(evidence_path)
    rows = select(out, map_path)
    census = read_json(out / 'census' / 'census.json')
    if census.get('Map') != map_path:
        raise SystemExit('census belongs to another map')
    comps = {(c['Level'], c['Owner'], c['Component']): c for c in census['Components']}
    world_ev = out / 'scene' / f'{code.lower()}-world.evidence.json'
    world_box = read_json(world_ev)['summary']['bounds_ue_cm'] if world_ev.exists() else None
    from mk_export import index_exports
    index = index_exports(out, f'map-{code.lower()}-')
    meshes = sorted({r['mesh'] for r in rows})
    materials = sorted({m for r in rows for m in r['materials'] if m})
    items = [dict(kind='static_mesh', path=m, materials=False, materialProperties=False) for m in meshes if m not in index['passed']] + \
            [material_item(m) for m in materials if m not in index['passed']]
    job_folder = None
    if items:
        job_folder = run_job(out, code, items)
        own = dict(glb={}, json={}, png={}, props={}, passed=set(), failed={})
        index_folder(job_folder, own)
        for k in ('glb', 'json', 'png', 'props'):
            index[k] = own[k] | index[k]  # the geometry/material exports win for anything both hold
        index['passed'] |= own['passed']
        for path, err in own['failed'].items():
            index['failed'].setdefault(path, err)
    mat_records = {m: material_record(m[:-7] if m.endswith('.uasset') else m, index) for m in materials}

    def box_distance(p):
        if not world_box:
            return None
        lo, hi = world_box
        return math.sqrt(sum(max(lo[i] - p[i], 0, p[i] - hi[i]) ** 2 for i in range(3)))
    elements = {}
    for r in rows:
        seg = r['mesh'].split('/Vista/', 1)[-1].split('/', 1)[0]
        key = 'sky' if r['kind'] == 'sky' else 'vista:' + (object_name(r['mesh']) if seg.lower() in ('meshes', 'materials', 'textures') else seg)
        el = elements.setdefault(key, dict(element=key, kind=r['kind'], placements=[], meshes={}, materials=[]))
        c = comps.get((r['level'], r['owner'], r['component'])) or {}
        mesh = census['Meshes'].get(r['mesh']) or {}
        g = index['glb'].get((r['mesh'][:-7]).lower())
        if r['mesh'] not in el['meshes']:
            el['meshes'][r['mesh']] = dict(census_triangles=mesh.get('Triangles'), lods=mesh.get('Lods'), bounds_extent_cm=mesh.get('BoundsExtentUECm'),
                                           glb=g['path'] if g else None, glb_sha256=g['sha256'] if g else None, **(glb_stats(g['path']) if g else {}),
                                           export_error=None if g else index['failed'].get(r['mesh']))
        flags = c.get('Flags') or {}
        el['placements'].append(dict(level=r['level'], owner=r['owner'], component=r['component'], mesh=r['mesh'], materials=r['materials'],
                                     translation_cm=r['translation'], rotation_quat=r['rotation'], scale=r['scale'],
                                     distance_from_origin_cm=round(math.dist(r['translation'], (0, 0, 0)), 1), distance_from_world_box_cm=(round(box_distance(r['translation']), 1) if world_box else None),
                                     translucency_sort_priority=flags.get('TranslucencySortPriority', 0), cast_shadow=flags.get('CastShadow', True),
                                     mobility=flags.get('Mobility'), detail_mode=flags.get('DetailMode'), hidden_in_game=flags.get('bHiddenInGame', False),
                                     reach_cm=round(max(abs(x) for x in (mesh.get('BoundsExtentUECm') or [0])) * max(abs(s) for s in r['scale']), 1)))
        for m in r['materials']:
            if m not in el['materials']:
                el['materials'].append(m)
    for el in elements.values():
        pl = el['placements']
        el['placement_count'] = len(pl)
        el['triangles'] = sum((el['meshes'][p['mesh']]['census_triangles'] or 0) for p in pl)
        el['max_distance_from_origin_cm'] = max(p['distance_from_origin_cm'] + p['reach_cm'] for p in pl)
        el['max_distance_from_world_box_cm'] = max((p['distance_from_world_box_cm'] or 0) for p in pl)
        el['cast_shadow_any'] = any(p['cast_shadow'] for p in pl)
        el['sort_priorities'] = sorted({p['translucency_sort_priority'] for p in pl})
        el['blend_modes'] = sorted({str(mat_records[m].get('blend')) for m in el['materials']})
        el['requirements'] = requirements(el, [mat_records[m] for m in el['materials']], APP_FAR_CM)
    products = {}
    sky_glb = out / 'scene' / f'{code.lower()}-sky.glb'
    if sky_glb.exists():
        products['sky_glb'] = dict(file=str(sky_glb), sha256=sha256(sky_glb), note='geometry stage product (unlit base colour); the app does not draw it yet')
    doc = dict(schema='mapkit-backdrop/1', map=map_path, code=code, rules=__doc__[__doc__.index('Selection'):].strip(), app_far_plane_cm=APP_FAR_CM,
               world_box_ue_cm=world_box, export_job=str(job_folder) if job_folder else None, exported_items=len(items),
               counts=dict(placements=len(rows), elements=len(elements), meshes=len(meshes), materials=len(materials),
                           materials_exported=sum(1 for r in mat_records.values() if r['exported']), meshes_with_geometry=sum(1 for el in elements.values() for m in el['meshes'].values() if m.get('glb'))),
               elements=elements, materials=mat_records, products=products,
               note='Inventory only: nothing here is a map-pack layer. The sky GLB is the geometry stage\'s; vista meshes are exported LOD0 GLBs '
                    '(geometry only) for a future backdrop product. Requirements are derived from parameters, not from translated material graphs.')
    write_json(evidence_path, doc)
    log('backdrop:', json.dumps(doc['counts']))
    for el in elements.values():
        log(f'  {el["element"]}: {el["placement_count"]} placements, {el["triangles"]} triangles, blend {el["blend_modes"]}')
        for q in el['requirements']:
            log('    -', q)
    return doc
