"""The constants of an effect surface's shader: small programs over made-up material parameters."""
import base64
import struct
import unittest

import mk_surface_values as values
from mk_shader import Unknown


def constant(*numbers):
    return struct.pack('<BB%df' % len(numbers), values.CONSTANT, len(numbers), *numbers)


def parameter(n):
    return struct.pack('<BH', values.PARAMETER, n)


def material(*programs, parameters=()):
    """programs: (code, kind, place in the buffer)"""
    code, rows, fields = b'', [], []
    for text, kind, at in programs:
        rows.append(dict(OpcodeOffset=len(code), OpcodeSize=len(text), FieldIndex=len(fields), NumFields=1))
        fields.append(dict(BufferOffset=at, ComponentIndex=0, Type=kind))
        code += text
    return dict(UniformPreshaderData=dict(Data=base64.b64encode(code).decode()), UniformPreshaders=rows, UniformPreshaderFields=fields, UniformPreshaderBufferSize=2,
                UniformNumericParameters=[dict(ParameterType=kind, ParameterInfo=dict(Name=name), Value=value) for name, kind, value in parameters])


class SurfaceValueTests(unittest.TestCase):
    def test_a_parameter_keeps_its_default_until_an_instance_sets_it(self):
        uniform = material((parameter(0), 'Float4', 0), (parameter(1) + constant(2) + bytes([values.MUL]), 'Float1', 4),
                           parameters=[('Tint', 'Vector', dict(R=1, G=.5, B=.25, A=1)), ('Speed', 'Scalar', 3)])
        self.assertEqual(values.Values(uniform, {}).buffer(), [1, .5, .25, 1, 6, 0, 0, 0])
        self.assertEqual(values.Values(uniform, dict(Speed=[5.0])).buffer()[4], 10)

    def test_a_single_number_spreads_and_parts_are_chosen_and_joined(self):
        code = constant(1, 2, 3) + struct.pack('<6B', values.SWIZZLE, 2, 2, 0, 0, 0) + constant(9) + bytes([values.APPEND]) + constant(1) + bytes([values.ADD])
        self.assertEqual(values.Values(material((code, 'Float3', 0)), {}).buffer()[:3], [4, 2, 10])

    def test_a_division_by_nothing_gives_nothing(self):
        self.assertEqual(values.Values(material((constant(1) + constant(0) + bytes([values.DIV]), 'Float1', 0)), {}).buffer()[0], 0)

    def test_what_it_does_not_know_is_refused(self):
        for code in (bytes([200]), bytes([values.ADD]), constant(1) + constant(2), struct.pack('<BB', values.CONSTANT, 7), parameter(4)):
            with self.assertRaises(Unknown):
                values.Values(material((code, 'Float1', 0)), {}).buffer()
        with self.assertRaises(Unknown):
            values.Values(material((constant(1), 'Double1', 0)), {}).buffer()
        with self.assertRaises(Unknown):
            values.Values(material((constant(1, 1), 'Float2', 7)), {}).buffer()


if __name__ == '__main__':
    unittest.main()
