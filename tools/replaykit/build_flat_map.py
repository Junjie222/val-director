"""A flat stand-in map from one prepared match: grey floor tiles where the players stood. Not map geometry.

CLI: build_flat_map.py <match dir> <new out dir> --codename Jam --name Lotus
Writes flat-map.json (mvm-map-pack-1, placeholder) and flat-map.glb. The app draws it only while no real map is available.
"""
# Embedded Python does not add a script directory to its isolated search path.
import sys as _sys
from pathlib import Path as _Path
_sys.path.insert(0, str(_Path(__file__).resolve().parent))

import argparse
import array
import collections
import hashlib
import json
from pathlib import Path
import struct

TILE_CM = 200
# The recorded root is the capsule centre; the floor is this far below it.
FLOOR_BELOW_ROOT_CM = 100.15
LEVEL_GAP_CM = 250
# A sample this far from the middle of the match is an ultimate's own arena, not the map.
MAP_REACH_CM = 20000
FALLING_CM_S = 500
MAX_SAMPLES = 600000
NOTE = 'Flat stand-in: floor tiles where players stood in this replay. Not the real map.'


def need(condition, reason):
    if not condition:
        raise ValueError(reason)


def standing_samples(raw):
    """(x, y, floor z) in source centimetres, thinned evenly; falls and jumps are left out by their vertical speed."""
    need(raw[:8] == b'MVMTRK1\0' and struct.unpack_from('<I', raw, 8)[0] == 1, 'player track header')
    players = struct.unpack_from('<I', raw, 12)[0]
    need(1 <= players <= 10, 'player track count')
    directory = [struct.unpack_from('<iiq', raw, 16 + 16*i) for i in range(players)]
    stride = max(1, sum(count for _, count, _ in directory)//MAX_SAMPLES)
    for _, count, offset in directory:
        need(count > 0 and offset >= 16 + 16*players and offset + 25*count <= len(raw), 'player track directory')
        def column(index):
            values = array.array('i')
            values.frombytes(raw[offset + 4*count*index:offset + 4*count*(index + 1)])
            return values
        times, xs, ys, zs = column(0), column(2), column(3), column(4)
        for i in range(stride, count, stride):
            elapsed = times[i] - times[i-stride]
            if elapsed <= 0 or abs(zs[i] - zs[i-stride])/100 > FALLING_CM_S*elapsed/1000:
                continue
            yield xs[i]/100, ys[i]/100, zs[i]/100 - FLOOR_BELOW_ROOT_CM


def floor_tiles(samples):
    """{(tile x, tile y): [floor heights in cm]} with one ring of extra tiles, so nobody stands on an edge."""
    samples = list(samples)
    need(samples, 'no standing player position was recorded')
    middle = [sorted(axis)[len(samples)//2] for axis in zip(*samples)]
    cells = collections.defaultdict(list)
    for x, y, z in samples:
        if max(abs(x-middle[0]), abs(y-middle[1]), abs(z-middle[2])) <= MAP_REACH_CM:
            cells[int(x//TILE_CM), int(y//TILE_CM)].append(z)
    tiles = {}
    for cell, heights in cells.items():
        heights.sort()
        levels, start = [], 0
        for i in range(1, len(heights) + 1):
            if i == len(heights) or heights[i] - heights[i-1] > LEVEL_GAP_CM:
                group = heights[start:i]
                # The low end of the group is the floor; what is above it is mostly jumping.
                levels.append(group[len(group)//10])
                start = i
        tiles[cell] = levels
    ring = collections.defaultdict(list)
    for (x, y), levels in sorted(tiles.items()):
        for near in ((x+dx, y+dy) for dx in (-1, 0, 1) for dy in (-1, 0, 1) if dx or dy):
            for height in levels:
                if all(abs(height-other) > LEVEL_GAP_CM for other in tiles.get(near, []) + ring[near]):
                    ring[near].append(height)
    for cell, levels in ring.items():
        if levels:
            tiles[cell] = sorted(tiles.get(cell, []) + levels)
    return tiles


def glb(tiles):
    """Two checkered materials; metres, y up, as every map scene here (x, source z, source y)."""
    groups = [(array.array('f'), array.array('I')) for _ in range(2)]
    for (x, y), levels in sorted(tiles.items()):
        positions, indices = groups[(x + y) & 1]
        x0, x1, y0, y1 = (v*TILE_CM/100 for v in (x, x+1, y, y+1))
        for height in levels:
            h, base = height/100, len(positions)//3
            positions.extend((x0, h, y0, x0, h, y1, x1, h, y1, x1, h, y0))
            indices.extend((base, base+1, base+2, base, base+2, base+3))
    payload, views, accessors, primitives, materials = bytearray(), [], [], [], []
    def add(values, target, component, kind, count, **extra):
        views.append(dict(buffer=0, byteOffset=len(payload), byteLength=len(values)*4, target=target))
        payload.extend(values.tobytes())
        accessors.append(dict(bufferView=len(views)-1, componentType=component, count=count, type=kind, **extra))
        return len(accessors) - 1
    for (positions, indices), (name, grey) in zip(groups, (('Flat_Light', .62), ('Flat_Dark', .42))):
        if not positions:
            continue
        count = len(positions)//3
        bounds = dict(min=[min(positions[i::3]) for i in range(3)], max=[max(positions[i::3]) for i in range(3)])
        primitives.append(dict(attributes=dict(POSITION=add(positions, 34962, 5126, 'VEC3', count, **bounds),
                                               NORMAL=add(array.array('f', (0, 1, 0)*count), 34962, 5126, 'VEC3', count)),
                               indices=add(indices, 34963, 5125, 'SCALAR', len(indices)), material=len(materials)))
        materials.append(dict(name=name, doubleSided=True, pbrMetallicRoughness=dict(baseColorFactor=[grey, grey, grey, 1],
                                                                                    metallicFactor=0, roughnessFactor=1)))
    document = json.dumps(dict(asset=dict(version='2.0', generator='build_flat_map.py', extras=dict(note=NOTE)), scene=0,
        scenes=[dict(nodes=[0])], nodes=[dict(mesh=0, name='flat_map')], meshes=[dict(primitives=primitives)],
        materials=materials, accessors=accessors, bufferViews=views, buffers=[dict(byteLength=len(payload))]),
        separators=(',', ':')).encode()
    document += b' '*(-len(document) % 4)
    body = struct.pack('<II', len(document), 0x4E4F534A) + document + struct.pack('<II', len(payload), 0x004E4942) + bytes(payload)
    return struct.pack('<4sII', b'glTF', 2, 12 + len(body)) + body, len(primitives)


def build(match_dir, out, codename, name):
    match_dir, out = Path(match_dir), Path(out)
    need(not out.exists(), 'flat map output must be a new folder')
    raw = (match_dir/'player-tracks.bin').read_bytes()
    tiles = floor_tiles(standing_samples(raw))
    scene, leaves = glb(tiles)
    out.mkdir(parents=True)
    (out/'flat-map.glb').write_bytes(scene)
    manifest = dict(schema='mvm-map-pack-1', codename=codename, name=name, placeholder=True, note=NOTE,
        scene=dict(file='flat-map.glb', sha256=hashlib.sha256(scene).hexdigest(), leaves=leaves, tiles=sum(map(len, tiles.values()))),
        source_tracks_sha256=hashlib.sha256(raw).hexdigest(), layers={})
    (out/'flat-map.json').write_text(json.dumps(manifest, indent=1) + '\n', encoding='utf-8', newline='\n')
    return manifest


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('match'); parser.add_argument('out')
    parser.add_argument('--codename', required=True); parser.add_argument('--name', required=True)
    a = parser.parse_args()
    print(json.dumps(build(a.match, a.out, a.codename, a.name)['scene']))


if __name__ == '__main__':
    main()
