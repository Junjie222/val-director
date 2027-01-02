"""Wrap a built map scene (tools/mapkit assemble output) as a Studio map pack (mvm-map-pack-1).

  python -B make_map_pack.py <new-pack-dir> --scene <scene.glb> --codename Rook --name Corrode [--leaves N] [--note "..."] [--layers layers.json]
                            [--mapkit <pass>/lighting/map-pack-layers.json <pass>/env/map-pack-layers.json <pass>/materials/map-pack-layers.json]
                            [--pair-blend-mra <pass>/export] [--sky-dome <pass>/scene/<code>-sky.glb --export-root <pass>/export]
                            [--sky-extra <pass>/scene/<code>-sky-part-001.glb ...]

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
--sky-extra can repeat for up to 16 opaque unlit mapkit sky-part products. Each keeps its independent full-resolution source image and
emissive multiplier in sky_dome.additional; the base dome is first. Multipart skies have aggregate caps of 200,000 triangles and
64,000,000 texture pixels. The native Use Alpha As Emissive / Emissive Mult role is supported only when every decoded source RGB and
alpha channel is 255, proving RGB and alpha masks are both one; variable masks refuse rather than inventing a shader translation.

The manifest's play_area (native cm) is DERIVED from the scene: the world-space bounds of every mesh primitive's POSITION accessor
min/max through its node transforms, converted with the app's axes (glTF metres (x, y, z) -> native cm (100x, -100z, 100y)), plus a
10 m margin. The Studio says a recorded position is off the map only outside this box (e.g. an ultimate arena).
scene.triangle_cap is the importer cap for this scene: the app default (3,200,000) unless the scene's counted triangles (indices / 3 per
placed primitive) exceed it, then that count rounded up to 100,000 (the app accepts at most 8,000,000).
"""
import argparse, hashlib, json, math, os, pathlib, re, shutil, struct, zlib
from array import array
from collections import Counter

DEFAULT_SCENE_TRIANGLE_CAP = 3_200_000
MAX_SCENE_TRIANGLE_CAP = 8_000_000
WORLD_COORDINATE_LIMIT_CM = 1_000_000
FAR_VISTA_COORDINATE_LIMIT_CM = 1_500_000


