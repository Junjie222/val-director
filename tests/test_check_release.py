"""check_release must refuse what does not belong in a download, and pack the same folder to the same zip."""
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
import zipfile

SOURCE = Path(__file__).resolve().parents[1] / 'tools' / 'release' / 'check_release.py'
spec = importlib.util.spec_from_file_location('check_release', SOURCE)
release = importlib.util.module_from_spec(spec)
spec.loader.exec_module(release)


class CheckReleaseTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = Path(self.temp.name) / 'app'
        for name in release.REQUIRED:
            self.put(name, b'{}' if name.endswith('.json') else b'plain text')

    def tearDown(self):
        self.temp.cleanup()

    def put(self, name, data):
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data if isinstance(data, bytes) else data.encode('utf-8'))

    def refused(self, name, data=b'x', private=(), word=None):
        self.put(name, data)
        problems = release.check(self.root, private)
        self.assertTrue(any(line.startswith(name + ':') and (word is None or word in line) for line in problems), problems)
        (self.root / name).unlink()
        self.assertEqual(release.check(self.root, private), [])

    def test_clean_folder_passes(self):
        self.put('replay-tools/python/python312.zip', b'PK')
        self.put('map-tools/python/python312._pth', b'python312.zip')
        self.assertEqual(release.check(self.root, ['Someone']), [])

    def test_missing_part(self):
        (self.root / 'looks/cel-ink.glsl').unlink()
        self.assertEqual(release.check(self.root), ['looks/cel-ink.glsl: missing'])

    def test_game_files(self):
        for name in ('a.vrf', 'a.pak', 'a.ucas', 'a.utoc', 'a.glb', 'a.wem', 'a.usmap', 'a.bin', 'replay-tools/a.PNG', 'a.mvmcine'):
            with self.subTest(name):
                self.refused(name)

    def test_renamed_game_files(self):
        for data in (b'glTF\x02\0\0\0', b'-==--==--==--==-\x03', b'\xdd\xef\xf4\x43rest', b'\x89PNG\r\n', b'\xc4\x30\x03', b'x' * 900 + b'\xe1\x12\x6f\x5a' + b'\0' * 200):
            with self.subTest(data[:8]):
                self.refused('notes.txt', data, word='content is')

    def test_data_folders_and_packs(self):
        for name in ('source-match/match.json', 'packs/x/a.txt', 'playback-data/a.txt', 'play/a.dll', 'source-pov/sights/a.txt', 'source-vfx/creatures/a.txt', 'world-manifest.json', 'match.json'):
            with self.subTest(name):
                self.refused(name)

    def test_private_text(self):
        for data in ('C:\\Users\\somebody\\x', 'c:/Users/somebody/x', '"C:\\\\Users\\\\somebody"', 'mail me: person@example.com',
                     'key 0x' + 'a1' * 32, '-----BEGIN RSA PRIVATE KEY-----', 'ghp_' + 'a' * 36, 'Some Player#EUW1'):
            with self.subTest(data):
                self.refused('tools/a.py', data)

    def test_private_text_in_a_program(self):
        self.refused('Mine.dll', b'MZ\0' + 'C:\\Users\\somebody\\src'.encode('utf-16-le'), word='local path')
        self.refused('Mine.dll', b'MZ\0\0' + 'C:\\Users\\somebody\\src'.encode('utf-16-le'), word='local path')

    def test_archive_keys_are_searched_everywhere(self):
        key = '0x' + 'a1' * 32
        for name in ('map-tools/dependencies/Library.dll', 'map-tools/tools/Reader/Library.dll', 'map-tools/dependencies/licenses/Library/CHANGES.patch'):
            with self.subTest(name):
                self.refused(name, b'\0' + key.encode('utf-16-le') + b'\0', word='archive key')
                self.refused(name, key, word='archive key')

    def test_only_a_licence_folder_may_hold_a_patch(self):
        self.put('map-tools/dependencies/licenses/Library/CHANGES.patch', 'text')
        self.assertEqual(release.check(self.root), [])
        self.refused('tools/CHANGES.patch', 'text', word='kind')

    def test_private_words_are_searched_everywhere(self):
        self.refused('map-tools/dotnet/a.dll', b'\0' + 'NeedLe'.encode('utf-16-le'), private=['needle'], word='private word')
        self.refused('LICENSE.txt', 'c:/Work/Place/x', private=['C:\\work\\place'], word='private word')

    def test_ordinary_text_passes(self):
        self.put('tools/a.py', '%LOCALAPPDATA%\\x C:\\Users\\Public 1@users.noreply.github.com colour #ff00aa see https://example.org/page#part\n' + 'ab' * 32)
        self.assertEqual(release.check(self.root), [])

    def test_zip_is_complete_and_repeatable(self):
        out = Path(self.temp.name)
        problems, first = release.pack(self.root, out / 'a.zip', 'Top', '1', 'rev')
        self.assertEqual(problems, [])
        (self.root / release.LIST).unlink()
        self.assertEqual(release.pack(self.root, out / 'b.zip', 'Top', '1', 'rev')[1], first)
        with zipfile.ZipFile(out / 'a.zip') as archive:
            record = json.loads(archive.read('Top/release-files.json'))
            self.assertEqual(len(record['files']), len(release.REQUIRED))
            self.assertEqual(len(archive.namelist()), len(release.REQUIRED) + 1)

    def test_nothing_is_packed_when_refused(self):
        self.put('a.vrf', b'x')
        out = Path(self.temp.name) / 'a.zip'
        problems, digest = release.pack(self.root, out, 'Top', '1', 'rev')
        self.assertTrue(problems)
        self.assertIsNone(digest)
        self.assertFalse(out.exists())
        self.assertFalse((self.root / release.LIST).exists())


if __name__ == '__main__':
    unittest.main()
