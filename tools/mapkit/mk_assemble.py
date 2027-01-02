"""mapkit assemble: build the app's static scene GLB for one map from the census, plan and exports (stdlib only).

Format = the Pearl app scene's world part: one self-contained GLB 2.0, flat root nodes (one per placement) with a
column-major 'matrix' and extras mvmSourceMap/Owner/Component/InstanceIndex/VariantId, meshes whose primitives carry
POSITION, NORMAL (unit) and TEXCOORD_0 with uint32 indices, plus native TEXCOORD_1 for resolved AlphaComposite surfaces.
PBR base-colour materials (embedded PNG, doubleSided, one
repeat/linear sampler), no vertex colours, skins, animation or texture transforms. Each GLB primitive is one LOD0 section
of the exported mesh (checked against the census), so per-slot override materials bind by the section's material index.
Lightmap UVs (the mesh's LightMapCoordinateIndex channel) go to a sidecar in the SourceLightmaps 'Uv'/'Meshes' layout.

Material policy (approximation, labelled in the evidence): base colour = PM_Diffuse/Diffuse/Albedo/BaseColor texture x
DiffuseColor; Masked -> MASK at the recovered clip value when the texture has alpha; Translucent -> BLEND (Opacity scalar);
Additive/Modulate and non-surface domains (decals) are skipped; MSM_Unlit -> KHR_materials_unlit; everything double-sided
like the Pearl scene. Native shaders, MRA/normal/emissive maps, lightmaps, sky and fog are NOT applied here."""
import hashlib
import json
import math
import os
import re
import shutil
import struct
import subprocess
from array import array
from collections import Counter, OrderedDict
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from types import SimpleNamespace

import mk_decals
import mk_far
from mk_common import ENGINE_SHAPE_LIBRARY, HERE, game_ref_to_logical, log, logical, map_identity, object_name, plain_path, read_json, sha256, write_json
from mk_engine import library_entries
from mk_export import index_exports
from mk_glb import Glb, GlbWriter, apply, det3, matmul, png_info, quat_matrix, transpose, ue_to_gltf_node

APP_TRIANGLES = 3_200_000      # GltfScene.cs cap (counted per placed triangle, degenerate included)
APP_PIXELS = 64_000_000        # GltfScene.cs decoded base-colour budget, charged per glTF material
PIXEL_TARGET = 56_000_000      # leave headroom for the app's own per-material decode rule
APP_GLB_BYTES = 256 * 1024 * 1024
APP_JSON_BYTES = 16 * 1024 * 1024
BASE_KEYS = ('PM_Diffuse', 'Diffuse', 'Albedo', 'BaseColor', 'Base Color', 'Base_Color', 'DiffuseTexture', 'Color', 'Texture')
COLOUR_KEYS = ('DiffuseColor', 'BaseColor', 'Base Color', 'Color', 'Tint', 'TintColor')
BLEND_NUM = {0: 'BLEND_Opaque', 1: 'BLEND_Masked', 2: 'BLEND_Translucent', 3: 'BLEND_Additive', 4: 'BLEND_Modulate', 5: 'BLEND_AlphaComposite', 6: 'BLEND_AlphaHoldout'}


def _io_workers(count):
    return min(8, max(1, os.cpu_count() or 4), count)


def _read_json_and_sha256(path):
    raw = Path(path).read_bytes()
    return json.loads(raw.decode('utf-8-sig')), hashlib.sha256(raw).hexdigest()


def _safe_read_json(path):
    try:
        return read_json(path)
    except (OSError, ValueError):
        return None


def _read_png_dims(path):
    with open(path, 'rb') as f:
        return png_info(f.read(33))[:2]


def words(name):
    """'Tile_M6_MoroccanDamagedA_MI' -> {'tile', 'moroccan', 'damaged'}"""
    found = re.findall(r'[A-Z]?[a-z]+|[A-Z]+(?![a-z])', name)
    return {w.lower().rstrip('s') for w in found if len(w) > 2} - {'diff', 'blend', 'uber', 'low', 'blank', 'flat'}


def painted_colours(rows, variants, meshes):
    """{material: mean R, G, B, A its vertices are painted with, over every placement}. A vertex without a colour counts as white, as in the engine.
    One material gets one colour here, so placements painted differently share their mean."""
    sums = {}
    for row in rows:
        v = variants[row['variant_id']]
        mesh = meshes.get(v['mesh']) or {}
        colours = row.get('painted') or mesh.get('VertexColours') or []
        for k, section in enumerate(mesh.get('Sections') or []):
            slot = section.get('MaterialIndex')
            if slot is None or slot >= len(v['materials']):
                continue
            colour = colours[k] if k < len(colours) else None
            total = sums.setdefault(v['materials'][slot], [0, [0.0, 0.0, 0.0, 0.0], False])
            count = section.get('MaxVertexIndex', 0) - section.get('MinVertexIndex', 0) + 1
            total[0] += count
            acc = total[1]
            if colour is None:
                acc[0] += count
                acc[1] += count
                acc[2] += count
                acc[3] += count
            else:
                acc[0] += count * colour[0]
                acc[1] += count * colour[1]
                acc[2] += count * colour[2]
                acc[3] += count * colour[3]
                total[2] = True
    return {package: [c / count for c in total] for package, (count, total, any_colour) in sums.items() if any_colour and count > 0}


FIRST_LAYER, SECOND_LAYER = 0.5, 0.7  # painted alpha is the second layer's share; between the two neither layer clearly covers more


def blend_layer(name, textures, key, second=None):
    """A material that blends two layers by painted vertices is drawn with one of them. The game names a stand-in picture (PM_Diffuse); when
    that is layer B's, the painted share of layer B (second) decides. Without a clear one, layer A is drawn when only its picture has to do with the
    material's name (a tile material whose stand-in is loose sand). Returns (texture key, 'A' / 'B' / None for a material without layers)."""
    base = textures.get(key)
    same = lambda layer: base is not None and base in (textures.get(f'Diffuse {layer}'), textures.get(f'Diffuse {layer} Low'))
    if same('A'):
        return key, 'A'
    if not same('B'):
        return key, None
    first = textures.get('Diffuse A')
    if second is not None and not FIRST_LAYER <= second <= SECOND_LAYER:
        return ('Diffuse A', 'A') if key == 'PM_Diffuse' and first and second < FIRST_LAYER else (key, 'B')
    own = words(name)
    if key == 'PM_Diffuse' and first and own & words(first.rsplit('.', 1)[-1]) and not own & words(base.rsplit('.', 1)[-1]):
        return 'Diffuse A', 'A'
    return key, 'B'


def enum_tail(value, default):
    return value.split('::')[-1] if isinstance(value, str) and value else default


