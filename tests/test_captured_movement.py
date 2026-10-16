"""Regression expectations from actual harbor.vrf export, not synthetic motion."""
import json
from pathlib import Path
import unittest
from actor_tracks import normalize, seek


class CapturedMovementTests(unittest.TestCase):
    def setUp(self):
        fixture = json.loads((Path(__file__).parent / 'fixtures/captured-movement-slice.json').read_text(encoding='utf-8'))
        self.tracks = normalize(fixture['rows'])

    def test_harbor_uses_target_guid_and_preserves_observed_centimetres(self):
        self.assertEqual(list(self.tracks), [134])
        sample = seek(self.tracks[134], 1121)
        self.assertEqual(sample.position_cm, (2182.22, -10517.9, 400.3))
        self.assertEqual(sample.view_yaw_deg, 122.552490234375)
        self.assertEqual(sample.evidence, 'observed')

    def test_harbor_midpoint_and_backward_scrub_are_repeatable(self):
        track = self.tracks[134]
        midpoint = seek(track, 1125)
        for actual, expected in zip(midpoint.position_cm, (2182.17, -10517.82, 400.3)):
            self.assertAlmostEqual(actual, expected, places=8)
        self.assertEqual(midpoint.evidence, 'interpolated')
        seek(track, 1129)
        seek(track, 1121)
        self.assertEqual(seek(track, 1125), midpoint)
        self.assertIsNone(seek(track, 1130))
