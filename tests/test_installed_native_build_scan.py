import hashlib
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest import mock


TOOL = Path(__file__).resolve().parents[1] / "tools" / "installed_native_build_scan.py"
BUILD = "++Ares-Core+release-13.09"


class InstalledNativeBuildScanTests(unittest.TestCase):
    def setUp(self):
        workspace = tempfile.TemporaryDirectory()
        self.addCleanup(workspace.cleanup)
        self.root = Path(workspace.name)
        self.source = self.root / "fixture.exe"
        self.output = self.root / "build-scan.json"

    def run_tool(self):
        return subprocess.run(
            [sys.executable, "-B", str(TOOL), "--executable", str(self.source), "--output", str(self.output)],
            capture_output=True, text=True, timeout=10, check=False,
        )

    def assert_rejected(self, reason):
        result = self.run_tool()
        self.assertNotEqual(result.returncode, 0, result.stdout)
        self.assertIn(reason, result.stderr)
        self.assertFalse(self.output.exists())

    @staticmethod
    def load_tool():
        spec = importlib.util.spec_from_file_location("installed_native_build_scan", TOOL)
        module = importlib.util.module_from_spec(spec)
        with mock.patch.object(sys, "path", [str(TOOL.parent), *sys.path]):
            spec.loader.exec_module(module)
        return module

    def test_receipt_keeps_same_build_in_both_encodings_across_chunks(self):
        chunk_bytes = 65536
        ascii_build = BUILD.encode("ascii")
        utf16_build = BUILD.encode("utf-16-le")
        ascii_offset = chunk_bytes - len(ascii_build) + 1
        utf16_offset = 2 * chunk_bytes - 17
        prefix = b"\xff" * ascii_offset + ascii_build + b"\0"
        contents = prefix + b"\xcc" * (utf16_offset - len(prefix)) + utf16_build + b"\0\0"
        self.source.write_bytes(contents)

        result = self.run_tool()
        self.assertEqual(result.returncode, 0, result.stderr)
        receipt = json.loads(self.output.read_text(encoding="utf-8"))
        self.assertEqual(receipt["schema"], "mvm-installed-native-build-scan-1")
        self.assertEqual(Path(receipt["source"]), self.source)
        self.assertEqual(receipt["source_bytes"], len(contents))
        self.assertEqual(receipt["scanned_bytes"], len(contents))
        self.assertEqual(receipt["source_mtime_ns"], self.source.stat().st_mtime_ns)
        self.assertEqual(receipt["source_sha256"], hashlib.sha256(contents).hexdigest())
        self.assertTrue(receipt["complete_scan"])
        self.assertTrue(receipt["source_unchanged_by_stat"])
        self.assertIsNone(receipt["stop_reason"])
        self.assertEqual(receipt["matches"], [
            {"encoding": "ascii", "offset": ascii_offset, "bytes": len(ascii_build), "value": BUILD},
            {"encoding": "utf16-le", "offset": utf16_offset, "bytes": len(utf16_build), "value": BUILD},
        ])

    def test_accepts_complete_build_at_eof(self):
        self.source.write_bytes(BUILD.encode("utf-16-le"))
        result = self.run_tool()
        self.assertEqual(result.returncode, 0, result.stderr)
        receipt = json.loads(self.output.read_text(encoding="utf-8"))
        self.assertEqual(receipt["matches"][0]["value"], BUILD)

    def test_rejects_distinct_builds_across_encodings(self):
        self.source.write_bytes(BUILD.encode("ascii") + b"\0" + BUILD.replace("13.09", "13.10").encode("utf-16-le"))
        self.assert_rejected("ambiguous")

    def test_rejects_partial_or_extended_tokens_even_after_a_valid_match(self):
        for invalid in ("++Ares-Core+release-13.", BUILD + "9a", BUILD + "-test", BUILD + ".2"):
            for encoding in ("ascii", "utf-16-le"):
                with self.subTest(value=invalid, encoding=encoding):
                    self.source.write_bytes(BUILD.encode("ascii") + b"\0" + invalid.encode(encoding))
                    self.assert_rejected("invalid or partial")

    def test_rejects_file_without_a_build(self):
        self.source.write_bytes(b"sample executable without an embedded build")
        self.assert_rejected("no full release build")

    def test_rejects_match_count_over_limit(self):
        self.source.write_bytes((BUILD.encode("ascii") + b"\0") * 257)
        self.assert_rejected("match limit")

    def test_keeps_existing_output(self):
        self.source.write_bytes(BUILD.encode("ascii"))
        previous = b"existing receipt"
        self.output.write_bytes(previous)
        result = self.run_tool()
        self.assertNotEqual(result.returncode, 0, result.stdout)
        self.assertEqual(self.output.read_bytes(), previous)
        self.assertEqual(set(self.root.iterdir()), {self.source, self.output})

    def test_rejects_nonregular_input(self):
        self.source.mkdir()
        self.assert_rejected("regular file")

    def test_rejects_oversized_source(self):
        tool = self.load_tool()
        self.source.write_bytes(BUILD.encode("ascii"))
        with mock.patch.object(tool, "MAX_BYTES", 10):
            with self.assertRaisesRegex(ValueError, "byte limit"):
                tool.scan(self.source)

    def test_rejects_exceeded_scan_deadline(self):
        tool = self.load_tool()
        self.source.write_bytes(BUILD.encode("ascii"))
        with mock.patch.object(tool, "MAX_SECONDS", -1):
            with self.assertRaisesRegex(ValueError, "wall deadline"):
                tool.scan(self.source)

    def test_publish_does_not_replace_competing_receipt(self):
        tool = self.load_tool()
        link = os.link
        previous = b"competing receipt"

        def create_competing_receipt(source, destination):
            self.output.write_bytes(previous)
            link(source, destination)

        with mock.patch.object(os, "link", side_effect=create_competing_receipt):
            with self.assertRaises(FileExistsError):
                tool.publish(self.output, {"schema": "fixture"})
        self.assertEqual(self.output.read_bytes(), previous)
        self.assertEqual(list(self.root.iterdir()), [self.output])

    def test_rejects_changed_source_after_read(self):
        tool = self.load_tool()
        self.source.write_bytes(BUILD.encode("ascii"))
        before = self.source.stat()
        original = tool.find_builds

        def change_after_read(*arguments):
            rows = original(*arguments)
            os.utime(self.source, ns=(before.st_atime_ns, before.st_mtime_ns + 10_000_000_000))
            return rows

        with mock.patch.object(tool, "find_builds", side_effect=change_after_read) as inspected:
            with self.assertRaisesRegex(ValueError, "changed during the scan"):
                tool.scan(self.source)
        inspected.assert_called_once()


if __name__ == "__main__":
    unittest.main()
