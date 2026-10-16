"""Checks for replay-backed, discrete actor fields (no animation inference)."""

from pathlib import Path
import json
import unittest

from actor_state_track import ActorStateTrack


SOURCE = Path(__file__).with_name("actor1510-recovered-state-events.json")


class ActorStateTrackTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.source = json.loads(SOURCE.read_text(encoding="utf-8"))
        cls.track = ActorStateTrack.from_export(cls.source)

    def test_recorded_boundaries_and_baseline(self):
        expected = [
            (47012, True, 1),
            (47013, False, 1),
            (48005, False, 1),
            (53880, False, 1),
            (53881, True, 1),
            (53942, True, 1),
            (53943, False, 1),
            (53998, False, 1),
        ]
        for time_ms, crouch, mode in expected:
            with self.subTest(time_ms=time_ms):
                state = self.track.at(time_ms)
                self.assertEqual(state["CrouchHeld"]["value"] if state["CrouchHeld"] else None, crouch)
                self.assertEqual(state["ReplicatedMovementMode"]["value"], mode)
        self.assertIsNone(self.track.at(66)["ReplicatedMovementMode"])

    def test_source_packet_provenance(self):
        state = self.track.at(53881)
        self.assertEqual((state["CrouchHeld"]["time_ms"], state["CrouchHeld"]["packet_id"]), (53881, 13550))
        self.assertEqual((state["ReplicatedMovementMode"]["time_ms"], state["ReplicatedMovementMode"]["packet_id"]), (41090, 10572))
        self.assertEqual(self.track.source_replay_sha256, "a7d26c1ed2a01dcc16070b87085a10a76ff4de0b2a0c5be4368b7e1582ba143c")
        self.assertEqual(self.track.actor_guid, 1510)

    def test_backward_seek_matches_independent_queries(self):
        order = [53998, 53881, 48005, 53942, 41090, 53943, 53880, 47013, 53998]
        self.assertEqual([self.track.at(t) for t in order], [ActorStateTrack.from_export(self.source).at(t) for t in order])

    def test_fields_are_only_observed_raw_values(self):
        state = self.track.at(53998)
        self.assertEqual(set(state), {"CrouchHeld", "ReplicatedMovementMode"})
        self.assertNotIn("reload", repr(state).lower())

    def test_duplicate_timestamp_uses_packet_order(self):
        synthetic = {"source_replay_sha256": "synthetic", "actor_guid": 7, "events": [
            {"time_ms": 10, "packet_id": 2, "actor_net_guid": 7, "values": {"CrouchHeld": True}},
            {"time_ms": 10, "packet_id": 3, "actor_net_guid": 7, "values": {"CrouchHeld": False}},
        ]}
        self.assertIs(ActorStateTrack.from_export(synthetic).at(10)["CrouchHeld"]["value"], False)

    def test_rejects_unknown_or_mismatched_input(self):
        with self.assertRaises(ValueError):
            ActorStateTrack.from_export({"source_replay_sha256": "x", "actor_guid": 1, "events": [
                {"time_ms": 1, "packet_id": 1, "actor_net_guid": 2, "values": {"CrouchHeld": True}}
            ]})
        with self.assertRaises(ValueError):
            ActorStateTrack.from_export({"source_replay_sha256": "x", "actor_guid": 1, "events": [
                {"time_ms": 1, "packet_id": 1, "actor_net_guid": 1, "values": {"Reload": True}}
            ]})


if __name__ == "__main__":
    unittest.main()
