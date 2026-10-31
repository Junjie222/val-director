"""Small replay preparation contract tests; no native decoder or game runs."""
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
import test_build_stream_match as match_fixture

ROOT = Path(__file__).resolve().parents[6]
TEMP = ROOT / '.local/tmp'
TEMP.mkdir(parents=True, exist_ok=True)
SPEC = importlib.util.spec_from_file_location('prepare_replay', Path(__file__).with_name('prepare_replay.py'))


class PreparationTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.worker = importlib.util.module_from_spec(SPEC)
        SPEC.loader.exec_module(cls.worker)

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix='prepare-test-', dir=TEMP)
        self.root = Path(self.temp.name)
        self.addCleanup(self.temp.cleanup)
        self.source = self.root / 'source.vrf'
        self.source.write_bytes(b'owned replay fixture')
        self.request = dict(source_file=str(self.source), source_sha256=self.worker.sha(self.source),
                            source_bytes=self.source.stat().st_size, tool_version='fixture-version')

    def test_changed_source_never_validates(self):
        self.source.write_bytes(b'changed owned replay fixture')
        with self.assertRaisesRegex(ValueError, 'source changed'):
            self.worker.verify_source(self.request)

    def test_process_completed_does_not_accept_partial_parser(self):
        export = self.root / 'export'
        export.mkdir()
        (export / 'run-result.json').write_text(json.dumps(dict(status='completed', source_sha256=self.request['source_sha256'])))
        (export / 'manifest.json').write_text(json.dumps(dict(schema_version=8, parse_status='partial',
            total_diagnostic_count=0, source_sha256=self.request['source_sha256'], source_size_bytes=self.request['source_bytes'])))
        with self.assertRaisesRegex(ValueError, 'parser did not complete'):
            self.worker.verify_export(export, self.request)

    def test_relative_paths_cannot_escape(self):
        with self.assertRaisesRegex(ValueError, 'escape'):
            self.worker.relative_file(self.root, '../outside.json')

    def test_unknown_or_placeholder_map_is_not_real_support(self):
        metadata = {'levels': [{'package': '/Game/Maps/Unknown/Unknown'}]}
        package, code = self.worker.map_identity(metadata)
        self.assertEqual((package, code), ('/Game/Maps/Unknown/Unknown', 'Unknown'))
        self.assertIsNone(self.worker.select_map({'maps': []}, package, code, self.root))
        manifest = self.root / 'map-manifest.json'
        manifest.write_text(json.dumps(dict(schema='mvm-map-pack-1', codename=code, placeholder=True)))
        inventory = {'maps': [dict(codename=code, manifest_path=str(manifest), manifest_sha256=self.worker.sha(manifest), placeholder=True)]}
        self.assertIsNone(self.worker.select_map(inventory, package, code, self.root))

    def pack(self):
        pack = self.root / 'pack'
        fixture = match_fixture.PhaseControllerTests()
        fixture.setUp()
        self.addCleanup(fixture.doCleanups)
        fixture.vrf.write_bytes(self.source.read_bytes())
        fixture.build()
        run = subprocess.run([sys.executable, '-B', str(Path(__file__).with_name('stage_replay_pack.py')),
            str(pack), '--replay', str(fixture.vrf), '--match', str(fixture.base/'match'), '--map-codename', 'Fixture',
            '--map-name', 'Fixture', '--map-package', '/Game/Maps/Fixture/Fixture', '--eye-offset-cm','67.1285',
            '--pov-fov','103','--convention-basis','Explicit test presentation convention'], capture_output=True, text=True)
        self.assertEqual(run.returncode, 0, run.stdout+run.stderr)
        (pack / 'data.bin').write_bytes(b'actual data')
        manifest = self.worker.load(pack/'replay-manifest.json')
        manifest.update(source_sha256=self.request['source_sha256'], source_bytes=self.request['source_bytes'],
            tool_version=self.request['tool_version'], parser_completed=True, parser_diagnostics=0,
            files=[dict(path=p.relative_to(pack).as_posix(),sha256=self.worker.sha(p),bytes=p.stat().st_size)
                   for p in pack.rglob('*') if p.is_file() and p.name!='replay-manifest.json'])
        (pack / 'replay-manifest.json').write_text(json.dumps(manifest))
        return pack

    def test_validated_cache_reuse_needs_no_decode(self):
        pack = self.pack()
        result = self.worker.verify_pack(pack / 'replay-manifest.json', self.request)
        self.assertEqual(result['counts']['track_samples'], 20)

    def test_corrupt_cache_is_rejected(self):
        pack = self.pack()
        (pack / 'data.bin').write_bytes(b'corrupted!!')
        with self.assertRaisesRegex(ValueError, 'pin'):
            self.worker.verify_pack(pack / 'replay-manifest.json', self.request)

    def test_metadata_only_cache_cannot_be_ready(self):
        pack = self.pack()
        manifest = self.worker.load(pack/'replay-manifest.json')
        manifest['files'] = [p for p in manifest['files'] if p['path']=='data.bin']
        (pack/'replay-manifest.json').write_text(json.dumps(manifest))
        with self.assertRaisesRegex(ValueError, 'required|pin'):
            self.worker.verify_pack(pack/'replay-manifest.json', self.request)

    def test_empty_pinned_scene_cannot_establish_real_map(self):
        manifest = self.root/'map.json'
        manifest.write_text(json.dumps(dict(schema='mvm-map-pack-1', codename='Triad', placeholder=False, scene={})))
        entry=dict(codename='Triad', placeholder=False,manifest_path=str(manifest),manifest_sha256=self.worker.sha(manifest),
            native_package='/Game/Maps/Triad/Triad',replay_builds=['fixture'])
        with self.assertRaisesRegex(ValueError, 'scene'):
            self.worker.select_map({'maps':[entry]}, '/Game/Maps/Triad/Triad','Triad',self.root,'fixture')

    def test_provenance_paths_are_not_runtime_asset_references(self):
        provenance=dict(file='C:/historical-unavailable/lighting.json',sha256='0'*64)
        self.worker.verify_asset_pins({'layer_sources':{'lighting':provenance},'source':provenance,'tools':provenance},self.root)
        with self.assertRaisesRegex(ValueError,'escape|pin'):
            self.worker.verify_asset_pins({'layers':{'lighting':provenance}},self.root)

    def test_map_checks_runtime_scene_and_layers_not_derived_history(self):
        (self.root/'scene.glb').write_bytes(b'actual fixture scene')
        scene=dict(file='scene.glb',sha256=self.worker.sha(self.root/'scene.glb'))
        manifest=self.root/'map.json'
        manifest.write_text(json.dumps(dict(schema='mvm-map-pack-1',codename='Triad',placeholder=False,scene=scene,layers={},
            derived_layers=dict(mra=dict(changes=[dict(file='not-runtime-relative.png',sha256='0'*64)])))))
        entry=dict(codename='Triad',placeholder=False,manifest_path=str(manifest),manifest_sha256=self.worker.sha(manifest),
            native_package='/Game/Maps/Triad/Triad',replay_builds=['fixture'])
        self.assertIsNotNone(self.worker.select_map({'maps':[entry]},'/Game/Maps/Triad/Triad','Triad',self.root,'fixture'))

    def test_atomic_publish_failure_leaves_no_cache_hit(self):
        pack = self.pack()
        destination = self.root / 'published'
        with patch.object(self.worker.os, 'replace', side_effect=OSError('simulated interrupted publication')):
            with self.assertRaises(OSError):
                self.worker.publish_pack(pack, destination, self.request)
        self.assertFalse(destination.exists())
        self.assertTrue((pack / 'replay-manifest.json').is_file())

    def test_interrupted_replacement_restores_previously_published_pack(self):
        pack = self.pack()
        destination = self.root / 'published'
        shutil.copytree(pack, destination)
        original_manifest = (destination/'replay-manifest.json').read_bytes()
        replace = self.worker.os.replace
        def interrupt_new_publication(source, target):
            if Path(source) == pack and Path(target) == destination:
                raise OSError('simulated publication interruption')
            return replace(source, target)
        with patch.object(self.worker.os, 'replace', side_effect=interrupt_new_publication):
            with self.assertRaises(OSError):
                self.worker.publish_pack(pack, destination, self.request)
        self.assertEqual((destination/'replay-manifest.json').read_bytes(), original_manifest)
        self.worker.verify_pack(destination/'replay-manifest.json', self.request)

    def test_source_change_before_publish_cannot_publish(self):
        pack = self.pack()
        self.source.write_bytes(b'changed')
        destination = self.root / 'published'
        with self.assertRaisesRegex(ValueError, 'source changed'):
            self.worker.publish_pack(pack, destination, self.request)
        self.assertFalse(destination.exists())

    def asset(self, name, schema, **fields):
        directory = self.root / name
        directory.mkdir()
        (directory / 'rig.bin').write_bytes(b'real fixture assets')
        pin = dict(file='rig.bin', sha256=self.worker.sha(directory / 'rig.bin'))
        manifest = directory / 'manifest.json'
        if schema == 'mvm-player-assets-1':
            fields['agents'] = [dict(code='Fixture', rig=pin, appearance=pin, skeleton=pin)]
        elif schema == 'mvm-pov-rigs-1':
            fields['agents'] = [dict(code='Fixture', rig=pin, materials=[dict(base_color=pin)])]
        manifest.write_text(json.dumps(dict(schema=schema, **fields)))
        return dict(manifest_path=str(manifest), manifest_sha256=self.worker.sha(manifest), codes=['Fixture'])

    def test_body_without_real_pov_arms_is_missing_asset(self):
        body = self.asset('body', 'mvm-player-assets-1')
        self.assertEqual(self.worker.missing_agents({'agents': [body]}, ['Fixture'], self.root), ['Fixture'])
        arms = self.asset('arms', 'mvm-pov-rigs-1')
        self.assertEqual(self.worker.missing_agents({'agents': [body, arms]}, ['Fixture'], self.root), [])

    def test_map_build_and_native_package_are_required_identity(self):
        manifest = self.root / 'map.json'
        (self.root / 'scene.glb').write_bytes(b'pinned fixture scene')
        manifest.write_text(json.dumps(dict(schema='mvm-map-pack-1', codename='Triad', placeholder=False,
            scene=dict(file='scene.glb', sha256=self.worker.sha(self.root / 'scene.glb')))))
        entry = dict(codename='Triad', manifest_path=str(manifest), manifest_sha256=self.worker.sha(manifest), placeholder=False)
        self.assertIsNone(self.worker.select_map({'maps': [entry]}, '/Game/Maps/Triad/Triad', 'Triad', self.root, 'build13'))
        entry.update(native_package='/Game/Maps/Triad/Triad', build='build12')
        self.assertIsNone(self.worker.select_map({'maps': [entry]}, '/Game/Maps/Triad/Triad', 'Triad', self.root, 'build13'))
        entry['build'] = 'build13'
        self.assertIsNotNone(self.worker.select_map({'maps': [entry]}, '/Game/Maps/Triad/Triad', 'Triad', self.root, 'build13'))
        entry.pop('build')
        entry['replay_builds'] = ['build13']
        self.assertIsNotNone(self.worker.select_map({'maps': [entry]}, '/Game/Maps/Triad/Triad', 'Triad', self.root, 'build13'))

    def test_cancelled_child_is_stopped_and_diagnostic_log_retained(self):
        work = self.root / 'work'
        work.mkdir()
        (work / 'tmp').mkdir()
        runner = self.worker.Runner(work, lambda *args: None)
        with patch.object(self.worker, 'working_set', side_effect=KeyboardInterrupt):
            with self.assertRaises(KeyboardInterrupt):
                runner.run('cancelled_fixture', [os.sys.executable, '-c', 'import time;time.sleep(10)'])
        self.assertIsNotNone(runner.process.poll())
        self.assertEqual(runner.stages[0]['stage'], 'cancelled_fixture')
        self.assertTrue(Path(runner.stages[0]['log_path']).is_file())

    def test_timeout_stops_owned_child_and_records_failure_log(self):
        work = self.root / 'work'
        work.mkdir()
        (work / 'tmp').mkdir()
        runner = self.worker.Runner(work, lambda *args: None)
        with self.assertRaisesRegex(ValueError, 'elapsed-time budget'):
            runner.run('timeout_fixture', [os.sys.executable, '-c', 'import time;time.sleep(10)'], timeout=.1)
        self.assertIsNotNone(runner.process.poll())
        self.assertTrue(Path(runner.stages[0]['log_path']).is_file())

    def test_desktop_size_caps_reject_undisplayable_products(self):
        match = self.root/'match'
        match.mkdir()
        for name in ('match-data.json', 'player-tracks.bin', 'gunfire.json', 'manifest.json'):
            (match/name).write_bytes(b'{}')
        weapon = self.root/'weapon.json'
        weapon.write_bytes(b'{}')
        with (match/'gunfire.json').open('r+b') as stream:
            stream.truncate(16<<20)
        with self.assertRaisesRegex(ValueError, 'desktop byte limit exceeded: gunfire'):
            self.worker.verify_desktop_sizes(match, weapon)

    def test_explicit_unsupported_layout_has_precise_human_error(self):
        log=self.root/'child.log'
        log.write_text('Traceback: internal stack\nValueError: unsupported replay layout: ambiguous phase controller\n')
        error=self.worker.child_failure('build_match',log)
        self.assertIsInstance(error,self.worker.UnsupportedReplayLayout)
        self.assertEqual(str(error),'Unsupported replay layout: ambiguous phase controller')
        log.write_text('ValueError: damaged required file\n')
        self.assertNotIsInstance(self.worker.child_failure('build_match',log),self.worker.UnsupportedReplayLayout)


