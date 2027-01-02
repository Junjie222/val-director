"""Made-up data: light sheets and water with the shader of their material, from the placement to the map pack."""
import base64
import json
import struct
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent))
import mk_objects  # noqa: E402
import mk_plan  # noqa: E402
import mk_surfaces  # noqa: E402
import package_generated_map as package  # noqa: E402
from mk_common import sha256  # noqa: E402
from mk_glb import Glb, GlbWriter  # noqa: E402
from test_map_objects import ART, EXTRA, GAME, MAP, OLD, PLAY, part  # noqa: E402

SHEET, POOL, BASE, DEEP, OTHER, ODD = (GAME + 'Props/VFX/' + n for n in ('SM_Sheet', 'SM_Water', 'M_Glow', 'MI_Glow_Deep', 'MI_Water', 'M_Odd'))
BARRIER_MESH, BLOCKER_MESH, BOX_MESH = (GAME + 'VFX/Barrier/Meshes/' + n for n in ('SM_Barrier', 'SM_Barrier_Back_VisionBlocker', 'SuperGrid_BoxCentered'))
BARRIER_MAT, BLOCKER_MAT, BLOCKER_MASKED_MAT = (GAME + 'VFX/Barrier/Mats/' + n for n in ('MI_Barrier_Front', '0_Barrier_VisionBlocker', '0_Barrier_VisionBlocker_Masked'))
BARRIERS_LEVEL = GAME + 'Maps/Canyon/Canyon_Barriers.umap'
PICTURE, SECOND = GAME + 'Props/VFX/T_Ripple', GAME + 'Props/VFX/T_Foam'
VERTEX = '''
// Input signature:
// ATTRIBUTE                0   xyzw        0     NONE   float   xyz
// Output signature:
// TEXCOORD                 0   xyzw        0     NONE   float   xyzw
// SV_Position              0   xyzw        1      POS   float   xyzw
vs_5_0
dcl_constantbuffer CB0[4], immediateIndexed
dcl_constantbuffer CB1[41], immediateIndexed
dcl_input v0.xyz
dcl_output o0.xyzw
mul o1.xyzw, v0.xyzx, cb0[%d].xyzw
mov o0.xyzw, cb1[39].xyzw
ret
'''
PIXEL = '''
// Input signature:
// TEXCOORD                 0   xyzw        0     NONE   float   xyzw
// Output signature:
// SV_Target                0   xyzw        0   TARGET   float   xyzw
ps_5_0
dcl_constantbuffer CB2[1], immediateIndexed
dcl_sampler s0, mode_default
dcl_resource_texture2d (float,float,float,float) t0
dcl_input_ps linear v0.xy
dcl_output o0.xyzw
dcl_temps 1
sample_indexable(texture2d)(float,float,float,float) r0.xyzw, v0.xyxx, t0.xyzw, s0
mul o0.xyzw, r0.xyzw, cb2[0].xyzw
ret
'''


def table(buffer, place, sampler):
    """The compiled shader's list for one picture and one sampler of one buffer."""
    def numbers(*values):
        return struct.pack('<%dI' % (len(values) + 1), len(values), *values)
    start, end = [0] * buffer + [buffer + 1], 0xffffffff
    return (struct.pack('<I', 0) + numbers() + numbers(*start, buffer << 24 | sampler << 8, end) + numbers() + numbers() + numbers(*start, buffer << 24 | place << 8, end)).hex()