class Materials:
    """Resolves exported material packages into glTF material decisions."""

    def __init__(self, index, painted=None):
        self.index = index
        self.painted = painted or {}
        self.cache = {}
        self._props_cache = {}
        self._chain_cache = {}
        self._json_cache = {}

    def props(self, stem):
        key = stem.lower()
        if key in self._props_cache:
            return self._props_cache[key]
        row = self.index['props'].get(key)
        val = _safe_read_json(row['path']) if row else None
        self._props_cache[key] = val
        return val

    def _mi_json(self, stem):
        key = stem.lower()
        if key in self._json_cache:
            return self._json_cache[key]
        row = self.index['json'].get(key)
        val = _safe_read_json(row['path']) if row else None
        self._json_cache[key] = val
        return val

    def preload(self, packages):
        """Pre-reads unique MI JSON and direct property files concurrently to reduce disk latency."""
        stems = sorted({logical(p).lower() for p in packages if p})
        json_paths = [(k, self.index['json'][k]['path']) for k in stems if k not in self._json_cache and k in self.index['json']]
        prop_paths = [(k, self.index['props'][k]['path']) for k in stems if k not in self._props_cache and k in self.index['props']]
        total = len(json_paths) + len(prop_paths)
        if total < 16:
            return
        with ThreadPoolExecutor(max_workers=_io_workers(total)) as pool:
            j_futs = [(k, pool.submit(_safe_read_json, p)) for k, p in json_paths]
            p_futs = [(k, pool.submit(_safe_read_json, p)) for k, p in prop_paths]
            for k, fut in j_futs:
                self._json_cache[k] = fut.result()
            for k, fut in p_futs:
                self._props_cache[k] = fut.result()

    def chain_state(self, stem):
        """Walks MI -> parents through the exported property chains. Returns native blend/domain/shading/two-sided/clip."""
        cache_key = stem.lower()
        cached = self._chain_cache.get(cache_key)
        if cached is not None:
            return cached
        state = dict(blend=None, domain=None, shading=None, two_sided=None, clip=None, chain=[], complete=False)
        seen = set()
        current = stem
        for _ in range(10):
            if current in seen:
                break
            seen.add(current)
            p = self.props(current)
            if p is None:
                break
            state['chain'].append(current)
            props = p.get('Properties') or {}
            if p.get('Type') in ('Material',):
                state['blend'] = state['blend'] or enum_tail(props.get('BlendMode'), 'BLEND_Opaque')
                state['domain'] = state['domain'] or enum_tail(props.get('MaterialDomain'), 'MD_Surface')
                state['shading'] = state['shading'] or enum_tail(props.get('ShadingModel'), 'MSM_DefaultLit')
                state['two_sided'] = state['two_sided'] if state['two_sided'] is not None else bool(props.get('TwoSided', False))
                state['clip'] = state['clip'] if state['clip'] is not None else float(props.get('OpacityMaskClipValue', 0.3333))
                state['complete'] = True
                break
            over = props.get('BasePropertyOverrides') or {}
            if over.get('bOverride_BlendMode') and state['blend'] is None:
                state['blend'] = enum_tail(over.get('BlendMode'), 'BLEND_Opaque')
            if over.get('bOverride_ShadingModel') and state['shading'] is None:
                state['shading'] = enum_tail(over.get('ShadingModel'), 'MSM_DefaultLit')
            if over.get('bOverride_TwoSided') and state['two_sided'] is None:
                state['two_sided'] = bool(over.get('TwoSided', False))
            if over.get('bOverride_OpacityMaskClipValue') and state['clip'] is None:
                state['clip'] = float(over.get('OpacityMaskClipValue', 0.3333))
            parent = (props.get('Parent') or {}).get('ObjectPath')
            if not parent:
                break
            current = game_ref_to_logical(parent)
        self._chain_cache[cache_key] = state
        return state

    def resolve(self, package):
        if package in self.cache:
            return self.cache[package]
        stem = logical(package) if package else None
        row = dict(package=package, name=object_name(package) if package else 'mapkit_missing_material', status='ok',
                   texture=None, texture_key=None, colour=[1.0, 1.0, 1.0], opacity=1.0, notes=[])
        own = self.props(stem) if stem else None
        if own and own.get('Name'):
            row['name'] = own['Name']  # the object name (a package file name can differ in case or carry a suffix)
        j = self._mi_json(stem) if stem else None
        if j is None:
            row.update(status='material-export-missing', blend='BLEND_Opaque', domain='MD_Surface', shading='MSM_DefaultLit',
                       two_sided=True, clip=0.3333, colour=[0.5, 0.5, 0.5])
            row['notes'].append('no exported material parameters; neutral grey (labelled fallback)')
            self.cache[package] = row
            return row
        params = j.get('Parameters') or {}
        textures = j.get('Textures') or {}
        state = self.chain_state(stem)
        row['blend'] = state['blend'] or BLEND_NUM.get(params.get('BlendMode'), 'BLEND_Opaque')
        row['domain'] = state['domain'] or 'MD_Surface'
        row['shading'] = state['shading'] or 'MSM_DefaultLit'
        row['two_sided_native'] = state['two_sided']
        row['clip'] = state['clip'] if state['clip'] is not None else float(((params.get('Properties') or {}).get('BasePropertyOverrides') or {}).get('OpacityMaskClipValue', 0.3333))
        row['chain'] = list(state['chain'])
        row['chain_complete'] = state['complete']
        ref, key = None, None
        for k in BASE_KEYS:
            if textures.get(k):
                ref, key = textures[k], k
                break
        if ref is None:
            for k, v in textures.items():
                if isinstance(v, str) and any(object_name(v.split('.')[0] + '.x').upper().endswith(s) for s in ('_DF', '_D', '_BC', '_ALBEDO', '_DIFFUSE', '_BASECOLOR')):
                    ref, key = v, k
                    break
        layer, switches, painted = None, params.get('Switches') or {}, self.painted.get(package)
        if ref:
            second = None if painted is None else 1 - painted[3] if switches.get('Reverse Layer Blend') else painted[3]
            chosen, layer = blend_layer(row['name'], textures, key, second)
            if chosen != key and self.index['png'].get(game_ref_to_logical(textures[chosen]).lower()):
                ref, key = textures[chosen], chosen
                row['notes'].append('two blended layers: layer A is drawn, ' + ('chosen by its name (inferred)' if second is None or second >= FIRST_LAYER else f'painted share of layer B {second:.2f}'))
            elif chosen != key:
                layer = 'B'
            tex_stem = game_ref_to_logical(ref)
            png = self.index['png'].get(tex_stem.lower())
            if png:
                row['texture'], row['texture_key'], row['texture_stem'] = png, key, tex_stem
            else:
                row['notes'].append(f'base texture {tex_stem} not exported')
        colours = params.get('Colors') or {}
        c = next((colours[k] for k in ('DiffuseColor', *((f'Layer {layer} Tint', f'Diffuse {layer} Tint') if layer else ())) if k in colours), None) if row['texture'] else next((colours[k] for k in COLOUR_KEYS if k in colours), None)
        if c:
            row['colour'] = [max(0.0, min(1.0, float(c.get(ch, 1)))) for ch in ('R', 'G', 'B')]
        elif not row['texture']:
            row['colour'] = [0.5, 0.5, 0.5]
            row['notes'].append('untextured without a colour parameter; neutral grey (labelled fallback)')
        if painted is not None and switches.get('Use Vertex Color'):
            row['colour'] = [round(max(0.0, min(1.0, c * p)), 6) for c, p in zip(row['colour'], painted)]
            row['notes'].append('mean of the colours painted on its placements')
        scalars = params.get('Scalars') or {}
        if 'Opacity' in scalars:
            row['opacity'] = max(0.0, min(1.0, float(scalars['Opacity'])))
        elif row['blend'].startswith('BLEND_Translucent') and 'Opacity_Near' in scalars:
            # Map glass goes from the near to the far value over a distance of its own; one value, halfway, stands for all of it (best guess).
            row['pane'] = max(0.0, min(1.0, (float(scalars['Opacity_Near']) + float(scalars.get('Opacity_Far', scalars['Opacity_Near']))) / 2))
            if not row['texture']:
                row['opacity'] = row['pane']
        self.cache[package] = row
        return row