class PipelineTests(unittest.TestCase):
    """Only native decode/header boundaries are synthetic; actual builders run."""
    def setUp(self):
        import prepare_replay
        self.worker = prepare_replay
        self.fixture = match_fixture.PhaseControllerTests()
        self.fixture.setUp()
        self.addCleanup(self.fixture.doCleanups)
        self.fixture.build()
        self.root = self.fixture.base
        self.bundle = self.root / 'bundle'
        self.bundle.mkdir()
        for name in self.worker.SCRIPT_NAMES:
            shutil.copyfile(Path(__file__).with_name(name), self.bundle / name)
        tools = self.bundle / 'preparation-tools.json'
        tools.write_text('{}')
        self.tools = tools
        self.request = dict(schema='mvm-replay-preparation-request-1', source_file=str(self.fixture.vrf),
            source_sha256=self.worker.sha(self.fixture.vrf), source_bytes=self.fixture.vrf.stat().st_size,
            tool_version='fixture', app_root=str(self.root), attempt_root=str(self.root/'attempt'),
            publish_root=str(self.root/'cache/packs'), inventory=self.inventory())
        self.mode = ''
        owner = self
        real_runner = self.worker.Runner
        class NativeBoundaryFixture(real_runner):
            def run(self, stage, command, timeout=120, memory=350*(1<<20)):
                if stage not in ('metadata', 'decode', 'envelope'):
                    if stage=='build_match' and owner.mode=='unsupported_layout':
                        log=self.work/'build_match.log'
                        log.write_text('ValueError: unsupported replay layout: fixture unimplemented lifecycle\n')
                        raise owner.worker.child_failure(stage,log)
                    if stage == 'validate_match' and owner.mode == 'validator_failure':
                        raise ValueError('fixture validator refused')
                    return super().run(stage, command, timeout, memory)
                self.callback(stage, 'Fixture native boundary: ' + stage)
                log = self.work / (stage + '.log')
                log.write_text('Synthetic native boundary, real generic reducers follow.\n')
                self.stages.append(dict(stage=stage, log_path=str(log), returncode=0))
                if stage == 'metadata':
                    target = self.work/'metadata'
                    target.mkdir()
                    (target/'metadata.json').write_text(json.dumps(dict(source_sha256=owner.request['source_sha256'],
                        source_size_bytes=owner.request['source_bytes'], replay_build='fixture',
                        full_parse_support_status='UnsupportedVersion' if owner.mode == 'unsupported' else 'Supported',
                        full_parse_unsupported_reason='Fixture unsupported version',
                        levels=[dict(package='/Game/Maps/FixtureMap/FixtureMap')])) )
                elif stage == 'decode':
                    target = self.work/'export'
                    shutil.copytree(owner.fixture.export, target)
                    manifest = json.loads((target/'manifest.json').read_text())
                    manifest['source_size_bytes'] = owner.request['source_bytes']
                    if owner.mode == 'partial_parser':
                        manifest['parse_status'] = 'partial'
                    (target/'manifest.json').write_text(json.dumps(manifest))
                    (target/'run-result.json').write_text(json.dumps(dict(status='completed', source_sha256=owner.request['source_sha256'])))
                    if owner.mode == 'source_mutation':
                        owner.fixture.vrf.write_bytes(b'source changed during decoder')
                else:
                    target = self.work/'envelope'
                    target.mkdir()
                    shutil.copyfile(owner.fixture.envelope, target/'events.ndjson')
                return log
        self.runner_type = NativeBoundaryFixture

    def inventory(self):
        assets = self.root/'assets'
        assets.mkdir()
        (assets/'asset.bin').write_bytes(b'actual pinned fixture asset')
        pin = dict(file='asset.bin', sha256=self.worker.sha(assets/'asset.bin'))
        codes = ['Agent'+str(i) for i in range(10)]
        values = [('map.json', dict(schema='mvm-map-pack-1', codename='FixtureMap', name='Fixture', placeholder=False, scene=pin)),
            ('body.json', dict(schema='mvm-player-assets-1', agents=[dict(code=c, rig=pin, appearance=pin, skeleton=pin) for c in codes])),
            ('arms.json', dict(schema='mvm-pov-rigs-1', agents=[dict(code=c, rig=pin, materials=[dict(base_color=pin)]) for c in codes]))]
        for name, value in values:
            (assets/name).write_text(json.dumps(value))
        def entry(name):
            return dict(manifest_path=str(assets/name), manifest_sha256=self.worker.sha(assets/name), codes=codes)
        return dict(maps=[entry('map.json') | dict(codename='FixtureMap', placeholder=False,
            native_package='/Game/Maps/FixtureMap/FixtureMap', replay_builds=['fixture'])],
            agents=[entry('body.json'), entry('arms.json')])

    def prepare(self, suffix=''):
        self.request['attempt_root'] = str(self.root/('attempt'+suffix))
        fake_tools = dict(python=dict(path=sys.executable))
        with patch.object(self.worker, 'toolchain', return_value=(fake_tools, Path('fixture-native-decoder'))), \
             patch.object(self.worker, 'Runner', self.runner_type):
            return self.worker.prepare(self.request, self.tools, Path(self.request['attempt_root'])/'status.json',
                Path(self.request['attempt_root'])/'result.json')

    def test_actual_generic_builders_publish_once_and_restart_reuses_cache(self):
        result = self.prepare()
        self.assertEqual(result['status'], 'ready', result)
        self.assertEqual([s['stage'] for s in result['stages']], ['metadata','decode','envelope','build_match','validate_match','build_weapon_state','stage_pack'])
        self.assertEqual(result['counts']['track_samples'], 20)
        manifest = self.worker.load(result['published_manifest_path'])
        self.assertEqual(manifest['map']['codename'], 'FixtureMap')
        self.assertTrue(manifest['conventions']['eye_offset_cm'] > 0)
        self.assertIsNone(manifest['recording_player']['character_guid'])
        self.assertEqual(manifest['counts']['weapon_windows'], 0)
        repeated = self.prepare('-restart')
        self.assertEqual(repeated['status'], 'ready', repeated)
        self.assertTrue(repeated['cache_reused'])
        self.assertEqual(repeated['stages'], [])
        self.assertEqual(repeated['published_manifest_sha256'], result['published_manifest_sha256'])

    def test_permanent_unsupported_version_never_decodes(self):
        self.mode = 'unsupported'
        result = self.prepare()
        self.assertEqual(result['status'], 'unsupported_version')
        self.assertEqual([s['stage'] for s in result['stages']], ['metadata'])
        self.assertNotIn('published_manifest_path', result)

    def test_partial_parser_never_runs_builders_or_publishes(self):
        self.mode = 'partial_parser'
        result = self.prepare()
        self.assertEqual(result['status'], 'failed')
        self.assertFalse(result['parser_completed'])
        self.assertIn('parser did not complete', result['message'])
        self.assertFalse(Path(self.request['publish_root']).exists())

    def test_explicit_layout_failure_is_permanent_unsupported_with_human_reason(self):
        self.mode='unsupported_layout'
        result=self.prepare()
        self.assertEqual(result['status'],'unsupported_version',result)
        self.assertEqual(result['error_code'],'unsupported_replay_layout')
        self.assertTrue(result['parser_completed'])
        self.assertEqual(result['message'],'Unsupported replay layout: fixture unimplemented lifecycle')
        self.assertNotIn('published_manifest_path',result)

    def test_source_mutation_after_decode_never_publishes(self):
        self.mode = 'source_mutation'
        result = self.prepare()
        self.assertEqual(result['status'], 'failed')
        self.assertIn('source changed', result['message'])
        self.assertFalse(Path(self.request['publish_root']).exists())

    def test_failed_real_match_validator_never_stages_pack(self):
        self.mode = 'validator_failure'
        result = self.prepare()
        self.assertEqual(result['status'], 'failed')
        self.assertIn('validator refused', result['message'])
        self.assertFalse(Path(self.request['publish_root']).exists())

    def test_missing_real_map_retains_validated_match_and_retries_without_decode(self):
        maps = self.request['inventory']['maps']
        self.request['inventory']['maps'] = []
        result = self.prepare()
        self.assertEqual(result['status'], 'needs_map_assets')
        self.assertTrue(result['match_prepared'])
        self.assertIn('decode', [s['stage'] for s in result['stages']])
        self.assertFalse(Path(self.request['publish_root']).exists())
        self.request['inventory']['maps'] = maps
        retry = self.prepare('-assets-arrived')
        self.assertEqual(retry['status'], 'ready', retry)
        self.assertTrue(retry['prepared_match_reused'])
        self.assertNotIn('decode', [s['stage'] for s in retry['stages']])

    def test_missing_real_agent_arms_cannot_be_ready(self):
        arms = self.request['inventory']['agents'].pop()
        result = self.prepare()
        self.assertEqual(result['status'], 'needs_agent_assets', result)
        self.assertEqual(len(result['missing_agents']), 10)
        self.assertTrue(result['match_prepared'])
        self.assertFalse(Path(self.request['publish_root']).exists())
        self.request['inventory']['agents'].append(arms)
        retry = self.prepare('-arms-arrived')
        self.assertEqual(retry['status'], 'ready', retry)
        self.assertNotIn('decode', [s['stage'] for s in retry['stages']])

    def test_corrupt_cached_product_is_rebuilt_and_old_pack_leaves_discovery(self):
        result = self.prepare()
        self.assertEqual(result['status'], 'ready', result)
        manifest_path = Path(result['published_manifest_path'])
        (manifest_path.parent/'source-match/player-tracks.bin').write_bytes(b'corruption')
        repaired = self.prepare('-repair')
        self.assertEqual(repaired['status'], 'ready', repaired)
        self.assertFalse(repaired['cache_reused'])
        self.assertTrue(repaired['prepared_match_reused'])
        self.assertEqual([s['stage'] for s in repaired['stages']], ['stage_pack'])
        self.assertEqual(len(list(Path(self.request['publish_root']).rglob('replay-manifest.json'))), 1)
        self.assertEqual(len(list((Path(self.request['publish_root']).parent/'history').rglob('replay-manifest.json'))), 1)

    def test_corrupt_prepared_match_requires_fresh_decode(self):
        maps = self.request['inventory']['maps']
        self.request['inventory']['maps'] = []
        result = self.prepare()
        self.assertEqual(result['status'], 'needs_map_assets', result)
        checkpoint = Path(result['prepared_manifest_path']).parent
        (checkpoint/'match/player-tracks.bin').write_bytes(b'corruption')
        self.request['inventory']['maps'] = maps
        retry = self.prepare('-repair-checkpoint')
        self.assertEqual(retry['status'], 'ready', retry)
        self.assertFalse(retry['prepared_match_reused'])
        self.assertIn('decode', [s['stage'] for s in retry['stages']])


if __name__ == '__main__':
    unittest.main()
