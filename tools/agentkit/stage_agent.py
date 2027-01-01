"""Stage one agent pack (default third-person body and first-person arms) from two CharacterAssetExport outputs.

Usage: stage_agent.py <Code> <body export dir> <arms export dir> <new pack dir>
The pack holds the two meshes, their skeletons, source base-colour textures, declared third-person normal maps and an
agents-manifest.json (mvm-agent-pack-1) that pins every file. It is game-derived data for local use: never distribute it."""

import argparse
import copy
import hashlib
import io
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import tempfile


def sha(path):
    with path.open('rb') as source:
        return hashlib.file_digest(source, 'sha256').hexdigest()


def load(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


def same_file(a, b):
    """Equal paths, whether or not one is written in Windows' long form."""
    return len({os.path.normcase(str(Path(p).resolve()).removeprefix('\\\\?\\')) for p in (a, b)}) == 1


def glb(path):
    raw = path.read_bytes()
    assert struct.unpack_from('<III', raw) == (0x46546c67, 2, len(raw)), path
    size, kind = struct.unpack_from('<II', raw, 12)
    assert kind == 0x4e4f534a, path
    doc = json.loads(raw[20:20 + size])
    length, kind = struct.unpack_from('<II', raw, 20 + size)
    assert kind == 0x004e4942 and 28 + size + length == len(raw), path
    return doc, bytearray(raw[28 + size:])


def export_file(root, game_path, suffix):
    package = game_path.split('.', 1)[0]
    assert package.startswith('/Game/'), game_path
    return root / 'export' / ('ShooterGame/Content/' + package[6:] + suffix)


def normal_pngs(paths):
    """Convert unique DirectX normal PNGs to glTF normal PNGs in one TexTool batch when MVM_TEXTOOL is set."""
    unique = list(dict.fromkeys(paths))
    if not unique:
        return {}
    if os.environ.get('MVM_TEXTOOL'):  # the map tools' own program; the Python shipped with them has no Pillow
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            job, report = root / 'job.json', root / 'report.json'
            targets = {path: root / f'normal-{i:04d}.png' for i, path in enumerate(unique)}
            items = [{'key': f'{i}:{path.name}', 'png': str(path), 'dst': str(targets[path])} for i, path in enumerate(unique)]
            job.write_text(json.dumps({'items': items}), encoding='utf-8')
            done = subprocess.run([os.environ['MVM_TEXTOOL'], 'normal', str(job), str(report)], capture_output=True, text=True)
            assert done.returncode == 0, (unique, report.read_text(encoding='utf-8') if report.is_file() else done.stderr)
            return {path: targets[path].read_bytes() for path in unique}
    return {path: normal_png(path) for path in unique}


def normal_png(path):
    """Match CUE4Parse's glTF material conversion, not its raw PNG texture export.

    BC5 decoding has already reconstructed Z. Only invert DirectX tangent Y to
    glTF/OpenGL and discard alpha; RGB are linear data, with no colour conversion.
    https://github.com/FabianFG/CUE4Parse/blob/master/CUE4Parse-Conversion/Textures/MaterialTextureConverter.cs
    """
    if os.environ.get('MVM_TEXTOOL'):  # the map tools' own program; the Python shipped with them has no Pillow
        return normal_pngs([path])[path]
    from PIL import Image
    with Image.open(path) as image:
        assert image.format == 'PNG' and 0 < image.width <= 4096 and 0 < image.height <= 4096, path
        rgba = image.convert('RGBA')
        r, g, b, _ = rgba.split()
        converted = Image.merge('RGBA', (r, g.point(lambda value: 255 - value), b,
                                       Image.new('L', image.size, 255)))
        output = io.BytesIO()
        converted.save(output, format='PNG', icc_profile=None)
        return output.getvalue()


def cue_mra_png(path):
    """Reconstruct glTF ORM with CUE4Parse's MRA convention; this is not the native Ares shader.

    MRA: R=metallic, G=roughness, B=AO. glTF: R=AO, G=roughness, B=metallic.
    The source alpha is deliberately unused: emission/skin semantics have not been established.
    https://github.com/FabianFG/CUE4Parse/blob/master/CUE4Parse-Conversion/Dto/PbrMaterialDto.cs
    """
    from PIL import Image
    with Image.open(path) as image:
        assert image.format == 'PNG' and 0 < image.width <= 4096 and 0 < image.height <= 4096, path
        r, g, b, _ = image.convert('RGBA').split()
        converted = Image.merge('RGBA', (b, g, r, Image.new('L', image.size, 255)))
        output = io.BytesIO()
        converted.save(output, format='PNG', icc_profile=None)
        return output.getvalue()


def slot_material(root, slots, name):
    """The game path of one exported material: by its own name, then by the name of its slot. A slot the exporter read without a material keeps
    the one it wrote into the mesh, found by its exported definition; None: the mesh has none there."""
    named = [slot for slot in slots if slot.get('Material')]
    for paths in ({slot['Material'] for slot in named if slot['Material'].split('.', 1)[0].rsplit('/', 1)[-1] == name},
                  {slot['Material'] for slot in named if slot.get('Slot') == name}):
        if paths:
            assert len(paths) == 1, (name, 'More than one source material', sorted(paths))
            return paths.pop()
    assert len(named) < len(slots), (name, 'No material slot')
    if name == 'None':
        return None
    content = root / 'export' / 'ShooterGame' / 'Content'
    found = list(content.rglob(name + '.json'))
    assert len(found) == 1, (name, 'No single exported definition', len(found))
    return '/Game/' + found[0].relative_to(content).with_suffix('').as_posix() + '.' + name


def native_view(root, code, view, packed_mask_layout=None):
    assert packed_mask_layout in (None, 'cue-mra'), packed_mask_layout
    prefix = {'3P': 'TP', '1P': 'FP'}[view]
    models = Path(f'ShooterGame/Content/Characters/{code}/S0/{view}/Models')
    found = [p.name.removesuffix('.mesh-info.json') for p in (root / 'info' / models).glob(f'{prefix}_{code}_*Skelmesh*.mesh-info.json')]
    assert len(found) == 1, (code, view, 'The export holds not exactly one mesh', found)
    package = models / found[0]
    path = root / 'export' / package.with_suffix('.glb')
    info = root / 'info' / package.with_suffix('.mesh-info.json')
    mesh = load(info)
    skeleton_leaf = mesh['SkeletonPath'].split('.', 1)[0].rsplit('/', 1)[-1]
    skeleton = info.with_name(skeleton_leaf + '.skeleton.json')
    if not skeleton.is_file():
        skeleton = info.with_name(package.name + '_Skeleton.skeleton.json')
    if not skeleton.is_file():
        skeleton = root / 'info' / ('ShooterGame/Content/' + mesh['SkeletonPath'][6:].split('.', 1)[0] + '.skeleton.json')

    receipt = root / 'provenance.json'
    if receipt.is_file():
        proof = load(receipt)
        item = next(row for row in proof['Items'] if row['Path'] == package.with_suffix('.uasset').as_posix())
        assert item['Passed'], item
        pinned = {row['Path'].replace('\\', '/'): row for row in proof['Outputs']}

        def verify(source):
            pin = pinned[source.relative_to(root).as_posix()]
            assert pin['Bytes'] == source.stat().st_size and pin['Sha256'] == sha(source), source
    else:
        receipt = root / 'export-results.json'
        proof = load(receipt)
        assert proof['ContainersUnchanged'] and not proof['Failed'] and not proof['NetworkEnabled'], receipt
        assert not proof['GameLaunched'] and not proof['AdditionalDownloads'], receipt
        assert any(row['Path'] == package.with_suffix('.uasset').as_posix() for row in proof['Results']), receipt

        def verify(source):
            assert source.is_file(), source

    for source in (path, info, skeleton):
        verify(source)

    def verify_channel(texture, source, label):
        verify(texture)
        # Older bounded receipts pin containers and list successful conversions rather than per-output hashes.
        # Require the declared texture's successful object/path pair and record its current input hash.
        if receipt.name == 'export-results.json':
            object_path = source.replace('/Game/', 'ShooterGame/Content/', 1)
            assert any(c.get('Success') and c.get('ObjectPath') == object_path and
                       any(same_file(p, texture) for p in c.get('DiskFilePaths', []))
                       for result in proof['Results'] for obj in result.get('Objects', [])
                       for c in obj.get('Conversion') or []), (label, 'No successful source export', source)

    doc, blob = glb(path)
    assert len(doc['meshes']) == len(doc['skins']) == 1, path
    skeleton_info = load(skeleton)
    skeleton_names = {bone['Name'] for bone in skeleton_info['Bones']}
    assert len(skeleton_info['Bones']) == len(skeleton_info['BoneTranslationRetargeting']), skeleton
    assert all(doc['nodes'][i]['name'] in skeleton_names for i in doc['skins'][0]['joints']), skeleton
    materials, omitted = [], []
    for i, material in enumerate(doc['materials']):
        name = material['name']
        material_path = slot_material(root, mesh['MaterialSlots'], name)
        if material_path is None:
            omitted.append({'view': view, 'slot': name, 'source_material': None, 'reason': 'The mesh names no material for this part'})
            continue
        definition = export_file(root, material_path, '.json')
        verify(definition)
        properties = load(definition)
        textures = properties.get('Textures') or {}
        overrides = (properties.get('Parameters') or {}).get('Properties', {}).get('BasePropertyOverrides') or {}
        parameter = next((key for key in ('Albedo', 'PM_Diffuse') if textures.get(key)), None)
        if not parameter or 'MSM_Unlit' in str(overrides.get('ShadingModel', '')):
            omitted.append({'view': view, 'slot': name, 'source_material': material_path,
                            'reason': 'Unlit source shader' if parameter else 'No Albedo or PM_Diffuse source parameter'})
            continue
        texture = export_file(root, textures[parameter], '.png')
        verify(texture)
        assert texture.read_bytes().startswith(b'\x89PNG\r\n\x1a\n'), texture
        row = {'index': i, 'name': name, 'texture': texture, 'definition': definition,
               'material': material_path, 'parameter': parameter,
               'double_sided': bool(material.get('doubleSided') or overrides.get('TwoSided') or overrides.get('bTwoSided'))}
        if view == '3P':
            normals = [(key, textures[key]) for key in ('Normal', 'PM_Normals') if textures.get(key)]
            assert len({value for _, value in normals}) <= 1, (name, 'Conflicting source normal bindings', normals)
            if normals:
                normal_parameter, normal_source = normals[0]
                normal = export_file(root, normal_source, '.png')
                verify_channel(normal, normal_source, name + ' normal')
                row.update(normal=normal, normal_parameter=normal_parameter, normal_source=normal_source,
                           normal_sha256=sha(normal))
            if packed_mask_layout == 'cue-mra':
                masks = [(key, textures[key]) for key in ('MRAE', 'MRA') if textures.get(key)]
                assert len({value for _, value in masks}) <= 1, (name, 'Conflicting named packed masks', masks)
                if masks:
                    mask_parameter, mask_source = masks[0]
                    assert not textures.get('PM_SpecularMasks') or textures['PM_SpecularMasks'] == mask_source, (name, 'Packed-mask fallback disagrees')
                    mask = export_file(root, mask_source, '.png')
                    verify_channel(mask, mask_source, name + ' packed mask')
                    row.update(packed_mask=mask, packed_mask_parameter=mask_parameter, packed_mask_source=mask_source,
                               packed_mask_sha256=sha(mask), packed_mask_layout=packed_mask_layout)
        # These native masks are not automatically glTF ORM. Preserve the declarations for a future proven translation.
        unhandled, seen = [], set()
        for key in ('MRAE', 'PM_SpecularMasks', 'MRA'):
            source = textures.get(key)
            if source and source not in seen and source != row.get('packed_mask_source'):
                seen.add(source)
                unhandled.append({'parameter': key, 'source_texture': source,
                                  'reason': 'Native packed-mask channel layout is not verified; not bound as glTF ORM.'})
        if unhandled:
            row['unhandled_channels'] = unhandled
        materials.append(row)
    assert materials, path
    return path, info, skeleton, receipt, doc, blob, materials, omitted


def material_carrier(doc, blob, materials, code):
    carrier = copy.deepcopy(doc)
    carrier['nodes'] = [{'name': code + ' source material carrier', 'mesh': 0}]
    carrier['scenes'] = [{'nodes': [0]}]
    carrier['scene'] = 0
    carrier.pop('skins', None)
    carrier.pop('animations', None)
    carrier['images'] = []
    carrier['textures'] = []
    carrier['samplers'] = [{'wrapS': 10497, 'wrapT': 10497}]
    carrier['materials'] = []
    remap = {row['index']: index for index, row in enumerate(materials)}
    primitives = []
    for primitive in carrier['meshes'][0]['primitives']:
        if primitive['material'] not in remap:
            continue
        primitive['material'] = remap[primitive['material']]
        primitive['attributes'] = {k: v for k, v in primitive['attributes'].items()
                                   if not k.startswith(('JOINTS_', 'WEIGHTS_', 'COLOR_'))}
        primitives.append(primitive)
    assert primitives
    carrier['meshes'][0]['primitives'] = primitives
    def embed(png):
        blob.extend(b'\0' * (-len(blob) % 4))
        view_index = len(carrier['bufferViews'])
        carrier['bufferViews'].append({'buffer': 0, 'byteOffset': len(blob), 'byteLength': len(png)})
        blob.extend(png)
        image_index = len(carrier['images'])
        carrier['images'].append({'mimeType': 'image/png', 'bufferView': view_index})
        texture_index = len(carrier['textures'])
        carrier['textures'].append({'source': image_index, 'sampler': 0})
        return texture_index

    converted_normals = normal_pngs([row['normal'] for row in materials if row.get('normal') is not None])
    normal_images, mask_images = {}, {}
    for row in materials:
        material = {'name': row['name'], 'doubleSided': row['double_sided'],
                    'pbrMetallicRoughness': {'baseColorTexture': {'index': embed(row['texture'].read_bytes())},
                                             'metallicFactor': 0, 'roughnessFactor': 1}}
        if row.get('normal') is not None:
            normal = row['normal']
            if normal not in normal_images:
                normal_images[normal] = embed(converted_normals[normal])
            material['normalTexture'] = {'index': normal_images[normal]}
        if row.get('packed_mask') is not None:
            assert row.get('packed_mask_layout') == 'cue-mra', 'An explicit packed-mask interpretation is required'
            mask = row['packed_mask']
            if mask not in mask_images:
                mask_images[mask] = embed(cue_mra_png(mask))
            material['pbrMetallicRoughness'].update(metallicFactor=1,
                metallicRoughnessTexture={'index': mask_images[mask]})
            material['occlusionTexture'] = {'index': mask_images[mask]}
        carrier['materials'].append(material)
    carrier['buffers'] = [{'byteLength': len(blob)}]
    carrier['asset']['generator'] = 'Source material carrier for runtime skinning'
    data = json.dumps(carrier, separators=(',', ':'), allow_nan=False).encode()
    data += b' ' * (-len(data) % 4)
    blob.extend(b'\0' * (-len(blob) % 4))
    return (struct.pack('<III', 0x46546c67, 2, 28 + len(data) + len(blob)) +
            struct.pack('<II', len(data), 0x4e4f534a) + data +
            struct.pack('<II', len(blob), 0x004e4942) + blob)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('code')
    parser.add_argument('body_export', type=Path)
    parser.add_argument('arms_export', type=Path)
    parser.add_argument('pack', type=Path)
    parser.add_argument('--packed-mask-layout', choices=('cue-mra',),
                        help='opt into reconstructed PBR using CUE4Parse MRA packing for named MRA/MRAE maps; native Ares shader remains unverified')
    args = parser.parse_args()
    assert args.code.isascii() and args.code.isalnum(), args.code
    pack = args.pack.resolve()
    assert not pack.exists(), f'{pack} already exists; a pack is never overwritten'

    def descriptor(path):
        return {'file': path.relative_to(pack).as_posix(), 'sha256': sha(path)}

    def copy_file(src, relative):
        target = pack / relative
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(src, target)
        record = descriptor(target)
        assert record['sha256'] == sha(src), src
        return record

    tp, tp_info, tp_skeleton, tp_receipt, doc, blob, tp_mats, tp_omitted = native_view(args.body_export, args.code, '3P', args.packed_mask_layout)
    fp, fp_info, fp_skeleton, fp_receipt, _, _, fp_mats, fp_omitted = native_view(args.arms_export, args.code, '1P')
    appearance = material_carrier(doc, blob, tp_mats, args.code)
    pack.mkdir(parents=True)
    body = {'code': args.code, 'rig': copy_file(tp, 'players/body.glb'),
            'skeleton': copy_file(tp_skeleton, 'players/skeleton.json'),
            'source_mesh_info': copy_file(tp_info, 'players/mesh-info.json')}
    carrier = pack / 'players' / 'appearance.glb'
    carrier.write_bytes(appearance)
    glb(carrier)
    body['appearance'] = {**descriptor(carrier), 'kind': 'source-bind-geometry-material-carrier',
                          'source_mesh_sha256': body['rig']['sha256'], 'pose_baked': False}
    arms = {'code': args.code, 'rig': copy_file(fp, 'pov/arms.glb'),
            'mesh_info': copy_file(fp_info, 'pov/mesh-info.json'),
            'source_skeleton': copy_file(fp_skeleton, 'pov/skeleton.json'), 'materials': [],
            'source_package': load(fp_info)['SourcePackage'], 'skeleton': load(fp_info)['SkeletonPath']}
    for row in fp_mats:
        arms['materials'].append({'name': row['name'], 'base_color': copy_file(row['texture'], f"pov/base-colour-{row['index']}.png"),
                                  'double_sided': row['double_sided'], 'source_material': row['material'],
                                  'base_color_parameter': row['parameter']})
    source_materials = []
    for view, receipt, rows in (('3P', tp_receipt, tp_mats), ('1P', fp_receipt, fp_mats)):
        for row in rows:
            record = {'view': view, 'slot': row['name'], 'source_material': row['material'],
                      'definition': copy_file(row['definition'], f"source/{view}/slot-{row['index']}.json"),
                      'source_texture_sha256': sha(row['texture']), 'source_receipt_sha256': sha(receipt)}
            if row.get('normal') is not None:
                record['normal'] = {'source_texture': row['normal_source'], 'parameter': row['normal_parameter'],
                                    'source_sha256': row['normal_sha256'],
                                    'conversion': 'DirectX-to-glTF: green=255-green; opaque alpha; decoded blue/Z retained'}
            if row.get('unhandled_channels'):
                record['unhandled_channels'] = row['unhandled_channels']
            if row.get('packed_mask') is not None:
                record['packed_mask'] = {'source_texture': row['packed_mask_source'], 'parameter': row['packed_mask_parameter'],
                    'source_sha256': row['packed_mask_sha256'], 'layout': row['packed_mask_layout'],
                    'conversion': 'CUE4Parse MRA convention: RGB metallic/roughness/AO to glTF ORM (B,G,R); source alpha unused',
                    'scope': 'Reconstructed PBR transport; native Ares character shader is not verified'}
            source_materials.append(record)
    manifest = {'schema': 'mvm-agent-pack-1', 'players': [body], 'pov': [arms], 'source_materials': source_materials,
                'omitted_materials': tp_omitted + fp_omitted, 'stager_sha256': sha(Path(__file__)),
                'surface_interpretation': args.packed_mask_layout or 'base-colour-and-normals',
                'scope': 'Default S0 body and first-person arms. Source base colour and declared 3P normal maps; first-person arms remain base colour only. Optional cue-mra is reconstructed PBR, not native Ares shader parity; other packed masks are reported unhandled. The 3P appearance carries source materials for runtime skinning. The shared Core animation library is sampled by bone name.'}
    target = pack / 'agents-manifest.json'
    target.write_text(json.dumps(manifest, indent=2) + '\n', encoding='utf-8')
    print(json.dumps({'code': args.code, 'body_materials': len(tp_mats), 'pov_materials': len(fp_mats),
                      'omitted_slots': [row['slot'] for row in manifest['omitted_materials']], 'manifest_sha256': sha(target)}))


if __name__ == '__main__':
    main()
