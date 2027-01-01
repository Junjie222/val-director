"""mapkit shader: turns the text of one compiled surface shader (Direct3D shader model 5) into GLSL that does the same (stdlib only).

Effect surfaces - light glows, water, mist, holograms - look the way they do because of what their own shader works out; no picture shows
it. The text comes from the installed game (MapShaders) and what is made of it stays in the prepared map on the same PC.
A register holds bits, not numbers, because compiled shaders read the same register as either. What this module does not know raises
Unknown, so a surface is left out and named instead of drawn wrong."""
import re
import struct

LETTERS = 'xyzw'
FLOAT, INT, UINT = 'f', 'i', 'u'
SAMPLERS = {'texture2d': 'sampler2D', 'texture3d': 'sampler3D', 'texturecube': 'samplerCube', 'texture2darray': 'sampler2DArray', 'texture2dms': 'sampler2D', 'buffer': 'samplerBuffer'}
PLACES = {'texture2d': 2, 'texture3d': 3, 'texturecube': 3, 'texture2darray': 3, 'texture2dms': 2, 'buffer': 1}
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
uvec2 pick(uvec2 a,uvec2 b,bvec2 c){return uvec2(c.x?b.x:a.x,c.y?b.y:a.y);}uvec3 pick(uvec3 a,uvec3 b,bvec3 c){return uvec3(pick(a.xy,b.xy,c.xy),c.z?b.z:a.z);}uvec4 pick(uvec4 a,uvec4 b,bvec4 c){return uvec4(pick(a.xy,b.xy,c.xy),pick(a.zw,b.zw,c.zw));}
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
        self.buffers, self.kinds, self.pictures, self.ins, self.outs, self.masks = {}, {}, {}, [], [], {}
        self.temps, self.arrays, self.table, self.lines, self.depth = 0, {}, [], [], 1
        self.loose, self.given = set(), []  # buffers filled inside the shader, and what the app fills for them (mark)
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
                if table is self.ins:  # where in its register the value lies; several small ones can share a register
                    self.masks[(m[1].upper(), int(m[2]))] = m[3].replace(' ', '')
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
            body = '%s!=0u?%s:%s' % (test, yes, no) if n == 1 else 'pick(%s,%s,notEqual(%s,%s(0u)))' % (no, yes, test, vec(UINT, n))
            self.put(where, places, 'F(%s)' % body if saturate else body, FLOAT if saturate else UINT, saturate)
        elif name in COMPARE:
            kind, function, sign = COMPARE[name]
            a, b = (self.source(p, kind, places) for p in parts[1:])
            self.put(where, places, '(%s%s%s)?0xffffffffu:0u' % (a, sign, b) if n == 1 else 'pick(%s(0u),%s(0xffffffffu),%s(%s,%s))' % (vec(UINT, n), vec(UINT, n), function, a, b), UINT)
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
        if name == 'ldms' and kind == 'texture2dms':  # this app's depth has one value for each pixel, so whichever of the game's several is asked for
            body = 'texelFetch(%s,%s,0)' % (self.handle(slot, None, kind), self.source(parts[1], INT, across))
        elif kind == 'texture2dms':
            raise Unknown(name)
        elif name == 'ld':
            place = self.source(parts[1], INT, across)
            handle = self.handle(slot, None, kind)
            body = 'texelFetch(%s,%s)' % (handle, place) if kind == 'buffer' else 'texelFetch%s(%s,%s,%s%s)' % ('Offset' if step else '', handle, place, self.source(parts[1], INT, [3]), step)
        elif name == 'resinfo':
            level, handle = self.source(parts[1], INT, [0]), self.handle(slot, None, kind)
            size = 'textureSize(%s,%s)' % (handle, level)
            two = kind in ('texture2d', 'texturecube')
            body = 'vec4(%s,%s)' % ('vec2(%s),0.0' % size if two else 'vec3(%s)' % size, 'float(textureQueryLevels(%s))' % handle)
        else:
            by = re.fullmatch(r's(\d+)(?:\.([xyzw]))?', parts[3]) if len(parts) > 3 else None
            if not by or bool(by[2]) != (name == 'gather4'):
                raise Unknown(name)
            handle, place = self.handle(slot, int(by[1]), kind), self.source(parts[1], FLOAT, across)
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
            elif name == 'gather4':
                body = 'textureGather%s(%s,%s%s,%d)' % (o, handle, place, step, LETTERS.index(by[2]))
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
            # What is behind comes through a surface by its cover, wholly (adding ones) or in the surface's own colour (multiplying ones): uPixel.w 0, 1, 2;
            # nothing comes through a solid one, 3.
            # uStrength weakens or strengthens what comes out: its light, and its cover.
            out.append('uniform vec4 uPixel;uniform vec2 uStrength=vec2(1.0);uniform sampler2D uScene;layout(location=1) out vec4 through;')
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
                    end.append('result=F(o%d)*uStrength.xxxy;if(uPixel.w>1.5&&uPixel.w<2.5)result.rgb=1.0-(1.0-result.rgb)*uStrength.y;through=uPixel.w>2.5?vec4(0.0):uPixel.w>1.5?vec4(result.rgb,1.0):vec4(uPixel.w>0.5?1.0:1.0-clamp(result.a,0.0,1.0));' % slot)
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
        shader.glsl = in_front(shader.glsl, stage)
    return vertex, pixel


