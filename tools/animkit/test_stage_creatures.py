"""Tests for the ability creatures' animations. Synthetic data only; no game files are read."""
import hashlib, json, struct, sys, tempfile, unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import stage_creatures as kit

RIG = kit.RIGS[0]


def glb():
    """Two bones, the second 1 m above the first (glTF Y), both bound where they stand."""
    inverse = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, -1, 0, 1]
    document = json.dumps({'nodes': [{'name': 'Root', 'children': [1]}, {'name': 'Head', 'translation': [0, 1, 0]}], 'skins': [{'joints': [0, 1], 'inverseBindMatrices': 0}],
                           'accessors': [{'bufferView': 0, 'count': 2}], 'bufferViews': [{}]}).encode()
    document += b' ' * (-len(document) % 4); data = struct.pack('<32f', *inverse)
    return b'glTF' + struct.pack('<II', 2, 28 + len(document) + len(data)) + struct.pack('<I4s', len(document), b'JSON') + document + struct.pack('<I4s', len(data), b'BIN\0') + data


class CreatureTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(); self.addCleanup(folder.cleanup); self.root = Path(folder.name)
        data = glb(); name = f'meshes/{hashlib.sha256(data).hexdigest()}.glb'; self.effects = self.root / 'effects'; (self.effects / 'meshes').mkdir(parents=True); (self.effects / name).write_bytes(data)
        (self.effects / 'native-vfx.json').write_text(json.dumps({'meshes': {RIG['mesh']: {'file': name}, 'other': {'glb': False}}}), encoding='utf-8'); self.found = {'wingman': name}

    def clip(self, state, rise=0.0, spin=False):
        """Three frames; the head rises by `rise` cm a frame, and the root turns a quarter about UE Z when asked to."""
        folder = self.root / 'export' / 'anims' / 'Anims'; folder.mkdir(parents=True, exist_ok=True); name = RIG['clips'][state]; turn = (0, 0, .70710678, .70710678) if spin else (0, 0, 0, 1)
        (folder / (name + '.json')).write_text(json.dumps({'Name': name, 'NumFrames': 3, 'SequenceLength': .1, 'Bones': [{'Name': 'Root'}, {'Name': 'Head'}]}), encoding='utf-8-sig')
        (folder / (name + '.f32')).write_bytes(b''.join(struct.pack('<20f', *turn, 5 * f, 0, 0, 1, 1, 1, 0, 0, 0, 1, 0, 0, 100 + rise * f, 1, 1, 1) for f in range(3)))

    def stage(self):
        left = kit.stage({'wingman': self.root / 'export'}, self.effects, self.found, self.root / 'out'); manifest = self.root / 'out' / 'creatures.json'
        return left, json.loads(manifest.read_text(encoding='utf-8')) if manifest.is_file() else None

    def test_the_bundle_must_hold_the_mesh_unchanged(self):
        self.assertEqual(kit.bundled_meshes(self.effects), self.found); self.assertEqual(kit.bundled_meshes(self.root), {})
        (self.effects / self.found['wingman']).write_bytes(b'changed'); self.assertEqual(kit.bundled_meshes(self.effects), {})

    def test_jobs_name_only_what_the_game_holds(self):
        listed = [kit.package(RIG['mesh'] + '_Skeleton'), kit.package(RIG['clips_in'] + RIG['clips']['run']), kit.package(RIG['clips_in'] + RIG['clips']['plant'])]
        jobs, left = kit.export_jobs(listed, self.found)
        self.assertEqual((list(jobs), jobs['wingman']['skeleton'], [row['path'] for row in jobs['wingman']['items']], left), (['wingman'], listed[0], listed[1:], []))
        jobs, left = kit.export_jobs(listed[:1], self.found); self.assertEqual((jobs, left[0]['part']), ({}, 'wingman')); self.assertEqual(kit.export_jobs(listed, {}), ({}, []))

    def test_matrices_move_the_bones_in_game_axes(self):
        for state in RIG['clips']: self.clip(state, rise=2)
        self.clip('intro', spin=True); left, manifest = self.stage(); data = (self.root / 'out' / 'creatures.bin').read_bytes()
        self.assertEqual((left, manifest['schema'], manifest['binary']['sha256'], len(data)), ([], kit.SCHEMA, hashlib.sha256(data).hexdigest(), 7 * 3 * 2 * 12 * 4))
        rig = manifest['rigs'][0]; self.assertEqual((rig['mesh'], rig['mesh_file'], rig['joints'], rig['lower_cm']), (RIG['mesh'], self.found['wingman'], 2, 7.4))
        def row(state, frame, joint): return [round(v, 4) + 0.0 for v in struct.unpack_from('<12f', data, rig['clips'][state]['offset'] + (frame * 2 + joint) * 48)]
        self.assertEqual(row('run', 2, 0), [1, 0, 0, 0, 1, 0, 0, 0, 1, 10, 0, 0]); self.assertEqual(row('run', 2, 1), [1, 0, 0, 0, 1, 0, 0, 0, 1, 10, 0, 4])
        self.assertEqual(row('intro', 0, 1), [0, 1, 0, -1, 0, 0, 0, 0, 1, 0, 0, 0])  # X turns to Y about Z, as the game's own left-handed yaw does

    def test_a_missing_clip_is_named_and_a_missing_run_leaves_the_creature_out(self):
        self.clip('run'); left, manifest = self.stage()
        self.assertEqual(list(manifest['rigs'][0]['clips']), ['run']); self.assertEqual([row['part'] for row in left], ['wingman ' + state for state in RIG['clips'] if state != 'run'])
        (self.root / 'export' / 'anims' / 'Anims' / (RIG['clips']['run'] + '.json')).unlink(); (self.root / 'out').rename(self.root / 'before')
        left, manifest = self.stage(); self.assertEqual((manifest, [row['part'] for row in left]), (None, ['wingman']))

    def test_a_damaged_clip_leaves_the_creature_out(self):
        for state in RIG['clips']: self.clip(state)
        (self.root / 'export' / 'anims' / 'Anims' / (RIG['clips']['attack'] + '.f32')).write_bytes(b'\0' * 40)
        left, manifest = self.stage(); self.assertIsNone(manifest); self.assertIn('unexpected size', left[0]['reason'])


if __name__ == '__main__':
    unittest.main()
