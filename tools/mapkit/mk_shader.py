"""mapkit shader: turns the text of one compiled surface shader (Direct3D shader model 5) into GLSL that does the same (stdlib only).

Effect surfaces - light glows, water, mist, holograms - look the way they do because of what their own shader works out; no picture shows
it. The text comes from the installed game (MapShaders) and what is made of it stays in the prepared map on the same PC.
A register holds bits, not numbers, because compiled shaders read the same register as either. What this module does not know raises
Unknown, so a surface is left out and named instead of drawn wrong."""
import re
import struct

LETTERS = 'xyzw'
FLOAT, INT, UINT = 'f', 'i', 'u'
SAMPLERS = {'texture2d': 'sampler2D', 'texture3d': 'sampler3D', 'texturecube': 'samplerCube', 'texture2darray': 'sampler2DArray', 'buffer': 'samplerBuffer'}
PLACES = {'texture2d': 2, 'texture3d': 3, 'texturecube': 3, 'texture2darray': 3, 'buffer': 1}
# operation: (kind it reads, kind it writes, GLSL with a, b, c for its sources)
PLAIN = {
    'mov': (UINT, UINT, '{a}'), 'add': (FLOAT, FLOAT, '{a}+{b}'), 'mul': (FLOAT, FLOAT, '{a}*{b}'), 'mad': (FLOAT, FLOAT, '{a}*{b}+{c}'), 'div': (FLOAT, FLOAT, '{a}/{b}'),
    'max': (FLOAT, FLOAT, 'max({a},{b})'), 'min': (FLOAT, FLOAT, 'min({a},{b})'), 'sqrt': (FLOAT, FLOAT, 'sqrt({a})'), 'rsq': (FLOAT, FLOAT, 'inversesqrt({a})'),
    'rcp': (FLOAT, FLOAT, '1.0/{a}'), 'exp': (FLOAT, FLOAT, 'exp2({a})'), 'log': (FLOAT, FLOAT, 'log2({a})'), 'frc': (FLOAT, FLOAT, 'fract({a})'),
    'round_ni': (FLOAT, FLOAT, 'floor({a})'), 'round_pi': (FLOAT, FLOAT, 'ceil({a})'), 'round_z': (FLOAT, FLOAT, 'trunc({a})'), 'round_ne': (FLOAT, FLOAT, 'roundEven({a})'),
    'deriv_rtx': (FLOAT, FLOAT, 'dFdx({a})'), 'deriv_rtx_coarse': (FLOAT, FLOAT, 'dFdxCoarse({a})'), 'deriv_rtx_fine': (FLOAT, FLOAT, 'dFdxFine({a})'),
    'deriv_rty': (FLOAT, FLOAT, '-dFdy({a})'), 'deriv_rty_coarse': (FLOAT, FLOAT, '-dFdyCoarse({a})'), 'deriv_rty_fine': (FLOAT, FLOAT, '-dFdyFine({a})'),
    'iadd': (INT, INT, '{a}+{b}'), 'imad': (INT, INT, '{a}*{b}+{c}'), 'umad': (UINT, UINT, '{a}*{b}+{c}'), 'imax': (INT, INT, 'max({a},{b})'), 'imin': (INT, INT, 'min({a},{b})'),
    'umax': (UINT, UINT, 'max({a},{b})'), 'umin': (UINT, UINT, 'min({a},{b})'), 'ineg': (INT, INT, '-{a}'),
    'ishl': (UINT, UINT, '{a}<<({b}&31u)'), 'ushr': (UINT, UINT, '{a}>>({b}&31u)'), 'and': (UINT, UINT, '{a}&{b}'), 'or': (UINT, UINT, '{a}|{b}'), 'xor': (UINT, UINT, '{a}^{b}'),
    'not': (UINT, UINT, '~{a}'), 'itof': (INT, FLOAT, '{v}({a})'), 'utof': (UINT, FLOAT, '{v}({a})'), 'ftoi': (FLOAT, INT, '{i}({a})'), 'ftou': (FLOAT, UINT, '{u}(max({a},0.0))'),
    'f16tof32': (UINT, FLOAT, 'halfIn({a})'), 'countbits': (UINT, INT, 'bitCount({a})'),
}
COMPARE = {'ge': (FLOAT, 'greaterThanEqual', '>='), 'lt': (FLOAT, 'lessThan', '<'), 'eq': (FLOAT, 'equal', '=='), 'ne': (FLOAT, 'notEqual', '!='),
           'ige': (INT, 'greaterThanEqual', '>='), 'ilt': (INT, 'lessThan', '<'), 'ieq': (INT, 'equal', '=='), 'ine': (INT, 'notEqual', '!='),
           'uge': (UINT, 'greaterThanEqual', '>='), 'ult': (UINT, 'lessThan', '<')}
