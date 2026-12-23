"""Files whose full path passes Windows' 259-character limit. Needs no game files; it does not switch the system's own long-path setting."""
import os
import shutil
import struct
import tempfile
import unittest
import zlib

from mk_assemble import resize_images
from mk_common import long_path, plain_path, read_json, write_json


def png(width, height):
    chunk = lambda kind, data: struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data))
    rows = b''.join(b'\0' + b'\x40\x80\xc0' * width for _ in range(height))
    return b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', width, height, 8, 2, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(rows)) + chunk(b'IEND', b'')


@unittest.skipUnless(os.name == 'nt', 'Windows paths')
class LongPathTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = long_path(temporary.name)
        self.addCleanup(self.remove)
        self.deep = self.root / 'export' / ('a' * 80) / ('b' * 80) / ('c' * 80)
        self.deep.mkdir(parents=True)
        self.assertGreater(len(plain_path(self.deep)), 260)

    def remove(self):
        shutil.rmtree(self.root / 'export', ignore_errors=True)

    def test_form(self):
        self.assertEqual(long_path(long_path('C:/a/b')), long_path('C:/a/b'))
        self.assertEqual(plain_path(long_path('C:/a/b')), 'C:\\a\\b')
        self.assertEqual(plain_path('C:/a'), 'C:/a')

    def test_json_round_trip_and_search(self):
        write_json(self.deep / 'provenance.json', dict(ok=True))
        self.assertTrue(read_json(self.deep / 'provenance.json')['ok'])
        self.assertEqual([p.name for p in self.root.rglob('*.json')], ['provenance.json'])

    def test_windows_powershell_resizes_a_deep_image(self):
        source, target = self.deep / 'source.png', self.root / 'work' / 'small.png'
        source.write_bytes(png(8, 4))
        rows = resize_images([(str(source), str(target), 4)], self.root / 'work')
        self.assertNotIn('error', rows[str(target)], rows)
        self.assertEqual((rows[str(target)]['w'], rows[str(target)]['h']), (4, 2))


if __name__ == '__main__':
    unittest.main()
