import contextlib
import hashlib
import io
import json
import struct
import sys
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

import mk_verify
from mapkit import require_verified

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from replaykit import make_map_pack


class CountedIndices:
    """Supply a synthetic index count without allocating millions of values."""

    def __init__(self, triangles):
        self.count = triangles * 3

    def __len__(self):
        return self.count

    def __iter__(self):
        return iter((0, 1, 2))


class SceneTriangleBudgetTests(unittest.TestCase):
    def scene(self, root, triangles, include_placement=True):
        folder = root / 'scene'
        folder.mkdir()
        plan = root / 'plan'
        plan.mkdir()
        indices = CountedIndices(triangles)
        document = {
            'asset': {'version': '2.0', 'extras': {'mvmScopeNote': 'synthetic budget fixture'}},
            'meshes': [{'primitives': [{'attributes': {'POSITION': 0}, 'indices': 1}]}],
            'accessors': [{'count': 3, 'min': [0, 0, 0], 'max': [1, 1, 0]}, {'count': len(indices)}],
            'nodes': [{'mesh': 0, 'matrix': [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1],
                       'extras': {'mvmSourceMap': 'Test', 'mvmSourceOwner': 'Owner', 'mvmSourceComponent': 'Component',
                                  'mvmInstanceIndex': 0, 'mvmVariantId': 'variant'}}],
            'scenes': [{'nodes': [0]}],
        }
        data = json.dumps(document).encode()
        data += b' ' * (-len(data) % 4)
        binary = struct.pack('<IIIII', 0x46546C67, 2, len(data) + 20, len(data), 0x4e4f534a) + data
        glb = folder / 'test-world.glb'
        glb.write_bytes(binary)
        placement = dict(level='Test', owner='Owner', component='Component', instance_index=0, variant_id='variant',
                         include=True, cls='art', rotation=[0, 0, 0, 1], translation=[0, 0, 0], scale=[1, 1, 1])
        (plan / 'placements.json').write_text(json.dumps([placement] if include_placement else []))
        (folder / 'test-world.evidence.json').write_text(json.dumps({'summary': {'leaves': 1, 'skipped_placements': {}}}))
        (folder / 'uv.bin').write_bytes(b'')
        (folder / 'test-world.lightmap-uv.json').write_text(json.dumps({
            'SceneSha256': hashlib.sha256(binary).hexdigest(), 'Meshes': {},
            'Uv': {'File': 'uv.bin', 'Floats': 0, 'Sha256': hashlib.sha256(b'').hexdigest()},
        }))
        reader = SimpleNamespace(doc=document, json_bytes=len(data), accessor=lambda _: (None, None, indices))
        with patch.object(mk_verify, 'Glb', return_value=reader), patch.object(mk_verify, 'run_scenecheck', return_value=None):
            return glb, mk_verify.verify(root, '/Game/Maps/Test/Test')

    def test_verification_and_manifest_share_measured_cap(self):
        for triangles, cap in ((3_200_000, 3_200_000), (3_200_001, 3_300_000), (4_257_667, 4_300_000),
                               (4_300_000, 4_300_000), (7_999_999, 8_000_000), (8_000_000, 8_000_000),
                               (8_000_001, None)):
            with self.subTest(triangles=triangles), tempfile.TemporaryDirectory() as temp, contextlib.redirect_stdout(io.StringIO()):
                root = Path(temp)
                glb, report = self.scene(root, triangles)
                if cap is None:
                    with self.assertRaises(SystemExit):
                        require_verified(report, 'geometry')
                else:
                    require_verified(report, 'geometry')
                budget = report['triangle_budget']
                self.assertEqual(budget, dict(indexed=triangles, default_cap=3_200_000, scene_cap=cap,
                                              hard_cap=8_000_000, fits=cap is not None))
                target = root / 'pack'
                argv = ['make_map_pack.py', str(target), '--scene', str(glb), '--codename', 'Test', '--name', 'Test']
                with patch.object(sys, 'argv', argv):
                    if cap is None:
                        with self.assertRaisesRegex(SystemExit, 'at most 8,000,000'):
                            make_map_pack.main()
                        self.assertFalse((target / 'map-manifest.json').exists())
                    else:
                        make_map_pack.main()
                        packed = json.loads((target / 'map-manifest.json').read_text())['scene']
                        self.assertEqual((packed['triangles_indexed'], packed['triangle_cap']), (triangles, cap))

    def test_unmatched_node_still_counts_but_refuses_scene(self):
        with tempfile.TemporaryDirectory() as temp, contextlib.redirect_stdout(io.StringIO()):
            _, report = self.scene(Path(temp), 4_257_667, include_placement=False)
        self.assertEqual(report['triangles'], 4_257_667)
        self.assertEqual(report['triangle_budget']['scene_cap'], 4_300_000)
        self.assertIn('every node maps to an included plan placement with the same variant', report['failed'])
        with self.assertRaises(SystemExit):
            require_verified(report, 'geometry')


if __name__ == '__main__':
    unittest.main()
