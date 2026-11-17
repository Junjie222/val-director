import importlib.util
import hashlib
import json
from pathlib import Path
import struct
import tempfile
import unittest

MODULE = Path(__file__).with_name('render_scene.py')
spec = importlib.util.spec_from_file_location('render_scene', MODULE) if MODULE.exists() else None
renderer = importlib.util.module_from_spec(spec) if spec else None
if renderer:
    spec.loader.exec_module(renderer)


class PhotographicContractTests(unittest.TestCase):
    def test_renderer_exists(self):
        self.assertTrue(MODULE.exists(), 'Photographic still renderer has not been implemented')

    @unittest.skipUnless(renderer, 'implementation missing')
    def test_material_family_keeps_character_hair_and_eyes_separate(self):
        self.assertEqual(renderer.material_family('TP_Wushu_S0_TattooMI', 'character'), 'character')
        self.assertEqual(renderer.material_family('TP_Wushu_S0_Hair_MI', 'character'), 'hair')
        self.assertEqual(renderer.material_family('TP_Core_Eye_MI', 'character'), 'eye')
        self.assertEqual(renderer.material_family('AK_Receiver', 'weapon'), 'weapon')

    @unittest.skipUnless(renderer, 'implementation missing')
    def test_world_materials_are_conservative(self):
        for name, expected in [('M_WoodCrate', 'wood'), ('M_WhitePlaster', 'plaster'),
                               ('M_Concrete_Floor', 'stone'), ('M_Grass_Ground', 'ground'),
                               ('Brick_M0_LongBrickBlendPlasterRed_MI', 'plaster'),
                               ('Beam_0_M0_RoofSupport_MI', 'wood'), ('M_Metal_Beam', None),
                               ('M_CharacterPoster', None), ('M_Glass_Window', None)]:
            self.assertEqual(renderer.material_family(name, 'world'), expected)

    @unittest.skipUnless(renderer, 'implementation missing')
    def test_camera_and_render_contract(self):
        scene = {'schema': 'mvm-photographic-scene-1', 'camera': {
            'position': [1, 2, 3], 'forward': [0, 1, 0], 'up': [0, 0, 1],
            'horizontalFovDegrees': 50}, 'render': {'width': 64, 'height': 64, 'samples': 4}}
        renderer.validate_scene(scene)
        scene['camera']['up'] = [0, 1, 0]
        with self.assertRaises(ValueError):
            renderer.validate_scene(scene)

    @unittest.skipUnless(renderer, 'implementation missing')
    def test_asset_paths_cannot_escape_scene(self):
        with tempfile.TemporaryDirectory(dir=Path(__file__).parents[2] / '.local') as temp:
            root = Path(temp)
            with self.assertRaises(ValueError):
                renderer.local_file(root, '../escape.png')
            with self.assertRaises(ValueError):
                renderer.local_file(root, str(root / 'absolute.png'))

    @unittest.skipUnless(renderer, 'implementation missing')
    def test_material_pack_hashes_are_checked(self):
        with tempfile.TemporaryDirectory(dir=Path(__file__).parents[2] / '.local') as temp:
            root = Path(temp)
            (root / 'texture.png').write_bytes(b'not a matching texture')
            (root / 'manifest.json').write_text(json.dumps({'schema': 'mvm-photographic-materials-1',
                'materials': {'wood': {'diffuse': 'texture.png', 'tileMeters': 1,
                'sha256': {'texture.png': '0' * 64}}}}))
            with self.assertRaises(ValueError):
                renderer.load_material_pack(root)

    @unittest.skipUnless(renderer, 'implementation missing')
    def test_existing_output_is_preserved_before_loading_blender(self):
        with tempfile.TemporaryDirectory(dir=Path(__file__).parents[2] / '.local') as temp:
            root = Path(temp)
            output = root / 'existing.png'
            output.write_bytes(b'owner output')
            with self.assertRaises(FileExistsError):
                renderer.main([str(root), str(output)])
            self.assertEqual(output.read_bytes(), b'owner output')

    @unittest.skipUnless(renderer, 'implementation missing')
    def test_camera_fill_rejects_invalid_power_and_preserves_owner_lighting(self):
        scene = {'schema': 'mvm-photographic-scene-1', 'camera': {
            'position': [1, 2, 3], 'forward': [0, 1, 0], 'up': [0, 0, 1],
            'horizontalFovDegrees': 50}, 'render': {'width': 64, 'height': 64, 'samples': 4}}
        for invalid in (-1, float('nan'), float('inf'), '120', True):
            scene['lighting'] = {'cameraFillPower': invalid}
            with self.subTest(power=invalid), self.assertRaises(ValueError):
                renderer.validate_scene(scene)
        for value in (0, 120, 2000):
            scene['lighting'] = {'cameraFillPower': value, 'sunStrength': 24, 'skyStrength': 8}
            renderer.validate_scene(scene)
            self.assertEqual(scene['lighting']['cameraFillPower'], value)
            self.assertEqual(scene['lighting']['sunStrength'], 24)
            self.assertEqual(scene['lighting']['skyStrength'], 8)

    def test_linear_plate_contract_preserves_hdr_and_flips_blender_rows(self):
        self.assertTrue(hasattr(renderer, 'write_scene_linear_plate'), 'Scene-linear transport is missing')
        # Blender pixels begin at the bottom-left. Each pixel is deliberately distinct,
        # and a channel above one proves the plate is not display-clipped.
        bottom_up = [4, .25, .5, 1, 2, .5, .75, 1,
                     .125, 1, .25, 1, .5, 2, .125, 1]
        with tempfile.TemporaryDirectory() as temp:
            plate = Path(temp) / 'plate.rgba32f'
            details = renderer.write_scene_linear_plate(plate, 2, 2, bottom_up)
            raw = plate.read_bytes()
            self.assertEqual(struct.unpack('<8sII', raw[:16]), (b'MVMPHOTO', 2, 2))
            self.assertEqual(len(raw), 16 + 2 * 2 * 4 * 4)
            self.assertEqual(struct.unpack('<16f', raw[16:]), tuple(bottom_up[8:] + bottom_up[:8]))
            self.assertEqual(details['colorSpace'], 'scene-linear Rec.709')
            self.assertEqual(details['orientation'], 'top-down')
            self.assertEqual(details['sha256'], hashlib.sha256(raw).hexdigest())
            self.assertFalse(details['graded'])

    def test_linear_plate_rejects_incomplete_or_nonfinite_data_and_existing_output(self):
        self.assertTrue(hasattr(renderer, 'write_scene_linear_plate'), 'Scene-linear transport is missing')
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / 'plate.rgba32f'
            for pixels in ([1, 2, 3], [1, 2, float('nan'), 1], [1, 2, float('inf'), 1]):
                with self.subTest(pixels=pixels), self.assertRaises(ValueError):
                    renderer.write_scene_linear_plate(path, 1, 1, pixels)
                self.assertFalse(path.exists())
            path.write_bytes(b'owner plate')
            with self.assertRaises(FileExistsError):
                renderer.write_scene_linear_plate(path, 1, 1, [1, 2, 3, 1])
            self.assertEqual(path.read_bytes(), b'owner plate')

    def test_effective_native_sun_rgb_is_preserved_without_legacy_warmth(self):
        self.assertTrue(hasattr(renderer, 'sun_rgb'), 'Native sun RGB transport is missing')
        effective = [1.4752303129, .9160367379, .5439229750]
        self.assertEqual(renderer.sun_rgb({'sunRgb': effective, 'sunWarmth': 0}), tuple(effective))
        self.assertEqual(renderer.sun_rgb({'sunWarmth': 1}), (1, .86, .72))

    def test_native_finish_and_sun_rgb_contract_rejects_invalid_metadata(self):
        scene = {'schema': 'mvm-photographic-scene-1', 'camera': {
            'position': [1, 2, 3], 'forward': [0, 1, 0], 'up': [0, 0, 1],
            'horizontalFovDegrees': 50}, 'render': {'width': 64, 'height': 64, 'samples': 4}}
        for value in ('true', 1, None):
            scene['render']['nativeFinish'] = value
            with self.subTest(nativeFinish=value), self.assertRaises(ValueError):
                renderer.validate_scene(scene)
        scene['render']['nativeFinish'] = True
        for value in ([-1, 1, 1], [1, float('inf'), 1], [1, 1], [True, 1, 1]):
            scene['lighting'] = {'sunRgb': value}
            with self.subTest(sunRgb=value), self.assertRaises(ValueError):
                renderer.validate_scene(scene)
        scene['lighting'] = {'sunRgb': [1.475, .916, .544]}
        renderer.validate_scene(scene)

    def test_existing_linear_plate_is_preserved_before_loading_blender(self):
        scene = {'schema': 'mvm-photographic-scene-1', 'camera': {
            'position': [1, 2, 3], 'forward': [0, 1, 0], 'up': [0, 0, 1],
            'horizontalFovDegrees': 50},
            'render': {'width': 16, 'height': 16, 'samples': 1, 'nativeFinish': True}}
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            (root / 'scene.json').write_text(json.dumps(scene), encoding='utf-8')
            output = root / 'new.png'
            plate = Path(str(output) + '.scene-linear.rgba32f')
            plate.write_bytes(b'owner linear plate')
            with self.assertRaises(FileExistsError):
                renderer.main([str(root), str(output)])
            self.assertEqual(plate.read_bytes(), b'owner linear plate')
            self.assertFalse(output.exists())


if __name__ == '__main__':
    unittest.main()
