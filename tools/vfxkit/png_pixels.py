"""Reads and writes plain 8-bit PNG pictures with the standard library alone (the map tools' own Python has nothing else)."""
import struct, zlib
from itertools import accumulate

SIGNATURE, CHANNELS = b'\x89PNG\r\n\x1a\n', {0: 1, 2: 3, 4: 2, 6: 4}


def chunk(kind, data): return struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data))


def paeth(a, b, c):
    p = a + b - c; x, y, z = abs(p - a), abs(p - b), abs(p - c)
    return a if x <= y and x <= z else b if y <= z else c


def read(data):
    """(width, height, RGBA bytes). Grey pictures repeat their value; a picture without opacity is opaque."""
    if data[:8] != SIGNATURE: raise ValueError('not a PNG picture')
    at, packed = 8, []
    while at < len(data):
        size, kind = struct.unpack_from('>I4s', data, at); body = data[at + 8:at + 8 + size]; at += 12 + size
        if kind == b'IHDR': width, height, depth, colour, _, _, interlaced = struct.unpack('>IIBBBBB', body)
        elif kind == b'IDAT': packed.append(body)
    if depth != 8 or colour not in CHANNELS or interlaced or not 0 < width <= 16384 or not 0 < height <= 16384: raise ValueError('an unusual kind of PNG picture')
    n = CHANNELS[colour]; stride = width * n; raw = zlib.decompress(b''.join(packed)); rows = []; before = bytes(stride)
    if len(raw) != height * (stride + 1): raise ValueError('a damaged PNG picture')
    low, high = int.from_bytes(b'\x7f' * stride, 'little'), int.from_bytes(b'\x80' * stride, 'little')
    for y in range(height):
        rule = raw[y * (stride + 1)]; row = raw[y * (stride + 1) + 1:(y + 1) * (stride + 1)]
        if rule == 1:
            line = bytearray(stride)
            for c in range(n): line[c::n] = bytes(v & 255 for v in accumulate(row[c::n]))
            row = bytes(line)
        elif rule == 2:
            a, b = int.from_bytes(row, 'little'), int.from_bytes(before, 'little'); row = ((a & low) + (b & low) ^ (a ^ b) & high).to_bytes(stride, 'little')
        elif rule in (3, 4):
            line = bytearray(row)
            for i in range(stride):
                left = line[i - n] if i >= n else 0; line[i] = line[i] + (left + before[i] >> 1 if rule == 3 else paeth(left, before[i], before[i - n] if i >= n else 0)) & 255
            row = bytes(line)
        elif rule: raise ValueError('a damaged PNG picture')
        rows.append(row); before = row
    pixels = b''.join(rows)
    if n == 4: return width, height, pixels
    out = bytearray(b'\xff' * (4 * width * height)); grey = n < 3
    for c in range(3): out[c::4] = pixels[0 if grey else c::n]
    if n == 2: out[3::4] = pixels[1::2]
    return width, height, bytes(out)


def write(width, height, rgba):
    stride = 4 * width; rows = b''.join(b'\0' + rgba[y * stride:(y + 1) * stride] for y in range(height))
    return SIGNATURE + chunk(b'IHDR', struct.pack('>IIBBBBB', width, height, 8, 6, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(rows, 6)) + chunk(b'IEND', b'')
