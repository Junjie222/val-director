"""CPU checks for the game's own look of ability materials, with made-up shaders, materials and a stand-in for the export. They read no game files."""
import base64, json, struct, sys, tempfile, unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
for folder in (HERE.parent / 'mapkit', HERE): sys.path.insert(0, str(folder))
from effect_looks import Looks  # noqa: E402
from test_prepare_effects import png, ref  # noqa: E402
from test_surfaces import drawn, table  # noqa: E402

A = '/Game/Characters/Alpha/S0/VFX/'
SPRITE = '''
// Input signature:
// PARTICLE_SUBUVS          0   xyzw        0     NONE   float   xy
// TEXCOORD                 2   xyzw        1     NONE   float   xyzw
// SV_Position              0   xyzw        2      POS   float   xyzw
// Output signature:
// SV_Target                0   xyzw        0   TARGET   float   xyzw
ps_5_0
dcl_constantbuffer CB2[1], immediateIndexed
dcl_sampler s0, mode_default
dcl_resource_texture2d (float,float,float,float) t0
dcl_input_ps linear v0.xy
dcl_input_ps linear v1.xyzw
dcl_output o0.xyzw
dcl_temps 1
sample_indexable(texture2d)(float,float,float,float) r0.xyzw, v0.xyxx, t0.xyzw, s0
mul r0.xyzw, r0.xyzw, v1.xyzw
mul o0.xyzw, r0.xyzw, cb2[0].xyzw
ret
'''


# A mesh whose material shifts it by a number of its own.
MOVES = '''
// Input signature:
// ATTRIBUTE                0   xyzw        0     NONE   float   xyz
// SV_VertexID              0   x           1   VERTID    uint   x
// Output signature:
// TEXCOORD                 8   xyzw        0     NONE   float   xyzw
// SV_Position              0   xyzw        1      POS   float   xyzw
vs_5_0
dcl_constantbuffer CB0[161], immediateIndexed
dcl_constantbuffer CB1[51], immediateIndexed
dcl_constantbuffer CB2[1], immediateIndexed
dcl_constantbuffer CB3[1], immediateIndexed
dcl_resource_buffer (float,float,float,float) t0
dcl_input v0.xyz
dcl_input_sgv v1.x, vertex_id
dcl_output o0.xyzw
dcl_output_siv o1.xyzw, position
dcl_temps 2
imul null, r0.x, v1.x, cb2[0].y
ld_indexable(buffer)(float,float,float,float) r0.yz, r0.xxxx, t0.xxyw
mad r0.xyz, v0.xyzx, cb3[0].xyzx, r0.yzyy
add r0.xyz, r0.xyzx, cb1[5].xyzx
mov o0.xyz, r0.xyzx
mov o0.w, cb0[159].y
mov o1.xyzw, r0.xyzx
ret
'''


# A mark on the ground: it finds the place in its box from the pixel and the depth, then takes the light where it lies.
GROUND = '''
// Input signature:
// SV_Position              0   xyzw        0      POS   float   xy
// COLOR                    0   xyzw        1     NONE   float   xyzw
// Output signature:
// SV_Target                0   xyzw        0   TARGET   float   xyzw
ps_5_0
dcl_constantbuffer CB0[13], immediateIndexed
dcl_constantbuffer CB2[1], immediateIndexed
dcl_input_ps_siv linear noperspective v0.xy, position
dcl_input_ps linear v1.xyzw
dcl_output o0.xyzw
dcl_temps 2
mul r1.xyzw, v0.yyyy, cb0[3].xyzw
mad r1.xyzw, v0.xxxx, cb0[2].xyzw, r1.xyzw
mad r0.xyzw, v0.zzzz, cb0[4].xyzw, r1.xyzw
add r0.xyzw, r0.xyzw, cb0[5].xyzw
mul r0.xyz, r0.xyzx, cb0[0].xyzx
mul r0.w, v1.w, cb0[12].x
mul o0.xyzw, r0.xyzw, cb2[0].xyzw
ret
'''


class Export:
    """What effect_looks asks of an export: packages by name, their shaders and their files."""
    def __init__(self, folder, rows, shaders): self.folder, self.rows, self.shaders = folder, rows, shaders
    def name(self, path): return path.split('.')[0] if path else None
    def kind(self, path): return self.rows.get(self.name(path), {}).get('Kind', '')
    def main(self, path): return self.rows.get(self.name(path), {}).get('Data')
    def description(self, path): return self.rows.get(self.name(path), {}).get('Description') or {}
    def facts(self, path): return self.rows.get(self.name(path), {}).get('Facts')
    def shader(self, name): return self.shaders[name]
    def file(self, path, suffix): found = self.rows.get(self.name(path), {}).get('File'); return self.folder / found if found else None


