import json
import math
import struct
import tempfile
import unittest
from array import array
from pathlib import Path
from unittest.mock import patch

from mk_assemble import MeshSource, build_scene
from mk_common import logical
from mk_glb import Glb, GlbWriter, apply, gltf_node_to_ue
from mk_verify import verify

PNG = b'\x89PNG\r\n\x1a\n\0\0\0\rIHDR' + struct.pack('>IIBBBBBI', 4, 4, 8, 2, 0, 0, 0, 0)


class MeshOriginTests(unittest.TestCase):
    origin = [100000000, 0, 0]
    mesh = 'ShooterGame/Content/Maps/Test/SM_Test.uasset'
    census_mesh = {'Sections': [{'NumTriangles': 1, 'MaterialIndex': 0}], 'LightMapCoordinateIndex': 1}
    map = '/Game/Maps/Test/Test'

    def source(self, path, marker=True, translation=None, include_uv1=True):
        writer = GlbWriter({'version': '2.0'})
        attributes = {
            'POSITION': writer.floats(array('f', [0, 0, 0, .01, 0, 0, 0, .01, 0]), 'VEC3', bounds=True),
            'TEXCOORD_0': writer.floats(array('f', [0, 0, 1, 0, 0, 1]), 'VEC2'),
        }
        if include_uv1:
            attributes['TEXCOORD_1'] = writer.floats(array('f', [.25, .25, .75, .25, .25, .75]), 'VEC2')
        indices = writer.indices(array('I', [0, 1, 2]))
        writer.doc['meshes'].append({'primitives': [{'attributes': attributes, 'indices': indices}]})
        node = {'mesh': 0}
        if marker:
            node['extras'] = {'mvmMeshOriginUECm': self.origin}
        if translation is not None:
            node['translation'] = translation
        writer.doc['nodes'].append(node)
        writer.doc['scenes'][0]['nodes'].append(0)
        path.write_bytes(writer.encode()[0])

    def test_assembly_preserves_authored_placement_and_vertex_channels(self):
        with tempfile.TemporaryDirectory() as temp, patch('mk_verify.run_scenecheck', return_value=None):
            folder = Path(temp)
            source = folder / 'source.glb'
            self.source(source, translation=[1000000, 0, 0])
            p = dict(level='Test', owner='Owner', component='Component', instance_index=0, variant_id='variant',
                     include=True, cls='art', mesh=self.mesh, materials=[None],
                     rotation=[0, 0, math.sqrt(.5), math.sqrt(.5)], translation=[100, -40, 20], scale=[2, 3, 1],
                     instanced=True, instance_matrix=[[-1, 0, 0, 0], [0, 1, 0, 0], [0, 0, 1, 0], [100000010, 20, 30, 1]])
            variant = dict(mesh=self.mesh, materials=[None])
            key = logical(self.mesh).lower()
            index = {'glb': {key: {'path': str(source), 'sha256': 'f' * 64}}}
            census = {'Meshes': {self.mesh: self.census_mesh}}
            (folder / 'plan').mkdir()
            (folder / 'plan/placements.json').write_text(json.dumps([p]))
            summary = build_scene(folder, 'Test', self.map, 'world', [p], census, {'variant': variant}, index, 128, None, 'a', 'b')
            self.assertEqual(summary['triangles'], 1)
            result = Glb.read(summary['glb'])
            node = result.doc['nodes'][0]
            self.assertEqual(node['extras']['mvmMeshOriginUECm'], self.origin)
            matrix = gltf_node_to_ue(node['matrix'])
            primitive = result.doc['meshes'][0]['primitives'][0]
            coords = result.accessor(primitive['attributes']['POSITION'])[2]
            for i, expected in enumerate(((40, -20, 50), (40, -22, 50), (40, -20, 51))):
                x, y, z = coords[i * 3:i * 3 + 3]
                for a, b in zip(apply(matrix, (x * 100, z * 100, y * 100)), expected):
                    self.assertAlmostEqual(a, b, places=5)
            self.assertEqual(list(result.accessor(primitive['indices'])[2]), [0, 1, 2])
            self.assertEqual(list(result.accessor(primitive['attributes']['TEXCOORD_0'])[2]), [0, 0, 1, 0, 0, 1])
            uv = array('f')
            uv.frombytes((folder / 'scene/test-world.lightmap-uv.bin').read_bytes())
            self.assertEqual(list(uv), [.25, .25, .75, .25, .25, .75])
            evidence = json.loads((folder / 'scene/test-world.evidence.json').read_bytes())
            authored = evidence['placements'][0]['world_origin_ue_cm']
            self.assertAlmostEqual(authored[1], 200000000 - 20, places=5)
            self.assertFalse(verify(folder, self.map)['failed'])

    def test_native_uv1_is_shared_only_by_resolved_alpha_composite_variants(self):
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp)
            source = folder / 'source.glb'
            missing = folder / 'missing.glb'
            self.source(source, translation=[1000000, 0, 0])
            self.source(missing, marker=False, include_uv1=False)
            missing_mesh = self.mesh.replace('SM_Test', 'SM_NoUv1')
            index = {'glb': {}, 'json': {}, 'props': {}, 'png': {}}
            for package, path in ((self.mesh, source), (missing_mesh, missing)):
                index['glb'][logical(package).lower()] = {'path': str(path), 'sha256': 'f' * 64}

            def material(name, blend, parent=None, coloured=True):
                package = 'ShooterGame/Content/Maps/Test/' + name + '.uasset'
                props = {'BlendMode': 'EBlendMode::' + blend}
                if parent:
                    props = {'Parent': {'ObjectPath': parent},
                             'BasePropertyOverrides': {'bOverride_BlendMode': True, **props}}
                raw = folder / (name + '.properties.json')
                raw.write_text(json.dumps({'Type': 'MaterialInstanceConstant' if parent else 'Material', 'Properties': props}))
                summary = folder / (name + '.json')
                summary.write_text(json.dumps({'Parameters': {'Colors': {'DiffuseColor': {'R': 0, 'G': 0, 'B': 1}}}} if coloured else {}))
                key = logical(package).lower()
                index['props'][key] = {'path': str(raw)}
                index['json'][key] = {'path': str(summary)}
                return package

            opaque = material('Opaque', 'BLEND_Opaque')
            composite = material('Composite', 'BLEND_AlphaComposite')
            switched_on = material('CompositeOverride', 'BLEND_AlphaComposite', '/Game/Maps/Test/Opaque.0')
            switched_off = material('OpaqueOverride', 'BLEND_Opaque', '/Game/Maps/Test/Composite.0')
            hologram = material('Hologram', 'BLEND_AlphaComposite', coloured=False)
            variants, placements = {}, []
            for name, mesh, package in (('opaque', self.mesh, opaque), ('alpha', self.mesh, composite),
                                         ('override-on', self.mesh, switched_on), ('override-off', self.mesh, switched_off),
                                         ('missing', missing_mesh, composite), ('hologram', self.mesh, hologram)):
                variants[name] = dict(mesh=mesh, materials=[package])
                placements.append(dict(level='Test', owner=name, component='Mesh', instance_index=0, variant_id=name,
                                       include=True, cls='art', mesh=mesh, materials=[package], rotation=[0, 0, 0, 1],
                                       translation=[-self.origin[0], 0, 0] if mesh == self.mesh else [0, 0, 0], scale=[1, 1, 1]))
            census = {'Meshes': {mesh: self.census_mesh for mesh in (self.mesh, missing_mesh)}}
            built = build_scene(folder, 'Test', self.map, 'world', placements, census, variants, index, 128, None, 'a', 'b')
            result = Glb.read(built['glb'])
            self.assertNotIn('Hologram', [m['name'] for m in result.doc['materials']])  # left out, never a grey plate
            prims = [result.doc['meshes'][node['mesh']]['primitives'][0] for node in result.doc['nodes']]
            self.assertEqual(['TEXCOORD_1' in p['attributes'] for p in prims], [False, True, True, False, False])
            self.assertEqual(prims[1]['attributes']['TEXCOORD_1'], prims[2]['attributes']['TEXCOORD_1'])
            self.assertEqual(len({p['attributes']['POSITION'] for p in prims[:4]}), 1)
            original = Glb.read(source)
            original_uv1 = original.doc['meshes'][0]['primitives'][0]['attributes']['TEXCOORD_1']
            uv_bytes = original.accessor(original_uv1)[2].tobytes()
            self.assertEqual(result.accessor(prims[1]['attributes']['TEXCOORD_1'])[2].tobytes(), uv_bytes)
            self.assertEqual((folder / 'scene/test-world.lightmap-uv.bin').read_bytes(), uv_bytes)
            self.assertEqual(result.doc['nodes'][1]['extras']['mvmMeshOriginUECm'], self.origin)

    def test_see_through_surfaces_with_a_solid_picture(self):
        """A window whose picture has no see-through part takes the halfway value of its material; a hologram whose picture is only a pattern is left out."""
        def shrink(jobs, _):
            for _, dst, _ in jobs:
                Path(dst).parent.mkdir(parents=True, exist_ok=True)
                Path(dst).write_bytes(PNG)
            return {dst: dict(dst=dst, sha256='a' * 64, src_w=4, src_h=4, w=4, h=4, alpha_min=255) for _, dst, _ in jobs}
        with tempfile.TemporaryDirectory() as temp, patch('mk_assemble.resize_images', shrink):
            folder = Path(temp)
            source = folder / 'source.glb'
            self.source(source, translation=[1000000, 0, 0])
            picture = folder / 'Pattern_DF.png'
            picture.write_bytes(PNG)
            index = {'glb': {logical(self.mesh).lower(): {'path': str(source), 'sha256': 'f' * 64}}, 'json': {}, 'props': {},
                     'png': {'shootergame/content/maps/test/pattern_df': {'path': str(picture), 'sha256': 'b' * 64, 'width': 4, 'height': 4}}}
            variants, placements = {}, []
            for name, blend, scalars in (('Window', 2, dict(Opacity_Near=.2, Opacity_Far=.6, Opacity_Near_Max=100)), ('Hologram', 5, {})):
                package = 'ShooterGame/Content/Maps/Test/' + name + '.uasset'
                path = folder / (name + '.json')
                path.write_text(json.dumps(dict(Textures=dict(PM_Diffuse='/Game/Maps/Test/Pattern_DF.Pattern_DF'), Parameters=dict(BlendMode=blend, Scalars=scalars))))
                index['json'][logical(package).lower()] = {'path': str(path)}
                variants[name] = dict(mesh=self.mesh, materials=[package])
                placements.append(dict(level='Test', owner=name, component='Mesh', instance_index=0, variant_id=name, include=True, cls='art', mesh=self.mesh,
                                       materials=[package], rotation=[0, 0, 0, 1], translation=[-self.origin[0], 0, 0], scale=[1, 1, 1]))
            built = build_scene(folder, 'Test', self.map, 'world', placements, {'Meshes': {self.mesh: self.census_mesh}}, variants, index, 128, None, 'a', 'b')
            made = Glb.read(built['glb']).doc['materials']
            self.assertEqual([(m['name'], m['alphaMode'], round(m['pbrMetallicRoughness']['baseColorFactor'][3], 6)) for m in made], [('Window', 'BLEND', .4)])

    def test_plain_mesh_works_and_unmarked_or_mismatched_translation_refuses(self):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / 'source.glb'
            self.source(path, marker=False)
            self.assertEqual(MeshSource(path, self.census_mesh).prims[0]['triangles'], 1)
            self.source(path, marker=False, translation=[1, 0, 0])
            with self.assertRaises(ValueError):
                MeshSource(path, self.census_mesh)
            self.source(path, translation=[1, 0, 0])
            with self.assertRaises(ValueError):
                MeshSource(path, self.census_mesh)


if __name__ == '__main__':
    unittest.main()
