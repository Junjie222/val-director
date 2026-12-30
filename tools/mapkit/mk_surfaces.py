"""mapkit surfaces: light glows, water, mist and holograms, each drawn by the small shader the game itself draws it with (stdlib only).

    surfaces   census -> MapEnv (placements, materials, compiled shaders) -> AgentAssetExport (meshes, pictures) -> <out>/surfaces/pack/

No picture shows what these look like, so the world scene leaves them out. Here their shader is translated to the app's own language
(mk_shader), its numbers are worked out for the material (mk_surface_values), and every buffer and picture it reads is named, so the app
can fill it. A surface with anything unknown is left out and counted with the reason: drawing it could be wrong. What is made stays in the
prepared map on the same PC."""
import base64
import hashlib
import json
import math
import re
import shutil
import struct
from array import array
from collections import Counter
from pathlib import Path

from mk_backdrop import VISTA_MESH, index_folder, run_job
from mk_common import game_ref_to_logical, log, map_identity, object_name, progress, read_json, run_native, sha256, write_json
from mk_decals import MAP_ENV
from mk_glb import Glb, matmul, quat_matrix, transpose
from mk_plan import EXPORTABLE, effect_surfaces, effective_materials
from mk_shader import Unknown, pair, resource_table
from mk_surface_values import Values

SCHEMA = 'mvm-map-surfaces-1'
CUSTOM_VALUES = 36
BLENDS = {'BLEND_Translucent': 'translucent', 'BLEND_TranslucentGreyTransmittance': 'translucent', 'BLEND_Additive': 'additive', 'BLEND_AlphaComposite': 'premultiplied'}
# What the app fills: rows of the game's own buffers whose meaning is known. A shader that reads another row is not drawn.
VIEW_ROWS = {*range(0, 4), *range(32, 36), *range(44, 48), 80, 81, 82, 83, 84, 87, 88, 89, 90, 91, 92, 144, 145, 152, *range(196, 201)}
TIME_ROWS = set()
PRIMITIVE_ROWS = {0, 1, 2, 3, 4, 5, 22, 23, 36, 37, *range(39, 48), 50}
FOG_ROWS = {1, 3, 4, 5}
MESH_ROWS = {0, 1}
BUFFERS = {'View': ('view', VIEW_ROWS | TIME_ROWS), 'Primitive': ('primitive', PRIMITIVE_ROWS), 'MobileBasePass': ('fog', FOG_ROWS), 'LocalVF': ('mesh', MESH_ROWS), 'Material': ('material', None)}
SHAPES = {'texture2d': 2, 'texture3d': 3}


# ---- materials
class Materials:
    """What MapEnv wrote about each material: its own values over those of the materials it is made from."""

    def __init__(self, folder, document):
        self.folder, self.files, self.read, self.why = Path(folder), {}, {}, {}
        for row in document.get('Surfaces') or []:
            self.files[row['Package'].lower()] = row['File']
        for row in document.get('Errors') or []:
            if row.get('Surface'):
                self.why[row['Surface'].lower()] = row['Error']

    def one(self, package):
        key = package.lower()
        if key not in self.files:
            raise Unknown('material that cannot be read')
        if key not in self.read:
            self.read[key] = read_json(self.folder / self.files[key])
        return self.read[key]

    def chain(self, package):
        """The material and what it is made from, the material itself first."""
        rows, at = [], package
        while at and len(rows) < 16:
            rows.append(self.one(at))
            at = rows[-1].get('Parent')
        if at or rows[-1]['Class'] != 'Material':
            raise Unknown('material without its base')
        return rows


def number(value):
    if isinstance(value, dict):
        return [float(value[k]) for k in ('R', 'G', 'B', 'A')]
    return [float(value)]


def merged(chain):
    """({parameter: [numbers]}, {parameter: picture package}) with what the material itself sets last."""
    numbers, pictures = {}, {}
    for row in reversed(chain):
        own = row['Object'].get('Properties') or {}
        switches = (own.get('StaticParametersRuntime') or {}).get('StaticSwitchParameters') or []
        for rows, key in ((own.get('ScalarParameterValues') or [], 'ParameterValue'), (own.get('VectorParameterValues') or [], 'ParameterValue'), ([s for s in switches if s.get('bOverride')], 'Value')):
            for p in rows:
                if p['ParameterInfo'].get('Association', 'GlobalParameter').rsplit(':', 1)[-1] == 'GlobalParameter':
                    numbers[p['ParameterInfo']['Name']] = number(p[key])
        for p in own.get('TextureParameterValues') or []:
            pictures[p['ParameterInfo']['Name']] = game_ref_to_logical((p.get('ParameterValue') or {}).get('ObjectPath'))
    return numbers, pictures