def resize_images(jobs, cache_dir):
    """jobs: list of (src, dst, cap). Runs resize_png.ps1 once for the missing outputs; returns {dst: report row}."""
    cache_dir.mkdir(parents=True, exist_ok=True)
    report_rows = {}
    existing = cache_dir / 'resize-index.json'
    if existing.exists():
        for r in read_json(existing):
            if 'error' not in r and Path(r['dst']).exists():
                report_rows[r['dst']] = r
    todo = [dict(src=s, dst=d, max=c) for s, d, c in jobs if d not in report_rows]
    if todo:
        n = 1
        while (cache_dir / f'resize-list-{n}.json').exists():
            n += 1
        lst, rep = cache_dir / f'resize-list-{n}.json', cache_dir / f'resize-report-{n}.json'
        lst.write_text(json.dumps(todo), encoding='utf-8')
        result = subprocess.run(['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', str(HERE / 'resize_png.ps1'),
                                 '-List', plain_path(lst), '-Report', plain_path(rep)], capture_output=True, text=True, errors='replace', timeout=3600)
        if not rep.exists():
            raise SystemExit('image resize failed: ' + (result.stdout + result.stderr)[-2000:])
        rows = json.loads(rep.read_text(encoding='utf-8-sig'))
        if isinstance(rows, dict):
            rows = [rows]
        for r in rows:
            report_rows[r['dst']] = r
        tmp = existing.with_suffix('.partial')
        tmp.write_text(json.dumps(list(report_rows.values()), indent=1), encoding='utf-8')
        os.replace(tmp, existing)
    return report_rows


def scaled(w, h, cap):
    s = min(1.0, cap / max(w, h))
    return max(1, int(round(w * s))), max(1, int(round(h * s)))