HEAD = '''#version 430 core
#define F(x) uintBitsToFloat(x)
#define I(x) ivec4(x)
float halfIn(uint a){return unpackHalf2x16(a).x;}vec2 halfIn(uvec2 a){return vec2(halfIn(a.x),halfIn(a.y));}vec3 halfIn(uvec3 a){return vec3(halfIn(a.xy),halfIn(a.z));}vec4 halfIn(uvec4 a){return vec4(halfIn(a.xy),halfIn(a.zw));}
'''


class Unknown(Exception):
    """This shader does something the translation does not cover."""


def vec(kind, n):
    return {FLOAT: 'float', INT: 'int', UINT: 'uint'}[kind] if n == 1 else {FLOAT: 'vec', INT: 'ivec', UINT: 'uvec'}[kind] + str(n)


def split(text):
    """Operands at the outer level."""
    parts, depth, at = [], 0, ''
    for ch in text:
        depth += (ch in '([') - (ch in ')]')
        if ch == ',' and depth == 0:
            parts.append(at.strip())
            at = ''
        else:
            at += ch
    return parts + [at.strip()] if at.strip() else parts


def bits(text):
    """The 32 bits a printed constant stands for."""
    t = text.strip()
    try:
        if t.lower().startswith('0x'):
            return int(t, 16) & 0xffffffff
        if re.fullmatch(r'-?\d+', t):
            return int(t) & 0xffffffff
        return struct.unpack('<I', struct.pack('<f', float(t)))[0]
    except (ValueError, OverflowError) as error:
        raise Unknown('constant ' + t) from error


