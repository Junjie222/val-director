import datetime
import hashlib
import json
import os
from pathlib import Path
import struct
import sys
import tempfile
import unittest
from unittest.mock import patch


sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
import native_archive_sample as sampler


BUILD = "++Ares-Core+release-13.09"
FIXTURE_MTIME_NS = 1_780_000_000_123_456_700


def utc_stamp(ns):
    seconds, fraction = divmod(ns, 1_000_000_000)
    whole = datetime.datetime.fromtimestamp(seconds, datetime.timezone.utc)
    return f"{whole:%Y-%m-%dT%H:%M:%S}.{fraction // 100:07d}Z"


def packed_block(offset, compressed, decoded, method):
    return (offset.to_bytes(5, "little") + compressed.to_bytes(3, "little")
            + decoded.to_bytes(3, "little") + bytes([method]))


def archive_fixture(count, *, flags=13, flags_high=0, version=5, partitions=1, bad_offset=False):
    header = bytearray(144)
    header[:16] = b"-==--==--==--==-"
    header[16] = version
    struct.pack_into("<9I", header, 20, 144, 3, count, 12, 2, 16, 64, 0, partitions)
    header[80] = flags
    header[81] = flags_high
    struct.pack_into("<IQI", header, 84, 2, 4096, 1)
    ucas = bytearray(b"physical prefix!")
    entries, hashes, witnesses = [], [], []
    for index in range(count):
        offset = len(ucas)
        compressed = bytes([index + 1]) * 19
        padded = compressed + b"\x5a" * 13
        ucas.extend(padded)
        entries.append(packed_block((1 << 40) - 1 if bad_offset and index == 0 else offset, 19, 64, 2))
        signature = hashlib.sha1(padded).digest()
        hashes.append(signature)
        witnesses.append({"index": index, "offset": offset, "bytes": len(padded), "sha1": signature.hex()})
    methods = b"Zlib".ljust(16, b"\0") + b"Oodle".ljust(16, b"\0")
    toc = (header + b"\x11" * (3 * 22 + 3 * 4) + b"".join(entries) + methods
           + struct.pack("<I", 7) + b"\x22" * 14 + b"".join(hashes))
    return bytes(toc), bytes(ucas), witnesses


class NativeArchiveSampleTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.install = self.root / "live"
        self.paks = self.install / "ShooterGame/Content/Paks"
        self.paks.mkdir(parents=True)
        self.exe = self.install / "ShooterGame/Binaries/Win64/VALORANT-Win64-Shipping.exe"
        self.exe.parent.mkdir(parents=True)
        marker = BUILD.encode("utf-16-le")
        exe_bytes = b"abc" + marker + b"xyz"
        self.exe.write_bytes(exe_bytes)
        self.scan = {
            "schema": "mvm-installed-native-build-scan-1", "complete_scan": True,
            "source_unchanged_by_stat": True, "source_bytes": len(exe_bytes),
            "scanned_bytes": len(exe_bytes), "source_sha256": hashlib.sha256(exe_bytes).hexdigest(),
            "source_mtime_ns": self.exe.stat().st_mtime_ns,
            "matches": [{"value": BUILD, "encoding": "utf16-le", "offset": 3, "bytes": len(marker)}],
        }
        self.census = {"Schema": "mapkit-census/1", "ExitCode": 0, "Errors": [],
                       "Archives": {"Containers": [], "Fatal": None, "Refused": None}}
        self.provenance = {"Schema": "agent-asset-export-provenance/1", "ExitCode": 0,
                           "ContainersUnchanged": True, "Containers": []}
        self.census_file = self.root / "census.json"
        self.scan_file = self.root / "scan.json"
        self.provenance_file = self.root / "provenance.json"
        self.output = self.root / "sample.json"

    def add_container(self, name, count, *, truncate=False, provenance_only=False, **options):
        toc, ucas, witnesses = archive_fixture(count, **options)
        if truncate:
            toc = toc[:-1]
        toc_path = self.paks / name
        toc_path.write_bytes(toc)
        ucas_path = toc_path.with_suffix(".ucas")
        ucas_path.write_bytes(ucas)
        os.utime(ucas_path, ns=(FIXTURE_MTIME_NS, FIXTURE_MTIME_NS))
        ns = ucas_path.stat().st_mtime_ns
        row = {
            "Name": name, "Path": "historical path is not used", "TocSha256": hashlib.sha256(toc).hexdigest(),
            "TocBytes": len(toc), "TocFlags": toc[80], "TocVersion": toc[16], "UnchangedAfterRun": True,
            "UcasBytes": len(ucas), "UcasLastWriteUtc": utc_stamp(ns),
        }
        self.provenance["Containers"].append(row.copy())
        if not provenance_only:
            self.census["Archives"]["Containers"].append(row)
        return ucas_path, witnesses

    def write_inputs(self):
        self.census_file.write_text(json.dumps(self.census), encoding="utf-8")
        self.scan_file.write_text(json.dumps(self.scan), encoding="utf-8")
        self.provenance_file.write_text(json.dumps(self.provenance), encoding="utf-8")

    def generate(self):
        self.write_inputs()
        return sampler.generate(self.install, self.census_file, self.scan_file, self.provenance_file)

    def test_samples_all_signed_archives_with_deterministic_endpoints_and_padded_hashes(self):
        ucas, witnesses = self.add_container("pakchunk10-WindowsClient.utoc", 10)
        _, single = self.add_container("global.utoc", 1, flags=4)
        _, extra = self.add_container("pakchunk2-WindowsClient.utoc", 2, provenance_only=True)
        result = self.generate()
        self.assertEqual(result["schema"], "mvm-native-archive-sample-1")
        self.assertEqual(result["build"], BUILD)
        self.assertEqual(result["installed_executable_sha256"], self.scan["source_sha256"])
        self.assertEqual(result["build_scan_sha256"], hashlib.sha256(self.scan_file.read_bytes()).hexdigest())
        self.assertEqual(result["census_sha256"], hashlib.sha256(self.census_file.read_bytes()).hexdigest())
        self.assertEqual(result["provenance_sha256"], hashlib.sha256(self.provenance_file.read_bytes()).hexdigest())
        self.assertIs(result["all_samples_matched"], True)
        self.assertEqual(result["unique_signed_blocks"], 11)
        self.assertEqual(result["sample_bytes"], 11 * 32)
        containers = {entry["name"]: entry for entry in result["containers"]}
        self.assertEqual(containers["global.utoc"]["sample_blocks"], single)
        self.assertEqual(containers["pakchunk2-WindowsClient.utoc"]["sample_blocks"], extra)
        chunk = containers["pakchunk10-WindowsClient.utoc"]
        self.assertEqual(chunk["signed_block_count"], 10)
        self.assertEqual(chunk["ucas_modified_ns"], ucas.stat().st_mtime_ns)
        self.assertEqual(chunk["sample_blocks"], [witnesses[i] for i in (0, 1, 2, 3, 5, 6, 7, 9)])

    def test_detects_tampered_padding_even_with_census_size_and_time(self):
        ucas, witnesses = self.add_container("global.utoc", 2, flags=4)
        with ucas.open("r+b") as stream:
            stream.seek(witnesses[0]["offset"] + 31)
            stream.write(b"x")
        os.utime(ucas, ns=(FIXTURE_MTIME_NS, FIXTURE_MTIME_NS))
        with self.assertRaisesRegex(ValueError, "signed block hash"):
            self.generate()

    def test_refuses_a_changed_ucas_timestamp(self):
        ucas, _ = self.add_container("global.utoc", 1, flags=4)
        os.utime(ucas, ns=(FIXTURE_MTIME_NS + 1000, FIXTURE_MTIME_NS + 1000))
        with self.assertRaisesRegex(ValueError, "UCAS.*timestamp"):
            self.generate()

    def test_refuses_out_of_partition_block(self):
        self.add_container("global.utoc", 1, flags=4, bad_offset=True)
        with self.assertRaisesRegex(ValueError, "block.*bounds"):
            self.generate()

    def test_refuses_truncated_signed_table(self):
        self.add_container("global.utoc", 1, flags=4, truncate=True)
        with self.assertRaisesRegex(ValueError, "signed.*table"):
            self.generate()

    def test_refuses_unsigned_encrypted_or_unobserved_versions(self):
        for name, options in (("pakchunk0-WindowsClient.utoc", {"flags": 6}),
                              ("pakchunk1-WindowsClient.utoc", {"version": 6}),
                              ("pakchunk2-WindowsClient.utoc", {"partitions": 2}),
                              ("pakchunk3-WindowsClient.utoc", {"flags": 9}),
                              ("pakchunk4-WindowsClient.utoc", {"flags_high": 1})):
            with self.subTest(name=name):
                self.census["Archives"]["Containers"].clear()
                self.provenance["Containers"].clear()
                self.add_container(name, 1, **options)
                with self.assertRaisesRegex(ValueError, "unsupported|unencrypted|flags differ"):
                    self.generate()

    def test_refuses_build_marker_not_at_its_pinned_offset(self):
        self.add_container("global.utoc", 1, flags=4)
        self.scan["matches"][0]["offset"] += 1
        with self.assertRaisesRegex(ValueError, "executable.*marker"):
            self.generate()

    def test_refuses_missing_competing_executable_marker_even_with_matching_executable_pin(self):
        self.add_container("global.utoc", 1, flags=4)
        exe_bytes = self.exe.read_bytes() + b"\0++Ares-Core+release-13.08\0"
        self.exe.write_bytes(exe_bytes)
        self.scan.update(source_bytes=len(exe_bytes), scanned_bytes=len(exe_bytes),
                         source_sha256=hashlib.sha256(exe_bytes).hexdigest(),
                         source_mtime_ns=self.exe.stat().st_mtime_ns)
        with self.assertRaisesRegex(ValueError, "ambiguous release builds"):
            self.generate()

    def test_refuses_missing_repeat_of_same_executable_marker(self):
        self.add_container("global.utoc", 1, flags=4)
        exe_bytes = self.exe.read_bytes() + b"\0" + BUILD.encode("ascii") + b"\0"
        self.exe.write_bytes(exe_bytes)
        self.scan.update(source_bytes=len(exe_bytes), scanned_bytes=len(exe_bytes),
                         source_sha256=hashlib.sha256(exe_bytes).hexdigest(),
                         source_mtime_ns=self.exe.stat().st_mtime_ns)
        with self.assertRaisesRegex(ValueError, "executable.*marker"):
            self.generate()

    def test_refuses_different_identity_for_a_shared_archive(self):
        self.add_container("global.utoc", 1, flags=4)
        self.provenance["Containers"][0]["TocSha256"] = "0" * 64
        with self.assertRaisesRegex(ValueError, "archive identit"):
            self.generate()

    def test_cli_publishes_once(self):
        self.add_container("global.utoc", 1, flags=4)
        self.write_inputs()
        args = ["--install-root", str(self.install), "--census", str(self.census_file),
                "--build-scan", str(self.scan_file), "--provenance", str(self.provenance_file),
                "--output", str(self.output)]
        with patch.object(sampler, "assert_game_closed"):
            sampler.main(args)
            original = self.output.read_bytes()
            self.assertEqual(json.loads(original)["unique_signed_blocks"], 1)
            with self.assertRaises(SystemExit) as error:
                sampler.main(args)
            self.assertEqual(error.exception.code, 1)
        self.assertEqual(self.output.read_bytes(), original)


if __name__ == "__main__":
    unittest.main()
