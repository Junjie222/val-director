"""mapkit decals: the wall marks, signs and ground markings a map projects onto its surfaces, as geometry of the world scene (stdlib only).

The game paints a decal on whatever lies inside its box. Here the triangles inside the box are cut out of the finished surfaces, get their
picture position from the box as the engine does (picture across the box's Z and Y, thrown along X) and lie a few millimetres in front of
the surface they were cut from. A piece keeps the normals, the owner and the baked light position of that surface, so it is lit like it.
Left out and counted: decals without a readable picture, marks that only change how rough or bumpy a surface is, and what lies on
see-through or cut-out surfaces, where a mark would float in the holes."""
import hashlib
import math
import os
import re
from array import array
from collections import Counter
from pathlib import Path

from mk_common import HERE, game_ref_to_logical, log, map_identity, material_item, object_name, read_json, run_native, sha256, write_json
from mk_glb import Glb, gltf_node_to_ue, matmul, quat_matrix

LIFT_CM, LIFT_STEP_CM = .4, .08  # in front of the wall, and between marks that lie on each other
EDGE_ON = .08                    # a surface this close to parallel to the throw shows only a smear of single pixels
BOX_EPS = 1e-4                   # float32 tolerance along the throw axis so surfaces flush with the decal box face are kept
AABB_EPS_CM = 1e-2               # tiny world-space AABB tolerance (cm) so flush surfaces pass the broadphase test
MAX_PIECE_TRIANGLES, MAX_TRIANGLES = 20_000, 300_000
MAP_ENV = Path(os.environ.get('MVM_MAP_ENV') or HERE / 'MapEnv' / 'bin' / 'Release' / 'net10.0' / 'MapEnv.exe')
LIST, UNREADABLE = 'marks.json', 'without a readable picture'
MATERIAL = re.compile(r'ShooterGame/Content/[A-Za-z0-9_/.\-]+\.uasset$')
CORNERS = [(x, y, z) for x in (-1, 1) for y in (-1, 1) for z in (-1, 1)]


def inverse(m):
    """The inverse of an affine row-list matrix, or None when it has no volume."""
    (a, b, c, x), (d, e, f, y), (g, h, i, z) = m[0], m[1], m[2]
    det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g)
    if not math.isfinite(det) or abs(det) < 1e-9:
        return None
    r = [[(e * i - f * h) / det, (c * h - b * i) / det, (b * f - c * e) / det],
         [(f * g - d * i) / det, (a * i - c * g) / det, (c * d - a * f) / det],
         [(d * h - e * g) / det, (b * g - a * h) / det, (a * e - b * d) / det]]
    return [[*row, -(row[0] * x + row[1] * y + row[2] * z)] for row in r] + [[0.0, 0.0, 0.0, 1.0]]


def box(transform, size):
    """World matrix (UE cm) of the unit box -1..1 a decal is thrown through."""
    scale = [s * abs(n) for s, n in zip(transform['Scale3D'], size)]
    return quat_matrix(transform['RotationUEQuat'], transform['TranslationUECm'], scale)


def bounds(matrix, corners=CORNERS):
    points = [[sum(matrix[r][k] * p[k] for k in range(3)) + matrix[r][3] for r in range(3)] for p in corners]
    return [min(p[a] for p in points) for a in range(3)], [max(p[a] for p in points) for a in range(3)]


def meet(a, b):
    return all(a[0][k] <= b[1][k] and b[0][k] <= a[1][k] for k in range(3))


def clip(polygon):
    """The part of a polygon inside the box -1..1. A corner is (x, y, z, ...) with everything after it following along."""
    for axis in range(3):
        limit = 1 + (BOX_EPS if axis == 0 else 0.0)
        for side in (1, -1):
            kept = []
            for n, corner in enumerate(polygon):
                before = polygon[n - 1]
                here, there = limit - side * corner[axis], limit - side * before[axis]
                if (here >= 0) != (there >= 0):
                    t = there / (there - here)
                    kept.append(tuple(p + (q - p) * t for p, q in zip(before, corner)))
                if here >= 0:
                    kept.append(corner)
            polygon = kept
            if len(polygon) < 3:
                return []
    return polygon


