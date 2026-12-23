"""Made-up events only: two players, three guns, a knife, a player with two pawns and a late first pickup."""
import contextlib
import gzip
import hashlib
import io
import json
from pathlib import Path
import tempfile
import unittest

import build_stream_cosmetics as cosmetics

SHA = 'c' * 64
GUN, KNIFE = '/Game/Equippables/Guns/Rifles/Test/TestRifle', '/Game/Equippables/Melee/Ability_Melee_Base'


def ref(guid, path=None):
    return {'net_guid': guid, 'path': path}


def asset(guid, path):
    return ref(guid, path + '.Default__' + path.rsplit('/', 1)[1] + '_C')


def look(name, chroma='Standard', charm=False, owner=10):
    base = '/Game/Equippables/Guns/Rifles/Test/' + name
    row = {'Owner': ref(owner), 'OwningPrimaryDataAsset': asset(1, '/Game/Equippables/Guns/Rifles/Test/TestPrimaryAsset'),
           'SkinDataAsset': asset(2, base + '/Test_' + name + '_PrimaryAsset'),
           'SkinLevelDataAsset': asset(3, base + '/Levels/Test_' + name + '_Lv1_PrimaryAsset'),
           'ChromaDataAsset': asset(4, base + '/Chromas/' + chroma + '/Test_' + name + '_PrimaryAsset')}
    if charm:
        row |= {'CharmDataAsset': asset(5, '/Game/Equippables/Buddies/A/A_PrimaryAsset'),
                'CharmLevelDataAsset': asset(6, '/Game/Equippables/Buddies/A/A_Lv1_PrimaryAsset')}
    return row


class StreamCosmeticsTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)

    def build(self, rows, out='out', weapons=None, zipped=True):
        export = self.root / 'export'
        export.mkdir(exist_ok=True)
        lines = [{'type': 'actor_spawned', 'time_ms': 0, 'actor_net_guid': 9}] + [
            {'type': 'export_group_received', 'time_ms': t, 'packet_id': i, 'actor_net_guid': guid, 'is_actor': True,
             'export_group_path': path + '.' + path.rsplit('/', 1)[1] + '_C', 'payload': payload}
            for i, (t, guid, path, payload) in enumerate(rows)]
        body = ''.join(json.dumps(x, separators=(',', ':')) + '\n' for x in lines).encode()
        for name in ('events.ndjson', 'events.ndjson.gz'):
            (export / name).unlink(missing_ok=True)
        if zipped:
            (export / 'events.ndjson.gz').write_bytes(gzip.compress(body))
        else:
            (export / 'events.ndjson').write_bytes(body)
        (export / 'manifest.json').write_text(json.dumps({'source_sha256': SHA, 'duration_ms': 1000, 'schema_version': 9,
            'parse_status': 'completed', 'counts': {'events': len(lines)}}))
        (self.root / 'match.json').write_text(json.dumps({'schema': 'mvm-match-data-1', 'source_replay_sha256': SHA,
            'duration_ms': 1000, 'players': [{'character_guid': 10}, {'character_guid': 20}]}))
        weapons = weapons or [(100, GUN, 5, 1001), (101, GUN, 40, 600), (102, KNIFE, 5, 1001), (103, GUN, 5, 1001)]
        (self.root / 'weapon.json').write_text(json.dumps({'schema': 'mvm-recorded-weapon-state-1', 'source_replay_sha256': SHA,
            'duration_ms': 1000, 'weapons': [{'actor_guid': g, 'class_path': c, 'spawn_ms': s, 'close_ms': e} for g, c, s, e in weapons],
            'players': [{'index': 0, 'character_guid': 10, 'equipment_intervals': [
                {'start_ms': 110, 'end_ms': 199, 'actor_guid': 100}, {'start_ms': 350, 'end_ms': 1000, 'actor_guid': 102}]},
                {'index': 1, 'character_guid': 20, 'equipment_intervals': [
                    {'start_ms': 50, 'end_ms': 60, 'actor_guid': 101}, {'start_ms': 61, 'end_ms': 1000, 'actor_guid': 103}]}]}))
        with contextlib.redirect_stdout(io.StringIO()):
            summary = cosmetics.build(export, self.root / 'match.json', self.root / 'weapon.json', self.root / out)
        return json.loads((self.root / out / 'cosmetic-data.json').read_text()), summary

    def test_keys_gaps_roster_and_owners(self):
        knife = {k: v for k, v in look('Blade', owner=10).items()}
        rows = [(5, 100, GUN, look('Glow', charm=True)), (5, 102, KNIFE, knife), (5, 103, GUN, look('Glow', 'Blue', owner=20)),
                (40, 101, GUN, look('Plain', owner=20)), (300, 100, GUN, {'Owner': ref(20)}), (700, 101, GUN, look('Plain'))]
        data, summary = self.build(rows)
        self.assertEqual([p['character_guid'] for p in data['players']], [10, 20])
        self.assertEqual([(i['start_ms'], i['end_ms'], i['actor_guid']) for i in data['players'][0]['equipment_intervals']],
                         [(110, 199, 100), (200, 349, 0), (350, 1000, 102)])
        self.assertEqual(len(data['asset_tuples']), 4)
        for entry in data['asset_tuples']:
            text = '\n'.join((entry['skin'], entry['level'], entry['chroma']))
            self.assertEqual(entry['key'], hashlib.sha256(text.encode()).hexdigest()[:20])
            self.assertTrue(entry['skin'].endswith('_PrimaryAsset') and '.' not in entry['skin'])
        gun = data['weapons'][0]
        self.assertEqual(gun['owner_updates'], [{'time_ms': 5, 'guid': 10}, {'time_ms': 300, 'guid': 20}])
        self.assertEqual(len(gun['appearance_states']), 1)
        self.assertEqual(gun['appearance_states'][0]['fields']['charm_level']['path'], '/Game/Equippables/Buddies/A/A_Lv1_PrimaryAsset')
        self.assertEqual(summary['counts']['rows_outside_a_recorded_lifetime'], 1)
        self.assertEqual(summary['counts']['held_knives_with_appearance'], 1)
        self.assertNotIn('knife_skins', data['absent_channels'])

    def test_a_missing_path_gives_no_key_until_a_later_row_supplies_it(self):
        partial = look('Glow')
        chroma = partial.pop('ChromaDataAsset')
        partial['SkinLevelDataAsset'] = ref(3)
        data, _ = self.build([(5, 100, GUN, partial), (90, 100, GUN, {'ChromaDataAsset': chroma}),
                              (120, 100, GUN, {'SkinLevelDataAsset': look('Glow')['SkinLevelDataAsset']})])
        states = data['weapons'][0]['appearance_states']
        self.assertEqual(['asset_tuple_key' in s for s in states], [False, False, True])
        self.assertIsNone(states[0]['fields']['level']['path'])
        self.assertEqual(states[2]['fields']['chroma']['observed_ms'], 90)
        self.assertIn('knife_skins', data['absent_channels'])

    def test_attachments_and_repeated_runs(self):
        row = look('Glow') | {'AttachmentDataAssets': [asset(7, '/Game/Equippables/Guns/Attachments/Sight_PrimaryAsset'), None]}
        first, _ = self.build([(5, 100, GUN, row)])
        self.build([(5, 100, GUN, row)], out='again', zipped=False)
        self.assertEqual((self.root / 'out/cosmetic-data.json').read_bytes(), (self.root / 'again/cosmetic-data.json').read_bytes())
        items = first['weapons'][0]['appearance_states'][0]['fields']['attachments']['resolved_items']
        self.assertEqual([(i['index'], i['value']['path']) for i in items], [(0, '/Game/Equippables/Guns/Attachments/Sight_PrimaryAsset')])

    def test_a_different_match_is_refused(self):
        self.build([(5, 100, GUN, look('Glow'))])
        state = json.loads((self.root / 'weapon.json').read_text())
        state['players'].reverse()
        (self.root / 'weapon.json').write_text(json.dumps(state))
        with self.assertRaisesRegex(ValueError, 'roster'):
            cosmetics.build(self.root / 'export', self.root / 'match.json', self.root / 'weapon.json', self.root / 'other')


if __name__ == '__main__':
    unittest.main()