def app_pixels(w, h):
    """GltfScene's per-material charge: decode width min(2048, w), height scaled."""
    pw = min(2048, w)
    return pw * max(1, h * pw // max(1, w))


class MeshSource:
    """One exported mesh GLB, read once: per-primitive geometry arrays and the section -> slot mapping."""

    def __init__(self, path, census_mesh, uv1_slots=()):
        g = Glb.read(path)
        doc = g.doc
        if len(doc.get('meshes', [])) != 1:
            raise ValueError(f'expected one mesh in {path}')
        self.origin_ue_cm = None
        nodes = doc.get('nodes', [])
        for node in nodes:
            origin = mesh_origin(node)
            transforms = {'matrix', 'translation', 'rotation', 'scale'} & node.keys()
            if origin is not None:
                expected = [origin[0] / 100, origin[2] / 100, origin[1] / 100]
                translation = node.get('translation')
                if (len(nodes) != 1 or node.get('mesh') != 0 or transforms != {'translation'} or
                        not isinstance(translation, list) or len(translation) != 3 or
                        any(type(a) not in (int, float) or not math.isclose(a, b, rel_tol=1e-7, abs_tol=1e-8)
                            for a, b in zip(translation, expected))):
                    raise ValueError(f'invalid rebased mesh translation: {path}')
                self.origin_ue_cm = origin
            if node.get('children') or (origin is None and transforms):
                raise ValueError(f'exported mesh node carries a transform/children: {path}')
        sections = census_mesh.get('Sections') or []
        slots = census_mesh.get('Slots') or []
        lmi = census_mesh.get('LightMapCoordinateIndex') or 0
        prims = doc['meshes'][0]['primitives']
        self.method = 'section-order'
        tri = [doc['accessors'][p['indices']]['count'] // 3 for p in prims]
        if len(prims) != len(sections) or any(t != s['NumTriangles'] for t, s in zip(tri, sections)):
            self.method = 'material-name'
        self.prims = []
        self.lightmap_channel = lmi
        self.notes = []
        names = [doc['materials'][p['material']]['name'] if p.get('material') is not None else None for p in prims]
        for i, p in enumerate(prims):
            if p.get('mode', 4) != 4:
                self.notes.append(f'primitive {i} is not triangles; skipped')
                continue
            if self.method == 'section-order':
                slot = sections[i]['MaterialIndex']
            else:
                match = [s['Index'] for s in slots if s.get('Material') and object_name(s['Material']) == names[i]]
                slot = match[0] if match else None
                if len(match) != 1:
                    self.notes.append(f'primitive {i} material {names[i]!r} maps to slots {match}')
            attrs = p['attributes']
            n, _, pos = g.accessor(attrs['POSITION'])
            _, _, idx = g.accessor(p['indices'])
            if idx.typecode != 'I':
                idx = array('I', idx)
            if max(idx) >= n:
                raise ValueError(f'index out of range in {path} primitive {i}')
            nrm = None
            if 'NORMAL' in attrs:
                _, _, nrm = g.accessor(attrs['NORMAL'])
                sqrt, isfinite = math.sqrt, math.isfinite
                bad = False
                for o in range(0, 3 * n, 3):
                    x, y, z = nrm[o], nrm[o + 1], nrm[o + 2]
                    length = sqrt(x * x + y * y + z * z)
                    if not (length > 1e-12 and isfinite(length)):
                        bad = True
                        break
                    if length != 1.0:
                        nrm[o] = x / length
                        nrm[o + 1] = y / length
                        nrm[o + 2] = z / length
                if bad:
                    nrm = None
                    self.notes.append(f'primitive {i}: zero/invalid normal; NORMAL dropped (app uses face normals)')
            uv0 = g.accessor(attrs['TEXCOORD_0'])[2] if 'TEXCOORD_0' in attrs else array('f', bytes(8 * n))
            lm_key = f'TEXCOORD_{lmi}'
            lm = g.accessor(attrs[lm_key])[2] if lm_key in attrs else None
            if lm is None:
                self.notes.append(f'primitive {i}: lightmap channel {lm_key} absent')
            if not math.isfinite(sum(pos)) or not math.isfinite(sum(uv0)):
                raise ValueError(f'non-finite positions/UVs in {path} primitive {i}')
            # local degeneracy: drop a primitive whose every triangle has exactly zero area (it can never become a leaf)
            nonzero = False
            for t in range(0, len(idx), 3):
                a, b, c = idx[t] * 3, idx[t + 1] * 3, idx[t + 2] * 3
                ux, uy, uz = pos[b] - pos[a], pos[b + 1] - pos[a + 1], pos[b + 2] - pos[a + 2]
                vx, vy, vz = pos[c] - pos[a], pos[c + 1] - pos[a + 1], pos[c + 2] - pos[a + 2]
                if (uy * vz - uz * vy) or (uz * vx - ux * vz) or (ux * vy - uy * vx):
                    nonzero = True
                    break
            if not nonzero:
                self.notes.append(f'primitive {i}: every triangle degenerate; skipped')
                continue
            uv1 = None
            if slot in uv1_slots and 'TEXCOORD_1' in attrs:
                accessor = doc['accessors'][attrs['TEXCOORD_1']]
                if (accessor['componentType'] != 5126 or accessor['type'] != 'VEC2' or accessor['count'] != n or
                        accessor.get('normalized') or 'sparse' in accessor or 'bufferView' not in accessor):
                    raise ValueError(f'invalid native TEXCOORD_1 layout in {path} primitive {i}')
                uv1 = lm if lmi == 1 else g.accessor(attrs['TEXCOORD_1'])[2]
                if len(uv1) != 2 * n or not math.isfinite(sum(uv1)):
                    raise ValueError(f'invalid native TEXCOORD_1 values in {path} primitive {i}')
            mins, maxs = [], []
            for k in range(3):
                col = pos[k::3]
                mins.append(min(col))
                maxs.append(max(col))
            ue_bounds = (mins[0] * 100, maxs[0] * 100, mins[2] * 100, maxs[2] * 100, mins[1] * 100, maxs[1] * 100)
            self.prims.append(dict(section=i, slot=slot, count=n, triangles=len(idx) // 3, pos=pos, nrm=nrm, uv0=uv0, uv1=uv1, lm=lm,
                                   idx=idx, bounds=(mins, maxs), ue_bounds=ue_bounds, source_material=names[i]))
        self.accessors = None  # filled when written

    def write(self, writer):
        if self.accessors is None:
            self.accessors = []
            for p in self.prims:
                acc = dict(POSITION=writer.floats(p['pos'], 'VEC3', bounds=p['bounds']), TEXCOORD_0=writer.floats(p['uv0'], 'VEC2'))
                if p['nrm'] is not None:
                    acc['NORMAL'] = writer.floats(p['nrm'], 'VEC3')
                self.accessors.append((acc, writer.indices(p['idx'])))
                p['pos'] = p['nrm'] = p['uv0'] = p['idx'] = None  # free the arrays; bounds and lightmap UVs stay
        return self.accessors


_BASIS_POINTS = ((0, 0, 0), (100, 0, 0), (0, 100, 0), (0, 0, 100))
_BASIS_ERROR_CM = 0.02
_FLOAT32 = struct.Struct('<f')


def float32(value):
    return _FLOAT32.unpack(_FLOAT32.pack(value))[0]


def cross32(a, b):
    return tuple(float32(float32(a[j] * b[k]) - float32(a[k] * b[j])) for j, k in ((1, 2), (2, 0), (0, 1)))


def native_basis_matrix(p):
    """Recover the native TRS only if its float32 TransformPosition reproduces the complete census witness."""
    basis = p['basis']
    if len(basis) != len(_BASIS_POINTS) or any(len(point) != 3 for point in basis):
        return None
    try:
        rotation, translation, scale = (tuple(map(float32, p[key])) for key in ('rotation', 'translation', 'scale'))
        # CUE4Parse rotates the scaled point with V + W*T + cross(Q.xyz, T), where T = 2*cross(Q.xyz, V).
        for point, expected in zip(_BASIS_POINTS, basis):
            scaled = tuple(float32(value * axis_scale) for value, axis_scale in zip(point, scale))
            tangent = tuple(float32(2 * value) for value in cross32(rotation, scaled))
            rotated = (float32(float32(value + float32(rotation[3] * t)) + cross)
                       for value, t, cross in zip(scaled, tangent, cross32(rotation, tangent)))
            actual = tuple(float32(value + offset) for value, offset in zip(rotated, translation))
            if any(not math.isfinite(a) or _FLOAT32.pack(a) != _FLOAT32.pack(b) for a, b in zip(actual, expected)):
                return None
    except (OverflowError, struct.error):
        return None
    return quat_matrix(rotation, translation, scale)


def placement_matrix(p):
    parent = quat_matrix(p['rotation'], p['translation'], p['scale'])
    errors = []
    if p.get('basis'):
        for point, expect in zip(_BASIS_POINTS, p['basis']):
            got = apply(parent, point)
            errors.append(max(abs(a - b) for a, b in zip(got, expect)))
    error = max(errors) if errors else None
    if error is not None and error > _BASIS_ERROR_CM:
        # Shortest-decimal float32 witnesses lose sub-ULP position details at large translations.
        native = native_basis_matrix(p)
        if native is not None:
            parent, error = native, 0.0
    if p.get('instanced'):
        local = transpose(p['instance_matrix'])
        if max(abs(a - b) for a, b in zip(local[3], [0, 0, 0, 1])) > 1e-5:
            raise ValueError('instance matrix is not affine')
        world = matmul(parent, local)
    else:
        world = parent
    if not all(math.isfinite(x) for row in world for x in row) or abs(det3(world)) <= 1e-8:
        raise ValueError('singular or non-finite placement transform')
    return world, error


def mesh_origin(node):
    extras = node.get('extras')
    if not isinstance(extras, dict) or 'mvmMeshOriginUECm' not in extras:
        return None
    origin = extras['mvmMeshOriginUECm']
    if (not isinstance(origin, list) or len(origin) != 3 or
            any(type(value) not in (int, float) or not -1e8 <= value <= 1e8 for value in origin)):
        raise ValueError('invalid rebased mesh origin in UE centimetres')
    return origin


def mesh_placement_matrix(world, origin):
    if origin is None:
        return world
    offset = apply(world, origin)
    if not all(map(math.isfinite, offset)):
        raise ValueError('non-finite rebased mesh placement')
    return [row[:3] + [translation] for row, translation in zip(world[:3], offset)] + [world[3]]


def shear_linear(matrix):
    """Return the linear part of a glTF matrix when its columns do not form a TRS basis."""
    axes = [matrix[start:start + 3] for start in (0, 4, 8)]
    lengths = [math.hypot(*axis) for axis in axes]
    for a, b in ((0, 1), (0, 2), (1, 2)):
        # Ignore float32 noise in composed orthogonal rotations.
        if abs(sum(x * y for x, y in zip(axes[a], axes[b]))) > 1e-4 * lengths[a] * lengths[b]:
            return tuple(zip(*axes))
    return None


def translation_only(matrix):
    return [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, *matrix[12:]]


def baked_affine_values(primitive, linear, read):
    """Preserve source vertex order while baking the linear transform and any reflection."""
    def transformed(values, rows, normalize=False):
        r00, r01, r02 = rows[0]
        r10, r11, r12 = rows[1]
        r20, r21, r22 = rows[2]
        result = array('f', bytes(len(values) * 4))
        hypot = math.hypot
        for start in range(0, len(values), 3):
            x, y, z = values[start], values[start + 1], values[start + 2]
            ox = r00 * x + r01 * y + r02 * z
            oy = r10 * x + r11 * y + r12 * z
            oz = r20 * x + r21 * y + r22 * z
            if normalize:
                length = hypot(ox, oy, oz)
                ox /= length
                oy /= length
                oz /= length
            result[start] = ox
            result[start + 1] = oy
            result[start + 2] = oz
        return result

    cofactors = [tuple(a[j] * b[k] - a[k] * b[j] for j, k in ((1, 2), (2, 0), (0, 1)))
                 for a, b in ((linear[1], linear[2]), (linear[2], linear[0]), (linear[0], linear[1]))]
    determinant = sum(x * y for x, y in zip(linear[0], cofactors[0]))
    attrs = primitive['attributes']
    position = transformed(read(attrs['POSITION']), linear)
    normal = None
    if 'NORMAL' in attrs:
        normal = transformed(read(attrs['NORMAL']), [[v / determinant for v in row] for row in cofactors], normalize=True)
    indices = None
    if determinant < 0:
        indices = read(primitive['indices'])
        for i in range(0, len(indices), 3):
            indices[i + 1], indices[i + 2] = indices[i + 2], indices[i + 1]
    return position, normal, indices


def append_baked_mesh(writer, source_index, linear):
    reader = SimpleNamespace(doc=writer.doc, blob=writer.bin)
    source = writer.doc['meshes'][source_index]
    primitives = []
    for primitive in source['primitives']:
        position, normal, indices = baked_affine_values(primitive, linear, lambda i: Glb.accessor(reader, i)[2])
        attributes = dict(primitive['attributes'], POSITION=writer.floats(position, 'VEC3', bounds=True))
        if normal is not None:
            attributes['NORMAL'] = writer.floats(normal, 'VEC3')
        baked = dict(primitive, attributes=attributes)
        if indices is not None:
            baked['indices'] = writer.indices(indices)
        primitives.append(baked)
    writer.doc['meshes'].append(dict(source, name=source['name'] + ' (baked affine)', primitives=primitives))
    return len(writer.doc['meshes']) - 1


def material_names(rows):
    """Runtime layers bind glTF names, so distinct native packages cannot share one name."""
    groups = {}
    for package, row in rows.items():
        groups.setdefault(row['name'].casefold(), set()).add(package)
    names = {package: row['name'] if len(groups[row['name'].casefold()]) == 1 else
             row['name'] + '__' + hashlib.sha256(str(package).encode('utf-8')).hexdigest()[:16]
             for package, row in rows.items()}
    if len({name.casefold() for name in names.values()}) != len(names):
        raise ValueError('Native material identities still collide after package qualification')
    return names


def build_scene(out, code, map_path, product, rows, census, variants, index, cap_max, display, census_sha, plan_sha):
    scene_dir = out / 'scene'
    glb_path = scene_dir / f'{code.lower()}-{product}.glb'
    if glb_path.exists():
        log('exists:', glb_path)
        return read_json(scene_dir / f'{code.lower()}-{product}.evidence.json')['summary']
    meshes = census['Meshes']
    skipped = Counter()
    skipped_rows = []
    usable = []
    for p in rows:
        v = variants[p['variant_id']]
        mesh_stem = logical(v['mesh'])
        if mesh_stem.lower() not in index['glb']:
            skipped['mesh-export-missing'] += 1
            skipped_rows.append(dict(owner=p['owner'], component=p['component'], instance=p['instance_index'], reason='mesh-export-missing', mesh=v['mesh']))
            continue
        usable.append(p)
    # ---- materials and texture budget
    used_variants = OrderedDict()
    for p in usable:
        used_variants.setdefault(p['variant_id'], variants[p['variant_id']])
    mats = Materials(index, painted_colours(usable, variants, meshes))
    unique_packages = list(OrderedDict.fromkeys(m for v in used_variants.values() for m in v['materials']))
    mats.preload(unique_packages)
    mat_rows = {m: mats.resolve(m) for m in unique_packages}
    mat_rows[None] = mats.resolve(None)  # unmapped section or empty slot
    textured = {m: r for m, r in mat_rows.items() if r.get('texture') and r['domain'] == 'MD_Surface' and r['blend'] not in ('BLEND_Additive', 'BLEND_Modulate', 'BLEND_AlphaHoldout')}
    unique_tex_paths = list(OrderedDict.fromkeys(r['texture']['path'] for r in textured.values()))
    if len(unique_tex_paths) >= 16:
        with ThreadPoolExecutor(max_workers=_io_workers(len(unique_tex_paths))) as pool:
            dims = dict(zip(unique_tex_paths, pool.map(_read_png_dims, unique_tex_paths)))
    else:
        dims = {path: _read_png_dims(path) for path in unique_tex_paths}
    marks = mk_decals.ready(out) if product == 'world' else None
    mark_pixels = mk_decals.pixels(marks)
    caps = [c for c in (1024, 768, 512, 384, 320, 256, 192, 128) if c <= cap_max]
    chosen = None
    for cap in caps:
        total = mark_pixels + sum(app_pixels(*scaled(*dims[r['texture']['path']], cap)) for r in textured.values())
        if total <= PIXEL_TARGET:
            chosen = (cap, total)
            break
    if chosen is None:
        raise SystemExit('base-colour textures cannot fit the app pixel budget even at 128 px')
    cap, pixel_total = chosen
    cache = out / 'assemble-cache' / f'images-{cap}'
    jobs = []
    for r in textured.values():
        src = r['texture']['path']
        dst = str(cache / (hashlib.sha256(src.encode()).hexdigest()[:20] + '.png'))
        r['embedded'] = dst
        jobs.append((src, dst, cap))
    report = resize_images(sorted(set(jobs)), cache)
    unique_embedded = list(OrderedDict.fromkeys(rep['dst'] for rep in report.values() if 'error' not in rep and 'dst' in rep))
    if len(unique_embedded) >= 16:
        with ThreadPoolExecutor(max_workers=_io_workers(len(unique_embedded))) as pool:
            embedded_bytes = dict(zip(unique_embedded, pool.map(lambda p: Path(p).read_bytes(), unique_embedded)))
    else:
        embedded_bytes = {}
    # ---- writer
    asset = OrderedDict(version='2.0', generator='VALORANT-MVM mapkit scene assembler (original; stdlib Python)')
    w = GlbWriter(asset)
    w.doc['samplers'].append(dict(wrapS=10497, wrapT=10497, magFilter=9729, minFilter=9729))
    image_index, material_index, material_rows, image_rows = {}, {}, [], []
    names = material_names(mat_rows)
    unlit_used = False

    def material_for(package):
        nonlocal unlit_used
        r = mat_rows[package]
        if r['domain'] != 'MD_Surface':
            return None, f'non-surface domain {r["domain"]}'
        if r['blend'] in ('BLEND_Additive', 'BLEND_Modulate', 'BLEND_AlphaHoldout'):
            return None, f'{r["blend"]} effect material'
        if r['blend'] == 'BLEND_AlphaComposite' and not r.get('texture') and r['opacity'] == 1 and any('neutral grey' in n for n in r['notes']):
            return None, 'hologram or water look that only its shader makes'  # a solid grey plate would be plainly wrong
        tex, alpha_mode, cutoff, alpha = None, 'OPAQUE', None, 1.0
        rep = report.get(r.get('embedded')) if r.get('embedded') else None
        if r['blend'] == 'BLEND_AlphaComposite' and r['opacity'] == 1 and rep is not None and rep.get('alpha_min') == 255:
            return None, 'hologram or water look that only its shader makes'  # its picture is only a pattern the shader reads
        if rep is not None and 'error' in rep:
            rep = None
            r['notes'].append('texture resize failed; untextured')
        if rep is not None:
            if rep['sha256'] not in image_index:
                data = embedded_bytes.pop(rep['dst'], None)
                if data is None:
                    data = Path(rep['dst']).read_bytes()
                img = w.image(data, object_name(r['texture_stem'] + '.x'))
                w.doc['textures'].append(dict(source=img, sampler=0))
                image_index[rep['sha256']] = len(w.doc['textures']) - 1
                image_rows.append(dict(source=r['texture']['path'], source_sha256=r['texture']['sha256'], source_size=[rep['src_w'], rep['src_h']],
                                       embedded_size=[rep['w'], rep['h']], embedded_sha256=rep['sha256'], alpha_min=rep['alpha_min']))
            tex = image_index[rep['sha256']]
            if r['blend'] == 'BLEND_Masked' and rep['alpha_min'] < 255:
                alpha_mode, cutoff = 'MASK', r['clip']
            elif r['blend'].startswith('BLEND_Translucent') or r['blend'] == 'BLEND_AlphaComposite':
                alpha_mode, alpha = 'BLEND', r.get('pane', r['opacity']) if rep['alpha_min'] == 255 else r['opacity']  # a picture with no see-through part of its own
        elif (r['blend'].startswith('BLEND_Translucent') or r['blend'] == 'BLEND_AlphaComposite') and r['opacity'] < 1:
            alpha_mode, alpha = 'BLEND', r['opacity']
        unlit = r['shading'] == 'MSM_Unlit'
        key = (package, tex, tuple(r['colour']), alpha, alpha_mode, cutoff, unlit)
        if key in material_index:
            return material_index[key], None
        pbr = dict(baseColorFactor=r['colour'] + [alpha], metallicFactor=0, roughnessFactor=1)
        if tex is not None:
            pbr['baseColorTexture'] = dict(index=tex, texCoord=0)
        m = dict(name=names[package], pbrMetallicRoughness=pbr, doubleSided=True,
                 extras=dict(mvmSourceMaterial=package, mvmBlendMode=r['blend'], mvmShadingModel=r['shading'], mvmTwoSidedNative=r.get('two_sided_native')))
        if alpha_mode != 'OPAQUE':
            m['alphaMode'] = alpha_mode
        if alpha_mode == 'MASK':
            m['alphaCutoff'] = cutoff
        if unlit:
            m['extensions'] = dict(KHR_materials_unlit={})
            unlit_used = True
        w.doc['materials'].append(m)
        material_index[key] = len(w.doc['materials']) - 1
        material_rows.append(dict(index=material_index[key], package=package, name=names[package], native_name=r['name'], status=r['status'], blend=r['blend'],
                                  domain=r['domain'], shading=r['shading'], alpha_mode=alpha_mode, cutoff=cutoff, alpha=alpha,
                                  texture=r['texture']['path'] if r.get('texture') else None, texture_key=r.get('texture_key'),
                                  colour=r['colour'], chain_complete=r.get('chain_complete'), notes=r['notes']))
        return material_index[key], None

    # ---- meshes (geometry shared across variants of one source mesh)
    sources, mesh_of_variant, mesh_rows, prim_skips = {}, {}, [], Counter()
    alpha_composite = {package for package, row in mat_rows.items()
                       if row['blend'] == 'BLEND_AlphaComposite' and row['domain'] == 'MD_Surface' and row.get('chain_complete')}
    uv1_slots, uv1_accessors = {}, {}
    for variant in used_variants.values():
        for slot, package in enumerate(variant['materials']):
            if package in alpha_composite:
                uv1_slots.setdefault(variant['mesh'], set()).add(slot)
    lm_floats = array('f')
    lm_index, lm_by_source = {}, {}
    unique_meshes = list(OrderedDict.fromkeys(v['mesh'] for v in used_variants.values()))
    if len(unique_meshes) >= 4:
        def _load_mesh(mesh_name):
            src_path = index['glb'][logical(mesh_name).lower()]['path']
            return MeshSource(src_path, meshes[mesh_name], uv1_slots.get(mesh_name, ()))
        with ThreadPoolExecutor(max_workers=_io_workers(len(unique_meshes))) as pool:
            futures = [(mesh_name, pool.submit(_load_mesh, mesh_name)) for mesh_name in unique_meshes]
            for mesh_name, fut in futures:
                sources[mesh_name] = fut.result()
    else:
        for mesh_name in unique_meshes:
            src_path = index['glb'][logical(mesh_name).lower()]['path']
            sources[mesh_name] = MeshSource(src_path, meshes[mesh_name], uv1_slots.get(mesh_name, ()))
    for vid, v in used_variants.items():
        src = sources[v['mesh']]
        accessors = src.write(w)
        prims, lm_rows = [], []
        for k, sp in enumerate(src.prims):
            package = v['materials'][sp['slot']] if sp['slot'] is not None and sp['slot'] < len(v['materials']) else None
            material, why = material_for(package)
            if why:
                prim_skips[why] += 1
                continue
            acc, ind = accessors[k]
            attributes = dict(acc)
            key = (v['mesh'], k)
            if package in alpha_composite and sp['uv1'] is not None:
                if key not in uv1_accessors:
                    uv1_accessors[key] = w.floats(sp['uv1'], 'VEC2')
                attributes['TEXCOORD_1'] = uv1_accessors[key]
            prims.append(dict(attributes=attributes, indices=ind, material=material, mode=4))
            if sp['lm'] is not None:
                if key not in lm_by_source:
                    lm_by_source[key] = (len(lm_floats), sp['count'])
                    lm_floats.extend(sp['lm'])
                off, cnt = lm_by_source[key]
                lm_rows.append([len(prims) - 1, off, cnt])
        if not prims:
            mesh_of_variant[vid] = None
            continue
        w.doc['meshes'].append(dict(name='mapkit variant ' + vid, primitives=prims))
        mi = len(w.doc['meshes']) - 1
        mesh_of_variant[vid] = mi
        if lm_rows:
            lm_index[str(mi)] = lm_rows
        mesh_rows.append(dict(variant_id=vid, mesh_index=mi, source_mesh=v['mesh'], source_glb=index['glb'][logical(v['mesh']).lower()]['path'],
                              source_sha256=index['glb'][logical(v['mesh']).lower()]['sha256'], primitives=len(prims),
                              triangles=sum(src.prims[k]['triangles'] for k in range(len(src.prims))), mapping=src.method,
                              lightmap_channel=src.lightmap_channel, notes=src.notes,
                              geometry_source='engine-shape-library' if index['glb'][logical(v['mesh']).lower()].get('engine_shape') else 'export'))
    for s in sources.values():
        for sp in s.prims:
            sp['lm'] = sp['uv1'] = None
    # ---- nodes
    placements_out, basis_errors, triangles, leaves = [], [], 0, 0
    baked_meshes, far_rows, mesh_prim_stats = {}, [], {}
    bounds_min, bounds_max = [math.inf] * 3, [-math.inf] * 3
    roots = w.doc['scenes'][0]['nodes']
    for p in usable:
        mi = mesh_of_variant.get(p['variant_id'])
        if mi is None:
            skipped['all-primitives-skipped'] += 1
            skipped_rows.append(dict(owner=p['owner'], component=p['component'], instance=p['instance_index'], reason='all-primitives-skipped'))
            continue
        world, err = placement_matrix(p)
        if err is not None:
            basis_errors.append(err)
            if err > _BASIS_ERROR_CM:
                raise SystemExit(f'placement basis error {err} cm for {p["owner"]}/{p["component"]}')
        src = sources[variants[p['variant_id']]['mesh']]
        mesh_world = mesh_placement_matrix(world, src.origin_ue_cm)
        node_matrix = ue_to_gltf_node(mesh_world)
        linear = shear_linear(node_matrix)
        if linear is not None:
            key = (mi, linear)
            if key not in baked_meshes:
                baked = append_baked_mesh(w, mi, linear)
                baked_meshes[key] = baked
                if str(mi) in lm_index:
                    lm_index[str(baked)] = lm_index[str(mi)]
                mesh_rows.append(dict(mesh_rows[mi], mesh_index=baked, baked_from_mesh=mi))
            mi = baked_meshes[key]
            node_matrix = translation_only(node_matrix)
        if product == 'world':
            where = mk_far.place(w, w.doc['meshes'][mi]['primitives'], node_matrix, len(far_rows))
            if where == 'beyond':
                skipped[mk_far.TOO_FAR] += 1
                skipped_rows.append(dict(owner=p['owner'], component=p['component'], instance=p['instance_index'], reason=mk_far.TOO_FAR))
                continue
            if where == 'far':
                far_rows.append(dict(node=len(w.doc['nodes']), level=p['level'], owner=p['owner'], component=p['component'], instance=p['instance_index']))
        r0, r1, r2 = mesh_world[0], mesh_world[1], mesh_world[2]
        r00, r01, r02, r03 = r0[0], r0[1], r0[2], r0[3]
        r10, r11, r12, r13 = r1[0], r1[1], r1[2], r1[3]
        r20, r21, r22, r23 = r2[0], r2[1], r2[2], r2[3]
        for sp in src.prims:
            x0, x1, y0, y1, z0, z1 = sp['ue_bounds']
            ax0, ax1 = r00 * x0, r00 * x1
            ay0, ay1 = r01 * y0, r01 * y1
            az0, az1 = r02 * z0, r02 * z1
            lo0 = (ax0 if ax0 < ax1 else ax1) + (ay0 if ay0 < ay1 else ay1) + (az0 if az0 < az1 else az1) + r03
            hi0 = (ax1 if ax0 < ax1 else ax0) + (ay1 if ay0 < ay1 else ay0) + (az1 if az0 < az1 else az0) + r03
            if lo0 < bounds_min[0]:
                bounds_min[0] = lo0
            if hi0 > bounds_max[0]:
                bounds_max[0] = hi0
            bx0, bx1 = r10 * x0, r10 * x1
            by0, by1 = r11 * y0, r11 * y1
            bz0, bz1 = r12 * z0, r12 * z1
            lo1 = (bx0 if bx0 < bx1 else bx1) + (by0 if by0 < by1 else by1) + (bz0 if bz0 < bz1 else bz1) + r13
            hi1 = (bx1 if bx0 < bx1 else bx0) + (by1 if by0 < by1 else by0) + (bz1 if bz0 < bz1 else bz0) + r13
            if lo1 < bounds_min[1]:
                bounds_min[1] = lo1
            if hi1 > bounds_max[1]:
                bounds_max[1] = hi1
            cx0, cx1 = r20 * x0, r20 * x1
            cy0, cy1 = r21 * y0, r21 * y1
            cz0, cz1 = r22 * z0, r22 * z1
            lo2 = (cx0 if cx0 < cx1 else cx1) + (cy0 if cy0 < cy1 else cy1) + (cz0 if cz0 < cz1 else cz1) + r23
            hi2 = (cx1 if cx0 < cx1 else cx0) + (cy1 if cy0 < cy1 else cy0) + (cz1 if cz0 < cz1 else cz0) + r23
            if lo2 < bounds_min[2]:
                bounds_min[2] = lo2
            if hi2 > bounds_max[2]:
                bounds_max[2] = hi2
        node = dict(name=f'{p["owner"]} / {p["component"]} / {p["instance_index"]}', mesh=mi, matrix=node_matrix,
                    extras=dict(mvmSourceMap=p['level'], mvmSourceOwner=p['owner'], mvmSourceComponent=p['component'],
                                mvmInstanceIndex=p['instance_index'], mvmVariantId=p['variant_id']))
        if src.origin_ue_cm is not None:
            node['extras']['mvmMeshOriginUECm'] = src.origin_ue_cm
        w.doc['nodes'].append(node)
        roots.append(len(w.doc['nodes']) - 1)
        stats = mesh_prim_stats.get(mi)
        if stats is None:
            prims = w.doc['meshes'][mi]['primitives']
            stats = (len(prims), sum(w.doc['accessors'][q['indices']]['count'] // 3 for q in prims))
            mesh_prim_stats[mi] = stats
        leaves += stats[0]
        triangles += stats[1]
        placements_out.append(dict(node=len(w.doc['nodes']) - 1, map_package=p['level'], owner=p['owner'], component=p['component'],
                                   instance_index=p['instance_index'], variant_id=p['variant_id'], mesh=p['mesh'], materials=p['materials'],
                                   map_build_data_ids=p.get('map_build_data_ids'), lightmap_coordinate_index=p.get('lightmap_coordinate_index'),
                                   detail_mode=p.get('detail_mode'), world_origin_ue_cm=[world[0][3], world[1][3], world[2][3]]))
    mark_rows, marks_left = mk_decals.add(w, marks, placements_out, lm_floats, lm_index)
    leaves += len(mark_rows)
    triangles += sum(r['triangles'] for r in mark_rows)
    static_placements = len(placements_out)
    placements_out += mark_rows
    if unlit_used:
        w.doc['extensionsUsed'] = ['KHR_materials_unlit']
    levels = sorted({p['level'] for p in usable})
    name = display or code
    note = (f'{name} ({code}) {product}: {static_placements} static mesh placements from {len(levels)} levels of {map_path}. '
            f'Decoded LOD0 static meshes with base-colour approximations (diffuse capped at {cap} px). Native shaders, lightmaps, '
            'sky, fog, VFX and non-mesh actors are absent. Built offline by mapkit; not native pixel parity.')
    if len(note) > 512:
        note = note[:509] + '...'
    asset['extras'] = OrderedDict(mvmScopeNote=note, StaticSnapshot=True, PartialScene=True, FullMapVerified=False, WorldGeometryStatic=True,
                                  NativeMaterialParity=False, SourceMap=map_path, SourceMapCode=code, MapDisplayName=name, Product=product,
                                  SourceStaticArtLevels=len(levels), SourceMeshPlacements=static_placements,
                                  SourceMaterialVariants=len(material_rows), DiffuseTextureCap=cap, CensusSha256=census_sha, PlanSha256=plan_sha,
                                  Mapkit='tools/mapkit (map-agnostic pipeline)')
    data, json_len = w.encode()
    scene_dir.mkdir(parents=True, exist_ok=True)
    tmp = glb_path.with_suffix('.glb.partial')
    tmp.write_bytes(data)
    os.replace(tmp, glb_path)
    mk_far.record(scene_dir, glb_path, far_rows)
    scene_sha = hashlib.sha256(data).hexdigest()
    uv_path = scene_dir / f'{code.lower()}-{product}.lightmap-uv.bin'
    uv_bytes = lm_floats.tobytes()
    uv_path.write_bytes(uv_bytes)
    uv_sha = hashlib.sha256(uv_bytes).hexdigest()
    write_json(scene_dir / f'{code.lower()}-{product}.lightmap-uv.json', dict(
        schema='mapkit-lightmap-uv/1', SceneSha256=scene_sha, Note='Per (glTF mesh, primitive): float32 lightmap UV pairs in source vertex order '
        '(the same order as the primitive POSITION accessor), from the mesh LightMapCoordinateIndex channel of the exported LOD0. Layout matches '
        'SourceLightmaps Uv + Meshes; Atlas/Nodes/Coefficients come from the BuiltData stage.',
        Uv=dict(File=uv_path.name, Sha256=uv_sha, Floats=len(lm_floats)), Meshes=lm_index))
    summary = OrderedDict(product=product, glb=str(glb_path), sha256=scene_sha, bytes=len(data), json_bytes=json_len,
                          nodes=len(w.doc['nodes']), placements=static_placements, marks=dict(drawn=len({r['mark'] for r in mark_rows}), pieces=len(mark_rows), left_out=marks_left), meshes=len(w.doc['meshes']),
                          source_meshes=len(sources), materials=len(w.doc['materials']), images=len(w.doc.get('images', [])),
                          leaves=leaves, triangles=triangles, texture_cap=cap, app_pixels=pixel_total,
                          bounds_ue_cm=[bounds_min, bounds_max], max_basis_error_cm=max(basis_errors) if basis_errors else None,
                          skipped_placements=dict(skipped), skipped_primitives=dict(prim_skips),
                          mapping=dict(Counter(r['mapping'] for r in mesh_rows)),
                          budgets=dict(triangles=dict(value=triangles, app_cap=APP_TRIANGLES, fits=triangles <= APP_TRIANGLES),
                                       pixels=dict(value=pixel_total, app_cap=APP_PIXELS, fits=pixel_total <= APP_PIXELS),
                                       glb_bytes=dict(value=len(data), app_cap=APP_GLB_BYTES, fits=len(data) <= APP_GLB_BYTES),
                                       json_bytes=dict(value=json_len, app_cap=APP_JSON_BYTES, fits=json_len <= APP_JSON_BYTES),
                                       positions=dict(value=max(max(abs(x) for x in bounds_min), max(abs(x) for x in bounds_max)), app_cap=1_000_000,
                                                      fits=max(max(abs(x) for x in bounds_min), max(abs(x) for x in bounds_max)) <= 1_000_000)),
                          engine_shape_placements=sum(1 for p in placements_out[:static_placements] if index['glb'][logical(p['mesh']).lower()].get('engine_shape')),
                          engine_shape_library=index.get('engine_shapes'),
                          lightmap_uv_floats=len(lm_floats), material_status=dict(Counter(r['status'] for r in material_rows)),
                          alpha_modes=dict(Counter(r['alpha_mode'] for r in material_rows)), untextured_materials=sum(1 for r in material_rows if not r['texture']))
    write_json(scene_dir / f'{code.lower()}-{product}.evidence.json', dict(schema='mapkit-scene-evidence/1', summary=summary,
               placements=placements_out, meshes=mesh_rows, materials=material_rows, images=image_rows, skipped=skipped_rows), indent=None)
    log(json.dumps({k: summary[k] for k in ('product', 'bytes', 'nodes', 'leaves', 'triangles', 'materials', 'images', 'texture_cap', 'app_pixels')}))
    return summary


def assemble_sample(out, map_path, keys, cap_max=384):
    """Assembles only the given plan placements (validation sample) into scene/<code>-sample.glb."""
    code, _ = map_identity(map_path)
    out = Path(out)
    census_path, plan_path = out / 'census' / 'census.json', out / 'plan' / 'placements.json'
    (census, census_sha), (placements, plan_sha) = _read_json_and_sha256(census_path), _read_json_and_sha256(plan_path)
    variants = {v['variant_id']: v for v in read_json(out / 'plan' / 'variants.json')}
    index = index_exports(out, f'map-{code.lower()}-')
    shape_rows, index['engine_shapes'] = library_entries(ENGINE_SHAPE_LIBRARY or out / 'engine-shapes' / 'engine-shapes.json', census)
    for stem, row in shape_rows.items():
        index['glb'].setdefault(stem, row)
    want = {tuple(k) for k in keys}
    rows = [p for p in placements if (p['level'], p['owner'], p['component'], p['instance_index']) in want]
    return build_scene(out, code, map_path, 'sample', rows, census, variants, index, cap_max, None, census_sha, plan_sha)


def sky_size(row, meshes):
    """Half diagonal (cm) of a placement's bounding box in the map; 0 when the census has no bounds."""
    extent, basis = (meshes.get(row['mesh']) or {}).get('BoundsExtentUECm'), row.get('basis')
    if not extent or not basis:
        return 0.0
    return math.hypot(*(math.dist(basis[0], basis[axis + 1]) / 100 * extent[axis] for axis in range(3)))


def sky_products(rows, dome_owner=None, meshes=None):
    """One product per native sky placement: the dome first, then the rest (sun discs, cloud shells). Without an owner the
    largest placement is the dome. The Studio draws all parts with their own depth, so the choice only sets the order."""
    if dome_owner is None:
        if len(rows) < 2:
            return [('sky', rows)] if rows else []
        selected = [max(rows, key=lambda row: sky_size(row, meshes or {}))]
    else:
        selected = [row for row in rows if row['owner'] == dome_owner]
        if len(selected) != 1:
            raise ValueError('--sky-dome-owner must identify exactly one native sky placement')
    additional = [row for row in rows if row is not selected[0]]
    if len(additional) > 16:
        raise ValueError('Sky supports at most 16 additional native placements')
    return [('sky', selected)] + [(f'sky-part-{i:03d}', [row]) for i, row in enumerate(additional, 1)]


def assemble(out, map_path, cap_max=384, display=None, engine_shapes=None, sky_dome_owner=None):
    code, _ = map_identity(map_path)
    out = Path(out)
    census_path, plan_path = out / 'census' / 'census.json', out / 'plan' / 'placements.json'
    (census, census_sha), (placements, plan_sha) = _read_json_and_sha256(census_path), _read_json_and_sha256(plan_path)
    variants = {v['variant_id']: v for v in read_json(out / 'plan' / 'variants.json')}
    index = index_exports(out, f'map-{code.lower()}-')
    shape_rows, index['engine_shapes'] = library_entries(engine_shapes or ENGINE_SHAPE_LIBRARY or out / 'engine-shapes' / 'engine-shapes.json', census)
    for stem, row in shape_rows.items():
        index['glb'].setdefault(stem, row)
    log(f'engine-shape library: {sum(1 for e in index["engine_shapes"] if e["used"])} usable of {len(index["engine_shapes"])}')
    log(f'export index: {len(index["glb"])} meshes, {len(index["json"])} material parameter files, {len(index["png"])} textures, '
        f'{len(index["props"])} property chains, {len(index["failed"])} failed items')
    results = {}
    products = [('world', [p for p in placements if p['cls'] == 'art' and p['include']])]
    products += sky_products([p for p in placements if p['cls'] == 'sky'], sky_dome_owner, census['Meshes'])
    for product, rows in products[1:]:
        log(f'{product}:', ', '.join(f'{p["owner"]} ({sky_size(p, census["Meshes"]) / 100:.0f} m)' for p in rows))
    for product, rows in products:
        if rows:
            results[product] = build_scene(out, code, map_path, product, rows, census, variants, index, cap_max, display, census_sha, plan_sha)
    write_json(out / 'scene' / 'scene-manifest.json', dict(schema='mapkit-scene-manifest/1', map=map_path, code=code, products=results,
                                                         census_sha256=census_sha, plan_sha256=plan_sha, export_jobs=index['jobs'],
                                                         failed_export_items=index['failed']), overwrite=True)
    return results


def clean_cache(out):
    """Deletes this tool's own resized-image cache once the scene GLB exists (the images are embedded in it)."""
    out = Path(out)
    if not (out / 'scene' / 'scene-manifest.json').exists() and not any((out / 'scene').glob('*-sample.glb')):
        raise SystemExit('no assembled scene yet; keeping the cache')
    cache = out / 'assemble-cache'
    if cache.exists():
        size = sum(f.stat().st_size for f in cache.rglob('*') if f.is_file())
        shutil.rmtree(cache)
        log(f'removed {cache} ({size / 1e6:.1f} MB)')