def setting(chain, name, otherwise=None):
    """A base property: what the nearest material overrides, else what the base itself has."""
    for row in chain:
        own = row['Object'].get('Properties') or {}
        found = own.get(name) if row['Class'] == 'Material' else (own.get('BasePropertyOverrides') or {}).get(name)
        if found is not None:
            return found
    return otherwise


def texture_rows(uniform):
    """The pictures a material's buffer hands over, in the order of its places: two places each, the picture and its sampler."""
    kinds = uniform.get('UniformTextureParameters') or []
    if uniform.get('UniformExternalTextureParameters') or uniform.get('VTStacks') or any(kinds[5:]):
        raise Unknown('kind of picture')
    rows = [(row, kind) for kind, listed in enumerate(kinds) for row in listed]
    places = (uniform.get('UniformBufferLayoutInitializer') or {}).get('Resources') or []
    if len(places) != 2 * len(rows) + 2:  # the last two are the wrapping and the clamping sampler every material may use
        raise Unknown('list of pictures')
    return rows


def used_rows(shader, stage, slot):
    """The rows of one buffer the shader reads."""
    text = shader.glsl.split('void shade()', 1)[1]
    found = set(re.findall(r'\b%scb%d\[([^\]]*)\]' % (stage, slot), text))
    return {int(x) if x.isdigit() else None for x in found}


def read_shader(drawn):
    """One translated program: the texts, what fills each buffer, and where each picture comes from ('Material' ones by their place)."""
    vertex, pixel = pair(drawn['Vertex']['Text'], drawn['Pixel']['Text'])
    buffers, slots, moves = [], [], False
    for shader, stage, source in ((vertex, 'v', drawn['Vertex']), (pixel, 'p', drawn['Pixel'])):
        names = {b['Slot']: b['Name'] for b in source['Buffers']}
        for slot, rows in sorted(shader.buffers.items()):
            name = names.get(slot, '')
            kind, known = BUFFERS.get(name) or (None, None)
            used = used_rows(shader, stage, slot)
            if kind is None:
                raise Unknown('buffer ' + (name or 'without a name'))
            if known is not None and not used <= known:
                raise Unknown('%s row %s' % (name, ', '.join(sorted(str(r) for r in used - known))))
            moves = moves or name == 'View' and bool(used & TIME_ROWS)
            buffers.append(dict(block='%sB%d' % (stage, slot), kind=kind, rows=rows))
        table = resource_table(bytes.fromhex(source['Resources']))
        for (texture, sampler), shape in sorted(shader.pictures.items(), key=str):
            row = dict(name='%st%d_%s' % (stage, texture, 'x' if sampler is None else sampler), dimensions=SHAPES.get(shape, 1))
            origin, place = table['t'].get(texture, (None, None))
            given = names.get(origin)
            by, at = table['s'].get(sampler, (None, None)) if sampler is not None else (None, None)
            if given == 'Material' and shape == 'texture2d':
                if names.get(by) != 'Material' and sampler is not None:
                    raise Unknown('sampler of ' + str(names.get(by)))
                row.update(kind='picture', place=place, sampler=at)
            else:
                kind = GIVEN.get((given, place, shape))
                if kind is None:
                    raise Unknown('picture %s %s (%s)' % (given, place, shape))
                row['kind'] = kind
            slots.append(row)
    return dict(vertex=vertex.glsl, pixel=pixel.glsl, buffers=buffers, slots=slots, moves=moves)


# Pictures that come from the frame or the mesh: (buffer, its place, shape) -> what the app puts there.
GIVEN = {('MobileBasePass', 24, 'texture2d'): 'depth', ('LocalVF', 1, 'buffer'): 'textureCoordinates', ('LocalVF', 2, 'buffer'): 'tangents', ('LocalVF', 3, 'buffer'): 'vertexColours',
         ('View', 0, 'texture3d'): 'noVolumetricFog'}


