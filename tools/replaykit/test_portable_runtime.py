"""Portable runtime boundary tests; synthetic files only."""
import json
from pathlib import Path
import sys
import tempfile
import unittest

import package_preparation_tools as packaging
import prepare_replay as worker

ROOT = Path(__file__).resolve().parents[2]
TEMP = ROOT / '.local' / 'tmp'
TEMP.mkdir(parents=True, exist_ok=True)


class PortableTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(dir=TEMP, prefix='portable-')
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)

    def inputs(self):
        scripts = self.root / 'scripts'
        decoder = self.root / 'decoder'
        runtime = self.root / 'runtime'
        for folder in (scripts, decoder, runtime):
            folder.mkdir()
        for name in packaging.SCRIPTS:
            (scripts / name).write_text('# synthetic ' + name)
        for name in packaging.DECODER_REQUIRED:
            (decoder / name).write_bytes(('synthetic ' + name).encode())
        for name in ('python.exe', 'python312.dll', 'python312.zip', 'LICENSE.txt'):
            (runtime / name).write_bytes(('synthetic ' + name).encode())
        (runtime / 'python312._pth').write_text('python312.zip\n.\n# import site\n')
        return scripts, decoder, runtime

    def test_explicit_app_root_without_workspace_marker(self):
        self.assertFalse((self.root / 'AGENTS.md').exists())
        self.assertEqual(worker.workspace(str(self.root)), self.root.resolve())
        with self.assertRaisesRegex(ValueError, 'absolute'):
            worker.workspace('relative')
        with self.assertRaisesRegex(ValueError, 'non-volume'):
            worker.workspace(self.root.anchor)

    def test_portable_runtime_is_relative_and_every_file_is_pinned(self):
        scripts, decoder, runtime = self.inputs()
        manifest = packaging.package(self.root/'bundle', decoder, sys.executable, scripts,
                                     python_dir=runtime, workspace_root=self.root)
        self.assertEqual(manifest['python']['path'], 'python/python.exe')
        self.assertEqual({row['path'] for row in manifest['files'] if row['path'].startswith('python/')},
                         {'python/' + item.name for item in runtime.iterdir()})
        self.assertNotIn(str(self.root), json.dumps(manifest))
        again = packaging.package(self.root/'other', decoder, sys.executable, scripts,
                                  python_dir=runtime, workspace_root=self.root)
        self.assertEqual(manifest['version'], again['version'])

    def test_portable_runtime_refuses_site_packages_and_missing_license(self):
        scripts, decoder, runtime = self.inputs()
        (runtime/'Lib').mkdir()
        with self.assertRaisesRegex(ValueError, 'top-level'):
            packaging.package(self.root/'bundle', decoder, sys.executable, scripts,
                              python_dir=runtime, workspace_root=self.root)
        (runtime/'Lib').rmdir()
        (runtime/'LICENSE.txt').unlink()
        with self.assertRaisesRegex(ValueError, 'LICENSE'):
            packaging.package(self.root/'bundle', decoder, sys.executable, scripts,
                              python_dir=runtime, workspace_root=self.root)
        self.assertFalse((self.root/'bundle').exists())

    def test_portable_runtime_refuses_external_search_path(self):
        scripts, decoder, runtime = self.inputs()
        (runtime/'python312._pth').write_text('python312.zip\n.\nimport site\n')
        with self.assertRaisesRegex(ValueError, 'isolated'):
            packaging.package(self.root/'bundle', decoder, sys.executable, scripts,
                              python_dir=runtime, workspace_root=self.root)

    def test_external_inventory_manifest_is_read_only_and_hash_pinned(self):
        app = self.root / 'app'
        assets = self.root / 'external-assets'
        app.mkdir()
        assets.mkdir()
        manifest = assets / 'map-manifest.json'
        original = b'{"schema":"fixture"}'
        manifest.write_bytes(original)
        entry = dict(manifest_path=str(manifest), manifest_sha256=worker.sha(manifest))
        path, data = worker.pinned_asset_manifest(entry, app, 1024)
        self.assertEqual(path, manifest.resolve())
        self.assertEqual(data['schema'], 'fixture')
        self.assertEqual(manifest.read_bytes(), original)
        request = dict(schema='mvm-replay-preparation-request-1', source_sha256='0'*64,
                       tool_version='fixture', app_root=str(app),
                       attempt_root=str(assets/'attempt'), publish_root=str(app/'cache/packs'))
        with self.assertRaisesRegex(ValueError, 'escape'):
            worker.prepare(request, app/'bundle'/'preparation-tools.json',
                           assets/'attempt/status.json', assets/'attempt/result.json')
        self.assertFalse((assets/'attempt').exists())
        entry['manifest_sha256'] = '0'*64
        with self.assertRaisesRegex(ValueError, 'pin mismatch'):
            worker.pinned_asset_manifest(entry, app, 1024)

    def test_worker_rejects_escaped_outputs_before_writing(self):
        bundle = self.root / 'bundle'
        bundle.mkdir()
        tools = bundle / 'preparation-tools.json'
        tools.write_text('{}')
        outside = self.root.parent / (self.root.name + '-escaped')
        request = dict(schema='mvm-replay-preparation-request-1', source_sha256='0'*64,
                       tool_version='fixture', app_root=str(self.root),
                       attempt_root=str(outside), publish_root=str(self.root/'cache/packs'))
        with self.assertRaisesRegex(ValueError, 'escape'):
            worker.prepare(request, tools, outside/'status.json', outside/'result.json')
        self.assertFalse(outside.exists())

    def test_worker_rejects_output_overlapping_tool_bundle(self):
        tools = self.root/'bundle'/'preparation-tools.json'
        request = dict(schema='mvm-replay-preparation-request-1', source_sha256='0'*64,
                       tool_version='fixture', app_root=str(self.root),
                       attempt_root=str(tools.parent/'attempt'), publish_root=str(self.root/'cache/packs'))
        with self.assertRaisesRegex(ValueError, 'overlap preparation tools'):
            worker.prepare(request, tools, tools.parent/'status.json', tools.parent/'result.json')
        self.assertFalse(tools.parent.exists())


if __name__ == '__main__':
    unittest.main()
