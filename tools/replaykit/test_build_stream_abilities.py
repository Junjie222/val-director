import copy
import gzip
import hashlib
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import build_stream_abilities as producer


SOURCE = "1" * 64
MATCH_PIN = "2" * 64


def match():
    return {"schema": "mvm-match-data-1", "source_replay_sha256": SOURCE,
            "duration_ms": 1000, "replay_build": "++Ares-Core+release-13.09",
            "players": [{"index": i, "character_guid": 100 + i} for i in range(10)]}


def event(kind="valorant_flash_cast", line=1, time=100, **fields):
    return {"type": kind, "time_ms": time, "packet_id": 20,
            "_source": {"line": line, "sha256": "3" * 64}, **fields}


class TypedAbilityTests(unittest.TestCase):
    def reduce(self, rows):
        return producer.reduce_typed_abilities(rows, match(), MATCH_PIN)

    def test_typed_metadata_is_not_a_render_layer(self):
        data, report = self.reduce([event(flash_actor_net_guid=33, flash_kind="breach_flashpoint")])
        self.assertEqual(data["schema"], "mvm-typed-ability-observations-1")
        self.assertEqual(report["status"], "evidence_only")
        self.assertFalse(data["rendering_supported"])
        self.assertNotIn("objects", data)
        self.assertNotIn("equipment", data)
        self.assertNotIn("realm_intervals", data)

    def test_flash_variants_are_never_conflated(self):
        kinds = ["phoenix_curveball_left", "phoenix_curveball_right", "kayo_flash_drive_overhand",
                 "kayo_flash_drive_underhand", "hush_flashbulb_overhand", "hush_flashbulb_underhand",
                 "breach_flashpoint", "skye_guiding_light", "yoru_blindside", "vyse_arc_rose"]
        data, report = self.reduce([event(line=i + 1, flash_actor_net_guid=20 + i, flash_kind=k)
                                    for i, k in enumerate(kinds)])
        self.assertEqual([o["flash_kind"] for o in data["observations"]], kinds)
        self.assertEqual(report["counts"]["flash_kind_observations"], dict.fromkeys(kinds, 1))

    def test_explosion_fallback_and_ambiguous_hit_stay_labelled(self):
        rows = [event("valorant_flash_exploded", evidence="actor_destroyed_fallback", flash_actor_net_guid=20,
                      flash_kind="kayo_flash_drive_underhand", max_flash_duration_seconds=None),
                event("valorant_flash_player_hit", line=2, correlation="blind_config_and_unique_explosion",
                      flash_actor_net_guid=None, flash_kind="kayo_flash_drive_overhand", target_character_net_guid=100,
                      initial_duration_seconds=1.5, duration_source="blind_manager_initial_duration")]
        data, report = self.reduce(rows)
        self.assertEqual(data["observations"][0]["evidence"], "actor_destroyed_fallback")
        self.assertIsNone(data["observations"][1]["flash_actor_net_guid"])
        self.assertEqual(data["observations"][1]["flash_kind"], "kayo_flash_drive_overhand")
        self.assertEqual(report["counts"]["hit_correlations"], {"blind_config_and_unique_explosion": 1})
        self.assertNotIn("end_ms", data["observations"][1])

    def test_absent_and_null_owner_remain_distinct_without_roster_inference(self):
        data, _ = self.reduce([event(), event(line=2, caster_character_net_guid=None),
                               event(line=3, caster_character_net_guid=999999)])
        first, second, third = data["observations"]
        self.assertNotIn("caster_character_net_guid", first)
        self.assertIsNone(second["caster_character_net_guid"])
        self.assertEqual(third["caster_character_net_guid"], 999999)

    def test_retrospective_times_preserve_source_order(self):
        data, _ = self.reduce([event(time=700), event(line=2, time=100)])
        self.assertEqual([o["time_ms"] for o in data["observations"]], [700, 100])

    def test_source_pin_and_packet_are_required(self):
        for update in ({"_source": None}, {"_source": {"line": 1, "sha256": "x"}},
                       {"packet_id": None}, {"packet_id": True}, {"time_ms": 1001}, {"time_ms": -1}):
            with self.subTest(update=update), self.assertRaises(ValueError):
                row = event(); row.update(update); self.reduce([row])

    def test_duplicate_source_line_is_rejected(self):
        with self.assertRaisesRegex(ValueError, "source line"):
            self.reduce([event(), event()])

    def test_nonfinite_or_malformed_spatial_fields_rejected(self):
        for value in ({"x": float("inf"), "y": 0, "z": 1}, [1, 2, 3],
                      {"x": True, "y": 0, "z": 1}, {"X": 1, "Y": 2, "Z": 3}):
            with self.subTest(value=value), self.assertRaisesRegex(ValueError, "location"):
                self.reduce([event(location=value)])

    def test_wall_samples_do_not_invent_geometry_or_activation(self):
        rows = [event("valorant_wall_placed", wall_actor_net_guid=31, wall_kind="sage_barrier_orb",
                      evidence="sage_wall_actor_spawned", wall_start=None, wall_end=None),
                event("valorant_wall_segment_spawned", line=2, segment_actor_net_guid=32,
                      wall_actor_net_guid=31, segment_index=0, location={"x": 1, "y": 2, "z": 3}),
                event("valorant_wall_segment_destroyed", line=3, time=200, segment_actor_net_guid=32,
                      wall_actor_net_guid=31, segment_index=0, evidence="disable_collision_rpc", lifetime_seconds=0.1)]
        data, _ = self.reduce(rows)
        self.assertIsNone(data["observations"][0]["wall_start"])
        self.assertEqual(data["observations"][2]["evidence"], "disable_collision_rpc")
        self.assertTrue(all("end_ms_exclusive" not in row and "class_path" not in row for row in data["observations"]))

    def test_subjects_omitted_and_unknown_fields_reported(self):
        data, report = self.reduce([event(caster_subject="private-subject", guessed_path="something")])
        self.assertNotIn("private-subject", json.dumps(data))
        self.assertNotIn("guessed_path", data["observations"][0])
        self.assertEqual(report["counts"]["unretained_fields"], {"valorant_flash_cast:guessed_path": 1})

    def test_nearsights_and_future_types_are_counted_not_interpreted(self):
        data, report = self.reduce([event("valorant_nearsight_cast"), event("valorant_flash_future", line=2)])
        self.assertEqual(data["observations"], [])
        self.assertEqual(report["status"], "unavailable")
        self.assertEqual(report["counts"]["unsupported_typed_event_types"],
                         {"valorant_flash_future": 1, "valorant_nearsight_cast": 1})
        self.assertIn("iso_objects_and_realms", {x["family"] for x in report["unsupported_families"]})

    def test_row_budget_fail_closed(self):
        with patch.object(producer, "MAX_ROWS", 1), self.assertRaisesRegex(ValueError, "budget"):
            self.reduce([event(), event(line=2)])

    def test_inputs_are_not_mutated(self):
        rows = [event(location={"x": 1, "y": 2, "z": 3})]
        original = copy.deepcopy(rows)
        self.reduce(rows)
        self.assertEqual(rows, original)


class BuildTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.export = self.root / "export"; self.export.mkdir()
        self.out = self.root / "out"
        self.match = self.root / "match-data.json"; self.match.write_text(json.dumps(match()))
        self.rows = [{"type": "irrelevant", "payload": {}},
                     {k: v for k, v in event(flash_kind="breach_flashpoint").items() if k != "_source"}]
        self.raw = b"".join((json.dumps(r) + "\n").encode() for r in self.rows)
        self.manifest = {"schema_version": 9, "parse_status": "completed", "total_diagnostic_count": 0,
                         "source_sha256": SOURCE, "replay_build": match()["replay_build"], "duration_ms": 1000,
                         "counts": {"events": 2}}
        self.write_export()

    def write_export(self):
        (self.export / "manifest.json").write_text(json.dumps(self.manifest))
        with gzip.open(self.export / "events.ndjson.gz", "wb") as output:
            output.write(self.raw)

    def test_gzip_output_pins_exact_original_source_and_no_layer_registration(self):
        report = producer.build(self.export, self.match, self.out)
        data = json.loads((self.out / report["output"]["file"]).read_text())
        line = self.raw.splitlines(keepends=True)[1]
        self.assertEqual(data["observations"][0]["_source"], {"line": 2, "sha256": hashlib.sha256(line).hexdigest()})
        self.assertEqual(report["inputs"]["events"]["uncompressed_sha256"], hashlib.sha256(self.raw).hexdigest())
        self.assertEqual(report["output"]["sha256"], producer.sha(self.out / report["output"]["file"]))
        self.assertEqual({p.name for p in self.out.iterdir()}, {"manifest.json", "typed-ability-observations.json"})
        self.assertNotIn("layer", report)
        self.assertEqual(report["status"], "evidence_only")
        checked = producer.validate_evidence(self.out / report["output"]["file"], match(), producer.sha(self.match))
        self.assertEqual(checked["counts"], report["counts"])
        self.assertEqual(checked["status"], "evidence_only")

    def test_validator_rejects_forged_rendering_and_timeline_claims(self):
        report = producer.build(self.export, self.match, self.out)
        path = self.out / report["output"]["file"]
        original = json.loads(path.read_text())
        mutations = [lambda d: d.update(rendering_supported=True),
                     lambda d: d.update(status="ready"),
                     lambda d: d.update(schema="mvm-ability-data-1"),
                     lambda d: d.update(source_replay_sha256="9" * 64),
                     lambda d: d.update(match_data_sha256="9" * 64),
                     lambda d: d["observations"][0].update(end_ms_exclusive=900),
                     lambda d: d["counts"].update(observations=2),
                     lambda d: d["counts"].update(observations=True),
                     lambda d: d.update(unsupported_families=[]),
                     lambda d: d.update(limitations=[])]
        for mutation in mutations:
            data = copy.deepcopy(original); mutation(data); path.write_text(json.dumps(data))
            with self.assertRaises(ValueError):
                producer.validate_evidence(path, match(), producer.sha(self.match))

    def test_validator_preserves_but_checks_omitted_content_counters(self):
        rows = [event(unknown_native_field=20), event("valorant_nearsight_cast", line=2)]
        data, _ = producer.reduce_typed_abilities(rows, match(), MATCH_PIN)
        path = self.root / "evidence.json"; path.write_text(json.dumps(data))
        self.assertEqual(producer.validate_evidence(path, match(), MATCH_PIN)["counts"]["unsupported_typed_event_types"],
                         {"valorant_nearsight_cast": 1})
        data["counts"]["unsupported_typed_event_types"] = {"valorant_flash_cast": 1}
        path.write_text(json.dumps(data))
        with self.assertRaises(ValueError):
            producer.validate_evidence(path, match(), MATCH_PIN)

    def test_plain_ndjson_is_supported(self):
        (self.export / "events.ndjson.gz").unlink()
        (self.export / "events.ndjson").write_bytes(self.raw)
        self.assertEqual(producer.build(self.export, self.match, self.out)["counts"]["observations"], 1)

    def test_source_count_mismatch_leaves_no_partial_output(self):
        self.manifest["counts"]["events"] = 3; self.write_export()
        with self.assertRaisesRegex(ValueError, "event count"):
            producer.build(self.export, self.match, self.out)
        self.assertFalse(self.out.exists())

    def test_identity_mismatch_leaves_no_partial_output(self):
        self.manifest["source_sha256"] = "4" * 64; self.write_export()
        with self.assertRaisesRegex(ValueError, "identity"):
            producer.build(self.export, self.match, self.out)
        self.assertFalse(self.out.exists())

    def test_existing_output_refused(self):
        self.out.mkdir()
        with self.assertRaisesRegex(ValueError, "new"):
            producer.build(self.export, self.match, self.out)

    def test_line_and_stream_budgets_fail_closed(self):
        for name in ("MAX_LINE", "STREAM_LIMIT"):
            with self.subTest(name=name), patch.object(producer, name, 20), self.assertRaisesRegex(ValueError, "byte limit"):
                producer.build(self.export, self.match, self.out)
            self.assertFalse(self.out.exists())


if __name__ == "__main__":
    unittest.main()