def in_front(glsl, stage):
    return re.sub(r'\b(B\d+\{|cb\d+\[|t\d+_(?:x|\d+)\b)', stage + r'\1', glsl)


# ---- particles
# What the game's own first shader of a sprite, a mesh particle or a trail would hand over, worked out from numbers the app gives for each
# corner and each particle. The game's own reads them from packed streams; the second shader, which makes the look, is the game's.
CORNERS = '''#version 430 core
layout(std140) uniform vB0{vec4 view[93];};
layout(std140) uniform vB1{vec4 air[6];};
layout(location=0) in vec3 a_place;layout(location=1) in vec3 a_tangent;layout(location=2) in vec4 a_normal;layout(location=3) in vec4 a_uv;layout(location=4) in vec4 a_colour;layout(location=5) in vec4 a_uv2;
layout(location=6) in vec4 i_x;layout(location=7) in vec4 i_y;layout(location=8) in vec4 i_z;layout(location=9) in vec4 i_colour;layout(location=10) in vec4 i_dynamic;
layout(location=11) in vec4 i_middle;layout(location=12) in vec4 i_size;layout(location=13) in vec4 i_speed;layout(location=14) in vec4 i_first;layout(location=15) in vec4 i_second;
'''
START = ''' mat3 turn=mat3(i_x.xyz,i_y.xyz,i_z.xyz);vec3 at=vec3(i_x.w,i_y.w,i_z.w),eye=view[89].xyz,near=turn*a_place+(at-eye);
MOVEvec4 clip=near.x*view[0]+near.y*view[1]+near.z*view[2]+view[3];
 mat3 lean=mat3(cross(turn[1],turn[2]),cross(turn[2],turn[0]),cross(turn[0],turn[1]));float side=dot(turn[0],lean[0])<0.0?-1.0:1.0;vec3 across=turn*a_tangent,out_=lean*a_normal.xyz*side;across/=max(length(across),1e-9);out_/=max(length(out_),1e-9);
 vec2 first=a_uv.xy*i_first.xy+i_first.zw,second=a_uv.xy*i_second.xy+i_second.zw;mat3 back=inverse(turn);
 float far=length(near),fall=max(air[1].y*near.z,-127.0),thick=abs(fall)>0.01?(1.0-exp2(-fall))/fall:0.6931472-0.2402265*fall,clear=max(clamp(exp2(-air[1].x*thick*max(far-air[1].w,0.0)),0.0,1.0),air[3].w);vec4 fog=vec4(air[3].rgb*(1.0-clear),clear);
'''
TINT = {'mark': 'i_colour', 'sprite': 'i_colour', 'mesh': 'i_colour', 'plain': 'i_colour', 'trail': 'a_colour*i_colour'}
EVERY = {('TEXCOORD', 7): 'fog', ('TEXCOORD', 8): 'vec4(near,clip.w)', ('TEXCOORD', 9): 'vec4(near,0.0)', ('TEXCOORD', 10): 'vec4(across,i_size.w)', ('TEXCOORD', 11): 'vec4(out_,a_normal.w*side)', ('OUTCLIPDIST', 0): 'vec4(1.0)',
         ('PARTICLE_POSITION', 0): 'vec4(i_middle.xyz-eye,i_middle.w)', ('PARTICLE_VELOCITY', 0): 'i_speed', ('PARTICLE_TIME', 0): 'vec4(i_size.z)', ('PARTICLE_SIZE', 0): 'vec4(i_size.xy,0.0,0.0)',
         ('PARTICLE_LIGHTING_OFFSET', 0): 'vec4(0.0)', ('PARTICLE_SUBUVS', 0): 'vec4(first,second)'}