def scene_triangle_cap(triangles):
    """Choose the manifest cap for the measured scene, or None above the importer limit."""
    if triangles > MAX_SCENE_TRIANGLE_CAP:
        return None
    return max(DEFAULT_SCENE_TRIANGLE_CAP, (triangles + 99_999) // 100_000 * 100_000)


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


def far_vista_authorizations(glb, sidecar):
    """Validate exact opt-in leaf identities and actual vertex extents before packaging."""
    def need(condition, message):
        if not condition:
            raise ValueError(message)

    def at(rows, index):
        need(type(index) is int and 0 <= index < len(rows), 'invalid far-vista scene index')
        return rows[index]

    def identity(values, fields):
        if isinstance(values, dict):
            level, owner, component, instance = (values.get(key) for key in fields)
            if all(isinstance(v, str) and v.strip() for v in (level, owner, component)) and type(instance) is int and instance >= 0:
                return level, owner, component, instance
        return None

    def renderable_far_triangle(corners):
        if not any(abs(v) > WORLD_COORDINATE_LIMIT_CM for point in corners for v in point):
            return False
        a, b, c = corners
        ab, ac = [y - x for x, y in zip(a, b)], [z - x for x, z in zip(a, c)]
        # GltfScene drops triangles whose cross product in scene centimetres is smaller than this.
        return sum((ab[j] * ac[k] - ab[k] * ac[j]) ** 2 for j, k in ((1, 2), (2, 0), (0, 1))) >= 1e-16

    glb = pathlib.Path(glb)
    sidecar = pathlib.Path(sidecar)
    need(sidecar.stat().st_size <= 64 * 1024, 'oversized far-vista evidence')
    evidence = json.loads(sidecar.read_bytes())
    need(isinstance(evidence, dict) and set(evidence) == {'schema', 'scene_sha256', 'far_vistas'} and
         evidence['schema'] == 'mapkit-far-vistas/1' and evidence['scene_sha256'] == sha(glb), 'far-vista evidence does not match the scene')
    rows = evidence['far_vistas']
    need(isinstance(rows, list) and 1 <= len(rows) <= 32, 'far-vista evidence needs 1..32 nodes')
    declared = {}
    for row in rows:
        source = identity(row, ('level', 'owner', 'component', 'instance'))
        need(source is not None and set(row) == {'node', 'level', 'owner', 'component', 'instance'}, 'malformed far-vista identity')
        need(source not in declared, 'duplicate declared far-vista source identity')
        declared[source] = row
    with glb.open('rb') as stream:
        header = stream.read(20)
        need(len(header) == 20, 'missing far-vista GLB header')
        magic, version, size, json_size, chunk = struct.unpack('<4sIII4s', header)
        need(magic == b'glTF' and version == 2 and size == glb.stat().st_size <= 256 * 1024 * 1024 and
             chunk == b'JSON' and 0 < json_size <= 16 * 1024 * 1024, 'invalid far-vista GLB header')
        doc = json.loads(stream.read(json_size))
        binary_header = stream.read(8)
        need(len(binary_header) == 8, 'missing far-vista GLB binary chunk')
        binary_size, chunk = struct.unpack('<I4s', binary_header)
        binary_start = stream.tell()
        buffers = doc.get('buffers', [])
        need(chunk == b'BIN\0' and binary_start + binary_size == size and len(buffers) == 1 and 'uri' not in buffers[0] and
             not doc.get('animations') and not doc.get('skins'),
             'far-vista authorization requires a static self-contained GLB')

        def accessor_values(accessor_index, shape, formats):
            acc = at(doc['accessors'], accessor_index)
            kind = acc['componentType']
            need(acc['type'] == shape and kind in formats and not acc.get('sparse') and not acc.get('normalized'),
                 f'far-vista {shape} accessor must use direct supported values')
            layout = struct.Struct(formats[kind])
            view = at(doc['bufferViews'], acc['bufferView'])
            count, stride = acc['count'], view.get('byteStride', layout.size)
            view_offset, offset = view.get('byteOffset', 0), acc.get('byteOffset', 0)
            need(all(type(v) is int for v in (count, stride, view_offset, offset, view['byteLength'])) and
                 count > 0 and layout.size <= stride <= 252 and view['buffer'] == 0 and view_offset >= 0 and offset >= 0 and
                 offset + (count - 1) * stride + layout.size <= view['byteLength'] <= binary_size - view_offset,
                 f'far-vista {shape} accessor exceeds the pinned GLB buffer')
            for first in range(0, count, 4096):
                length = min(4096, count - first)
                stream.seek(binary_start + view_offset + offset + first * stride)
                data = stream.read((length - 1) * stride + layout.size)
                for i in range(length):
                    yield layout.unpack_from(data, i * stride)

        nodes = doc['nodes']
        roots = at(doc['scenes'], doc.get('scene', 0))['nodes']
        children = {child for node in nodes for child in node.get('children', [])}
        keys = ('mvmSourceMap', 'mvmSourceOwner', 'mvmSourceComponent', 'mvmInstanceIndex')
        sources = [identity(node.get('extras'), keys) for node in nodes]
        source_counts = Counter(sources)
        seen = set()
        for source, row in declared.items():
            index = row['node']
            node = at(nodes, index)
            need(index not in seen and roots.count(index) == 1 and index not in children and not node.get('children') and
                 not any(k in node for k in ('camera', 'skin', 'rotation', 'translation', 'scale')) and 'mesh' in node,
                 'far-vista authorization requires one unique static mesh root')
            seen.add(index)
            need(sources[index] == source, f'far-vista source identity mismatch at node {index}')
            need(source_counts[source] == 1, f'far-vista source identity is not unique at node {index}')
            matrix = node.get('matrix')
            need(isinstance(matrix, list) and len(matrix) == 16 and all(type(v) in (int, float) and math.isfinite(v) for v in matrix) and
                 matrix[3::4] == [0, 0, 0, 1], 'far-vista node needs a finite affine matrix')
            try:
                matrix = struct.unpack('<16f', struct.pack('<16f', *matrix))
            except OverflowError as error:
                raise ValueError('far-vista matrix exceeds float32') from error
            renderable_far = False
            prims = at(doc['meshes'], node['mesh'])['primitives']
            need(bool(prims), 'far-vista mesh needs a primitive')
            for primitive in prims:
                material = at(doc.get('materials', []), primitive['material']) if 'material' in primitive else {}
                need(primitive.get('mode', 4) == 4 and not primitive.get('targets') and material.get('alphaMode', 'OPAQUE') in ('OPAQUE', 'MASK'),
                     'far-vista mesh requires opaque or masked triangle geometry')
                points = array('f')
                for x, y, z in accessor_values(primitive['attributes']['POSITION'], 'VEC3', {5126: '<fff'}):
                    world = [matrix[a]*x + matrix[a+4]*y + matrix[a+8]*z + matrix[a+12] for a in range(3)]
                    need(all(math.isfinite(v) and 100 * abs(v) <= FAR_VISTA_COORDINATE_LIMIT_CM for v in world),
                         f'far-vista positions exceed the fixed 1,500,000 cm bound at node {index}')
                    points.extend(world)
                count = len(points) // 3
                if 'indices' in primitive:
                    indices = (v for (v,) in accessor_values(primitive['indices'], 'SCALAR', {5121: '<B', 5123: '<H', 5125: '<I'}))
                else:
                    indices = iter(range(count))
                for triangle in zip(indices, indices, indices, strict=True):
                    need(max(triangle) < count, f'far-vista triangle index exceeds positions at node {index}')
                    if not renderable_far:
                        corners = [[100 * v for v in points[3 * vertex:3 * vertex + 3]] for vertex in triangle]
                        renderable_far = renderable_far_triangle(corners)
            need(renderable_far, f'no renderable triangle beyond the ordinary world bound at node {index}')
    return rows, evidence['scene_sha256']


def play_area(glb, margin_cm=1000.0, far_vista_nodes=()):
    b = pathlib.Path(glb).read_bytes(); assert b[:4] == b'glTF'; n = struct.unpack_from('<I', b, 12)[0]; g = json.loads(b[20:20+n])
    lo, hi = [float('inf')]*3, [float('-inf')]*3; tri = [0]
    def walk(i, parent):
        node = g['nodes'][i]; m = mat_mul(parent, local(node))
        for prim in (g['meshes'][node['mesh']]['primitives'] if 'mesh' in node else []):
            acc = g['accessors'][prim['attributes']['POSITION']]; mn, mx = acc['min'], acc['max']
            tri[0] += (g['accessors'][prim['indices']]['count'] if 'indices' in prim else acc['count']) // 3
            if i in far_vista_nodes:
                continue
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
    basis = 'derived: scene mesh bounds (POSITION accessor min/max through node transforms) in native cm plus a 10 m margin'
    if far_vista_nodes:
        basis += '. Authorized render-only vista nodes excluded.'
    return {'min_cm': [round(v-margin_cm, 1) for v in lo], 'max_cm': [round(v+margin_cm, 1) for v in hi], 'basis': basis}, tri[0]
def link(src, dst):
    dst.parent.mkdir(parents=True, exist_ok=True)
    try: os.link(src, dst); return 'hardlink'
    except OSError: shutil.copyfile(src, dst); return 'copy'
def owned_path(root, relative):
    root = pathlib.Path(root).resolve()
    value = pathlib.Path(relative)
    target = (root / value).resolve()
    if value.is_absolute() or value.drive or '..' in value.parts or target == root or not target.is_relative_to(root):
        raise ValueError('map pack path escapes owned output directory')
    return target

def mapkit_layers(out, digest, files):
    layers, sources = {}, []
    for f in files:
        f = pathlib.Path(f).resolve(); h = json.loads(f.read_text(encoding='utf-8'))
        if not str(h.get('schema', '')).startswith('mapkit-'): raise SystemExit(f'{f}: not a mapkit layer handoff')
        if h.get('scene_sha256') not in (None, digest): raise SystemExit(f'{f}: its layers belong to scene {h["scene_sha256"]}, not {digest}')
        how = set()
        for dest, folder in h['copy_into_pack'].items():
            destination = owned_path(out, dest)
            for src in sorted(pathlib.Path(folder).rglob('*')):
                if src.is_file(): how.add(link(src, owned_path(out, pathlib.Path(dest)/src.relative_to(folder))))
        for rel, e in h['files'].items():
            t = owned_path(out, rel); assert t.stat().st_size == e['bytes'] and sha(t) == e['sha256'], (f.name, rel)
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
def validate_layer_pins(out, value):
    """Validate nested runtime file references, including every additional sky part."""
    if isinstance(value, list):
        for item in value: validate_layer_pins(out, item)
    elif isinstance(value, dict):
        if 'file' in value:
            root=pathlib.Path(out).resolve(); relative=pathlib.Path(value['file']); target=(root/relative).resolve()
            if relative.is_absolute() or not target.is_relative_to(root) or target==root or not target.is_file() or sha(target)!=value.get('sha256'):
                raise ValueError('Invalid map layer file pin: '+str(value['file']))
        for key,item in value.items():
            if isinstance(item,(dict,list)):validate_layer_pins(out,item)

def constant_white_png(path):
    """Verify the source RGB and alpha are all one before using RGB as an alpha-emission mask.

    Decode one scanline at a time with a bounded inflater. Unsupported PNG encodings fail closed.
    This does not alter the native image or synthesize an emission texture.
    """
    source=pathlib.Path(path)
    if source.stat().st_size>128*1024*1024:raise ValueError('Alpha-emissive sky PNG exceeds 128 MiB')
    with source.open('rb') as stream:data=stream.read(128*1024*1024+1)
    if len(data)>128*1024*1024 or data[:8]!=b'\x89PNG\r\n\x1a\n':raise ValueError('Alpha-emissive sky needs a supported constant white PNG')
    at=8; compressed=[]; header=None; ended=False
    while at+12<=len(data):
        count=struct.unpack_from('>I',data,at)[0];kind=data[at+4:at+8];end=at+12+count
        if end>len(data):raise ValueError('Truncated constant white PNG')
        payload=data[at+8:at+8+count]
        if zlib.crc32(kind+payload)!=struct.unpack_from('>I',data,at+8+count)[0]:raise ValueError('Constant white PNG CRC differs')
        if kind==b'IHDR':header=struct.unpack('>IIBBBBB',payload)
        elif kind==b'IDAT':compressed.append(payload)
        elif kind==b'tRNS':raise ValueError('Alpha-emissive sky needs a constant white PNG without a separate transparency key')
        elif kind==b'IEND':ended=True;break
        at=end
    if not header or not ended or not compressed:raise ValueError('Incomplete constant white PNG')
    width,height,depth,colour,compression,filtering,interlace=header
    if not 1<=width<=8192 or not 1<=height<=8192 or depth!=8 or colour not in (2,6) or (compression,filtering,interlace)!=(0,0,0):raise ValueError('Alpha-emissive sky needs a supported constant white PNG')
    channels=4 if colour==6 else 3;stride=width*channels;previous=bytearray(stride);inflater=zlib.decompressobj();pending=b''.join(compressed)
    def paeth(a,b,c):
        p=a+b-c;pa,pb,pc=abs(p-a),abs(p-b),abs(p-c)
        return a if pa<=pb and pa<=pc else b if pb<=pc else c
    for _ in range(height):
        row=inflater.decompress(pending,stride+1);pending=inflater.unconsumed_tail
        if len(row)!=stride+1 or row[0]>4:raise ValueError('Invalid constant white PNG scanline')
        kind=row[0];pixels=bytearray(row[1:])
        for i in range(stride):
            left=pixels[i-channels] if i>=channels else 0;up=previous[i];upper_left=previous[i-channels] if i>=channels else 0
            predictor=(0,left,up,(left+up)//2,paeth(left,up,upper_left))[kind]
            pixels[i]=(pixels[i]+predictor)&255
        if any(channel!=255 for channel in pixels):raise ValueError('Alpha-emissive sky source is not constant white RGBA; mask conversion requires an explicit supported role')
        previous=pixels
    if inflater.decompress(pending,1) or not inflater.eof or inflater.unused_data:raise ValueError('Constant white PNG decoded size differs')
    return {'source_sha256':sha(path),'width':width,'height':height,'pixels_verified':width*height,'constant_source_rgba':[255,255,255,255],
            'basis':'Every decoded source RGB and alpha channel is 255 (RGB PNG alpha is implicitly 255); sRGB-decoded RGB and the native alpha mask both equal one.'}

def _sky_part(glb, export_root, extra=False):
    glb = pathlib.Path(glb).resolve(); ev = json.loads(glb.with_name(glb.stem + '.evidence.json').read_text(encoding='utf-8')); summary = ev['summary']
    product=summary.get('product','')
    if (not re.fullmatch(r'sky-part-[0-9]{3}',product) if extra else product!='sky') or summary.get('sha256') != sha(glb): raise SystemExit(f'{glb}: not the mapkit sky product its evidence describes')
    if len(ev['materials']) != 1 or len(ev['images']) != 1: raise SystemExit('sky dome: expected one material and one image')
    mat, img = ev['materials'][0], ev['images'][0]
    if mat.get('shading') != 'MSM_Unlit' or mat.get('blend') != 'BLEND_Opaque': raise SystemExit(f'sky dome material {mat.get("name")} is not opaque unlit')
    tex = pathlib.Path(img['source']); digest = sha(tex)
    if digest != img['source_sha256']: raise SystemExit(f'{tex} changed since the sky was assembled')
    rel = mat['package'].rsplit('.', 1)[0] + '.properties.json'; found = sorted(pathlib.Path(export_root).glob('*/materials/' + rel))
    if not found: raise SystemExit(f'sky dome MI {rel} not found under {export_root}')
    if len({sha(p) for p in found})!=1:raise ValueError('Sky material property exports disagree')
    props = json.loads(found[0].read_text(encoding='utf-8'))['Properties']
    scalars = {x['ParameterInfo']['Name']: x['ParameterValue'] for x in props.get('ScalarParameterValues') or []}
    vectors = {x['ParameterInfo']['Name']: x['ParameterValue'] for x in props.get('VectorParameterValues') or []}
    textures = {x['ParameterInfo']['Name']: x['ParameterValue']['ObjectName'] for x in props.get('TextureParameterValues') or []}
    if not any(tex.stem in v for v in textures.values()): raise SystemExit(f'sky dome MI does not bind {tex.stem}')
    colour = vectors.get('DiffuseColor', {'R': 1.0, 'G': 1.0, 'B': 1.0}); brightness = scalars.get('Brightness', 1.0)
    effective_rel=mat['package'].rsplit('.',1)[0]+'.json';effective=sorted(pathlib.Path(export_root).glob('*/export/'+effective_rel))
    if effective and len({sha(p) for p in effective})!=1:raise ValueError('Sky effective material exports disagree')
    native=json.loads(effective[0].read_text(encoding='utf-8')) if effective else {};params=native.get('Parameters') or {};proof=None
    parameters={'DiffuseColor':[colour[c] for c in 'RGB'] if 'DiffuseColor' in vectors else None,'Brightness':scalars.get('Brightness')}
    rule='inferred: unlit emissive = sRGB-decoded texture x DiffuseColor x Brightness (parameter names of the base material; graph not translated); drawn behind the world, lights nothing'
    if (params.get('Switches') or {}).get('Use Alpha As Emissive'):
        proof=constant_white_png(tex)
        colour=(params.get('Colors') or {}).get('Emissive Mult')
        if not isinstance(colour,dict) or any(c not in colour for c in 'RGB'):raise ValueError('Alpha-emissive sky requires its native Emissive Mult')
        binding=(native.get('Textures') or {}).get('Diffuse') or (native.get('Textures') or {}).get('PM_Diffuse')
        if not isinstance(binding,str) or binding.rsplit('.',1)[-1]!=tex.stem:raise ValueError('Alpha-emissive sky source is not its native diffuse texture')
        brightness=1.0;parameters={'Use Alpha As Emissive':True,'Emissive Mult':[colour[c] for c in 'RGB']};proof.update({'effective_parameters_source':str(effective[0].resolve()),'effective_parameters_sha256':sha(effective[0]),'properties_source':str(found[0].resolve()),'properties_sha256':sha(found[0])})
        rule='inferred: native Use Alpha As Emissive x Emissive Mult; verified constant-white source makes the native alpha mask and sRGB-decoded RGB both one. No material graph translation; drawn behind the world, lights nothing.'
    emissive = [round(colour[c] * brightness, 6) for c in 'RGB']
    if not all(isinstance(v,(int,float)) and math.isfinite(v) and 0<=v<=16 for v in emissive):raise ValueError('Sky emissive multiplier must be finite and within 0..16')
    b = glb.read_bytes(); n = struct.unpack_from('<I', b, 12)[0]; g = json.loads(b[20:20+n])
    triangles = sum((g['accessors'][p_['indices']]['count'] if 'indices' in p_ else g['accessors'][p_['attributes']['POSITION']]['count']) // 3 for m in g['meshes'] for p_ in m['primitives'])
    if triangles != summary['triangles']: raise SystemExit(f'sky dome GLB holds {triangles} triangles, its evidence {summary["triangles"]}')
    w, h = img['source_size']
    with tex.open('rb') as stream:header=stream.read(24)
    if header[:8]!=b'\x89PNG\r\n\x1a\n' or len(header)!=24 or struct.unpack_from('>II',header,16)!=(w,h) or not 1<=w<=8192 or not 1<=h<=8192:raise ValueError('Sky source PNG dimensions differ from evidence or exceed bounds')
    if not 1<=triangles<=200000:raise ValueError('Sky triangle count exceeds bounds')
    return {'glb':glb,'texture_source':tex,'mesh_sha256':summary['sha256'],'texture_sha256':digest,'triangles':triangles,'width':w,'height':h,
            'emissive_linear':emissive,'material':mat['name'],'material_instance':str(found[0].resolve()),'proof':proof,'parameters':parameters,'rule':rule}

def sky_dome(out, glb, export_root, extras=()):
    extras=list(extras)
    if len(extras)>16:raise ValueError('Sky accepts at most 16 additional parts')
    paths=[pathlib.Path(p).resolve() for p in [glb,*extras]]
    if len(set(paths))!=len(paths):raise ValueError('Sky parts must name distinct products')
    parts=[_sky_part(path,export_root,i>0) for i,path in enumerate(paths)]
    if sum(p['triangles'] for p in parts)>200000:raise ValueError('Aggregate sky triangle count exceeds 200000')
    if len(parts)>1 and sum(p['width']*p['height'] for p in parts)>64000000:raise ValueError('Aggregate sky texture pixels exceed 64000000')
    staged=[]
    for i,p in enumerate(parts):
        folder=pathlib.Path('sky')/(f'part-{i:03d}' if extras else '')
        mesh_file=(folder/p['glb'].name).as_posix();texture_file=(folder/p['texture_source'].name).as_posix()
        link(p['glb'],out/mesh_file);link(p['texture_source'],out/texture_file)
        entry={'mesh': {'file':mesh_file,'sha256':p['mesh_sha256'],'triangles':p['triangles'],'source':str(p['glb'])},
            'texture': {'file':texture_file,'sha256':p['texture_sha256'],'width':p['width'],'height':p['height'],'source':str(p['texture_source'])},
            'emissive_linear':p['emissive_linear'],'material':p['material'],'material_instance':p['material_instance'],
            'parameters':p['parameters'],'rule':p['rule']}
        if p['proof'] is not None:entry['emissive_proof']=p['proof']
        staged.append(entry)
    result=staged[0]
    if extras:result['additional']=staged[1:]
    validate_layer_pins(out,result)
    return result
def attach_native_compatibility(out, evidence_file, codename):
    """Freeze explicit compatibility evidence; a map name alone never establishes compatibility."""
    source=pathlib.Path(evidence_file)
    if not 2<=source.stat().st_size<=1<<20:raise ValueError('native compatibility evidence must be 2 bytes to 1 MiB')
    with source.open('rb') as stream:data=stream.read((1<<20)+1)
    if len(data)>1<<20:raise ValueError('native compatibility evidence grew beyond 1 MiB')
    evidence=json.loads(data)
    def need(condition,message):
        if not condition:raise ValueError(message)
    need(isinstance(evidence,dict) and evidence.get('schema')=='mvm-map-compatibility-evidence-1','unsupported native compatibility evidence')
    need(re.fullmatch(r'[A-Za-z0-9_]{1,64}',codename) and evidence.get('codename')==codename,'native compatibility codename mismatch')
    package='/Game/Maps/'+codename+'/'+codename
    need(evidence.get('native_package')==package,'native compatibility package mismatch')
    builds=evidence.get('replay_builds')
    need(isinstance(builds,list) and 1<=len(builds)<=16 and all(isinstance(b,str) and re.fullmatch(r'\+\+Ares-Core\+release-[0-9]{1,3}\.[0-9]{1,3}',b) for b in builds),'native compatibility needs explicit full replay builds')
    need(len(set(builds))==len(builds),'duplicate native compatibility builds')
    need(evidence.get('kind') in ('source_native_metadata','source_replay_header'),'native compatibility needs native source evidence')
    basis=evidence.get('native_property_proof')
    need(isinstance(basis,str) and basis.strip() and len(basis.encode('utf-16-le'))//2<=32768,'native property proof is missing or oversized')
    chain=evidence.get('property_chain')
    need(isinstance(chain,list) and 1<=len(chain)<=512,'native property chain is missing or oversized')
    for edge in chain:
        need(isinstance(edge,dict) and isinstance(edge.get('source'),dict),'native property source is missing')
        origin=edge['source'];name=origin.get('file');pin=origin.get('sha256');pointer=edge.get('json_pointer')
        need(isinstance(name,str) and 1<=len(name.encode('utf-16-le'))//2<=32768 and '\0' not in name and isinstance(pin,str) and re.fullmatch('[0-9a-f]{64}',pin),'native property source pin is malformed')
        need(isinstance(pointer,str) and pointer.startswith('/') and len(pointer.encode('utf-16-le'))//2<=4096 and 'value' in edge,'native property pointer/value is missing')
    destination=pathlib.Path(out)/'native-compatibility.json'
    with destination.open('xb') as stream:stream.write(data)
    summary='Pinned '+evidence['kind']+' identity and build evidence for '+package+'.'
    return {'native_package':package,'replay_builds':builds,'evidence':{'file':destination.name,'sha256':hashlib.sha256(data).hexdigest()},'basis':summary}

def main():
    ap = argparse.ArgumentParser(); ap.add_argument('out'); ap.add_argument('--scene', required=True); ap.add_argument('--codename', required=True); ap.add_argument('--name', required=True)
    ap.add_argument('--leaves', type=int); ap.add_argument('--note', default=''); ap.add_argument('--layers'); ap.add_argument('--mapkit', nargs='+', default=[]); ap.add_argument('--pair-blend-mra'); ap.add_argument('--sky-dome'); ap.add_argument('--export-root')
    ap.add_argument('--compatibility-evidence',help='Hash-pinned native map/package/build evidence for automatic replay preparation')
    ap.add_argument('--output-root', default=os.environ.get('MVM_PREPARATION_APP_ROOT'), help='Optional owned output boundary for application preparation')
    ap.add_argument('--far-vistas', help='Hash-pinned mapkit-far-vistas/1 authorization for exact world GLB nodes')
    ap.add_argument('--sky-extra',action='append',default=[],help='Additional opaque unlit mapkit sky-part product, in draw order (requires --sky-dome)')
    a = ap.parse_args(); out = pathlib.Path(a.out).resolve(); scene = pathlib.Path(a.scene).resolve()
    if a.output_root:
        boundary = pathlib.Path(a.output_root).resolve(strict=True)
        if not boundary.is_dir() or out == boundary or not out.is_relative_to(boundary):
            raise SystemExit('map pack must stay inside owned output root')
    if a.sky_extra and not a.sky_dome:raise SystemExit('--sky-extra requires --sky-dome')
    if out.exists(): raise SystemExit('pack folder must be new: '+str(out))
    far_vistas, authorized_digest = far_vista_authorizations(scene, a.far_vistas) if a.far_vistas else ([], None)
    out.mkdir(parents=True); target = out/'scene.glb'
    try: os.link(scene, target); how = 'hardlink'
    except OSError: shutil.copyfile(scene, target); how = 'copy'
    digest = sha(target); assert digest == sha(scene)
    if authorized_digest is not None and digest != authorized_digest:
        raise ValueError('far-vista scene changed during packaging')
    layers = json.loads(pathlib.Path(a.layers).read_text(encoding='utf-8')) if a.layers else {}
    kit, sources = mapkit_layers(out, digest, a.mapkit)
    for name in kit:
        if name in layers: raise SystemExit(f'layer {name} is named twice')
    layers.update(kit)
    if a.sky_dome:
        if not a.export_root: raise SystemExit('--sky-dome needs --export-root (the mapkit export folder holding the dome MI)')
        if 'sky_dome' in layers: raise SystemExit('layer sky_dome is named twice')
        layers['sky_dome'] = sky_dome(out, a.sky_dome, a.export_root,a.sky_extra)
    derived = {'mra': pair_blend_mra(out, layers, a.pair_blend_mra)} if a.pair_blend_mra and 'mra' in layers else {}
    derived = {k: v for k, v in derived.items() if v}
    for spec in layers.values():validate_layer_pins(out,spec)
    area, triangles = play_area(target, far_vista_nodes={row['node'] for row in far_vistas})
    cap = scene_triangle_cap(triangles)
    if cap is None: raise SystemExit(f'scene has {triangles} triangles; the app accepts at most {MAX_SCENE_TRIANGLE_CAP:,}')
    scene_entry = {'file': 'scene.glb', 'sha256': digest, 'source': str(scene), 'linked': how, 'triangles_indexed': triangles, 'triangle_cap': cap}
    if far_vistas: scene_entry['far_vistas'] = far_vistas
    if a.leaves is not None: scene_entry['leaves'] = a.leaves
    manifest = {'schema': 'mvm-map-pack-1', 'codename': a.codename, 'name': a.name, 'placeholder': False, 'note': a.note, 'scene': scene_entry, 'layers': layers, 'play_area': area,
                **({'layer_sources': sources} if sources else {}), **({'derived_layers': derived} if derived else {}), 'tools': {'wrapper': {'file': str(pathlib.Path(__file__).resolve()), 'sha256': sha(__file__)}}}
    if a.compatibility_evidence:manifest['native_compatibility']=attach_native_compatibility(out,a.compatibility_evidence,a.codename)
    (out/'map-manifest.json').write_text(json.dumps(manifest, indent=1)+'\n', encoding='utf-8')
    print(json.dumps({'pack': str(out), 'scene_sha256': digest, 'bytes': target.stat().st_size, 'linked': how, 'layers': sorted(layers)}))
if __name__ == '__main__': main()
