import hashlib
import json
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import unittest


TOOL = Path(__file__).resolve().parents[1] / "tools" / "map_compatibility_evidence.py"
CODE = "FixtureMap"
PACKAGE = f"/Game/Maps/{CODE}/{CODE}"
CONTENT = f"ShooterGame/Content/Maps/{CODE}"
WORLD = f"{CONTENT}/{CODE}.umap"
PRIMARY = f"{CONTENT}/{CODE}_PrimaryAsset.uasset"
BUILD = "++Ares-Core+release-13.09"
TOC = "a" * 64
EXE = "b" * 64


class MapCompatibilityEvidenceTests(unittest.TestCase):
    def setUp(self):
        workspace = tempfile.TemporaryDirectory()
        self.addCleanup(workspace.cleanup)
        self.root = Path(workspace.name)
        self.output = self.root / "evidence.json"
        self.metadata = {
            "Package": f"{PACKAGE}_PrimaryAsset",
            "Name": f"Default__{CODE}_PrimaryAsset_C",
            "Type": f"{CODE}_PrimaryAsset_C",
            "Properties": {"MapURL": PACKAGE, "FixtureMarker": "A"},
        }
        self.metadata_path = self.root / f"metadata/{CONTENT}/{CODE}_PrimaryAsset--0002--Default__{CODE}_PrimaryAsset_C.json"
        self.metadata_path.parent.mkdir(parents=True)
        self.write_json(self.metadata_path, self.metadata)
        metadata_bytes = self.metadata_path.read_bytes()
        self.metadata_pin = hashlib.sha256(metadata_bytes).hexdigest()
        container = {"Name": "pakchunk10-WindowsClient.utoc", "TocSha256": TOC, "UcasBytes": 8192}
        self.provenance = {
            "Schema": "agent-asset-export-provenance/1", "ExitCode": 0, "ContainersUnchanged": True,
            "Items": [{"Kind": "metadata", "Path": PRIMARY, "Passed": True}],
            "Outputs": [{
                "Path": self.metadata_path.relative_to(self.root).as_posix(),
                "Sha256": self.metadata_pin, "Bytes": len(metadata_bytes),
            }],
            "Containers": [container.copy()],
        }
        self.census = {
            "Schema": "mapkit-census/1", "ExitCode": 0, "Map": PACKAGE, "MapPackage": WORLD,
            "Levels": [{"Package": WORLD, "ExportClasses": {"World": 1}}],
            "Archives": {"Containers": [container.copy()]}, "Refused": None, "Fatal": None,
        }
        self.scan = {
            "schema": "mvm-installed-native-build-scan-1", "complete_scan": True,
            "source_unchanged_by_stat": True, "source_sha256": EXE, "matches": [{"value": BUILD}],
        }
        self.archive = {
            "schema": "private-lotus-repair-signed-sample-1", "build": BUILD,
            "installed_executable_sha256": EXE, "chunk10_toc_sha256": TOC, "chunk10_ucas_bytes": 8192,
            "all_samples_matched": True, "unique_signed_blocks": 2, "sample_bytes": 4096,
        }
        self.scene_manifest = self.root / "scene" / "scene-manifest.json"
        self.scene_manifest.parent.mkdir()
        self.glb_path = self.scene_manifest.with_name("fixture-world.glb")
        model = b'{"asset":{"version":"2.0","generator":"Fixture"},"scene":0,"scenes":[{"nodes":[]}]}'
        model += b" " * (-len(model) % 4)
        self.glb_bytes = struct.pack("<4sII", b"glTF", 2, 20 + len(model))
        self.glb_bytes += struct.pack("<I4s", len(model), b"JSON") + model
        self.glb_path.write_bytes(self.glb_bytes)
        self.scene_pin = hashlib.sha256(self.glb_bytes).hexdigest()
        self.scene = {
            "schema": "mapkit-scene-manifest/1", "map": PACKAGE, "code": CODE,
            "census_sha256": None, "failed_export_items": {},
            "products": {"world": {
                "product": "world", "glb": self.glb_path.name,
                "sha256": self.scene_pin, "bytes": len(self.glb_bytes),
            }},
        }

    @staticmethod
    def write_json(path, value):
        path.write_text(json.dumps(value, sort_keys=True), encoding="utf-8")

    def run_tool(self):
        arguments = [sys.executable, "-B", str(TOOL)]
        for key, value in {
            "provenance": self.provenance, "census": self.census,
            "build-scan": self.scan, "archive-receipt": self.archive,
        }.items():
            path = self.root / f"{key}.json"
            self.write_json(path, value)
            arguments.extend([f"--{key}", str(path)])
            if key == "census" and self.scene["census_sha256"] is None:
                self.scene["census_sha256"] = hashlib.sha256(path.read_bytes()).hexdigest()
        self.write_json(self.scene_manifest, self.scene)
        arguments.extend(["--scene-manifest", str(self.scene_manifest)])
        arguments.extend(["--output", str(self.output)])
        return subprocess.run(arguments, capture_output=True, text=True, timeout=10, check=False)

    def assert_rejected(self):
        result = self.run_tool()
        self.assertNotEqual(result.returncode, 0, result.stdout)
        self.assertTrue(result.stderr.strip())
        self.assertFalse(self.output.exists(), "Rejected inputs published a route")

    def use_native_archive_sample(self):
        census_rows = self.census["Archives"]["Containers"]
        export_rows = self.provenance["Containers"]
        for row in (census_rows[0], export_rows[0]):
            row.update(TocBytes=512, TocFlags=13, TocVersion=5, UcasLastWriteUtc="2026-11-07T21:08:13.2500962Z")
        export_rows.append(census_rows[0] | {"Name": "mapworld.utoc", "TocSha256": "d" * 64})
        self.archive = {
            "schema": "mvm-native-archive-sample-1", "build": BUILD,
            "installed_executable_sha256": EXE, "all_samples_matched": True,
            "build_scan_sha256": hashlib.sha256(json.dumps(self.scan, sort_keys=True).encode()).hexdigest(),
            "census_sha256": hashlib.sha256(json.dumps(self.census, sort_keys=True).encode()).hexdigest(),
            "provenance_sha256": hashlib.sha256(json.dumps(self.provenance, sort_keys=True).encode()).hexdigest(),
            "containers": [{
                "name": row["Name"], "toc_sha256": row["TocSha256"], "toc_bytes": 512, "ucas_bytes": 8192,
                "ucas_modified_ns": 1794085693250096200, "signed_block_count": 2,
                "sample_blocks": [
                    {"index": 0, "offset": 0, "bytes": 16, "sha1": "a" * 40},
                    {"index": 1, "offset": 16, "bytes": 16, "sha1": "b" * 40},
                ],
            } for row in export_rows],
            "unique_signed_blocks": 4, "sample_bytes": 64,
        }

    def test_accepts_a_native_archive_sample_for_the_exact_inputs(self):
        self.use_native_archive_sample()
        result = self.run_tool()
        self.assertEqual(result.returncode, 0, result.stderr)
        evidence = json.loads(self.output.read_text(encoding="utf-8"))
        self.assertEqual(evidence["replay_builds"], [BUILD])
        self.assertEqual(evidence["scene_sha256"], self.scene_pin)
        self.assertTrue(any(edge["json_pointer"] == "/containers/1/toc_sha256" and edge["value"] == "d" * 64
                            for edge in evidence["property_chain"]))

    def test_rejects_a_native_sample_that_omits_a_signed_archive(self):
        self.use_native_archive_sample()
        self.archive["containers"].pop()
        self.archive.update(unique_signed_blocks=2, sample_bytes=32)
        self.assert_rejected()

    def test_rejects_a_native_sample_that_pins_different_metadata_provenance(self):
        self.use_native_archive_sample()
        self.archive["provenance_sha256"] = "c" * 64
        self.assert_rejected()

    def test_rejects_a_native_sample_for_a_different_archive_write_time(self):
        self.use_native_archive_sample()
        self.archive["containers"][0]["ucas_modified_ns"] += 100
        self.assert_rejected()

    def test_rejects_a_native_sample_with_inconsistent_ranges_or_counts(self):
        self.use_native_archive_sample()
        self.archive["containers"][0]["sample_blocks"][1]["offset"] = 8184
        self.assert_rejected()

    def test_emits_evidence_for_exact_native_package_and_build(self):
        result = self.run_tool()
        self.assertEqual(result.returncode, 0, result.stderr)
        evidence = json.loads(self.output.read_text(encoding="utf-8"))
        self.assertEqual(evidence["schema"], "mvm-map-compatibility-evidence-1")
        self.assertEqual(evidence["kind"], "source_native_metadata")
        self.assertEqual(evidence["codename"], CODE)
        self.assertEqual(evidence["native_package"], PACKAGE)
        self.assertEqual(evidence["replay_builds"], [BUILD])
        self.assertEqual(evidence["asset_source_build"], BUILD)
        self.assertEqual(evidence["scene_sha256"], self.scene_pin)
        self.assertEqual(evidence["route_scope"], "exact_native_package_and_build")
        self.assertTrue(any(
            row["json_pointer"] == "/Properties/MapURL" and row["value"] == PACKAGE
            and row["source"]["sha256"] == self.metadata_pin
            for row in evidence["property_chain"]
        ))
        self.assertTrue(any(
            row["json_pointer"] == "/products/world/sha256" and row["value"] == self.scene_pin
            for row in evidence["property_chain"]
        ))

    def test_rejects_census_world_package_mismatch(self):
        wrong_world = f"{CONTENT}/OtherWorld.umap"
        self.census["MapPackage"] = wrong_world
        self.census["Levels"][0]["Package"] = wrong_world
        self.assert_rejected()

    def test_rejects_nonmatching_shared_toc_digest(self):
        self.census["Archives"]["Containers"][0]["TocSha256"] = "c" * 64
        self.assert_rejected()

    def test_rejects_unshared_signed_toc(self):
        self.census["Archives"]["Containers"][0]["Name"] = "pakchunk11-WindowsClient.utoc"
        self.assert_rejected()

    def test_rejects_partial_build_even_if_both_receipts_agree(self):
        self.scan["matches"][0]["value"] = self.archive["build"] = "13.09"
        self.assert_rejected()

    def test_rejects_signed_executable_digest_mismatch(self):
        self.archive["installed_executable_sha256"] = "c" * 64
        self.assert_rejected()

    def test_rejects_signed_toc_digest_mismatch(self):
        self.archive["chunk10_toc_sha256"] = "c" * 64
        self.assert_rejected()

    def test_rejects_pin_mismatched_metadata_bytes(self):
        self.metadata["Properties"]["FixtureMarker"] = "B"
        self.write_json(self.metadata_path, self.metadata)
        self.assert_rejected()

    def test_rejects_scene_manifest_for_different_census_bytes(self):
        self.scene["census_sha256"] = "c" * 64
        self.assert_rejected()

    def test_rejects_scene_manifest_for_different_map(self):
        self.scene["map"] = "/Game/Maps/OtherWorld/OtherWorld"
        self.assert_rejected()

    def test_rejects_scene_world_when_bytes_change_at_same_size(self):
        self.glb_path.write_bytes(self.glb_bytes.replace(b"Fixture", b"Another"))
        self.assert_rejected()

    def test_rejects_pinned_world_outside_scene_manifest_directory(self):
        self.glb_path.rename(self.root / "outside.glb")
        self.scene["products"]["world"]["glb"] = "../outside.glb"
        self.assert_rejected()

    @unittest.skipUnless(sys.platform == "win32", "Windows path form")
    def test_accepts_the_long_path_form_inside_the_directory_only(self):
        self.scene["products"]["world"]["glb"] = "\\\\?\\" + str(self.glb_path.resolve())
        self.assertEqual(self.run_tool().returncode, 0)
        self.output.unlink()
        outside = self.root / "outside.glb"
        self.glb_path.rename(outside)
        self.scene["products"]["world"]["glb"] = "\\\\?\\" + str(outside.resolve())
        self.assert_rejected()

    def test_keeps_existing_output(self):
        previous = b"Existing evidence"
        self.output.write_bytes(previous)
        result = self.run_tool()
        self.assertNotEqual(result.returncode, 0, result.stdout)
        self.assertEqual(self.output.read_bytes(), previous)


if __name__ == "__main__":
    unittest.main()
