import hashlib
import json
from pathlib import Path
import struct
import tempfile
import unittest

import build_flat_map as flat


def tracks(players):
    """The track file with (time ms, x cm, y cm, z cm) rows for each player."""
    header, body = bytearray(b'MVMTRK1\0' + struct.pack('<II', 1, len(players))), bytearray()
    start = 16 + 16*len(players)
    for guid, rows in enumerate(players, 100):
        header += struct.pack('<iiq', guid, len(rows), start + len(body))
        times, x, y, z = zip(*rows)
        for values in (times, range(len(rows)), *([round(v*100) for v in axis] for axis in (x, y, z))):
            body += struct.pack('<%di' % len(rows), *values)
        body += bytes(5*len(rows))
    return bytes(header + body)


def walk(x0, x1, y, z, start=0):
    return [(start + i*50, x0 + (x1-x0)*i/100, y, z) for i in range(101)]


class FlatMapTests(unittest.TestCase):
    def tiles(self, *players):
        return flat.floor_tiles(flat.standing_samples(tracks(players)))

    def test_floor_is_under_the_feet_with_one_ring_around_the_path(self):
        tiles = self.tiles(walk(10, 990, 100, 500))
        self.assertEqual({x for x, _ in tiles}, set(range(-1, 6)))
        self.assertEqual({y for _, y in tiles}, {-1, 0, 1})
        self.assertTrue(all(abs(level - (500 - flat.FLOOR_BELOW_ROOT_CM)) < .01 for levels in tiles.values() for level in levels))

    def test_floors_above_each_other_stay_two_floors(self):
        tiles = self.tiles(walk(10, 990, 100, 500), walk(10, 990, 100, 1000))
        self.assertEqual([len(tiles[x, 0]) for x in range(5)], [2]*5)

    def test_falls_and_a_far_ultimate_arena_add_no_floor(self):
        fall = [(i*50, 3000, 3000, 5000 - 60*i) for i in range(60)]
        tiles = self.tiles(walk(10, 990, 100, 500) + [(6000 + i*50, 50000 + i, 0, -49900) for i in range(20)], fall)
        self.assertLessEqual(max(x for x, _ in tiles), 5)

    def test_one_player_who_never_moves_still_gets_a_floor(self):
        self.assertEqual(len(self.tiles([(i*50, 0, 0, 100) for i in range(10)])), 9)

    def test_glb_is_valid_and_pinned(self):
        with tempfile.TemporaryDirectory() as folder:
            folder = Path(folder)
            (folder/'player-tracks.bin').write_bytes(tracks([walk(10, 990, 100, 500)]))
            manifest = flat.build(folder, folder/'out', 'Jam', 'Lotus')
            data = (folder/'out/flat-map.glb').read_bytes()
            self.assertEqual(manifest, json.loads((folder/'out/flat-map.json').read_text()))
            self.assertEqual(hashlib.sha256(data).hexdigest(), manifest['scene']['sha256'])
            self.assertEqual(struct.unpack_from('<4sII', data), (b'glTF', 2, len(data)))
            size = struct.unpack_from('<I', data, 12)[0]
            document = json.loads(data[20:20+size])
            self.assertEqual(document['buffers'][0]['byteLength'], struct.unpack_from('<I', data, 20+size)[0])
            self.assertEqual(len(document['meshes'][0]['primitives']), manifest['scene']['leaves'])
            self.assertEqual(sum(a['count'] for a in document['accessors'] if a['type'] == 'SCALAR'), 6*manifest['scene']['tiles'])
            with self.assertRaisesRegex(ValueError, 'new folder'):
                flat.build(folder, folder/'out', 'Jam', 'Lotus')

    def test_a_track_without_a_standing_player_is_refused(self):
        with self.assertRaisesRegex(ValueError, 'no standing player'):
            self.tiles([(0, 0, 0, 0), (50, 0, 0, -9000)])
        with self.assertRaisesRegex(ValueError, 'header'):
            list(flat.standing_samples(b'not a track' + bytes(40)))


if __name__ == '__main__':
    unittest.main()
