"""Minimal stdlib GLB 2.0 reader/writer for the mapkit scene assembler.

Reads interleaved or tightly packed accessors (float32, uint8/16/32) through memoryview casts; writes one-buffer GLBs.
Does not decode images, interpret materials or validate the full glTF schema; the app's own importer stays the authority."""
import json
import math
import struct
from array import array

COMPONENT = {5120: ('b', 1), 5121: ('B', 1), 5122: ('h', 2), 5123: ('H', 2), 5125: ('I', 4), 5126: ('f', 4)}
WIDTH = {'SCALAR': 1, 'VEC2': 2, 'VEC3': 3, 'VEC4': 4, 'MAT4': 16}
assert array('I').itemsize == 4 and array('f').itemsize == 4 and array('H').itemsize == 2


class Glb:
    """A parsed GLB: .doc (JSON dict) and .blob (bytes of the first buffer)."""

    def __init__(self, data):
        if len(data) < 20 or struct.unpack_from('<I', data, 0)[0] != 0x46546C67 or struct.unpack_from('<I', data, 4)[0] != 2:
            raise ValueError('not a GLB 2 container')
        length = struct.unpack_from('<I', data, 12)[0]
        if struct.unpack_from('<I', data, 16)[0] != 0x4E4F534A:
            raise ValueError('first chunk is not JSON')
        self.json_bytes = length
        self.doc = json.loads(bytes(data[20:20 + length]))
        at = 20 + length
        self.blob = b''
        if at + 8 <= len(data):
            blen, kind = struct.unpack_from('<II', data, at)
            if kind == 0x004E4942:
                self.blob = memoryview(data)[at + 8:at + 8 + blen]

    @classmethod
    def read(cls, path):
        with open(path, 'rb') as f:
            return cls(f.read())

    def accessor(self, index):
        """Returns (count, width, flat array of values) for an accessor: array('f') for floats, array of the component
        type for integers; normalized integers are returned as floats scaled to 0..1."""
        a = self.doc['accessors'][index]
        code, size = COMPONENT[a['componentType']]
        width = WIDTH[a['type']]
        count = a['count']
        if 'bufferView' not in a:
            return count, width, array('f', bytes(4 * count * width))
        v = self.doc['bufferViews'][a['bufferView']]
        start = v.get('byteOffset', 0) + a.get('byteOffset', 0)
        stride = v.get('byteStride') or width * size
        if stride % size or start % size:
            fmt = '<' + code * width  # unaligned layout: struct per element
            values = array(code)
            for i in range(count):
                values.extend(struct.unpack_from(fmt, self.blob, start + i * stride))
        else:
            span = (count - 1) * stride + width * size if count else 0
            view = self.blob[start:start + span]
            raw = bytes(view) + b'\0' * ((-len(view)) % size)
            flat = array(code)
            flat.frombytes(raw)
            step = stride // size
            if step == width:
                values = flat[:count * width]
            else:
                values = array(code, bytes(size * count * width))
                for c in range(width):
                    values[c::width] = flat[c::step][:count]
        if a.get('normalized'):
            scale = {5121: 255.0, 5123: 65535.0, 5120: 127.0, 5122: 32767.0}[a['componentType']]
            values = array('f', (x / scale for x in values))
        return count, width, values