HANDED = {
    'mark': {('COLOR', 0): 'TINT'},
    'sprite': {('TEXCOORD', 1): 'i_dynamic', ('TEXCOORD', 2): 'TINT', ('TEXCOORD', 3): 'vec4(first,first)', ('TEXCOORD', 4): 'vec4(first,first)', ('TEXCOORD', 5): 'vec4(first,first)'},
    'mesh': {('COLOR', 0): 'a_colour', ('COLOR', 1): 'TINT', ('COLOR', 2): 'i_dynamic', ('TEXCOORD', 0): 'a_uv', ('TEXCOORD', 1): 'a_uv2', ('TEXCOORD', 12): 'vec4(second,i_size.w,0.0)', ('TEXCOORD', 13): 'vec4(first,0.0,0.0)',
             **{('PARTICLE_LOCAL_TO_WORLD', k): 'vec4(turn[0][%d],turn[1][%d],turn[2][%d],at[%d])' % ((k,) * 4) for k in range(3)},
             **{('PARTICLE_WORLD_TO_LOCAL', k): 'vec4(back[0][%d],back[1][%d],back[2][%d],-(back*at)[%d])' % ((k,) * 4) for k in range(3)}},
    'plain': {('COLOR', 0): 'a_colour', ('TEXCOORD', 0): 'a_uv', ('TEXCOORD', 1): 'a_uv2'},  # a mesh of the thing itself: one of it, in its own colours
    'trail': {('PACKED_TEXCOORDS', 0): 'a_uv', ('TEXCOORD', 3): 'TINT', ('TEXCOORD', 4): 'i_dynamic'},
}