def drawn(row=0, sampler=1):
    info = dict(Name='Ripple', Association='GlobalParameter')
    return dict(Quality='High', Vertex=dict(Buffers=[dict(Slot=0, Name='View'), dict(Slot=1, Name='Primitive')], Resources=table(0, 0, 0), Text=VERTEX % row),
                Pixel=dict(Buffers=[dict(Slot=2, Name='Material')], Resources=table(2, 0, sampler), Text=PIXEL),
                Values=dict(UniformPreshaderData=dict(Data=base64.b64encode(bytes([3, 0, 0])).decode()), UniformPreshaders=[dict(OpcodeOffset=0, OpcodeSize=3, FieldIndex=0, NumFields=1)],
                            UniformPreshaderFields=[dict(BufferOffset=0, ComponentIndex=0, Type='Float4')], UniformPreshaderBufferSize=1,
                            UniformNumericParameters=[dict(ParameterType='Vector', ParameterInfo=dict(Name='Tint'), Value=dict(R=1, G=1, B=1, A=1))],
                            UniformTextureParameters=[[dict(TextureIndex=0, ParameterInfo=info)], [], []], UniformBufferLayoutInitializer=dict(Resources=[{}] * 4)))


def game(p):
    return '/Game/' + p[len(GAME):] + '.0'


def named(name, value):
    return dict(ParameterInfo=dict(Name=name, Association='EMaterialParameterAssociation::GlobalParameter'), ParameterValue=value)


def material(package, parent=None, own=None, shader=None, why=None, **more):
    return dict(Package=package + '.uasset', Class='MaterialInstanceConstant' if parent else 'Material', Parent=parent and parent + '.uasset', Object=dict(Properties=own or {}, **more), Drawn=shader, NotDrawn=why)


def materials(row=0, sampler=1):
    return [material(BASE, own=dict(BlendMode='EBlendMode::BLEND_Additive', TwoSided=True), shader=drawn(row, sampler), CachedExpressionData=dict(ReferencedTextures=[dict(ObjectPath=game(PICTURE))])),
            material(DEEP, BASE, dict(VectorParameterValues=[named('Tint', dict(R=2, G=3, B=4, A=5))], BasePropertyOverrides=dict(bOverride_BlendMode=True, BlendMode='EBlendMode::BLEND_Translucent'))),
            material(OTHER, DEEP, dict(TextureParameterValues=[named('Ripple', dict(ObjectPath=game(SECOND)))], BasePropertyOverrides=dict(bOverride_TwoSided=True, bOverride_BlendMode=False, BlendMode='EBlendMode::BLEND_Modulate'))),
            material(ODD, own=dict(BlendMode='EBlendMode::BLEND_Translucent'), why='no shader for a plain mesh')]


def census(*placed):
    return dict(Schema='mapkit-census/1', Map=MAP, Levels=[dict(Package=p, StreamingClass='LevelStreamingAlwaysLoaded') for p in (ART, EXTRA)],
                Meshes={m + '.uasset': dict(Slots=[dict(Index=0, Material=look + '.uasset')], Sections=[dict(MaterialIndex=0, NumTriangles=1)], Triangles=1000 if m.endswith('Ground') else 1)
                        for m, look in ((SHEET, DEEP), (POOL, OTHER), (GAME + 'Props/VFX/SM_Odd', ODD), (GAME + 'Props/Ground', GAME + 'Props/Stone'))},
                Components=[part('Ground', 'StaticMeshActor', 'Mesh', [0, 0, 0], GAME + 'Props/Ground', ART), *placed])


PLACED = (part('Glow_1', 'StaticMeshActor', 'Mesh', [100, 200, 300], SHEET, EXTRA), part('Glow_2', 'StaticMeshActor', 'Mesh', [0, 0, 0], SHEET, EXTRA),
          part('Lake', 'StaticMeshActor', 'Mesh', [0, 0, 0], POOL, EXTRA), part('Sign', 'StaticMeshActor', 'Mesh', [0, 0, 0], GAME + 'Props/VFX/SM_Odd', EXTRA))


def sheet(mirrored=False):
    w = GlbWriter(dict(version='2.0'))
    w.doc['materials'].append(dict(name='Any'))
    uv = [1, 0, 0, 0, 1, 1] if mirrored else [0, 0, 1, 0, 0, 1]
    # Corners in the exporter's axes: metres, the second one up.
    attributes = dict(POSITION=w.floats([0, 0, 0, 1, 0, 0, 0, 0, 2], 'VEC3', True), NORMAL=w.floats([0, 1, 0] * 3, 'VEC3'), TANGENT=w.floats([-1 if mirrored else 1, 0, 0, 1] * 3, 'VEC4'), TEXCOORD_0=w.floats(uv, 'VEC2'))
    w.doc['meshes'].append(dict(primitives=[dict(attributes=attributes, indices=w.indices([0, 1, 2]), material=0)]))
    w.doc['nodes'].append(dict(mesh=0))
    w.doc['scenes'][0]['nodes'].append(0)
    return w.encode()[0]


