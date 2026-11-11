import hashlib
import json
import math
import struct
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from mk_assemble import build_scene, placement_matrix
from mk_common import logical
from mk_glb import Glb, GlbWriter, apply, gltf_node_to_ue, ue_to_gltf_node
from mk_verify import compare, compare_sample, verify


MAP = '/Game/Maps/Test/Test'
MESH = 'ShooterGame/Content/Maps/Test/SM_Test.uasset'
IDENTITY = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0]
POS = [0, 0, 0, 1, 0, 0, 0, 1, 1]
UV = [0, 0, 1, 0, 0, 1]


def fixture(root):
    source = root / 'source.glb'
    writer = GlbWriter({'version': '2.0'})
    normal = math.sqrt(.5)
    attributes = {'POSITION': writer.floats(POS, 'VEC3', bounds=True),
                  'NORMAL': writer.floats([0, -normal, normal] * 3, 'VEC3'),
                  'TEXCOORD_0': writer.floats(UV, 'VEC2'), 'TEXCOORD_1': writer.floats(UV, 'VEC2')}
    writer.doc['meshes'].append({'primitives': [{'attributes': attributes, 'indices': writer.indices([0, 1, 2])}]})
    writer.doc['nodes'].append({'mesh': 0})
    writer.doc['scenes'][0]['nodes'].append(0)
    source.write_bytes(writer.encode()[0])
    stock = dict(level='Test', owner='Stock', component='Mesh', instance_index=0, variant_id='v', include=True,
                 cls='art', mesh=MESH, materials=[None], rotation=[0, 0, 0, 1], translation=[100, -40, 20], scale=[1, 1, 1])
    rows = [stock]
    for i in range(2):
        row = dict(stock, owner='HISM', instance_index=i, instanced=True, scale=[2, 1, 1],
                   instance_matrix=[[normal, normal, 0, 0], [normal, -normal, 0, 0], [0, 0, 1, 0], [10 + i, 20, 30, 1]])
        rows.append(row)
    variant = dict(mesh=MESH, materials=[None], variant_id='v', triangles=1)
    index = {'glb': {logical(MESH).lower(): {'path': str(source), 'sha256': hashlib.sha256(source.read_bytes()).hexdigest()}}}
    census = {'Meshes': {MESH: {'Sections': [{'NumTriangles': 1, 'MaterialIndex': 0}], 'LightMapCoordinateIndex': 1}}}
    (root / 'plan').mkdir()
    (root / 'plan/placements.json').write_text(json.dumps(rows))
    (root / 'plan/variants.json').write_text(json.dumps([variant]))
    (root / 'census').mkdir()
    (root / 'census/census.json').write_text(json.dumps(census))
    summary = build_scene(root, 'Test', MAP, 'world', rows, census, {'v': variant}, index, 128, None, 'a', 'b')
    return rows, Path(summary['glb'])