def cut(decal, to_decal, surface, lift):
    """The piece of one surface inside a decal's box: (positions, normals, picture places, light places or None, indices), or None.
    surface: world (row-list matrix of its corners), pos, nrm or None, idx, lm or None; everything in UE cm, Z up."""
    pos, nrm, lm, world = surface['pos'], surface['nrm'], surface['lm'], surface['world']
    m = matmul(to_decal, world)
    (a, b, c, x), (d, e, f, y), (g, h, i, z) = m[0], m[1], m[2]
    n = len(pos) // 3
    local = [None] * n
    for v in range(n):
        p, q, r = pos[3 * v], pos[3 * v + 1], pos[3 * v + 2]
        local[v] = (a * p + b * q + c * r + x, d * p + e * q + f * r + y, g * p + h * q + i * r + z)
    turned = inverse(world)
    if turned is None:
        return None
    flip = (world[0][0] * (world[1][1] * world[2][2] - world[1][2] * world[2][1]) - world[0][1] * (world[1][0] * world[2][2] - world[1][2] * world[2][0])
            + world[0][2] * (world[1][0] * world[2][1] - world[1][1] * world[2][0])) < 0
    throw = [decal[r][0] for r in range(3)]
    reach = math.sqrt(sum(v * v for v in throw)) or 1
    out_pos, out_nrm, out_uv, out_lm, out_idx, whole = array('f'), array('f'), array('f'), array('f'), array('I'), {}

    def emit(corner, face):
        at = [sum(decal[r][k] * corner[k] for k in range(3)) + decal[r][3] + face[r] * lift for r in range(3)]
        own = corner[3:6]
        if nrm is not None:  # a normal turns with the inverse, transposed
            own = [sum(turned[k][r] * own[k] for k in range(3)) for r in range(3)]
            length = math.sqrt(sum(v * v for v in own))
            own = [v / length for v in own] if length > 1e-12 else face
        else:
            own = face
        out_pos.extend(at)
        out_nrm.extend(own)
        out_uv.extend((corner[2] * .5 + .5, corner[1] * .5 + .5))
        if lm is not None:
            out_lm.extend(corner[6:8])
        return len(out_pos) // 3 - 1

    idx = surface['idx']
    limits = (1 + BOX_EPS, 1.0, 1.0)
    for t in range(0, len(idx), 3):
        i0, i1, i2 = idx[t], idx[t + 1], idx[t + 2]
        p0, p1, p2 = local[i0], local[i1], local[i2]
        if any(p0[k] > limits[k] and p1[k] > limits[k] and p2[k] > limits[k] or p0[k] < -limits[k] and p1[k] < -limits[k] and p2[k] < -limits[k] for k in range(3)):
            continue
        corners = [[sum(decal[r][k] * p[k] for k in range(3)) for r in range(3)] for p in (p0, p1, p2)]
        u, v = [corners[1][k] - corners[0][k] for k in range(3)], [corners[2][k] - corners[0][k] for k in range(3)]
        face = [u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2], u[0] * v[1] - u[1] * v[0]]
        length = math.sqrt(sum(q * q for q in face))
        if length < 1e-9:
            continue
        face = [q / length for q in face]
        if abs(sum(p * q for p, q in zip(face, throw))) / reach < EDGE_ON:
            continue
        # Which side is the front is what the surface's own normals say; its winding turns over when it is mirrored.
        if nrm is not None:
            mean = [nrm[3 * i0 + k] + nrm[3 * i1 + k] + nrm[3 * i2 + k] for k in range(3)]
            mean = [sum(turned[k][r] * mean[k] for k in range(3)) for r in range(3)]
            front = sum(p * q for p, q in zip(mean, face)) >= 0
        else:
            front = not flip
        if not front:
            face = [-q for q in face]
        polygon = [(*local[k], *((nrm[3 * k], nrm[3 * k + 1], nrm[3 * k + 2]) if nrm is not None else (0, 0, 0)), *((lm[2 * k], lm[2 * k + 1]) if lm is not None else ())) for k in (i0, i1, i2)]
        if all(-limits[axis] <= p[axis] <= limits[axis] for p in (p0, p1, p2) for axis in range(3)):
            facing = tuple(round(q, 3) for q in face)
            made = []
            for k, corner in zip((i0, i1, i2), polygon):
                if (k, facing) not in whole:
                    whole[k, facing] = emit(corner, face)
                made.append(whole[k, facing])
        else:
            made = [emit(corner, face) for corner in clip(polygon)]
        for k in range(1, len(made) - 1):
            out_idx.extend((made[0], made[k], made[k + 1]) if front else (made[0], made[k + 1], made[k]))
    if not out_idx:
        return None
    return out_pos, out_nrm, out_uv, out_lm if lm is not None else None, out_idx


