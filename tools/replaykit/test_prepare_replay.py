"""Small replay preparation contract tests; no native decoder or game runs."""
import importlib.util
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
import test_build_stream_match as match_fixture

ROOT = Path(__file__).resolve().parents[2]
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
        # The host's free memory is not under test; a busy PC must not change these results.
        memory = patch.object(self.worker, 'available_memory', return_value=1 << 34)
        memory.start()
        self.addCleanup(memory.stop)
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

    def test_cold_map_uses_next_verified_exact_candidate_after_broken_closure(self):
        package, code = '/Game/Maps/Triad/Triad', 'Triad'
        build, other = '++Ares-Core+release-13.09', '++Ares-Core+release-13.08'
        def candidate(name, patch, corrupt=False):
            base = self.root/name
            base.mkdir()
            scene = base/'scene.glb'
            scene.write_bytes(b'pinned fixture scene')
            evidence = base/'evidence.json'
            evidence.write_text(json.dumps(dict(schema='mvm-map-compatibility-evidence-1', codename=code,
                native_package=package, replay_builds=[patch], kind='source_native_metadata',
                native_property_proof='Decoded native map identity.',
                property_chain=[dict(source=dict(file='historical-metadata.json', sha256='0'*64),
                    json_pointer='/NativePackage', value=package)])))
            scene_pin = dict(file=scene.name, sha256=self.worker.sha(scene))
            manifest = base/'map.json'
            manifest.write_text(json.dumps(dict(schema='mvm-map-pack-1', codename=code, name=name,
                placeholder=False, scene=scene_pin, layers=dict(runtime=scene_pin),
                native_compatibility=dict(native_package=package, replay_builds=[patch], basis='Verified source',
                    evidence=dict(file=evidence.name, sha256=self.worker.sha(evidence))))))
            if corrupt:
                scene.unlink()
            return dict(codename=code, placeholder=False, manifest_path=str(manifest),
                manifest_sha256=self.worker.sha(manifest), native_package=package, replay_builds=[patch])
        broken, wrong, good = candidate('broken', build, True), candidate('wrong', other), candidate('good', build)
        inventory = {'maps': [broken, wrong, good]}
        selected = self.worker.select_map(inventory, package, code, self.root, build)
        self.assertEqual(selected['manifest_sha256'], good['manifest_sha256'])
        self.assertIsNone(self.worker.select_map(inventory, package, code, self.root, build,
                                                required_manifest_sha256=broken['manifest_sha256']))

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
        elif schema == 'mvm-agent-pack-1':
            fields['players'] = [dict(code='Fixture', rig=pin, appearance=pin, skeleton=pin)]
            fields['pov'] = [dict(code='Fixture', rig=pin, materials=[dict(base_color=pin)])]
        manifest.write_text(json.dumps(dict(schema=schema, **fields)))
        return dict(manifest_path=str(manifest), manifest_sha256=self.worker.sha(manifest), codes=['Fixture'])

    def replace_agent_manifest(self, entry, manifest):
        path = Path(entry['manifest_path'])
        path.write_text(json.dumps(manifest))
        return entry | {'manifest_sha256':self.worker.sha(path)}

    def desktop_missing(self, entries, build='++Ares-Core+release-13.09'):
        return self.worker.missing_agents({'agent_selection':'desktop-order-1', 'agents':entries},
                                          ['Fixture'], self.root, build)

    def test_desktop_agent_order_skips_shadowed_lower_tier_rig_pins(self):
        build = '++Ares-Core+release-13.09'
        exact = self.asset('exact', 'mvm-agent-pack-1', replay_builds=[build])
        body = self.asset('base-body', 'mvm-player-assets-1')
        pov = self.asset('base-pov', 'mvm-pov-rigs-1')
        legacy = self.asset('legacy', 'mvm-agent-pack-1')
        Path(legacy['manifest_path']).with_name('rig.bin').write_bytes(b'changed lower-tier payload')
        self.assertEqual(self.desktop_missing([legacy, body, pov], build), [])
        Path(body['manifest_path']).with_name('rig.bin').write_bytes(b'changed shadowed base payload')
        self.assertEqual(self.desktop_missing([legacy, body, pov, exact], build), [])
        with self.assertRaisesRegex(ValueError, 'asset file pin mismatch'):
            self.worker.missing_agents({'agents':[exact, legacy]}, ['Fixture'], self.root, build)

    def test_desktop_agent_order_rejects_preferred_missing_role_without_fallback(self):
        build = '++Ares-Core+release-13.09'
        selected = self.asset('missing-selected', 'mvm-agent-pack-1', replay_builds=[build])
        fallback = self.asset('healthy-fallback', 'mvm-agent-pack-1')
        Path(selected['manifest_path']).with_name('rig.bin').unlink()
        selected |= {'codes':[], 'body_codes':[], 'pov_codes':[]}
        with self.assertRaisesRegex(ValueError, 'asset file pin mismatch'):
            self.desktop_missing([fallback, selected], build)
        self.assertEqual(self.worker.missing_agents({'agents':[fallback, selected]}, ['Fixture'], self.root, build), [])

    def test_desktop_agent_order_preserves_inventory_and_first_row_order(self):
        build = '++Ares-Core+release-13.09'
        first = self.asset('z-first-root', 'mvm-agent-pack-1', replay_builds=[build])
        second = self.asset('a-second-root', 'mvm-agent-pack-1', replay_builds=[build])
        Path(second['manifest_path']).with_name('rig.bin').write_bytes(b'changed same-tier payload')
        self.assertEqual(self.desktop_missing([first, second], build), [])
        with self.assertRaisesRegex(ValueError, 'asset file pin mismatch'):
            self.desktop_missing([second, first], build)
        manifest = self.worker.load(first['manifest_path'])
        original = manifest['players'][0]
        duplicate = original | {'rig':original['rig'] | {'file':'missing-second-row.bin'}}
        first = self.replace_agent_manifest(first, manifest | {'players':[original, duplicate]})
        self.assertEqual(self.desktop_missing([first], build), [])
        first = self.replace_agent_manifest(first, manifest | {'players':[duplicate, original]})
        with self.assertRaisesRegex(ValueError, 'asset file pin mismatch'):
            self.desktop_missing([first], build)

    def test_desktop_agent_order_uses_independent_roles_and_skips_wrong_patch(self):
        build = '++Ares-Core+release-13.09'
        exact = self.asset('exact-body', 'mvm-agent-pack-1', replay_builds=[build])
        legacy = self.asset('legacy-pov', 'mvm-agent-pack-1')
        wrong = self.asset('wrong-patch', 'mvm-agent-pack-1', replay_builds=['++Ares-Core+release-13.08'])
        exact = self.replace_agent_manifest(exact, self.worker.load(exact['manifest_path']) | {'pov':[]})
        legacy = self.replace_agent_manifest(legacy, self.worker.load(legacy['manifest_path']) | {'players':[]})
        exact |= {'codes':[], 'body_codes':[], 'pov_codes':['NotInManifest']}
        legacy |= {'codes':[], 'body_codes':['NotInManifest'], 'pov_codes':[]}
        Path(wrong['manifest_path']).with_name('rig.bin').unlink()
        self.assertEqual(self.desktop_missing([wrong, exact], build), ['Fixture'])
        self.assertEqual(self.desktop_missing([legacy, wrong, exact], build), [])

    def test_desktop_agent_order_eagerly_verifies_non_roster_bundled_roles_only(self):
        build = '++Ares-Core+release-13.09'
        supplemental = self.asset('supplement', 'mvm-agent-pack-1', replay_builds=[build])
        manifest = self.worker.load(supplemental['manifest_path'])
        original = manifest['players'][0]
        non_roster = original | {'code':'NonRoster', 'rig':original['rig'] | {'file':'missing-non-roster.bin'}}
        supplemental = self.replace_agent_manifest(supplemental, manifest | {'players':[original, non_roster]})
        self.assertEqual(self.desktop_missing([supplemental], build), [])
        for schema in ('mvm-player-assets-1', 'mvm-pov-rigs-1'):
            with self.subTest(schema=schema):
                base = self.asset(schema, schema)
                manifest = self.worker.load(base['manifest_path'])
                row = manifest['agents'][0]
                missing = row | {'code':'NonRoster', 'rig':row['rig'] | {'file':'missing-non-roster.bin'}}
                base = self.replace_agent_manifest(base, manifest | {'agents':[row, missing]})
                with self.assertRaisesRegex(ValueError, 'asset file pin mismatch'):
                    self.desktop_missing([base, supplemental], build)

    def test_unknown_agent_selection_mode_is_refused(self):
        with self.assertRaisesRegex(ValueError, 'agent selection'):
            self.worker.missing_agents({'agent_selection':'future-order', 'agents':[]}, ['Fixture'], self.root)

    def test_body_without_real_pov_arms_is_missing_asset(self):
        body = self.asset('body', 'mvm-player-assets-1')
        self.assertEqual(self.worker.missing_agents({'agents': [body]}, ['Fixture'], self.root), ['Fixture'])
        arms = self.asset('arms', 'mvm-pov-rigs-1')
        self.assertEqual(self.worker.missing_agents({'agents': [body, arms]}, ['Fixture'], self.root), [])

    def test_independent_supplemental_body_and_pov_advertisements_cover_same_build(self):
        build, other = '++Ares-Core+release-13.09', '++Ares-Core+release-13.08'
        def role_entry(name, role, patch):
            entry = self.asset(name, 'mvm-agent-pack-1', replay_builds=[patch])
            path = Path(entry['manifest_path'])
            manifest = self.worker.load(path)
            manifest['pov' if role == 'body' else 'players'] = []
            path.write_text(json.dumps(manifest))
            return entry | {'manifest_sha256':self.worker.sha(path), 'codes':[],
                'body_codes':['Fixture'] if role == 'body' else [],
                'pov_codes':['Fixture'] if role == 'pov' else []}
        body = role_entry('patch-body', 'body', build)
        arms = role_entry('patch-pov', 'pov', build)
        wrong_arms = role_entry('wrong-patch-pov', 'pov', other)
        Path(wrong_arms['manifest_path']).with_name('rig.bin').unlink()
        self.assertEqual(self.worker.missing_agents({'agents':[body, wrong_arms]}, ['Fixture'], self.root, build), ['Fixture'])
        self.assertEqual(self.worker.missing_agents({'agents':[body, wrong_arms, arms]}, ['Fixture'], self.root, build), [])
        spoofed_body = arms | {'body_codes':['Fixture']}
        self.assertEqual(self.worker.missing_agents({'agents':[spoofed_body]}, ['Fixture'], self.root, build), ['Fixture'])
        Path(arms['manifest_path']).with_name('rig.bin').unlink()
        with self.assertRaisesRegex(ValueError, 'asset file pin mismatch'):
            self.worker.missing_agents({'agents':[body, arms]}, ['Fixture'], self.root, build)

    def test_explicit_empty_and_malformed_agent_role_codes(self):
        entry = self.asset('legacy-both', 'mvm-agent-pack-1')
        self.assertEqual(self.worker.missing_agents({'agents':[entry | {'pov_codes':[]}]}, ['Fixture'], self.root), ['Fixture'])
        self.assertEqual(self.worker.missing_agents({'agents':[entry | {'pov_codes':['Fixture']}]}, ['Fixture'], self.root), [])
        for invalid in (None, 'Fixture', [1]):
            with self.subTest(invalid=invalid), self.assertRaisesRegex(ValueError, 'agent inventory pov_codes'):
                self.worker.missing_agents({'agents':[entry | {'pov_codes':invalid}]}, ['Fixture'], self.root)

    def test_agent_manifest_over_four_mib_stays_within_agent_budget(self):
        body = self.asset('body', 'mvm-player-assets-1', padding='x' * (4 << 20))
        arms = self.asset('arms', 'mvm-pov-rigs-1')
        self.assertEqual(self.worker.missing_agents({'agents': [body, arms]}, ['Fixture'], self.root), [])

    def test_supplemental_agent_build_uses_manifest_before_rig_pins(self):
        build = '++Ares-Core+release-13.09'
        other = '++Ares-Core+release-13.08'
        entry = self.asset('supplement', 'mvm-agent-pack-1', replay_builds=[build, '++Ares-Core+release-104.2'])
        inventory = {'agents': [entry]}
        self.assertEqual(self.worker.missing_agents(inventory, ['Fixture'], self.root), ['Fixture'])
        self.assertEqual(self.worker.missing_agents(inventory, ['Fixture'], self.root, build), [])
        entry['replay_builds'] = [other]
        self.assertEqual(self.worker.missing_agents(inventory, ['Fixture'], self.root, build), [])
        (Path(entry['manifest_path']).parent / 'rig.bin').unlink()
        self.assertEqual(self.worker.missing_agents(inventory, ['Fixture'], self.root, other), ['Fixture'])
        with self.assertRaisesRegex(ValueError, 'asset file pin mismatch'):
            self.worker.missing_agents(inventory, ['Fixture'], self.root, build)

    def test_malformed_explicit_supplemental_agent_build_claim_is_refused(self):
        build = '++Ares-Core+release-13.09'
        invalid = [None, build, [], [1], [build, build], ['13.09'], [build + '\n'],
                   ['++Ares-Core+release-13.０９'], ['++Ares-Core+release-1000.9'],
                   [f'++Ares-Core+release-13.{n}' for n in range(17)]]
        for i, claim in enumerate(invalid):
            with self.subTest(claim=claim):
                entry = self.asset(f'invalid-{i}', 'mvm-agent-pack-1', replay_builds=claim)
                with self.assertRaisesRegex(ValueError, 'agent pack replay builds'):
                    self.worker.missing_agents({'agents': [entry]}, ['Fixture'], self.root, build)

    def test_only_supplemental_manifest_build_claims_restrict_agents(self):
        legacy = self.asset('legacy', 'mvm-agent-pack-1')
        legacy['replay_builds'] = ['++Ares-Core+release-13.08']
        build = '++Ares-Core+release-13.09'
        self.assertEqual(self.worker.missing_agents({'agents': [legacy]}, ['Fixture'], self.root, build), [])
        body = self.asset('body', 'mvm-player-assets-1', replay_builds=None)
        arms = self.asset('arms', 'mvm-pov-rigs-1', replay_builds=[])
        self.assertEqual(self.worker.missing_agents({'agents': [body, arms]}, ['Fixture'], self.root, build), [])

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
        # A made-up match of 70 minutes: ten players, 128 samples a second, 25 bytes a sample.
        for path, size in ((match/'player-tracks.bin', 70*60*128*10*25), (weapon, 40<<20)):
            with path.open('r+b') as stream:
                stream.truncate(size)
        self.worker.verify_desktop_sizes(match, weapon)
        with (match/'player-tracks.bin').open('r+b') as stream:
            stream.truncate((256<<20)+1)
        with self.assertRaisesRegex(ValueError, 'desktop byte limit exceeded: player-tracks'):
            self.worker.verify_desktop_sizes(match, weapon)
        with (match/'player-tracks.bin').open('r+b') as stream:
            stream.truncate(2)
        reducer_memory = sys.modules['prepare_match'].reducer_memory
        self.assertEqual((reducer_memory(20<<20), reducer_memory(120<<20)), (350<<20, 1050<<20))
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
        self.assertNotIn('phase controller',self.worker.user_message(error,'build_match'))
        sentence='This replay has 12 players, and Valorant Director opens matches with up to 10.'
        log.write_text('Traceback: internal stack\nReplayRefused: '+sentence+'\n')
        error=self.worker.child_failure('build_match',log)
        self.assertIsInstance(error,self.worker.UnsupportedReplayLayout)
        self.assertEqual(self.worker.user_message(error,'build_match'),sentence)
        for stage, reason, expected in (
                ('metadata', 'Replay info magic mismatch: expected 1, got 2.', 'This file is not a VALORANT replay.'),
                ('decode', 'Error while parsing replay data chunk: ReadBytes failed with EndOfArchive. Position=7, Length=8.', 'damaged or incomplete')):
            log.write_text('progress 38\nprogress 39\n'+json.dumps({'status': 'failed', 'reason': reason})+'\n')
            error=self.worker.child_failure(stage,log)
            self.assertIn(expected, self.worker.user_message(error, stage))
            self.assertNotIn('Retry', self.worker.user_message(error, stage))
            # While an unknown version is tried the same stop still counts against the version.
            self.assertTrue(sys.modules['prepare_match'].about_version(error))
        log.write_text(json.dumps({'status': 'failed', 'reason': 'something else'})+'\n')
        self.assertIn('Retry', self.worker.user_message(self.worker.child_failure('decode', log), 'decode'))
        log.write_text('ValueError: damaged required file\n')
        self.assertNotIsInstance(self.worker.child_failure('build_match',log),self.worker.UnsupportedReplayLayout)


