import json
import os
from pathlib import Path
import struct
import tempfile
import unittest
import zlib

import make_map_pack as pack


def png(path, rgba=(255, 255, 255, 255), width=1, height=1, filtering=0):
    def chunk(kind, data):
        return struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data))
    compressor=zlib.compressobj(1);compressed=[];previous=bytes(width*4)
    for _ in range(height):
        pixels=bytes(rgba)*width;row=bytearray(pixels)
        if filtering:
            for i,pixel in enumerate(pixels):
                left=pixels[i-4] if i>=4 else 0;up=previous[i];upper=previous[i-4] if i>=4 else 0
                p=left+up-upper;distances=[abs(p-left),abs(p-up),abs(p-upper)];paeth=(left,up,upper)[distances.index(min(distances))]
                row[i]=(pixel-(0,left,up,(left+up)//2,paeth)[filtering])&255
        compressed.append(compressor.compress(bytes([filtering])+row));previous=pixels
    compressed.append(compressor.flush())
    path.write_bytes(b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', width, height, 8, 6, 0, 0, 0)) + chunk(b'IDAT', b''.join(compressed)) + chunk(b'IEND', b''))


class SkyMapPackTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(prefix='mvm-sky-pack-', dir=os.environ.get('TEMP'))
        self.root = Path(self.tmp.name)
        self.exports = self.root / 'export'
        self.out = self.root / 'pack'
        self.out.mkdir()

    def tearDown(self):
        self.tmp.cleanup()

    def sky(self, name, product='sky', alpha=False, rgba=(255, 255, 255, 255), triangles=1, size=(1,1)):
        folder = self.root / name
        folder.mkdir()
        image = folder / 'same-name.png'
        png(image, rgba,*size)
        glb = folder / 'same-name.glb'
        doc = {'meshes': [{'primitives': [{'attributes': {'POSITION': 0}, 'indices': 1}]}], 'accessors': [{'count': 3}, {'count': triangles * 3}]}
        data = json.dumps(doc).encode()
        data += b' ' * (-len(data) % 4)
        glb.write_bytes(struct.pack('<4sII', b'glTF', 2, 20 + len(data)) + struct.pack('<I4s', len(data), b'JSON') + data)
        package = 'ShooterGame/Content/' + name + '.uasset'
        props = self.exports / 'job' / 'materials' / ('ShooterGame/Content/' + name + '.properties.json')
        props.parent.mkdir(parents=True, exist_ok=True)
        props.write_text(json.dumps({'Properties': {'TextureParameterValues': [{'ParameterInfo': {'Name': 'Diffuse'}, 'ParameterValue': {'ObjectName': "Texture2D'same-name'"}}]}}))
        effective = self.exports / 'job' / 'export' / ('ShooterGame/Content/' + name + '.json')
        effective.parent.mkdir(parents=True, exist_ok=True)
        effective.write_text(json.dumps({'Textures': {'Diffuse': '/Game/same-name.same-name'}, 'Parameters': {'Switches': {'Use Alpha As Emissive': alpha}, 'Colors': {'Emissive Mult': {'R': 10, 'G': 6.400002, 'B': 2.6}}}}))
        ev = {'summary': {'product': product, 'sha256': pack.sha(glb), 'triangles': triangles},
              'materials': [{'package': package, 'name': name, 'shading': 'MSM_Unlit', 'blend': 'BLEND_Opaque'}],
              'images': [{'source': str(image), 'source_sha256': pack.sha(image), 'source_size': list(size)}]}
        glb.with_name(glb.stem + '.evidence.json').write_text(json.dumps(ev))
        return glb, image, effective

    def test_legacy_dome_is_preserved(self):
        dome, _, _ = self.sky('base')
        result = pack.sky_dome(self.out, dome, self.exports)
        self.assertEqual(result['emissive_linear'], [1.0, 1.0, 1.0])
        self.assertNotIn('additional', result)
        pack.validate_layer_pins(self.out, result)

    def test_two_parts_keep_independent_files_and_native_emission(self):
        dome, _, _ = self.sky('base')
        sun, _, _ = self.sky('sun', 'sky-part-001', alpha=True)
        result = pack.sky_dome(self.out, dome, self.exports, [sun])
        self.assertEqual(result['additional'][0]['emissive_linear'], [10.0, 6.400002, 2.6])
        self.assertNotEqual(result['mesh']['file'], result['additional'][0]['mesh']['file'])
        self.assertNotEqual(result['texture']['file'], result['additional'][0]['texture']['file'])
        self.assertEqual(result['additional'][0]['emissive_proof']['constant_source_rgba'], [255, 255, 255, 255])
        pack.validate_layer_pins(self.out, result)

    def test_variable_alpha_is_rejected(self):
        dome, _, _ = self.sky('base')
        sun, _, _ = self.sky('sun', 'sky-part-001', alpha=True, rgba=(255, 255, 255, 128))
        with self.assertRaisesRegex((ValueError, SystemExit), 'constant white'):
            pack.sky_dome(self.out, dome, self.exports, [sun])

    def test_nonwhite_rgb_cannot_stand_in_for_alpha_emission(self):
        dome, _, _ = self.sky('base')
        sun, _, _ = self.sky('sun', 'sky-part-001', alpha=True, rgba=(10, 20, 30, 255))
        with self.assertRaisesRegex((ValueError, SystemExit), 'constant white'):
            pack.sky_dome(self.out, dome, self.exports, [sun])

    def test_changed_source_texture_is_rejected(self):
        dome, image, _ = self.sky('base')
        png(image, (0, 0, 0, 255))
        with self.assertRaisesRegex((ValueError, SystemExit), 'changed'):
            pack.sky_dome(self.out, dome, self.exports)

    def test_changed_additional_output_is_checked_recursively(self):
        dome, _, _ = self.sky('base')
        sun, _, _ = self.sky('sun', 'sky-part-001', alpha=True)
        result = pack.sky_dome(self.out, dome, self.exports, [sun])
        target = self.out / result['additional'][0]['texture']['file']
        replacement = target.with_suffix('.replacement')
        replacement.write_bytes(b'changed')
        os.replace(replacement, target)
        with self.assertRaises((ValueError, AssertionError, SystemExit)):
            pack.validate_layer_pins(self.out, result)

    def test_aggregate_triangles_are_bounded(self):
        dome, _, _ = self.sky('base', triangles=150001)
        sun, _, _ = self.sky('sun', 'sky-part-001', triangles=50000)
        with self.assertRaisesRegex((ValueError, SystemExit), 'triangle'):
            pack.sky_dome(self.out, dome, self.exports, [sun])

    def test_extra_count_is_bounded_before_staging(self):
        dome, _, _ = self.sky('base')
        with self.assertRaisesRegex((ValueError, SystemExit), '16'):
            pack.sky_dome(self.out, dome, self.exports, [dome] * 17)

    def test_aggregate_pixels_are_bounded(self):
        dome, _, _ = self.sky('base',size=(8000,4001))
        sun, _, _ = self.sky('sun','sky-part-001',size=(8000,4001))
        with self.assertRaisesRegex((ValueError,SystemExit),'pixels'):
            pack.sky_dome(self.out,dome,self.exports,[sun])

    def test_constant_white_proof_decodes_every_png_filter(self):
        for filtering in range(5):
            path=self.root/f'filter-{filtering}.png';png(path,width=3,height=2,filtering=filtering)
            with self.subTest(filter=filtering):
                self.assertEqual(pack.constant_white_png(path)['pixels_verified'],6)

    def test_corrupt_png_crc_is_rejected(self):
        image=self.root/'crc.png';png(image);data=bytearray(image.read_bytes());data[-1]^=1;image.write_bytes(data)
        with self.assertRaisesRegex(ValueError,'CRC'):
            pack.constant_white_png(image)

    def test_extra_must_be_mapkit_sky_part(self):
        dome, _, _ = self.sky('base')
        sun, _, _ = self.sky('sun', 'world')
        with self.assertRaisesRegex((ValueError, SystemExit), 'sky'):
            pack.sky_dome(self.out, dome, self.exports, [sun])

    def test_nested_pin_cannot_escape_pack(self):
        with self.assertRaises((ValueError, AssertionError, SystemExit)):
            pack.validate_layer_pins(self.out, {'additional': [{'mesh': {'file': '../escape.glb', 'sha256': '0' * 64}}]})


if __name__ == '__main__':
    unittest.main()
