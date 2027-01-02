import hashlib
import json
import os
import sys
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

import threading
import time

import mk_common
from mk_common import Stopped, run_locked
import mk_export
from mk_export import export, index_exports


class ExportRecoveryTests(unittest.TestCase):
    package = 'ShooterGame/Content/Maps/Test/mesh.uasset'
    stem = package.removesuffix('.uasset').lower()
    first = 'map-test-001'
    second = 'map-test-002'

    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        (self.root / 'plan' / 'jobs').mkdir(parents=True)
        (self.root / 'export').mkdir()
        self.at_once(1)

    def at_once(self, count, free=1 << 40):
        """Never the real mutex: a map may be made on this PC while the tests run."""
        for name, value in (('AT_ONCE', count), ('free_memory', lambda: free), ('SECONDS_BETWEEN_STARTS', 0.0), ('TURN', f'Local\\mvm-test-{id(self)}')):
            change = patch.object(mk_common, name, value)
            change.start()
            self.addCleanup(change.stop)

    def plan(self, name, package):
        (self.root / 'plan' / 'jobs' / f'{name}.json').write_text(
            json.dumps({'items': [{'path': package}]}), encoding='utf-8')

    def receipt(self, folder, success, package=None):
        package = package or self.package
        folder.mkdir()
        (folder / 'provenance.json').write_text(json.dumps({
            'ExitCode': 0 if success else 1,
            'FatalError': None if success else 'native export interrupted',
            'ItemCount': 1,
            'ItemsPassed': 1,
            # A completed item and its output can precede a batch-level failure.
            'Items': [{'Path': package, 'Passed': True}],
            'Outputs': [{'Path': f"export/{package.removesuffix('.uasset')}.glb",
                         'Sha256': 'a' * 64 if success else 'b' * 64, 'Bytes': 1}],
        }), encoding='utf-8')

    def test_failed_export_cannot_shadow_successful_geometry(self):
        target = self.root / 'export'
        self.receipt(target / self.first, False)
        self.assertNotIn(self.package, index_exports(self.root)['passed'])
        self.receipt(target / self.second, True)
        index = index_exports(self.root)
        self.assertEqual(index['jobs'], [self.second])
        self.assertEqual(index['glb'][self.stem]['sha256'], 'a' * 64)

    def test_resume_preserves_failed_receipt_and_retries_job(self):
        self.plan(self.first, self.package)
        target = self.root / 'export'
        self.receipt(target / self.first, False)
        original = (target / self.first / 'provenance.json').read_bytes()

        def run(_, args, timeout):
            self.receipt(args[1], True)
            return 0, []

        with patch('mk_export.run_native', side_effect=run) as native:
            self.assertTrue(export(self.root))
        native.assert_called_once()
        self.assertEqual((target / f'{self.first}.incomplete-1' / 'provenance.json').read_bytes(), original)
        self.assertIn(self.package, index_exports(self.root)['passed'])

    def test_memory_shortage_keeps_the_partial_output_and_tries_again(self):
        self.plan(self.first, self.package)
        calls = []

        def run(_, args, timeout):
            calls.append(args[1])
            if len(calls) == 1:
                args[1].mkdir()
                (args[1] / 'partial.bin').write_bytes(b'x')
                raise Stopped('The PC has too little free memory.')
            self.receipt(args[1], True)
            return 0, []

        with patch('mk_export.run_native', side_effect=run):
            self.assertTrue(export(self.root))
        self.assertEqual(len(calls), 2)
        self.assertTrue((self.root / 'export' / f'{self.first}.incomplete-1' / 'partial.bin').exists())

    def test_a_lasting_shortage_or_a_busy_pc_stops_the_run_without_a_failure(self):
        self.plan(self.first, self.package)
        for reason, tries in (('The PC has too little free memory.', 4), ('Another map tool or a render is still working on this PC.', 1)):
            with self.subTest(reason=reason), patch('mk_export.run_native', side_effect=Stopped(reason)) as native:
                with self.assertRaisesRegex(Stopped, reason):
                    export(self.root)
                self.assertEqual(native.call_count, tries)

    def test_what_the_guard_says_decides_between_stopped_and_failed(self):
        def said(code, reason):
            with patch('mk_common.valorant_running', return_value=False), patch('mk_common.subprocess.run', return_value=SimpleNamespace(stdout=f'GUARD: {reason}\nexit={code}\n', stderr='')):
                return run_locked(__file__, [])
        for code, reason, told in ((97, 'available physical RAM floor', 'free memory'), (98, 'available physical RAM below 1.0GiB start threshold', 'free memory'),
                                   (98, 'TIMEOUT waiting for offline/GPU mutex', 'still working'), (97, 'VALORANT game started', 'Close the game'),
                                   (98, 'REFUSED: free disk space below 3 GiB', 'free space')):
            with self.subTest(reason=reason), self.assertRaisesRegex(Stopped, told):
                said(code, reason)
        self.assertEqual(said(97, 'own process RSS limit')[0], 97)

    def test_failure_stops_before_another_planned_job(self):
        self.plan(self.first, self.package)
        self.plan(self.second, self.package.replace('mesh', 'other'))

        def run(_, args, timeout):
            self.receipt(args[1], False)
            return 1, []

        with patch('mk_export.run_native', side_effect=run) as native:
            with self.assertRaisesRegex(SystemExit, self.first):
                export(self.root)
        native.assert_called_once()
        self.assertFalse((self.root / 'export' / self.second).exists())
        self.assertNotIn(self.stem, index_exports(self.root)['glb'])

    def test_parts_run_at_the_same_time_and_each_is_made_once(self):
        self.at_once(3)
        names = [f'map-test-{n:03}' for n in range(9)]
        for name in names:
            self.plan(name, self.package.replace('mesh', name))
        lock, now, most, held, said = threading.Lock(), [0], [0], set(), []

        def run(_, args, timeout):
            with lock:
                now[0] += 1
                most[0] = max(most[0], now[0])
                held.add(mk_common.os.environ.get('MVM_GUARD_TURN'))
            time.sleep(0.05)
            self.receipt(args[1], True, self.package.replace('mesh', args[1].name))
            with lock:
                now[0] -= 1
            return 0, []

        with patch('mk_export.run_native', side_effect=run) as native, patch('mk_export.progress', side_effect=said.append):
            self.assertTrue(export(self.root))
            self.assertTrue(export(self.root))
        self.assertEqual((native.call_count, most[0], held), (9, 3, {'held'}))
        self.assertEqual(said, [f'Exporting part {n} of 9' for n in (*range(1, 10), 9)])
        self.assertEqual(index_exports(self.root)['jobs'], names)
        self.assertNotIn('MVM_GUARD_TURN', mk_common.os.environ)

    def test_a_full_pc_makes_one_part_at_a_time(self):
        self.at_once(4, free=mk_common.FREE_FOR_ANOTHER - 1)
        now, most = [0], [0]
        for n in range(4):
            self.plan(f'map-test-{n:03}', self.package.replace('mesh', str(n)))

        def run(_, args, timeout):
            now[0] += 1
            most[0] = max(most[0], now[0])
            time.sleep(0.02)
            self.receipt(args[1], True, self.package.replace('mesh', str(int(args[1].name[-3:]))))
            now[0] -= 1
            return 0, []

        with patch('mk_export.run_native', side_effect=run):
            self.assertTrue(export(self.root))
        self.assertEqual(most[0], 1)

    def test_a_failure_lets_the_parts_under_way_end_and_starts_no_more(self):
        self.at_once(2)
        for n in range(6):
            self.plan(f'map-test-{n:03}', self.package.replace('mesh', str(n)))

        def run(_, args, timeout):
            n = int(args[1].name[-3:])
            time.sleep(0.02 if n == 0 else 0.2)
            self.receipt(args[1], n != 0, self.package.replace('mesh', str(n)))
            return int(n == 0), []

        with patch('mk_export.run_native', side_effect=run) as native, self.assertRaisesRegex(SystemExit, 'map-test-000'):
            export(self.root)
        self.assertEqual(native.call_count, 2)
        self.assertEqual(index_exports(self.root)['jobs'], ['map-test-001'])

    def test_a_started_game_stops_every_part_and_the_run_goes_on_later(self):
        self.at_once(3)
        for n in range(5):
            self.plan(f'map-test-{n:03}', self.package.replace('mesh', str(n)))
        with patch('mk_export.run_native', side_effect=Stopped('VALORANT is running. Close the game first.')), self.assertRaisesRegex(Stopped, 'Close the game'):
            export(self.root)

    def test_only_one_run_has_its_turn(self):
        self.at_once(2)
        order = []

        def other():
            with mk_common.Turn(5):
                order.append('other')
        with patch('mk_common.valorant_running', return_value=False), mk_common.Turn():
            thread = threading.Thread(target=other)
            thread.start()
            time.sleep(0.2)
            order.append('first')
        thread.join(10)
        self.assertEqual(order, ['first', 'other'])

    def test_refusal_classification_separates_game_from_path_and_container_errors(self):
        self.assertTrue(mk_common.is_game_refusal(3, ['REFUSED: a VALORANT process is running']))
        self.assertTrue(mk_common.is_game_refusal(None, ['REFUSED: a VALORANT process is running']))
        self.assertFalse(mk_common.is_game_refusal(1, ['REFUSED: unrelated warning']))
        self.assertFalse(mk_common.is_game_refusal(4, ['REFUSED: output must be outside the game install without reparse points']))
        self.assertFalse(mk_common.is_game_refusal(6, ['REFUSED: encrypted or invalid archive: foo.utoc']))
        self.assertIn('reparse points', mk_common.non_retryable_refusal(4, ['REFUSED: output must be outside without reparse points']))
        self.assertIn('foo.utoc', mk_common.non_retryable_refusal(6, ['REFUSED: encrypted or invalid archive: foo.utoc']))
        self.assertIsNone(mk_common.non_retryable_refusal(3, ['REFUSED: a VALORANT process is running']))

    def test_exit_4_and_6_refusals_fail_immediately_across_stages(self):
        import mk_backdrop, mk_env, mk_lighting
        map_path = '/Game/Maps/Test/Test'
        census = {'Map': map_path, 'Levels': [{'Package': 'ShooterGame/Content/Maps/Test/Test.umap'}]}
        for code, msg in ((4, 'REFUSED: output must be outside the game install without reparse points'),
                          (6, 'REFUSED: not an IoStore TOC: bad.utoc')):
            with self.subTest(stage='export', code=code):
                self.plan(self.first, self.package)
                with patch('mk_export.run_native', return_value=(code, [msg])) as native, \
                     patch('mk_export.valorant_running', return_value=False), \
                     self.assertRaisesRegex(SystemExit, 'REFUSED:'):
                    export(self.root)
                self.assertEqual(native.call_count, 1)
            with self.subTest(stage='builtdata', code=code):
                work = self.root / f'bd-{code}'
                (work / 'census').mkdir(parents=True)
                (work / 'census' / 'census.json').write_text(json.dumps(census), encoding='utf-8')
                fake_exe = work / 'MapBuiltData.exe'
                fake_exe.write_bytes(b'')
                with patch.object(mk_lighting, 'MAP_BUILTDATA', fake_exe), \
                     patch('mk_lighting.run_native', return_value=(code, [msg])) as native, \
                     patch('mk_lighting.valorant_running', return_value=False), \
                     self.assertRaises(SystemExit) as err:
                    mk_lighting.builtdata(work, map_path)
                self.assertEqual(native.call_count, 1)
                self.assertIn(msg, str(err.exception))
            with self.subTest(stage='envdump', code=code):
                work = self.root / f'env-{code}'
                (work / 'census').mkdir(parents=True)
                (work / 'census' / 'census.json').write_text(json.dumps(census), encoding='utf-8')
                fake_exe = work / 'MapEnv.exe'
                fake_exe.write_bytes(b'')
                with patch.object(mk_env, 'MAP_ENV', fake_exe), \
                     patch('mk_env.run_native', return_value=(code, [msg])) as native, \
                     patch('mk_env.valorant_running', return_value=False), \
                     self.assertRaises(SystemExit) as err:
                    mk_env.envdump(work, map_path)
                self.assertEqual(native.call_count, 1)
                self.assertIn(msg, str(err.exception))
            with self.subTest(stage='backdrop', code=code):
                work = self.root / f'bg-{code}'
                with patch('mk_backdrop.run_native', return_value=(code, [msg])) as native, \
                     patch('mk_backdrop.valorant_running', return_value=False), \
                     self.assertRaises(SystemExit) as err:
                    mk_backdrop.run_job(work, 'Test', [{'kind': 'static_mesh', 'path': self.package}])
                self.assertEqual(native.call_count, 1)
                self.assertIn(msg, str(err.exception))


class NativeGuardTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        for name, value in (('TURN', f'Local\\mvm-guard-test-{id(self)}'),):
            change = patch.object(mk_common, name, value)
            change.start()
            self.addCleanup(change.stop)

    @unittest.skipUnless(os.name == 'nt', 'Windows-only native guard')
    def test_native_guard_runs_directly_and_records_telemetry(self):
        env = {'MVM_TASK5': str(self.root), 'MVM_FREE_DISK_FLOOR': '1', 'MVM_USE_PS_GUARD': ''}
        with patch.dict(os.environ, env), patch('mk_common.valorant_running', return_value=False):
            code, lines = run_locked(sys.executable, ['-c', 'import sys; print("hello-out"); print("hello-err", file=sys.stderr)'], 1)
        self.assertEqual(code, 0)
        self.assertIn('hello-out', lines)
        self.assertIn('hello-err', lines)
        records = list((self.root / 'run-records').glob('*.json'))
        self.assertEqual(len(records), 1)
        rec = json.loads(records[0].read_text(encoding='utf-8'))
        self.assertEqual(rec['ExitCode'], 0)
        self.assertIsNone(rec['AbortReason'])
        self.assertGreater(rec['PeakWorkingSetBytes'], 0)
        self.assertGreater(rec['MinimumAvailablePhysicalBytes'], 0)
        self.assertTrue(Path(rec['Stdout']).is_file())
        self.assertTrue(Path(rec['Stderr']).is_file())

    @unittest.skipUnless(os.name == 'nt', 'Windows-only native guard')
    def test_native_guard_enforces_ram_disk_rss_timeout_game_and_mutex(self):
        base_env = {'MVM_TASK5': str(self.root), 'MVM_FREE_DISK_FLOOR': '1', 'MVM_WAIT_SECONDS': '0', 'MVM_USE_PS_GUARD': ''}
        # Low RAM before start
        with patch.dict(os.environ, base_env), patch('mk_common.valorant_running', return_value=False), \
             patch('mk_common.free_memory', return_value=100 * 1024 * 1024):
            with self.assertRaisesRegex(Stopped, 'free memory'):
                run_locked(sys.executable, ['-c', 'pass'], 1)
        # Low disk space before start
        with patch.dict(os.environ, dict(base_env, MVM_FREE_DISK_FLOOR=str(1 << 60))), \
             patch('mk_common.valorant_running', return_value=False):
            with self.assertRaisesRegex(Stopped, 'free space'):
                run_locked(sys.executable, ['-c', 'pass'], 1)
        # Process RSS limit returns (97, lines) without raising Stopped
        with patch.dict(os.environ, dict(base_env, MVM_MEMORY_LIMIT_BYTES='1')), \
             patch('mk_common.valorant_running', return_value=False):
            code, lines = run_locked(sys.executable, ['-c', 'import time; time.sleep(5)'], 1)
        self.assertEqual(code, 97)
        self.assertTrue(any('own process RSS limit' in line for line in lines))
        # Hard timeout returns (97, lines)
        with patch.dict(os.environ, dict(base_env, MVM_TIMEOUT_SECONDS='1')), \
             patch('mk_common.valorant_running', return_value=False):
            code, lines = run_locked(sys.executable, ['-c', 'import time; time.sleep(10)'], 1)
        self.assertEqual(code, 97)
        self.assertTrue(any('hard deadline' in line for line in lines))
        # VALORANT started while running kills process and raises Stopped
        calls = [0]
        def game_starts():
            calls[0] += 1
            return calls[0] > 4
        with patch.dict(os.environ, base_env), patch('mk_common.valorant_running', side_effect=game_starts):
            with self.assertRaisesRegex(Stopped, 'Close the game'):
                run_locked(sys.executable, ['-c', 'import time; time.sleep(10)'], 1)
        # Mutex held by another thread times out and raises Stopped
        ready, release = threading.Event(), threading.Event()
        def hold():
            with mk_common.Turn(5):
                ready.set()
                release.wait(5)
        t = threading.Thread(target=hold)
        t.start()
        ready.wait(5)
        try:
            with patch.dict(os.environ, dict(base_env, MVM_GUARD_TURN='')), \
                 patch('mk_common.valorant_running', return_value=False):
                with self.assertRaisesRegex(Stopped, 'still working'):
                    run_locked(sys.executable, ['-c', 'pass'], 1)
        finally:
            release.set()
            t.join(5)

    def test_missing_run_locked_still_fails(self):
        with patch.object(mk_common, 'RUN_LOCKED', self.root / 'missing-run-locked.ps1'):
            with self.assertRaisesRegex(SystemExit, 'MVM_RUN_LOCKED'):
                run_locked(sys.executable, [], 1)


class SharedExportCacheTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.cache = self.root / 'shared-cache'
        self.usmap = self.root / 'build.usmap'
        self.usmap.write_bytes(b'usmap-v1')
        self.exporter = self.root / 'AgentAssetExport.exe'
        self.exporter.write_bytes(b'exporter-v1')
        self.bundle = self.root / 'bundle'
        self.bundle.mkdir()
        for name, value in (('AT_ONCE', 1), ('free_memory', lambda: 1 << 40), ('SECONDS_BETWEEN_STARTS', 0.0),
                            ('TURN', f'Local\\mvm-cache-test-{id(self)}'), ('USMAP', self.usmap),
                            ('AGENT_EXPORT', self.exporter), ('BUNDLE', self.bundle)):
            change = patch.object(mk_common, name, value)
            change.start()
            self.addCleanup(change.stop)

    def _make_map_dir(self, name):
        d = self.root / name
        (d / 'plan' / 'jobs').mkdir(parents=True)
        (d / 'export').mkdir()
        return d

    def _write_job(self, map_dir, name, items):
        (map_dir / 'plan' / 'jobs' / f'{name}.json').write_text(
            json.dumps({'schema': 'agent-asset-export-job/1', 'name': name, 'items': items}), encoding='utf-8')

    def _fake_export(self, job_path, folder):
        job_doc = json.loads(Path(job_path).read_text(encoding='utf-8'))
        folder = Path(folder)
        folder.mkdir(parents=True, exist_ok=True)
        items_out, outputs = [], []
        for item in job_doc['items']:
            pkg = item['path']
            stem = pkg.removesuffix('.uasset')
            kind = item.get('kind', 'static_mesh')
            if kind == 'static_mesh':
                rel = f'export/{stem}.glb'
                out_file = folder / rel
                out_file.parent.mkdir(parents=True, exist_ok=True)
                payload = f'glb:{pkg}'.encode()
                out_file.write_bytes(payload)
                outputs.append({'Path': rel, 'Sha256': hashlib.sha256(payload).hexdigest(), 'Bytes': len(payload)})
                items_out.append({'Kind': kind, 'Path': pkg, 'Passed': True})
            elif kind == 'material_instance':
                tex_pkg = f'{stem}_D'
                mat_rel = f'export/{stem}.json'
                tex_rel = f'export/{tex_pkg}.png'
                prop_rel = f'materials/{stem}.properties.json'
                mat_payload = json.dumps({'Textures': {'Albedo': f'/Game/{tex_pkg.removeprefix("ShooterGame/Content/")}.T'}}).encode()
                tex_payload = f'png:{tex_pkg}'.encode()
                prop_payload = json.dumps({'Type': 'MaterialInstanceConstant'}).encode()
                for rel, payload in ((mat_rel, mat_payload), (tex_rel, tex_payload), (prop_rel, prop_payload)):
                    out_file = folder / rel
                    out_file.parent.mkdir(parents=True, exist_ok=True)
                    out_file.write_bytes(payload)
                    outputs.append({'Path': rel, 'Sha256': hashlib.sha256(payload).hexdigest(), 'Bytes': len(payload)})
                items_out.append({'Kind': kind, 'Path': pkg, 'Passed': True, 'MaterialChains': [pkg]})
        (folder / 'provenance.json').write_text(json.dumps({
            'Schema': 'agent-asset-export-provenance/1',
            'ExitCode': 0,
            'FatalError': None,
            'ContainersUnchanged': True,
            'ItemCount': len(items_out),
            'ItemsPassed': len(items_out),
            'OutputBytes': sum(o['Bytes'] for o in outputs),
            'OutputCount': len(outputs),
            'Items': items_out,
            'Outputs': sorted(outputs, key=lambda o: o['Path']),
        }), encoding='utf-8')
        return 0, []

    def test_cross_map_full_and_partial_cache_hits_and_invalidation(self):
        shared_mesh = {'kind': 'static_mesh', 'path': 'ShooterGame/Content/Environment/Shared/Crate.uasset', 'materials': False, 'materialProperties': False}
        shared_mat = {'kind': 'material_instance', 'path': 'ShooterGame/Content/Environment/Shared/M_Crate.uasset', 'textures': True, 'inherited': True}
        unique_mesh = {'kind': 'static_mesh', 'path': 'ShooterGame/Content/Environment/MapB/Wall.uasset', 'materials': False, 'materialProperties': False}

        map_a = self._make_map_dir('map-a')
        self._write_job(map_a, 'map-a-mesh-000', [shared_mesh])
        self._write_job(map_a, 'map-a-mat-000', [shared_mat])

        exported_items = []
        def fake_native(_, args, timeout):
            doc = json.loads(Path(args[0]).read_text(encoding='utf-8'))
            exported_items.append([i['path'] for i in doc['items']])
            return self._fake_export(args[0], args[1])

        env = {'MVM_SHARED_EXPORT_CACHE': str(self.cache), 'MVM_SHARED_CACHE_OFF': ''}
        with patch.dict(os.environ, env), patch('mk_export.run_native', side_effect=fake_native) as native:
            self.assertTrue(export(map_a))
        self.assertEqual(native.call_count, 2)

        # Map B has 100% cache hit on materials and partial hit (1 cached + 1 new) on meshes
        map_b = self._make_map_dir('map-b')
        self._write_job(map_b, 'map-b-mat-000', [shared_mat])
        self._write_job(map_b, 'map-b-mesh-000', [shared_mesh, unique_mesh])
        exported_items.clear()
        with patch.dict(os.environ, env), patch('mk_export.run_native', side_effect=fake_native) as native:
            self.assertTrue(export(map_b))
        # Mat job was 100% cached (0 spawns); mesh job ran ONLY unique_mesh!
        self.assertEqual(native.call_count, 1)
        self.assertEqual(exported_items, [[unique_mesh['path']]])
        idx = index_exports(map_b, 'map-b-')
        self.assertIn(shared_mesh['path'], idx['passed'])
        self.assertIn(unique_mesh['path'], idx['passed'])
        self.assertIn(shared_mat['path'], idx['passed'])
        self.assertIn('shootergame/content/environment/shared/crate', idx['glb'])
        self.assertIn('shootergame/content/environment/mapb/wall', idx['glb'])
        self.assertIn('shootergame/content/environment/shared/m_crate', idx['json'])
        self.assertIn('shootergame/content/environment/shared/m_crate_d', idx['png'])
        self.assertIn('shootergame/content/environment/shared/m_crate', idx['props'])

        # Updating USMAP invalidates cache key -> forces fresh export
        self.usmap.write_bytes(b'usmap-v2')
        map_c = self._make_map_dir('map-c')
        self._write_job(map_c, 'map-c-mesh-000', [shared_mesh])
        with patch.dict(os.environ, env), patch('mk_export.run_native', side_effect=fake_native) as native:
            self.assertTrue(export(map_c))
        self.assertEqual(native.call_count, 1)

        # Corrupting a cached blob fails SHA-256 verification -> falls back to exporter
        build_key = mk_export._shared_cache_build_key()
        for blob in (self.cache / build_key / 'blobs').iterdir():
            blob.write_bytes(b'corrupted-data')
        map_d = self._make_map_dir('map-d')
        self._write_job(map_d, 'map-d-mesh-000', [shared_mesh])
        with patch.dict(os.environ, env), patch('mk_export.run_native', side_effect=fake_native) as native:
            self.assertTrue(export(map_d))
        self.assertEqual(native.call_count, 1)

        # MVM_SHARED_CACHE_OFF=1 disables cache completely
        map_e = self._make_map_dir('map-e')
        self._write_job(map_e, 'map-e-mesh-000', [shared_mesh])
        with patch.dict(os.environ, dict(env, MVM_SHARED_CACHE_OFF='1')), patch('mk_export.run_native', side_effect=fake_native) as native:
            self.assertTrue(export(map_e))
        self.assertEqual(native.call_count, 1)

    def test_auto_discovers_shared_cache_under_map_preparation(self):
        prep = self.root / '.map-preparation'
        attempt = prep / 'map-rook-pass'
        attempt.mkdir(parents=True)
        with patch.dict(os.environ, {'MVM_SHARED_EXPORT_CACHE': '', 'MVM_SHARED_CACHE_OFF': '', 'MVM_TASK5': str(attempt)}):
            cache_root, key = mk_export._shared_cache_dir()
        self.assertIsNotNone(cache_root)
        self.assertEqual(cache_root, prep / 'shared-cache' / key)
