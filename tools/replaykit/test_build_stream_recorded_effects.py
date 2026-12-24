import gzip
import hashlib
import json
from pathlib import Path
import tempfile
import unittest
from copy import deepcopy
from unittest.mock import patch

from build_stream_recorded_effects import build, reduce_recorded_effects, selected_rows, validate_layer


SOURCE = "1" * 64
MATCH_PIN = "2" * 64
BUILD = "++Ares-Core+release-13.08"
PACKAGE = "/Game/Fixture/FXC_Fixture"
OTHER = "/Game/Fixture/FXC_Other"
MANAGER = "/Script/ShooterGame.EffectManagerComponent"


def roster():
    return {
        "schema": "mvm-match-data-1",
        "source_replay_sha256": SOURCE,
        "replay_build": BUILD,
        "duration_ms": 1000,
        "players": [{"index": index, "character_guid": 100 + index} for index in range(10)],
    }


def replacement_roster():
    match = roster()
    match["players"][0]["actor_generations"] = [
        {"character_guid": 100, "start_ms": 10, "end_ms": 79,
         "actor_lifecycle": {"available_until_ms": 79, "destroyed_ms": 80}},
        {"character_guid": 701, "start_ms": 150, "end_ms": 1000, "actor_lifecycle": None},
    ]
    match["players"][1]["actor_lifecycle"] = {"available_until_ms": 199, "destroyed_ms": 200}
    return match


def lifetime(kind="actor_spawned", time=0, actor=100, channel=5):
    return {"type": kind, "time_ms": time, "actor_net_guid": actor, "channel": channel}


def rpc(kind="play", time=100, actor=100, component=201, channel=5, **fields):
    names = {
        "play": "MulticastPlayContinuousEffect",
        "oneshot": "MulticastPlayOneShotEffect",
        "stop": "MulticastStopContinuousEffect",
    }
    function = names[kind]
    return {
        "type": "rpc_received", "actor_net_guid": actor, "object_net_guid": component,
        "channel": channel, "time_ms": time, "packet_id": 20,
        "class_path": MANAGER, "function_name": function,
        "function_export_path": MANAGER + ":" + function, "was_decoded": True,
        "payload": fields,
    }


