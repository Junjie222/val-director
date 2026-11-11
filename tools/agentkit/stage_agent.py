"""Stage one agent pack (default third-person body and first-person arms) from two CharacterAssetExport outputs.

Usage: stage_agent.py <Code> <body export dir> <arms export dir> <new pack dir>
The pack holds the two meshes, their skeletons, source base-colour textures and an agents-manifest.json (mvm-agent-pack-1) that pins
every file. It is game-derived data for local use: never distribute it."""

import argparse
import copy
import hashlib
import json
from pathlib import Path
import shutil
import struct


def sha(path):
    with path.open('rb') as source:
        return hashlib.file_digest(source, 'sha256').hexdigest()


def load(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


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


def native_view(root, code, view):
    prefix = {'3P': 'TP', '1P': 'FP'}[view]
    package = Path(f'ShooterGame/Content/Characters/{code}/S0/{view}/Models/{prefix}_{code}_S0_Skelmesh')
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
    doc, blob = glb(path)
    assert len(doc['meshes']) == len(doc['skins']) == 1, path
    skeleton_info = load(skeleton)
    skeleton_names = {bone['Name'] for bone in skeleton_info['Bones']}
    assert len(skeleton_info['Bones']) == len(skeleton_info['BoneTranslationRetargeting']), skeleton
    assert all(doc['nodes'][i]['name'] in skeleton_names for i in doc['skins'][0]['joints']), skeleton
    materials, omitted = [], []
    for i, material in enumerate(doc['materials']):
        name = material['name']
        paths = {slot['Material'] for slot in mesh['MaterialSlots'] if slot.get('Material') and
                 (slot['Material'].split('.', 1)[0].rsplit('/', 1)[-1] == name or slot.get('Slot') == name)}
        assert len(paths) == 1, (path, name, paths)
        material_path = paths.pop()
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
        materials.append({'index': i, 'name': name, 'texture': texture, 'definition': definition,
                          'material': material_path, 'parameter': parameter,
                          'double_sided': bool(material.get('doubleSided') or overrides.get('TwoSided') or overrides.get('bTwoSided'))})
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
    for index, row in enumerate(materials):
        blob.extend(b'\0' * (-len(blob) % 4))
        png = row['texture'].read_bytes()
        view_index = len(carrier['bufferViews'])
        carrier['bufferViews'].append({'buffer': 0, 'byteOffset': len(blob), 'byteLength': len(png)})
        blob.extend(png)
        carrier['images'].append({'mimeType': 'image/png', 'bufferView': view_index})
        carrier['textures'].append({'source': index, 'sampler': 0})
        carrier['materials'].append({'name': row['name'], 'doubleSided': row['double_sided'],
                                     'pbrMetallicRoughness': {'baseColorTexture': {'index': index}, 'metallicFactor': 0, 'roughnessFactor': 1}})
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

    tp, tp_info, tp_skeleton, tp_receipt, doc, blob, tp_mats, tp_omitted = native_view(args.body_export, args.code, '3P')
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
            source_materials.append({'view': view, 'slot': row['name'], 'source_material': row['material'],
                                     'definition': copy_file(row['definition'], f"source/{view}/slot-{row['index']}.json"),
                                     'source_texture_sha256': sha(row['texture']), 'source_receipt_sha256': sha(receipt)})
    manifest = {'schema': 'mvm-agent-pack-1', 'players': [body], 'pov': [arms], 'source_materials': source_materials,
                'omitted_materials': tp_omitted + fp_omitted, 'stager_sha256': sha(Path(__file__)),
                'scope': 'Default S0 body and first-person arms. Source base colour only. The 3P appearance carries source materials for runtime skinning. The shared Core animation library is sampled by bone name.'}
    target = pack / 'agents-manifest.json'
    target.write_text(json.dumps(manifest, indent=2) + '\n', encoding='utf-8')
    print(json.dumps({'code': args.code, 'body_materials': len(tp_mats), 'pov_materials': len(fp_mats),
                      'omitted_slots': [row['slot'] for row in manifest['omitted_materials']], 'manifest_sha256': sha(target)}))


if __name__ == '__main__':
    main()
