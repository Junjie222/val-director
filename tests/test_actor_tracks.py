"""SYNTHETIC schema fixtures, never captured or decoded VALORANT replay data."""
import hashlib
import json
from pathlib import Path
import tempfile
import unittest

from actor_tracks import normalize, seek, load_export


def row(time=100, x=0, yaw=350, pitch=355, tick=100, guid=42, packet=1, **extra):
    # The enclosing actor (900) differs from the movement target (42).
    result = dict(type="remote_character_movement", time_ms=time, packet_id=packet,
                  actor_net_guid=900, object_net_guid=901, channel=7,
                  shooter_character_net_guid=guid, update_index=0, move_index=0,
                  position=dict(x=x, y=20, z=30), yaw=yaw, pitch=pitch,
                  velocity=None, timestamp=tick, movement_state=0, mode_flags=0,
                  marker=0, move_type=0, rotation_input=dict(x=0, y=0, z=0),
                  variant1_vector=None, rotation_yaw_multiplier=0,
                  has_optional_movement_value=False, optional_movement_raw_byte=None,
                  optional_movement_value=None, flag48=False, packed_angles=0,
                  raw_yaw=0, raw_pitch=0, variant0_has_external_character_ref=None,
                  variant0_packed_angles=None, variant1_flag=None, error_sentinel=False)
    result.update(extra)
    return result


class TracksTests(unittest.TestCase):
    def test_target_guid_and_global_clock_survive_tick_reset(self):
        tracks = normalize([row(time=200, tick=1, packet=2), row(time=100, tick=100)])
        self.assertEqual(list(tracks), [42])
        self.assertEqual([s.time_ms for s in tracks[42]], [100, 200])
        self.assertIsNone(seek(tracks[42], 150))
        self.assertEqual(seek(tracks[42], 200).position_cm, (0, 20, 30))

    def test_interpolates_position_and_shortest_view_angle(self):
        track = normalize([row(), row(time=200, x=100, yaw=10, pitch=5, tick=113, packet=2)])[42]
        state = seek(track, 150)
        self.assertEqual(state.position_cm, (50, 20, 30))
        self.assertEqual((state.view_yaw_deg, state.view_pitch_deg), (0, 0))
        self.assertEqual(state.evidence, "interpolated")
        self.assertEqual(seek(track, 100).evidence, "observed")

    def test_seek_is_order_independent_and_does_not_extrapolate(self):
        track = normalize([row(), row(time=200, x=100, tick=113, packet=2)])[42]
        first = seek(track, 150)
        for time in [200, 99, 201, 100, 175, 150]:
            seek(track, time)
        self.assertEqual(seek(track, 150), first)
        self.assertIsNone(seek(track, 99))
        self.assertIsNone(seek(track, 201))
        self.assertIsNone(seek((), 150))

    def test_gap_is_unknown_but_exact_sample_remains_observed(self):
        track = normalize([row(), row(time=500, tick=150, packet=2)])[42]
        self.assertIsNone(seek(track, 300))
        self.assertEqual(seek(track, 500).evidence, "observed")

    def test_same_time_uses_latest_wire_order_even_if_input_is_shuffled(self):
        early, late = row(x=1), row(x=2, packet=2)
        self.assertEqual(normalize([late, early]), normalize([early, late]))
        self.assertEqual(normalize([late, early])[42][0].position_cm, (2, 20, 30))
        self.assertEqual(normalize([early, early])[42][0].position_cm, (1, 20, 30))
        with self.assertRaises(ValueError):
            normalize([early, row(x=3)])

    def test_rejects_invalid_or_unresolved_samples(self):
        for field, value in [("shooter_character_net_guid", 0), ("time_ms", -1),
                             ("timestamp", True), ("yaw", float("nan")),
                             ("pitch", float("inf")), ("error_sentinel", True),
                             ("type", "other")]:
            with self.subTest(field=field), self.assertRaises(ValueError):
                normalize([row(**{field: value})])
        with self.assertRaises(ValueError):
            normalize([row(position=dict(x=None, y=2, z=3))])
        with self.assertRaises(ValueError):
            normalize([row(velocity=dict(x=0, y=float("nan"), z=0))])
        with self.assertRaises(ValueError):
            seek(normalize([row()])[42], float("nan"))

    def test_input_mutation_cannot_change_track(self):
        source = row(velocity=dict(x=4, y=5, z=6))
        track = normalize([source])[42]
        source["position"]["x"] = 999
        self.assertEqual(track[0].position_cm, (0, 20, 30))
        self.assertEqual(track[0].velocity_cm_s, (4, 5, 6))


class ExportTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(dir=Path(__file__).resolve().parent)
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.replay = self.root / "synthetic-bytes.vrf"
        self.replay.write_bytes(b"SYNTHETIC: NOT A REAL VRF")
        self.manifest = dict(schema_version=8, replay_version="5.3.2",
                             replay_build="++Ares-Core+release-13.06", parse_status="completed",
                             source_sha256=hashlib.sha256(self.replay.read_bytes()).hexdigest(),
                             total_diagnostic_count=0, suppressed_diagnostic_count=0,
                             stats=dict(malformed_packet_count=0, partial_error_count=0))
        (self.root / "movement.ndjson").write_text(json.dumps(row()) + "\n", encoding="utf-8")
        (self.root / "events.ndjson").write_text("", encoding="utf-8")

    def write_manifest(self):
        (self.root / "manifest.json").write_text(json.dumps(self.manifest), encoding="utf-8")

    def test_complete_export_binds_tracks_to_supplied_replay_hash(self):
        self.write_manifest()
        self.assertEqual(load_export(self.root, self.replay)[42][0].time_ms, 100)

    def test_rejects_incomplete_unknown_or_warning_exports_and_wrong_source(self):
        with self.assertRaises((ValueError, FileNotFoundError)):
            load_export(self.root, self.replay)
        for field, bad in [("schema_version", 9), ("parse_status", "completed_with_warnings"),
                           ("source_sha256", "0" * 64), ("total_diagnostic_count", 1),
                           ("replay_build", "++Ares-Core+release-99.00")]:
            original = self.manifest[field]
            self.manifest[field] = bad
            self.write_manifest()
            with self.subTest(field=field), self.assertRaises(ValueError):
                load_export(self.root, self.replay)
            self.manifest[field] = original
        self.write_manifest()
        self.manifest["stats"]["partial_error_count"] = 1
        self.write_manifest()
        with self.assertRaises(ValueError):
            load_export(self.root, self.replay)
        self.manifest["stats"]["partial_error_count"] = 0
        self.write_manifest()
        (self.root / "movement.ndjson").write_text("", encoding="utf-8")
        with self.assertRaises(ValueError):
            load_export(self.root, self.replay)


if __name__ == "__main__":
    unittest.main()