# ---- what a map places
def listing(out, map_path):
    """The decals of every level of the map, read once from the installed game: MapEnv's list."""
    target = out / 'marks' / 'dump'
    if not (target / 'env.json').exists():
        census, n = read_json(out / 'census' / 'census.json'), 1
        if target.exists():
            while target.with_name(f'dump.incomplete-{n}').exists():
                n += 1
            target.rename(target.with_name(f'dump.incomplete-{n}'))
        request = out / 'marks' / 'levels.json'
        write_json(request, dict(schema='mapkit-env-levels/1', map=map_path, levels=[l['Package'] for l in census['Levels'] if not l.get('Error')], classes=['DecalComponent']), overwrite=True)
        code, lines = run_native(MAP_ENV, [request, target], 30)
        (out / 'marks' / 'run.log').write_text('\n'.join(lines), encoding='utf-8')
        if not (target / 'env.json').exists():
            raise SystemExit(f'the wall marks could not be listed (exit {code})')
    document = read_json(target / 'env.json')
    if document.get('Map') != map_path:
        raise SystemExit('the list of wall marks belongs to another map')
    return document


def chosen(document, included):
    """([mark: name, transform, size, order, material, colour], {reason: how many are not shown in the game or cannot be drawn})."""
    marks, left = [], Counter()
    for level in document['Levels']:
        if level['Level'] not in included:
            continue
        for c in level['Components']:
            d, flags = c['Decal'], c.get('OwnerFlags') or {}
            why = ('not shown' if flags.get('bHidden') is True or d.get('Visible') is False or d.get('HiddenInGame') is True else
                   'without a material of the game files' if not MATERIAL.match(d.get('Material') or '') else 'without a place' if not c.get('Transform') else None)
            if why:
                left[why] += 1
                continue
            marks.append(dict(name=f'{c["Owner"]} / {c["Export"]}', level=level['Level'], transform=c['Transform'], size=d['SizeUECm'], order=int(d.get('SortOrder') or 0),
                              material=d['Material'], colour=d.get('Colour')))
    return marks, dict(left)


CHANNEL = re.compile(r'(?:_|(?<=[a-z]))([RGBA])(?=(?:Additive)?(?:_Damage)?(?:_MI\d*)?$)')