PNG = b'\x89PNG\r\n\x1a\n' + struct.pack('>I', 13) + b'IHDR' + struct.pack('>II', 8, 4) + bytes(5)


def exporter(out, code, items, stage, purpose):
    folder = Path(out) / stage / 'export' / f'run-{items[0]["kind"]}'
    outputs = []

    def write(relative, data):
        path = folder / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data if isinstance(data, bytes) else json.dumps(data).encode())
        outputs.append(dict(Path=relative, Sha256=sha256(path), Bytes=path.stat().st_size))
    for item in items:
        if not item['path'].endswith('.uasset'):
            raise SystemExit('Invalid explicit package path: ' + item['path'])
        name = item['path'][:-7]
        if item['kind'] == 'static_mesh':
            write(f'export/{name}.glb', sheet())
        else:
            write(f'export/{name}.png', PNG)
            write(f'metadata/{name}--0001--T.json', dict(Type='Texture2D', Properties=dict(SRGB=False, AddressX='TextureAddress::TA_Clamp')))
    write('provenance.json', dict(Items=[dict(Path=i['path'], Passed=True) for i in items], Outputs=list(outputs)))
    return folder


def reader(rows, paints):
    def run(exe, arguments, timeout):
        request, target = arguments
        asked = json.loads(Path(request).read_text())
        for path in asked.get('surfaces') or ():
            if not mk_surfaces.SURFACE_MATERIAL.fullmatch(path):
                raise AssertionError('invalid surface material path passed to MapEnv: ' + path)
        (target / 'surfaces').mkdir(parents=True)
        listed = []
        for n, row in enumerate(rows):
            (target / 'surfaces' / f'{n}.json').write_text(json.dumps(row))
            listed.append(dict(Package=row['Package'], File=f'surfaces/{n}.json'))
        components = []
        for key, paint in paints.items():
            owner, export = key if isinstance(key, tuple) else (key, 'Mesh')
            components.append(dict(Owner=owner, Export=export, Paint=paint))
        levels = [dict(Level=level, Components=list(components)) for level in asked['levels']]
        (target / 'env.json').write_text(json.dumps(dict(Map=MAP, Levels=levels, Surfaces=listed, Errors=[])))
        return 0, ['exit=0']
    return run


