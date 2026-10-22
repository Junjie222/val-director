"""mapkit engine-shapes: a small library of engine BasicShapes geometry for placements the approved exporter cannot read.

AgentAssetExport accepts ShooterGame/Content only, so a map's /Engine/BasicShapes/Plane or Cube placements (puddle planes,
flat-black void blockers, glass planes) have no export. The app's Pearl scene already holds those engine meshes, exported by an
earlier approved pass from the same engine packages. This stage copies each one out of that scene into its own one-mesh GLB
(the exported-mesh layout assemble reads) and accepts it only when it equals the census of the engine package: vertex count,
triangle count, one section, and the census bounds (UE cm, Z-up) after the (x, z, y)/100 swap. Every reference node that uses the
shape must carry identical geometry. TEXCOORD_1 (the lightmap channel) is not in the reference scene, so these leaves have no
lightmap UVs (labelled in the scene evidence).

    python mapkit.py engine-shapes --out <task-5>\\map-pitt-pass --reference "<Pearl app scene GLB>"
Output <out>/engine-shapes/<Engine/Content/BasicShapes/X>.glb and engine-shapes.json (mesh -> glb, sha256, checks)."""
import hashlib
import json
import os
from array import array
from collections import OrderedDict
from pathlib import Path

from mk_common import log, read_json, sha256, write_json
from mk_glb import Glb, GlbWriter

LIBRARY = 'engine-shapes'


def signature(g, mesh_index):
    """Exact geometry of a reference mesh: list of (positions, normals, uv0, indices) arrays per primitive."""
    rows = []
    for q in g.doc['meshes'][mesh_index]['primitives']:
        a = q['attributes']
        rows.append(tuple(g.accessor(a[k])[2] if k in a else None for k in ('POSITION', 'NORMAL', 'TEXCOORD_0')) + (g.accessor(q['indices'])[2],))
    return rows


def same_geometry(a, b):
    return len(a) == len(b) and all(all((x is None and y is None) or (x is not None and y is not None and list(x) == list(y)) for x, y in zip(pa, pb)) for pa, pb in zip(a, b))


