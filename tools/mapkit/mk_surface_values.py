"""mapkit surface values: what a compiled material's constant buffer holds for one material instance (stdlib only).

The game keeps short programs next to a shader that work out its constants from the material's parameters. They are run here once, with the
values the instance and its parents set. A step this module does not know raises Unknown, so the surface is left out and named."""
import base64
import math
import struct

from mk_shader import Unknown

ONE = {'Float1': 1, 'Float2': 2, 'Float3': 3, 'Float4': 4, 'Int1': 1, 'Int2': 2, 'Int3': 3, 'Int4': 4, 'Bool1': 1}
NOP, ZERO, CONSTANT, PARAMETER, ADD, SUB, MUL, DIV, FMOD, MIN, MAX, CLAMP, SIN, COS, TAN, ASIN, ACOS, ATAN, ATAN2, DOT, CROSS, SQRT, RCP, LENGTH, NORMALIZE, SATURATE, ABS, FLOOR, CEIL, \
    ROUND, TRUNC, SIGN, FRAC, FRACTIONAL, LOG2, LOG10, SWIZZLE, APPEND, TEXTURE_SIZE, TEXEL_SIZE = range(40)


def spread(a, b):
    """Two values with as many components as the longer one."""
    n = max(len(a), len(b))
    return (a * n if len(a) == 1 else a + [0.0] * (n - len(a))), (b * n if len(b) == 1 else b + [0.0] * (n - len(b)))


def safe(function, *values):
    try:
        return function(*values)
    except (ValueError, ZeroDivisionError, OverflowError):
        return 0.0


def rounded(x):
    return math.floor(x + .5)


SINGLE = {SIN: math.sin, COS: math.cos, TAN: math.tan, ASIN: math.asin, ACOS: math.acos, ATAN: math.atan, SQRT: math.sqrt, RCP: lambda x: 1 / x, SATURATE: lambda x: min(max(x, 0.0), 1.0),
          ABS: abs, FLOOR: math.floor, CEIL: math.ceil, ROUND: rounded, TRUNC: math.trunc, SIGN: lambda x: (x > 0) - (x < 0), FRAC: lambda x: x - math.floor(x),
          FRACTIONAL: lambda x: x - math.trunc(x), LOG2: math.log2, LOG10: math.log10}
DOUBLE = {ADD: lambda a, b: a + b, SUB: lambda a, b: a - b, MUL: lambda a, b: a * b, DIV: lambda a, b: a / b, FMOD: math.fmod, MIN: min, MAX: max, ATAN2: math.atan2}