class Files:
    def __init__(self): self.texts = []
    def add(self, file, folder): return dict(file=f'{folder}/{Path(file).name}')
    def text(self, text, folder, ending):  # named by what is in it, as in a real bundle
        if text not in self.texts: self.texts.append(text)
        return dict(file=f'{folder}/{self.texts.index(text)}{ending}')


def made(pixel=SPRITE, sampler=1, blend='BLEND_Additive', facts=None, **ways):
    """A material with one colour the first row of its numbers is taken from, one made from it, and its picture."""
    whole = drawn(sampler=sampler); tint = [dict(ParameterInfo=dict(Name='TeamColor'), ParameterValue=dict(R=2, G=3, B=4, A=5))]; whole['Values']['UniformNumericParameters'][0]['ParameterInfo']['Name'] = 'TeamColor'
    shaders = {'p': dict(Buffers=[dict(Slot=2, Name='Material')], Resources=table(2, 0, sampler), Text=pixel)}
    info = whole['Values']['UniformTextureParameters'][0][0]['ParameterInfo']; info['Name'] = 'Mask'
    rows = {A + 'M_Base': dict(Kind='material', Data=dict(Type='Material', Properties={}, CachedExpressionData=dict(ReferencedTextures=[ref('Texture2D', A + 'T_Dot')])), Description=dict(Drawn=dict(Ways=ways or dict(sprite=dict(Pixel='p')), Values=whole['Values']))),
            A + 'MI_Fire': dict(Kind='material', Data=dict(Type='MaterialInstanceConstant', Properties=dict(Parent=ref('Material', A + 'M_Base'), VectorParameterValues=tint))),
            A + 'T_Dot': dict(Kind='texture', Facts=facts or dict(SRGB=False), File='T_Dot.png')}
    return rows, shaders