def look(package, index, materials):
    """({colour, mask, tint, strength, max, notes}, None) for a mark's material, or (None, why it cannot be drawn).
    Two kinds are in use: a picture of its own (Diffuse) with its alpha as cover, and one plain colour (color) whose cover is one channel of a
    picture that holds up to four masks (RGBA). Which channel the game keeps only in the compiled shader; its artists name every such
    material after it (Grunge_M3_G_MI), and that name decides here. A name without one means the first (best guess)."""
    row = materials.resolve(package)
    stem = row['package'][:-7].lower()
    entry = index['json'].get(stem)
    if entry is None or row['status'] != 'ok':
        return None, 'its material could not be read'
    if row['domain'] != 'MD_DeferredDecal':
        return None, f'its material is no mark ({row["domain"]})'
    if row['blend'] in ('BLEND_Additive', 'BLEND_Emissive', 'BLEND_Modulate', 'BLEND_AlphaHoldout'):
        return None, 'it only adds or takes light'
    document = read_json(entry['path'])
    textures, colours = document.get('Textures') or {}, (document.get('Parameters') or {}).get('Colors') or {}
    tint = next((colours[k] for k in ('Color', 'color', 'Tint') if k in colours), None) or {}
    notes, linear = [], [max(0.0, min(1.0, float(tint.get(c, 1)))) for c in 'RGB']
    strength = max(0.0, min(1.0, float(tint.get('A', 1))))

    def png(key):
        found = index['png'].get(game_ref_to_logical(textures[key]).lower()) if textures.get(key) else None
        return found and found['path']
    colour, mask = png('Diffuse') or png('PM_Diffuse'), None
    if colour is None:
        packed = png('RGBA')
        if packed is None:
            return None, 'its picture was not exported'
        channel = CHANNEL.search(row['name'])
        if channel is None:
            notes.append('the first of its masks (its name says none)')
        mask = dict(png=packed, channel=channel[1] if channel else 'R', srgb=(document.get('TextureSrgb') or {}).get('RGBA', True) is not False)
    return dict(colour=colour, mask=mask, tint=linear, strength=strength, max=1024 if colour else 512, notes=notes), None


def marks(out, map_path):
    """The stage: lists the map's marks, reads their materials and makes one picture per material. Writes <out>/marks/marks.json."""
    from mk_assemble import Materials
    from mk_backdrop import index_folder, run_job
    from mk_materials import textool
    from mk_plan import classify_levels
    out, listed = Path(out), Path(out) / 'marks' / LIST
    if listed.exists():
        return read_json(listed)
    code, _ = map_identity(map_path)
    census = read_json(out / 'census' / 'census.json')
    included = {level['Package'] for level, row in zip(census['Levels'], classify_levels(census, code)) if row[2]}
    found, left = chosen(listing(out, map_path), included)
    wanted, looks, problems = sorted({m['material'] for m in found}), {}, {}
    index = dict(glb={}, json={}, png={}, props={}, failed={}, passed=set())
    if wanted:
        index_folder(run_job(out, code, [material_item(m) for m in wanted], stage='marks',
                             purpose=f'mapkit wall marks of {code}: their materials and pictures. Private, offline, read-only.'), index)
    materials, items = Materials(index), []
    for package in wanted:
        picture, why = look(package, index, materials)
        if why:
            problems[package] = why
        else:
            items.append(dict(picture, key=package, dst=str(out / 'marks' / 'pictures' / (hashlib.sha256(package.encode()).hexdigest()[:16] + '.png'))))
    made = textool('mark', items, out / 'marks', 'pictures') if items else {}
    for item in items:
        row = made.get(item['key']) or {}
        if row.get('Error') or not row.get('Dst'):
            problems[item['key']] = 'its picture could not be made: ' + str(row.get('Error'))
        elif not row['MostCover']:
            problems[item['key']] = 'its picture is empty'
        else:
            looks[item['key']] = dict(png=row['Dst'], sha256=row['Sha256'], size=row['Size'], mean_cover=row['MeanCover'], notes=item['notes'])
    document = dict(schema='mapkit-marks/1', map=map_path, marks=[m for m in found if m['material'] in looks], looks=looks, problems=problems,
                    left_out=dict(left, **({UNREADABLE: n} if (n := sum(m['material'] in problems for m in found)) else {})))
    write_json(listed, document)
    log('marks:', len(document['marks']), 'with', len(looks), 'pictures; left out:', document['left_out'])
    return document