class GlbWriter:
    """Accumulates bufferViews/accessors into one binary buffer and writes a GLB."""

    def __init__(self, asset):
        self.doc = dict(asset=asset, scene=0, scenes=[dict(nodes=[])], nodes=[], meshes=[], materials=[],
                        textures=[], images=[], samplers=[], accessors=[], bufferViews=[], buffers=[])
        self.bin = bytearray()

    def view(self, data, target=None):
        while len(self.bin) % 4:
            self.bin.append(0)
        row = dict(buffer=0, byteOffset=len(self.bin), byteLength=len(data))
        if target is not None:
            row['target'] = target
        self.bin.extend(data)
        self.doc['bufferViews'].append(row)
        return len(self.doc['bufferViews']) - 1

    def floats(self, values, kind, bounds=False):
        width = WIDTH[kind]
        arr = values if isinstance(values, array) and values.typecode == 'f' else array('f', values)
        if len(arr) == 0 or len(arr) % width:
            raise ValueError('empty or ragged float accessor')
        row = dict(bufferView=self.view(arr.tobytes(), 34962), componentType=5126, count=len(arr) // width, type=kind)
        if bounds:
            row['min'] = [min(arr[c::width]) for c in range(width)]
            row['max'] = [max(arr[c::width]) for c in range(width)]
        self.doc['accessors'].append(row)
        return len(self.doc['accessors']) - 1

    def indices(self, values):
        arr = values if isinstance(values, array) and values.typecode == 'I' else array('I', values)
        if len(arr) == 0 or len(arr) % 3:
            raise ValueError('empty or non-triangle index accessor')
        self.doc['accessors'].append(dict(bufferView=self.view(arr.tobytes(), 34963), componentType=5125, count=len(arr), type='SCALAR'))
        return len(self.doc['accessors']) - 1

    def image(self, png_bytes, name):
        self.doc['images'].append(dict(name=name, bufferView=self.view(png_bytes), mimeType='image/png'))
        return len(self.doc['images']) - 1

    def encode(self):
        while len(self.bin) % 4:
            self.bin.append(0)
        self.doc['buffers'] = [dict(byteLength=len(self.bin))]
        for key in ('textures', 'images', 'samplers', 'materials'):
            if not self.doc[key]:
                del self.doc[key]
        encoded = json.dumps(self.doc, separators=(',', ':'), allow_nan=False).encode('utf-8')
        while len(encoded) % 4:
            encoded += b' '
        total = 12 + 8 + len(encoded) + 8 + len(self.bin)
        return (struct.pack('<III', 0x46546C67, 2, total) + struct.pack('<II', len(encoded), 0x4E4F534A) + encoded +
                struct.pack('<II', len(self.bin), 0x004E4942) + bytes(self.bin)), len(encoded)


# ---- UE <-> glTF transforms (same conventions as environment-coverage-pass assemble_comprehensive_art.py)
def quat_matrix(q, t, s):
    """4x4 row-list matrix (column-vector convention) = T * R(q) * S, UE centimetres."""
    x, y, z, w = q
    n = math.sqrt(x * x + y * y + z * z + w * w)
    if not (abs(n * n - 1) < .005):
        raise ValueError('non-unit quaternion %r' % (q,))
    x, y, z, w = x / n, y / n, z / n, w / n
    r = [[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
         [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
         [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]]
    return [[r[i][0] * s[0], r[i][1] * s[1], r[i][2] * s[2], t[i]] for i in range(3)] + [[0.0, 0.0, 0.0, 1.0]]


def matmul(a, b):
    return [[sum(a[i][k] * b[k][j] for k in range(4)) for j in range(4)] for i in range(4)]


def transpose(m):
    return [[m[j][i] for j in range(4)] for i in range(4)]


def apply(m, p):
    return [m[i][0] * p[0] + m[i][1] * p[1] + m[i][2] * p[2] + m[i][3] for i in range(3)]


def det3(m):
    return (m[0][0] * (m[1][1] * m[2][2] - m[1][2] * m[2][1]) - m[0][1] * (m[1][0] * m[2][2] - m[1][2] * m[2][0]) +
            m[0][2] * (m[1][0] * m[2][1] - m[1][1] * m[2][0]))


def ue_to_gltf_node(world):
    """UE world matrix (cm, Z-up, column-vector rows) -> glTF node matrix (metres, Y-up), column-major list of 16.
    Swap = permutation (x, z, y); rotation part P R P, translation P t / 100."""
    p = [0, 2, 1]
    m = [[world[p[i]][p[j]] for j in range(3)] + [world[p[i]][3] * .01] for i in range(3)] + [[0.0, 0.0, 0.0, 1.0]]
    return [m[r][c] for c in range(4) for r in range(4)]


def gltf_node_to_ue(matrix16):
    """Inverse of ue_to_gltf_node for verification."""
    m = [[matrix16[c * 4 + r] for c in range(4)] for r in range(4)]
    p = [0, 2, 1]
    return [[m[p[i]][p[j]] for j in range(3)] + [m[p[i]][3] * 100] for i in range(3)] + [[0.0, 0.0, 0.0, 1.0]]


def png_info(data):
    """(width, height, colour type, has tRNS) from PNG bytes without decoding pixels."""
    if data[:8] != b'\x89PNG\r\n\x1a\n':
        raise ValueError('not a PNG')
    w, h, depth, ctype = struct.unpack('>IIBB', data[16:26])
    trns = b'tRNS' in data[:min(len(data), 1 << 16)]
    return w, h, ctype, trns
