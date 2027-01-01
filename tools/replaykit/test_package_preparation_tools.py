"""Small packaging contract checks; no parser process or real replay is run."""
import hashlib
import importlib.util
import json
import re
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch


HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]


class BundleTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(dir=ROOT / '.local' / 'tmp')
        self.addCleanup(self.temp.cleanup)
        self.base = Path(self.temp.name)
        self.scripts = self.base / 'scripts'
        self.decoder = self.base / 'decoder'
        self.scripts.mkdir()
        self.decoder.mkdir()
        self.module = None
        spec = importlib.util.spec_from_file_location('package_preparation_tools', HERE / 'package_preparation_tools.py')
        if spec and spec.loader and (HERE / 'package_preparation_tools.py').exists():
            self.module = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(self.module)

    def package(self, out):
        self.assertIsNotNone(self.module, 'maintained preparation bundle packager is missing')
        for name in self.module.SCRIPTS:
            (self.scripts / name).write_text('# fixture ' + name, encoding='utf-8')
        for name in self.module.DECODER_REQUIRED:
            (self.decoder / name).write_bytes(('fixture ' + name).encode())
        return self.module.package(out, self.decoder, Path(sys.executable), self.scripts)

    def test_bundle_pins_every_dependency_and_version_is_location_independent(self):
        first = self.package(self.base / 'one')
        second = self.module.package(self.base / 'two', self.decoder, Path(sys.executable), self.scripts)
        self.assertEqual(first['version'], second['version'])
        self.assertEqual(first['schema'], 'mvm-replay-preparation-tools-1')
        self.assertEqual(first['format_version'], self.module.PACK_FORMAT_VERSION)
        import prepare_match
        self.assertEqual(self.module.PACK_FORMAT_VERSION, prepare_match.PACK_FORMAT_VERSION)
        self.assertEqual(first['worker']['path'], 'prepare_replay.py')
        self.assertEqual(first['decoder']['path'], 'decoder/BoundedReplayDecoder.exe')
        self.assertEqual(first['python']['path'], str(Path(sys.executable).resolve()))
        self.assertEqual(len(first['files']), len(self.module.SCRIPTS) + len(self.module.DECODER_REQUIRED))
        for row in first['files']:
            self.assertEqual(row['sha256'], hashlib.sha256((self.base / 'one' / row['path']).read_bytes()).hexdigest())
        self.assertEqual(first, json.loads((self.base / 'one' / 'preparation-tools.json').read_text()))

    def test_every_script_the_import_runs_is_in_the_package(self):
        # A builder that is only packed "when it is there" leaves its part of the match out without anybody noticing.
        named = {name for worker in ('prepare_replay.py', 'prepare_match.py')
                 for name in re.findall(r"'([a-z_]+\.py)'", (HERE / worker).read_text(encoding='utf-8')) if (HERE / name).is_file()}
        self.assertIn('build_stream_cosmetics.py', named)
        self.assertEqual(named - set(self.module.SCRIPTS), set())

    def test_a_missing_script_never_publishes_a_bundle(self):
        self.package(self.base / 'valid')
        (self.scripts / 'build_stream_cosmetics.py').unlink()
        with self.assertRaisesRegex(ValueError, 'build_stream_cosmetics'):
            self.module.package(self.base / 'broken', self.decoder, Path(sys.executable), self.scripts)
        self.assertFalse((self.base / 'broken').exists())

    def test_missing_runtime_dependency_never_publishes_bundle(self):
        self.package(self.base / 'valid')
        (self.decoder / 'Replay.Valorant.dll').unlink()
        out = self.base / 'broken'
        with self.assertRaisesRegex(ValueError, 'decoder dependency'):
            self.module.package(out, self.decoder, Path(sys.executable), self.scripts)
        self.assertFalse(out.exists())

    def test_corrupt_copy_is_rejected_before_bundle_publication(self):
        self.package(self.base / 'valid')
        original = self.module.shutil.copyfile

        def broken_copy(source, target):
            original(source, target)
            Path(target).write_bytes(b'corrupt')

        self.module.shutil.copyfile = broken_copy
        self.addCleanup(setattr, self.module.shutil, 'copyfile', original)
        out = self.base / 'corrupt'
        with self.assertRaisesRegex(ValueError, 'copy verification'):
            self.module.package(out, self.decoder, Path(sys.executable), self.scripts)
        self.assertFalse(out.exists())

    def test_bundle_output_cannot_escape_repository(self):
        self.package(self.base / 'valid')
        outside = ROOT.parent / 'forbidden-preparation-bundle'
        with self.assertRaisesRegex(ValueError, 'repository'):
            self.module.package(outside, self.decoder, Path(sys.executable), self.scripts)
        self.assertFalse(outside.exists())

    def test_transient_publish_permission_error_retries_without_exposing_partial_bundle(self):
        self.assertIsNotNone(self.module)
        original = self.module.os.rename
        calls = []
        out = self.base / 'transient'

        def blocked_then_allowed(source, target):
            calls.append((source, target))
            self.assertFalse(out.exists())
            if len(calls) <= 2:
                raise PermissionError('transient executable scanner lock')
            return original(source, target)

        with patch.object(self.module.os, 'rename', side_effect=blocked_then_allowed):
            try:
                manifest = self.package(out)
            except PermissionError as error:
                self.fail('bounded transient rename retry must publish the complete bundle: ' + str(error))
        self.assertEqual(len(calls), 3)
        self.assertEqual(manifest, json.loads((out / 'preparation-tools.json').read_text()))

    def test_persistent_publish_permission_error_is_bounded_and_never_publishes(self):
        self.assertIsNotNone(self.module)
        out = self.base / 'persistent'
        with patch.object(self.module.os, 'rename', side_effect=PermissionError('persistent lock')) as rename:
            with self.assertRaises(PermissionError):
                self.package(out)
        self.assertEqual(rename.call_count, 5)
        self.assertFalse(out.exists())
        self.assertEqual(list(self.base.glob('.persistent.staging-*')), [])

    def test_permission_retry_never_replaces_destination_that_appears(self):
        self.assertIsNotNone(self.module)
        out = self.base / 'raced'

        def destination_appeared(source, target):
            out.mkdir()
            (out / 'owner.txt').write_text('preserve owner data')
            raise PermissionError('destination appeared during first rename')

        with patch.object(self.module.os, 'rename', side_effect=destination_appeared) as rename:
            with self.assertRaises(PermissionError):
                self.package(out)
        self.assertEqual(rename.call_count, 1)
        self.assertEqual((out / 'owner.txt').read_text(), 'preserve owner data')
        self.assertFalse((out / 'preparation-tools.json').exists())

    def test_permission_retry_stops_when_staging_disappears(self):
        self.assertIsNotNone(self.module)
        out = self.base / 'lost-staging'

        def staging_disappeared(source, target):
            self.module.shutil.rmtree(source)
            raise PermissionError('staging disappeared during first rename')

        with patch.object(self.module.os, 'rename', side_effect=staging_disappeared) as rename:
            with self.assertRaises(PermissionError):
                self.package(out)
        self.assertEqual(rename.call_count, 1)
        self.assertFalse(out.exists())


if __name__ == '__main__':
    unittest.main()