def ready(out):
    path = Path(out) / 'marks' / LIST
    return read_json(path) if path.is_file() else None


def pixels(document):
    """What the marks' pictures take of the app's picture budget."""
    return sum(w * h for w, h in (look['size'] for look in document['looks'].values())) if document else 0


def add(writer, document, placements, lm_floats, lm_index):
    """Puts the prepared marks into the scene being written. Returns (evidence rows, {reason: marks left out})."""
    if not document or not document['marks']:
        return [], dict(document['left_out']) if document else {}
    doc, material, images = writer.doc, {}, {}
    taken = {m['name'] for m in doc['materials']}
    for package, look in document['looks'].items():
        if look['sha256'] not in images:
            data = Path(look['png']).read_bytes()
            if hashlib.sha256(data).hexdigest() != look['sha256']:
                raise SystemExit('a prepared mark picture changed: ' + look['png'])
            doc['textures'].append(dict(source=writer.image(data, 'mark ' + object_name(package)), sampler=0))
            images[look['sha256']] = len(doc['textures']) - 1
        name, n = 'mark ' + object_name(package), 1
        while name in taken:
            n += 1
            name = f'mark {object_name(package)} {n}'
        taken.add(name)
        doc['materials'].append(dict(name=name, alphaMode='BLEND', doubleSided=True, extras=dict(mvmDecal=True, mvmMarkMaterial=package),
                                     pbrMetallicRoughness=dict(baseColorFactor=[1, 1, 1, 1], metallicFactor=0, roughnessFactor=1,
                                                               baseColorTexture=dict(index=images[look['sha256']], texCoord=0))))
        material[package] = len(doc['materials']) - 1
    rows, left = stick(writer, [dict(name=m['name'], box=box(m['transform'], m['size']), order=m['order'], material=material[m['material']]) for m in document['marks']],
                       placements, lm_floats, lm_index)
    return rows, dict(Counter(document['left_out']) + Counter(left))


# ---- the scene being written
class Surfaces:
    """What a finished scene offers a mark to lie on: its solid surfaces, read back from the writer when one is needed."""
    KEPT = 256

    def __init__(self, writer, placements, lm_floats, lm_index):
        self.doc, self.glb, self.placements, self.read = writer.doc, Glb.__new__(Glb), placements, {}
        self.glb.doc, self.glb.blob = writer.doc, memoryview(writer.bin)
        self.light = {(int(mesh), prim): lm_floats[off:off + 2 * n] for mesh, rows in lm_index.items() for prim, off, n in rows}
        self.rows, self.skipped = [], {}
        for number, row in enumerate(placements):
            node = self.doc['nodes'][row['node']]
            world = gltf_node_to_ue(node['matrix'])
            for prim, q in enumerate(self.doc['meshes'][node['mesh']]['primitives']):
                material = self.doc['materials'][q['material']] if q.get('material') is not None else {}
                why = 'see-through or cut-out' if material.get('alphaMode', 'OPAQUE') != 'OPAQUE' else None
                if why:
                    self.skipped[why] = self.skipped.get(why, 0) + 1
                    continue
                low, high = (self.doc['accessors'][q['attributes']['POSITION']][k] for k in ('min', 'max'))
                corners = [(x * 100, y * 100, z * 100) for x in (low[0], high[0]) for y in (low[2], high[2]) for z in (low[1], high[1])]
                self.rows.append((bounds(world, corners), number, node['mesh'], prim, world))

    def close(self):
        self.read = {}
        self.glb.blob.release()

    def surface(self, mesh, prim, world):
        """The corners in UE centimetres: glTF keeps metres and Y up."""
        key = (mesh, prim)
        if key not in self.read:
            if len(self.read) >= self.KEPT:
                self.read.pop(next(iter(self.read)))
            q = self.doc['meshes'][mesh]['primitives'][prim]
            _, _, pos = self.glb.accessor(q['attributes']['POSITION'])
            nrm = swapped(self.glb.accessor(q['attributes']['NORMAL'])[2], 1) if 'NORMAL' in q['attributes'] else None
            _, _, idx = self.glb.accessor(q['indices'])
            self.read[key] = dict(pos=swapped(pos, 100), nrm=nrm, idx=idx, lm=self.light.get(key))
        return dict(self.read[key], world=world)


