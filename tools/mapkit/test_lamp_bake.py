import hashlib
import json
import os
import tempfile
import unittest
from pathlib import Path

from mk_env import lamp_cells, within_reach
from mk_lamp_bake import lamp_bake_evidence


class LampBakeTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(dir=os.environ['TEMP'])
        self.root = Path(self.temp.name)
        self.map = '/Game/Maps/Duality/Duality'
        self.level = 'ShooterGame/Content/Maps/Duality/Duality_Art_DefPathB.umap'
        self.guid = '5429F28D42F7389A2B542FBB3B68BA5B'
        self.component = self.root / 'component.json'
        self.props = {'LightGuid': '5429F28D-42F7389A-2B542FBB-3B68BA5B'}
        self.write(self.component, {'Type': 'PointLightComponent', 'Properties': self.props})
        self.registry = self.root / 'builtdata/registry/a.json'
        self.write(self.registry, {'LightBuildData': {self.guid: {'ShadowMapChannel': 0,
                   'DepthMap': {'ShadowMapSizeX': 2, 'ShadowMapSizeY': 2, 'DepthSamples': [{'Encoded': 1}] * 4}}}})
        self.manifest = {'Schema': 'mapkit-builtdata/1', 'Map': self.map, 'ExitCode': 0,
                         'Counts': {'Errors': 0}, 'Safety': {'OriginalsOpenedReadOnly': True,
                         'GameProcessAbsentAtStart': True, 'GameProcessAbsentAtEnd': True, 'KeysUsed': 0},
                         'Archives': {'Fatal': None, 'Refused': None, 'PakFilesRegistered': 0,
                         'Containers': [{'UnchangedAfterRun': True}]}, 'Levels': [{'Level': self.level,
                         'Registry': {'Written': {'File': 'registry/a.json', 'Bytes': self.registry.stat().st_size,
                         'Sha256': self.sha(self.registry)}}}]}
        self.save_manifest()

    def tearDown(self):
        self.temp.cleanup()

    @staticmethod
    def sha(p):
        return hashlib.sha256(p.read_bytes()).hexdigest()

    @staticmethod
    def write(p, d):
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_text(json.dumps(d), encoding='utf-8')

    def save_manifest(self):
        self.write(self.root / 'builtdata/builtdata.json', self.manifest)

    def run_proof(self):
        return lamp_bake_evidence(self.root, self.map, self.level, self.component, self.sha(self.component))

    def test_exact_own_registry_shadow_proof_preserves_unknown_mobility(self):
        p = self.run_proof()
        self.assertTrue(p['verified'])
        self.assertIsNone(p['mobility'])
        self.assertEqual(p['status'], 'native_baked_shadow')
        self.assertEqual(p['depth_samples'], 4)

    def test_explicit_static_needs_no_default_inference(self):
        self.props['Mobility'] = 'EComponentMobility::Static'
        self.write(self.component, {'Properties': self.props})
        (self.root / 'builtdata/builtdata.json').unlink()
        self.assertEqual(self.run_proof()['status'], 'explicit_static')

    def test_different_guid_rejected(self):
        self.props['LightGuid'] = 'FFFFFFFF-42F7389A-2B542FBB-3B68BA5B'
        self.write(self.component, {'Properties': self.props})
        self.assertFalse(self.run_proof()['verified'])

    def test_other_level_registry_rejected(self):
        self.manifest['Levels'][0]['Level'] += 'wrong'
        self.save_manifest()
        self.assertFalse(self.run_proof()['verified'])

    def test_changed_registry_pin_rejected(self):
        self.registry.write_text('{}')
        self.assertFalse(self.run_proof()['verified'])

    def test_refused_native_or_wrong_map_rejected(self):
        for field, value in [('ExitCode', 1), ('Map', '/Game/Maps/Rook/Rook')]:
            old = self.manifest[field]
            self.manifest[field] = value
            self.save_manifest()
            self.assertFalse(self.run_proof()['verified'])
            self.manifest[field] = old

    def test_registry_traversal_rejected(self):
        self.manifest['Levels'][0]['Registry']['Written']['File'] = '../component.json'
        self.save_manifest()
        self.assertFalse(self.run_proof()['verified'])

    def test_explicit_movable_cannot_use_stale_baked_entry(self):
        self.props['Mobility'] = 'EComponentMobility::Movable'
        self.write(self.component, {'Properties': self.props})
        self.assertFalse(self.run_proof()['verified'])

    def test_empty_shadow_data_does_not_establish_bake_coverage(self):
        self.write(self.registry, {'LightBuildData': {self.guid: {'ShadowMapChannel': -1, 'DepthMap': {}}}})
        pin = self.manifest['Levels'][0]['Registry']['Written']
        pin.update(Bytes=self.registry.stat().st_size, Sha256=self.sha(self.registry))
        self.save_manifest()
        self.assertFalse(self.run_proof()['verified'])


class LampReach(unittest.TestCase):
    def lamp(self, x, y=0, z=0, reach=16384):
        row = [0.0] * 28
        row[1:4], row[17], row[18] = [x, y, z], reach, 50
        return row

    def test_a_map_that_fits_keeps_every_lamp(self):
        self.assertEqual(within_reach([self.lamp(x * 1000, x * 500) for x in range(-20, 20)]), [True] * 40)
        self.assertEqual(within_reach([]), [])

    def test_lamps_of_distant_scenery_are_left_out_farthest_first(self):
        near = [self.lamp(x * 100, y * 100, 200) for x in range(-50, 50, 5) for y in range(-50, 50, 5)]
        far = [self.lamp(260_000, 100_000, 50_000), self.lamp(150_000, -140_000, 30_000), self.lamp(-150_000, 0, 60_000)]
        keep = within_reach([far[0], *near, *far[1:]])
        self.assertFalse(keep[0])
        self.assertTrue(all(keep[1:1 + len(near)]))
        kept = [row for row, k in zip([far[0], *near, *far[1:]], keep) if k]
        self.assertLessEqual(lamp_cells(kept, lambda r: min(r[17], 3000)), 8_000_000)


if __name__ == '__main__':
    unittest.main()
