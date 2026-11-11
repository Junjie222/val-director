import hashlib
import json
import sys
import tempfile
import unittest
from array import array
from pathlib import Path
from unittest.mock import patch

from mk_glb import GlbWriter
from mk_verify import verify
from replaykit import make_map_pack


MAP = '/Game/Maps/Test/Test'
LEVEL = 'ShooterGame/Content/Maps/Test/Test_Art_Vista.umap'


def save(path, data):
    path.write_text(json.dumps(data), encoding='utf-8')


def fixture(root, translations=(0, 13_000), alpha='MASK', *, duplicate_owner=False, inactive_duplicate=False,
            points=(0, 0, 0, 1, 0, 0, 0, 1, 0), indices=(0, 1, 2)):
    folder = root / 'scene'
    folder.mkdir()
    plan = root / 'plan'
    plan.mkdir()
    writer = GlbWriter({'version': '2.0', 'extras': {'mvmScopeNote': 'synthetic fixed vista fixture'}})
    pos = writer.floats(array('f', points), 'VEC3', bounds=True)
    indices = writer.indices(array('I', indices))
    writer.doc['materials'] = [{'alphaMode': alpha}]
    writer.doc['meshes'].append({'primitives': [{'attributes': {'POSITION': pos}, 'indices': indices, 'material': 0}]})
    placements = []
    for node, x in enumerate(translations):
        owner = 'Owner1' if duplicate_owner and node == 2 else f'Owner{node}'
        writer.doc['nodes'].append({'mesh': 0, 'matrix': [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, x, 0, 0, 1],
                                    'extras': {'mvmSourceMap': LEVEL, 'mvmSourceOwner': owner, 'mvmSourceComponent': 'Mesh',
                                               'mvmInstanceIndex': 0, 'mvmVariantId': 'variant'}})
        if not inactive_duplicate or node != 2:
            writer.doc['scenes'][0]['nodes'].append(node)
        placements.append(dict(level=LEVEL, owner=owner, component='Mesh', instance_index=0, variant_id='variant',
                               include=True, cls='art', rotation=[0, 0, 0, 1], translation=[x * 100, 0, 0], scale=[1, 1, 1]))
    data, _ = writer.encode()
    scene = folder / 'test-world.glb'
    scene.write_bytes(data)
    digest = hashlib.sha256(data).hexdigest()
    save(plan / 'placements.json', placements)
    save(folder / 'test-world.evidence.json', {'summary': {'leaves': len(placements), 'skipped_placements': {}}})
    (folder / 'uv.bin').write_bytes(b'')
    save(folder / 'test-world.lightmap-uv.json', {'SceneSha256': digest, 'Meshes': {},
                                                  'Uv': {'File': 'uv.bin', 'Floats': 0, 'Sha256': hashlib.sha256(b'').hexdigest()}})
    sidecar = folder / 'far-vistas.json'
    declaration = dict(schema='mapkit-far-vistas/1', scene_sha256=digest,
                       far_vistas=[dict(node=1, level=LEVEL, owner='Owner1', component='Mesh', instance=0)])
    save(sidecar, declaration)
    return scene, sidecar, declaration


class FarVistaTests(unittest.TestCase):
    def pack(self, root, scene, sidecar):
        out = root / 'pack'
        argv = ['make_map_pack.py', str(out), '--scene', str(scene), '--codename', 'Test', '--name', 'Test',
                '--far-vistas', str(sidecar)]
        with patch.object(sys, 'argv', argv):
            make_map_pack.main()
        return json.loads((out / 'map-manifest.json').read_bytes())

    def test_authorized_masked_vista_counts_in_scene_but_not_play_area(self):
        with tempfile.TemporaryDirectory() as temp, patch('mk_verify.run_scenecheck', return_value=None):
            root = Path(temp)
            scene, sidecar, declaration = fixture(root)
            self.assertIn('placed positions within +-1e6 cm (app bound)', verify(root, MAP)['failed'])
            report = verify(root, MAP, far_vistas=sidecar)
            self.assertFalse(report['failed'])
            manifest = self.pack(root, scene, sidecar)
            self.assertEqual(manifest['scene']['far_vistas'], declaration['far_vistas'])
            self.assertEqual(manifest['scene']['triangles_indexed'], 2)
            self.assertEqual(manifest['play_area']['max_cm'][0], 1100)

    def test_authorizing_one_node_does_not_expand_unlisted_node_bound(self):
        with tempfile.TemporaryDirectory() as temp, patch('mk_verify.run_scenecheck', return_value=None):
            root = Path(temp)
            _, sidecar, _ = fixture(root, translations=(0, 13_000, 12_000))
            self.assertTrue(verify(root, MAP, far_vistas=sidecar)['failed'])

    def test_invalid_exact_evidence_refuses_before_pack_creation(self):
        for change in ('scene_sha256', 'owner', 'bound', 'maximum', 'blend'):
            with self.subTest(change=change), tempfile.TemporaryDirectory() as temp:
                root = Path(temp)
                scene, sidecar, declaration = fixture(root, translations=(0, 15_000 if change == 'maximum' else 13_000),
                                                       alpha='BLEND' if change == 'blend' else 'MASK')
                if change == 'scene_sha256':
                    declaration['scene_sha256'] = '0' * 64
                elif change == 'owner':
                    declaration['far_vistas'][0]['owner'] = 'Wrong'
                elif change == 'bound':
                    declaration['far_vistas'][0]['limit_cm'] = 3_000_000
                save(sidecar, declaration)
                with self.assertRaises(ValueError):
                    self.pack(root, scene, sidecar)
                self.assertFalse((root / 'pack').exists())

    def test_duplicate_declared_source_tuple_is_rejected(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            scene, sidecar, declaration = fixture(root, translations=(0, 13_000, 14_000), duplicate_owner=True)
            declaration['far_vistas'].append(dict(declaration['far_vistas'][0], node=2))
            save(sidecar, declaration)
            with self.assertRaisesRegex(ValueError, 'duplicate declared far-vista source identity'):
                self.pack(root, scene, sidecar)
            self.assertFalse((root / 'pack').exists())

    def test_duplicate_source_tuple_on_inactive_raw_node_is_rejected(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            scene, sidecar, _ = fixture(root, translations=(0, 13_000, 14_000), duplicate_owner=True, inactive_duplicate=True)
            with self.assertRaisesRegex(ValueError, 'far-vista source identity is not unique'):
                self.pack(root, scene, sidecar)
            self.assertFalse((root / 'pack').exists())

    def test_unused_or_degenerate_far_vertex_does_not_authorize_node(self):
        for indices in ((0, 1, 2), (0, 1, 2, 0, 1, 3)):
            with self.subTest(indices=indices), tempfile.TemporaryDirectory() as temp:
                root = Path(temp)
                scene, sidecar, _ = fixture(root, translations=(0, 9_999), points=(0, 0, 0, 1, 0, 0, 0, 1, 0, 2, 0, 0),
                                             indices=indices)
                with self.assertRaisesRegex(ValueError, 'no renderable triangle beyond the ordinary world bound'):
                    self.pack(root, scene, sidecar)
                self.assertFalse((root / 'pack').exists())


if __name__ == '__main__':
    unittest.main()