def swapped(values, scale):
    out = array('f', bytes(len(values) * 4))
    out[0::3], out[1::3], out[2::3] = (array('f', (v * scale for v in values[k::3])) for k in (0, 2, 1))
    return out


def stick(writer, marks, placements, lm_floats, lm_index):
    """Lays marks onto the finished scene as nodes of their own. marks: name, box (world matrix), order, material (index in the scene).
    Returns ([row for the evidence], {reason: marks left out})."""
    surfaces, cuts, left, total = Surfaces(writer, placements, lm_floats, lm_index), [], {}, 0
    for step, mark in enumerate(sorted(marks, key=lambda m: (m['order'], m['name']))):
        back = inverse(mark['box'])
        if back is None:
            left['a box without volume'] = left.get('a box without volume', 0) + 1
            continue
        lo, hi = bounds(mark['box'])
        reach, found, count = ([v - AABB_EPS_CM for v in lo], [v + AABB_EPS_CM for v in hi]), [], 0
        for area, number, mesh, prim, world in surfaces.rows:
            if not meet(area, reach):
                continue
            piece = cut(mark['box'], back, surfaces.surface(mesh, prim, world), LIFT_CM + LIFT_STEP_CM * (step % 5))
            if piece:
                found.append((number, piece))
                count += len(piece[4]) // 3
        why = ('nothing solid inside its box' if not found else 'too many triangles inside its box' if count > MAX_PIECE_TRIANGLES else
               'the map has as many marks as it may' if total + count > MAX_TRIANGLES else None)
        if why:
            left[why] = left.get(why, 0) + 1
            continue
        total += count
        cuts.append((mark, found))
    surfaces.close()
    doc, rows = writer.doc, []
    for mark, found in cuts:
        middle = [round(mark['box'][r][3], 2) for r in range(3)]  # small numbers around the mark keep single precision fine
        for number, (pos, nrm, uv, lm, idx) in found:
            of, node = placements[number], doc['nodes'][placements[number]['node']]
            near = array('f', bytes(len(pos) * 4))
            near[0::3], near[1::3], near[2::3] = (array('f', ((v - middle[k]) * .01 for v in pos[k::3])) for k in (0, 2, 1))
            attributes = dict(POSITION=writer.floats(near, 'VEC3', bounds=True), NORMAL=writer.floats(swapped(nrm, 1), 'VEC3'), TEXCOORD_0=writer.floats(uv, 'VEC2'))
            mesh = len(doc['meshes'])
            doc['meshes'].append(dict(name=f'mapkit mark {len(rows)}', primitives=[dict(attributes=attributes, indices=writer.indices(idx), material=mark['material'], mode=4)]))
            if lm is not None:
                lm_index[str(mesh)] = [[0, len(lm_floats), len(lm) // 2]]
                lm_floats.extend(lm)
            extras = {k: v for k, v in node['extras'].items() if k != 'mvmMeshOriginUECm'}
            doc['nodes'].append(dict(name=f'{mark["name"]} on {node["name"]}', mesh=mesh, extras=dict(extras, mvmMark=mark['name']),
                                     matrix=[1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, middle[0] * .01, middle[2] * .01, middle[1] * .01, 1]))
            doc['scenes'][0]['nodes'].append(len(doc['nodes']) - 1)
            rows.append(dict({k: v for k, v in of.items() if k != 'materials'}, node=len(doc['nodes']) - 1, mark=mark['name'], triangles=len(idx) // 3))
    return rows, left
