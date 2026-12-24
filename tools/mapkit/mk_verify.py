"""mapkit verify / compare (stdlib only).

verify:  re-reads the assembled world GLB independently of the assembler's bookkeeping and checks it against the census,
         the plan and the app importer's limits (GltfScene.cs: GLB <= 256 MiB, JSON <= 16 MiB, measured per-scene triangle cap,
         <= 64 M decoded base-colour pixels charged per material, positions within +-1e6 cm, no vertex colours, no texture
         transforms, triangles only, self-contained). Also cross-checks the census against an earlier independent census
         (the replay-c3c0d9b3 map-probe numbers for Rook) when given. Writes <out>/scene/verification.json.
compare: validates the pipeline on a map that already has an app scene (Pearl): every reference node carrying
         mvmSource* extras is matched to this census/plan by (map, owner, component, instance); transforms, section
         triangle counts and per-section material names are compared, and coverage differences are listed by class.
         When a sample scene was assembled (sample stage), its world-space vertices are compared with the reference."""
import hashlib
import json
import math
import struct
import sys
from collections import Counter, defaultdict
from pathlib import Path

from mk_common import SCENECHECK, log, map_identity, material_item, object_name, plain_path, read_json, sha256, short_level, write_json
from mk_glb import Glb, apply, det3, gltf_node_to_ue, png_info, ue_to_gltf_node
from mk_assemble import (APP_GLB_BYTES, APP_JSON_BYTES, APP_PIXELS, app_pixels, baked_affine_values, mesh_origin,
                         mesh_placement_matrix, placement_matrix, shear_linear, translation_only)
import mk_far

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from replaykit.make_map_pack import (DEFAULT_SCENE_TRIANGLE_CAP, FAR_VISTA_COORDINATE_LIMIT_CM, MAX_SCENE_TRIANGLE_CAP,
                                    WORLD_COORDINATE_LIMIT_CM, far_vista_authorizations, scene_triangle_cap)

BASIS = ([0, 0, 0], [100, 0, 0], [0, 100, 0], [0, 0, 100])


def basis_diff_cm(ue_a, ue_b):
    return max(max(abs(x - y) for x, y in zip(apply(ue_a, p), apply(ue_b, p))) for p in BASIS)


def check(results, name, ok, detail=None):
    results.append(dict(check=name, passed=bool(ok), detail=detail))
    return ok


def meshes_by_name(doc):
    names = defaultdict(list)
    for index, mesh in enumerate(doc['meshes']):
        names[mesh.get('name')].append(index)
    return names


def baked_mesh_matches(glb, source_mesh, baked_mesh, linear):
    source = glb.doc['meshes'][source_mesh]['primitives']
    baked = glb.doc['meshes'][baked_mesh]['primitives']
    if source_mesh == baked_mesh or len(source) != len(baked):
        return False
    def read(accessor):
        return glb.accessor(accessor)[2]
    for before, after in zip(source, baked):
        expected_position, expected_normal, expected_indices = baked_affine_values(before, linear, read)
        if expected_indices is None:
            expected_indices = read(before['indices'])
        attrs = after['attributes']
        other = {k: v for k, v in attrs.items() if k not in ('POSITION', 'NORMAL')}
        if (before.get('material') != after.get('material') or before.get('mode', 4) != after.get('mode', 4) or
                other != {k: v for k, v in before['attributes'].items() if k not in ('POSITION', 'NORMAL')} or
                expected_position != read(attrs['POSITION']) or expected_indices != read(after['indices']) or
                expected_normal != (read(attrs['NORMAL']) if 'NORMAL' in attrs else None)):
            return False
    return True


def binding_census(census, other_path):
    """MeshBinding comes from a later census run of the same map (MapCensus records it since r2). Accepted only when every
    component of both runs is equal apart from MeshBinding, and levels/meshes/closure are equal apart from timing."""
    other = read_json(other_path)
    strip = lambda rows, drop: [{k: v for k, v in r.items() if k not in drop} for r in rows]
    same = (strip(census['Components'], ('MeshBinding',)) == strip(other['Components'], ('MeshBinding',))
            and strip(census['Levels'], ('Seconds',)) == strip(other['Levels'], ('Seconds',))
            and census['Meshes'] == other['Meshes'] and census['Closure'] == other['Closure'] and census['MapPackage'] == other['MapPackage'])
    if not same:
        raise SystemExit(f'{other_path} differs from the plan census beyond MeshBinding/timing; rerun census and plan instead')
    for a, b in zip(census['Components'], other['Components']):
        a['MeshBinding'] = b.get('MeshBinding')
    return dict(path=str(other_path), sha256=sha256(other_path), equal_apart_from='MeshBinding, per-level Seconds, run timing, archive identity')


