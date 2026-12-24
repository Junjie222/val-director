import struct
import tempfile
import unittest
import zlib
from pathlib import Path

from mapkit import Checks, require_verified
from mk_common import sha256, write_json
from mk_glb import GlbWriter
from mk_materials import materials_verify


class VerificationExitTests(unittest.TestCase):
    def test_partial_verdict_cannot_exit_successfully(self):
        for total in ('total', 'of', 'checks'):
            with self.assertRaises(SystemExit) as error:
                require_verified({'passed': 25, total: 26}, 'source')
            self.assertNotEqual(error.exception.code, 0)

    def test_full_verdict_accepts_each_current_report_schema(self):
        for total in ('total', 'of', 'checks'):
            require_verified({'passed': 26, total: 26}, 'source')

    def test_missing_or_empty_verdict_is_not_success(self):
        for report in ({}, {'passed': 0, 'total': 0}, {'passed': True, 'total': 1}):
            with self.assertRaises(SystemExit):
                require_verified(report, 'source')

    def test_a_whole_run_goes_on_and_names_every_failed_check(self):
        made = []
        with self.assertRaises(SystemExit) as error, Checks(True) as checks:
            checks.add({'passed': 22, 'of': 23}, 'lighting')
            made.append('environment')
            checks.add({'passed': 26, 'total': 26}, 'environment')
            checks.add({'passed': 31, 'total': 32}, 'materials')
        self.assertEqual(made, ['environment'])
        self.assertIn('lighting validation failed: 22/23', error.exception.code)
        self.assertIn('materials validation failed: 31/32', error.exception.code)
        self.assertNotIn('environment validation', error.exception.code)
        with self.assertRaises(SystemExit) as error, Checks(True) as checks:
            checks.add({'passed': 1, 'total': 2}, 'geometry')
            raise ValueError('no light data')  # a later stage that cannot work with what failed before
        self.assertIn('geometry validation failed', error.exception.code)
        self.assertIn('no light data', error.exception.code)
        with self.assertRaises(SystemExit), Checks(False) as checks:
            checks.add({'passed': 1, 'total': 2}, 'geometry')
            self.fail('a single stage stops at once')
        with Checks(True) as checks:
            checks.add({'passed': 2, 'total': 2}, 'geometry')


class MaterialVerificationTests(unittest.TestCase):
    def test_native_mra_texture_requires_two_pixels_per_axis(self):
        def chunk(kind, data):
            return struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data))

        for width, height, accepted in ((2, 2, True), (1, 2, False), (2, 1, False)):
            with self.subTest(width=width, height=height), tempfile.TemporaryDirectory() as temporary:
                root = Path(temporary)
                scene = root / 'scene.glb'
                scene.write_bytes(GlbWriter({'version': '2.0'}).encode()[0])
                target = root / 'materials'
                layer = target / 'source-mra'
                layer.mkdir(parents=True)
                png = layer / 'NativeMra.png'
                pixels = (b'\0' + b'\x18\x50\xc0' * width) * height
                png_bytes = (b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', width, height, 8, 2, 0, 0, 0))
                             + chunk(b'IDAT', zlib.compress(pixels)) + chunk(b'IEND', b''))
                png.write_bytes(png_bytes)
                material = layer / 'NativeMaterial.json'
                native_ref = '/Game/Test/NativeMra.NativeMra'
                write_json(material, {'Textures': {'MRA': native_ref}, 'Parameters': {'BlendMode': 0, 'HasTopSpecularMasks': True}})
                manifest = layer / 'source-mra-bindings.json'
                write_json(manifest, {'SceneSha256': sha256(scene), 'Bindings': [{
                    'Material': 'NativeMaterial', 'MaterialFile': material.name, 'MaterialSha256': sha256(material),
                    'Mra': native_ref, 'MraFile': png.name, 'MraSha256': sha256(png),
                }]})
                write_json(target / 'materials-evidence.json', {
                    'scene': {'file': str(scene), 'sha256': sha256(scene)}, 'materials': {}, 'rule_sets': {'alpha': []},
                    'products': {'mra': {'file': 'source-mra/' + manifest.name, 'sha256': sha256(manifest), 'count': 1}},
                })

                report = materials_verify(root, '/Game/Maps/Test/Test')

                self.assertEqual(report['passed'] == report['total'], accepted)
                self.assertEqual((target / 'map-pack-layers.json').exists(), accepted)
                self.assertEqual(png.read_bytes(), png_bytes)
                if accepted:
                    manifest_bytes = manifest.read_bytes()
                    manifest.unlink()
                    retry = materials_verify(root, '/Game/Maps/Test/Test')
                    self.assertLess(retry['passed'], retry['total'])
                    self.assertFalse((target / 'map-pack-layers.json').exists())
                    manifest.write_bytes(manifest_bytes)
                    retry = materials_verify(root, '/Game/Maps/Test/Test')
                    self.assertEqual(retry['passed'], retry['total'])
                    self.assertTrue((target / 'map-pack-layers.json').exists())


if __name__ == '__main__':
    unittest.main()