class PipelineTests(unittest.TestCase):
    """Only native decode/header boundaries are synthetic; actual builders run."""
    build = '++Ares-Core+release-13.09'

    def setUp(self):
        import prepare_replay
        self.worker = prepare_replay
        # The host's free memory is not under test; a busy PC must not change these results.
        memory = patch.object(self.worker, 'available_memory', return_value=1 << 34)
        memory.start()
        self.addCleanup(memory.stop)
        self.fixture = match_fixture.PhaseControllerTests()
        self.fixture.setUp()
        self.addCleanup(self.fixture.doCleanups)
        self.fixture.build()
        export_manifest = self.fixture.export / 'manifest.json'
        export_manifest.write_text(json.dumps(self.worker.load(export_manifest) | {'replay_build': self.build}))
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
        self.mode, self.stopped_stage, self.stop_text = '', None, 'build: child failed; see fixture.log'
        self.candidates, self.readable_as, self.tried = [], None, []
        owner = self
        real_runner = self.worker.Runner
        class NativeBoundaryFixture(real_runner):
            def run(self, stage, command, timeout=120, memory=350*(1<<20)):
                if stage not in ('metadata', 'decode', 'envelope'):
                    if stage=='build_match' and owner.mode=='unsupported_layout':
                        log=self.work/'build_match.log'
                        log.write_text('ValueError: unsupported replay layout: fixture unimplemented lifecycle\n')
                        raise owner.worker.child_failure(stage,log)
                    if stage == owner.stopped_stage:
                        (self.work/'movement').mkdir(exist_ok=True)
                        raise ValueError(owner.stop_text)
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
                        source_size_bytes=owner.request['source_bytes'], replay_build=owner.build,
                        full_parse_support_status='UnsupportedVersion' if owner.mode == 'unsupported' or owner.candidates else 'Supported',
                        full_parse_unsupported_reason='Fixture unsupported version',
                        untested_candidates=owner.candidates, newest_version='++Ares-Core+release-13.11',
                        levels=[dict(package='/Game/Maps/FixtureMap/FixtureMap')])) )
                elif stage == 'decode':
                    target = self.work/'export'
                    stand_in = next((str(v)[3:] for v in command if str(v).startswith('as=')), None)
                    owner.tried.append(stand_in)
                    if stand_in is not None and stand_in != owner.readable_as:
                        target.mkdir()
                        (target/'events.ndjson.gz').write_bytes(b'partial')
                        raise owner.worker.child_failure(stage, log)
                    shutil.copytree(owner.fixture.export, target)
                    manifest = json.loads((target/'manifest.json').read_text())
                    manifest['source_size_bytes'] = owner.request['source_bytes']
                    if owner.mode in ('recorded_effects', 'recorded_effects_v2'):
                        path = target/'events.ndjson'
                        rows = [json.loads(line) for line in path.read_text().splitlines()]
                        manager = '/Script/ShooterGame.EffectManagerComponent'
                        replacement = owner.mode == 'recorded_effects_v2'
                        for row in rows:
                            if row['type'] == 'actor_spawned':
                                actor = row['actor_net_guid']
                                row.setdefault('channel', 77 if replacement and actor == 1000 else actor)
                        play, stop = 'MulticastPlayContinuousEffect', 'MulticastStopContinuousEffect'
                        started = dict(EffectId=42, EffectContainer=dict(net_guid=9021, path='/Game/Fixture/FXC_Owner.FXC_Owner_C'))
                        ended = dict(EffectId=42)
                        events = [(100, 1000, 1000, play, started), (200, 1000, 1000, stop, ended)]
                        if replacement:
                            events = [(100, 1000, 77, play, started), (310, 1010, 78, stop, ended),
                                      (320, 1010, 78, play, started), (340, 1010, 78, stop, ended)]
                        for time, actor, channel, function, payload in events:
                            rows.append(dict(type='rpc_received', time_ms=time, packet_id=time, actor_net_guid=actor,
                                object_net_guid=987, channel=channel, class_path=manager, function_name=function,
                                function_export_path=manager+':'+function, was_decoded=True, payload=payload))
                        if replacement:
                            rows.sort(key=lambda row: row['time_ms'])
                        path.write_text(''.join(json.dumps(row)+'\n' for row in rows))
                        manifest['counts']['events'] = len(rows)
                    if owner.mode == 'partial_parser':
                        manifest['parse_status'] = 'partial'
                    (target/'manifest.json').write_text(json.dumps(manifest))
                    (target/'run-result.json').write_text(json.dumps(dict(status='completed', source_sha256=owner.request['source_sha256'],
                        detail=dict(stand_in_version=stand_in))))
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
            native_package='/Game/Maps/FixtureMap/FixtureMap', replay_builds=[self.build])],
            agents=[entry('body.json'), entry('arms.json')])

    def native_alternate(self, folder='alternate', build=None):
        original = self.request['inventory']['maps'][0]
        package, code = original['native_package'], original['codename']
        root = self.root / folder
        root.mkdir()
        scene = root / 'asset.bin'
        scene.write_bytes(b'current native map asset')
        evidence = root / 'evidence.json'
        builds = [build or self.build]
        evidence.write_text(json.dumps(dict(schema='mvm-map-compatibility-evidence-1', codename=code,
            native_package=package, replay_builds=builds, kind='source_native_metadata',
            native_property_proof='The synthetic native map identity is supplied by the decoded map definition.',
            property_chain=[dict(source=dict(file='retained-provenance.json', sha256='0'*64),
                                 json_pointer='/Fixture/Map', value=package)])))
        scene_pin = dict(file=scene.name, sha256=self.worker.sha(scene))
        manifest = root / 'map-manifest.json'
        manifest.write_text(json.dumps(dict(schema='mvm-map-pack-1', codename=code, name='Native Alternate',
            placeholder=False, scene=scene_pin, layers=dict(fixture=scene_pin),
            native_compatibility=dict(native_package=package, replay_builds=builds, basis='Pinned native metadata',
                evidence=dict(file=evidence.name, sha256=self.worker.sha(evidence))))))
        return original | {'manifest_path': str(manifest), 'manifest_sha256': self.worker.sha(manifest)}

    def prepare(self, suffix='', *, format_version=None):
        self.request['attempt_root'] = str(self.root/('attempt'+suffix))
        fake_tools = self.fixture_tools()
        if format_version is not None:
            fake_tools['format_version'] = format_version
        with patch.object(self.worker, 'toolchain', return_value=(fake_tools, Path('fixture-native-decoder'))), \
             patch.object(self.worker, 'Runner', self.runner_type):
            return self.worker.prepare(self.request, self.tools, Path(self.request['attempt_root'])/'status.json',
                Path(self.request['attempt_root'])/'result.json')

    def fixture_tools(self):
        tools = dict(python=dict(path=sys.executable, sha256=self.worker.sha(sys.executable)),
            files=[dict(path=p.name, sha256=self.worker.sha(p)) for p in self.bundle.glob('*.py')] +
                  [dict(path='decoder/BoundedReplayDecoder.exe', sha256='d' * 64)])
        return tools | {'prepared_recipe': self.worker.prepared_recipe(tools)}

    def test_typed_diagnostics_are_pinned_without_visual_coverage(self):
        result = self.prepare()
        self.assertEqual(result['status'], 'ready', result)
        checkpoint = self.worker.load(result['prepared_manifest_path'])
        pins = {row['path']:row for row in checkpoint['files']}
        self.assertIn('typed-abilities/manifest.json', pins)
        self.assertIn('typed-abilities/typed-ability-observations.json', pins)
        pack = self.worker.load(result['published_manifest_path'])
        self.assertNotIn('abilities', pack['layers'])
        self.assertIn('abilities', result['unavailable_layers'])
        restart = self.prepare('-diagnostic-restart')
        self.assertTrue(restart['cache_reused'], restart)
        self.assertEqual(restart['stages'], [])

    def test_a_layer_whose_builder_stops_is_missing_and_the_match_still_opens(self):
        self.record_abilities()
        layers = dict(build_recorded_effects=('recorded-effects', 'recorded_effects'), build_movement_state=('movement', 'movement_state'),
                      build_typed_abilities=('typed-abilities', None), build_ability_layer=('ability-layer', 'abilities'),
                      build_layers=('layers', 'spike'))
        for index, (stage, (folder, layer)) in enumerate(layers.items()):
            with self.subTest(stage=stage):
                self.stopped_stage = stage
                self.request['publish_root'] = str(self.root/f'cache-{index}/packs')
                result = self.prepare('-' + stage)
                self.assertEqual(result['status'], 'ready', result)
                receipt = Path(result['prepared_manifest_path']).parent/folder/'manifest.json'
                self.assertEqual((self.worker.load(receipt)['schema'], [p.name for p in receipt.parent.iterdir()]), ('mvm-absent-layer-1', ['manifest.json']))
                if layer:
                    self.assertIn('could not be built', self.worker.load(result['published_manifest_path'])['absent_layers'][layer])
                self.stopped_stage = None
                self.assertTrue(self.prepare('-again-' + stage)['cache_reused'])
        self.stopped_stage, self.stop_text = 'build_movement_state', 'waiting_for_resources: this PC is almost out of memory'
        self.request['publish_root'] = str(self.root/'cache-resources/packs')
        self.assertEqual(self.prepare('-resources')['status'], 'waiting_for_resources')

    def test_typed_diagnostic_repin_cannot_claim_render_support(self):
        result = self.prepare()
        self.assertEqual(result['status'], 'ready', result)
        prepared = Path(result['prepared_manifest_path']).parent
        path = prepared/'typed-abilities/manifest.json'
        diagnostic = self.worker.load(path)
        diagnostic['rendering_supported'] = True
        path.write_text(json.dumps(diagnostic))
        checkpoint = self.worker.load(prepared/'prepared-match.json')
        pin = next(row for row in checkpoint['files'] if row['path']=='typed-abilities/manifest.json')
        pin.update(sha256=self.worker.sha(path), bytes=path.stat().st_size)
        (prepared/'prepared-match.json').write_text(json.dumps(checkpoint))
        with self.assertRaisesRegex(ValueError, 'cannot claim rendering'):
            self.worker.verify_prepared(prepared, self.request, self.fixture_tools()['prepared_recipe'])

    def test_typed_checkpoint_requires_complete_traversal_even_if_repinned(self):
        result = self.prepare()
        self.assertEqual(result['status'], 'ready', result)
        prepared = Path(result['prepared_manifest_path']).parent
        path = prepared/'typed-abilities/manifest.json'
        diagnostic = self.worker.load(path)
        diagnostic['inputs']['events']['completed'] = False
        path.write_text(json.dumps(diagnostic))
        checkpoint = self.worker.load(prepared/'prepared-match.json')
        pin = next(row for row in checkpoint['files'] if row['path']=='typed-abilities/manifest.json')
        pin.update(sha256=self.worker.sha(path), bytes=path.stat().st_size)
        (prepared/'prepared-match.json').write_text(json.dumps(checkpoint))
        with self.assertRaisesRegex(ValueError, 'complete traversal'):
            self.worker.verify_prepared(prepared, self.request, self.fixture_tools()['prepared_recipe'])

    def test_typed_producer_changes_invalidate_recipe(self):
        tools = self.fixture_tools()
        original = self.worker.recipe_digest(tools['prepared_recipe'])
        for pin in tools['files']:
            if pin['path'] == 'build_stream_abilities.py':
                pin['sha256'] = 'a'*64
        self.assertNotEqual(original, self.worker.recipe_digest(self.worker.prepared_recipe(tools)))

    def record_rows(self, *rows):
        path, manifest = self.fixture.export/'events.ndjson', self.fixture.export/'manifest.json'
        with path.open('a', encoding='utf-8') as stream:
            stream.writelines(json.dumps(row, separators=(',', ':')) + '\n' for row in rows)
        value = self.worker.load(manifest)
        value['counts']['events'] += len(rows)
        manifest.write_text(json.dumps(value))

    def test_recorded_extras_reach_the_pack_and_a_changed_one_is_not_reused(self):
        self.record_rows(dict(type='actor_spawned', time_ms=100, packet_id=1, actor_net_guid=7000, channel=9, actor_path=None, archetype_path=None,
                              replication_class_path='/Game/GameObjects/CollectibleOrbs/UltPointOrb', location=dict(x=1, y=2, z=3), rotation=None, scale=None, velocity=None))
        result = self.prepare()
        self.assertEqual(result['status'], 'ready', result)
        published = Path(result['published_manifest_path'])
        pack = self.worker.load(published)
        self.assertEqual({key: pack['layers']['map_objects'][key] for key in ('file', 'counts')}, {'file': 'source-map-objects/map-objects.json',
            'counts': {'orbs': 1, 'orbs_picked_up': 0, 'walls': 0, 'walls_broken': 0, 'doors': 0}})
        self.assertIn('map_objects', result['coverage'])
        self.assertEqual(pack['absent_layers']['blinds'], 'Nobody was flashed or nearsighted in this replay.')
        self.assertEqual(pack['absent_layers']['cosmetics'], self.worker.UNAVAILABLE['cosmetics'])
        self.assertTrue(self.prepare('-again')['cache_reused'])
        checkpoint = Path(result['prepared_manifest_path']).parent
        receipt = self.worker.load(checkpoint/'layers/manifest.json')
        receipt['layers']['map_objects']['counts']['orbs'] = 2
        (checkpoint/'layers/manifest.json').write_text(json.dumps(receipt))
        value = self.worker.load(checkpoint/'prepared-match.json')
        pin = next(pin for pin in value['files'] if pin['path'] == 'layers/manifest.json')
        pin.update(sha256=self.worker.sha(checkpoint/'layers/manifest.json'), bytes=(checkpoint/'layers/manifest.json').stat().st_size)
        (checkpoint/'prepared-match.json').write_text(json.dumps(value))
        with self.assertRaisesRegex(ValueError, 'recorded extra differs from its receipt: map_objects'):
            self.worker.verify_prepared(checkpoint, self.request, value['recipe'])

    COSMETICS_FIXTURE = '''
import argparse, hashlib, json, pathlib
p = argparse.ArgumentParser()
for name in ('export', 'match', 'weapon-state', 'out'): p.add_argument('--' + name, type=pathlib.Path)
a = p.parse_args(); sha = lambda path: hashlib.sha256(path.read_bytes()).hexdigest()
match = json.loads(a.match.read_text())
raw = json.dumps(dict(schema='mvm-source-cosmetics-1', source_replay_sha256=match['source_replay_sha256'], duration_ms=match['duration_ms'],
    players=[dict(index=q['index'], character_guid=q['character_guid']) for q in match['players']], weapons=[{}], asset_tuples=[])).encode()
a.out.mkdir(); (a.out/'cosmetic-data.json').write_bytes(raw)
(a.out/'manifest.json').write_text(json.dumps(dict(source_replay_sha256=match['source_replay_sha256'], builder=dict(sha256=sha(pathlib.Path(__file__))),
    inputs=dict(export_manifest=sha(a.export/'manifest.json'), match=sha(a.match), weapon_state=sha(a.weapon_state)),
    output=dict(file='cosmetic-data.json', sha256=hashlib.sha256(raw).hexdigest(), bytes=len(raw)))))
'''

    def test_weapon_skins_are_used_when_the_tools_hold_their_builder_and_never_stop_the_match(self):
        script = self.bundle/'build_stream_cosmetics.py'
        script.write_text(self.COSMETICS_FIXTURE)
        result = self.prepare()
        self.assertEqual(result['status'], 'ready', result)
        self.assertIn('build_cosmetics', [stage['stage'] for stage in result['stages']])
        pack = self.worker.load(result['published_manifest_path'])
        self.assertEqual(pack['layers']['cosmetics']['counts']['weapons'], 1)
        self.assertNotIn('cosmetics', pack['absent_layers'])
        self.assertTrue(self.prepare('-again')['cache_reused'])
        script.write_text('raise ValueError("fixture has no skins")')
        self.request['publish_root'] = str(self.root/'cache-2/packs')
        result = self.prepare('-stopped')
        self.assertEqual(result['status'], 'ready', result)
        self.assertIn('could not be built', self.worker.load(result['published_manifest_path'])['absent_layers']['cosmetics'])

    def record_abilities(self, presentation=True):
        """Add recorded ability rows to the synthetic decoded stream; the real reducers then run on them."""
        path = self.fixture.export/'events.ndjson'
        rows = [json.loads(line) for line in path.read_text().splitlines()]
        smoke = '/Game/Characters/Wraith/S0/Ability_4/Zone_Wraith_4_Smoke'
        def spawn(time, actor, cls, rotation=None):
            return dict(type='actor_spawned', time_ms=time, actor_net_guid=actor, replication_class_path=cls,
                archetype_path='Default__'+cls.rsplit('/', 1)[-1]+'_C', location=dict(x=1, y=2, z=3), rotation=rotation,
                scale=dict(x=1, y=1, z=1))
        rows += [spawn(120, 5000, '/Game/Characters/Agent0/S0/Ability_Q/Projectile_Agent0_Q', dict(pitch=0, yaw=90, roll=0)),
                 dict(type='actor_closed', time_ms=180, actor_net_guid=5000, reason='destroyed')]
        if presentation:
            rows += [spawn(130, 5001, smoke), dict(type='export_group_received', time_ms=130, actor_net_guid=5001,
                object_net_guid=5001, is_actor=True, export_group_path=smoke, payload={'Instigator': 1000})]
        path.write_text(''.join(json.dumps(row)+'\n' for row in rows))
        manifest = self.worker.load(self.fixture.export/'manifest.json')
        manifest['counts']['events'] = len(rows)
        (self.fixture.export/'manifest.json').write_text(json.dumps(manifest))

    ABILITY_CHECKPOINT = {'ability-layer/manifest.json', 'ability-layer/ability-data.json',
        'ability-layer/ability-port-audit.json', 'ability-layer/ability-reduction-evidence.json'}
    ABILITY_SUPPLEMENT = {'ability_presentation/ability-presentation.json', 'ability_presentation/witnesses/ability-port-audit.json',
        'ability_presentation/witnesses/ability-reduction-evidence.json', 'ability_presentation/witnesses/match-data.json',
        'ability_presentation/witnesses/original-ability-data.json'}

    def test_ability_layer_is_generated_pinned_staged_and_cache_reused(self):
        self.record_abilities()
        result = self.prepare()
        self.assertEqual(result['status'], 'ready', result)
        self.assertIn('build_ability_layer', [stage['stage'] for stage in result['stages']])
        published = Path(result['published_manifest_path'])
        pack = self.worker.load(published)
        pins = {pin['path']: pin for pin in pack['files']}
        layer, supplement = pack['layers']['abilities'], pack['layers']['ability_presentation']
        self.assertEqual(json.dumps(layer), json.dumps({'file': 'source-abilities/ability-data.json',
            'sha256': self.worker.sha(published.parent/'source-abilities/ability-data.json'),
            'counts': {'objects': 2, 'equipment': 0, 'realms': 0, 'kinds': {'projectile': 1, 'world_object': 1}}}))
        self.assertEqual(json.dumps(supplement), json.dumps({
            'file': 'source-abilities/ability_presentation/ability-presentation.json',
            'sha256': self.worker.sha(published.parent/'source-abilities/ability_presentation/ability-presentation.json'),
            'counts': {'actors': 0, 'owners': 1}}))
        self.assertEqual({name for name in pins if name.startswith('source-abilities/')},
            {'source-abilities/'+name for name in {'ability-data.json'} | self.ABILITY_SUPPLEMENT})
        self.assertEqual((pins[layer['file']]['sha256'], pins[supplement['file']]['sha256']), (layer['sha256'], supplement['sha256']))
        for name in ('abilities', 'ability_presentation'):
            self.assertNotIn(name, pack['absent_layers'])
            self.assertNotIn(name, result['unavailable_layers'])
            self.assertIn(name, pack['preparation']['coverage'])
        data = self.worker.load(published.parent/layer['file'])
        self.assertEqual([(row['actor_guid'], row['kind'], row['start_ms'], row['end_ms_exclusive']) for row in data['objects']],
            [(5000, 'projectile', 120, 180), (5001, 'world_object', 130, data['duration_ms'] + 1)])
        self.assertEqual(data['source_match_data_sha256'], pins['source-match/match-data.json']['sha256'])
        checkpoint = {pin['path']: pin for pin in self.worker.load(result['prepared_manifest_path'])['files']}
        self.assertEqual({name for name in checkpoint if name.startswith('ability-layer/')},
            self.ABILITY_CHECKPOINT | {'ability-layer/'+name for name in self.ABILITY_SUPPLEMENT})
        self.assertEqual(checkpoint['ability-layer/ability-data.json']['sha256'], layer['sha256'])
        restart = self.prepare('-ability-restart')
        self.assertTrue(restart['cache_reused'], restart)
        self.assertEqual((restart['stages'], restart['published_manifest_sha256']), ([], result['published_manifest_sha256']))
        self.assertNotIn('abilities', restart['unavailable_layers'])

    def test_missing_ability_evidence_keeps_layer_absent_with_its_reason(self):
        result = self.prepare()
        self.assertEqual(result['status'], 'ready', result)
        pack = self.worker.load(result['published_manifest_path'])
        for name in ('abilities', 'ability_presentation'):
            self.assertNotIn(name, pack['layers'])
            self.assertEqual(pack['absent_layers'][name], result['unavailable_layers'][name])
        self.assertIn('No recorded ability', pack['absent_layers']['abilities'])
        self.assertFalse((Path(result['published_manifest_path']).parent/'source-abilities').exists())
        prepared = Path(result['prepared_manifest_path'])
        self.assertEqual({pin['path'] for pin in self.worker.load(prepared)['files'] if pin['path'].startswith('ability-layer/')},
            {'ability-layer/manifest.json'})
        receipt = self.worker.load(prepared.parent/'ability-layer/manifest.json')
        self.assertEqual((receipt['status'], receipt['reason']), ('withheld', pack['absent_layers']['abilities']))
        restart = self.prepare('-absent-ability-restart')
        self.assertTrue(restart['cache_reused'], restart)
        self.assertEqual(restart['unavailable_layers'], result['unavailable_layers'])

    def test_withheld_ability_presentation_stages_the_layer_alone(self):
        self.record_abilities(presentation=False)
        result = self.prepare()
        self.assertEqual(result['status'], 'ready', result)
        pack = self.worker.load(result['published_manifest_path'])
        self.assertEqual(pack['layers']['abilities']['counts']['objects'], 1)
        self.assertNotIn('ability_presentation', pack['layers'])
        self.assertNotIn('abilities', pack['absent_layers'])
        self.assertIn('Presentation supplement withheld', pack['absent_layers']['ability_presentation'])
        self.assertEqual({pin['path'] for pin in pack['files'] if pin['path'].startswith('source-abilities/')},
            {'source-abilities/ability-data.json'})
        prepared = Path(result['prepared_manifest_path'])
        self.assertEqual({pin['path'] for pin in self.worker.load(prepared)['files'] if pin['path'].startswith('ability-layer/')},
            self.ABILITY_CHECKPOINT)
        self.assertTrue(self.prepare('-layer-only-restart')['cache_reused'])

    def test_ability_checkpoint_restarts_without_decoding_and_survives_map_rebind(self):
        self.record_abilities()
        inventory = self.request['inventory']
        self.request['inventory'] = inventory | {'maps': []}
        blocked = self.prepare()
        self.assertEqual(blocked['status'], 'needs_map_assets', blocked)
        self.assertNotIn('abilities', blocked['unavailable_layers'])
        self.request['inventory'] = inventory
        ready = self.prepare('-ability-map-arrived')
        self.assertEqual(ready['status'], 'ready', ready)
        self.assertTrue(ready['prepared_match_reused'])
        self.assertEqual([stage['stage'] for stage in ready['stages']], ['stage_pack'])
        published = Path(ready['published_manifest_path'])
        layers = {name: self.worker.load(published)['layers'][name] for name in ('abilities', 'ability_presentation')}
        self.request['inventory']['maps'] = [self.native_alternate()]
        rebound = self.prepare('-ability-rebind')
        self.assertTrue(rebound['cache_reused'] and rebound['prepared_match_reused'], rebound)
        self.assertEqual({name: self.worker.load(published)['layers'][name] for name in layers}, layers)
        prepared = Path(ready['prepared_manifest_path']).parent
        witness = prepared/'ability-layer/ability_presentation/witnesses/ability-port-audit.json'
        witness.write_bytes(witness.read_bytes()+b' ')
        with self.assertRaisesRegex(ValueError, 'prepared match pin mismatch'):
            self.worker.verify_prepared(prepared, self.request, self.fixture_tools()['prepared_recipe'])

    def test_ability_checkpoint_repin_cannot_claim_an_unvalidated_layer(self):
        self.record_abilities()
        self.request['inventory']['maps'] = []
        result = self.prepare()
        self.assertEqual(result['status'], 'needs_map_assets', result)
        prepared = Path(result['prepared_manifest_path']).parent
        recipe = self.fixture_tools()['prepared_recipe']
        def repin(*names):
            checkpoint = self.worker.load(prepared/'prepared-match.json')
            for pin in checkpoint['files']:
                if pin['path'] in names:
                    pin.update(sha256=self.worker.sha(prepared/pin['path']), bytes=(prepared/pin['path']).stat().st_size)
            (prepared/'prepared-match.json').write_text(json.dumps(checkpoint))
        receipt_path, layer_path = prepared/'ability-layer/manifest.json', prepared/'ability-layer/ability-data.json'
        original_receipt, original_layer = receipt_path.read_bytes(), layer_path.read_bytes()
        receipt = json.loads(original_receipt)
        receipt['counts']['objects'] = 3
        receipt_path.write_text(json.dumps(receipt))
        repin('ability-layer/manifest.json')
        with self.assertRaisesRegex(ValueError, 'ability layer checkpoint counts mismatch'):
            self.worker.verify_prepared(prepared, self.request, recipe)
        layer = json.loads(original_layer)
        layer['objects'][0]['end_ms_exclusive'] = 100
        layer_path.write_text(json.dumps(layer))
        receipt = json.loads(original_receipt)
        receipt['output'].update(sha256=self.worker.sha(layer_path), bytes=layer_path.stat().st_size)
        receipt_path.write_text(json.dumps(receipt))
        repin('ability-layer/manifest.json', 'ability-layer/ability-data.json')
        with self.assertRaisesRegex(ValueError, 'invalid actor order or lifetime'):
            self.worker.verify_prepared(prepared, self.request, recipe)
        layer_path.write_bytes(original_layer)
        receipt = json.loads(original_receipt) | {'status': 'withheld', 'reason': 'edited'}
        receipt_path.write_text(json.dumps(receipt))
        repin('ability-layer/manifest.json', 'ability-layer/ability-data.json')
        with self.assertRaisesRegex(ValueError, 'withheld ability layer checkpoint declares a product'):
            self.worker.verify_prepared(prepared, self.request, recipe)
        receipt_path.write_bytes(original_receipt)
        repin('ability-layer/manifest.json')
        self.worker.verify_prepared(prepared, self.request, recipe)

    def test_cached_ability_layer_checks_shape_even_when_data_is_repinned(self):
        self.record_abilities()
        result = self.prepare()
        self.assertEqual(result['status'], 'ready', result)
        path = Path(result['published_manifest_path'])
        original = path.read_bytes()
        def edited(name, mutate):
            pack = json.loads(original)
            descriptor = pack['layers'][name]
            data_path = path.parent/descriptor['file']
            saved = data_path.read_bytes()
            self.addCleanup(data_path.write_bytes, saved)
            data = json.loads(saved)
            mutate(data)
            data_path.write_text(json.dumps(data))
            descriptor['sha256'] = self.worker.sha(data_path)
            next(pin for pin in pack['files'] if pin['path'] == descriptor['file']).update(
                sha256=descriptor['sha256'], bytes=data_path.stat().st_size)
            path.write_text(json.dumps(pack))
            return saved, data_path
        saved, data_path = edited('abilities', lambda data: data['objects'][0].update(kind='world_object'))
        with self.assertRaisesRegex(ValueError, 'invalid actor identity, class or kind'):
            self.worker.verify_pack(path, self.request)
        # The same pack is still good evidence of the earlier map and agent choice for newer tools.
        newer = self.request | {'tool_version': 'fixture-newer-rules'}
        self.assertEqual(self.worker.prior_version_pack(path, newer)[0]['preparation'], json.loads(original)['preparation'])
        data_path.write_bytes(saved)
        self.assertEqual(self.worker.prior_version_pack(path, newer), (None, None))
        saved, data_path = edited('ability_presentation', lambda data: data['owners'][0].update(context_character_guid=1001))
        with self.assertRaisesRegex(ValueError, 'lacks recorded character or possession proof'):
            self.worker.verify_pack(path, self.request)
        data_path.write_bytes(saved)
        pack = json.loads(original)
        pack['layers']['abilities']['counts']['objects'] = 3
        path.write_text(json.dumps(pack))
        with self.assertRaisesRegex(ValueError, 'cached ability layer counts mismatch'):
            self.worker.verify_pack(path, self.request)
        pack = json.loads(original)
        pack['absent_layers']['abilities'] = 'also declared absent'
        path.write_text(json.dumps(pack))
        with self.assertRaisesRegex(ValueError, 'also declared absent'):
            self.worker.verify_pack(path, self.request)
        pack = json.loads(original)
        del pack['layers']['abilities']
        path.write_text(json.dumps(pack))
        with self.assertRaisesRegex(ValueError, 'lacks its layer'):
            self.worker.verify_pack(path, self.request)
        path.write_bytes(original)
        self.worker.verify_pack(path, self.request)

    def test_ability_layer_producer_changes_invalidate_recipe(self):
        tools = self.fixture_tools()
        self.assertIn('build_stream_abilities_layer.py', {pin['path'] for pin in tools['prepared_recipe']['files']})
        original = self.worker.recipe_digest(tools['prepared_recipe'])
        for pin in tools['files']:
            if pin['path'] == 'build_stream_abilities_layer.py':
                pin['sha256'] = 'a'*64
        self.assertNotEqual(original, self.worker.recipe_digest(self.worker.prepared_recipe(tools)))
        tools['files'] = [pin for pin in tools['files'] if pin['path'] != 'build_stream_abilities_layer.py']
        with self.assertRaisesRegex(ValueError, 'prepared recipe lacks required scripts'):
            self.worker.prepared_recipe(tools)

    def test_pack_prepared_before_the_ability_layer_stays_valid_and_is_reprepared_by_the_new_tools(self):
        self.record_abilities()
        self.request['tool_version'] = 'fixture-before-ability-layer'
        first = self.prepare()
        self.assertEqual(first['status'], 'ready', first)
        path = Path(first['published_manifest_path'])
        # Rewrite the publication into what the earlier format produced: older format ABI, no ability products, abilities declared absent.
        old = self.worker.load(path)
        old['format_version'] = 'mvm-replay-pack-format-0'
        for name in ('abilities', 'ability_presentation'):
            del old['layers'][name], old['preparation']['coverage'][name]
        old['absent_layers']['abilities'] = 'No generic native ability reduction is installed; match ultimate markers are retained.'
        old['files'] = [pin for pin in old['files'] if not pin['path'].startswith('source-abilities/')]
        shutil.rmtree(path.parent/'source-abilities')
        path.write_text(json.dumps(old))
        self.assertNotIn('abilities', self.worker.verify_pack(path, self.request)['layers'])
        unchanged = self.prepare('-same-old-tools', format_version='mvm-replay-pack-format-0')
        self.assertEqual((unchanged['status'], unchanged['cache_reused'], unchanged['stages']), ('ready', True, []), unchanged)
        self.assertIn('abilities', unchanged['unavailable_layers'])
        # New tools mean a new version, format ABI and producer recipe, so the old checkpoint key no longer matches.
        prepared = Path(first['prepared_manifest_path']).parent
        stale = prepared.with_name('prep-v2-'+'0'*64)
        prepared.rename(stale)
        self.request['tool_version'] = 'fixture-with-ability-layer'
        upgraded = self.prepare('-new-tools')
        self.assertEqual(upgraded['status'], 'ready', upgraded)
        self.assertFalse(upgraded['cache_reused'] or upgraded['prepared_match_reused'], upgraded)
        stages = [stage['stage'] for stage in upgraded['stages']]
        self.assertTrue({'decode', 'build_ability_layer', 'stage_pack'} <= set(stages), stages)
        published = self.worker.load(path)
        self.assertEqual(published['tool_version'], 'fixture-with-ability-layer')
        self.assertEqual(published['format_version'], self.worker.PACK_FORMAT_VERSION)
        self.assertEqual(published['layers']['abilities']['counts']['objects'], 2)
        self.assertNotIn('abilities', published['absent_layers'])
        self.assertEqual(len(list((Path(self.request['publish_root']).parent/'history').rglob('replay-manifest.json'))), 1)
        self.assertFalse(stale.exists())

    def test_movement_layer_is_generated_pinned_staged_and_cache_reused(self):
        path=self.fixture.export/'events.ndjson'
        rows=[json.loads(line) for line in path.read_text().splitlines()]
        for i in range(10):
            rows.append(dict(type='export_group_received',is_actor=True,actor_net_guid=1000+i,
                time_ms=150,packet_id=900+i,export_group_path='/Game/Characters/Test/Test_PC.Test_PC_C',
                payload={'ReplicatedMovementMode':1 if i%2 else 3}))
        path.write_text(''.join(json.dumps(row)+'\n' for row in rows))
        manifest=self.worker.load(self.fixture.export/'manifest.json')
        manifest['counts']['events']=len(rows)
        (self.fixture.export/'manifest.json').write_text(json.dumps(manifest))
        result=self.prepare()
        self.assertEqual(result['status'],'ready',result)
        pack=self.worker.load(result['published_manifest_path'])
        self.assertEqual(pack['layers']['movement_state']['counts'],{'rows':10})
        self.assertNotIn('movement_state',result['unavailable_layers'])
        restart=self.prepare('-movement-restart')
        self.assertTrue(restart['cache_reused'],restart)
        self.assertEqual(restart['stages'],[])

    def test_missing_movement_evidence_keeps_layer_unavailable(self):
        result=self.prepare()
        self.assertEqual(result['status'],'ready',result)
        pack=self.worker.load(result['published_manifest_path'])
        self.assertNotIn('movement_state',pack['layers'])
        self.assertIn('No decoded',result['unavailable_layers']['movement_state'])

    def test_actual_builders_publish_with_disjoint_installation_and_workspace(self):
        installation = self.root / 'installed-app'
        workspace = self.root / 'writable-workspace'
        installation.mkdir()
        workspace.mkdir()
        bundle = installation / 'replay-tools'
        shutil.copytree(self.bundle, bundle)
        self.bundle = bundle
        self.tools = bundle / 'preparation-tools.json'
        before = {p.relative_to(installation).as_posix(): self.worker.sha(p)
                  for p in installation.rglob('*') if p.is_file()}
        self.root = workspace
        self.request.update(app_root=str(installation), workspace_root=str(workspace),
                            publish_root=str(workspace / 'cache' / 'packs'))
        result = self.prepare()
        self.assertEqual(result['status'], 'ready', result)
        self.assertTrue(Path(result['published_manifest_path']).is_relative_to(workspace))
        self.assertIn('build_weapon_state', [stage['stage'] for stage in result['stages']])
        repeated = self.prepare('-restart')
        self.assertEqual(repeated['status'], 'ready', repeated)
        self.assertTrue(repeated['cache_reused'])
        self.assertEqual(repeated['stages'], [])
        self.assertEqual(before, {p.relative_to(installation).as_posix(): self.worker.sha(p)
                                 for p in installation.rglob('*') if p.is_file()})

    def test_actual_generic_builders_publish_once_and_restart_reuses_cache(self):
        self.mode = 'recorded_effects'
        result = self.prepare()
        self.assertEqual(result['status'], 'ready', result)
        self.assertEqual([s['stage'] for s in result['stages']], ['metadata','decode','envelope','build_match','validate_match',
            'build_weapon_state','build_recorded_effects','build_movement_state','build_typed_abilities','build_ability_layer','build_layers','stage_pack'])
        self.assertEqual(result['counts']['track_samples'], 20)
        manifest = self.worker.load(result['published_manifest_path'])
        self.assertEqual(manifest['map']['codename'], 'FixtureMap')
        self.assertTrue(manifest['conventions']['eye_offset_cm'] > 0)
        self.assertIsNone(manifest['recording_player']['character_guid'])
        self.assertEqual(manifest['counts']['weapon_windows'], 0)
        layer = manifest['layers']['recorded_effects']
        self.assertEqual(layer['counts'], {'effects':1, 'resources':0})
        effects = self.worker.load(Path(result['published_manifest_path']).parent/layer['file'])
        self.assertEqual([(e['time_ms'], e['stop_ms'], e['path']) for e in effects['effects']],
            [(100, 200, '/Game/Fixture/FXC_Owner')])
        self.assertNotIn('recorded_effects', manifest['absent_layers'])
        prepared = Path(result['prepared_manifest_path'])
        self.assertEqual({p['path'] for p in self.worker.load(prepared)['files'] if p['path'].startswith('recorded-effects/')},
            {'recorded-effects/manifest.json','recorded-effects/recorded-effects.json'})
        repeated = self.prepare('-restart')
        self.assertEqual(repeated['status'], 'ready', repeated)
        self.assertTrue(repeated['cache_reused'])
        self.assertEqual(repeated['stages'], [])
        self.assertEqual(repeated['published_manifest_sha256'], result['published_manifest_sha256'])

    def test_optional_recorded_effects_checkpoint_restarts_without_decoding(self):
        inventory = self.request['inventory']
        self.request['inventory'] = inventory | {'maps': []}
        withheld = self.prepare()
        self.assertEqual(withheld['status'], 'needs_map_assets', withheld)
        prepared = Path(withheld['prepared_manifest_path']).parent
        self.assertEqual(self.worker.load(prepared/'recorded-effects/manifest.json')['status'], 'withheld')
        self.assertFalse((prepared/'recorded-effects/recorded-effects.json').exists())
        self.request['inventory'] = inventory
        ready = self.prepare('-restart-with-map')
        self.assertEqual(ready['status'], 'ready', ready)
        self.assertTrue(ready['prepared_match_reused'])
        self.assertEqual([stage['stage'] for stage in ready['stages']], ['stage_pack'])
        self.assertNotIn('recorded_effects', self.worker.load(ready['published_manifest_path'])['layers'])
        self.assertIn('recorded_effects', ready['unavailable_layers'])

    def test_recorded_effects_v2_survives_checkpoint_and_published_restart(self):
        replacement = match_fixture.PhaseControllerTests()
        replacement.setUp()
        self.addCleanup(replacement.doCleanups)
        replacement.build(lifecycle_case='replacement', schema=9)
        source_manifest = replacement.export/'manifest.json'
        source_manifest.write_text(json.dumps(self.worker.load(source_manifest) | {'replay_build': self.build}))
        self.fixture = replacement
        self.mode = 'recorded_effects_v2'
        self.request.update(source_file=str(replacement.vrf), source_sha256=self.worker.sha(replacement.vrf),
                            source_bytes=replacement.vrf.stat().st_size)
        inventory = self.request['inventory']
        self.request['inventory'] = inventory | {'maps': []}
        cold = self.prepare()
        self.assertEqual(cold['status'], 'needs_map_assets', cold)
        checkpoint = Path(cold['prepared_manifest_path']).parent
        layer_path = checkpoint/'recorded-effects/recorded-effects.json'
        layer = self.worker.load(layer_path)
        self.assertEqual(layer['schema'], 'mvm-recorded-ability-effects-2')
        self.assertEqual(layer['source_match_sha256'], self.worker.sha(checkpoint/'match/match-data.json'))
        self.assertEqual([(e['character_guid'], e['native_character_guid'], e['stop_ms']) for e in layer['effects']],
                         [(1000,1000,None), (1000,1010,340)])
        self.request['inventory'] = inventory
        ready = self.prepare('-restart-v2')
        self.assertEqual(ready['status'], 'ready', ready)
        self.assertTrue(ready['prepared_match_reused'])
        self.assertEqual([stage['stage'] for stage in ready['stages']], ['stage_pack'])
        published = Path(ready['published_manifest_path'])
        descriptor = self.worker.load(published)['layers']['recorded_effects']
        self.assertEqual(descriptor['sha256'], self.worker.sha(layer_path))
        self.assertEqual(self.worker.load(published.parent/descriptor['file']), layer)
        cached = self.prepare('-cached-v2')
        self.assertTrue(cached['cache_reused'], cached)
        self.assertEqual(cached['stages'], [])

    def test_recorded_effects_map_rebind_preserves_exact_pins_and_requires_checkpoint(self):
        self.mode = 'recorded_effects'
        result = self.prepare()
        self.assertEqual(result['status'], 'ready', result)
        published = Path(result['published_manifest_path'])
        initial = self.worker.load(published)
        layer = initial['layers']['recorded_effects']
        self.request['inventory']['maps'] = [self.native_alternate()]
        rebound = self.prepare('-rebind-fxc')
        self.assertTrue(rebound['cache_reused'], rebound)
        self.assertTrue(rebound['prepared_match_reused'])
        self.assertEqual(self.worker.load(published)['layers']['recorded_effects'], layer)
        self.assertEqual(self.worker.sha(published.parent/layer['file']), layer['sha256'])
        prepared = Path(result['prepared_manifest_path']).parent
        receipt_path = prepared/'recorded-effects/manifest.json'
        receipt = self.worker.load(receipt_path)
        receipt['output']['sha256'] = 'f'*64
        receipt_path.write_text(json.dumps(receipt))
        checkpoint = self.worker.load(prepared/'prepared-match.json')
        fxc_receipt = next(p for p in checkpoint['files'] if p['path']=='recorded-effects/manifest.json')
        fxc_receipt.update(sha256=self.worker.sha(receipt_path), bytes=receipt_path.stat().st_size)
        (prepared/'prepared-match.json').write_text(json.dumps(checkpoint))
        with self.assertRaisesRegex(ValueError, 'receipt output pin mismatch'):
            self.worker.verify_prepared(prepared, self.request, self.fixture_tools()['prepared_recipe'])
        alternate = self.native_alternate('other-alternate')
        alternate_path = Path(alternate['manifest_path'])
        alternate_manifest = self.worker.load(alternate_path)
        alternate_manifest['name'] = 'Other Native Alternate'
        alternate_path.write_text(json.dumps(alternate_manifest))
        alternate['manifest_sha256'] = self.worker.sha(alternate_path)
        self.request['inventory']['maps'] = [alternate]
        refused = self.prepare('-rebind-corrupt-fxc')
        self.assertEqual(refused['status'], 'needs_map_assets', refused)
        self.assertEqual(self.worker.load(published)['layers']['recorded_effects'], layer)

    def test_cached_recorded_effects_checks_shape_even_when_data_is_repinned(self):
        self.mode = 'recorded_effects'
        result = self.prepare()
        self.assertEqual(result['status'], 'ready', result)
        path = Path(result['published_manifest_path'])
        pack = self.worker.load(path)
        descriptor = pack['layers']['recorded_effects']
        data_path = path.parent/descriptor['file']
        data = self.worker.load(data_path)
        data['effects'][0]['stop_ms'] = 99
        data_path.write_text(json.dumps(data))
        descriptor['sha256'] = self.worker.sha(data_path)
        pin = next(p for p in pack['files'] if p['path']==descriptor['file'])
        pin.update(sha256=descriptor['sha256'], bytes=data_path.stat().st_size)
        path.write_text(json.dumps(pack))
        with self.assertRaisesRegex(ValueError, 'invalid effect identity, order or lifetime'):
            self.worker.verify_pack(path, self.request)

    def test_cached_pack_requires_original_map_manifest_when_alternate_has_no_native_evidence(self):
        result = self.prepare()
        self.assertEqual(result['status'], 'ready', result)
        entry = self.request['inventory']['maps'][0]
        original = Path(entry['manifest_path'])
        alternate = original.with_name('alternate-map.json')
        alternate.write_text(json.dumps(self.worker.load(original) | {'name': 'Updated Fixture'}))
        self.request['inventory']['maps'] = [
            entry | {'manifest_path': str(alternate), 'manifest_sha256': self.worker.sha(alternate)}]

        repeated = self.prepare('-alternate-map')
        self.assertEqual(repeated['status'], 'needs_map_assets', repeated)
        self.assertTrue(repeated['match_prepared'])
        self.assertEqual(repeated['stages'], [])
        self.assertNotIn('published_manifest_path', repeated)
        self.assertEqual(self.worker.sha(result['published_manifest_path']), result['published_manifest_sha256'])
        self.assertTrue(Path(result['prepared_manifest_path']).is_file())

    def test_cached_pack_rebinds_to_verified_native_alternate_and_reuses_it(self):
        first = self.prepare()
        path = Path(first['published_manifest_path'])
        original = self.worker.load(path)
        original_entry = self.request['inventory']['maps'][0]
        alternate = self.native_alternate()
        self.request['inventory']['maps'] = [alternate, original_entry]
        still_pinned = self.prepare('-exact-still-present')
        self.assertEqual((still_pinned['status'], still_pinned['published_manifest_sha256']),
            ('ready', first['published_manifest_sha256']))
        stale = self.native_alternate('stale-first')
        Path(stale['manifest_path']).with_name('evidence.json').write_text('tampered')
        replay = path.with_name('replay.vrf')
        original_stat = replay.stat()
        self.request['source_file'] = str(replay)
        Path(original_entry['manifest_path']).unlink()
        self.request['inventory']['maps'] = [stale, alternate]

        rebound = self.prepare('-rebind')
        self.assertEqual(rebound['status'], 'ready', rebound)
        self.assertTrue(rebound['cache_reused'] and rebound['prepared_match_reused'])
        self.assertEqual(rebound['stages'], [])
        self.assertEqual(rebound['published_manifest_path'], first['published_manifest_path'])
        self.assertNotEqual(rebound['published_manifest_sha256'], first['published_manifest_sha256'])
        published = self.worker.verify_pack(path, self.request)
        self.assertEqual(published['preparation']['map_inventory']['manifest_sha256'], alternate['manifest_sha256'])
        self.assertEqual(published['preparation']['prepared_manifest_sha256'], original['preparation']['prepared_manifest_sha256'])
        self.assertEqual(published['files'], original['files'])
        self.assertEqual(published['map']['name'], 'Native Alternate')
        self.assertEqual(replay.stat().st_mtime_ns, original_stat.st_mtime_ns)
        self.assertEqual(replay.stat().st_ctime_ns, original_stat.st_ctime_ns)
        again = self.prepare('-rebound-repeat')
        self.assertEqual((again['status'], again['stages'], again['published_manifest_sha256']),
            ('ready', [], rebound['published_manifest_sha256']))

    def test_cached_pack_records_the_verified_location_of_an_identical_map(self):
        self.request['inventory']['agent_selection'] = 'desktop-order-1'
        entry = self.request['inventory']['maps'][0]
        manifest = Path(entry['manifest_path'])
        scene = manifest.with_name('map-scene.bin')
        scene.write_bytes(b'pinned map payload')
        manifest.write_text(json.dumps(self.worker.load(manifest) | {
            'scene': {'file': scene.name, 'sha256': self.worker.sha(scene)}}))
        entry['manifest_sha256'] = self.worker.sha(manifest)
        first = self.prepare()
        self.assertEqual(first['status'], 'ready', first)
        path = Path(first['published_manifest_path'])
        original = self.worker.load(path)

        restored = self.root / 'restored-map'
        restored.mkdir()
        shutil.copyfile(scene, restored / scene.name)
        duplicate = restored / manifest.name
        shutil.copyfile(manifest, duplicate)
        scene.write_bytes(b'corrupt original map payload')
        self.request['inventory']['maps'].append(entry | {'manifest_path': str(duplicate)})

        result = self.prepare('-relocated-map')
        self.assertEqual((result['status'], result['cache_reused'], result['stages']), ('ready', True, []), result)
        published = self.worker.verify_pack(path, self.request)
        self.assertEqual(published['preparation']['map_inventory']['manifest_path'], str(duplicate))
        self.assertEqual(published['preparation']['map_inventory']['manifest_sha256'], entry['manifest_sha256'])
        self.assertEqual(published['files'], original['files'])
        shutil.copyfile(restored / scene.name, scene)
        repeated = self.prepare('-original-copy-repaired')
        self.assertEqual((repeated['status'], repeated['stages'], repeated['published_manifest_sha256']),
                         ('ready', [], result['published_manifest_sha256']))

    def test_cached_pack_does_not_rebind_to_wrong_build_or_mutated_proof(self):
        first = self.prepare()
        wrong = self.native_alternate('wrong-build', build='++Ares-Core+release-13.08')
        stale = self.native_alternate('stale-proof')
        Path(stale['manifest_path']).with_name('evidence.json').write_text('tampered')
        self.request['inventory']['maps'] = [wrong, stale]
        result = self.prepare('-unusable-alternates')
        self.assertEqual(result['status'], 'needs_map_assets', result)
        self.assertEqual(result['stages'], [])
        self.assertEqual(self.worker.sha(first['published_manifest_path']), first['published_manifest_sha256'])

    def test_rebind_rechecks_alternate_evidence_before_replacing_the_receipt(self):
        first = self.prepare()
        alternate = self.native_alternate()
        self.request['inventory']['maps'] = [alternate]
        real_select = self.worker.select_map
        changed = False

        def select(*args, **kwargs):
            nonlocal changed
            selected = real_select(*args, **kwargs)
            if selected is not None and selected['manifest_sha256'] == alternate['manifest_sha256'] and not changed:
                Path(alternate['manifest_path']).with_name('evidence.json').write_text('tampered after selection')
                changed = True
            return selected

        with patch.object(self.worker, 'select_map', side_effect=select):
            result = self.prepare('-stale-during-rebind')
        self.assertTrue(changed)
        self.assertEqual(result['status'], 'needs_map_assets', result)
        self.assertEqual(self.worker.sha(first['published_manifest_path']), first['published_manifest_sha256'])

    def test_rebind_replace_failure_leaves_original_publication_intact(self):
        first = self.prepare()
        target = Path(first['published_manifest_path'])
        self.request['inventory']['maps'] = [self.native_alternate()]
        real_replace = self.worker.os.replace

        def replace(source, destination):
            if Path(destination) == target:
                raise PermissionError('fixture blocked atomic rebind')
            return real_replace(source, destination)

        with patch.object(self.worker.os, 'replace', side_effect=replace):
            failed = self.prepare('-blocked-rebind')
        self.assertEqual(failed['status'], 'failed', failed)
        self.assertIn('blocked atomic rebind', failed['error_detail'])
        self.assertEqual(self.worker.sha(target), first['published_manifest_sha256'])
        self.assertEqual({p.name for p in target.parent.iterdir()}, {'replay-manifest.json','replay.vrf','source-match','source-weapon-state'})
        retry = self.prepare('-retried-rebind')
        self.assertEqual(retry['status'], 'ready', retry)
        self.assertEqual(retry['stages'], [])

    def test_cached_pack_rebind_requires_the_verified_prepared_match(self):
        first = self.prepare()
        receipt = Path(first['prepared_manifest_path'])
        receipt.write_text(json.dumps(self.worker.load(receipt) | {'agent_codes': ['unverified']}))
        exact = self.prepare('-old-exact-map')
        self.assertEqual(exact['status'], 'ready', exact)
        self.request['inventory']['maps'] = [self.native_alternate()]
        blocked = self.prepare('-old-cache-rebind')
        self.assertEqual(blocked['status'], 'needs_map_assets', blocked)
        self.assertEqual(blocked['stages'], [])
        self.assertEqual(self.worker.sha(first['published_manifest_path']), first['published_manifest_sha256'])

    def test_cached_pack_reports_missing_map_assets_when_exact_manifest_is_changed_or_missing(self):
        result = self.prepare()
        self.assertEqual(result['status'], 'ready', result)
        manifest = Path(self.request['inventory']['maps'][0]['manifest_path'])
        manifest.write_text(json.dumps(self.worker.load(manifest) | {'name': 'Changed Fixture'}))
        changed = self.prepare('-changed-map')
        self.assertEqual(changed['status'], 'needs_map_assets', changed)
        self.assertTrue(changed['match_prepared'])
        self.assertEqual(changed['stages'], [])

        manifest.unlink()
        missing = self.prepare('-removed-map')
        self.assertEqual(missing['status'], 'needs_map_assets', missing)
        self.assertTrue(missing['match_prepared'])
        self.assertEqual(missing['stages'], [])

    def test_cached_pack_can_use_relocated_exact_manifest_after_filtering_candidates(self):
        entry = self.request['inventory']['maps'][0]
        entry['build'] = entry.pop('replay_builds')[0]
        result = self.prepare()
        self.assertEqual(result['status'], 'ready', result)
        original = Path(entry['manifest_path'])
        relocated = original.rename(original.with_name('relocated-map.json'))
        self.request['inventory']['maps'] = [
            entry | {'manifest_sha256': '0'*64},
            entry | {'native_package': '/Game/Maps/Wrong/Wrong'},
            entry | {'build': 'fixture.2'},
            entry | {'manifest_path': str(relocated)}]

        repeated = self.prepare('-relocated-map')
        self.assertEqual(repeated['status'], 'ready', repeated)
        self.assertTrue(repeated['cache_reused'])
        self.assertEqual(repeated['stages'], [])
        published = self.worker.verify_pack(repeated['published_manifest_path'], self.request)
        self.assertEqual(published['preparation']['map_inventory']['manifest_path'], str(relocated))
        self.assertEqual(published['preparation']['map_inventory']['manifest_sha256'], entry['manifest_sha256'])

    def test_cached_pack_requires_a_valid_map_inventory_receipt(self):
        result = self.prepare()
        self.assertEqual(result['status'], 'ready', result)
        path = Path(result['published_manifest_path'])
        manifest = self.worker.load(path)
        preparation = manifest['preparation']
        map_inventory = preparation['map_inventory']
        invalid = {
            'schema': preparation | {'schema': 'unknown-receipt'},
            'codename': preparation | {'map_inventory': map_inventory | {'codename': 'Wrong'}},
            'placeholder': preparation | {'map_inventory': map_inventory | {'placeholder': True}},
        }
        for key, receipt in invalid.items():
            with self.subTest(key=key):
                path.write_text(json.dumps(manifest | {'preparation': receipt}))
                repeated = self.prepare('-invalid-receipt-'+key)
                self.assertEqual(repeated['status'], 'needs_map_assets', repeated)
                self.assertTrue(repeated['match_prepared'])
                self.assertEqual(repeated['stages'], [])

    def test_permanent_unsupported_version_never_decodes(self):
        self.mode = 'unsupported'
        result = self.prepare()
        self.assertEqual(result['status'], 'unsupported_version')
        self.assertEqual([s['stage'] for s in result['stages']], ['metadata'])
        self.assertNotIn('published_manifest_path', result)

    def set_build(self, version):
        self.build = '++Ares-Core+release-' + version
        path = self.fixture.export / 'manifest.json'
        path.write_text(json.dumps(self.worker.load(path) | {'replay_build': self.build}))
        self.request['inventory']['maps'][0]['replay_builds'] = [self.build]

    def test_newer_version_without_a_working_transform_is_refused_in_one_sentence(self):
        self.set_build('13.12')
        self.candidates = ['++Ares-Core+release-13.11']
        result = self.prepare()
        self.assertEqual((result['status'], result['error_code']), ('unsupported_version', 'unsupported_replay_version'))
        self.assertEqual(result['message'], 'This replay is from VALORANT 13.12, which is newer than this Valorant Director can read. '
                         'Get a newer Valorant Director, then choose Retry.')
        self.assertEqual([s['stage'] for s in result['stages']], ['metadata', 'decode'])
        self.assertFalse(Path(self.request['publish_root']).exists())

    def test_unknown_version_that_reads_cleanly_is_ready_and_marked_not_tested(self):
        self.set_build('13.07')
        self.candidates = ['++Ares-Core+release-13.06', '++Ares-Core+release-13.08']
        self.readable_as = '++Ares-Core+release-13.08'
        result = self.prepare()
        self.assertEqual(result['status'], 'ready', result)
        self.assertEqual(self.tried, self.candidates)
        self.assertIs(result['version_tested'], False)
        self.assertTrue(result['message'].endswith('Not tested with this game version.'))
        pack = self.worker.load(result['published_manifest_path'])
        self.assertEqual((pack['build'], pack['preparation']['version_tested']), (self.build, False))
        reused = self.prepare('-again')
        self.assertEqual((reused['status'], reused['version_tested'], reused['stages']), ('ready', False, []))
        self.assertIn('Not tested with this game version.', reused['message'])

    def test_unknown_version_whose_match_fails_validation_names_the_version(self):
        self.set_build('13.12')
        self.candidates = [self.build.replace('13.12', '13.11')]
        self.readable_as, self.mode = self.candidates[0], 'validator_failure'
        result = self.prepare()
        self.assertEqual(result['error_code'], 'unsupported_replay_version')
        self.assertIn('VALORANT 13.12', result['message'])
        self.assertFalse(Path(self.request['publish_root']).exists())

    def test_known_but_never_tested_version_is_marked_and_a_tested_one_is_not(self):
        for version, tested in (('13.08', True), ('13.11', True), ('13.10', False)):
            with self.subTest(version=version):
                self.set_build(version)
                self.request['publish_root'] = str(self.root/('cache-'+version)/'packs')
                result = self.prepare('-'+version)
                self.assertEqual((result['status'], result['version_tested']), ('ready', tested), result)
                self.assertEqual(result['message'].endswith('Not tested with this game version.'), not tested)

    def test_a_match_prepared_before_its_version_was_tested_is_no_longer_marked(self):
        self.set_build('13.11')
        real = self.request['inventory']
        for name, inventory in (('map', real), ('flat-map', self.stand_in_inventory(maps=[]))):
            with self.subTest(name=name):
                self.request.update(inventory=inventory, publish_root=str(self.root/('cache-'+name)/'packs'))
                with patch.object(self.worker, 'TESTED_VERSIONS', frozenset()):
                    first = self.prepare('-'+name)
                    self.assertEqual((first['status'], first['version_tested']), ('ready', False), first)
                self.assertIs(self.worker.load(first['published_manifest_path'])['preparation']['version_tested'], False)
                again = self.prepare('-again-'+name)
                self.assertEqual((again['status'], again['version_tested'], again['stages']), ('ready', True, []), again)
                self.assertNotIn('Not tested', again['message'])

    def test_the_app_lists_the_same_tested_versions(self):
        text = (ROOT / 'Projects/DataPacks.cs').read_text(encoding='utf-8')
        listed = re.search(r'TestedVersions=\[([^\]]*)\];', text).group(1)
        self.assertEqual({'++Ares-Core+release-' + version for version in json.loads('[' + listed + ']')},
                         self.worker.TESTED_VERSIONS)

    def test_partial_parser_never_runs_builders_or_publishes(self):
        self.mode = 'partial_parser'
        result = self.prepare()
        self.assertEqual(result['status'], 'failed')
        self.assertFalse(result['parser_completed'])
        self.assertIn('parser did not complete', result['error_detail'])
        self.assertFalse(Path(self.request['publish_root']).exists())

    def test_explicit_layout_failure_is_permanent_unsupported_with_human_reason(self):
        self.mode='unsupported_layout'
        result=self.prepare()
        self.assertEqual(result['status'],'unsupported_version',result)
        self.assertEqual(result['error_code'],'unsupported_replay_layout')
        self.assertTrue(result['parser_completed'])
        self.assertEqual(result['error_detail'],'Unsupported replay layout: fixture unimplemented lifecycle')
        self.assertEqual(result['message'],'Valorant Director cannot read how this match was recorded. Use Copy details to report it.')
        self.assertNotIn('published_manifest_path',result)

    def test_source_mutation_after_decode_never_publishes(self):
        self.mode = 'source_mutation'
        result = self.prepare()
        self.assertEqual(result['status'], 'failed')
        self.assertIn('source changed', result['error_detail'])
        self.assertFalse(Path(self.request['publish_root']).exists())

    def test_failed_real_match_validator_never_stages_pack(self):
        self.mode = 'validator_failure'
        result = self.prepare()
        self.assertEqual(result['status'], 'failed')
        self.assertIn('validator refused', result['error_detail'])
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

    def stand_in_inventory(self, **changes):
        return self.request['inventory'] | dict(agent_selection='desktop-order-1', stand_ins=True) | changes

    def test_stand_ins_open_a_match_without_its_map_and_the_map_takes_over_when_prepared(self):
        inventory = self.stand_in_inventory()
        self.request['inventory'] = inventory | {'maps': []}
        result = self.prepare()
        self.assertEqual(result['status'], 'ready', result)
        pack = self.worker.load(result['published_manifest_path'])
        folder = Path(result['published_manifest_path']).parent
        flat = pack['preparation']['stand_ins']['map']
        self.assertEqual(pack['preparation']['stand_ins'], dict(map=flat, agents=[]))
        self.assertEqual(result['stand_ins'], pack['preparation']['stand_ins'])
        self.assertIsNone(pack['preparation']['map_inventory'])
        self.assertIn('agent_inventory', pack['preparation'])
        scene = self.worker.load(folder/flat['file'])
        self.assertTrue(scene['placeholder'])
        self.assertEqual(scene['scene']['sha256'], self.worker.sha(folder/'flat-map'/scene['scene']['file']))
        self.assertEqual((folder/'flat-map/flat-map.glb').read_bytes()[:4], b'glTF')
        again = self.prepare('-same')
        self.assertTrue(again['cache_reused'], again)
        self.assertEqual((again['stages'], again['published_manifest_sha256'], again['stand_ins']),
                         ([], result['published_manifest_sha256'], result['stand_ins']))
        self.request['inventory'] = inventory
        real = self.prepare('-map')
        self.assertEqual(real['status'], 'ready', real)
        self.assertEqual([stage['stage'] for stage in real['stages']], ['stage_pack'])
        self.assertNotIn('stand_ins', real)
        pack = self.worker.load(real['published_manifest_path'])
        self.assertNotIn('stand_ins', pack['preparation'])
        self.assertEqual(pack['preparation']['map_inventory']['codename'], 'FixtureMap')
        self.assertFalse((folder/'flat-map').exists())
        self.assertTrue(self.prepare('-map-same')['cache_reused'])
        self.request['inventory'] = inventory | {'maps': []}
        gone = self.prepare('-map-removed')
        self.assertEqual((gone['status'], [stage['stage'] for stage in gone['stages']]), ('ready', ['stage_pack', 'flat_map']), gone)
        self.assertIsNotNone(gone['stand_ins']['map'])

    def test_stand_ins_name_missing_agents_and_keep_the_others(self):
        inventory = self.stand_in_inventory()
        arms = Path(inventory['agents'][1]['manifest_path'])
        original = arms.read_text()
        value = json.loads(original)
        value['agents'] = [row for row in value['agents'] if row['code'] not in ('Agent3', 'Agent7')]
        arms.write_text(json.dumps(value))
        inventory['agents'][1] = inventory['agents'][1] | dict(manifest_sha256=self.worker.sha(arms))
        self.request['inventory'] = inventory
        result = self.prepare()
        self.assertEqual((result['status'], result['stand_ins']), ('ready', dict(map=None, agents=['Agent3', 'Agent7'])), result)
        pack = self.worker.load(result['published_manifest_path'])
        self.assertNotIn('agent_inventory', pack['preparation'])
        self.assertEqual(pack['preparation']['map_inventory']['codename'], 'FixtureMap')
        self.assertTrue(self.prepare('-same')['cache_reused'])
        arms.write_text(original)
        inventory['agents'][1] = inventory['agents'][1] | dict(manifest_sha256=self.worker.sha(arms))
        whole = self.prepare('-whole')
        self.assertEqual(whole['status'], 'ready', whole)
        self.assertNotIn('stand_ins', whole)
        self.assertIn('agent_inventory', self.worker.load(whole['published_manifest_path'])['preparation'])

    def test_without_any_prepared_agent_the_match_is_not_read_and_says_what_to_prepare(self):
        inventory = self.stand_in_inventory(maps=[])
        codes = inventory['agents'][0]['codes']
        # As the app sends them: the bodies and the arms are separate entries.
        inventory['agents'] = [inventory['agents'][0] | dict(body_codes=codes, pov_codes=[]), inventory['agents'][1] | dict(body_codes=[], pov_codes=codes)]
        for left in ([], inventory['agents'][:1], inventory['agents'][1:2]):
            with self.subTest(agents=len(left)):
                self.request['inventory'] = inventory | {'agents': left}
                result = self.prepare('-none-' + str(len(left)) + str(inventory['agents'].index(left[0]) if left else ''))
                self.assertEqual((result['status'], result['missing_agents'], result['match_prepared']), ('needs_agent_assets', [], False), result)
                self.assertEqual(result['message'], self.worker.NO_CHARACTERS)
                self.assertNotIn(':', result['message'])
                self.assertEqual([stage['stage'] for stage in result['stages']], ['metadata'])
                self.assertFalse(Path(self.request['publish_root']).exists())
        self.request['inventory'] = inventory
        ready = self.prepare('-prepared')
        self.assertEqual((ready['status'], ready['stand_ins']['agents']), ('ready', []), ready)
        self.assertIn('decode', [stage['stage'] for stage in ready['stages']])
        # A match that was read already names its agents: nothing has to be read for that.
        shutil.rmtree(self.request['publish_root'])
        self.request['inventory'] = inventory | {'agents': []}
        named = self.prepare('-read')
        self.assertEqual((named['status'], len(named['missing_agents']), named['match_prepared']), ('needs_agent_assets', 10, True), named)
        self.assertFalse(self.worker.characters_available({'agents': [{'body_codes': 'Iso'}, {}, None]}))

    def test_stand_ins_replace_a_damaged_map_or_added_agent_but_not_a_damaged_app(self):
        inventory = self.stand_in_inventory()
        broken = self.root/'broken'
        broken.mkdir()
        (broken/'asset.bin').write_bytes(b'damaged')
        pin = dict(file='asset.bin', sha256='0'*64)
        (broken/'map.json').write_text(json.dumps(dict(schema='mvm-map-pack-1', codename='FixtureMap', name='Fixture', scene=pin)))
        added = dict(schema='mvm-agent-pack-1', replay_builds=[self.build], players=[dict(code='Agent2', rig=pin, appearance=pin, skeleton=pin)], pov=[])
        (broken/'agents.json').write_text(json.dumps(added))
        (broken/'unreadable.json').write_text('[]')
        def entry(name):
            return dict(manifest_path=str(broken/name), manifest_sha256=self.worker.sha(broken/name))
        bundled = inventory['agents']
        self.request['inventory'] = inventory | dict(maps=[inventory['maps'][0] | entry('map.json')],
                                                     agents=[entry('unreadable.json'), entry('agents.json'), *bundled])
        result = self.prepare()
        self.assertEqual((result['status'], result['stand_ins']['agents']), ('ready', []), result)
        self.assertIsNotNone(result['stand_ins']['map'])
        (self.root/'assets/asset.bin').write_bytes(b'the app itself is damaged')
        blocked = self.prepare('-damaged-app')
        self.assertEqual(blocked['status'], 'needs_agent_assets', blocked)

    def test_stand_in_receipt_cannot_hide_what_is_missing(self):
        self.request['inventory'] = self.stand_in_inventory(maps=[])
        result = self.prepare()
        path = Path(result['published_manifest_path'])
        original = json.loads(path.read_text())
        def refused(reason, change):
            pack = json.loads(json.dumps(original))
            change(pack['preparation'])
            path.write_text(json.dumps(pack))
            with self.assertRaisesRegex(ValueError, reason):
                self.worker.verify_pack(path, self.request)
        refused('differs from the map inventory', lambda p: p['stand_ins'].update(map=None))
        refused('flat map pin', lambda p: p['stand_ins']['map'].update(sha256='0'*64))
        refused('differ from the roster', lambda p: p['stand_ins'].update(agents=['Nobody']))
        refused('differ from the roster', lambda p: p['stand_ins'].update(agents=['Agent1']))
        refused('malformed', lambda p: p['stand_ins'].pop('agents'))
        path.write_text(json.dumps(original))
        self.worker.verify_pack(path, self.request)

    def test_unknown_stand_in_mode_is_refused(self):
        self.request['inventory'] = self.stand_in_inventory(stand_ins='yes')
        self.assertEqual(self.prepare()['status'], 'failed')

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

    def test_corrupt_map_candidates_retain_first_diagnostic_and_retry_checkpoint(self):
        inventory = self.request['inventory']
        first = inventory['maps'][0]
        alternate = self.native_alternate()
        inventory['maps'] = [first, alternate]
        first_asset = Path(first['manifest_path']).with_name('asset.bin')
        alternate_asset = Path(alternate['manifest_path']).with_name('asset.bin')
        saved = alternate_asset.read_bytes()
        first_asset.write_bytes(b'bad first candidate')
        alternate_asset.write_bytes(b'bad alternate candidate')
        blocked = self.prepare()
        self.assertEqual(blocked['status'], 'needs_map_assets', blocked)
        self.assertEqual(blocked['map_codename'], 'FixtureMap')
        self.assertEqual(blocked['replay_build'], self.build)
        self.assertIn('asset file pin mismatch', blocked['message'])
        self.assertIn(str(first_asset), blocked['message'])
        self.assertNotIn(str(alternate_asset), blocked['message'])
        self.assertTrue(blocked['match_prepared'])
        self.assertFalse(Path(self.request['publish_root']).exists())
        # The original fixture asset also serves bundled roles. Repair both, and
        # preserve the same manifest pins and the same prepared checkpoint.
        first_asset.write_bytes(b'actual pinned fixture asset')
        alternate_asset.write_bytes(saved)
        recovered = self.prepare('-repaired-map')
        self.assertEqual(recovered['status'], 'ready', recovered)
        self.assertTrue(recovered['prepared_match_reused'])
        self.assertEqual([s['stage'] for s in recovered['stages']], ['stage_pack'])
        self.assertEqual(recovered['prepared_manifest_sha256'], blocked['prepared_manifest_sha256'])

    def preferred_body(self, name='preferred-body'):
        folder = self.root/name
        folder.mkdir()
        rig = folder/'rig.bin'
        rig.write_bytes(('pinned exact body rig ' + name).encode())
        pin = dict(file=rig.name, sha256=self.worker.sha(rig))
        path = folder/'agents-manifest.json'
        path.write_text(json.dumps(dict(schema='mvm-agent-pack-1', replay_builds=[self.build],
            players=[dict(code='Agent0', rig=pin, appearance=pin, skeleton=pin)], pov=[])))
        inventory = self.request['inventory']
        inventory['agent_selection'] = 'desktop-order-1'
        inventory['agents'].append(dict(manifest_path=str(path), manifest_sha256=self.worker.sha(path),
            codes=[], body_codes=[], pov_codes=[]))
        return rig

    def test_exact_agent_receipt_survives_reordered_roots_and_includes_eager_bundled_rows(self):
        inventory = self.request['inventory']
        first = self.preferred_body()
        other = self.preferred_body('other-exact-body')
        bundled = inventory['agents'][0]
        bundled_path = Path(bundled['manifest_path'])
        value = self.worker.load(bundled_path)
        value['agents'].append(value['agents'][0] | {'code':'EagerNonRoster'})
        bundled_path.write_text(json.dumps(value))
        bundled['manifest_sha256'] = self.worker.sha(bundled_path)
        cold = self.prepare()
        self.assertEqual(cold['status'], 'ready', cold)
        manifest = self.worker.load(cold['published_manifest_path'])
        selection = manifest['preparation']['agent_inventory']
        self.assertEqual(selection['schema'], 'mvm-prepared-agent-selection-1')
        by_role = {(row['role'],row['code']):row for row in selection['roles']}
        self.assertEqual(by_role['body','Agent0']['manifest_path'], str(first.with_name('agents-manifest.json')))
        self.assertEqual(by_role['body','Agent0']['row_index'], 0)
        self.assertEqual(by_role['body','Agent0']['scope'], 'supplemental')
        self.assertEqual(by_role['pov','Agent0']['scope'], 'bundled')
        self.assertEqual(by_role['body','EagerNonRoster']['row_index'], 10)
        inventory['agents'].reverse()
        other.write_bytes(b'bad different rig is now first')
        warm = self.prepare('-root-order-reversed')
        self.assertTrue(warm['cache_reused'], warm)
        self.assertEqual(warm['published_manifest_sha256'], cold['published_manifest_sha256'])
        self.assertEqual(warm['stages'], [])

    def test_exact_agent_receipt_allows_only_verified_same_digest_relocation(self):
        rig = self.preferred_body()
        fallback = self.preferred_body('different-exact-body')
        inventory = self.request['inventory']
        original = inventory['agents'][-2]
        cold = self.prepare()
        self.assertEqual(cold['status'], 'ready', cold)
        manifest_path = Path(cold['published_manifest_path'])
        before = self.worker.load(manifest_path)
        rig.unlink()
        blocked = self.prepare('-missing-selected-pinned-rig')
        self.assertEqual(blocked['status'], 'needs_agent_assets', blocked)
        self.assertEqual(blocked['missing_agents'], ['Agent0'])
        self.assertEqual(blocked['stages'], [])
        self.assertEqual(self.worker.sha(manifest_path), cold['published_manifest_sha256'])
        self.assertTrue(fallback.is_file())
        sibling = self.root/'identical-agent-sibling'
        sibling.mkdir()
        sibling_rig = sibling/rig.name
        sibling_rig.write_bytes(b'pinned exact body rig preferred-body')
        sibling_manifest = sibling/'agents-manifest.json'
        shutil.copyfile(original['manifest_path'], sibling_manifest)
        inventory['agents'].append(original | {'manifest_path':str(sibling_manifest)})
        relocated = self.prepare('-relocated-pinned-rig')
        self.assertTrue(relocated['cache_reused'], relocated)
        self.assertEqual(relocated['stages'], [])
        after = self.worker.load(manifest_path)
        self.assertEqual(after['files'], before['files'])
        self.assertEqual(after['preparation']['map_inventory'], before['preparation']['map_inventory'])
        old_roles, new_roles = (p['preparation']['agent_inventory']['roles'] for p in (before,after))
        self.assertEqual(new_roles, [row | {'manifest_path':str(sibling_manifest)}
            if row['role']=='body' and row['code']=='Agent0' else row for row in old_roles])
        self.assertNotEqual(relocated['published_manifest_sha256'], cold['published_manifest_sha256'])

    def test_cached_legacy_agent_receipt_upgrades_once_only_with_strict_inventory(self):
        cold = self.prepare()
        self.assertEqual(cold['status'], 'ready', cold)
        path = Path(cold['published_manifest_path'])
        self.assertNotIn('agent_inventory', self.worker.load(path)['preparation'])
        legacy = self.prepare('-legacy-warm')
        self.assertEqual(legacy['published_manifest_sha256'], cold['published_manifest_sha256'])
        self.request['inventory']['agent_selection'] = 'desktop-order-1'
        upgraded = self.prepare('-upgrade-agents')
        self.assertTrue(upgraded['cache_reused'], upgraded)
        self.assertEqual(upgraded['stages'], [])
        self.assertIn('agent_inventory', self.worker.load(path)['preparation'])
        self.assertNotEqual(upgraded['published_manifest_sha256'], cold['published_manifest_sha256'])
        next_run = self.prepare('-upgrade-stable')
        self.assertEqual(next_run['published_manifest_sha256'], upgraded['published_manifest_sha256'])

    def test_version_upgrade_reuses_asset_blocked_checkpoint_for_new_publication(self):
        inventory = self.request['inventory']
        self.request['inventory'] = inventory | {'maps': []}
        first = self.prepare()
        self.assertEqual(first['status'], 'needs_map_assets', first)
        self.request.update(inventory=inventory, tool_version='fixture-routing-v2')
        upgraded = self.prepare('-routing-update')
        self.assertEqual(upgraded['status'], 'ready', upgraded)
        self.assertTrue(upgraded['prepared_match_reused'], upgraded)
        self.assertEqual([s['stage'] for s in upgraded['stages']], ['stage_pack'])
        self.assertEqual(upgraded['prepared_manifest_path'], first['prepared_manifest_path'])
        self.assertEqual(upgraded['prepared_manifest_sha256'], first['prepared_manifest_sha256'])
        published = self.worker.load(upgraded['published_manifest_path'])
        self.assertEqual(published['tool_version'], 'fixture-routing-v2')

    def test_version_upgrade_retains_exact_agent_binding_without_reranking(self):
        preferred = self.preferred_body()
        self.preferred_body('different-exact-body')
        first = self.prepare()
        self.assertEqual(first['status'], 'ready', first)
        path = Path(first['published_manifest_path'])
        original = self.worker.load(path)
        self.request.update(tool_version='fixture-routing-v2')
        self.request['inventory']['agents'].reverse()
        saved = preferred.read_bytes()
        preferred.unlink()
        blocked = self.prepare('-routing-update-needs-repair')
        self.assertEqual(blocked['status'], 'needs_agent_assets', blocked)
        self.assertEqual(blocked['stages'], [])
        self.assertEqual(self.worker.sha(path), first['published_manifest_sha256'])
        preferred.write_bytes(saved)
        upgraded = self.prepare('-routing-update-repaired')
        self.assertEqual(upgraded['status'], 'ready', upgraded)
        self.assertTrue(upgraded['cache_reused'])
        self.assertEqual(upgraded['stages'], [])
        published = self.worker.load(path)
        self.assertEqual(published['tool_version'], 'fixture-routing-v2')
        self.assertEqual(published['format_version'], self.worker.PACK_FORMAT_VERSION)
        self.assertEqual(published['preparation']['agent_inventory'], original['preparation']['agent_inventory'])
        self.assertEqual(published['files'], original['files'])

    def test_format_version_bump_rebuilds_and_retains_exact_agent_binding(self):
        preferred = self.preferred_body()
        self.preferred_body('different-exact-body')
        first = self.prepare()
        self.assertEqual(first['status'], 'ready', first)
        path = Path(first['published_manifest_path'])
        original = self.worker.load(path)
        self.request.update(tool_version='fixture-format-v2')
        self.request['inventory']['agents'].reverse()
        saved = preferred.read_bytes()
        preferred.unlink()
        blocked = self.prepare('-format-bump-needs-repair', format_version='mvm-replay-pack-format-2')
        self.assertEqual(blocked['status'], 'needs_agent_assets', blocked)
        self.assertEqual(blocked['stages'], [])
        self.assertEqual(self.worker.sha(path), first['published_manifest_sha256'])
        preferred.write_bytes(saved)
        upgraded = self.prepare('-format-bump-repaired', format_version='mvm-replay-pack-format-2')
        self.assertEqual(upgraded['status'], 'ready', upgraded)
        self.assertFalse(upgraded['cache_reused'])
        self.assertTrue(upgraded['prepared_match_reused'])
        self.assertEqual([s['stage'] for s in upgraded['stages']], ['stage_pack'])
        published = self.worker.load(path)
        self.assertEqual(published['tool_version'], 'fixture-format-v2')
        self.assertEqual(published['format_version'], 'mvm-replay-pack-format-2')
        self.assertEqual(published['preparation']['agent_inventory'], original['preparation']['agent_inventory'])
        self.assertEqual(published['files'], original['files'])

    def test_same_format_tool_update_reuses_pack_and_stand_in_pack_without_decode(self):
        # Routine app updates change tool_version and checkpoint recipe, but keep format_version.
        first = self.prepare()
        self.assertEqual(first['status'], 'ready', first)
        path = Path(first['published_manifest_path'])
        # Simulate a legacy pack produced before format_version existed, with no matching checkpoint.
        legacy = self.worker.load(path)
        legacy.pop('format_version', None)
        path.write_text(json.dumps(legacy))
        shutil.rmtree(Path(first['prepared_manifest_path']).parent)
        self.request['tool_version'] = 'fixture-routine-patch-1'
        reused = self.prepare('-routine-patch')
        self.assertEqual((reused['status'], reused['cache_reused'], reused['stages']), ('ready', True, []), reused)
        published = self.worker.load(path)
        self.assertEqual((published['tool_version'], published['format_version']), ('fixture-routine-patch-1', self.worker.PACK_FORMAT_VERSION))
        # Stand-in packs also reuse across routine tool_version updates without re-decoding.
        self.request.update(inventory=self.stand_in_inventory(maps=[]), publish_root=str(self.root/'cache-standin/packs'), tool_version='fixture-standin-v1')
        flat = self.prepare('-standin-v1')
        self.assertEqual(flat['status'], 'ready', flat)
        shutil.rmtree(Path(flat['prepared_manifest_path']).parent)
        self.request['tool_version'] = 'fixture-standin-v2'
        flat_reused = self.prepare('-standin-v2')
        self.assertEqual((flat_reused['status'], flat_reused['cache_reused'], flat_reused['stages']), ('ready', True, []), flat_reused)
        self.assertEqual(self.worker.load(flat_reused['published_manifest_path'])['tool_version'], 'fixture-standin-v2')

    def test_publish_pack_gc_keeps_single_rollback_backup(self):
        first = self.prepare()
        self.assertEqual(first['status'], 'ready', first)
        history = Path(self.request['publish_root']).parent / 'history'
        for index in range(1, 4):
            self.request['tool_version'] = f'fixture-format-gc-{index}'
            upgraded = self.prepare(f'-gc-{index}', format_version=f'mvm-replay-pack-format-{index + 1}')
            self.assertEqual(upgraded['status'], 'ready', upgraded)
            self.assertEqual(len(list(history.rglob('replay-manifest.json'))), 1)

    def test_version_upgrade_does_not_adopt_unproven_legacy_checkpoint(self):
        import hashlib
        inventory = self.request['inventory']
        self.request['inventory'] = inventory | {'maps': []}
        first = self.prepare()
        self.assertEqual(first['status'], 'needs_map_assets', first)
        receipt_path = Path(first['prepared_manifest_path'])
        receipt = self.worker.load(receipt_path)
        receipt.update(schema='mvm-replay-prepared-match-1', tool_version=self.request['tool_version'])
        del receipt['recipe'], receipt['recipe_sha256'], receipt['producer_tool_version']
        receipt_path.write_text(json.dumps(receipt))
        legacy_key = hashlib.sha256(self.request['tool_version'].encode()).hexdigest()
        receipt_path.parent.rename(receipt_path.parent.with_name(legacy_key))
        self.request.update(inventory=inventory, tool_version='fixture-routing-v2')
        upgraded = self.prepare('-legacy-provenance-absent')
        self.assertEqual(upgraded['status'], 'ready', upgraded)
        self.assertFalse(upgraded['prepared_match_reused'])
        self.assertIn('decode', [s['stage'] for s in upgraded['stages']])

    def test_same_key_checkpoint_writer_preserves_verified_first_winner(self):
        from prepare_match import save_prepared
        self.request['inventory']['maps'] = []
        first = self.prepare()
        self.assertEqual(first['status'], 'needs_map_assets', first)
        path = Path(first['prepared_manifest_path'])
        work = Path(self.request['attempt_root'])/'work'
        validation = work/'validate_match.log'
        validation.write_bytes(validation.read_bytes() + b'\n')
        self.request['tool_version'] = 'fixture-routing-v2'
        verified = save_prepared(work, path.parent, self.worker.load(path)['agent_codes'],
                                 self.request, self.fixture_tools()['prepared_recipe'])
        self.assertEqual(verified['manifest_sha256'], first['prepared_manifest_sha256'])
        self.assertEqual(verified['producer_tool_version'], 'fixture')
        self.assertEqual(self.worker.sha(path), first['prepared_manifest_sha256'])
        self.assertEqual(list(path.parent.parent.glob(path.parent.name + '-*')), [])

    def test_invalid_explicit_agent_receipt_is_not_replaced_with_unpinned_selection(self):
        self.preferred_body()
        cold = self.prepare()
        self.assertEqual(cold['status'], 'ready', cold)
        path = Path(cold['published_manifest_path'])
        manifest = self.worker.load(path)
        roles = manifest['preparation']['agent_inventory']['roles']
        roles.append(roles[0])
        path.write_text(json.dumps(manifest))
        invalid = self.worker.sha(path)
        refused = self.prepare('-duplicate-agent-receipt')
        self.assertEqual(refused['status'], 'failed', refused)
        self.assertIn('agent selection receipt', refused['error_detail'])
        self.assertEqual(refused['stages'], [])
        self.assertEqual(self.worker.sha(path), invalid)

    def test_selected_missing_exact_body_blocks_fallback_and_repairs_from_checkpoint(self):
        rig = self.preferred_body()
        saved = rig.read_bytes()
        rig.unlink()
        blocked = self.prepare()
        self.assertEqual(blocked['status'], 'needs_agent_assets', blocked)
        self.assertEqual(blocked['missing_agents'], ['Agent0'])
        self.assertIn('body', blocked['message'])
        self.assertIn('asset file pin mismatch', blocked['message'])
        self.assertLessEqual(len(blocked['message']), 640)
        self.assertTrue(blocked['match_prepared'])
        self.assertFalse(Path(self.request['publish_root']).exists())
        rig.write_bytes(saved)
        repaired = self.prepare('-body-repaired')
        self.assertEqual(repaired['status'], 'ready', repaired)
        self.assertTrue(repaired['prepared_match_reused'])
        self.assertEqual([s['stage'] for s in repaired['stages']], ['stage_pack'])
        self.assertEqual(repaired['prepared_manifest_sha256'], blocked['prepared_manifest_sha256'])

    def test_cached_selected_corrupt_rig_is_retryable_and_preserves_pack(self):
        rig = self.preferred_body()
        saved = rig.read_bytes()
        ready = self.prepare()
        self.assertEqual(ready['status'], 'ready', ready)
        manifest = Path(ready['published_manifest_path'])
        original = self.worker.sha(manifest)
        rig.write_bytes(b'corrupt preferred rig')
        blocked = self.prepare('-corrupt-cached-rig')
        self.assertEqual(blocked['status'], 'needs_agent_assets', blocked)
        self.assertEqual(blocked['map_package'], '/Game/Maps/FixtureMap/FixtureMap')
        self.assertEqual(blocked['replay_build'], self.build)
        self.assertEqual(blocked['missing_agents'], ['Agent0'])
        self.assertEqual(blocked['stages'], [])
        self.assertNotIn('published_manifest_path', blocked)
        self.assertEqual(self.worker.sha(manifest), original)
        rig.write_bytes(saved)
        repaired = self.prepare('-cached-rig-repaired')
        self.assertTrue(repaired['cache_reused'], repaired)
        self.assertEqual(repaired['published_manifest_sha256'], original)
        self.assertEqual(repaired['stages'], [])

    def test_malformed_agent_selection_contract_remains_failed(self):
        self.request['inventory']['agent_selection'] = 'unsupported-contract'
        result = self.prepare()
        self.assertEqual(result['status'], 'failed', result)
        self.assertIn('unsupported agent selection mode', result['error_detail'])
        self.assertFalse(Path(self.request['publish_root']).exists())

    def test_agent_manifest_build_gate_applies_to_fresh_and_cached_products(self):
        agents = self.request['inventory']['agents']
        body, arms = [self.worker.load(Path(entry['manifest_path']))['agents'] for entry in agents]
        path = Path(agents[0]['manifest_path']).parent / 'supplement.json'
        other = '++Ares-Core+release-13.08'

        def claim(build):
            path.write_text(json.dumps(dict(schema='mvm-agent-pack-1', replay_builds=[build], players=body, pov=arms)))
            self.request['inventory']['agents'] = [agents[0] | dict(manifest_path=str(path),
                manifest_sha256=self.worker.sha(path), replay_builds=[self.build])]

        claim(other)
        blocked = self.prepare()
        self.assertEqual(blocked['status'], 'needs_agent_assets', blocked)
        self.assertEqual(len(blocked['missing_agents']), 10)
        self.assertIn('decode', [s['stage'] for s in blocked['stages']])

        claim(self.build)
        ready = self.prepare('-compatible-agent-assets')
        self.assertEqual(ready['status'], 'ready', ready)
        self.assertTrue(ready['prepared_match_reused'])
        claim(other)
        cached = self.prepare('-incompatible-cached-agent-assets')
        self.assertEqual(cached['status'], 'needs_agent_assets', cached)
        self.assertEqual(len(cached['missing_agents']), 10)
        self.assertEqual(cached['stages'], [])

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