# Materials that move their corners do it in the game's own first shader. That one then runs beside the made one, fed with the same numbers
# where the engine's packed streams would be, and says where the corner goes: kind -> (name of its buffer of the engine's stream, the rows of it
# that are filled, what fills them). ga_N are its streams, gcbN its buffers; LOCAL and STREAM stand for the places of two of those.
MOVED = {
    'mesh': ('MeshParticleVF', {0, 2, 3}, ''' vec2 cell=mix(i_first.xy,vec2(1.0),lessThan(abs(i_first.xy),vec2(1e-6)));gcbSTREAM[0]=floatBitsToUint(vec4(cell,cell));ga_0=vec4(a_place,1.0);ga_1=vec4(a_tangent,0.0);ga_2=a_normal;ga_3=a_colour;ga_4=vec4(a_uv.xy,0.0,1.0);ga_5=vec4(a_uv.zw,0.0,1.0);ga_6=vec4(a_uv2.xy,0.0,1.0);ga_7=vec4(a_uv2.zw,0.0,1.0);
 ga_8=vec4(turn[0].x,turn[1].x,turn[2].x,at.x);ga_9=vec4(turn[0].y,turn[1].y,turn[2].y,at.y);ga_10=vec4(turn[0].z,turn[1].z,turn[2].z,at.z);ga_11=intBitsToFloat(ivec4(round(vec4(i_first.zw/cell,i_second.zw/cell))));ga_12=vec4(i_size.wz,0.0,0.0);ga_13=i_dynamic;ga_14=i_colour;ga_15=i_speed;
'''),
    # The engine turns and widens a sprite here itself: it gets the directions and the size the app has worked out, and no turn of its own.
    'sprite': ('SpriteVF', {*range(0, 7), 8, 9, 10}, ''' vec2 wide=max(vec2(length(turn[0]),length(turn[1])),vec2(1e-6));vec3 rightward=turn[0]/wide.x,downward=turn[1]/wide.y,centre=i_middle.xyz,off=at-centre;vec2 sheet=max(round(1.0/max(abs(i_first.xy),vec2(1e-6))),vec2(1.0)),image=floor(min(i_first.zw,i_first.zw+i_first.xy)*sheet+0.5);
 ga_0=vec4(centre.x*F(gcbLOCAL[6].xyz)+centre.y*F(gcbLOCAL[7].xyz)+centre.z*F(gcbLOCAL[8].xyz)+F(gcbLOCAL[9].xyz),i_size.z);ga_1=vec4(ga_0.xyz,0.0);ga_2=vec4(wide*vec2(i_first.x<0.0?-1.0:1.0,i_first.y<0.0?-1.0:1.0),0.0,image.x+image.y*sheet.x);ga_3=i_colour;ga_4=vec4(a_uv.xy,0.0,1.0);ga_5=i_dynamic;
 gcbSTREAM[0]=floatBitsToUint(vec4(rightward,1.0));gcbSTREAM[1]=floatBitsToUint(vec4(downward,1.0));gcbSTREAM[5]=floatBitsToUint(vec4(sheet,1.0/sheet));gcbSTREAM[10]=floatBitsToUint(vec4(dot(off,rightward)/wide.x,dot(off,downward)/wide.y,0.0,0.0));
'''),
    # A trail comes with its corners in place; where it was a moment ago only gives its direction.
    'trail': ('BeamTrailVF', set(range(5)), ''' vec3 placed=turn*a_place+at;ga_0=vec4(placed,i_size.z);ga_1=vec4(placed-turn*a_tangent,0.0);ga_2=vec4(0.0);ga_3=a_uv;ga_4=a_colour*i_colour;ga_5=i_dynamic;
 gcbSTREAM[0]=floatBitsToUint(vec4(normalize(vec3(view[0].x,view[1].x,view[2].x)),0.0));gcbSTREAM[1]=floatBitsToUint(vec4(normalize(vec3(view[0].y,view[1].y,view[2].y)),0.0));
'''),
    'plain': ('LocalVF', {0, 1}, ''' ga_0=vec4(a_place,1.0);gcbSTREAM[0]=uvec4(0xffffffffu,4u,0u,0u);
'''),
}
# What a mesh of the thing itself reads from the engine's streams by number: four pairs of texture coordinates, two directions, one colour a corner.
# Where the two shaders hand over texture coordinates, or what the material puts in their place.
COORDINATES = {'mesh': range(0, 7), 'plain': range(0, 7), 'sprite': range(3, 7), 'trail': ()}
STREAMS = {0: 'streamedAt', 3: 'streamedAcross', 4: 'streamedColour'}
READ = '''vec4 streamedAt(int i){i-=gl_VertexID*4;return vec4(i==0?a_uv.xy:i==1?a_uv.zw:i==2?a_uv2.xy:a_uv2.zw,0.0,1.0);}
vec4 streamedAcross(int i){return i-gl_VertexID*2==0?vec4(a_tangent,0.0):a_normal;}
vec4 streamedColour(int i){return a_colour;}
vec4 streamedNothing(int i){return vec4(0.0);}
'''


