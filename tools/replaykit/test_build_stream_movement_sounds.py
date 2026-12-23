import json
from pathlib import Path
import tempfile
import unittest
import build_stream_movement_sounds as producer

ROOT = Path(__file__).resolve().parents[2]


class MovementSoundTests(unittest.TestCase):
    def setUp(self):
        temp = ROOT/'.local/tmp'; temp.mkdir(parents=True, exist_ok=True)
        self.tmp = tempfile.TemporaryDirectory(dir=temp); self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name); self.export = self.root/'export'; self.export.mkdir()
        self.match = dict(schema='mvm-match-data-1', source_replay_sha256='b'*64, duration_ms=1000, players=[dict(index=i, character_guid=100+i) for i in range(4)])
        self.events = [self.step(500, 101), self.step(20, 100, 'jump_launch', 6), self.step(300, 100, 'jump_land', 6)]

    def step(self, time, actor, kind='footstep', surface=1, **more):
        return dict(type='valorant_footstep_received', time_ms=time, character_net_guid=actor, kind=kind, surface=surface, location=dict(x=10.4, y=-20.6, z=3), **more)

    def run_case(self, name='out'):
        (self.root/'match.json').write_text(json.dumps(self.match))
        (self.export/'manifest.json').write_text(json.dumps(dict(schema_version=9, source_sha256='b'*64, duration_ms=1000, parse_status='completed', counts={'events': len(self.events)})))
        (self.export/'events.ndjson').write_text(''.join(json.dumps(e)+'\n' for e in self.events))
        receipt = producer.build(self.export, self.root/'match.json', self.root/name, self.root)
        layer = self.root/name/producer.FILE
        return receipt, json.loads(layer.read_text()) if layer.is_file() else None

    def test_rows_are_recorded_events_in_time_order(self):
        receipt, layer = self.run_case()
        self.assertEqual(layer['rows'], [[20, 0, 1, 6, 10, -21, 3], [300, 0, 2, 6, 10, -21, 3], [500, 1, 0, 1, 10, -21, 3]])
        self.assertEqual(json.loads((self.root/'out/supplemental-layers.json').read_text())['layers'], {'movement_sounds': receipt['layer']})
        self.assertEqual((receipt['status'], receipt['counts']), ('ready', dict(footstep=1, jump_launch=1, jump_land=1)))

    def test_later_pawn_belongs_to_its_player_only_while_it_lives(self):
        self.match['players'][0]['actor_generations'] = [dict(character_guid=100, start_ms=0, end_ms=400), dict(character_guid=900, start_ms=600, end_ms=1000)]
        self.events += [self.step(700, 900), self.step(500, 900)]
        receipt, layer = self.run_case()
        self.assertEqual(layer['rows'][-1][:3], [700, 0, 0]); self.assertEqual(receipt['skipped']['outside_life'], 1)

    def test_damaged_repeated_and_foreign_rows_cost_only_themselves(self):
        self.events += [self.step(500, 101), self.step(510, 7777), self.step(5000, 101), dict(self.step(520, 101), location=None),
            self.step(530, 101, 'swim'), self.step(540, 101, surface=None), dict(type='other')]
        receipt, layer = self.run_case()
        self.assertEqual(receipt['skipped'], dict(no_player=1, outside_life=0, repeated=1, unreadable=3))
        self.assertEqual(layer['rows'][-1][3], -1); self.assertEqual(len(layer['rows']), 4)

    def test_replay_without_steps_is_unavailable_not_an_error(self):
        self.events = [dict(type='other')]
        receipt, layer = self.run_case()
        self.assertEqual(receipt['status'], 'unavailable'); self.assertIsNone(layer); self.assertNotIn('layer', receipt)

    def test_identity_and_new_output_are_required(self):
        self.run_case()
        with self.assertRaises(ValueError): self.run_case()
        self.match['source_replay_sha256'] = 'c'*64
        with self.assertRaises(ValueError): self.run_case('second')

    def test_changed_layer_is_refused(self):
        receipt, layer = self.run_case(); path = self.root/'out'/producer.FILE
        for change in (dict(match_data_sha256='0'*64), dict(rows=[]), dict(rows=[[500, 9, 0, 1, 0, 0, 0]]), dict(rows=layer['rows'][::-1])):
            path.write_text(json.dumps({**layer, **change}))
            with self.assertRaises(ValueError): producer.validate_layer(path, self.match, receipt['match_data_sha256'])


if __name__ == '__main__': unittest.main()