def engine_shapes(out, reference):
    out = Path(out)
    target = out / LIBRARY
    if (target / 'engine-shapes.json').exists():
        log('engine-shapes exists:', target)
        return read_json(target / 'engine-shapes.json')
    census = read_json(out / 'census' / 'census.json')
    placements = read_json(out / 'plan' / 'placements.json')
    by_key = {(p['level'], p['owner'], p['component'], p['instance_index']): p for p in placements}
    ref = Glb.read(reference)
    uses = OrderedDict()
    for i, n in enumerate(ref.doc['nodes']):
        e = n.get('extras') or {}
        p = by_key.get((e.get('mvmSourceMap'), e.get('mvmSourceOwner'), e.get('mvmSourceComponent'), e.get('mvmInstanceIndex', 0)))
        if p and p['mesh'] and p['mesh'].startswith('Engine/Content/BasicShapes/') and 'mesh' in n:
            uses.setdefault(p['mesh'], []).append((i, n['mesh']))
    shapes, rejected = [], []
    for mesh_path, nodes in sorted(uses.items()):
        cm = census['Meshes'].get(mesh_path) or {}
        geos = [signature(ref, m) for _, m in nodes]
        geo = geos[0]
        checks = OrderedDict()
        checks['every reference node of this shape has identical geometry'] = all(same_geometry(geo, g) for g in geos[1:])
        checks['one primitive = one census section'] = len(geo) == 1 and len(cm.get('Sections') or []) == 1
        pos, nrm, uv0, idx = geo[0] if geo else (None, None, None, None)
        checks['vertex count equals census NumVertices'] = pos is not None and len(pos) // 3 == cm.get('NumVertices')
        checks['triangle count equals census Triangles'] = idx is not None and len(idx) // 3 == cm.get('Triangles')
        if pos is not None and cm.get('BoundsOriginUECm') and cm.get('BoundsExtentUECm'):
            o, x = cm['BoundsOriginUECm'], cm['BoundsExtentUECm']
            lo = [min(pos[k::3]) for k in range(3)]
            hi = [max(pos[k::3]) for k in range(3)]
            swap = [0, 2, 1]  # glTF (x, y, z) = UE (x, z, y) / 100
            err = max(max(abs(lo[k] * 100 - (o[swap[k]] - x[swap[k]])), abs(hi[k] * 100 - (o[swap[k]] + x[swap[k]]))) for k in range(3))
            checks['bounds equal census bounds after the (x, z, y)/100 swap (<= 0.01 cm)'] = err <= 0.01
        else:
            checks['bounds equal census bounds after the (x, z, y)/100 swap (<= 0.01 cm)'] = False
        checks['has NORMAL and TEXCOORD_0'] = nrm is not None and uv0 is not None
        row = OrderedDict(mesh=mesh_path, reference_nodes=len(nodes), reference_mesh_index=nodes[0][1], checks=checks)
        if not all(checks.values()):
            row['status'] = 'rejected'
            rejected.append(row)
            continue
        w = GlbWriter(OrderedDict(version='2.0', generator='VALORANT-MVM mapkit engine-shape library (copied from the app Pearl scene)',
                                  extras=OrderedDict(SourceMesh=mesh_path, ReferenceSceneSha256=sha256(reference), ReferenceMeshIndex=nodes[0][1])))
        w.doc['materials'].append(dict(name=(cm.get('Slots') or [{}])[0].get('Slot') or 'engine-shape'))
        prim = dict(attributes=dict(POSITION=w.floats(pos, 'VEC3', bounds=True), NORMAL=w.floats(nrm, 'VEC3'), TEXCOORD_0=w.floats(uv0, 'VEC2')),
                    indices=w.indices(idx if idx.typecode == 'I' else array('I', idx)), material=0, mode=4)
        w.doc['meshes'].append(dict(name=mesh_path.rsplit('/', 1)[-1][:-7], primitives=[prim]))
        w.doc['nodes'].append(dict(mesh=0))
        w.doc['scenes'][0]['nodes'].append(0)
        data, _ = w.encode()
        path = target / (mesh_path[:-7] + '.glb')
        path.parent.mkdir(parents=True, exist_ok=True)
        tmp = path.with_suffix('.glb.partial')
        tmp.write_bytes(data)
        os.replace(tmp, path)
        row.update(status='ok', glb=str(path), sha256=hashlib.sha256(data).hexdigest(), bytes=len(data),
                   vertices=len(pos) // 3, triangles=len(idx) // 3, lightmap_uv='absent (reference scene has no TEXCOORD_1)')
        shapes.append(row)
    result = dict(schema='mapkit-engine-shapes/1', reference=str(reference), reference_sha256=sha256(reference),
                  census_sha256=sha256(out / 'census' / 'census.json'), shapes=shapes, rejected=rejected,
                  note='Engine BasicShapes geometry copied from the app Pearl scene; accepted only when it equals the census of the engine package. '
                       'Engine packages are shared by every map, so a map whose census holds the same NumVertices/Triangles/bounds can use these.')
    write_json(target / 'engine-shapes.json', result)
    log(json.dumps(dict(shapes=[s['mesh'] for s in shapes], rejected=[r['mesh'] for r in rejected])))
    return result


def library_entries(library_json, census):
    """Index rows (as mk_export.index_exports 'glb') for library shapes whose census signature in this map equals the library's
    source census (same engine package). Returns ({logical stem lower: row}, evidence rows)."""
    if not library_json or not Path(library_json).exists():
        return {}, []
    lib = read_json(library_json)
    rows, evidence = {}, []
    for s in lib['shapes']:
        cm = census['Meshes'].get(s['mesh'])
        ok = cm is not None and cm.get('NumVertices') == s['vertices'] and cm.get('Triangles') == s['triangles'] and len(cm.get('Sections') or []) == 1
        if ok and sha256(s['glb']) != s['sha256']:
            ok = False
        evidence.append(dict(mesh=s['mesh'], glb=s['glb'], sha256=s['sha256'], used=bool(ok), reason=None if ok else 'census signature or file hash differs'))
        if ok:
            rows[s['mesh'][:-7].lower()] = dict(path=s['glb'], sha256=s['sha256'], bytes=s['bytes'], engine_shape=True)
    return rows, evidence