class AffineBakeTests(unittest.TestCase):
    def test_shear_bakes_once_and_preserves_world_geometry_channels(self):
        with tempfile.TemporaryDirectory() as temp, patch('mk_verify.run_scenecheck', return_value=None):
            root = Path(temp)
            rows, path = fixture(root)
            g = Glb.read(path)
            self.assertEqual([n['mesh'] for n in g.doc['nodes']], [0, 1, 1])
            self.assertEqual(g.doc['nodes'][1]['matrix'][:12], IDENTITY)
            self.assertEqual(g.doc['nodes'][2]['matrix'][:12], IDENTITY)
            primitive = g.doc['meshes'][1]['primitives'][0]
            self.assertEqual(list(g.accessor(primitive['indices'])[2]), [0, 2, 1])
            self.assertEqual(list(g.accessor(primitive['attributes']['TEXCOORD_0'])[2]), UV)
            points = g.accessor(primitive['attributes']['POSITION'])[2]
            for row, node in zip(rows[1:], g.doc['nodes'][1:]):
                authored, _ = placement_matrix(row)
                placed = gltf_node_to_ue(node['matrix'])
                for start in range(0, len(POS), 3):
                    original = [100 * POS[start + j] for j in (0, 2, 1)]
                    baked = [100 * points[start + j] for j in (0, 2, 1)]
                    self.assertLess(math.dist(apply(authored, original), apply(placed, baked)), .0001)
            n = g.accessor(primitive['attributes']['NORMAL'])[2][:3]
            self.assertAlmostEqual(math.hypot(*n), 1)
            for start in (3, 6):
                self.assertAlmostEqual(sum(n[j] * (points[start + j] - points[j]) for j in range(3)), 0)
            ab = [points[6 + j] - points[j] for j in range(3)]
            ac = [points[3 + j] - points[j] for j in range(3)]
            face = [ab[j] * ac[k] - ab[k] * ac[j] for j, k in ((1, 2), (2, 0), (0, 1))]
            self.assertGreater(sum(a * b for a, b in zip(n, face)) / math.hypot(*face), .999)
            lightmap = json.loads((root / 'scene/test-world.lightmap-uv.json').read_bytes())
            self.assertEqual(lightmap['Meshes']['1'], lightmap['Meshes']['0'])
            self.assertFalse(verify(root, MAP)['failed'])

    def test_reference_comparison_accepts_baked_and_legacy_mirrored_shear(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            rows, baked = fixture(root)
            glb = Glb.read(baked)
            raw = GlbWriter(glb.doc['asset'])
            raw.doc.update(glb.doc)
            raw.bin = bytearray(glb.blob)
            for row, node in zip(rows[1:], raw.doc['nodes'][1:]):
                world, _ = placement_matrix(row)
                node.update(mesh=0, matrix=ue_to_gltf_node(world))
            legacy = root / 'legacy.glb'
            legacy.write_bytes(raw.encode()[0])

            for reference in (legacy, baked):
                with self.subTest(reference=reference.name):
                    result = compare(root, MAP, reference)
                    self.assertFalse(result['flagged_nodes'])
                    self.assertLess(result['max_basis_diff_cm'], .0001)
            sample = compare_sample(baked, Glb.read(legacy))
            self.assertEqual(sample['nodes_compared'], 3)
            self.assertLess(sample['max_position_diff_cm'], .0001)
            self.assertEqual(sample['max_uv0_diff'], 0)

            rows[0].update(include=False, cls='level-excluded', variant_id=None, translation=[150, -40, 20])
            (root / 'plan/placements.json').write_text(json.dumps(rows))
            self.assertEqual([row['node'] for row in compare(root, MAP, legacy)['flagged_nodes']], [0])

    def test_baked_geometry_mismatch_is_rejected_even_with_updated_scene_hash(self):
        with tempfile.TemporaryDirectory() as temp, patch('mk_verify.run_scenecheck', return_value=None):
            root = Path(temp)
            _, path = fixture(root)
            data = bytearray(path.read_bytes())
            g = Glb(bytes(data))
            primitive = g.doc['meshes'][g.doc['nodes'][1]['mesh']]['primitives'][0]
            acc = g.doc['accessors'][primitive['attributes']['POSITION']]
            view = g.doc['bufferViews'][acc['bufferView']]
            at = 28 + g.json_bytes + view['byteOffset']
            struct.pack_into('<f', data, at, struct.unpack_from('<f', data, at)[0] + .25)
            path.write_bytes(data)
            lightmap_path = root / 'scene/test-world.lightmap-uv.json'
            lightmap = json.loads(lightmap_path.read_bytes())
            lightmap['SceneSha256'] = hashlib.sha256(data).hexdigest()
            lightmap_path.write_text(json.dumps(lightmap))
            self.assertIn('baked affine geometry reproduces the native placement', verify(root, MAP)['failed'])
            self.assertEqual([row['node'] for row in compare(root, MAP, path)['flagged_nodes']], [1, 2])


if __name__ == '__main__':
    unittest.main()