class Shader:
    """One translated shader: `glsl`, and what it reads: buffers {slot: size in vec4}, pictures [(texture slot, sampler slot, kind)],
    ins / outs [(semantic, index, slot)]. `flat` are the slots a pixel shader takes from one corner instead of between them."""

    def __init__(self, text, flat=()):
        self.flat = set(flat)
        self.buffers, self.kinds, self.pictures, self.ins, self.outs = {}, {}, {}, [], []
        self.temps, self.arrays, self.table, self.lines, self.depth = 0, {}, [], [], 1
        self.pixel = None
        lines = [line.rstrip() for line in text.splitlines()]
        self.signature(lines)
        pending = None
        for line in lines:
            line = line.strip()
            if not line or line.startswith('//') or re.match(r'^(factory=|SRT )', line):
                continue
            if pending is not None or line.startswith('dcl_immediateConstantBuffer'):  # its rows are printed over several lines
                pending = (pending or '') + line
                if pending.count('{') == pending.count('}'):
                    self.constants(pending)
                    pending = None
                continue
            if re.fullmatch(r'[a-z]s_\d_\d', line):
                if line[:2] not in ('ps', 'vs'):
                    raise Unknown('stage ' + line)
                self.pixel = line.startswith('ps')
            elif line.startswith('dcl_'):
                self.declare(line)
            else:
                self.step(line)
        if self.pixel is None:
            raise Unknown('no shader text')
        self.glsl = self.write()

    # ---- what the shader is given
    def signature(self, lines):
        table = None
        for line in lines:
            if line.startswith('// Input signature'):
                table = self.ins
            elif line.startswith('// Output signature'):
                table = self.outs
            m = re.match(r'//\s*([A-Za-z_]+)\s+(\d+)\s+([xyzw ]{4})\s+(\d+)\s+(\S+)\s+(float|uint|int)', line)
            if m and table is not None:
                table.append((m[1].upper(), int(m[2]), int(m[4]), m[5], m[6]))
            elif re.match(r'//\s*SV_Depth', line):
                raise Unknown('own depth')

    def constants(self, text):
        self.table = [[bits(x) for x in row.split(',')] for row in re.findall(r'\{\s*([^{}]+?)\s*\}', text)]
        if not self.table or any(len(row) != 4 for row in self.table):
            raise Unknown('constant table')

    def declare(self, line):
        if m := re.match(r'dcl_constantbuffer (?:CB|cb)(\d+)\[(\d+)\]', line):
            self.buffers[int(m[1])] = int(m[2])
        elif m := re.match(r'dcl_resource_(\w+)(?:\s*\([^)]*\))+ t(\d+)', line):
            if m[1] not in SAMPLERS:
                raise Unknown('resource ' + m[1])
            self.kinds[int(m[2])] = m[1]
        elif m := re.match(r'dcl_temps (\d+)', line):
            self.temps = int(m[1])
        elif m := re.match(r'dcl_indexableTemp x(\d+)\[(\d+)\]', line):
            self.arrays[int(m[1])] = int(m[2])
        elif m := re.match(r'dcl_input_ps constant v(\d+)', line):
            self.flat.add(int(m[1]))
        elif not re.match(r'dcl_(globalFlags|input|output|sampler)', line) or 'oDepth' in line or 'oMask' in line:
            raise Unknown(line.split()[0])

    # ---- operands
    def source(self, text, kind, places):
        """One operand as GLSL, of the given kind, giving the components `places` of what is printed."""
        minus = text.startswith('-')
        text = text[1:] if minus else text
        size = text.startswith('|')
        text = text.strip('|')
        n = len(places)
        if text.startswith('l('):
            values = [bits(x) for x in text[2:-1].split(',')]
            chosen = [values[p] if len(values) > 1 else values[0] for p in places]
            body = '%s(%s)' % (vec(UINT, n), ','.join('0x%08xu' % v for v in chosen))
        else:
            m = re.fullmatch(r'(cb\d+|icb|x\d+|r\d+|v\d+)((?:\[[^\]]*\])*)(?:\.([xyzw]+))?', text)
            if not m:
                raise Unknown('operand ' + text)
            swizzle = m[3] or 'xyzw'
            picked = ''.join(swizzle[p] if len(swizzle) > 1 else swizzle for p in places)
            body = m[1] + ''.join('[' + self.index(x) + ']' for x in re.findall(r'\[([^\]]*)\]', m[2])) + '.' + picked
        if kind == FLOAT:
            body = 'F(' + body + ')'
        elif kind == INT:
            body = vec(INT, n) + '(' + body + ')'
        if size:
            body = '(%s&0x7fffffffu)' % body if kind == UINT else 'abs(' + body + ')'
        if minus and kind == UINT:  # turning the sign of a number that is only copied
            return '(%s^0x80000000u)' % body
        return '(-%s)' % body if minus else body

    def index(self, text):
        m = re.fullmatch(r'\s*(?:(r\d+)\.([xyzw])\s*\+\s*)?(\d+)\s*|\s*(r\d+)\.([xyzw])\s*', text)
        if not m:
            raise Unknown('place ' + text)
        if m[4]:
            return 'int(%s.%s)' % (m[4], m[5])
        return 'int(%s.%s)+%s' % (m[1], m[2], m[3]) if m[1] else m[3]

    @staticmethod
    def target(text):
        """(name or None, component places) an operation writes."""
        text = re.sub(r'\[precise(\([xyzw]*\))?\]\s*', '', text)
        if text == 'null':
            return None, []
        m = re.fullmatch(r'((?:r|o)\d+|x\d+\[[^\]]*\])(?:\.([xyzw]+))?', text)
        if not m:
            raise Unknown('target ' + text)
        return m[1], [LETTERS.index(c) for c in (m[2] or 'xyzw')]

    def put(self, name, places, body, kind, saturate=False):
        if name is None:
            return
        if m := re.fullmatch(r'(x\d+)\[(.*)\]', name):
            name = '%s[%s]' % (m[1], self.index(m[2]))
        if saturate:
            body = 'min(max(%s,0.0),1.0)' % body
        if kind == FLOAT:
            body = 'floatBitsToUint(%s)' % body
        elif kind == INT:
            body = '%s(%s)' % (vec(UINT, len(places)), body)
        self.say('%s.%s=%s;' % (name, ''.join(LETTERS[p] for p in places), body))

    def say(self, text):
        self.lines.append(' ' * self.depth + text)

    # ---- operations
    def step(self, line):
        op, _, rest = line.partition(' ')
        rest = rest.strip()
        rest = re.sub(r'^\[precise(?:\([xyzw]*\))?\]\s*', '', rest)
        m = re.match(r'([a-z_0-9]+)', op)
        name = m[1] if m else op
        extra = op[len(name):] + ('' if not rest.startswith('(') else '')
        if name in ('if_z', 'if_nz', 'breakc_z', 'breakc_nz', 'discard_z', 'discard_nz', 'continuec_z', 'continuec_nz', 'retc_z', 'retc_nz'):
            what, test = name.rsplit('_', 1)
            condition = '%s%s0u' % (self.source(rest, UINT, [0]), '==' if test == 'z' else '!=')
            if what == 'if':
                self.say('if(%s){' % condition)
                self.depth += 1
            else:
                self.say('if(%s)%s;' % (condition, {'breakc': 'break', 'discard': 'discard', 'continuec': 'continue', 'retc': 'return'}[what]))
            return
        if name in ('else', 'endif', 'endloop', 'endswitch', 'loop', 'break', 'continue', 'ret', 'default', 'case', 'switch', 'nop'):
            return self.flow(name, rest)
        saturate = name.endswith('_sat')
        name = name[:-4] if saturate else name
        if re.match(r'(sample|ld|gather4|resinfo|lod)', name):
            return self.picture(name, extra, rest, saturate)
        parts = split(rest)
        if name == 'sincos':
            for target, function in zip(parts[:2], ('sin', 'cos')):
                where, places = self.target(target)
                if where:
                    self.say('%s p%s=%s;' % (vec(FLOAT, len(places)), function, '%s(%s)' % (function, self.source(parts[2], FLOAT, places))))
            for target, function in zip(parts[:2], ('sin', 'cos')):  # both are worked out before either is written
                where, places = self.target(target)
                if where:
                    self.put(where, places, 'p' + function, FLOAT, saturate)
            self.wrap(sum(1 for t in parts[:2] if t != 'null') * 2)
            return
        if name in ('imul', 'umul'):
            if parts[0] != 'null':
                raise Unknown(name + ' high part')
            where, places = self.target(parts[1])
            self.put(where, places, '%s*%s' % tuple(self.source(p, UINT if name == 'umul' else INT, places) for p in parts[2:]), UINT if name == 'umul' else INT)
            return
        if name == 'udiv':
            values = [(self.target(t), i) for i, t in enumerate(parts[:2])]
            count = 0
            for (where, places), i in values:
                if where:
                    a, b = (self.source(p, UINT, places) for p in parts[2:])
                    self.say('%s q%d=%s%s%s;' % (vec(UINT, len(places)), i, a, '/%'[i], b))
                    count += 1
            for (where, places), i in values:
                if where:
                    self.put(where, places, 'q%d' % i, UINT)
            self.wrap(count * 2)
            return
        where, places = self.target(parts[0])
        n = len(places)
        if name in ('dp2', 'dp3', 'dp4'):
            across = list(range(int(name[2])))
            body = 'dot(%s,%s)' % tuple(self.source(p, FLOAT, across) for p in parts[1:])
            self.put(where, places, body if n == 1 else '%s(%s)' % (vec(FLOAT, n), body), FLOAT, saturate)
        elif name == 'movc':
            test, yes, no = parts[1], self.source(parts[2], UINT, places), self.source(parts[3], UINT, places)
            test = self.source(test, UINT, places)
            self.put(where, places, '%s!=0u?%s:%s' % (test, yes, no) if n == 1 else 'mix(%s,%s,notEqual(%s,%s(0u)))' % (no, yes, test, vec(UINT, n)), UINT)
            if saturate:
                raise Unknown('movc_sat')
        elif name in COMPARE:
            kind, function, sign = COMPARE[name]
            a, b = (self.source(p, kind, places) for p in parts[1:])
            self.put(where, places, '(%s%s%s)?0xffffffffu:0u' % (a, sign, b) if n == 1 else 'mix(%s(0u),%s(0xffffffffu),%s(%s,%s))' % (vec(UINT, n), vec(UINT, n), function, a, b), UINT)
        elif name in ('ubfe', 'ibfe', 'bfi', 'ishr'):
            self.put(where, places, self.fields(name, parts[1:], places), UINT)
        elif name in PLAIN:
            reads, writes, pattern = PLAIN[name]
            if name == 'mov' and saturate:
                reads = writes = FLOAT
            if name == 'mov' and any(p.startswith(('-', '|', '-|')) for p in parts[1:]):
                reads = writes = FLOAT
            values = dict(zip('abc', (self.source(p, reads, places) for p in parts[1:])))
            self.put(where, places, pattern.format(**values, v=vec(FLOAT, n), i=vec(INT, n), u=vec(UINT, n)), writes, saturate)
        else:
            raise Unknown('operation ' + name)

    def wrap(self, count):
        """Puts the last lines into braces of their own, so that their helper names can be used again."""
        at = len(self.lines) - count
        self.lines[at:] = [' ' * self.depth + '{' + ''.join(x.strip() for x in self.lines[at:]) + '}']

    def fields(self, name, parts, places):
        out = []
        for p in places:  # these work on one component at a time
            v = [self.source(x, INT if name in ('ibfe', 'ishr') and i == (2 if name == 'ibfe' else 0) else UINT, [p]) for i, x in enumerate(parts)]
            if name == 'ishr':
                out.append('uint(%s>>int(%s&31u))' % (v[0], v[1]))
            elif name == 'bfi':
                out.append('bitfieldInsert(%s,%s,int(%s&31u),int(%s&31u))' % (v[3], v[2], v[1], v[0]))
            else:
                out.append('uint(bitfieldExtract(%s,int(%s&31u),int(%s&31u)))' % (v[2], v[1], v[0]))
        return out[0] if len(out) == 1 else '%s(%s)' % (vec(UINT, len(out)), ','.join(out))

    def flow(self, name, rest):
        if name == 'nop':
            return
        if name in ('endif', 'endloop', 'endswitch'):
            self.depth -= 1
            return self.say('}')
        if name == 'else':
            self.depth -= 1
            self.say('}else{')
            self.depth += 1
        elif name == 'loop':
            self.say('for(;;){')
            self.depth += 1
        elif name == 'switch':
            self.say('switch(int(%s)){' % self.source(rest, UINT, [0]))
            self.depth += 1
        elif name == 'case':
            self.say('case %d:' % struct.unpack('<i', struct.pack('<I', bits(re.sub(r'^l\(|\)$', '', rest))))[0])
        elif name == 'default':
            self.say('default:')
        else:
            self.say({'break': 'break;', 'continue': 'continue;', 'ret': 'return;'}[name])

    def picture(self, name, extra, rest, saturate):
        while rest.startswith('('):
            extra += rest[:rest.index(')') + 1]
            rest = rest[rest.index(')') + 1:].strip()
        rest = re.sub(r'^\[precise(?:\([xyzw]*\))?\]\s*', '', rest)
        name = name.replace('_indexable', '')
        offset = None
        if '_aoffimmi' in name:
            name = name.replace('_aoffimmi', '')
            m = re.match(r'\((-?\d+),(-?\d+),(-?\d+)\)', extra)
            if not m:
                raise Unknown('picture step')
            offset = [int(m[i]) for i in (1, 2, 3)]
        parts = split(rest)
        where, places = self.target(parts[0])
        slots = [i for i, p in enumerate(parts) if re.match(r't\d+', p)]
        if not slots:
            raise Unknown(name + ' without a picture')
        m = re.fullmatch(r't(\d+)(?:\.([xyzw]+))?', parts[slots[0]])
        slot, swizzle = int(m[1]), m[2] or 'xyzw'
        kind = self.kinds.get(slot)
        if kind is None:
            raise Unknown('undeclared picture')
        n, out = PLACES[kind], ''.join(swizzle[p] if len(swizzle) > 1 else swizzle for p in places)
        across, step = list(range(n)), ''
        if offset is not None:
            size = 2 if kind == 'texture2darray' else n
            step = ',' + ('int(%d)' % offset[0] if size == 1 else 'ivec%d(%s)' % (size, ','.join(map(str, offset[:size]))))
        if name == 'ld':
            place = self.source(parts[1], INT, across)
            handle = self.handle(slot, None, kind)
            body = 'texelFetch(%s,%s)' % (handle, place) if kind == 'buffer' else 'texelFetch%s(%s,%s,%s%s)' % ('Offset' if step else '', handle, place, self.source(parts[1], INT, [3]), step)
        elif name == 'resinfo':
            level, handle = self.source(parts[1], INT, [0]), self.handle(slot, None, kind)
            size = 'textureSize(%s,%s)' % (handle, level)
            two = kind in ('texture2d', 'texturecube')
            body = 'vec4(%s,%s)' % ('vec2(%s),0.0' % size if two else 'vec3(%s)' % size, 'float(textureQueryLevels(%s))' % handle)
        else:
            if len(parts) < 4 or not re.fullmatch(r's\d+', parts[3]):
                raise Unknown(name)
            handle, place = self.handle(slot, int(parts[3][1:]), kind), self.source(parts[1], FLOAT, across)
            o = 'Offset' if step else ''
            if not self.pixel and name in ('sample', 'sample_b'):
                raise Unknown('level of detail outside a pixel shader')
            if name == 'sample':
                body = 'texture%s(%s,%s%s)' % (o, handle, place, step)
            elif name == 'sample_b':
                body = 'texture%s(%s,%s%s,%s)' % (o, handle, place, step, self.source(parts[4], FLOAT, [0]))
            elif name == 'sample_l':
                body = 'textureLod%s(%s,%s,%s%s)' % (o, handle, place, self.source(parts[4], FLOAT, [0]), step)
            elif name == 'sample_d':
                flat = [0, 1] if kind == 'texture2darray' else across
                down = self.source(parts[5], FLOAT, flat)
                body = 'textureGrad%s(%s,%s,%s,%s%s)' % (o, handle, place, self.source(parts[4], FLOAT, flat), down, step)
            elif name == 'lod':
                body = 'vec4(textureQueryLod(%s,%s),0.0,0.0)' % (handle, place)
            else:
                raise Unknown(name)
        self.put(where, places, '%s.%s' % (body, out), FLOAT, saturate)

    def handle(self, slot, sampler, kind):
        self.pictures[(slot, sampler)] = kind
        return 't%d_%s' % (slot, 'x' if sampler is None else sampler)

    # ---- the finished text
    def write(self):
        out = [HEAD]
        out += ['layout(std140) uniform B%d{uvec4 cb%d[%d];};' % (k, k, n) for k, n in sorted(self.buffers.items())]
        out += ['uniform %s t%d_%s;' % (SAMPLERS[kind], t, 'x' if s is None else s) for (t, s), kind in sorted(self.pictures.items(), key=lambda x: (x[0][0], -1 if x[0][1] is None else x[0][1]))]
        if self.table:
            out.append('const uvec4 icb[%d]=uvec4[](%s);' % (len(self.table), ','.join('uvec4(%s)' % ','.join('0x%08xu' % v for v in row) for row in self.table)))
        for i in range(self.temps):
            out.append('uvec4 r%d=uvec4(0u);' % i)
        out += ['uvec4 x%d[%d];' % (k, n) for k, n in sorted(self.arrays.items())]
        start, end = [], []
        if self.pixel:
            # The app's side: uPixel holds the height of the picture, the nearest distance drawn and whether solid things may cover this surface;
            # uScene holds their depth the way the game keeps it, nearest distance / distance.
            out.append('uniform vec4 uPixel;uniform sampler2D uScene;')
            end.append('if(uPixel.z>0.5&&texelFetch(uScene,ivec2(gl_FragCoord.x,uPixel.x-gl_FragCoord.y),0).r>uPixel.y*gl_FragCoord.w)discard;')
        for semantic, number, slot, system, form in self.ins:
            if ('uvec4 v%d=uvec4(0u);' % slot) not in out:
                out.append('uvec4 v%d=uvec4(0u);' % slot)
            if semantic == 'SV_POSITION':
                start.append('v%d=floatBitsToUint(vec4(gl_FragCoord.x,uPixel.x-gl_FragCoord.y,uPixel.y*gl_FragCoord.w,1.0/gl_FragCoord.w));' % slot)
            elif semantic == 'SV_ISFRONTFACE':
                out.append('uniform bool uTurned;')
                start.append('v%d.x=(gl_FrontFacing!=uTurned)?0xffffffffu:0u;' % slot)
            elif semantic == 'SV_VERTEXID':
                start.append('v%d.x=uint(gl_VertexID);' % slot)
            elif semantic == 'SV_INSTANCEID':
                start.append('v%d.x=uint(gl_InstanceID);' % slot)
            elif semantic.startswith('SV_'):
                raise Unknown(semantic)
            elif self.pixel:
                line = ('flat ' if slot in self.flat else '') + 'in vec4 way%d;' % slot
                if line not in out:
                    out.append(line)
                    start.append('v%d=floatBitsToUint(way%d);' % (slot, slot))
            else:
                out.append('layout(location=%d) in vec4 a_%d;' % (number, number))
                start.append('v%d=floatBitsToUint(a_%d);' % (slot, number))
        for semantic, number, slot, system, form in self.outs:
            if ('uvec4 o%d=uvec4(0u);' % slot) not in out:
                out.append('uvec4 o%d=uvec4(0u);' % slot)
            if semantic == 'SV_TARGET':
                if number == 0:
                    out.append('layout(location=0) out vec4 result;')
                    end.append('result=F(o%d);' % slot)
            elif semantic == 'SV_POSITION':
                end.append('gl_Position=F(o%d);' % slot)
            elif semantic.startswith('SV_'):
                raise Unknown(semantic)
            else:
                line = ('flat ' if slot in self.flat else '') + 'out vec4 way%d;' % slot
                if line not in out:
                    out.append(line)
                    end.append('way%d=F(o%d);' % (slot, slot))
        return '\n'.join(out + ['void shade(){'] + self.lines + ['}', 'void main(){'] + start + [' shade();'] + end + ['}', ''])


