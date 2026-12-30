"""mk_shader on made-up shader text: what each operation becomes, and that anything unknown is refused instead of guessed."""
import struct
import unittest

import mk_shader
from mk_shader import Shader, Unknown

PIXEL = '''
// Input signature:
//
// Name                 Index   Mask Register SysValue  Format   Used
// TEXCOORD                 3   xyzw        0     NONE   float   xy
// COLOR                    0   xyzw        1     NONE   float   xyzw
// SV_Position              0   xyzw        2      POS   float   xyzw
// SV_IsFrontFace           0   x           3    FFACE    uint   x
//
// Output signature:
//
// SV_Target                0   xyzw        0   TARGET   float   xyzw
ps_5_0
dcl_globalFlags refactoringAllowed
%s
dcl_constantbuffer CB0[4], immediateIndexed
dcl_sampler s1, mode_default
dcl_resource_texture2d (float,float,float,float) t2
dcl_input_ps linear v0.xy
dcl_output o0.xyzw
dcl_temps 3
%s
ret
'''


def body(*lines, table=''):
    return Shader(PIXEL % (table, '\n'.join(lines))).glsl


class Translation(unittest.TestCase):
    def test_a_write_mask_picks_the_same_places_of_every_source(self):
        self.assertIn(' r0.yw=floatBitsToUint(F(v0.zx)*F(cb0[2].wy));', body('mul r0.yw, v0.xzyx, cb0[2].xwzy'))

    def test_dot_products_read_their_first_places_whatever_is_written(self):
        self.assertIn(' r1.z=floatBitsToUint(dot(F(r0.xy),F(r0.xy)));', body('dp2 r1.z, r0.xyxx, r0.xyxx'))

    def test_constants_keep_every_bit(self):
        glsl = body('add r0.xy, v0.xyxx, l(0x34000000,-0.5,0,0)')
        self.assertIn('F(uvec2(0x34000000u,0xbf000000u))', glsl)
        self.assertEqual(struct.unpack('<f', struct.pack('<I', mk_shader.bits('1.5')))[0], 1.5)

    def test_comparisons_make_masks_and_choices_test_bits(self):
        glsl = body('lt r0.x, v0.x, l(1.0)', 'movc r1.xy, r0.xxxx, v0.xyxx, -v0.yxyy')
        self.assertIn('(F(v0.x)<F(uint(0x3f800000u)))?0xffffffffu:0u', glsl)
        self.assertIn('mix((v0.yx^0x80000000u),v0.xy,notEqual(r0.xx,uvec2(0u)))', glsl)

    def test_sine_and_cosine_are_worked_out_before_either_is_written(self):
        line = next(x for x in body('sincos r0.x, r1.x, r0.x').splitlines() if 'psin' in x)
        self.assertLess(line.index('pcos=cos(F(r0.x))'), line.index('r0.x=floatBitsToUint(psin)'))

    def test_saturate_and_whole_numbers(self):
        glsl = body('mad_sat r0.x, v0.x, l(2.0), l(-1.0)', 'ishl r0.y, v0.x, l(35)', 'ftoi r0.z, v0.y', 'and r0.w, r0.z, l(255)')
        self.assertIn('min(max(F(v0.x)*F(uint(0x40000000u))+F(uint(0xbf800000u)),0.0),1.0)', glsl)
        self.assertIn('r0.y=v0.x<<(uint(0x00000023u)&31u);', glsl)
        self.assertIn('r0.z=uint(int(F(v0.y)));', glsl)

    def test_pictures_are_named_by_picture_and_sampler(self):
        shader = Shader(PIXEL % ('', 'sample_l_indexable(texture2d)(float,float,float,float) r0.xz, v0.xyxx, t2.ywzx, s1, l(3.0)'))
        self.assertEqual(shader.pictures, {(2, 1): 'texture2d'})
        self.assertIn('uniform sampler2D t2_1;', shader.glsl)
        self.assertIn('textureLod(t2_1,F(v0.xy),F(uint(0x40400000u))).yz', shader.glsl)

    def test_the_screen_place_counts_from_the_top_and_w_is_the_depth(self):
        glsl = body('mov o0.xyzw, v2.xyzw')
        self.assertIn('v2=floatBitsToUint(vec4(gl_FragCoord.x,uPixel.x-gl_FragCoord.y,uPixel.y*gl_FragCoord.w,1.0/gl_FragCoord.w));', glsl)
        self.assertLess(glsl.index(' shade();'), glsl.index('discard;'))  # what lies behind solid things ends last, so slopes stay right

    def test_constant_tables_and_computed_places(self):
        glsl = body('ftou r0.x, v0.x', 'mov o0.xyzw, icb[r0.x + 1].xyzw', table='dcl_immediateConstantBuffer { { 1.0, 0, 0, 0},\n{ 0, 2.0, 0, 0} }')
        self.assertIn('const uvec4 icb[2]=uvec4[](uvec4(0x3f800000u,0x00000000u', glsl)
        self.assertIn('o0.xyzw=icb[int(r0.x)+1].xyzw;', glsl)

    def test_unknown_operations_are_refused(self):
        for line in ('store_raw u0.x, r0.x, r0.x', 'dfma r0.xy, r0.xyxy, r0.xyxy, r0.xyxy', 'sample_c_indexable(texture2d)(float,float,float,float) r0.x, v0.xyxx, t2.xxxx, s1, r0.x'):
            with self.assertRaises(Unknown):
                body(line)
        with self.assertRaises(Unknown):
            Shader('')

    def test_a_pair_must_hand_over_the_same_things(self):
        vertex = '''
// Input signature:
// ATTRIBUTE                0   xyzw        0     NONE   float   xyz
// Output signature:
// TEXCOORD                 3   xyzw        %d     NONE   float   xyzw
// COLOR                    0   xyzw        1     NONE   float   xyzw
// SV_Position              0   xyzw        2      POS   float   xyzw
vs_5_0
dcl_input v0.xyz
dcl_output o0.xyzw
mov o0.xyzw, v0.xyzw
ret
'''
        front, back = mk_shader.pair(vertex % 0, PIXEL % ('dcl_input_ps constant v1.xyzw', 'mov o0.xyzw, v1.xyzw'))
        self.assertIn('flat out vec4 way1;', front.glsl)
        self.assertIn('flat in vec4 way1;', back.glsl)
        self.assertIn('gl_Position=F(o2);', front.glsl)
        front, back = mk_shader.pair(vertex % 0, PIXEL % ('dcl_constantbuffer CB3[2], immediateIndexed', 'mad o0.xyzw, v0.xyzw, cb3[1].xyzw, cb3[0].xxxx'))
        self.assertIn('uniform pB3{uvec4 pcb3[2];};', back.glsl)
        self.assertIn('F(pcb3[1].xyzw)', back.glsl)
        with self.assertRaises(Unknown):
            mk_shader.pair(vertex % 5, PIXEL % ('', 'mov o0.xyzw, v0.xyzw'))

    def test_the_resource_list_says_which_buffer_a_picture_belongs_to(self):
        def numbers(*values):
            return struct.pack('<%dI' % (len(values) + 1), len(values), *values)
        end = 0xffffffff
        data = struct.pack('<I', 6) + numbers() + numbers(0, 3, 0, 1 << 24 | 9 << 8 | 1, end) + numbers() + numbers(7, 7, 7) + numbers(0, 3, 5, 1 << 24 | 8 << 8 | 0, end, 2 << 24 | 24 << 8 | 2, end)
        self.assertEqual(mk_shader.resource_table(data), {'t': {0: (1, 8), 2: (2, 24)}, 's': {1: (1, 9)}})


if __name__ == '__main__':
    unittest.main()