class RecordedEffectsTests(unittest.TestCase):
    def test_recorded_ability_resource_counts_follow_the_ability_actor(self):
        def count(time, actor, payload):
            return {"type": "export_group_received", "time_ms": time, "actor_net_guid": actor, "packet_id": time, "payload": payload,
                    "export_group_path": "/Script/ShooterGame.BlueprintResourceVisualizationComponent"}
        knives = lifetime(time=5, actor=600) | {"replication_class_path": "/Game/Characters/Fixture/S0/Ability_X/Ability_Fixture_X"}
        gun = lifetime(time=5, actor=700) | {"replication_class_path": "/Game/Equippables/Guns/Test/Test"}
        rows = [lifetime(), knives, gun, rpc("oneshot", 10, EffectContainerPackagePath=PACKAGE), count(20, 600, {"Ammo": 5, "MaxAmmo": 5}),
                count(30, 600, {}), count(40, 600, {"Ammo": 4}), count(50, 600, {"Ammo": 4}), count(60, 600, {"Ammo": -1}),
                count(2000, 600, {"Ammo": 3}), count(70, 700, {"Ammo": 9}), count(80, 600, {"Ammo": 0}),
                rpc("oneshot", 2000, EffectContainerPackagePath=PACKAGE)]
        layer, report = reduce_recorded_effects(rows, roster())
        self.assertEqual([tuple(row.values()) for row in layer["resources"]], [(20, 600, 5, 5), (40, 600, 4, 5), (80, 600, 0, 5)])
        self.assertEqual([report["counts"][key] for key in ("effects", "resources", "invalid_resource_rows", "outside_replay_time")], [1, 3, 2, 1])

    def test_only_exact_package_identity(self):
        rows = [lifetime(),
                rpc("oneshot", 10, EffectContainerPackagePath=PACKAGE),
                rpc("oneshot", 20, EffectContainer={"net_guid": 7, "path": PACKAGE + ".FXC_Fixture_C"}),
                rpc("oneshot", 25, EffectContainer={"net_guid": 7, "path": PACKAGE + ".FXC_Fixture"}),
                rpc("oneshot", 30, EffectContainer={"net_guid": 7, "path": PACKAGE}),
                rpc("oneshot", 40, EffectContainerPath="FXC_Fixture_C", EffectContainer=7),
                rpc("oneshot", 50, EffectContainer={"net_guid": 7, "path": PACKAGE + ".FXC_Other_C"}),
                rpc("oneshot", 60, EffectContainerPackagePath=PACKAGE,
                    EffectContainer={"net_guid": 7, "path": OTHER + ".FXC_Other_C"}),
                rpc("oneshot", 70, EffectContainerPackagePath=PACKAGE + "/../FXC_Other",
                    EffectContainer={"net_guid": 7, "path": PACKAGE}),
                rpc("oneshot", 80, EffectContainerPackagePath=PACKAGE,
                    EffectContainer={"net_guid": 7, "path": PACKAGE + ".FXC_Fixture_C"})]
        layer, report = reduce_recorded_effects(rows, roster())
        self.assertEqual([(row["time_ms"], row["path"]) for row in layer["effects"]],
                         [(time, PACKAGE) for time in (10, 20, 25, 30, 80)])
        self.assertEqual(report["counts"]["unresolved_package"], 1)
        self.assertEqual(report["counts"]["invalid_package"], 2)
        self.assertEqual(report["counts"]["conflicting_package"], 1)

    def test_stops_need_exact_scope_and_stream_order(self):
        key = {"EffectId": 8, "SourceId": "Server", "IsLocalEffect": False, "IsTransient": True}
        rows = [lifetime(),
                rpc("stop", 10, **key),
                rpc("play", 10, EffectContainerPackagePath=PACKAGE, **key),
                rpc("stop", 20, component=202, **key),
                rpc("stop", 25, channel=6, **key),
                rpc("stop", 30, EffectId=8, SourceId="Other", IsLocalEffect=False, IsTransient=True),
                rpc("stop", 40, EffectId=8, SourceId="Server", IsLocalEffect=True, IsTransient=True),
                rpc("stop", 50, **key),
                rpc("play", 50, EffectContainerPackagePath=OTHER, **key),
                rpc("stop", 50, **key),
                rpc("play", 60, EffectContainerPackagePath=PACKAGE, **key),
                lifetime("actor_closed", 70),
                rpc("stop", 70, **key)]
        layer, report = reduce_recorded_effects(rows, roster())
        self.assertEqual([(e["time_ms"], e["stop_ms"]) for e in layer["effects"]],
                         [(10, 50), (50, 50), (60, None)])
        self.assertEqual(report["counts"]["paired_stops"], 2)
        self.assertEqual(report["counts"]["unmatched_stops"], 4)
        self.assertEqual(report["counts"]["outside_owner_lifetime"], 2)

    def test_case_variant_generated_class_needs_matching_explicit_package(self):
        reference = {"net_guid": 7, "path": PACKAGE + ".FXC_fixture_C"}
        rows = [lifetime(), rpc("oneshot", 10, EffectContainer=reference),
                rpc("oneshot", 20, EffectContainer=reference, EffectContainerPackagePath=OTHER),
                rpc("oneshot", 30, EffectContainer=reference, EffectContainerPackagePath=PACKAGE)]
        layer, report = reduce_recorded_effects(rows, roster())
        self.assertEqual([(row["time_ms"], row["path"]) for row in layer["effects"]], [(30, PACKAGE)])
        self.assertEqual(report["counts"]["invalid_package"], 2)

    def test_unresolved_play_can_make_stop_ambiguous(self):
        rows = [lifetime(), rpc("play", 10, EffectId=9, EffectContainerPackagePath=PACKAGE),
                rpc("play", 20, EffectId=9, EffectContainer=18), rpc("stop", 30, EffectId=9),
                rpc("oneshot", 40, EffectContainerPackagePath=OTHER)]
        layer, report = reduce_recorded_effects(rows, roster())
        self.assertEqual([e["time_ms"] for e in layer["effects"]], [40])
        self.assertEqual(report["counts"]["ambiguous_continuous_identity"], 1)
        self.assertEqual(report["counts"].get("paired_stops", 0), 0)

    def test_generations_keep_stable_slot_and_exact_native_lifetime(self):
        rows = [lifetime(time=10), lifetime(time=20, actor=101, channel=7),
                rpc("play", 40, EffectId=9, EffectContainerPackagePath=PACKAGE),
                rpc("stop", 80, EffectId=9), lifetime("actor_closed", 80),
                rpc("oneshot", 120, actor=701, EffectContainerPackagePath=PACKAGE),
                lifetime(time=150, actor=701, channel=6),
                rpc("stop", 150, actor=701, channel=6, EffectId=9),
                rpc("play", 160, actor=701, channel=6, EffectId=9, EffectContainerPackagePath=OTHER),
                rpc("stop", 180, actor=701, channel=6, EffectId=9),
                rpc("play", 199, actor=101, channel=7, EffectId=9, EffectContainerPackagePath=PACKAGE),
                rpc("stop", 200, actor=101, channel=7, EffectId=9),
                lifetime("actor_closed", 200, actor=101, channel=7)]
        layer, report = reduce_recorded_effects(rows, replacement_roster(), match_sha256=MATCH_PIN)
        self.assertEqual(layer["schema"], "mvm-recorded-ability-effects-2")
        self.assertEqual(layer["source_match_sha256"], MATCH_PIN)
        self.assertEqual(layer["participants"][0], {"character_guid": 100, "player": 0})
        self.assertEqual([(e["character_guid"], e["native_character_guid"], e["player"], e["stop_ms"])
                          for e in layer["effects"]], [(100, 100, 0, None), (100, 701, 0, 180), (101, 101, 1, None)])
        self.assertEqual(report["counts"]["outside_owner_lifetime"], 3)
        self.assertEqual(report["counts"]["paired_stops"], 1)
        self.assertEqual(report["counts"]["unmatched_stops"], 1)

    def test_v2_refuses_reused_native_owner_and_requires_match_pin(self):
        match = replacement_roster()
        with self.assertRaisesRegex(ValueError, "match pin"):
            reduce_recorded_effects([], match)
        match["players"][0]["actor_generations"][1]["character_guid"] = 101
        with self.assertRaisesRegex(ValueError, "native actor generation"):
            reduce_recorded_effects([], match, match_sha256=MATCH_PIN)

    def test_v2_validation_refuses_native_alias_and_end_crossing(self):
        match = replacement_roster()
        rows = [lifetime(time=150, actor=701, channel=6),
                rpc("play", 150, actor=701, channel=6, EffectId=9, EffectContainerPackagePath=OTHER),
                rpc("stop", 160, actor=701, channel=6, EffectId=9)]
        layer, _ = reduce_recorded_effects(rows, match, match_sha256=MATCH_PIN)
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "recorded-effects.json"
            path.write_text(json.dumps(layer), encoding="utf-8")
            self.assertEqual(validate_layer(path, match, match_sha256=MATCH_PIN), {"effects": 1, "resources": 0})
            with self.assertRaisesRegex(ValueError, "match pin"):
                validate_layer(path, match, match_sha256="3" * 64)
            effect = layer["effects"][0]
            effect["native_character_guid"] = 100
            path.write_text(json.dumps(layer), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "native effect generation"):
                validate_layer(path, match, match_sha256=MATCH_PIN)
            effect["native_character_guid"] = 701
            effect["stop_ms"] = 1001
            path.write_text(json.dumps(layer), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "generation|lifetime"):
                validate_layer(path, match, match_sha256=MATCH_PIN)

    def test_repeat_actor_open_withholds(self):
        layer, report = reduce_recorded_effects(
            [lifetime(), rpc("oneshot", 10, EffectContainerPackagePath=PACKAGE),
             lifetime("actor_closed", 20), lifetime(time=30)], roster())
        self.assertIsNone(layer)
        self.assertIn("generation", report["reason"])

    def test_named_parameters_require_exact_unambiguous_tag(self):
        fields = {
            "EffectContainerPackagePath": PACKAGE,
            "EffectId": 2**63 + 1,
            "FunctionFloatValues": [
                {"Name": {"TagName": "FXC.TimedStateDuration"}, "Value": 1.25},
                {"Name": {"TagName": "FXC.Buff.Duration"}, "Value": 2},
                {"Name": {"TagName": "FXC.Buff.Duration"}, "Value": 3},
            ],
            "FunctionObjectValues": [{"Name": {"TagName": "FXC.EffectContext"}, "Value": {"net_guid": 601}}],
            "FunctionVectorValues": [{"Name": {"TagName": "FXC.FinalLocation"}, "Value": {"X": 1, "Y": 2, "Z": 3}}],
        }
        layer, report = reduce_recorded_effects([lifetime(), rpc("play", **fields)], roster())
        effect = layer["effects"][0]
        self.assertEqual((effect["timed_state_duration"], effect["buff_duration"]), (1.25, None))
        self.assertEqual(effect["context_guid"], 601)
        self.assertEqual(effect["final_location_ue"], [1, 2, 3])
        self.assertIsNone(effect["effect_id"])
        self.assertEqual(effect["source_effect_id"], str(2**63 + 1))
        self.assertEqual(report["counts"]["ambiguous_parameters"], 1)

    def test_withholds_without_exact_owner_paths(self):
        rows = [lifetime(), rpc("oneshot", EffectContainerPath="FXC_Fixture_C", EffectContainer=8),
                rpc("oneshot", actor=999, EffectContainerPackagePath=PACKAGE)]
        layer, report = reduce_recorded_effects(rows, roster())
        self.assertIsNone(layer)
        self.assertEqual(report["status"], "withheld")
        self.assertEqual(report["counts"]["unresolved_package"], 1)

    def test_independent_receipt_and_matching_source(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            export = root / "export"
            export.mkdir()
            match = root / "match-data.json"
            match.write_text(json.dumps(roster()), encoding="utf-8")
            manifest = {"schema_version": 9, "source_sha256": SOURCE, "replay_build": BUILD,
                        "duration_ms": 1000, "parse_status": "completed", "total_diagnostic_count": 0,
                        "counts": {"events": 2}}
            (export / "manifest.json").write_text(json.dumps(manifest), encoding="utf-8")
            with gzip.open(export / "events.ndjson.gz", "wt", encoding="utf-8") as stream:
                for row in [lifetime(), rpc("oneshot", EffectContainerPackagePath=PACKAGE)]:
                    stream.write(json.dumps(row) + "\n")
            report = build(export, match, root / "output")
            self.assertEqual(report["status"], "reduced")
            self.assertEqual(report["counts"]["effects"], 1)
            self.assertTrue((root / "output/recorded-effects.json").is_file())
            v1 = json.loads((root / "output/recorded-effects.json").read_text())
            self.assertEqual(v1["schema"], "mvm-recorded-ability-effects-1")
            self.assertNotIn("source_match_sha256", v1)
            self.assertNotIn("native_character_guid", v1["effects"][0])
            self.assertEqual(json.loads((root / "output/manifest.json").read_text()), report)
            with self.assertRaisesRegex(ValueError, "new"):
                build(export, match, root / "output")
            manifest["counts"]["events"] = 3
            (export / "manifest.json").write_text(json.dumps(manifest), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "event count"):
                build(export, match, root / "truncated")
            self.assertFalse((root / "truncated").exists())

    def test_v2_build_pins_exact_match_file_bytes(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            export = root / "export"
            export.mkdir()
            match = root / "match-data.json"
            raw = (json.dumps(replacement_roster(), indent=2) + "\n \n").encode()
            match.write_bytes(raw)
            manifest = {"schema_version": 9, "source_sha256": SOURCE, "replay_build": BUILD,
                        "duration_ms": 1000, "parse_status": "completed", "total_diagnostic_count": 0,
                        "counts": {"events": 2}}
            (export / "manifest.json").write_text(json.dumps(manifest), encoding="utf-8")
            rows = [lifetime(time=150, actor=701, channel=6),
                    rpc("oneshot", 150, actor=701, channel=6, EffectContainerPackagePath=OTHER)]
            (export / "events.ndjson").write_text("".join(json.dumps(row) + "\n" for row in rows))
            report = build(export, match, root / "output")
            layer = json.loads((root / "output/recorded-effects.json").read_text())
            expected = hashlib.sha256(raw).hexdigest()
            self.assertEqual(layer["source_match_sha256"], expected)
            self.assertEqual(report["inputs"]["match_sha256"], expected)


class ContextAttachmentTests(unittest.TestCase):
    context_class = "/Game/Fixture/GameObject_Shield"

    def fixture(self):
        return [
            lifetime() | {"packet_id": 1},
            rpc("play", 100, EffectId=8, EffectContainerPackagePath=PACKAGE,
                FunctionObjectValues=[{"Name": {"TagName": "FXC.EffectContext"}, "Value": {"net_guid": 700}}]),
            lifetime(time=100, actor=700, channel=8) | {"packet_id": 21, "replication_class_path": self.context_class},
            {"type": "export_group_received", "time_ms": 100, "packet_id": 21, "channel": 8,
             "actor_net_guid": 700, "object_net_guid": 700, "is_actor": True, "was_decoded": True,
             "class_path": self.context_class, "payload_bits": 325, "parsed_bits": 325,
             "payload": {"AttachParent": {"net_guid": 100, "path": None},
                         "AttachComponent": {"net_guid": 701, "path": "CharacterMesh0"}}},
            rpc("stop", 200, EffectId=8) | {"packet_id": 30},
            lifetime("actor_closed", 200, actor=700, channel=8) | {"packet_id": 31},
        ]

    def reduce(self, rows):
        # Use the real streaming provenance/filter path, not fabricated source references.
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "events.ndjson"
            path.write_bytes(b"".join((json.dumps(row) + "\n").encode() for row in rows))
            statistics = {}
            result = reduce_recorded_effects(selected_rows(path, len(rows), statistics), roster())
            self.assertTrue(statistics["completed"])
            return result

    def validate(self, layer):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "recorded-effects.json"
            path.write_text(json.dumps(layer))
            return validate_layer(path, roster())

    def test_context_arriving_after_play_preserves_order_without_activation(self):
        rows = self.fixture()
        layer, receipt = self.reduce(rows)
        [effect], [context] = layer["effects"], layer["context_attachments"]
        self.assertEqual(effect["source"]["line"], 2)
        self.assertEqual(context["effect_rows"], [0])
        self.assertEqual(context["particle_activation"], "unverified")
        self.assertEqual((context["spawn"]["source"]["line"], context["spawn"]["packet"]), (3, 21))
        self.assertEqual(context["observations"][0]["source"]["line"], 4)
        self.assertEqual(context["observations"][0]["fields"]["AttachComponent"], {"net_guid": 701, "path": "CharacterMesh0"})
        self.assertEqual(context["closed"]["source"]["line"], 6)
        expected = hashlib.sha256((json.dumps(rows[3]) + "\n").encode()).hexdigest()
        self.assertEqual(context["observations"][0]["source"]["sha256"], expected)
        self.assertEqual(receipt["counts"]["context_attachments"], 1)
        self.assertEqual(self.validate(layer), {"effects": 1, "resources": 0, "context_attachments": 1})

    def test_preexisting_context_and_partial_changes_stay_separate_observations(self):
        rows = self.fixture()
        rows[2]["time_ms"], rows[2]["packet_id"] = 50, 10
        rows[3]["time_ms"], rows[3]["packet_id"] = 60, 11
        change = deepcopy(rows[3])
        change.update(time_ms=150, packet_id=25, payload={"LocationOffset": {"x": 0, "y": 0, "z": 101.5},
            "RotationOffset": {"Pitch": 0, "Yaw": 90, "Roll": 0}, "RelativeScale3D": {"X": 1, "Y": 1, "Z": 1}})
        layer, _ = self.reduce([rows[0], rows[2], rows[3], rows[1], change, rows[4], rows[5]])
        context = layer["context_attachments"][0]
        self.assertEqual(len(context["observations"]), 2)
        self.assertEqual(context["observations"][1]["fields"]["LocationOffset"], [0, 0, 101.5])
        self.assertEqual(context["observations"][1]["fields"]["RotationOffset"], [0, 90, 0])
        self.assertNotIn("AttachParent", context["observations"][1]["fields"])
        self.validate(layer)

    def test_only_exact_referenced_context_is_joined(self):
        rows = self.fixture()
        rows[1]["payload"]["FunctionObjectValues"][0]["Value"]["net_guid"] = 800
        layer, _ = self.reduce(rows)
        self.assertNotIn("context_attachments", layer)
        self.assertEqual(len(layer["effects"]), 1)

    def test_context_outside_effect_lifetime_is_not_joined(self):
        rows = self.fixture()
        rows[2].update(time_ms=201, packet_id=32)
        rows[3].update(time_ms=201, packet_id=32)
        rows[5].update(time_ms=300, packet_id=33)
        layer, _ = self.reduce([rows[0], rows[1], rows[4], rows[2], rows[3], rows[5]])
        self.assertNotIn("context_attachments", layer)

    def test_unproven_attachment_never_removes_valid_effects(self):
        mutations = [lambda row: row.update(was_decoded=False), lambda row: row.update(parsed_bits=324),
                     lambda row: row.update(class_path="/Game/Other"), lambda row: row.update(channel=9),
                     lambda row: row["payload"].update(AttachComponent={"net_guid": True, "path": "CharacterMesh0"}),
                     lambda row: row["payload"].update(LocationOffset={"X": float("nan"), "Y": 0, "Z": 0})]
        for mutate in mutations:
            with self.subTest(mutation=mutate):
                rows = self.fixture(); mutate(rows[3])
                layer, receipt = self.reduce(rows)
                self.assertNotIn("context_attachments", layer)
                self.assertEqual((len(layer["effects"]), layer["effects"][0]["stop_ms"]), (1, 200))
                self.assertEqual(receipt["counts"]["context_attachment_invalid_actors"], 1)

    def test_reused_context_guid_is_ambiguous(self):
        rows = self.fixture()
        rows.append(rows[2] | {"time_ms": 250, "packet_id": 40})
        layer, receipt = self.reduce(rows)
        self.assertNotIn("context_attachments", layer)
        self.assertEqual(receipt["counts"]["context_attachment_invalid_actors"], 1)

    def test_subobject_attachment_does_not_replace_actor_attachment(self):
        rows = self.fixture()
        subobject = deepcopy(rows[3]); subobject.update(is_actor=False, object_net_guid=999)
        subobject["payload"] = {"AttachComponent": {"net_guid": 900, "path": "OtherMesh"}}
        rows.insert(4, subobject)
        layer, _ = self.reduce(rows)
        self.assertEqual(len(layer["context_attachments"][0]["observations"]), 1)

    def test_budget_exhaustion_discards_only_optional_context_metadata(self):
        for name in ("MAX_CONTEXT_ACTORS", "MAX_CONTEXT_OBSERVATIONS"):
            with self.subTest(limit=name), patch("build_stream_recorded_effects." + name, 0):
                layer, receipt = self.reduce(self.fixture())
                self.assertNotIn("context_attachments", layer)
                self.assertEqual(len(layer["effects"]), 1)
                self.assertEqual(receipt["counts"]["context_attachment_budget_exceeded"], 1)

    def test_raw_provenance_is_recomputed_not_trusted_from_stream(self):
        rows = self.fixture(); rows[3]["_source"] = {"line": 999, "sha256": "f" * 64}
        layer, _ = self.reduce(rows)
        source = layer["context_attachments"][0]["observations"][0]["source"]
        self.assertEqual(source["line"], 4)
        self.assertNotEqual(source["sha256"], "f" * 64)

    def test_no_raw_provenance_produces_no_context_claim(self):
        layer, _ = reduce_recorded_effects(self.fixture(), roster())
        self.assertNotIn("context_attachments", layer)

    def test_validation_refuses_forged_activation_joins_order_and_values(self):
        original, _ = self.reduce(self.fixture())
        changes = [lambda c: c.update(particle_activation="at_play"), lambda c: c.update(effect_rows=[99]),
                   lambda c: c.update(context_guid=800), lambda c: c.update(class_path="../Shield"),
                   lambda c: c["observations"][0]["source"].update(line=1),
                   lambda c: c["observations"][0]["source"].update(sha256="bad"),
                   lambda c: c["observations"][0]["fields"].update(LocationOffset=[0, float("nan"), 0]),
                   lambda c: c["closed"].update(packet=0)]
        for change in changes:
            with self.subTest(change=change):
                layer = deepcopy(original); change(layer["context_attachments"][0])
                with self.assertRaisesRegex(ValueError, "context attachment"):
                    self.validate(layer)


if __name__ == "__main__":
    unittest.main()
