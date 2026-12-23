"""CPU fixtures for declared character surface channels; no game or exporter is started."""
import io
import json
from pathlib import Path
import struct
import tempfile
import unittest

from PIL import Image

import stage_agent


def png(pixels, size=(2, 1)):
    image = Image.new('RGBA', size)
    image.putdata(pixels)
    output = io.BytesIO()
    image.save(output, format='PNG')
    return output.getvalue()


def glb(doc, binary=b''):
    data = json.dumps(doc).encode()
    data += b' ' * (-len(data) % 4)
    binary += b'\0' * (-len(binary) % 4)
    return (struct.pack('<III', 0x46546c67, 2, 28 + len(data) + len(binary)) +
            struct.pack('<II', len(data), 0x4e4f534a) + data +
            struct.pack('<II', len(binary), 0x004e4942) + binary)


class StageAgentMaterialsTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.material_package = '/Game/Characters/Test/S0/3P/Materials/TP_Test_MI'
        self.base_package = '/Game/Characters/Test/S0/3P/Materials/TP_Test_DF'
        self.normal_package = '/Game/Characters/Test/S0/3P/Materials/TP_Test_NM'
        self.mask_package = '/Game/Characters/Test/S0/3P/Materials/TP_Test_MRAE'
        self.base = png([(10, 20, 30, 255), (70, 80, 90, 255)])
        self.normal = png([(40, 70, 240, 0), (200, 128, 210, 42)])
        self.mask = png([(10, 60, 200, 11), (230, 140, 30, 22)])
        self.doc = {
            'asset': {'version': '2.0'}, 'nodes': [{'name': 'Root'}],
            'skins': [{'joints': [0]}], 'materials': [{'name': 'TP_Test_MI'}],
            'meshes': [{'primitives': [{'material': 0, 'indices': 0,
                'attributes': {'POSITION': 0, 'NORMAL': 1, 'TEXCOORD_0': 2,
                               'JOINTS_0': 3, 'WEIGHTS_0': 4}}]}],
            'bufferViews': [], 'buffers': [{'byteLength': 0}],
        }
        mesh_package = 'ShooterGame/Content/Characters/Test/S0/3P/Models/TP_Test_S0_Skelmesh'
        self.write(self.root / 'export' / (mesh_package + '.glb'), glb(self.doc))
        self.write_json(self.root / 'info' / (mesh_package + '.mesh-info.json'), {
            'SkeletonPath': '/Game/Characters/Test/S0/3P/Models/TP_Test_S0_Skelmesh_Skeleton.TP_Test_S0_Skelmesh_Skeleton',
            'MaterialSlots': [{'Material': self.material_package + '.TP_Test_MI'}],
        })
        self.write_json(self.root / 'info' / (mesh_package + '_Skeleton.skeleton.json'), {
            'Bones': [{'Name': 'Root'}], 'BoneTranslationRetargeting': ['Animation'],
        })
        self.write(stage_agent.export_file(self.root, self.base_package, '.png'), self.base)
        self.write(stage_agent.export_file(self.root, self.normal_package, '.png'), self.normal)
        self.write(stage_agent.export_file(self.root, self.mask_package, '.png'), self.mask)
        self.properties = {'Textures': {'Albedo': self.base_package + '.TP_Test_DF',
                                       'Normal': self.normal_package + '.TP_Test_NM',
                                       'MRAE': self.mask_package + '.TP_Test_MRAE'}}
        self.definition = stage_agent.export_file(self.root, self.material_package, '.json')
        self.write_json(self.definition, self.properties)
        self.receipt = {
            'ContainersUnchanged': True, 'Failed': False, 'NetworkEnabled': False,
            'GameLaunched': False, 'AdditionalDownloads': False,
            'Results': [{'Path': mesh_package + '.uasset', 'Objects': [{'Conversion': [{
                'Success': True,
                'ObjectPath': self.normal_package.replace('/Game/', 'ShooterGame/Content/') + '.TP_Test_NM',
                'DiskFilePaths': [str(stage_agent.export_file(self.root, self.normal_package, '.png'))],
            }, {'Success': True,
                'ObjectPath': self.mask_package.replace('/Game/', 'ShooterGame/Content/') + '.TP_Test_MRAE',
                'DiskFilePaths': [str(stage_agent.export_file(self.root, self.mask_package, '.png'))],
            }]}]}],
        }
        self.write_json(self.root / 'export-results.json', self.receipt)

    @staticmethod
    def write(path, data):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)

    def write_json(self, path, value):
        self.write(path, json.dumps(value).encode())

    def rows(self):
        return stage_agent.native_view(self.root, 'Test', '3P')[6]

    def carrier(self, rows):
        path = self.root / 'carrier.glb'
        path.write_bytes(stage_agent.material_carrier(self.doc, bytearray(), rows, 'Test'))
        return stage_agent.glb(path)

    @staticmethod
    def image(doc, blob, texture_index):
        image = doc['images'][doc['textures'][texture_index]['source']]
        view = doc['bufferViews'][image['bufferView']]
        start = view.get('byteOffset', 0)
        return bytes(blob[start:start + view['byteLength']])

    def test_declared_normal_is_embedded_in_body_carrier_with_gltf_green_orientation(self):
        rows = self.rows()
        doc, blob = self.carrier(rows)
        material = doc['materials'][0]
        self.assertIn('normalTexture', material)
        actual = Image.open(io.BytesIO(self.image(doc, blob, material['normalTexture']['index']))).convert('RGBA')
        self.assertEqual([actual.getpixel((x, 0)) for x in range(2)], [(40, 185, 240, 255), (200, 127, 210, 255)])
        self.assertEqual(self.image(doc, blob, material['pbrMetallicRoughness']['baseColorTexture']['index']), self.base)
        self.assertEqual(stage_agent.export_file(self.root, self.normal_package, '.png').read_bytes(), self.normal)
        self.assertEqual(doc['meshes'][0]['primitives'][0]['attributes'], {'POSITION': 0, 'NORMAL': 1, 'TEXCOORD_0': 2})

    def test_normal_binding_and_source_hash_are_recorded(self):
        row = self.rows()[0]
        self.assertEqual(row.get('normal_parameter'), 'Normal')
        self.assertEqual(row.get('normal_source'), self.normal_package + '.TP_Test_NM')
        self.assertEqual(row.get('normal_sha256'), stage_agent.sha(stage_agent.export_file(self.root, self.normal_package, '.png')))

    def test_texture_indices_remain_correct_after_interleaving_a_shared_normal(self):
        first = self.rows()[0]
        second_base = png([(1, 2, 3, 255), (4, 5, 6, 255)])
        second_file = self.root / 'second.png'
        second_file.write_bytes(second_base)
        second = dict(first, index=1, name='Second', texture=second_file)
        self.doc['meshes'][0]['primitives'].append(dict(self.doc['meshes'][0]['primitives'][0], material=1))
        doc, blob = self.carrier([first, second])
        a, b = doc['materials']
        self.assertEqual(a['normalTexture'], b['normalTexture'])
        self.assertEqual(self.image(doc, blob, b['pbrMetallicRoughness']['baseColorTexture']['index']), second_base)
        self.assertEqual(len(doc['images']), 3)

    def test_first_person_staging_does_not_advertise_unconsumed_normal_channels(self):
        package = 'ShooterGame/Content/Characters/Test/S0/1P/Models/FP_Test_S0_Skelmesh'
        self.write(self.root / 'export' / (package + '.glb'), glb(self.doc))
        skeleton = '/Game/Characters/Test/S0/1P/Models/FP_Test_S0_Skelmesh_Skeleton.FP_Test_S0_Skelmesh_Skeleton'
        self.write_json(self.root / 'info' / (package + '.mesh-info.json'), {
            'SkeletonPath': skeleton, 'MaterialSlots': [{'Material': self.material_package + '.TP_Test_MI'}]})
        self.write_json(self.root / 'info' / (package + '_Skeleton.skeleton.json'), {
            'Bones': [{'Name': 'Root'}], 'BoneTranslationRetargeting': ['Animation']})
        self.receipt['Results'].append({'Path': package + '.uasset'})
        self.write_json(self.root / 'export-results.json', self.receipt)
        row = stage_agent.native_view(self.root, 'Test', '1P')[6][0]
        for field in ('normal', 'normal_source', 'normal_sha256'):
            self.assertNotIn(field, row)

    def test_normal_alias_is_supported_without_filename_guessing(self):
        self.properties['Textures']['PM_Normals'] = self.properties['Textures'].pop('Normal')
        self.write_json(self.definition, self.properties)
        self.assertEqual(self.rows()[0].get('normal_parameter'), 'PM_Normals')

    def test_missing_declared_normal_is_rejected(self):
        stage_agent.export_file(self.root, self.normal_package, '.png').unlink()
        with self.assertRaises(AssertionError):
            self.rows()

    def test_normal_must_be_in_successful_export_receipt(self):
        self.receipt['Results'][0]['Objects'][0]['Conversion'][0]['Success'] = False
        self.write_json(self.root / 'export-results.json', self.receipt)
        with self.assertRaises(AssertionError):
            self.rows()

    def test_conflicting_normal_aliases_are_rejected(self):
        self.properties['Textures']['PM_Normals'] = '/Game/Other.Other'
        self.write_json(self.definition, self.properties)
        with self.assertRaises(AssertionError):
            self.rows()

    def test_no_normal_keeps_base_colour_only_material(self):
        self.properties['Textures'].pop('Normal')
        self.write_json(self.definition, self.properties)
        doc, _ = self.carrier(self.rows())
        self.assertNotIn('normalTexture', doc['materials'][0])
        self.assertEqual(len(doc['images']), 1)

    def test_packed_masks_are_diagnosed_and_never_guessed_as_gltf_channels(self):
        rows = self.rows()
        self.assertEqual(rows[0].get('unhandled_channels'), [{'parameter': 'MRAE',
            'source_texture': self.mask_package + '.TP_Test_MRAE',
            'reason': 'Native packed-mask channel layout is not verified; not bound as glTF ORM.'}])
        doc, _ = self.carrier(rows)
        self.assertNotIn('metallicRoughnessTexture', doc['materials'][0]['pbrMetallicRoughness'])
        self.assertNotIn('occlusionTexture', doc['materials'][0])

    def test_explicit_cue_mra_carrier_moves_rgb_to_orm_and_ignores_native_alpha(self):
        row = dict(self.rows()[0], packed_mask=stage_agent.export_file(self.root, self.mask_package, '.png'),
                   packed_mask_layout='cue-mra')
        doc, blob = self.carrier([row])
        material = doc['materials'][0]
        pbr = material['pbrMetallicRoughness']
        self.assertIn('metallicRoughnessTexture', pbr)
        self.assertEqual(pbr['metallicFactor'], 1)
        self.assertEqual(material['occlusionTexture'], pbr['metallicRoughnessTexture'])
        image = Image.open(io.BytesIO(self.image(doc, blob, pbr['metallicRoughnessTexture']['index']))).convert('RGBA')
        self.assertEqual([image.getpixel((x, 0)) for x in range(2)], [(200, 60, 10, 255), (30, 140, 230, 255)])
        self.assertNotIn('emissiveTexture', material)
        self.assertEqual(stage_agent.export_file(self.root, self.mask_package, '.png').read_bytes(), self.mask)

    def test_carrier_refuses_an_unlabelled_packed_mask(self):
        row = dict(self.rows()[0], packed_mask=stage_agent.export_file(self.root, self.mask_package, '.png'))
        with self.assertRaises(AssertionError):
            self.carrier([row])

    def test_cue_mra_opt_in_records_the_declared_source_and_hash(self):
        row = stage_agent.native_view(self.root, 'Test', '3P', 'cue-mra')[6][0]
        self.assertEqual(row['packed_mask_layout'], 'cue-mra')
        self.assertEqual(row['packed_mask_source'], self.mask_package + '.TP_Test_MRAE')
        self.assertEqual(row['packed_mask_sha256'], stage_agent.sha(stage_agent.export_file(self.root, self.mask_package, '.png')))
        self.assertNotIn('unhandled_channels', row)

    def test_cue_mra_opt_in_requires_a_successful_native_mask_export(self):
        self.receipt['Results'][0]['Objects'][0]['Conversion'][1]['Success'] = False
        self.write_json(self.root / 'export-results.json', self.receipt)
        with self.assertRaises(AssertionError):
            stage_agent.native_view(self.root, 'Test', '3P', 'cue-mra')

    def test_cue_mra_opt_in_refuses_conflicting_mask_aliases(self):
        self.properties['Textures']['PM_SpecularMasks'] = '/Game/Other.Other'
        self.write_json(self.definition, self.properties)
        with self.assertRaises(AssertionError):
            stage_agent.native_view(self.root, 'Test', '3P', 'cue-mra')

    def test_cue_mra_does_not_guess_layout_of_an_unnamed_fallback_mask(self):
        self.properties['Textures']['PM_SpecularMasks'] = self.properties['Textures'].pop('MRAE')
        self.write_json(self.definition, self.properties)
        row = stage_agent.native_view(self.root, 'Test', '3P', 'cue-mra')[6][0]
        self.assertNotIn('packed_mask', row)
        self.assertEqual(row['unhandled_channels'][0]['parameter'], 'PM_SpecularMasks')



