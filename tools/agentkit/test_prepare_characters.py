"""CPU checks for the agents-and-guns run with stand-ins for the exporters and stagers. They read no game files."""
import json, tempfile, unittest
from pathlib import Path
from unittest import mock

import prepare_characters as kit
import mk_common
kit.mk_common = mk_common

VERSION = '++Ares-Core+release-13.10'
LISTED = [f'ShooterGame/Content/Characters/{code}/S0/{view}/Models/{short}_{code}_S0_Skelmesh.uasset' for code in ('Alpha', 'Beta') for view, short in (('3P', 'TP'), ('1P', 'FP'))] + [f'ShooterGame/Content/Characters/{code}/{code}_UIData.uasset' for code in ('Alpha', 'Beta', 'Draft')]
JOBS = {'rigs.job.json': {'items': 1}, 'idle-clips.job.json': {'items': 2}, 'classes.json': {'x': 1}, 'sight.job.json': {'items': 3}, 'sight-clips.job.json': {'items': 4}}


class PrepareCharactersTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(); self.addCleanup(folder.cleanup)
        self.root = Path(folder.name); self.calls = []; self.fail = {}; self.stop_at = None
        for name, value in (('AT_ONCE', 1), ('free_memory', lambda: 1 << 40), ('SECONDS_BETWEEN_STARTS', 0.0), ('TURN', f'Local\\mvm-test-{id(self)}')):  # never the real mutex
            patch = mock.patch.object(kit.mk_common, name, value); patch.start(); self.addCleanup(patch.stop)
        for target, name, value in ((kit.animkit, 'export_job', lambda paths: {'items': len(paths)}), (kit.povkit, 'job_documents', lambda paths: JOBS), (kit.spikekit, 'prepare', self.spike), (kit, 'progress', lambda text: None), (kit, 'log', lambda text: None)):
            patch = mock.patch.object(target, name, value); patch.start(); self.addCleanup(patch.stop)

    def native(self, tool, arguments, minutes):
        folder = Path(arguments[1]); name = '/'.join(folder.parts[-2:]); self.calls.append((str(tool), name))
        if self.stop_at == name: raise kit.Stopped('VALORANT was started.')
        folder.mkdir(parents=True)
        if self.fail.get(name): return 1, ['Reading', self.fail[name], 'exit=1']
        (folder / 'export-results.json').write_text('{}', encoding='utf-8')
        if folder.name == 'listing': (folder / 'listing.json').write_text(json.dumps({'Paths': LISTED}), encoding='utf-8')
        return 0, ['exit=0']

    def spike(self, folder, paths, export):
        return export('model', {'items': 5}, 'classes-1.job.json') or export('clip', {'items': 6}, 'arms-clips.job.json')

    def script(self, path, arguments):
        folder = Path(arguments[-1]); name = '/'.join(folder.parts[-2:]); self.calls.append((Path(path).name, name))
        if self.fail.get(name): return 1, self.fail[name]
        folder.mkdir(parents=True); (folder / 'made.json').write_text(json.dumps(name), encoding='utf-8')
        if name == 'guns/library':
            made = all((folder.parent / part / 'finished').is_file() for part in ('sight', 'sight-clips'))
            if made: (folder / 'sights' / 'library').mkdir(parents=True); (folder / 'sights' / 'sight-manifest.json').write_text('{}', encoding='utf-8'); (folder / 'sights' / 'library' / 'a.png').write_bytes(b'a')
            (folder / 'pov-validation.json').write_text(json.dumps({'sight': {'left_out': None if made else 'its files could not be exported'}}), encoding='utf-8')
        return 0, 'done'

    def run_kit(self, effects=None):
        run = kit.Run(self.root / 'work', self.native); run.script = self.script
        kit.prepare(run, self.root / 'pack', VERSION, 'character', 'animation', effects)
        return json.loads((self.root / 'pack' / 'characters-manifest.json').read_text(encoding='utf-8'))

    def test_a_whole_run_lists_every_file(self):
        manifest = self.run_kit(); pack = self.root / 'pack'
        self.assertEqual((manifest['schema'], manifest['game_version'], manifest['agents'], manifest['left_out']), ('mvm-characters-1', VERSION, ['Alpha', 'Beta'], []))
        self.assertEqual([row['path'] for row in manifest['files']], ['agents/Alpha/made.json', 'agents/Beta/made.json', 'body/made.json', 'guns/made.json', 'guns/pov-validation.json', 'guns/sights/library/a.png', 'guns/sights/sight-manifest.json', 'spike/made.json'])
        self.assertEqual(manifest['guns_left_out'], [])
        for row in manifest['files']: self.assertEqual((row['bytes'], row['sha256']), ((pack / row['path']).stat().st_size, kit.sha256(pack / row['path'])))

    def test_agents_made_at_the_same_time_give_the_same_pack(self):
        self.fail = {'Alpha/export-arms': 'No skeleton', 'Alpha/export-arms-sibling': 'Still no skeleton'}
        with mock.patch.object(kit.mk_common, 'AT_ONCE', 3): manifest = self.run_kit()
        self.assertEqual((manifest['agents'], manifest['left_out']), (['Beta'], [{'code': 'Alpha', 'reason': 'Still no skeleton'}]))
        self.assertEqual(len(self.calls), len(set(self.calls)))

    def test_guns_made_at_the_same_time_still_stop_on_the_one_that_fails_but_not_on_the_sight(self):
        with mock.patch.object(kit.mk_common, 'AT_ONCE', 4):
            gun = next(name[:-len('.job.json')] for name in JOBS if name.endswith('.job.json') and name not in kit.povkit.SIGHT_JOBS)
            self.fail = {f'guns/{gun}': 'No mesh', 'guns/sight': 'No lens'}
            with self.assertRaisesRegex(SystemExit, 'No mesh'): self.run_kit()
            self.fail = {'guns/sight': 'No lens', 'spike/classes-1': 'No spike'}; self.calls.clear(); manifest = self.run_kit()
        self.assertEqual([row['part'] for row in manifest['guns_left_out']], ['weapon sight', 'spike']); self.assertEqual(manifest['agents'], ['Alpha', 'Beta'])
        self.assertNotIn('guns/sight-clips', [name for _, name in self.calls])

    def test_clip_jobs_use_the_animation_exporter_and_agents_the_character_exporter(self):
        self.run_kit(); used = dict((name, tool) for tool, name in self.calls)
        self.assertEqual((used['guns/rigs'], used['guns/idle-clips'], used['Alpha/export-body'], used['body/export']), ('character', 'animation', 'character', 'animation'))
        self.assertEqual((used['spike/classes-1'], used['spike/arms-clips']), ('character', 'animation'))

    def test_an_agent_that_cannot_be_exported_is_left_out_with_its_reason(self):
        self.fail = {'Beta/export-arms': 'No skeleton', 'Beta/export-arms-sibling': 'Still no skeleton'}
        manifest = self.run_kit()
        self.assertEqual((manifest['agents'], manifest['left_out']), (['Alpha'], [{'code': 'Beta', 'reason': 'Still no skeleton'}]))
        self.assertFalse((self.root / 'pack' / 'agents' / 'Beta').exists())

    def test_the_guns_are_made_without_a_sight_that_cannot_be_exported(self):
        self.fail = {'guns/sight': 'No such package'}
        manifest = self.run_kit()
        self.assertEqual((manifest['agents'], manifest['guns_left_out']), (['Alpha', 'Beta'], [{'part': 'weapon sight', 'reason': 'No such package'}]))
        self.assertIn('guns/made.json', [row['path'] for row in manifest['files']]); self.assertFalse((self.root / 'pack' / 'guns' / 'sights').exists())
        self.assertNotIn(('animation', 'guns/sight-clips'), self.calls)

    def test_creature_animations_are_made_only_for_meshes_the_effects_bundle_holds(self):
        def stage(exports, effects, found, out):
            out.mkdir(parents=True); (out / 'creatures.json').write_text('{}', encoding='utf-8'); return [{'part': 'wingman intro', 'reason': 'Intro was not found'}]
        rig = kit.stage_creatures.RIGS[0]; listed = [kit.stage_creatures.package(rig['mesh'] + '_Skeleton'), *(kit.stage_creatures.package(rig['clips_in'] + clip) for clip in rig['clips'].values())]
        with mock.patch.object(kit.stage_creatures, 'bundled_meshes', lambda effects: {'wingman': 'meshes/a.glb'}), mock.patch.object(kit.stage_creatures, 'stage', stage), mock.patch(f'{__name__}.LISTED', LISTED + listed):
            manifest = self.run_kit('effects')
        self.assertEqual(manifest['creatures']['made'], ['wingman']); self.assertEqual([row['part'] for row in manifest['creatures']['left_out']], ['thrash', 'wingman intro'])
        self.assertIn('creatures/creatures.json', [row['path'] for row in manifest['files']]); self.assertIn(('animation', 'creatures/wingman'), self.calls)

    def test_without_an_effects_bundle_or_the_clips_the_rest_is_still_made(self):
        manifest = self.run_kit()
        self.assertEqual((manifest['agents'], manifest['creatures']['made'], [row['part'] for row in manifest['creatures']['left_out']]), (['Alpha', 'Beta'], [], ['wingman', 'thrash']))
        self.assertFalse((self.root / 'pack' / 'creatures').exists()); self.assertFalse([name for _, name in self.calls if name.startswith('creatures')])
        run = kit.Run(self.root / 'other', self.native)
        with mock.patch.object(kit.stage_creatures, 'bundled_meshes', lambda effects: {'wingman': 'meshes/a.glb'}): made, left = kit.creatures(run, LISTED, 'animation', 'effects')
        self.assertEqual((made, [row['part'] for row in left]), ([], ['thrash', 'wingman'])); self.assertIn('run clip', left[1]['reason'])

    def test_the_agents_and_guns_are_made_without_a_spike_that_fails(self):
        for name in ('spike/classes-1', 'spike/library'):
            with self.subTest(name=name), tempfile.TemporaryDirectory() as folder:
                self.root, self.fail = Path(folder), {name: 'No such package'}
                manifest = self.run_kit()
                self.assertEqual((manifest['agents'], manifest['guns_left_out']), (['Alpha', 'Beta'], [{'part': 'spike', 'reason': 'No such package'}]))
                self.assertFalse((self.root / 'pack' / 'spike').exists()); self.assertTrue((self.root / 'pack' / 'guns' / 'made.json').is_file())
        with mock.patch.object(kit.spikekit, 'prepare', side_effect=KeyError('Properties')), tempfile.TemporaryDirectory() as folder:
            self.root, self.fail = Path(folder), {}; self.assertIn('Properties', self.run_kit()['guns_left_out'][0]['reason'])

    def test_a_reason_names_the_cause_and_not_the_run_folder(self):
        folder = Path('C:/runs') / ('long' * 80); inside = str(folder / 'agents' / 'Beta' / 'body.glb')
        for written in (inside, '\\\\?\\' + inside, repr(inside)[1:-1], repr('\\\\?\\' + inside)[1:-1]):
            said = kit.last_words([f'{written}: no texture for slot 3', 'exit=1'], kit.long_path(folder))
            self.assertNotIn('long', said); self.assertTrue(said.startswith('agents') and said.endswith('no texture for slot 3'), said)

    def test_the_sibling_skeleton_is_tried_second(self):
        self.fail = {'Beta/export-body': 'No skeleton'}
        self.assertEqual(self.run_kit()['agents'], ['Alpha', 'Beta'])
        self.assertIn(('character', 'Beta/export-body-sibling'), self.calls)

    def test_without_guns_or_any_agent_there_is_no_pack(self):
        for fail in ({'guns/rigs': 'Broken'}, {'guns/library': 'Broken'}, {f'{code}/pack': 'Broken' for code in ('Alpha', 'Beta')}):
            with self.subTest(fail=fail), tempfile.TemporaryDirectory() as folder:
                self.root, self.fail = Path(folder), fail
                with self.assertRaises(SystemExit) as stop: self.run_kit()
                self.assertIn('Broken', str(stop.exception)); self.assertFalse((self.root / 'pack').exists())

    def test_a_stopped_run_goes_on_and_makes_nothing_twice(self):
        self.stop_at = 'Beta/export-body'
        with self.assertRaises(kit.Stopped): self.run_kit()
        self.assertFalse((self.root / 'pack').exists()); before = self.calls; self.calls = []; self.stop_at = None
        self.assertEqual(self.run_kit()['agents'], ['Alpha', 'Beta'])
        self.assertEqual({name for _, name in before} & {name for _, name in self.calls}, {'Beta/export-body'})

    def test_a_cut_off_export_is_kept_aside_and_made_again(self):
        half = self.root / 'work' / 'guns' / 'rigs'; half.mkdir(parents=True); (half / 'half.bin').write_bytes(b'1')
        self.run_kit()
        self.assertTrue((half.parent / 'rigs.incomplete-1' / 'half.bin').is_file()); self.assertFalse((half / 'half.bin').exists())

    def test_remodelled_agents_are_found_and_unknown_ones_are_named(self):
        models = 'ShooterGame/Content/Characters/{0}/S0/{1}/Models/{2}.uasset'.format
        paths = LISTED + [f'ShooterGame/Content/Characters/{code}/{code}_UIData.uasset' for code in ('Bow', 'Odd')] + [
            models('Bow', '3P', 'TP_Bow_New_S0_Skelmesh1'), models('Bow', '3P', 'TP_Bow_S0_Skeleton'), models('Bow', '1P', 'FP_Bow_S0_Skelmesh'), models('Bow', '1P', 'FP_Bow_New_S0_Skelmesh'),
            models('Odd', '3P', 'TP_Odd_S0_Skelmesh'), models('Odd', '1P', 'Arms')]
        found = kit.agents(paths)
        self.assertEqual(sorted(found), ['Alpha', 'Beta', 'Bow', 'Odd'])
        self.assertEqual((found['Bow'], found['Odd']), ({'3P': 'TP_Bow_New_S0_Skelmesh1', '1P': 'FP_Bow_S0_Skelmesh'}, None))
        jobs = kit.agentkit.job_documents('Bow', False, found['Bow'])
        self.assertEqual(jobs['body.job.json']['items'][0]['path'], models('Bow', '3P', 'TP_Bow_New_S0_Skelmesh1'))

    def test_the_version_comes_from_one_clear_scan(self):
        scan = self.root / 'scan.json'
        scan.write_text(json.dumps({'matches': [{'value': VERSION}, {'value': VERSION}]}), encoding='utf-8'); self.assertEqual(kit.game_version(scan), VERSION)
        for matches in ([], [{'value': VERSION}, {'value': '++Ares-Core+release-13.09'}]):
            scan.write_text(json.dumps({'matches': matches}), encoding='utf-8')
            with self.assertRaises(SystemExit): kit.game_version(scan)


if __name__ == '__main__':
    unittest.main()