def moving(text, kind, names, streams):
    """The game's first shader, ready to be run beside the made one: `names` {buffer slot: name}, `streams` {picture slot: its place in the
    engine's stream, None for one that is not needed}. Its `glsl` holds what it declares and does, `fill` what gives it its numbers."""
    if kind not in MOVED:
        raise Unknown('corners it moves itself')
    name, rows, fill = MOVED[kind]
    shader = Shader(text)
    if shader.pixel:
        raise Unknown('stages')
    end = next((slot for semantic, number, slot, _, _ in shader.outs if (semantic, number) == ('TEXCOORD', 8)), None)
    if end is None:
        raise Unknown('corners it moves itself')
    own = {slot for slot, given in names.items() if given == name}
    loose = {slot for slot, given in names.items() if given == ''}  # numbers of the call itself, all 0 here
    body = shader.glsl[len(HEAD):].split('void main(){')[0]
    body = '\n'.join(line for line in body.split('\n') if not re.match(r'(layout\(location=\d+\) |flat )?(in|out) vec4 ', line))
    for slot in own | loose:
        used = {int(x) if x.isdigit() else None for x in re.findall(r'\bcb%d\[([^\]]*)\]' % slot, body.split('void shade()', 1)[1])}
        if not used <= (rows if slot in own else {0}):
            raise Unknown('%s row' % name)
        size = max(shader.buffers[slot], max(rows) + 1 if slot in own else 1)
        body = re.sub(r'layout\(std140\) uniform B%d\{uvec4 cb%d\[\d+\];\};' % (slot, slot), 'uvec4 cb%d[%d];' % (slot, size), body)
        fill = re.sub(r'gcbSTREAM\b', 'gcb%d' % slot, fill) if slot in own else fill
        fill = ' for(int i=0;i<%d;i++)gcb%d[i]=uvec4(0u);\n' % (size, slot) + fill
    if 'STREAM' in fill:
        raise Unknown('corners it moves itself')
    for slot, given in names.items():
        if given == 'View':  # which camera: the world's is the first
            body = re.sub(r'\bcb%d\[int\(r\d+\.[xyzw]\)\+(8|9|10|11)\]' % slot, lambda m: 'cb%d[%d]' % (slot, int(m[1]) - 8), body)
        elif given == 'Primitive':
            fill = fill.replace('gcbLOCAL', 'gcb%d' % slot)
    if 'LOCAL' in fill:
        raise Unknown('corners it moves itself')
    for slot, place in streams.items():
        if place is not None and (kind != 'plain' or place not in STREAMS):
            raise Unknown('corners it moves itself')
        body = re.sub(r'uniform samplerBuffer t%d_x;\n?' % slot, '', body)
        body = re.sub(r'texelFetch\(t%d_x,' % slot, (STREAMS[place] if place is not None else 'streamedNothing') + '(', body)
    starts = ''.join('v%d.x=uint(gl_%s);' % (slot, 'VertexID' if semantic == 'SV_VERTEXID' else 'InstanceID') if semantic.startswith('SV_') else 'v%d=floatBitsToUint(ga_%d);' % (slot, number) for semantic, number, slot, _, _ in shader.ins)
    shader.glsl = in_front(body, 'g')
    shader.fill = ' vec3 still=near;\n' + fill + ' ' + starts + 'shade();near=F(o%d).xyz;\n ' % end
    shader.taken = own | loose
    shader.streams = set(streams)
    return shader


def own_corners(pixel, kind, first=None):
    """The first shader for a particle's second one: every register it reads, filled by the names of what lies in it. `first` is the game's own
    first one (moving), where the material does something there: what it hands over in place of the texture coordinates is taken from it too."""
    given, registers = {**EVERY, **HANDED[kind]}, {}
    if first:
        given[('TEXCOORD', 9)] = 'vec4(still,0.0)'
    for semantic, number, slot, _, _ in pixel.ins:
        if semantic.startswith('SV_'):
            continue
        mask = pixel.masks[(semantic, number)]
        if first and (semantic == 'TEXCOORD' and number in COORDINATES[kind] or semantic == 'PACKED_TEXCOORDS'):
            if (semantic, number, slot) not in {row[:3] for row in first.outs}:
                raise Unknown('its own texture coordinates')
            registers.setdefault(slot, []).append('way%d.%s=F(o%d).%s;' % (slot, mask, slot, mask))
            continue
        value = given.get((semantic, number))
        if value is None:
            raise Unknown('what the shaders hand over: %s%d' % (semantic, number))
        registers.setdefault(slot, []).append('way%d.%s=(%s).%s;' % (slot, mask, value.replace('TINT', TINT[kind]), LETTERS[:len(mask)]))
    beside = [HEAD.split('\n', 1)[1] + READ + ''.join('vec4 ga_%d=vec4(0.0);' % k for k in range(16)), first.glsl] if first else []
    out = [CORNERS] + beside + ['%sout vec4 way%d;' % ('flat ' if slot in pixel.flat else '', slot) for slot in sorted(registers)]
    return '\n'.join(out + ['void main(){', START.replace('MOVE', first.fill if first else ' ')] + [' way%d=vec4(0.0);' % slot + ''.join(lines) for slot, lines in sorted(registers.items())] + [' gl_Position=clip;', '}', ''])


def alone(text, kind, first=None):
    """A particle's second shader with the first one made for it; names as in pair(). `first` as in own_corners()."""
    pixel = Shader(text)
    if not pixel.pixel:
        raise Unknown('stages')
    corners = own_corners(pixel, kind, first)
    pixel.glsl = in_front(pixel.glsl, 'p')
    return corners, pixel