def verify(out, map_path, probe_census=None, binding_census_path=None, *, far_vistas=None):
    code, _ = map_identity(map_path)
    out = Path(out)
    scene = out / 'scene'
    glb_path = scene / f'{code.lower()}-world.glb'
    far_vistas = far_vistas or mk_far.recorded(out)
    authorization, authorized_digest = far_vista_authorizations(glb_path, far_vistas) if far_vistas else ([], None)
    results = []
    data = glb_path.read_bytes()
    if authorized_digest is not None and hashlib.sha256(data).hexdigest() != authorized_digest:
        raise ValueError('far-vista scene changed during verification')
    vista_nodes = {row['node'] for row in authorization}
    check(results, 'GLB 2 container, length field equals file size', struct.unpack_from('<III', data, 0) == (0x46546C67, 2, len(data)))
    g = Glb(data)
    doc = g.doc
    check(results, f'GLB <= {APP_GLB_BYTES} bytes', len(data) <= APP_GLB_BYTES, len(data))
    check(results, f'JSON chunk <= {APP_JSON_BYTES} bytes', g.json_bytes <= APP_JSON_BYTES, g.json_bytes)
    check(results, 'self-contained (no uri on buffers/images)', not any('uri' in x for k in ('buffers', 'images') for x in doc.get(k, [])))
    check(results, 'no required extensions other than KHR_materials_unlit', all(e == 'KHR_materials_unlit' for e in doc.get('extensionsRequired', [])))
    check(results, 'no skins, animations or morph targets', not doc.get('skins') and not doc.get('animations') and
          not any(p.get('targets') for m in doc['meshes'] for p in m['primitives']))
    note = doc['asset'].get('extras', {}).get('mvmScopeNote', '')
    check(results, 'scope note present, <= 512 chars, no control characters', 0 < len(note) <= 512 and not any(ord(c) < 32 for c in note), len(note))
    bad_attr, bad_mode, bad_idx, bad_uv, bad_norm = 0, 0, 0, 0, 0
    prim_tris = {}
    for mi, m in enumerate(doc['meshes']):
        for pi, p in enumerate(m['primitives']):
            a = p['attributes']
            if any(k.startswith('COLOR_') or k.startswith('JOINTS_') or k.startswith('WEIGHTS_') for k in a) or 'POSITION' not in a:
                bad_attr += 1
            if p.get('mode', 4) != 4:
                bad_mode += 1
            n = doc['accessors'][a['POSITION']]['count']
            _, _, idx = g.accessor(p['indices'])
            if not idx or max(idx) >= n or len(idx) % 3:
                bad_idx += 1
            mat = doc['materials'][p['material']] if p.get('material') is not None else None
            bc = (mat or {}).get('pbrMetallicRoughness', {}).get('baseColorTexture')
            if bc is not None:
                if 'TEXCOORD_%d' % bc.get('texCoord', 0) not in a or 'extensions' in bc:
                    bad_uv += 1
            if 'NORMAL' in a and pi == 0 and mi % 50 == 0:
                _, _, nr = g.accessor(a['NORMAL'])
                if any(abs(math.sqrt(nr[i] ** 2 + nr[i + 1] ** 2 + nr[i + 2] ** 2) - 1) > 1e-3 for i in range(0, len(nr), 3)):
                    bad_norm += 1
            prim_tris[(mi, pi)] = len(idx) // 3
    check(results, 'no vertex colours/skin attributes; every primitive has POSITION', bad_attr == 0, bad_attr)
    check(results, 'triangle primitives only', bad_mode == 0, bad_mode)
    check(results, 'indices in range and complete triangles', bad_idx == 0, bad_idx)
    check(results, 'textured primitives carry their UV set; no texture transforms', bad_uv == 0, bad_uv)
    check(results, 'sampled normals are unit length', bad_norm == 0, bad_norm)
    # textures: decode budget per material as GltfScene charges it
    pixels = 0
    for m in doc.get('materials', []):
        bc = m.get('pbrMetallicRoughness', {}).get('baseColorTexture')
        if bc is None:
            continue
        img = doc['images'][doc['textures'][bc['index']]['source']]
        v = doc['bufferViews'][img['bufferView']]
        w, h, _, _ = png_info(bytes(g.blob[v['byteOffset']:v['byteOffset'] + min(v['byteLength'], 1 << 16)]))
        pixels += app_pixels(w, h)
    check(results, f'decoded base-colour pixels <= {APP_PIXELS} (charged per material)', pixels <= APP_PIXELS, pixels)
    # nodes vs plan/census
    evidence = read_json(scene / f'{code.lower()}-world.evidence.json')
    placements = {(p['level'], p['owner'], p['component'], p['instance_index']): p for p in read_json(out / 'plan' / 'placements.json')}
    nodes = doc['nodes']
    roots = doc['scenes'][doc.get('scene', 0)]['nodes']
    check(results, 'flat scene: every node is a root mesh leaf with a matrix', len(roots) == len(nodes) and all('mesh' in n and 'matrix' in n and not n.get('children') for n in nodes))
    triangles, leaves, worst, missing, positions, marks = 0, 0, 0.0, 0, 0.0, 0
    vista_positions = 0.0
    base_meshes = meshes_by_name(doc)
    baked_pairs, baked_failures, baked_checks = set(), [], {}
    for i, n in enumerate(nodes):
        prims = doc['meshes'][n['mesh']]['primitives'] if 'mesh' in n else []
        triangles += sum(prim_tris[(n['mesh'], pi)] for pi in range(len(prims)))
        e = n.get('extras') or {}
        key = (e.get('mvmSourceMap'), e.get('mvmSourceOwner'), e.get('mvmSourceComponent'), e.get('mvmInstanceIndex'))
        p = placements.get(key)
        if p is None or not p['include'] or p['variant_id'] != e.get('mvmVariantId'):
            missing += 1
            continue
        if e.get('mvmMark'):  # a wall mark was cut from the surface it names and lies where it was cut (mk_decals)
            marks += 1
            leaves += len(prims)
            continue
        world, _ = placement_matrix(p)
        mesh_world = mesh_placement_matrix(world, mesh_origin(n))
        actual = gltf_node_to_ue(n['matrix'])
        native_node = ue_to_gltf_node(mesh_world)
        linear = shear_linear(native_node)
        if linear is not None:
            # Derive the linear transform from the native plan, then compare the emitted payload with the retained base variant.
            base = base_meshes['mapkit variant ' + p['variant_id']]
            if len(base) != 1:
                baked_failures.append(i)
            else:
                pair = (base[0], n['mesh'])
                key = (*pair, linear)
                if key not in baked_checks:
                    baked_checks[key] = baked_mesh_matches(g, *pair, linear)
                if not baked_checks[key]:
                    baked_failures.append(i)
                baked_pairs.add(pair)
            mesh_world = gltf_node_to_ue(translation_only(native_node))
        worst = max(worst, basis_diff_cm(mesh_world, actual))
        leaves += len(prims)
        maximum = mk_far.corner_reach(doc, prims, n['matrix'])
        if maximum > WORLD_COORDINATE_LIMIT_CM:  # a turned piece's box reaches farther than the piece
            maximum = mk_far.exact_reach(g, prims, n['matrix'])
        if i in vista_nodes:
            vista_positions = max(vista_positions, maximum)
        else:
            positions = max(positions, maximum)
    included = sum(1 for p in placements.values() if p['include'] and p['cls'] == 'art')
    skipped = sum(evidence['summary']['skipped_placements'].values())
    check(results, 'every node maps to an included plan placement with the same variant', missing == 0, missing)
    check(results, 'node count = included placements - skipped (no export/all primitives skipped)', len(nodes) - marks == included - skipped,
          dict(nodes=len(nodes), marks=marks, included=included, skipped=evidence['summary']['skipped_placements']))
    check(results, 'node matrices reproduce the census transforms (<= 0.02 cm on 1 m basis points)', worst <= 0.02, worst)
    check(results, 'placed positions within +-1e6 cm (app bound)', positions <= WORLD_COORDINATE_LIMIT_CM, positions)
    if authorization:
        check(results, 'authorized far-vista bounds within +-1.5e6 cm', vista_positions <= FAR_VISTA_COORDINATE_LIMIT_CM,
              dict(max_cm=vista_positions, nodes=sorted(vista_nodes)))
    check(results, 'leaf count equals the assembler summary', leaves == evidence['summary']['leaves'], leaves)
    cap = scene_triangle_cap(triangles)
    triangle_budget = dict(indexed=triangles, default_cap=DEFAULT_SCENE_TRIANGLE_CAP, scene_cap=cap,
                           hard_cap=MAX_SCENE_TRIANGLE_CAP, fits=cap is not None)
    check(results, f'placed triangles <= {MAX_SCENE_TRIANGLE_CAP:,} (per-scene app limit)', cap is not None, triangle_budget)
    # lightmap sidecar
    lm = read_json(scene / f'{code.lower()}-world.lightmap-uv.json')
    uv_bytes = (scene / lm['Uv']['File']).read_bytes()
    floats = len(uv_bytes) // 4
    ok = lm['SceneSha256'] == sha256(glb_path) and floats == lm['Uv']['Floats'] and sha256(scene / lm['Uv']['File']) == lm['Uv']['Sha256']
    bad = 0
    for mesh, rows in lm['Meshes'].items():
        for prim, off, cnt in rows:
            q = doc['meshes'][int(mesh)]['primitives'][prim]
            if doc['accessors'][q['attributes']['POSITION']]['count'] != cnt or off + 2 * cnt > floats:
                bad += 1
    covered = sum(len(r) for r in lm['Meshes'].values())
    total_prims = sum(len(m['primitives']) for m in doc['meshes'])
    check(results, 'lightmap-UV sidecar bound to this GLB; ranges match primitive vertex counts', ok and bad == 0, dict(bad=bad, covered=covered, primitives=total_prims))
    if baked_pairs or baked_failures:
        uv_matches = all(lm['Meshes'].get(str(source)) == lm['Meshes'].get(str(baked)) for source, baked in baked_pairs)
        check(results, 'baked affine geometry reproduces the native placement', not baked_failures and uv_matches,
              dict(mesh_pairs=sorted(baked_pairs), mismatched_nodes=baked_failures, lightmap_uvs_match=uv_matches))
    # cross-check against an earlier independent census with its own definition: every Art_* / Ground level except Art_VFX
    # that has mesh components (any streaming class), components whose mesh binds through the package store to a package that
    # holds a UStaticMesh (Rook: 8 Art_Crystals components bind MI_RockSalt_02, a material), no other filtering
    if probe_census:
        census = read_json(out / 'census' / 'census.json')
        binding = binding_census(census, binding_census_path) if binding_census_path else None
        art = {l['Package'] for l in census['Levels'] if (short_level(l['Package'], code).startswith('Art_') or short_level(l['Package'], code) == 'Ground')
               and short_level(l['Package'], code) != 'Art_VFX' and l.get('MeshComponents', 0) > 0}
        if not any('MeshBinding' in c for c in census['Components']):
            raise SystemExit('census predates MeshBinding; rerun the census stage (MapCensus records it) before --probe-census')
        comps = [c for c in census['Components'] if c['Level'] in art and c.get('Mesh') and c.get('MeshBinding') == 'package-store'
                 and 'Sections' in census['Meshes'].get(c['Mesh'], {})]
        placed = sum(c['InstanceCount'] if c.get('InstanceCount') is not None else 1 for c in comps)
        meshes = {c['Mesh'] for c in comps}
        variants = {(c['Mesh'], tuple(c.get('Overrides') or [])) for c in comps}
        mine = dict(levels=len(art), mesh_components=len(comps), placements=placed, unique_meshes=len(meshes), variants=len(variants))
        ref = probe_census['art+ground (excl VFX)']
        same = {k: (mine[k], ref.get(k)) for k in mine}
        check(results, 'census matches the earlier map-probe census (art+ground, excl VFX)', all(a == b for a, b in same.values()),
              dict(counts=same, binding_from=binding))
    # the app importer's own rules on the app's glTF library (SceneCheck: SharpGLTF 1.0.6 Strict + GltfScene acceptance rules)
    scenecheck = run_scenecheck(glb_path, scene, *(['--far', ','.join(str(i) for i in sorted(vista_nodes))] if vista_nodes else []))
    if scenecheck is not None:
        sc = scenecheck['report']
        check(results, 'SceneCheck (app importer rules, SharpGLTF Strict): no refusal', not sc.get('Refusals'), sc.get('Refusals'))
        check(results, 'SceneCheck world leaves equal the assembler leaf count (the app leaf pin for this scene)',
              sc.get('WorldLeaves') == evidence['summary']['leaves'], dict(scenecheck=sc.get('WorldLeaves'), assembler=evidence['summary']['leaves']))
    sky_check = None
    for sky_path in sorted(scene.glob(f'{code.lower()}-sky*.glb'), key=lambda path: path.stem):  # the dome, then sky-part-001 ...
        found = run_scenecheck(sky_path, scene, '--sky')
        sky_check = sky_check or found
        if found is not None:
            check(results, f'{sky_path.stem[len(code) + 1:]} GLB: SceneCheck (app importer rules) no refusal', not found['report'].get('Refusals'), found['report'].get('Refusals'))
    summary = dict(schema='mapkit-verification/1', map=map_path, glb=str(glb_path), sha256=sha256(glb_path), bytes=len(data),
                   app_triangle_cap_needed=cap if triangles > DEFAULT_SCENE_TRIANGLE_CAP else None,
                   triangle_budget=triangle_budget, scenecheck=scenecheck, sky_scenecheck=sky_check,
                   engine_shape_placements=evidence['summary'].get('engine_shape_placements'),
                   nodes=len(nodes), leaves=leaves, triangles=triangles, pixels=pixels,
                   passed=sum(r['passed'] for r in results), checks=len(results),
                   failed=[r['check'] for r in results if not r['passed']], results=results)
    if authorization:
        summary['far_vistas'] = authorization
    write_json(scene / 'verification.json', summary, overwrite=True)
    log(f'verify: {summary["passed"]}/{summary["checks"]} checks passed; failed: {summary["failed"]}')
    return summary