# ---- meshes
def corners(glb, sections, slots):
    """(corner numbers, triangle numbers, [(material slot, first, count)], texture coordinate sets, has colours) in the game's own axes, cm."""
    primitives = glb.doc['meshes'][0]['primitives']
    names = [glb.doc['materials'][p['material']]['name'] if p.get('material') is not None else None for p in primitives]
    counts = [glb.doc['accessors'][p['indices']]['count'] for p in primitives]
    in_order = len(primitives) == len(sections) and all(n == 3 * s['NumTriangles'] for n, s in zip(counts, sections))
    node = next((n for n in glb.doc.get('nodes', []) if n.get('mesh') == 0), {})
    move = node.get('translation') or [0, 0, 0]
    if {'matrix', 'rotation', 'scale'} & node.keys():
        raise Unknown('turned mesh')
    sets = min(sum(1 for k in range(8) if 'TEXCOORD_%d' % k in p['attributes']) for p in primitives)
    coloured = all('COLOR_0' in p['attributes'] for p in primitives)
    if not sets or any('NORMAL' not in p['attributes'] for p in primitives):
        raise Unknown('mesh without texture coordinates or normals')
    out, triangles, parts, start = array('f'), array('I'), [], 0
    for i, p in enumerate(primitives):
        if p.get('mode', 4) != 4:
            raise Unknown('mesh that is not triangles')
        if in_order:
            slot = sections[i]['MaterialIndex']
        else:
            match = [s['Index'] for s in slots if s.get('Material') and object_name(s['Material']) == names[i]]
            if len(match) != 1:
                raise Unknown('mesh part without a material')
            slot = match[0]
        a = p['attributes']
        n, _, pos = glb.accessor(a['POSITION'])
        nrm = glb.accessor(a['NORMAL'])[2]
        tan = glb.accessor(a['TANGENT'])[2] if 'TANGENT' in a else None
        uvs = [glb.accessor(a['TEXCOORD_%d' % k])[2] for k in range(sets)]
        col = None
        if coloured:
            _, width, col = glb.accessor(a['COLOR_0'])
            full = {'B': 255.0, 'H': 65535.0}.get(col.typecode, 1.0)
        idx = glb.accessor(p['indices'])[2]
        side = handedness(pos, nrm, tan, uvs[0], idx) if tan else [1.0] * n
        for v in range(n):
            x, y, z = (pos[3 * v + k] + move[k] for k in range(3))
            out.extend((x * 100, z * 100, y * 100))
            out.extend((tan[4 * v], tan[4 * v + 2], tan[4 * v + 1]) if tan else (1.0, 0.0, 0.0))
            out.extend((nrm[3 * v], nrm[3 * v + 2], nrm[3 * v + 1], side[v]))
            for uv in uvs:
                out.extend(uv[2 * v:2 * v + 2])
            if col is not None:
                out.extend([col[width * v + k] / full if k < width else 1.0 for k in range(4)])
        first = len(triangles)
        triangles.extend(start + i for i in idx)
        parts.append((slot, first, len(idx)))
        start += n
    if not all(math.isfinite(v) for v in out):
        raise Unknown('mesh with broken numbers')
    return out, triangles, parts, sets, coloured


