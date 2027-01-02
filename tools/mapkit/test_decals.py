import hashlib
import json
import math
import sys
import tempfile
import unittest
from array import array
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
import mk_decals  # noqa: E402
from mk_assemble import Materials  # noqa: E402
from mk_decals import add, box, bounds, clip, cut, inverse, look, marks, meet, stick  # noqa: E402
from mk_glb import Glb, GlbWriter, matmul, quat_matrix, ue_to_gltf_node  # noqa: E402

FLAT = dict(TranslationUECm=[0, 0, 0], RotationUEQuat=[0, 0, 0, 1], Scale3D=[1, 1, 1])


def wall(half=100, x=0, world=None):
    """A square wall across the throw, facing -X, with its light places from 0 to 1."""
    return dict(pos=array('f', [x, -half, -half, x, half, -half, x, half, half, x, -half, half]), nrm=array('f', [-1, 0, 0] * 4),
                lm=array('f', [0, 0, 1, 0, 1, 1, 0, 1]), idx=array('I', [0, 2, 1, 0, 3, 2]), world=world or quat_matrix([0, 0, 0, 1], [0, 0, 0], [1, 1, 1]))


def area(piece):
    pos, idx, total = piece[0], piece[4], 0
    for t in range(0, len(idx), 3):
        a, b, c = (pos[3 * i:3 * i + 3] for i in idx[t:t + 3])
        u, v = [q - p for p, q in zip(a, b)], [q - p for p, q in zip(a, c)]
        total += math.sqrt((u[1] * v[2] - u[2] * v[1]) ** 2 + (u[2] * v[0] - u[0] * v[2]) ** 2 + (u[0] * v[1] - u[1] * v[0]) ** 2) / 2
    return total