class Values:
    """The numbers of one material: `values` {parameter: [components]} over the shader's own defaults."""

    def __init__(self, uniform, values, texture_size=None):
        self.uniform, self.values, self.texture_size = uniform, values, texture_size
        self.code = base64.b64decode(uniform['UniformPreshaderData']['Data'] or '')
        self.types = uniform['UniformPreshaderData'].get('StructTypes') or []

    def parameter(self, index):
        rows = self.uniform['UniformNumericParameters']
        if index >= len(rows):
            raise Unknown('parameter place')
        row = rows[index]
        kind, name = row['ParameterType'], row['ParameterInfo']['Name']
        value = self.values.get(name) if row['ParameterInfo'].get('Association', 'GlobalParameter') == 'GlobalParameter' else None
        if value is None:
            value = row.get('Value')
        if isinstance(value, dict):
            value = [float(value[k]) for k in ('R', 'G', 'B', 'A')]
        elif isinstance(value, bool):
            value = [float(value)]
        elif isinstance(value, (int, float)):
            value = [float(value)]
        if not isinstance(value, list) or kind not in ('Scalar', 'Vector', 'StaticSwitch') or not all(isinstance(v, (int, float)) for v in value):
            raise Unknown('parameter ' + str(kind))
        return list(value)

    def run(self, at, size):
        """The value one of the programs ends with."""
        code, end, stack = self.code, at + size, []

        def take(form):
            nonlocal at
            values = struct.unpack_from('<' + form, code, at)
            at += struct.calcsize('<' + form)
            return values[0] if len(values) == 1 else values
        if end > len(code):
            raise Unknown('value program')
        try:
            while at < end:
                op = take('B')
                if op == NOP:
                    continue
                if op == ZERO:
                    stack.append([0.0] * self.width(take('B')))
                elif op == CONSTANT:
                    kind = take('B')
                    n = self.width(kind)
                    stack.append([float(v) for v in struct.unpack_from('<%d%s' % (n, 'f' if kind <= 4 else 'i'), code, at)])
                    at += 4 * n
                elif op == PARAMETER:
                    stack.append(self.parameter(take('H')))
                elif op in SINGLE:
                    stack.append([float(safe(SINGLE[op], v)) for v in stack.pop()])
                elif op in DOUBLE:
                    b, a = stack.pop(), stack.pop()
                    a, b = spread(a, b)
                    stack.append([float(safe(DOUBLE[op], x, y)) for x, y in zip(a, b)])
                elif op == CLAMP:
                    high, low, a = stack.pop(), stack.pop(), stack.pop()
                    a, low = spread(a, low)
                    a, high = spread(a, high)
                    stack.append([min(max(x, y), z) for x, y, z in zip(a, low, high)])
                elif op == DOT:
                    a, b = spread(stack.pop(), stack.pop())
                    stack.append([sum(x * y for x, y in zip(a, b))])
                elif op == LENGTH:
                    stack.append([math.sqrt(sum(v * v for v in stack.pop()))])
                elif op == NORMALIZE:
                    a = stack.pop()
                    size_of = math.sqrt(sum(v * v for v in a))
                    stack.append([v / size_of if size_of else 0.0 for v in a])
                elif op == CROSS:
                    b, a = stack.pop(), stack.pop()
                    stack.append([a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]])
                elif op == SWIZZLE:
                    n, *places = take('5B')
                    a = stack.pop()
                    stack.append([(a[p] if p < len(a) else a[0] if len(a) == 1 else 0.0) for p in places[:n]])
                elif op == APPEND:
                    b, a = stack.pop(), stack.pop()
                    stack.append(a + b)
                elif op in (TEXTURE_SIZE, TEXEL_SIZE):
                    index = self.texture(take)
                    size_of = self.texture_size(index) if self.texture_size else None
                    if not size_of:
                        raise Unknown('picture size')
                    stack.append([float(v) if op == TEXTURE_SIZE else 1.0 / v for v in size_of])
                else:
                    raise Unknown('value step %d' % op)
        except (IndexError, struct.error) as error:
            raise Unknown('value program') from error
        if len(stack) != 1 or at != end:
            raise Unknown('value program')
        return stack[0]

    @staticmethod
    def texture(take):
        take('I')  # name
        take('i')  # layer
        take('B')
        return take('i')

    @staticmethod
    def width(kind):
        if not 1 <= kind <= 4 and not 9 <= kind <= 12:  # Float1..4, Int1..4
            raise Unknown('value type %d' % kind)
        return (kind - 1) % 4 + 1

    def buffer(self):
        """The buffer's numbers, four to a row."""
        rows = max(self.uniform.get('UniformPreshaderBufferSize') or 0, 0)
        if rows > 4096:
            raise Unknown('buffer size')
        numbers = [0.0] * (4 * rows)
        fields = self.uniform['UniformPreshaderFields']
        for program in self.uniform['UniformPreshaders']:
            value = self.run(program['OpcodeOffset'], program['OpcodeSize'])
            for field in fields[program['FieldIndex']:program['FieldIndex'] + program['NumFields']]:
                n = ONE.get(field['Type'])
                if n is None or not field['Type'].startswith('Float'):
                    raise Unknown('field ' + str(field['Type']))
                part = (value * n if len(value) == 1 else value + [0.0] * 4)[field['ComponentIndex']:field['ComponentIndex'] + n]
                at = field['BufferOffset']
                if at + n > len(numbers):
                    raise Unknown('field place')
                numbers[at:at + n] = part
        return numbers