class LookTests(unittest.TestCase):
    def looks(self, *materials, **more):
        temporary = tempfile.TemporaryDirectory(); self.addCleanup(temporary.cleanup); folder = Path(temporary.name); (folder / 'T_Dot.png').write_bytes(png()); blend = more.get('blend', 'BLEND_Additive')
        rows, shaders = made(**more); found = Looks(Export(folder, rows, shaders), Files())
        for name in materials or ('MI_Fire',): found.add(A + name, dict(blend='EBlendMode::' + blend, clip=.4, two_sided=True))
        return found

    def test_a_material_takes_the_shader_of_what_it_is_made_from_and_its_own_colour(self):
        found = self.looks(); row = found.document()['materials'][A + 'MI_Fire']; program = found.programs[row['ways']['sprite']]
        self.assertEqual((row['blend'], row['clip'], row['two_sided'], row['hidden_by_solid'], len(row['pictures'])), ('additive', None, True, True, 1))
        self.assertEqual(struct.unpack('<4f', base64.b64decode(row['values'])), (2, 3, 4, 5))
        self.assertEqual([(b['block'], b['kind'], b['rows']) for b in program['buffers']], [('vB0', 'view', 93), ('vB1', 'fog', 6), ('pB2', 'material', 1)])
        self.assertEqual(program['slots'], [dict(name='pt0_0', kind='picture', dimensions=2, picture=0)])
        self.assertIn('way1.xyzw=(i_colour).xyzw;', found.files.texts[0]); self.assertIn('way0.xyzw=(vec4(first,second)).xyzw;', found.files.texts[0]); self.assertEqual(found.why, {})

    def test_materials_with_the_same_shader_share_one_program(self):
        found = self.looks('MI_Fire', 'M_Base'); self.assertEqual((len(found.rows), len(found.programs)), (2, 1))

    def test_a_team_colour_makes_other_numbers_once(self):
        found = self.looks(); team = lambda **c: dict(type='ParticleModuleTeamColor_C', properties=dict(BaseColor=dict(R=0, G=1, B=0, A=1), DefaultEnemyColor=c))
        system = dict(emitters=[dict(material=A + 'MI_Fire', modules=[team(R=1, G=0, B=0, A=1), team(R=1, G=0, B=0, A=1)]), dict(material=A + 'MI_Fire', modules=[])]); found.teams(dict(one=system))
        variants = found.rows[A + 'MI_Fire']['variants']; self.assertEqual([(v['parameter'], v['colour']) for v in variants], [('TeamColor', [0, 1, 0]), ('TeamColor', [1, 0, 0])])
        self.assertEqual([struct.unpack('<4f', base64.b64decode(v['values'])) for v in variants], [(0, 1, 0, 1), (1, 0, 0, 1)])
        found.tint(A + 'MI_Fire', 'NoSuchColour', [1, 1, 1, 1]); self.assertEqual(len(variants), 2)

    def test_a_patch_material_says_how_its_numbers_follow_from_its_place(self):
        self.assertNotIn('open', self.looks().rows[A + 'MI_Fire']); found = self.looks(); uniform = found.made[A + 'MI_Fire'][0]
        uniform['UniformNumericParameters'][0]['ParameterInfo']['Name'] = 'PatchCenterAndRadius'
        self.assertEqual(found.opened(uniform, {}, None, A + 'MI_Fire'), {'0': ['p0'], '1': ['p1'], '2': ['p2'], '3': ['p3']})

    def test_a_wall_says_how_its_numbers_follow_from_its_start_and_only_a_wall(self):
        found = self.looks(); uniform = found.made[A + 'MI_Fire'][0]; row = uniform['UniformNumericParameters'][0]; row['ParameterInfo']['Name'] = 'SpawnTime'; row['ParameterType'] = 'Scalar'; row['Value'] = 0.
        self.assertEqual(found.opened(uniform, {}, None, A + 'MI_Fire'), {}); found.walls = {A + 'MI_Fire'}
        self.assertEqual(found.opened(uniform, {}, None, A + 'MI_Fire'), {str(i): ['w0'] for i in range(4)})

    def test_numbers_shared_by_many_materials_go_into_the_shader(self):
        text = SPRITE.replace('dcl_constantbuffer CB2[1]', 'dcl_constantbuffer CB1[2], immediateIndexed\ndcl_constantbuffer CB2[1]').replace('r0.xyzw, cb2[0].xyzw', 'cb1[1].xyzw, cb2[0].xyzw')
        for known in (True, False):
            rows, shaders = made(pixel=text); shaders['p'].update(Buffers=[], Slots=[1, 2]); base = rows[A + 'M_Base']; base['Description']['Drawn']['Values']['ParameterCollections'] = ['one']
            base['Data']['CachedExpressionData']['ParameterCollectionInfos'] = [dict(StateId='one', ParameterCollection=ref('MaterialParameterCollection', A + 'MPC_Many'))]
            if known: rows[A + 'MPC_Many'] = dict(Kind='collection', Data=dict(Properties=dict(ScalarParameters=[dict(ParameterName='Which', DefaultValue=1.)], VectorParameters=[dict(ParameterName='Tint', DefaultValue=dict(R=.5, G=0, B=0, A=1))])))
            with tempfile.TemporaryDirectory() as folder:
                (Path(folder) / 'T_Dot.png').write_bytes(png()); found = Looks(Export(Path(folder), rows, shaders), Files()); found.add(A + 'MI_Fire', dict(blend='BLEND_Additive', clip=None, two_sided=False))
            if known: self.assertIn('const uvec4 pcb1[2]=uvec4[](uvec4(0x3f800000u,0x00000000u,0x00000000u,0x00000000u),uvec4(0x3f000000u,0x00000000u,0x00000000u,0x3f800000u));', found.files.texts[1]); self.assertEqual([b['block'] for b in found.programs[0]['buffers']], ['vB0', 'vB1', 'pB2'])
            else: self.assertEqual(found.why, {A + 'MI_Fire': {'sprite': 'shared numbers that cannot be read'}})

    def test_a_solid_material_keeps_its_cutting_edge(self):
        row = self.looks(blend='BLEND_Masked').rows[A + 'MI_Fire']; self.assertEqual((row['blend'], row['clip']), ('solid', .4))

    def test_picture_edges_come_from_the_picture_or_from_the_shared_sampler(self):
        ends = lambda **more: [(p['across'], p['down'], p['srgb']) for p in self.looks(**more).rows[A + 'MI_Fire']['pictures']]
        own = dict(AddressX='TextureAddress::TA_Mirror', AddressY='TA_Clamp', SRGB=True); self.assertEqual((ends(facts=own), ends(facts=own, sampler=3)), ([('mirror', 'clamp', True)], [('clamp', 'clamp', True)]))

    def test_a_picture_is_smooth_unless_it_says_otherwise_itself(self):
        dots = lambda **facts: self.looks(facts=facts).rows[A + 'MI_Fire']['pictures'][0]['nearest']
        self.assertEqual([dots(), dots(Filter='TF_Nearest'), dots(SetFilter='TextureFilter::TF_Nearest'), dots(SetFilter='TextureFilter::TF_Bilinear')], [False, False, True, False])

    def test_a_picture_of_six_faces_is_handed_over_as_the_game_keeps_it(self):
        around = SPRITE.replace('dcl_resource_texture2d', 'dcl_resource_texturecube').replace('texture2d', 'texturecube').replace('v0.xyxx, t0', 'v1.xyzx, t0')
        rows, shaders = made(pixel=around, facts=dict(SRGB=False, Cube=True)); kinds = rows[A + 'M_Base']['Description']['Drawn']['Values']['UniformTextureParameters']; kinds[0], kinds[1] = [], kinds[0]
        with tempfile.TemporaryDirectory() as folder:
            (Path(folder) / 'T_Dot.png').write_bytes(b'six faces'); found = Looks(Export(Path(folder), rows, shaders), Files()); found.add(A + 'MI_Fire', dict(blend='BLEND_Additive', clip=None, two_sided=False))
            row = found.rows[A + 'MI_Fire']; self.assertEqual((row['pictures'][0]['around'], [(s['kind'], s['picture']) for s in found.programs[0]['slots']]), (True, [('around', 0)])); self.assertIn('samplerCube', ''.join(found.files.texts))
            kinds[0], kinds[1] = kinds[1], []; flat = Looks(Export(Path(folder), rows, shaders), Files()); flat.add(A + 'MI_Fire', dict(blend='BLEND_Additive', clip=None, two_sided=False)); self.assertEqual(flat.why, {A + 'MI_Fire': {'sprite': 'place of a picture'}})

    def test_a_picture_with_a_wide_range_of_light_needs_the_file_that_keeps_it(self):
        for kept in (True, False):
            rows, shaders = made(facts=dict(SRGB=False, Format='PF_BC6H', AddressX='TA_Clamp'))
            with tempfile.TemporaryDirectory() as folder:
                (Path(folder) / 'T_Dot.png').write_bytes(png()); export = Export(Path(folder), rows, shaders); plain = export.file
                if kept: (Path(folder) / 'T_Dot.dds').write_bytes(b'wide')
                export.file = lambda path, suffix: (Path(folder) / 'T_Dot.dds' if kept else None) if suffix == '.dds' else plain(path, suffix)
                found = Looks(export, Files()); found.add(A + 'MI_Fire', dict(blend='BLEND_Additive', clip=None, two_sided=False))
            if kept: picture = found.rows[A + 'MI_Fire']['pictures'][0]; self.assertEqual((picture['file'], picture['across'], 'around' in picture), (dict(file='textures/T_Dot.dds'), 'clamp', False))
            else: self.assertEqual(found.why, {A + 'MI_Fire': {'sprite': 'picture with a wide range of light'}})

    def test_a_mesh_of_the_thing_itself_gets_a_made_first_shader_unless_the_material_moves_it(self):
        text = SPRITE.replace('TEXCOORD                 2', 'COLOR                    0')
        moves = MOVES; odd = moves.replace('TEXCOORD                 8', 'TEXCOORD                 7')
        for slots, own, ways, why in (([0, 1, 2], moves, ['plain'], {}), ([0, 1, 2, 3], moves, ['plain'], {}), ([0, 1, 2, 3], odd, None, {'plain': 'corners it moves itself'})):
            rows, shaders = made(pixel=text, plain=dict(Vertex='v', Pixel='p')); shaders['v'] = dict(Buffers=[dict(Slot=0, Name='View'), dict(Slot=1, Name='Primitive'), dict(Slot=2, Name='LocalVF')], Slots=slots, Resources=table(2, 0, 1), Text=own)
            with tempfile.TemporaryDirectory() as folder:
                (Path(folder) / 'T_Dot.png').write_bytes(png()); found = Looks(Export(Path(folder), rows, shaders), Files()); found.add(A + 'MI_Fire', dict(blend='BLEND_Additive', clip=None, two_sided=False))
            self.assertEqual(list(found.rows[A + 'MI_Fire']['ways']) if found.rows else None, ways); self.assertEqual(found.why.get(A + 'MI_Fire', {}), why)
            if ways: self.assertEqual([b['block'] for b in found.programs[0]['buffers'] if b['block'][0] == 'g'], ['gB0', 'gB1', 'gB3'] if 3 in slots else []); self.assertEqual('shade();near=F(o0).xyz;' in found.files.texts[0], 3 in slots)

    def test_a_mark_on_the_ground_gets_the_way_from_a_pixel_into_its_box(self):
        def look(text, way='decal', **settings):
            rows, shaders = made(**{'mesh': dict(Pixel='p'), way: dict(Pixel='g')}); shaders['g'] = dict(Buffers=[], Slots=[2], Resources=table(2, 0, 1), Text=text); rows[A + 'M_Base']['Data']['Properties'].update(settings)
            with tempfile.TemporaryDirectory() as folder:
                (Path(folder) / 'T_Dot.png').write_bytes(png()); found = Looks(Export(Path(folder), rows, shaders), Files()); found.add(A + 'MI_Fire', dict(blend='EBlendMode::BLEND_Unlit', clip=None, two_sided=False))
            return found
        ground = dict(MaterialDomain='EMaterialDomain::MD_DeferredDecal', DecalBlendMode='EDecalBlendMode::DBM_Unlit'); found = look(GROUND, **ground); row = found.rows[A + 'MI_Fire']; corners, pixel = found.files.texts
        self.assertEqual((list(row['ways']), row['blend'], found.why), (['mesh'], 'translucent', {})); self.assertTrue(row['ground']); self.assertEqual([(b['block'], b['kind'], b['rows']) for b in found.programs[0]['buffers']], [('vB0', 'view', 93), ('vB1', 'fog', 6), ('pkept', 'indirect', 14), ('pB2', 'material', 1)])
        self.assertIn('way1.xyzw=(i_colour).xyzw;', corners); self.assertEqual((corners.count('flat out vec4 '), pixel.count('flat in vec4 ')), (7, 7)); self.assertIn('vec4 h=view[63];mark3=', corners)
        for part in ('pcb0[0]=floatBitsToUint(kept[13]);', 'pcb0[2]=floatBitsToUint(mark0);', 'pcb0[5]=floatBitsToUint(mark3);', 'pcb0[12]=floatBitsToUint(vec4(1.0));'): self.assertIn(part, pixel)
        self.assertNotIn('uniform pB0', pixel)
        self.assertEqual(look(GROUND.replace('cb0[0].xyzx', 'cb0[13].xyzx'), **ground).why, {A + 'MI_Fire': {'mesh': 'numbers of a mark on the ground'}})
        self.assertEqual(look(GROUND, **{**ground, 'DecalBlendMode': 'EDecalBlendMode::DBM_AlphaComposite'}).rows[A + 'MI_Fire']['blend'], 'premultiplied')
        self.assertEqual(look(GROUND, **{**ground, 'DecalBlendMode': 'EDecalBlendMode::DBM_Stain'}).why, {A + 'MI_Fire': {'': 'mixing DBM_Stain'}})
        self.assertEqual(look(GROUND).why, {A + 'MI_Fire': {'': 'mixing BLEND_Unlit'}})  # not a mark

    def test_what_is_unknown_is_left_out_with_its_reason(self):
        for what, more in (('what the shaders hand over: COLOR1', dict(pixel=SPRITE.replace('TEXCOORD                 2', 'COLOR                    1'))), ('buffer without a name', dict(pixel=SPRITE.replace('dcl_input_ps linear v0.xy', 'dcl_constantbuffer CB4[1], immediateIndexed\ndcl_input_ps linear v0.xy').replace('r0.xyzw, cb2[0]', 'cb4[0].xyzw, cb2[0]')))):
            found = self.looks(**more); self.assertEqual((found.rows, found.why), ({}, {A + 'MI_Fire': {'sprite': what}}))
        self.assertEqual(self.looks(blend='BLEND_AlphaHoldout').why, {A + 'MI_Fire': {'': 'mixing BLEND_AlphaHoldout'}}); self.assertEqual(self.looks('MI_Gone').why, {A + 'MI_Gone': {'': 'material that cannot be read'}})

    def test_one_way_that_is_unknown_does_not_take_the_others_along(self):
        found = self.looks(sprite=dict(Pixel='p'), trail=dict(Pixel='p')); self.assertEqual((list(found.rows[A + 'MI_Fire']['ways']), found.why), (['sprite'], {A + 'MI_Fire': {'trail': 'what the shaders hand over: TEXCOORD2'}}))


if __name__ == '__main__': unittest.main()