# ---- marks on the ground
# A mark is a box, drawn by its sides. The game's second shader finds the solid thing behind each pixel in the frame's depth and asks where in the box it
# lies: X through the ground, Z and Y across the picture. What it needs for that are numbers of the call itself, which no list names: the way from a
# pixel and its depth into the box (four rows), the box's axes and place (four), one over the lengths of those axes, its X axis, how much of it shows.
# In front of them a shader may have the light where the mark lies, and the way to the light; those names are read from what the shader does with them.
# A third one there is the far square of the world the box lies in, counted in steps of 2097152 units: always the first one on a map.
MARK = ''.join('flat %%s vec4 mark%d;' % k for k in range(4)) + ''.join('flat %%s vec4 boxed%d;' % k for k in range(3))
MARKED = ''.join(' {vec4 h=view[%d];mark%d=vec4(back*(h.xyz-(at-eye)*h.w)*2.0,h.w);}' % (60 + k, k) for k in range(4)) + ''.join(' boxed%d=vec4(turn[%d],at[%d]);' % (k, k, k) for k in range(3)) + '\n'
FAR = 'vec4(0.0)'
FRONT = {0: {}, 1: {0: 'shine[1]'}, 2: {0: 'kept[13]', 1: 'shine[1]'}, 3: {0: 'kept[13]', 1: 'shine[1]', 2: FAR}}
LIT = {'shine': ('sun', 2), 'kept': ('indirect', 14)}


def mark(text, slot=0):
    """The shader of a mark on the ground with the first one made for it, as alone(). `slot` holds the numbers of the call."""
    pixel = Shader(text)
    row = re.search(r'\bmul r\d+\.xyzw, v\d+\.yyyy, cb%d\[(\d+)\]\.xyzw' % slot, text)
    if not pixel.pixel or slot not in pixel.buffers or not row or int(row[1]) - 1 not in FRONT:
        raise Unknown('numbers of a mark on the ground')
    first = int(row[1]) - 1
    front = FRONT[first]
    used = {int(x) if x.isdigit() else None for x in re.findall(r'\bcb%d\[([^\]]*)\]' % slot, pixel.glsl.split('void shade()', 1)[1])}
    if not used <= {*front, *range(first, first + 11)} or FAR in front.values() and 2 in used and not re.search(r'\bcb%d\[2\]\.\w+, l\((0x00000000, )?0x4a000000' % slot, text):
        raise Unknown('numbers of a mark on the ground')
    rows = {**front, **{first + k: 'mark%d' % k for k in range(4)}, **{first + 4 + k: 'vec4(boxed%d.xyz*0.5,0.0)' % k for k in range(3)}, first + 7: 'vec4(boxed0.w,boxed1.w,boxed2.w,1.0)',
            first + 8: 'vec4(2.0/max(vec3(length(boxed0.xyz),length(boxed1.xyz),length(boxed2.xyz)),vec3(1e-6)),0.0)', first + 9: 'vec4(normalize(boxed0.xyz),0.0)', first + 10: 'vec4(1.0)'}
    lights = sorted({value.split('[')[0] for at, value in front.items() if at in used and value != FAR})
    pixel.loose = {slot}
    pixel.given = [dict(block='p' + name, kind=LIT[name][0], rows=LIT[name][1]) for name in lights]
    size = max(pixel.buffers[slot], first + 11)
    block = 'layout(std140) uniform B%d{uvec4 cb%d[%d];};' % (slot, slot, pixel.buffers[slot])
    glsl = pixel.glsl.replace(block, 'uvec4 cb%d[%d];' % (slot, size) + ''.join('layout(std140) uniform p%s{vec4 %s[%d];};' % (name, name, LIT[name][1]) for name in lights) + MARK.replace('%s', 'in'))
    fill = ''.join('cb%d[%d]=floatBitsToUint(%s);' % (slot, at, value) for at, value in sorted(rows.items()) if at in used)
    if block not in pixel.glsl or glsl.count('void main(){') != 1:
        raise Unknown('numbers of a mark on the ground')
    pixel.glsl = in_front(glsl.replace('void main(){', 'void main(){' + fill), 'p')
    corners = own_corners(pixel, 'mark')
    head, body = corners.split('void main(){')
    return head + MARK.replace('%s', 'out') + '\nvoid main(){' + body.replace(' gl_Position=clip;', MARKED + ' gl_Position=clip;'), pixel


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
