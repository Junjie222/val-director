"""Actual replay worker boundary, synthetic read-only inputs and owned outputs."""
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import prepare_replay as worker

TEMP = Path(__file__).resolve().parents[2] / '.local' / 'tmp'
TEMP.mkdir(parents=True, exist_ok=True)


class PreparationStorageTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(dir=TEMP)
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.app = self.root/'installation'
        self.work = self.root/'workspace'
        self.app.mkdir()
        self.work.mkdir()
        self.tools = self.app/'bundle'/'preparation-tools.json'
        self.tools.parent.mkdir()
        self.tools.write_text('{}')

    def request(self):
        return dict(schema='mvm-replay-preparation-request-1', source_sha256='0'*64,
                    source_bytes=1, source_file=str(self.root/'missing.vrf'), tool_version='fixture',
                    app_root=str(self.app), workspace_root=str(self.work),
                    attempt_root=str(self.work/'attempt'), publish_root=str(self.work/'cache/packs'))

    def run_request(self, request):
        attempt = Path(request['attempt_root'])
        worker.prepare(request, self.tools, attempt/'status.json', attempt/'result.json')

    def test_distinct_installation_and_workspace_reach_worker_failure_receipt(self):
        self.run_request(self.request())
        result = json.loads((self.work/'attempt/result.json').read_text())
        self.assertEqual(result['status'], 'failed')
        self.assertTrue((self.work/'attempt/work/tmp').is_dir())
        self.assertEqual(list(self.app.rglob('*')), [self.tools.parent, self.tools])

    def test_explicit_empty_read_only_roots_refuse_all_overlap_shapes_before_writes(self):
        for origin in ('request', 'environment'):
            for shape in ('equal', 'parent', 'child'):
                with self.subTest(origin=origin, shape=shape):
                    case = self.work/(origin+'-'+shape)
                    case.mkdir()
                    request = self.request() | dict(workspace_root=str(case), attempt_root=str(case/'attempt'), publish_root=str(case/'cache/packs'))
                    attempt = Path(request['attempt_root'])
                    assets = {'equal': attempt, 'parent': case, 'child': attempt/'empty-assets'}[shape]
                    if origin == 'request':
                        request['read_only_roots'] = [str(assets)]
                    with patch.dict(os.environ, {'MVM_DATA_ROOTS': str(assets) if origin == 'environment' else ''}):
                        with self.assertRaisesRegex(ValueError, 'overlap'):
                            self.run_request(request)
                    self.assertFalse(attempt.exists())
                    self.assertFalse((case/'cache').exists())

    def test_publication_auxiliary_cache_cannot_overlap_read_only_root(self):
        request = self.request() | dict(read_only_roots=[str(self.work/'cache'/'history')])
        with self.assertRaisesRegex(ValueError, 'overlap'):
            self.run_request(request)
        self.assertFalse((self.work/'attempt').exists())

    def test_external_pinned_python_directory_refused_before_writes(self):
        python = self.work/'attempt'/'Python312'/'python.exe'
        self.tools.write_text(json.dumps(dict(python=dict(path=str(python), sha256='0'*64))))
        with self.assertRaisesRegex(ValueError, 'overlap'):
            self.run_request(self.request())
        self.assertFalse((self.work/'attempt').exists())

    def test_cli_boundary_refusal_does_not_emit_status_or_result(self):
        request_path = self.root/'request.json'
        request = self.request() | dict(read_only_roots=[str(self.work)])
        request_path.write_text(json.dumps(request))
        attempt = self.work/'attempt'
        process = subprocess.run([os.sys.executable, '-B', str(Path(worker.__file__)), '--request', str(request_path),
                                  '--tools-manifest', str(self.tools), '--status', str(attempt/'status.json'),
                                  '--result', str(attempt/'result.json')], capture_output=True, text=True)
        self.assertEqual(process.returncode, 2, process.stdout+process.stderr)
        self.assertIn('overlap', process.stderr)
        self.assertFalse(attempt.exists())

    def test_generated_workspace_pack_remains_read_only_input(self):
        assets = self.work/'packs/maps/generated-fixture'
        assets.mkdir(parents=True)
        request = self.request() | dict(inventory=dict(maps=[dict(manifest_path=str(assets/'map-manifest.json'))], agents=[]))
        request['read_only_roots'] = [str(self.work/'packs')]
        with patch.dict(os.environ, {'MVM_DATA_ROOTS': str(self.work/'packs')}):
            self.run_request(request)
        self.assertEqual(json.loads((self.work/'attempt/result.json').read_text())['status'], 'failed')
        self.assertEqual(list(assets.iterdir()), [])

    def test_legacy_boundary_allows_sibling_read_only_inputs(self):
        assets = self.app/'asset-packs'
        assets.mkdir()
        request = self.request() | dict(attempt_root=str(self.app/'attempt'), publish_root=str(self.app/'packs'),
                                       inventory=dict(maps=[dict(manifest_path=str(assets/'map-manifest.json'))], agents=[]))
        del request['workspace_root']
        with patch.dict(os.environ, {'MVM_DATA_ROOTS': str(assets)}):
            self.run_request(request)
        self.assertEqual(json.loads((self.app/'attempt/result.json').read_text())['status'], 'failed')
        self.assertEqual(list(assets.iterdir()), [])

    def test_auxiliary_cache_cannot_overlap_legacy_tool_bundle(self):
        self.tools = self.app/'history'/'preparation-tools.json'
        self.tools.parent.mkdir()
        self.tools.write_text('{}')
        request = self.request() | dict(attempt_root=str(self.app/'attempt'), publish_root=str(self.app/'packs'))
        del request['workspace_root']
        with self.assertRaisesRegex(ValueError, 'overlap'):
            self.run_request(request)
        self.assertFalse((self.app/'attempt').exists())

    def test_output_cannot_overlap_installation_or_external_inventory(self):
        assets = self.root/'external-assets'
        assets.mkdir()
        for work, attempt in ((self.app, self.app/'attempt'), (self.root, self.root/'attempt'),
                              (self.work, assets/'attempt')):
            with self.subTest(work=work, attempt=attempt):
                request = self.request() | dict(workspace_root=str(work), attempt_root=str(attempt))
                with self.assertRaisesRegex(ValueError, 'overlap|escape'):
                    self.run_request(request)
                self.assertFalse(attempt.exists())

    def test_redirected_workspace_is_refused_before_writes(self):
        link = self.root/'redirected'
        subprocess.run(['cmd', '/d', '/c', 'mklink', '/J', str(link), str(self.work)], check=True, capture_output=True)
        with self.assertRaisesRegex(ValueError, 'reparse|redirect'):
            self.run_request(self.request() | dict(workspace_root=str(link), attempt_root=str(link/'attempt')))
        self.assertFalse((self.work/'attempt').exists())

    def test_asset_root_never_widens_output_boundary(self):
        assets = self.work/'assets'
        assets.mkdir()
        request = self.request() | dict(attempt_root=str(assets/'attempt'), inventory=dict(
            maps=[dict(manifest_path=str(self.app/'receipt.json'), asset_root=str(assets))], agents=[]))
        with self.assertRaisesRegex(ValueError, 'overlap read-only'):
            self.run_request(request)
        self.assertFalse((assets/'attempt').exists())

    def test_redirected_output_descendant_is_refused_before_writes(self):
        external = self.root/'external'
        external.mkdir()
        link = self.work/'redirected'
        subprocess.run(['cmd', '/d', '/c', 'mklink', '/J', str(link), str(external)], check=True, capture_output=True)
        with self.assertRaisesRegex(ValueError, 'reparse|redirect'):
            self.run_request(self.request() | dict(attempt_root=str(link/'attempt')))
        self.assertFalse((external/'attempt').exists())

    def test_relocated_compatibility_receipt_keeps_original_relative_assets(self):
        scene = self.app/'playback-data'/'scene.glb'
        scene.parent.mkdir()
        scene.write_bytes(b'unchanged scene')
        manifest = dict(schema='mvm-map-pack-1', codename='Pitt', name='Pearl', placeholder=False,
                        scene=dict(file='playback-data/scene.glb', sha256=worker.sha(scene)))
        legacy = self.app/'.automatic-replay-pitt-map.json'
        legacy.write_text(json.dumps(manifest))
        relocated = self.work/'compatibility'/'pitt.json'
        relocated.parent.mkdir()
        relocated.write_bytes(legacy.read_bytes())
        base = dict(codename='Pitt', manifest_sha256=worker.sha(legacy), native_package='/Game/Maps/Pitt/Pitt',
                    replay_builds=['++Ares-Core+release-13.08'])
        before = {p: p.read_bytes() for p in (scene, legacy, relocated)}
        for path, extra in ((legacy, {}), (relocated, dict(asset_root=str(self.app)))):
            selected = worker.select_map(dict(maps=[base | dict(manifest_path=str(path)) | extra]),
                                         '/Game/Maps/Pitt/Pitt', 'Pitt', self.work, '++Ares-Core+release-13.08')
            self.assertIsNotNone(selected)
            self.assertEqual(selected['manifest_sha256'], base['manifest_sha256'])
        self.assertEqual({p: p.read_bytes() for p in before}, before)


if __name__ == '__main__':
    unittest.main()
