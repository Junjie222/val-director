"""Captured discontinuities plus explicitly synthetic identity-reuse scenarios."""
import json
from pathlib import Path
import unittest
from actor_tracks import normalize, seek
from test_actor_tracks import row


class CapturedBoundariesTests(unittest.TestCase):
    def test_captured_jumps_round_resets_and_destruction_are_unknown(self):
        fixture=json.loads((Path(__file__).parent/'fixtures/captured-boundary-cases.json').read_text())
        for label,case in fixture['cases'].items():
            with self.subTest(label=label):
                tracks=normalize(case['rows'],events=case['events'])
                track=next(iter(tracks.values()))
                self.assertIsNone(seek(track,case['query_ms']))
                self.assertEqual(seek(track,track[0].time_ms).evidence,'observed')


class SyntheticLifecycleTests(unittest.TestCase):
    def test_reused_guid_cannot_interpolate_between_spawn_episodes(self):
        events=[dict(type='actor_spawned',actor_net_guid=42,time_ms=90,packet_id=0,replication_class_path='/Game/Characters/Old/Old_PC'),
                dict(type='actor_closed',actor_net_guid=42,time_ms=120,packet_id=2,reason='destroyed'),
                dict(type='actor_spawned',actor_net_guid=42,time_ms=180,packet_id=3,replication_class_path='/Game/Characters/New/New_PC')]
        track=normalize([row(),row(time=200,tick=110,packet=4)],events=events)[42]
        self.assertIsNone(seek(track,150))
        self.assertEqual(seek(track,100).actor_class_path,'/Game/Characters/Old/Old_PC')
        self.assertEqual(seek(track,200).actor_class_path,'/Game/Characters/New/New_PC')

    def test_dormancy_is_a_boundary_but_not_destruction(self):
        event=dict(type='actor_closed',actor_net_guid=42,time_ms=150,packet_id=2,reason='dormancy')
        track=normalize([row(),row(time=200,tick=110,packet=3)],events=[event])[42]
        self.assertIsNone(seek(track,175))
        self.assertEqual(seek(track,200).evidence,'observed')
