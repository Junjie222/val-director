import json
import tempfile
import unittest
from pathlib import Path

from mk_lighting import Sources, bind_nodes, only_strays


LEVEL_A = 'ShooterGame/Content/Maps/Test/Test_A.umap'
LEVEL_B = 'ShooterGame/Content/Maps/Test/Test_B.umap'
GUID = 'F1A2B3C4D5E6F7011020304050607080'


class LightmapRegistryScopeTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.out = Path(temporary.name)
        self.dump = self.out / 'builtdata'
        self.dump.mkdir()

    def write_dump(self, entries):
        levels = []
        for level, mesh_data in entries.items():
            stem = Path(level).stem
            builtdata = level.removesuffix('.umap') + '_BuiltData.uasset'
            registry = f'{stem}.json'
            (self.dump / registry).write_text(json.dumps({'MeshBuildData': mesh_data}), encoding='utf-8')
            levels.append({'Level': level, 'BuiltData': builtdata, 'Registry': {'Written': {'File': registry}},
                           'Textures': [{'Export': 'HQ'}]})
        (self.dump / 'builtdata.json').write_text(json.dumps({'ExitCode': 0, 'Archives': {}, 'Levels': levels}), encoding='utf-8')

    def lightmap(self, level, coefficient):
        v = {channel: coefficient for channel in 'XYZW'}
        return {'LightMap': {'Textures': [{'ObjectName': f"LightMapTexture2D'{Path(level).stem}_BuiltData:HQ'"}],
                             'CoordinateScale': {'X': 1, 'Y': 1}, 'CoordinateBias': {'X': 0, 'Y': 0},
                             'ScaleVectors': [v, v], 'AddVectors': [v, v]}}

    def row(self, node, level):
        return dict(node=node, level=level, ids=[GUID], coord=1, instance_count=None, mesh=0, mesh_package='test mesh')

    def test_partial_dump_leaves_other_level_unbound(self):
        own_b = self.lightmap(LEVEL_B, 2)
        self.write_dump({LEVEL_B: {GUID: own_b}})
        nodes, _, _, stats, _ = bind_nodes([self.row(0, LEVEL_A), self.row(1, LEVEL_B)], Sources(self.out))
        self.assertEqual(set(nodes), {1})
        self.assertEqual(stats['MeshBuildData via own level registry'], 1)

    def test_absent_guid_in_an_existing_own_registry_does_not_bind_elsewhere(self):
        self.write_dump({LEVEL_A: {}, LEVEL_B: {GUID: self.lightmap(LEVEL_B, 2)}})
        self.assertIsNone(Sources(self.out).lookup(LEVEL_A, GUID)[0])

    def test_loaded_lighting_scenario_serves_every_level(self):
        self.write_dump({LEVEL_A: {GUID: self.lightmap(LEVEL_A, 1)}, LEVEL_B: {GUID: self.lightmap(LEVEL_B, 2)}})
        plan = self.out / 'plan'
        plan.mkdir()
        rows = [dict(package=LEVEL_A, include=True, lighting_scenario=False), dict(package=LEVEL_B, include=True, lighting_scenario=True)]
        (plan / 'levels.json').write_text(json.dumps(rows), encoding='utf-8')
        entry, how = Sources(self.out).lookup(LEVEL_A, GUID)
        self.assertEqual((entry['LightMap']['ScaleVectors'][0]['X'], how), (2, 'lighting scenario registry'))
        self.assertEqual(Sources(self.out).lookup(LEVEL_A, 'ABSENT'), (None, 'not in the lighting scenario registry'))
        rows[1]['include'] = False  # a scenario of another light setup is not loaded
        (plan / 'levels.json').write_text(json.dumps(rows), encoding='utf-8')
        self.assertEqual(Sources(self.out).lookup(LEVEL_A, GUID)[1], 'own level registry')

    def test_legacy_compare_policy_can_still_find_unique_guid(self):
        own_b = self.lightmap(LEVEL_B, 2)
        self.write_dump({LEVEL_B: {GUID: own_b}})
        self.assertEqual(Sources(self.out, legacy_guid_fallback=True).lookup(LEVEL_A, GUID), (own_b, 'another level registry'))

    def test_colliding_guid_has_distinct_coefficients_from_each_own_registry(self):
        self.write_dump({LEVEL_A: {GUID: self.lightmap(LEVEL_A, 1)}, LEVEL_B: {GUID: self.lightmap(LEVEL_B, 2)}})
        rows = [self.row(0, LEVEL_A), self.row(1, LEVEL_B), self.row(2, LEVEL_A)]
        nodes, _, coefficients, stats, _ = bind_nodes(rows, Sources(self.out))
        self.assertEqual([nodes[node]['c'] for node in range(3)], [0, 1, 0])
        self.assertEqual(coefficients, [[1] * 16, [2] * 16])
        self.assertEqual(stats['MeshBuildData via own level registry'], 3)

    def test_identical_coefficients_keep_first_use_order_across_levels(self):
        self.write_dump({LEVEL_A: {GUID: self.lightmap(LEVEL_A, 1)}, LEVEL_B: {GUID: self.lightmap(LEVEL_B, 1)}})
        nodes, _, coefficients, _, _ = bind_nodes([self.row(0, LEVEL_A), self.row(1, LEVEL_B)], Sources(self.out))
        self.assertEqual([nodes[node]['c'] for node in range(2)], [0, 0])
        self.assertEqual(coefficients, [[1] * 16])

    def test_a_few_light_samples_just_past_the_map_are_no_fault(self):
        self.assertTrue(only_strays([38.3] * 8, 5643))
        self.assertTrue(only_strays([250] * 400, 1000))
        self.assertFalse(only_strays([38.3] * 400, 1000))  # the volume does not lie on the scene

    def test_volume_moves_aside_incomplete_folder_without_manifest(self):
        import mk_lighting
        self.write_dump({LEVEL_A: {}})
        (self.dump / 'Test_A.json').write_text(json.dumps({
            'MeshBuildData': {},
            'LevelPrecomputedLightVolumeBuildData': {
                'v0': {'NumSHSamples': 9, 'HighQualitySamples': [
                    {'Position': {'X': 1.0, 'Y': 2.0, 'Z': 3.0}, 'Radius': 50.0, 'Lighting': [[0.1] * 9, [0.2] * 9, [0.3] * 9]}
                ]}
            }
        }), encoding='utf-8')
        plan = self.out / 'plan'
        plan.mkdir()
        (plan / 'levels.json').write_text(json.dumps([{'package': LEVEL_A, 'include': True, 'cls': 'art'}]), encoding='utf-8')
        incomplete = self.out / 'lighting' / 'source-volume'
        incomplete.mkdir(parents=True)
        (incomplete / 'partial.bin').write_bytes(b'interrupted')
        mk_lighting.volume(self.out, '/Game/Maps/Test/Test')
        self.assertTrue((self.out / 'lighting' / 'source-volume.incomplete-1' / 'partial.bin').is_file())
        manifest = json.loads((self.out / 'lighting' / 'source-volume' / 'volume-manifest.json').read_text(encoding='utf-8'))
        self.assertEqual(manifest['Samples'], 1)

    def test_lighting_verify_dxt5_preview_is_opt_in(self):
        import inspect, mk_lighting
        sig = inspect.signature(mk_lighting.verify)
        self.assertIn('write_preview', sig.parameters)
        self.assertIs(sig.parameters['write_preview'].default, False)