class SurfaceTests(unittest.TestCase):
    def stage(self, rows=None, placed=PLACED, paints=None):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        out = Path(temporary.name)
        (out / 'census').mkdir()
        (out / 'census' / 'census.json').write_text(json.dumps(census(*placed)))
        paints = paints or {c['Owner']: dict(Values=[.5, 2], SortPriority=3) if c['Owner'] == 'Glow_1' else {} for c in placed}
        with mock.patch.object(mk_surfaces, 'run_job', exporter), mock.patch.object(mk_surfaces, 'run_native', reader(rows or materials(), paints)):
            report = mk_surfaces.surfaces(out, MAP)
        return out, report, json.loads((out / 'surfaces' / 'pack' / 'surfaces.json').read_text())

    def test_sheets_and_water_are_drawn_and_the_rest_is_named(self):
        out, report, made = self.stage()
        self.assertEqual((report['passed'], report['placed'], report['drawn'], report['left_out']), (report['total'], 4, dict(glows=2, water=1), {'shader: no shader for a plain mesh': 1}))
        self.assertEqual((made['schema'], made['codename'], len(made['shaders']), len(made['looks']), len(made['meshes']), len(made['draws'])), ('mvm-map-surfaces-1', 'Canyon', 1, 2, 2, 3))
        first = made['draws'][0]
        self.assertEqual((first['matrix'], first['values'][:3], len(first['values']), first['order']), ([1, 0, 0, 0, 1, 0, 0, 0, 1, 100, 200, 300], [.5, 2, 0], 36, 3))
        self.assertEqual(mk_objects.still_missing(dict(water=1, glows=3, particles=5), out / 'none.json', out / 'surfaces' / 'verification.json'), dict(glows=1, particles=5))

    def test_a_look_takes_what_the_nearest_material_sets(self):
        _, _, made = self.stage()
        looks = {row['name']: row for row in made['looks']}
        deep, other = looks['MI_Glow_Deep'], looks['MI_Water']
        self.assertEqual([struct.unpack('<4f', base64.b64decode(x['values'])) for x in (deep, other)], [(2, 3, 4, 5)] * 2)
        self.assertEqual([(x['blend'], x['two_sided'], x['hidden_by_solid']) for x in (deep, other)], [('translucent', True, True), ('translucent', False, True)])
        self.assertEqual([deep['pictures'][0][k] for k in ('srgb', 'clamp_u', 'clamp_v', 'nearest')], [False, True, False, False])

    def test_the_program_says_what_fills_every_buffer_and_picture(self):
        _, _, made = self.stage()
        program = made['shaders'][0]
        self.assertEqual([(b['block'], b['kind'], b['rows']) for b in program['buffers']], [('vB0', 'view', 4), ('vB1', 'primitive', 41), ('pB2', 'material', 1)])
        self.assertEqual(program['slots'], [dict(name='pt0_0', kind='picture', dimensions=2, picture=0)])

    def test_a_shared_sampler_repeats_or_stops_the_picture(self):
        for sampler, stops in ((2, False), (3, True)):
            _, _, made = self.stage(materials(sampler=sampler))
            self.assertEqual([made['looks'][0]['pictures'][0][k] for k in ('clamp_u', 'clamp_v')], [stops, stops])

    def test_buffers_without_a_name_are_told_apart_by_the_shaders_own_list(self):
        rows = materials()
        for part in rows[0]['Drawn']['Pixel'], rows[0]['Drawn']['Vertex']:
            part['Slots'] = sorted(b['Slot'] for b in part['Buffers'])
        rows[0]['Drawn']['Pixel']['Buffers'] = []
        rows[0]['Drawn']['Vertex']['Text'] = VERTEX.replace('ret', 'mov o0.xyzw, cb2[3].xyzw\nret').replace('dcl_input v0', 'dcl_constantbuffer CB2[5], immediateIndexed\ndcl_input v0') % 0
        _, report, made = self.stage(rows)
        self.assertEqual((report['drawn'], [(b['block'], b['kind']) for b in made['shaders'][0]['buffers']]), (dict(glows=2, water=1), [('vB0', 'view'), ('vB1', 'primitive'), ('vB2', 'fog'), ('pB2', 'material')]))
        rows[0]['Drawn']['Pixel']['Slots'] = [1, 2]
        self.assertEqual(self.stage(rows)[1]['left_out']['buffers without a name'], 3)

    def test_a_surface_that_multiplies_what_is_behind(self):
        rows = materials()
        rows[1]['Object']['Properties']['BasePropertyOverrides']['BlendMode'] = 'EBlendMode::BLEND_ColoredTransmittanceOnly'
        self.assertEqual(self.stage(rows)[2]['looks'][0]['blend'], 'multiplied')

    def test_opaque_vista_surface_is_drawn_as_solid(self):
        vista_mesh = GAME + 'Props/VFX/Vista/SM_Test_SupercellStorm_01'
        vista_mat = GAME + 'Props/VFX/Vista/MI_Storm_Opaque'
        rows = [
            *materials(),
            material(vista_mat, BASE, dict(BasePropertyOverrides=dict(bOverride_BlendMode=True, BlendMode='EBlendMode::BLEND_Opaque'))),
        ]
        placed = (part('Storm_1', 'StaticMeshActor', 'Mesh', [0, 0, 500], vista_mesh, EXTRA),)
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        out = Path(temporary.name)
        (out / 'census').mkdir()
        doc = census(*placed)
        doc['Meshes'][vista_mesh + '.uasset'] = dict(Slots=[dict(Index=0, Material=vista_mat + '.uasset')], Sections=[dict(MaterialIndex=0, NumTriangles=1)], Triangles=1)
        (out / 'census' / 'census.json').write_text(json.dumps(doc))
        with mock.patch.object(mk_surfaces, 'run_job', exporter), mock.patch.object(mk_surfaces, 'run_native', reader(rows, {'Storm_1': {}})):
            report = mk_surfaces.surfaces(out, MAP)
        made = json.loads((out / 'surfaces' / 'pack' / 'surfaces.json').read_text())
        self.assertEqual((report['passed'], report['drawn'], report['left_out']), (report['total'], dict(glows=1), {}))
        self.assertEqual((made['vistas'], made['looks'][0]['blend']), (1, 'solid'))

    def test_an_unknown_number_of_the_camera_leaves_the_surface_out(self):
        rows = materials()
        rows[0]['Drawn']['Vertex']['Text'] = (VERTEX % 70).replace('CB0[4]', 'CB0[71]')
        _, report, made = self.stage(rows)
        self.assertEqual((made['draws'], report['left_out']['View row 70'], report['passed']), ([], 3, report['total']))

    def test_copies_with_values_of_their_own_are_left_out(self):
        _, report, _ = self.stage(placed=PLACED[:1], paints=dict(Glow_1=dict(InstanceValues=[1.0], InstanceValueCount=1)))
        self.assertEqual((report['drawn'], report['left_out']), ({}, {'values of its own for each copy': 1}))

    def test_corners_are_in_the_games_own_axes(self):
        for mirrored, side in ((False, 1), (True, -1)):
            numbers, triangles, parts, sets, coloured = mk_surfaces.corners(Glb(sheet(mirrored)), [dict(MaterialIndex=0, NumTriangles=1)], [])
            self.assertEqual((list(triangles), parts, sets, coloured), ([0, 1, 2], [(0, 0, 3)], 1, False))
            self.assertEqual([list(numbers[k * 12:k * 12 + 3]) for k in range(3)], [[0, 0, 0], [100, 0, 0], [0, 200, 0]])
            self.assertEqual(list(numbers[6:10]), [0, 0, 1, side])

    def test_handoff_pins_every_file(self):
        out, _, _ = self.stage()
        handoff = json.loads((out / 'surfaces' / 'map-pack-layers.json').read_text())
        folder = Path(handoff['copy_into_pack']['map-surfaces'])
        self.assertEqual({'map-surfaces/' + p.name: sha256(p) for p in folder.iterdir()}, {k: v['sha256'] for k, v in handoff['files'].items()})
        self.assertIn('surfaces', package.validate_handoff(package.PassInputs(package.safe_path(out)), 'surfaces', 'mapkit-surface-layers/1', 'mapkit-surfaces-verification/1', MAP, handoff['scene_sha256'], set()))

    def test_a_map_without_them_is_still_complete(self):
        _, report, made = self.stage(placed=())
        self.assertEqual((report['passed'], made['draws']), (report['total'], []))

    def barrier_census(self, extra_levels=(), extra_components=(), front_override=BARRIER_MAT + '.uasset', blocker_override=BLOCKER_MAT + '.uasset'):
        def barrier_part(owner, cls, comp, at, mesh, level=PLAY, override=None, owner_flags=None, **flags):
            row = part(owner, cls, comp, at, mesh, level, **flags)
            row['Overrides'] = [override] if override else []
            if owner_flags:
                row['OwnerFlags'] = dict(owner_flags)
            return row

        levels = [
            dict(Package=ART, StreamingClass='LevelStreamingAlwaysLoaded'),
            dict(Package=EXTRA, StreamingClass='LevelStreamingAlwaysLoaded'),
            dict(Package=PLAY, StreamingClass='LevelStreamingAlwaysLoaded'),
            dict(Package=OLD, StreamingClass='LevelStreamingDynamic'),
            *extra_levels,
        ]
        meshes = {
            m + '.uasset': dict(Slots=[dict(Index=0, Material=look + '.uasset')], Sections=[dict(MaterialIndex=0, NumTriangles=1)], Triangles=1000 if m.endswith('Ground') else 40)
            for m, look in (
                (SHEET, DEEP),
                (POOL, OTHER),
                (GAME + 'Props/Ground', GAME + 'Props/Stone'),
                (BARRIER_MESH, GAME + 'Props/Stone'),
                (BLOCKER_MESH, GAME + 'Props/Stone'),
                (BOX_MESH, GAME + 'Props/Stone'),
            )
        }
        components = [
            part('Ground', 'StaticMeshActor', 'Mesh', [0, 0, 0], GAME + 'Props/Ground', ART),
            part('Glow_1', 'StaticMeshActor', 'Mesh', [100, 200, 300], SHEET, EXTRA),
            part('Lake', 'StaticMeshActor', 'Mesh', [0, 0, 0], POOL, EXTRA),
            # Valid always-loaded buy-phase barrier (front + back vision blocker) and its excluded collision box
            barrier_part('DomeSpawnMarker10', 'SpawnBarrier_C', 'SM_Barrier', [6411, 2781, 305], BARRIER_MESH, PLAY, front_override),
            barrier_part('DomeSpawnMarker10', 'SpawnBarrier_C', 'SM_Barrier_Back_VisionBlocker', [6411, 2781, 305], BLOCKER_MESH, PLAY, blocker_override),
            barrier_part('DomeSpawnMarker10', 'SpawnBarrier_C', 'GameObjectMesh', [6411, 2781, 855], BOX_MESH, PLAY, BLOCKER_MAT + '.uasset'),
            # Excluded barrier actor classes in the always-loaded gameplay sublevel
            barrier_part('SpawnBarrierProjectile10', 'SpawnBarrierProjectile_C', 'GameObjectMesh', [10, 20, 30], BOX_MESH, PLAY, BLOCKER_MAT + '.uasset'),
            barrier_part('SpawnBarrierProjectile11', 'SpawnBarrierProjectile_C', 'SM_Barrier', [10, 20, 30], BARRIER_MESH, PLAY, front_override),
            barrier_part('SoundBarrierMarker_2', 'SoundBarrier_C', 'GameObjectMesh', [40, 50, 60], BOX_MESH, PLAY, BLOCKER_MAT + '.uasset'),
            barrier_part('SoundBarrierMarker_3', 'SoundBarrier_C', 'SM_Barrier_Back_VisionBlocker', [40, 50, 60], BLOCKER_MESH, PLAY, blocker_override),
            # Excluded dynamic sublevel barriers (e.g. retake / event / copy sublevels)
            barrier_part('DomeSpawnMarker_Retake', 'SpawnBarrier_C', 'SM_Barrier', [999, 999, 999], BARRIER_MESH, OLD, front_override),
            barrier_part('DomeSpawnMarker_Retake', 'SpawnBarrier_C', 'SM_Barrier_Back_VisionBlocker', [999, 999, 999], BLOCKER_MESH, OLD, blocker_override),
            # Excluded hidden SpawnBarrier_C (matches Port's hidden DefenderSpawnBarrier10)
            barrier_part('DefenderSpawnBarrier10', 'SpawnBarrier_C', 'SM_Barrier', [1, 2, 3], BARRIER_MESH, PLAY, front_override, owner_flags=dict(bHidden=True)),
            barrier_part('DefenderSpawnBarrier10', 'SpawnBarrier_C', 'SM_Barrier_Back_VisionBlocker', [1, 2, 3], BLOCKER_MESH, PLAY, blocker_override, bHiddenInGame=True),
            barrier_part('HiddenBarrier_Vis', 'SpawnBarrier_C', 'SM_Barrier', [4, 5, 6], BARRIER_MESH, PLAY, front_override, bVisible=False),
            *extra_components,
        ]
        return dict(Schema='mapkit-census/1', Map=MAP, Levels=levels, Meshes=meshes, Components=components)

    def test_buy_phase_barrier_selection_and_exclusions(self):
        extra_level = dict(Package=BARRIERS_LEVEL, StreamingClass='LevelStreamingAlwaysLoaded')
        extra_barrier = dict(
            part('SpawnBarrierAtk52', 'SpawnBarrier_C', 'SM_Barrier', [500, -200, 100], BARRIER_MESH, BARRIERS_LEVEL),
            Overrides=[BARRIER_MAT + '.uasset'],
        )
        data = self.barrier_census(extra_levels=(extra_level,), extra_components=(extra_barrier,))
        selected = mk_plan.buy_phase_barriers(data, 'Canyon')
        picked = [(c['Level'], c['Owner'], c['Component'], n, kind) for c, n, kind in selected]
        self.assertEqual(picked, [
            (PLAY, 'DomeSpawnMarker10', 'SM_Barrier', 1, 'barriers'),
            (PLAY, 'DomeSpawnMarker10', 'SM_Barrier_Back_VisionBlocker', 1, 'barriers'),
            (BARRIERS_LEVEL, 'SpawnBarrierAtk52', 'SM_Barrier', 1, 'barriers'),
        ])
        # SpawnBarrier_C must remain excluded from static scene.glb and from permanent effect_surfaces.
        for c, _, _ in selected:
            cls, include, _ = mk_plan.classify_component(c, 'non-art', data['Meshes'])
            self.assertFalse(include)
            self.assertIn(cls, ('gameplay-actor', 'light-blocker'))
        self.assertEqual([(c['Owner'], kind) for c, _, kind in mk_plan.effect_surfaces(data, 'Canyon')], [('Glow_1', 'glows'), ('Lake', 'water')])

    def test_buy_phase_barriers_serialize_phase_and_solid_blends(self):
        data = self.barrier_census()
        rows = [
            *materials(),
            material(BARRIER_MAT, BASE, dict(VectorParameterValues=[named('Tint', dict(R=0.1, G=0.8, B=0.9, A=0.6))],
                                             BasePropertyOverrides=dict(bOverride_BlendMode=True, BlendMode='EBlendMode::BLEND_Translucent'))),
            material(BLOCKER_MAT, BASE, dict(VectorParameterValues=[named('Tint', dict(R=0.05, G=0.15, B=0.2, A=1.0))],
                                             BasePropertyOverrides=dict(bOverride_BlendMode=True, BlendMode='EBlendMode::BLEND_Opaque'))),
            material(BLOCKER_MASKED_MAT, BASE, dict(VectorParameterValues=[named('Tint', dict(R=0.2, G=0.4, B=0.5, A=1.0))],
                                                    BasePropertyOverrides=dict(bOverride_BlendMode=True, BlendMode='EBlendMode::BLEND_Masked'))),
        ]
        paints = {
            ('Glow_1', 'Mesh'): dict(Values=[.5, 2], SortPriority=3),
            ('Lake', 'Mesh'): {},
            ('DomeSpawnMarker10', 'SM_Barrier'): dict(Values=[1.0, 0.25], SortPriority=2),
            ('DomeSpawnMarker10', 'SM_Barrier_Back_VisionBlocker'): dict(Values=[0.0], SortPriority=1),
        }
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        out = Path(temporary.name)
        (out / 'census').mkdir()
        (out / 'census' / 'census.json').write_text(json.dumps(data))
        with mock.patch.object(mk_surfaces, 'run_job', exporter), mock.patch.object(mk_surfaces, 'run_native', reader(rows, paints)):
            report = mk_surfaces.surfaces(out, MAP)
        made = json.loads((out / 'surfaces' / 'pack' / 'surfaces.json').read_text())
        self.assertEqual((report['passed'], report['placed'], report['drawn'], report['left_out']),
                         (report['total'], 4, dict(barriers=2, glows=1, water=1), {}))
        by_look = {made['looks'][d['look']]['name']: d for d in made['draws']}
        # Normal effect surfaces omit "phase" so existing map packs remain compatible.
        self.assertNotIn('phase', by_look['MI_Glow_Deep'])
        self.assertNotIn('phase', by_look['MI_Water'])
        # Buy-phase barriers carry "phase": "buy" and preserve shader values and transforms.
        self.assertEqual(by_look['MI_Barrier_Front'].get('phase'), 'buy')
        self.assertEqual(by_look['0_Barrier_VisionBlocker'].get('phase'), 'buy')
        self.assertEqual(by_look['MI_Barrier_Front']['matrix'][9:12], [6411.0, 2781.0, 305.0])
        self.assertEqual(by_look['MI_Barrier_Front']['values'][:2], [1.0, 0.25])
        looks = {l['name']: l for l in made['looks']}
        self.assertEqual(looks['MI_Barrier_Front']['blend'], 'translucent')
        self.assertEqual(looks['0_Barrier_VisionBlocker']['blend'], 'solid')
        self.assertEqual([round(v, 4) for v in struct.unpack('<4f', base64.b64decode(looks['MI_Barrier_Front']['values']))], [0.1, 0.8, 0.9, 0.6])
        self.assertEqual([round(v, 4) for v in struct.unpack('<4f', base64.b64decode(looks['0_Barrier_VisionBlocker']['values']))], [0.05, 0.15, 0.2, 1.0])

        # Also verify BLEND_Masked maps cleanly to 'solid' for buy-phase vision blockers.
        data_masked = self.barrier_census(blocker_override=BLOCKER_MASKED_MAT + '.uasset')
        out2 = Path(temporary.name) / 'masked'
        (out2 / 'census').mkdir(parents=True)
        (out2 / 'census' / 'census.json').write_text(json.dumps(data_masked))
        with mock.patch.object(mk_surfaces, 'run_job', exporter), mock.patch.object(mk_surfaces, 'run_native', reader(rows, paints)):
            report2 = mk_surfaces.surfaces(out2, MAP)
        made2 = json.loads((out2 / 'surfaces' / 'pack' / 'surfaces.json').read_text())
        looks2 = {l['name']: l for l in made2['looks']}
        self.assertEqual((report2['passed'], looks2['0_Barrier_VisionBlocker_Masked']['blend']), (report2['total'], 'solid'))

    def test_unwrapped_inline_override_does_not_fail_map_env_request(self):
        # Legacy census before MapCensus MID unwrap can hold an inline level subobject path with ':'.
        legacy_inline = GAME + 'Maps/Canyon/Canyon_Gameplay.Canyon_Gameplay:PersistentLevel.DomeSpawnMarker10.SM_Barrier.uasset'
        data = self.barrier_census(front_override=legacy_inline)
        rows = [
            *materials(),
            material(BLOCKER_MAT, BASE, dict(BasePropertyOverrides=dict(bOverride_BlendMode=True, BlendMode='EBlendMode::BLEND_Opaque'))),
        ]
        paints = {
            ('Glow_1', 'Mesh'): {},
            ('Lake', 'Mesh'): {},
            ('DomeSpawnMarker10', 'SM_Barrier'): {},
            ('DomeSpawnMarker10', 'SM_Barrier_Back_VisionBlocker'): {},
        }
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        out = Path(temporary.name)
        (out / 'census').mkdir()
        (out / 'census' / 'census.json').write_text(json.dumps(data))
        with mock.patch.object(mk_surfaces, 'run_job', exporter), mock.patch.object(mk_surfaces, 'run_native', reader(rows, paints)):
            report = mk_surfaces.surfaces(out, MAP)
        self.assertEqual((report['passed'], report['drawn'], report['left_out']),
                         (report['total'], dict(barriers=1, glows=1, water=1), {'material that cannot be read': 1}))


if __name__ == '__main__':
    unittest.main()
