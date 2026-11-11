import copy
import unittest
from capture_decoded_observations import collect, load


class CaptureTests(unittest.TestCase):
    def setUp(self):
        self.manifest = {'schema_version': 9, 'source_sha256': 'a' * 64,
                         'replay_build': 'fixture', 'duration_ms': 1000,
                         'parse_status': 'completed', 'counts': {'events': 1}}
        self.row = {'type': 'rpc_received', 'packet_id': 1, 'time_ms': 200,
                    'actor_net_guid': 2, 'object_net_guid': 3,
                    'function_export_path': '/Script/ShooterGame.ReplayEffectComponent:ReplayPlayContinuousEffectAtLocation',
                    'payload': {'StartMovementTime': -1, 'EffectContainer': {'net_guid': 5, 'path': '/Game/Unknown'}}}

    def test_preserves_without_inventing(self):
        result = collect(self.manifest, [self.row])
        event = result['observations'][0]
        self.assertEqual(event['decoded_rpc'], self.row)
        self.assertIsNone(event['native_event_reference'])
        self.assertIsNone(event['audio_start_ms'])
        self.assertFalse(result['capture_complete'])
        self.assertFalse(result['playable'])

    def test_deterministic_distinct_ids(self):
        self.manifest['counts']['events'] = 2
        a = collect(self.manifest, [self.row, self.row])
        self.assertEqual(a, collect(self.manifest, [self.row, self.row]))
        self.assertNotEqual(a['observations'][0]['observation_id'], a['observations'][1]['observation_id'])

    def test_rejects_wrong_schema(self):
        self.manifest['schema_version'] = 8
        with self.assertRaises(ValueError): collect(self.manifest, [self.row])

    def test_rejects_missing_rows(self):
        with self.assertRaises(ValueError): collect(self.manifest, [])

    def test_rejects_invalid_clock(self):
        self.row['time_ms'] = True
        with self.assertRaises(ValueError): collect(self.manifest, [self.row])

    def test_non_effect_is_not_audio(self):
        self.row['function_export_path'] = '/Script/Other:PlaySound'
        self.assertEqual(collect(self.manifest, [self.row])['observations'], [])

    def test_rejects_ambiguous_json(self):
        for text in ('{"a":1,"a":2}', '{"a":NaN}'):
            with self.assertRaises(ValueError): load(text)


if __name__ == '__main__': unittest.main()