def handedness(pos, nrm, tan, uv, idx):
    """To which side a corner's third axis points, from the texture coordinates themselves: the exporter writes the same for every corner."""
    total = [0.0] * (len(pos) // 3)
    for t in range(0, len(idx) - 2, 3):
        a, b, c = idx[t:t + 3]
        e1, e2 = ([pos[3 * q + k] - pos[3 * a + k] for k in (0, 2, 1)] for q in (b, c))
        (u1, v1), (u2, v2) = ((uv[2 * q] - uv[2 * a], uv[2 * q + 1] - uv[2 * a + 1]) for q in (b, c))
        turn = u1 * v2 - u2 * v1
        if abs(turn) < 1e-12:
            continue
        down = [(u1 * y - u2 * x) / turn for x, y in zip(e1, e2)]  # where v grows
        for q in (a, b, c):
            n, s = (nrm[3 * q], nrm[3 * q + 2], nrm[3 * q + 1]), (tan[4 * q], tan[4 * q + 2], tan[4 * q + 1])
            cross = (n[1] * s[2] - n[2] * s[1], n[2] * s[0] - n[0] * s[2], n[0] * s[1] - n[1] * s[0])
            total[q] += sum(x * y for x, y in zip(cross, down))
    return [(1.0 if t > 0 else -1.0) if t else (1.0 if tan[4 * v + 3] >= 0 else -1.0) for v, t in enumerate(total)]


# ---- pictures
def png_size(path):
    with open(path, 'rb') as f:
        head = f.read(24)
    if head[:8] != b'\x89PNG\r\n\x1a\n':
        raise Unknown('picture file')
    return struct.unpack('>II', head[16:24])


def picture_facts(folder_rows, package):
    """How the game reads this picture: {srgb, clamp_u, clamp_v, nearest} from its own settings; what is not set there is the engine's default."""
    own = folder_rows.get(package[:-7].lower())
    if own is None:
        raise Unknown('picture without its settings')
    ends = [str(own.get(k) or 'TA_Wrap').rsplit(':', 1)[-1] for k in ('AddressX', 'AddressY')]
    if any(e not in ('TA_Wrap', 'TA_Clamp') for e in ends):
        raise Unknown('mirrored picture')
    return dict(srgb=own.get('SRGB', True) is not False, clamp_u=ends[0] == 'TA_Clamp', clamp_v=ends[1] == 'TA_Clamp', nearest=str(own.get('Filter') or '').endswith('TF_Nearest'))


def settings_of(folder):
    """{picture package without its ending: its own settings} from one export run."""
    found = {}
    root = Path(folder) / 'metadata'
    for path in root.rglob('*.json') if root.is_dir() else ():
        doc = read_json(path)
        own = doc.get('Properties') if isinstance(doc.get('Properties'), dict) else doc
        found.setdefault(path.relative_to(root).as_posix().split('--', 1)[0].lower(), own)
    return found


# ---- the stage
def listing(out, map_path, levels, materials):
    """What MapEnv finds in the installed game for these levels and materials; read once."""
    target, request = out / 'surfaces' / 'dump', out / 'surfaces' / 'levels.json'
    if not (target / 'env.json').exists():
        if target.exists():
            n = 1
            while target.with_name(f'dump.incomplete-{n}').exists():
                n += 1
            target.rename(target.with_name(f'dump.incomplete-{n}'))
        write_json(request, dict(schema='mapkit-env-levels/1', map=map_path, levels=levels, classes=['StaticMeshComponent', 'InstancedStaticMeshComponent', 'HierarchicalInstancedStaticMeshComponent'],
                                 surfaces=materials), overwrite=True)
        code, lines = run_native(MAP_ENV, [request, target], 30)
        (out / 'surfaces' / 'run.log').write_text('\n'.join(lines), encoding='utf-8')
        if not (target / 'env.json').exists():
            raise SystemExit(f'the effect surfaces could not be read (exit {code})')
    document = read_json(target / 'env.json')
    if document.get('Map') != map_path:
        raise SystemExit('the list of effect surfaces belongs to another map')
    return document


def looks_of(materials, wanted):
    """({material: what draws it}, {material: why it is not drawn}); the shader text is shared by every material that uses it."""
    looks, why, programs = {}, {}, {}
    for package in wanted:
        try:
            chain = materials.chain(package)
            at = next((row for row in chain if row.get('Drawn')), None)
            if at is None:
                raise Unknown('shader: ' + str(next((row['NotDrawn'] for row in chain if row.get('NotDrawn')), 'none')))
            blend = str(setting(chain, 'BlendMode', 'BLEND_Opaque')).rsplit(':', 1)[-1]
            if blend not in BLENDS:
                raise Unknown('mixing ' + blend)
            key = at['Package'].lower()
            if key not in programs:
                try:
                    programs[key] = read_shader(at['Drawn'])
                except Unknown as error:
                    programs[key] = error
            if isinstance(programs[key], Unknown):
                raise programs[key]
            numbers, chosen = merged(chain)
            uniform, base = at['Drawn']['Values'], chain[-1]['Object']
            known = [game_ref_to_logical((t or {}).get('ObjectPath')) if isinstance(t, dict) else None for t in (base.get('CachedExpressionData') or {}).get('ReferencedTextures') or []]
            pictures = {}
            if any(s['kind'] == 'picture' for s in programs[key]['slots']):
                rows = texture_rows(uniform)
                for slot in programs[key]['slots']:
                    if slot['kind'] != 'picture':
                        continue
                    if slot['place'] % 2 or slot['place'] // 2 >= len(rows) or rows[slot['place'] // 2][1] != 0:
                        raise Unknown('place of a picture')
                    row = rows[slot['place'] // 2][0]
                    name, index = row['ParameterInfo']['Name'], row['TextureIndex']
                    package_of = chosen.get(name) if name != 'None' else None
                    package_of = package_of or (known[index] if 0 <= index < len(known) else None)
                    if not package_of:
                        raise Unknown('picture without a name')
                    sampler = slot['sampler']
                    if sampler is not None and sampler not in (slot['place'] + 1, 2 * len(rows), 2 * len(rows) + 1):
                        # Another picture's sampler: the same settings unless the game says otherwise, which is not known here.
                        raise Unknown('sampler of another picture')
                    pictures[slot['name']] = (package_of, None if sampler is None or sampler == slot['place'] + 1 else 'wrap' if sampler == 2 * len(rows) else 'clamp')
            looks[package] = dict(program=key, uniform=uniform, numbers=numbers, known=known, pictures=pictures, blend=BLENDS[blend], two_sided=bool(setting(chain, 'TwoSided', False)),
                                  hidden_by_solid=not (base.get('Properties') or {}).get('bDisableDepthTest'), order=int(setting(chain, 'SortPriorityOffset', 0) or 0))
        except (Unknown, KeyError, TypeError, ValueError, IndexError, OSError, struct.error) as error:
            why[package] = str(error) if isinstance(error, Unknown) else 'material that cannot be read'
    return looks, why, {k: v for k, v in programs.items() if not isinstance(v, Unknown)}


def surfaces(out, map_path):
    out = Path(out)
    code, _ = map_identity(map_path)
    target = out / 'surfaces'
    if (target / 'verification.json').exists():
        log('surfaces exist:', target)
        return read_json(target / 'verification.json')
    census = read_json(out / 'census' / 'census.json')
    if census.get('Map') != map_path:
        raise SystemExit('census belongs to another map')
    target.mkdir(parents=True, exist_ok=True)
    chosen = [(c, n, kind) for c, n, kind in effect_surfaces(census, code)]
    index = dict(glb={}, json={}, png={}, props={}, passed=set(), failed={}, jobs=[])
    facts, left, drawn, shown = {}, Counter(), Counter(), []
    document, materials = None, None
    if chosen:
        progress('Reading water, light and mist')
        names = sorted({m for c, _, _ in chosen for m in effective_materials(c, census['Meshes'][c['Mesh']])[0] if m})
        document = listing(out, map_path, sorted({c['Level'] for c, _, _ in chosen}), names)
        materials = Materials(target / 'dump', document)
        looks, why, programs = looks_of(materials, names)
        paints = {(level['Level'], c['Owner'], c['Export']): c.get('Paint') or {} for level in document['Levels'] for c in level['Components']}

        def fetch(items, purpose):
            items = [i for i in items if i['path'].lower() not in {p.lower() for p in index['passed']} and i['path'] not in index['failed']]
            for at in range(0, len(items), 200):
                folder = run_job(out, code, items[at:at + 200], 'surfaces', f'mapkit effect surfaces for {code}: {purpose}. Private, offline, read-only.')
                index_folder(folder, index)
                facts.update(settings_of(folder))
        fetch([dict(kind='static_mesh', path=m, materials=False, materialProperties=False) for m in sorted({c['Mesh'] for c, _, _ in chosen})], 'meshes')
        used = sorted({p for look in looks.values() for p, _ in look['pictures'].values()})
        fetch([dict(kind='texture', path=p, metadata=True) for p in used if p.startswith(EXPORTABLE)], 'pictures')
        engine = [p for p in used if re.fullmatch(r'Engine/Content/EngineMaterials/(BaseFlattenNormalMap|DefaultDiffuse)\.uasset', p)]
        fetch([dict(kind='texture', path=p, metadata=True) for p in engine], "the engine's own pictures")
    pack = target / 'pack'
    if pack.exists():
        shutil.rmtree(pack)  # an unfinished run of this stage; nothing else writes here
    pack.mkdir(parents=True)
    files = {}

    def keep(data, ending):
        digest = hashlib.sha256(data).hexdigest()
        name = digest[:20] + ending
        if name not in files:
            (pack / name).write_bytes(data)
            files[name] = digest
        return dict(file=name, sha256=digest)

    # ---- looks and their programs
    shader_rows, shader_at, look_rows, look_at, sizes = [], {}, [], {}, {}

    def look(package):
        """The place of a material's look in the list; Unknown when it cannot be drawn."""
        if package in look_at:
            if isinstance(look_at[package], Unknown):
                raise look_at[package]
            return look_at[package]
        try:
            if package not in looks:
                raise Unknown(why.get(package, 'material that cannot be read'))
            row = looks[package]
            pictures, places = [], {}
            for slot, (picture, forced) in sorted(row['pictures'].items()):
                found = index['png'].get(picture[:-7].lower())
                if not found:
                    raise Unknown('picture that cannot be exported')
                how = picture_facts(facts, picture)
                if forced:
                    how.update(clamp_u=forced == 'clamp', clamp_v=forced == 'clamp')
                entry = dict(keep(Path(found['path']).read_bytes(), '.png'), **how)
                if entry not in pictures:
                    pictures.append(entry)
                places[slot] = pictures.index(entry)
            if len(pictures) > 16:
                raise Unknown('number of pictures')

            def size_of(i):
                if i not in sizes:
                    found = index['png'].get((row['known'][i] or '')[:-7].lower()) if 0 <= i < len(row['known']) else None
                    sizes[i] = png_size(found['path']) if found else None
                return sizes[i]
            sizes.clear()
            numbers = Values(row['uniform'], row['numbers'], size_of).buffer()
            program = programs[row['program']]
            needed = max([4 * b['rows'] for b in program['buffers'] if b['kind'] == 'material'], default=0)
            if len(numbers) < needed or not all(math.isfinite(v) for v in numbers):
                raise Unknown('size of its values')
            # The place of a picture in the look belongs to the program, so two looks share one only when it fits both.
            slots = [dict(name=s['name'], kind=s['kind'], dimensions=s['dimensions'], **(dict(picture=places[s['name']]) if s['kind'] == 'picture' else {})) for s in program['slots']]
            key = (row['program'], json.dumps(slots))
            if key not in shader_at:
                v, p = keep(program['vertex'].encode(), '.vert'), keep(program['pixel'].encode(), '.frag')
                entry = dict(vertex=v['file'], vertex_sha256=v['sha256'], pixel=p['file'], pixel_sha256=p['sha256'], moves=program['moves'], buffers=program['buffers'], slots=slots)
                if entry not in shader_rows:
                    shader_rows.append(entry)
                shader_at[key] = shader_rows.index(entry)
            look_at[package] = len(look_rows)
            look_rows.append(dict(name=object_name(package), shader=shader_at[key], blend=row['blend'], two_sided=row['two_sided'], hidden_by_solid=row['hidden_by_solid'],
                                  values=base64.b64encode(struct.pack('<%df' % len(numbers), *numbers)).decode(), pictures=pictures))
        except (Unknown, OverflowError) as error:
            look_at[package] = error if isinstance(error, Unknown) else Unknown('size of its values')
            raise look_at[package] from None
        return look_at[package]

    mesh_rows, mesh_at = [], {}

    def mesh(package):
        if package not in mesh_at:
            try:
                found, facts_of = index['glb'].get(package[:-7].lower()), census['Meshes'][package]
                if not found:
                    raise Unknown('mesh that cannot be exported')
                numbers, triangles, parts, sets, coloured = corners(Glb.read(found['path']), facts_of.get('Sections') or [], facts_of.get('Slots') or [])
                stride = 10 + 2 * sets + (4 if coloured else 0)
                row = dict(vertices=len(numbers) // stride, indices=len(triangles), coordinate_sets=sets, colours=coloured,
                           low=[min(numbers[k::stride]) for k in range(3)], high=[max(numbers[k::stride]) for k in range(3)])
                mesh_at[package] = [None, parts, row, numbers.tobytes() + triangles.tobytes()]
            except (Unknown, ValueError, KeyError, IndexError, OSError) as error:
                mesh_at[package] = error if isinstance(error, Unknown) else Unknown('mesh that cannot be read')
        if isinstance(mesh_at[package], Unknown):
            raise mesh_at[package]
        return mesh_at[package]

    def listed(package):
        """The mesh's place in the list; only what is drawn gets one."""
        entry = mesh_at[package]
        if entry[0] is None:
            mesh_rows.append(dict(keep(entry.pop(), '.mesh'), **entry[2]))
            entry[0] = len(mesh_rows) - 1
        return entry[0]

    # ---- placements
    vistas = 0
    for c, n, kind in chosen:
        try:
            paint = paints.get((c['Level'], c['Owner'], c['Component']))
            if paint is None:
                raise Unknown('placement that cannot be read')
            values = list(paint.get('Values') or [])
            if paint.get('InstanceValues') or paint.get('InstanceValueCount'):
                raise Unknown('values of its own for each copy')
            if len(values) > CUSTOM_VALUES:
                raise Unknown('number of values')
            slots, parts = effective_materials(c, census['Meshes'][c['Mesh']])[0], mesh(c['Mesh'])[1]
            faces = []
            for slot, first, count in parts:
                package = slots[slot] if slot < len(slots) else None
                if not package:
                    raise Unknown('mesh part without a material')
                faces.append((package, look(package), first, count))
            at, own = listed(c['Mesh']), quat_matrix(c['RotationUEQuat'], c['TranslationUECm'], c['Scale3D'])
            for m in c.get('InstanceMatrices') or [None]:
                matrix = own if m is None else matmul(own, transpose(m))
                for package, place, first, count in faces:
                    # The app keeps the mesh's axes and its place as rows of three.
                    shown.append(dict(look=place, mesh=at, first=first, count=count, matrix=[round(matrix[r][col], 6) + 0.0 for col in range(4) for r in range(3)],
                                      values=values + [0.0] * (CUSTOM_VALUES - len(values)), order=max(-32768, min(32767, int(paint.get('SortPriority') or 0) + looks[package]['order'])),
                                      sort_offset=float(paint.get('SortDistance') or 0), nearest=float(paint.get('Nearest') or 0), farthest=float(paint.get('Farthest') or 0)))
            drawn[kind] += n
            vistas += n if VISTA_MESH.search(c['Mesh']) else 0
        except Unknown as error:
            left[str(error)] += n
    write_json(pack / 'surfaces.json', dict(schema=SCHEMA, codename=code, vistas=vistas, shaders=shader_rows, looks=look_rows, meshes=mesh_rows, draws=shown))
    # ---- read the products back
    checks = [dict(name='every surface is drawn or counted', passed=sum(drawn.values()) + sum(left.values()) == sum(n for _, n, _ in chosen)),
              dict(name='the list names this map', passed=read_json(pack / 'surfaces.json')['codename'] == code),
              dict(name='every part lies inside its mesh', passed=all(d['first'] + d['count'] <= mesh_rows[d['mesh']]['indices'] for d in shown))]
    checks += [dict(name=name, passed=sha256(pack / name) == digest) for name, digest in sorted(files.items())]
    pinned = {f'map-surfaces/{p.name}': dict(sha256=sha256(p), bytes=p.stat().st_size) for p in sorted(pack.iterdir())}
    scene = out / 'scene' / f'{code.lower()}-world.glb'
    write_json(target / 'map-pack-layers.json', dict(schema='mapkit-surface-layers/1', map=map_path, scene_sha256=sha256(scene) if scene.exists() else None,
               layers=dict(surfaces=dict(file='map-surfaces/surfaces.json', sha256=pinned['map-surfaces/surfaces.json']['sha256'], surfaces=len(shown))) if shown else {},
               copy_into_pack={'map-surfaces': str(pack)}, files=pinned), overwrite=True)
    report = dict(schema='mapkit-surfaces-verification/1', map=map_path, passed=sum(c['passed'] for c in checks), total=len(checks), checks=checks, placed=sum(n for _, n, _ in chosen),
                  drawn=dict(sorted(drawn.items())), left_out=dict(left.most_common()), shaders=len(shader_rows), looks=len(look_rows), meshes=len(mesh_rows), draws=len(shown))
    write_json(target / 'verification.json', report)
    log('surfaces:', json.dumps({k: report[k] for k in ('placed', 'drawn', 'left_out', 'shaders', 'looks', 'meshes', 'draws')}))
    return report
