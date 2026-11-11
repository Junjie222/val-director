"""Preparation tools pins are closed over all executable dependencies."""
import json
from pathlib import Path
import shutil
import sys
import tempfile
import unittest
from unittest.mock import patch

import package_preparation_tools
import prepare_replay


ROOT = Path(__file__).resolve().parents[2]


class ToolchainTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(dir=ROOT / '.local' / 'tmp')
        self.addCleanup(self.temp.cleanup)
        self.base = Path(self.temp.name)
        scripts, decoder = self.base / 'scripts', self.base / 'decoder'
        scripts.mkdir()
        decoder.mkdir()
        for name in package_preparation_tools.SCRIPTS:
            (scripts / name).write_text('# fixture ' + name)
        for name in package_preparation_tools.DECODER_REQUIRED:
            (decoder / name).write_bytes(('fixture ' + name).encode())
        self.bundle = self.base / 'bundle'
        self.scripts, self.decoder = scripts, decoder
        package_preparation_tools.package(self.bundle, decoder, Path(sys.executable), scripts)
        self.tools = self.bundle / 'preparation-tools.json'
        self.manifest = json.loads(self.tools.read_text())

    def write(self):
        self.tools.write_text(json.dumps(self.manifest))

    def verify(self):
        with patch.object(prepare_replay, '__file__', str(self.bundle / 'prepare_replay.py')):
            return prepare_replay.toolchain(self.tools, self.manifest['version'])

    def test_complete_package_validates(self):
        tools, decoder = self.verify()
        self.assertEqual(tools['version'], self.manifest['version'])
        self.assertEqual(decoder, self.bundle / 'decoder/BoundedReplayDecoder.exe')

    def test_verified_checkpoint_recipe_changes_only_with_preparation_inputs(self):
        tools, _ = self.verify()
        baseline = tools['prepared_recipe']

        def variant(name):
            out = self.base / name
            manifest = package_preparation_tools.package(out, self.decoder, Path(sys.executable), self.scripts)
            self.assertNotEqual(manifest['version'], self.manifest['version'])
            with patch.object(prepare_replay, '__file__', str(out / 'prepare_replay.py')):
                return prepare_replay.toolchain(out / 'preparation-tools.json', manifest['version'])[0]['prepared_recipe']

        (self.scripts / 'prepare_replay.py').write_text('# changed routing')
        (self.scripts / 'stage_replay_pack.py').write_text('# changed publishing')
        self.assertEqual(variant('routing-only'), baseline)
        sidecar = self.decoder / 'producer-sidecar.dll'
        sidecar.write_bytes(b'changed decoder runtime sidecar')
        self.assertNotEqual(variant('sidecar-changed'), baseline)
        sidecar.unlink()
        for index, script in enumerate(('prepare_match.py', 'demo_inventory.py', 'validate_stream_match.py',
                                        'build_stream_recorded_effects.py')):
            path = self.scripts / script
            original = path.read_bytes()
            path.write_bytes(original + b'\n# changed preparation dependency')
            self.assertNotEqual(variant('producer-changed-' + str(index)), baseline)
            path.write_bytes(original)

    def test_removing_builder_pin_cannot_retain_old_version(self):
        self.manifest['files'] = [p for p in self.manifest['files'] if p['path'] != 'build_stream_match.py']
        self.write()
        with self.assertRaisesRegex(ValueError, 'required preparation tool pin'):
            self.verify()

    def test_removing_runtime_library_pin_cannot_retain_old_version(self):
        self.manifest['files'] = [p for p in self.manifest['files'] if p['path'] != 'decoder/Replay.Valorant.dll']
        self.write()
        with self.assertRaisesRegex(ValueError, 'required preparation tool pin'):
            self.verify()

    def test_unpinned_decoder_sidecar_cannot_share_verified_recipe(self):
        (self.bundle / 'decoder' / 'unexpected.dll').write_bytes(b'outside the runtime closure')
        with self.assertRaisesRegex(ValueError, 'unpinned or unexpected runtime files'):
            self.verify()

    def test_changed_builder_and_its_pin_require_new_content_version(self):
        path = self.bundle / 'build_stream_match.py'
        path.write_text('# changed executable behavior')
        next(p for p in self.manifest['files'] if p['path'] == 'build_stream_match.py')['sha256'] = prepare_replay.sha(path)
        self.write()
        with self.assertRaisesRegex(ValueError, 'content version mismatch'):
            self.verify()

    def test_duplicate_dependency_pins_are_rejected(self):
        self.manifest['files'].append(dict(self.manifest['files'][0]))
        self.write()
        with self.assertRaisesRegex(ValueError, 'duplicate preparation tool pin'):
            self.verify()

    def test_worker_reference_must_equal_files_pin(self):
        self.manifest['worker']['sha256'] = '0' * 64
        self.write()
        with self.assertRaisesRegex(ValueError, 'worker reference'):
            self.verify()

    def test_decoder_reference_cannot_select_another_pinned_dll(self):
        self.manifest['decoder'] = dict(next(p for p in self.manifest['files'] if p['path'] == 'decoder/Replay.Valorant.dll'))
        self.write()
        with self.assertRaisesRegex(ValueError, 'decoder reference'):
            self.verify()

    def test_relative_python_is_returned_as_resolved_runtime_path(self):
        interpreter = self.bundle / 'python.exe'
        shutil.copyfile(sys.executable, interpreter)
        self.manifest['python']['path'] = 'python.exe'
        self.write()
        with patch.object(prepare_replay.sys, 'executable', str(interpreter)):
            tools, _ = self.verify()
        self.assertEqual(tools['python']['path'], str(interpreter.resolve()))


if __name__ == '__main__':
    unittest.main()