class Decals(unittest.TestCase):
    def mark(self, size=(20, 50, 25), surface=None, lift=.4, **transform):
        decal = box({**FLAT, **transform}, size)
        return cut(decal, inverse(decal), surface or wall(), lift)

    def test_the_mark_is_as_large_as_its_box_and_lies_before_the_wall(self):
        piece = self.mark()
        self.assertAlmostEqual(area(piece), 100 * 50, delta=.1)
        self.assertTrue(all(abs(x + .4) < 1e-4 for x in piece[0][0::3]))
        self.assertTrue(all(abs(x + 1) < 1e-6 for x in piece[1][0::3]))

    def test_picture_runs_across_z_and_y(self):
        pos, _, uv, _, _ = self.mark()
        for v in range(len(pos) // 3):
            self.assertAlmostEqual(uv[2 * v], pos[3 * v + 2] / 50 + .5, places=5)
            self.assertAlmostEqual(uv[2 * v + 1], pos[3 * v + 1] / 100 + .5, places=5)

    def test_light_place_is_the_one_of_the_wall(self):
        pos, _, _, lm, _ = self.mark()
        for v in range(len(pos) // 3):
            self.assertAlmostEqual(lm[2 * v], pos[3 * v + 1] / 200 + .5, places=5)
            self.assertAlmostEqual(lm[2 * v + 1], pos[3 * v + 2] / 200 + .5, places=5)

    def test_triangles_face_as_the_wall_does_also_when_it_is_mirrored(self):
        for world in (None, quat_matrix([0, 0, 0, 1], [0, 0, 0], [1, -1, 1])):
            surface = wall(world=world)
            pos, _, _, _, idx = self.mark(surface=surface)
            a, b, c = (pos[3 * i:3 * i + 3] for i in idx[:3])
            u, v = [q - p for p, q in zip(a, b)], [q - p for p, q in zip(a, c)]
            self.assertLess(u[1] * v[2] - u[2] * v[1], 0)
            self.assertTrue(all(abs(x + .4) < 1e-4 for x in pos[0::3]))

    def test_moved_turned_and_scaled(self):
        half = math.sqrt(.5)
        # The wall stands turned a quarter at (300, 40, 0) and twice as large; so does the mark.
        world = quat_matrix([0, 0, half, half], [300, 40, 0], [2, 2, 2])
        piece = self.mark(surface=wall(world=world), TranslationUECm=[300, 40, 0], RotationUEQuat=[0, 0, half, half], Scale3D=[1, 2, 1])
        self.assertAlmostEqual(area(piece), 200 * 50, delta=.5)
        self.assertTrue(all(abs(y - 39.6) < 1e-3 for y in piece[0][1::3]))

    def test_what_lies_outside_or_along_the_throw_gets_nothing(self):
        self.assertIsNone(self.mark(surface=wall(x=21)))
        floor = dict(wall(), pos=array('f', [-90, -90, 0, 90, -90, 0, 90, 90, 0, -90, 90, 0]), nrm=array('f', [0, 0, 1] * 4))
        self.assertIsNone(self.mark(surface=floor))

    def test_flush_boundary_surface_is_kept_within_epsilon(self):
        piece = self.mark(surface=wall(x=20.001))
        self.assertIsNotNone(piece)
        self.assertAlmostEqual(area(piece), 100 * 50, delta=.1)

    def test_whole_triangles_share_their_corners(self):
        piece = self.mark(size=(20, 200, 200))
        self.assertEqual((len(piece[0]) // 3, len(piece[4])), (4, 6))

    def test_a_wall_without_normals_or_light(self):
        surface = dict(wall(), nrm=None, lm=None)
        piece = self.mark(surface=surface)
        self.assertIsNone(piece[3])
        self.assertAlmostEqual(area(piece), 5000, delta=.1)

    def test_box_without_volume_and_meeting_boxes(self):
        self.assertIsNone(inverse(box(FLAT, (0, 10, 10))))
        a, b = bounds(box(FLAT, (10, 10, 10))), bounds(box({**FLAT, 'TranslationUECm': [25, 0, 0]}, (10, 10, 10)))
        self.assertFalse(meet(a, b))
        self.assertTrue(meet(a, bounds(box({**FLAT, 'TranslationUECm': [15, 0, 0]}, (10, 10, 10)))))

    def test_inverse(self):
        m = quat_matrix([0, 0, math.sin(.3), math.cos(.3)], [5, -3, 9], [2, 3, .5])
        for r, row in enumerate(matmul(m, inverse(m))):
            for c, value in enumerate(row):
                self.assertAlmostEqual(value, float(r == c), places=6)

    def test_clip_keeps_what_is_inside(self):
        self.assertEqual(len(clip([(-2, 0, 0), (2, 0, 0), (0, 0, .5)])), 5)
        self.assertEqual(clip([(2, 0, 0), (3, 0, 0), (2, 1, 0)]), [])


def scene(alpha='OPAQUE', place=(500, 200, 100)):
    """A made-up scene of one wall 2 m wide and high across X, front towards -X, with its light places."""
    w = GlbWriter(dict(version='2.0'))
    w.doc['materials'] += [dict(name='wall', alphaMode=alpha), dict(name='mark', alphaMode='BLEND')]
    surface = wall()
    metres = array('f', [v for k in range(4) for v in (surface['pos'][3 * k] / 100, surface['pos'][3 * k + 2] / 100, surface['pos'][3 * k + 1] / 100)])
    attributes = dict(POSITION=w.floats(metres, 'VEC3', bounds=True), NORMAL=w.floats([-1, 0, 0] * 4, 'VEC3'), TEXCOORD_0=w.floats([0, 0] * 4, 'VEC2'))
    w.doc['meshes'].append(dict(name='wall', primitives=[dict(attributes=attributes, indices=w.indices(surface['idx']), material=0, mode=4)]))
    w.doc['nodes'].append(dict(name='Wall_1', mesh=0, matrix=ue_to_gltf_node(quat_matrix([0, 0, 0, 1], list(place), [1, 1, 1])),
                               extras=dict(mvmSourceMap='L', mvmSourceOwner='Wall_1', mvmSourceComponent='C', mvmInstanceIndex=0, mvmVariantId='v')))
    w.doc['scenes'][0]['nodes'].append(0)
    return w, [dict(node=0, map_package='L', owner='Wall_1', component='C', instance_index=0, variant_id='v', materials=['m'])], array('f', surface['lm']), {'0': [[0, 0, 4]]}


class Sticking(unittest.TestCase):
    def mark(self, name='Sign_1', order=0, place=(500, 200, 100), size=(20, 50, 25)):
        return dict(name=name, order=order, material=1, box=box({**FLAT, 'TranslationUECm': list(place)}, size))

    def test_a_mark_is_a_node_of_its_own_with_the_owner_and_light_of_its_wall(self):
        w, placements, floats, index = scene()
        rows, left = stick(w, [self.mark()], placements, floats, index)
        self.assertEqual((len(rows), left), (1, {}))
        data, _ = w.encode()
        g = Glb(data)
        node, mesh = g.doc['nodes'][1], g.doc['meshes'][1]
        self.assertEqual((node['extras']['mvmSourceOwner'], node['extras']['mvmMark'], rows[0]['node'], mesh['primitives'][0]['material']), ('Wall_1', 'Sign_1', 1, 1))
        _, _, pos = g.accessor(mesh['primitives'][0]['attributes']['POSITION'])
        at = node['matrix'][12:15]
        xs = [at[0] + v for v in pos[0::3]]
        self.assertTrue(all(abs(x - 4.996) < 1e-5 for x in xs))
        self.assertAlmostEqual(max(at[1] + v for v in pos[1::3]), 1.25, places=5)   # up: 100 cm + 25 cm
        self.assertAlmostEqual(max(at[2] + v for v in pos[2::3]), 2.5, places=5)    # along the wall: 200 cm + 50 cm
        (prim, off, count), = index['1']
        self.assertEqual((prim, off, count), (0, 8, len(pos) // 3))
        self.assertAlmostEqual(max(floats[off:off + 2 * count][0::2]), .75, places=5)

    def test_order_and_what_is_left_out(self):
        w, placements, floats, index = scene()
        rows, left = stick(w, [self.mark('Top', 5), self.mark('Below', 1), self.mark('Air', 0, (0, 0, 900)), self.mark('Flat', 0, size=(0, 1, 1))], placements, floats, index)
        self.assertEqual([r['mark'] for r in rows], ['Below', 'Top'])
        self.assertEqual(left, {'nothing solid inside its box': 1, 'a box without volume': 1})

    def test_nothing_lies_on_glass(self):
        w, placements, floats, index = scene('BLEND')
        self.assertEqual(stick(w, [self.mark()], placements, floats, index), ([], {'nothing solid inside its box': 1}))

    def test_solid_surface_without_normals_receives_marks(self):
        w, placements, floats, index = scene('OPAQUE')
        del w.doc['meshes'][0]['primitives'][0]['attributes']['NORMAL']
        rows, left = stick(w, [self.mark()], placements, floats, index)
        self.assertEqual((len(rows), left), (1, {}))



MASTERS = 'ShooterGame/Content/Made/'


class Looks(unittest.TestCase):
    """Materials and pictures of a made-up map, as the exporter leaves them."""

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.index = dict(glb={}, json={}, png={}, props={}, failed={}, passed=set())
        for name, blend in (('Stain_MAT', 'BLEND_Translucent'), ('Light_MAT', 'BLEND_Emissive'), ('Wall_MAT', 'BLEND_Opaque')):
            self.put('props', name, dict(Type='Material', Name=name, Properties=dict(BlendMode='EBlendMode::' + blend, **({} if name == 'Wall_MAT' else dict(MaterialDomain='EMaterialDomain::MD_DeferredDecal')))))

    def put(self, kind, name, document):
        path = self.root / f'{name}.{kind}'
        path.write_text(json.dumps(document), encoding='utf-8')
        self.index[kind][(MASTERS + name).lower()] = dict(path=str(path), sha256='0' * 64)

    def material(self, name, textures, master='Stain_MAT', **colours):
        self.put('props', name, dict(Type='MaterialInstanceConstant', Name=name, Properties=dict(Parent=dict(ObjectPath=f'/Game/Made/{master}.0'))))
        self.put('json', name, dict(Textures={k: f'/Game/Made/{v}.{v}' for k, v in textures.items()}, TextureSrgb={k: False for k in textures}, Parameters=dict(Colors={k: dict(zip('RGBA', v)) for k, v in colours.items()})))
        for v in textures.values():
            self.index['png'].setdefault((MASTERS + v).lower(), dict(path=v + '.png'))
        return look(MASTERS + name + '.uasset', self.index, Materials(self.index))

    def test_a_channel_of_a_shared_mask_is_the_one_in_the_name(self):
        for name, channel in (('Dirt_M3_G_MI', 'G'), ('Dirt_M5_WallB_MI1', 'B'), ('Paint_M3_R', 'R'), ('Dirt_M2_B_Damage_MI', 'B'), ('Dirt_M3_A_MI', 'A'), ('Paint_AB_B_MI', 'B')):
            picture, why = self.material(name, dict(RGBA='Dirt_RGB'), color=(.2, .1, 0, .7))
            self.assertEqual((why, picture['mask'], picture['colour'], picture['notes']), (None, dict(png='Dirt_RGB.png', channel=channel, srgb=False), None, []))
            self.assertEqual((picture['tint'], picture['strength']), ([.2, .1, 0], .7))
        picture, _ = self.material('Paint_WallDog_MI', dict(RGBA='Dirt_RGB'), color=(1, 1, 1, 1))
        self.assertEqual((picture['mask']['channel'], len(picture['notes'])), ('R', 1))

    def test_a_sign_is_drawn_with_its_own_picture(self):
        picture, why = self.material('Sign_MI', dict(Diffuse='Sign_DF', PM_Diffuse='Sign_DF'))
        self.assertEqual((why, picture['colour'], picture['mask'], picture['tint'], picture['strength']), (None, 'Sign_DF.png', None, [1, 1, 1], 1))

    def test_what_cannot_be_drawn_says_why(self):
        self.assertEqual(self.material('Glow_R_MI', dict(RGBA='Dirt_RGB'), 'Light_MAT')[1], 'it only adds or takes light')
        self.assertIn('no mark', self.material('Brick_MI', dict(Diffuse='Sign_DF'), 'Wall_MAT')[1])
        self.assertEqual(self.material('Bump_MI', dict(Normal='Bump_NM'))[1], 'its picture was not exported')
        self.assertEqual(look(MASTERS + 'Gone_MI.uasset', self.index, Materials(self.index))[1], 'its material could not be read')

    def test_the_stage_and_the_scene(self):
        self.material('Dirt_G_MI', dict(RGBA='Dirt_RGB'), color=(1, 1, 1, 1))
        self.material('Glow_R_MI', dict(RGBA='Dirt_RGB'), 'Light_MAT')
        row = lambda owner, material, **more: dict(Owner=owner, Export='Decal', OwnerFlags={}, Transform={**FLAT, 'TranslationUECm': [500, 200, 100]},
                                                   Decal=dict(Material=MASTERS + material + '.uasset', SizeUECm=[20, 50, 25], **more))
        dump = dict(Map='/Game/Maps/Test/Test', Levels=[dict(Level='L', Components=[row('Dirt_1', 'Dirt_G_MI'), row('Glow_1', 'Glow_R_MI'), row('Gone_1', 'Dirt_G_MI', Visible=False)]),
                                                        dict(Level='Unused', Components=[row('Dirt_2', 'Dirt_G_MI')])])
        (self.root / 'census').mkdir()
        (self.root / 'census' / 'census.json').write_text(json.dumps(dict(Levels=[dict(Package='L'), dict(Package='Unused')])), encoding='utf-8')

        def pictures(command, items, work, tag):
            (work / 'made.png').write_bytes(b'a picture')
            return {i['key']: dict(Dst=str(work / 'made.png'), Sha256=hashlib.sha256(b'a picture').hexdigest(), Size=[8, 4], MeanCover=.5, MostCover=200) for i in items}
        (self.root / 'marks').mkdir()
        with patch('mk_decals.listing', return_value=dump), patch('mk_plan.classify_levels', return_value=[('L', 'art', True, ''), ('Unused', 'old', False, '')]), \
                patch('mk_backdrop.run_job'), patch('mk_backdrop.index_folder', side_effect=lambda folder, index: index.update(self.index)), patch('mk_materials.textool', side_effect=pictures):
            document = marks(self.root, '/Game/Maps/Test/Test')
        self.assertEqual([m['name'] for m in document['marks']], ['Dirt_1 / Decal'])
        self.assertEqual(document['left_out'], {'not shown': 1, 'without a readable picture': 1})
        self.assertEqual((mk_decals.ready(self.root), mk_decals.pixels(document), mk_decals.pixels(None)), (document, 32, 0))
        w, placements, floats, index = scene()
        rows, left = add(w, document, placements, floats, index)
        material = w.doc['materials'][w.doc['meshes'][1]['primitives'][0]['material']]
        self.assertEqual((len(rows), left, material['alphaMode'], material['extras']['mvmDecal']), (1, document['left_out'], 'BLEND', True))
        self.assertNotIn('mvmSourceMaterial', material['extras'])
        self.assertEqual(add(w, None, placements, floats, index), ([], {}))


if __name__ == '__main__':
    unittest.main()