def run_scenecheck(glb_path, folder, *options):
    """Runs SceneCheck.exe (built by SceneCheck/build.ps1) on a GLB into a new report file; None when the tool is not built."""
    import subprocess
    exe = SCENECHECK
    if not exe.exists():
        log(f'SceneCheck not built ({exe}); skipping the app-importer check (build it with SceneCheck/build.ps1)')
        return None
    n = 1
    while (folder / f'scenecheck-{glb_path.stem}-r{n}.json').exists():
        n += 1
    report = folder / f'scenecheck-{glb_path.stem}-r{n}.json'
    result = subprocess.run([str(exe), plain_path(glb_path), plain_path(report), *options], capture_output=True, text=True, errors='replace', timeout=3600)
    if not report.exists():
        raise SystemExit('SceneCheck wrote no report: ' + (result.stdout + result.stderr)[-1500:])
    info = exe.parent / 'BUILD-INFO.json'
    return dict(report_path=str(report), exit=result.returncode, tool_dll_sha256=read_json(info).get('BuiltDllSha256') if info.exists() else None,
                report=json.loads(report.read_text(encoding='utf-8-sig')))


def compare(out, map_path, reference):
    """Pearl-style validation: reference GLB nodes with mvmSource* extras vs this census + plan."""
    code, _ = map_identity(map_path)
    out = Path(out)
    ref = Glb.read(reference)
    doc = ref.doc
    census = read_json(out / 'census' / 'census.json')
    meshes = census['Meshes']
    placements = read_json(out / 'plan' / 'placements.json')
    by_key = {(p['level'], p['owner'], p['component'], p['instance_index']): p for p in placements}
    rows, classes, worst, mesh_checks = [], Counter(), 0.0, Counter()
    mat_mismatch, tri_mismatch, matched_keys = [], [], set()
    base_meshes, baked_checks = meshes_by_name(doc), {}
    ref_tris = ref_prims = predicted_leaves = 0
    no_extras = 0
    for i, n in enumerate(doc['nodes']):
        e = n.get('extras') or {}
        if 'mvmSourceMap' not in e:
            no_extras += 1
            continue
        inst = e.get('mvmInstanceIndex', 0)
        key = (e['mvmSourceMap'], e['mvmSourceOwner'], e['mvmSourceComponent'], inst)
        p = by_key.get(key)
        prims = doc['meshes'][n['mesh']]['primitives']
        tris = [ref.doc['accessors'][q['indices']]['count'] // 3 for q in prims]
        ref_tris += sum(tris)
        ref_prims += len(prims)
        if p is None:
            classes['reference node not in census'] += 1
            rows.append(dict(node=i, key=list(key), status='not in census'))
            continue
        matched_keys.add(key)
        classes['matched; plan includes it' if p['include'] else f'matched; plan excludes it ({p["cls"]})'] += 1
        world, _ = placement_matrix(p)
        ref_world = gltf_node_to_ue(n['matrix']) if 'matrix' in n else [[1, 0, 0, 0], [0, 1, 0, 0], [0, 0, 1, 0], [0, 0, 0, 1]]
        native_world = mesh_placement_matrix(world, mesh_origin(n))
        d = basis_diff_cm(native_world, ref_world)
        variant_id = p.get('variant_id')
        if d > 0.05 and isinstance(variant_id, str):
            native_node = ue_to_gltf_node(native_world)
            linear = shear_linear(native_node)
            base = base_meshes['mapkit variant ' + variant_id]
            if linear is not None and len(base) == 1:
                translated_diff = basis_diff_cm(gltf_node_to_ue(translation_only(native_node)), ref_world)
                if translated_diff <= 0.05:
                    bake = (base[0], n['mesh'], linear)
                    if bake not in baked_checks:
                        baked_checks[bake] = baked_mesh_matches(ref, *bake)
                    if baked_checks[bake]:
                        d = translated_diff
        worst = max(worst, d)
        cm = meshes.get(p['mesh'], {})
        sections = cm.get('Sections') or []
        mine_tris = [s['NumTriangles'] for s in sections]
        predicted_leaves += sum(1 for s in sections if s['NumTriangles'] > 0)
        names = [doc['materials'][q['material']]['name'] if q.get('material') is not None else None for q in prims]
        eff = p['materials']
        mine_names = [object_name(eff[s['MaterialIndex']]) if s['MaterialIndex'] < len(eff) and eff[s['MaterialIndex']] else None for s in sections]
        if mine_tris == tris:
            mesh_checks['section triangles equal'] += 1
        else:
            mesh_checks['section triangles differ'] += 1
            if len(tri_mismatch) < 40:
                tri_mismatch.append(dict(key=list(key), mesh=p['mesh'], reference=tris, census=mine_tris))
        same_ci = [((a or '').lower(), (b or '').lower()) for a, b in zip(mine_names, names)]
        if mine_names == names:
            mesh_checks['section materials equal'] += 1
        elif len(mine_names) == len(names) and all(a == b or a.rstrip('0123456789') == b for a, b in same_ci):
            mesh_checks['section materials equal up to package-vs-object name (case / numeric suffix)'] += 1
        else:
            mesh_checks['section materials differ'] += 1
            if len(mat_mismatch) < 60:
                mat_mismatch.append(dict(key=list(key), mesh=p['mesh'], reference=names, plan=mine_names, overrides=p.get('overrides')))
        if d > 0.05:
            rows.append(dict(node=i, key=list(key), status='transform differs', basis_diff_cm=d))
    extra = Counter((short_level(p['level'], code), p['cls']) for k, p in by_key.items() if p['include'] and k not in matched_keys)
    included = sum(1 for p in placements if p['include'])
    plan_tris = 0
    variants = {v['variant_id']: v for v in read_json(out / 'plan' / 'variants.json')}
    for p in placements:
        if p['include']:
            plan_tris += variants[p['variant_id']]['triangles']
    result = dict(schema='mapkit-compare/1', map=map_path, reference=str(reference), reference_sha256=sha256(reference),
                  reference_nodes=len(doc['nodes']), reference_nodes_without_source_extras=no_extras,
                  reference_source_placements=sum(classes.values()), reference_source_triangles=ref_tris,
                  reference_source_primitives=ref_prims, census_predicted_leaves_for_reference_placements=predicted_leaves,
                  plan_included_placements=included, plan_included_triangles=plan_tris,
                  match_classes=dict(classes), max_basis_diff_cm=worst, mesh_checks=dict(mesh_checks),
                  included_but_not_in_reference={f'{a}|{b}': c for (a, b), c in sorted(extra.items())},
                  triangle_mismatches=tri_mismatch, material_mismatches=mat_mismatch, flagged_nodes=rows[:200])
    sample = out / 'scene' / f'{code.lower()}-sample.glb'
    if sample.exists():
        result['sample_geometry'] = compare_sample(sample, ref)
    write_json(out / 'compare' / 'compare-reference.json', result, overwrite=True)
    log(json.dumps({k: result[k] for k in ('reference_source_placements', 'reference_source_primitives', 'census_predicted_leaves_for_reference_placements',
                                            'plan_included_placements', 'match_classes', 'max_basis_diff_cm', 'mesh_checks')}))
    if 'sample_geometry' in result:
        log(json.dumps({k: v for k, v in result['sample_geometry'].items() if k not in ('nodes', 'rows')}))
    return result


def world_vertices(g, node):
    """World-space (glTF metres) positions and UV0 of every primitive of a node, as lists of tuples."""
    m = node['matrix']
    reversed_winding = det3(gltf_node_to_ue(m)) < 0
    out = []
    for q in g.doc['meshes'][node['mesh']]['primitives']:
        n, _, pos = g.accessor(q['attributes']['POSITION'])
        uv = g.accessor(q['attributes']['TEXCOORD_0'])[2] if 'TEXCOORD_0' in q['attributes'] else None
        _, _, idx = g.accessor(q['indices'])
        if reversed_winding:
            # Match the importer's corner order for mirrored legacy nodes. A bake already carries this reversal.
            for i in range(0, len(idx), 3):
                idx[i + 1], idx[i + 2] = idx[i + 2], idx[i + 1]
        pts = [(m[0] * pos[3 * k] + m[4] * pos[3 * k + 1] + m[8] * pos[3 * k + 2] + m[12],
                m[1] * pos[3 * k] + m[5] * pos[3 * k + 1] + m[9] * pos[3 * k + 2] + m[13],
                m[2] * pos[3 * k] + m[6] * pos[3 * k + 1] + m[10] * pos[3 * k + 2] + m[14]) for k in range(n)]
        out.append((pts, uv, idx, q.get('material')))
    return out


def compare_sample(sample_path, ref):
    """Per matching node: same primitive count, triangle-for-triangle world positions (cm) and UV0 equal."""
    s = Glb.read(sample_path)
    ref_nodes = {}
    for n in ref.doc['nodes']:
        e = n.get('extras') or {}
        if 'mvmSourceMap' in e:
            ref_nodes[(e['mvmSourceMap'], e['mvmSourceOwner'], e['mvmSourceComponent'], e.get('mvmInstanceIndex', 0))] = n
    rows, worst_cm, worst_uv = [], 0.0, 0.0
    for n in s.doc['nodes']:
        e = n['extras']
        key = (e['mvmSourceMap'], e['mvmSourceOwner'], e['mvmSourceComponent'], e['mvmInstanceIndex'])
        r = ref_nodes.get(key)
        if r is None:
            rows.append(dict(key=list(key), status='not in reference'))
            continue
        a, b = world_vertices(s, n), world_vertices(ref, r)
        row = dict(key=list(key), primitives=[len(a), len(b)])
        if len(a) != len(b):
            row['status'] = 'primitive count differs'
            rows.append(row)
            continue
        d_cm, d_uv, tri = 0.0, 0.0, 0
        names_a = [s.doc['materials'][x[3]]['name'] if x[3] is not None else None for x in a]
        names_b = [ref.doc['materials'][x[3]]['name'] if x[3] is not None else None for x in b]
        for (pa, ua, ia, _), (pb, ub, ib, _) in zip(a, b):
            if len(ia) != len(ib):
                row['status'] = 'triangle count differs'
                break
            for t in range(len(ia)):
                va, vb = pa[ia[t]], pb[ib[t]]
                d_cm = max(d_cm, max(abs(x - y) for x, y in zip(va, vb)) * 100)
                if ua is not None and ub is not None:
                    d_uv = max(d_uv, abs(ua[2 * ia[t]] - ub[2 * ib[t]]), abs(ua[2 * ia[t] + 1] - ub[2 * ib[t] + 1]))
            tri += len(ia) // 3
        row.update(status=row.get('status', 'compared'), triangles=tri, max_position_diff_cm=d_cm, max_uv0_diff=d_uv,
                   materials_equal=names_a == names_b, materials=[names_a, names_b] if names_a != names_b else None)
        worst_cm, worst_uv = max(worst_cm, d_cm), max(worst_uv, d_uv)
        rows.append(row)
    return dict(sample=str(sample_path), sample_sha256=sha256(sample_path), nodes_compared=sum(1 for r in rows if r['status'] == 'compared'),
                nodes=len(rows), max_position_diff_cm=worst_cm, max_uv0_diff=worst_uv,
                materials_equal=sum(1 for r in rows if r.get('materials_equal')), rows=rows)


def make_sample(out, map_path, reference, count=32):
    """Selects a deterministic, varied sample of reference placements (overrides, multi-section, instanced, mirrored,
    plain), writes small export jobs for just their meshes/materials and returns the selected plan keys."""
    import hashlib
    code, _ = map_identity(map_path)
    out = Path(out)
    ref = Glb.read(reference)
    placements = read_json(out / 'plan' / 'placements.json')
    by_key = {(p['level'], p['owner'], p['component'], p['instance_index']): p for p in placements}
    meshes = read_json(out / 'census' / 'census.json')['Meshes']
    cands = []
    for n in ref.doc['nodes']:
        e = n.get('extras') or {}
        if 'mvmSourceMap' not in e:
            continue
        key = (e['mvmSourceMap'], e['mvmSourceOwner'], e['mvmSourceComponent'], e.get('mvmInstanceIndex', 0))
        p = by_key.get(key)
        if p and p['include'] and p['mesh'].startswith('ShooterGame/Content/'):
            cands.append((key, p))
    cands.sort(key=lambda kp: kp[0])
    groups = [
        ('override', lambda p: any(o for o in (p['overrides'] or []))),
        ('multi-section', lambda p: len(meshes[p['mesh']]['Sections']) >= 3),
        ('instanced', lambda p: p['instanced']),
        ('mirrored', lambda p: det3(placement_matrix(p)[0]) < 0),
        ('plain', lambda p: True)]
    chosen, seen_mesh = [], set()
    per = max(1, count // len(groups))
    for name, test in groups:
        picked = 0
        for key, p in cands[::7] + cands[3::11]:
            if picked >= per or len(chosen) >= count:
                break
            if p['mesh'] in seen_mesh or not test(p):
                continue
            chosen.append(dict(key=list(key), group=name))
            seen_mesh.add(p['mesh'])
            picked += 1
    sel = [by_key[tuple(c['key'])] for c in chosen]
    mesh_items = sorted({p['mesh'] for p in sel})
    mat_items = sorted({m for p in sel for m in p['materials'] if m and m.startswith('ShooterGame/Content/')})
    jobs = []
    for kind, items in (('mesh', mesh_items), ('mat', mat_items)):
        rows = [dict(kind='static_mesh', path=x, materials=False, materialProperties=False) if kind == 'mesh'
                else material_item(x) for x in items]
        digest = hashlib.sha256(json.dumps(rows, sort_keys=True).encode()).hexdigest()[:8]
        name = f'map-{code.lower()}-sample-{kind}-000-{digest}'
        path = out / 'plan' / 'jobs' / f'{name}.json'
        if not path.exists():
            write_json(path, dict(schema='agent-asset-export-job/1', name=name, labels=dict(map=code, tool='mapkit', kind='sample-' + kind),
                                  purpose=f'mapkit pipeline validation on {map_path}: re-export a small sample of meshes/materials already in the app scene '
                                          'and compare geometry. Private, offline, read-only.', items=rows))
        jobs.append(name)
    write_json(out / 'compare' / 'sample-selection.json', dict(reference=str(reference), selection=chosen, jobs=jobs), overwrite=True)
    log(f'sample: {len(sel)} placements, {len(mesh_items)} meshes, {len(mat_items)} materials; jobs {jobs}')
    return sel, jobs