def pair(vertex, pixel):
    """Both shaders of one surface, translated, handing over the same things. Buffers and pictures carry v or p in front, because one
    program holds both shaders and each counts its own from 0."""
    pixel = Shader(pixel)
    vertex = Shader(vertex, pixel.flat)
    if vertex.pixel or not pixel.pixel:
        raise Unknown('stages')
    given = {(s, n): slot for s, n, slot, _, _ in vertex.outs}
    for semantic, number, slot, _, _ in pixel.ins:
        if not semantic.startswith('SV_') and given.get((semantic, number)) != slot:
            raise Unknown('what the shaders hand over')
    for shader, stage in ((vertex, 'v'), (pixel, 'p')):
        shader.glsl = re.sub(r'\b(B\d+\{|cb\d+\[|t\d+_(?:x|\d+)\b)', stage + r'\1', shader.glsl)
    return vertex, pixel


def resource_table(data):
    """The compiled shader's own list of where its pictures and samplers come from: {'t': {slot: (buffer slot, place)}, 's': {...}}."""
    at = 4

    def numbers():
        nonlocal at
        n = struct.unpack_from('<I', data, at)[0]
        at += 4
        if n > 4096 or at + 4 * n > len(data):
            raise Unknown('resource table')
        found = struct.unpack_from('<%dI' % n, data, at)
        at += 4 * n
        return found

    def entries(table):
        found = {}
        for buffer in range(16):
            if buffer >= len(table) or not table[buffer]:
                continue
            for value in table[table[buffer]:]:
                if value == 0xffffffff or value >> 24 != buffer:
                    break
                found[value & 0xff] = (buffer, value >> 8 & 0xffff)
        return found
    views, samplers, _unordered, _hashes, textures = (numbers() for _ in range(5))
    return dict(t={**entries(views), **entries(textures)}, s=entries(samplers))