class SlotMaterialTests(unittest.TestCase):
    def slot(self, name, material=None):
        return {'Slot': name, 'Material': material and f'/Game/M/{material}.{material}'}

    def test_a_material_goes_by_its_own_name_before_a_slot_name(self):
        slots = [self.slot('Body_MI', 'Glass_MI'), self.slot('Body_MI', 'Body_MI'), self.slot('Eye_Slot', 'Eye_MI')]
        self.assertEqual([stage_agent.slot_material(Path('unused'), slots, name) for name in ('Glass_MI', 'Body_MI', 'Eye_Slot')],
                         ['/Game/M/Glass_MI.Glass_MI', '/Game/M/Body_MI.Body_MI', '/Game/M/Eye_MI.Eye_MI'])
        with self.assertRaises(AssertionError): stage_agent.slot_material(Path('unused'), slots, 'Other_MI')

    def test_a_slot_read_without_a_material_uses_the_exported_definition(self):
        slots = [self.slot('Arms_MAT')]
        with tempfile.TemporaryDirectory() as folder:
            content = Path(folder) / 'export' / 'ShooterGame' / 'Content' / 'Arms'; content.mkdir(parents=True)
            with self.assertRaises(AssertionError): stage_agent.slot_material(Path(folder), slots, 'Overlay_MI')
            (content / 'Overlay_MI.json').write_text('{}', encoding='utf-8')
            self.assertEqual(stage_agent.slot_material(Path(folder), slots, 'Overlay_MI'), '/Game/Arms/Overlay_MI.Overlay_MI')
        self.assertIsNone(stage_agent.slot_material(Path('unused'), slots, 'None'))


if __name__ == '__main__':
    unittest.main()
