"""Synthetic envelope checks, without gameplay parsing or external files."""
import contextlib
import io
import json
from pathlib import Path
import struct
import tempfile
import unittest

import envelope_events


ROOT = next(p for p in Path(__file__).resolve().parents if (p / 'AGENTS.md').is_file())


def string(value):
    raw = value.encode() + b'\0'
    return struct.pack('<i', len(raw)) + raw


def fixture():
    header = struct.pack('<IIiIII', 0x2CF5A13D, 19, 0, 0, 32, 0)
    header += bytes(16) + struct.pack('<HHHI', 5, 3, 2, 1)
    header += string('++Ares-Core+release-fixture') + struct.pack('<IIII', 0, 522, 1009, 0)
    event = string('ignored') + string('roundStarted') + string('ignored')
    event += struct.pack('<IIiII', 100, 100, 8, 0, 0)
    source = struct.pack('<IIiIIIII', 0x43F4EFDD, 7, 1, 0x95A4F03E, 0x7E0B49E4, 0xBA43D356, 0x94FF87D9, 7)
    source += struct.pack('<iII', 1000, 0, 0) + string('fixture')
    source += struct.pack('<IqIIi', 0, 638000000000000000, 0, 0, 0)
    return source + struct.pack('<Ii', 0, len(header)) + header + struct.pack('<Ii', 3, len(event)) + event


class EnvelopeTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(dir=ROOT / '.local' / 'tmp')
        self.addCleanup(self.temp.cleanup)
        self.base = Path(self.temp.name)
        self.source = self.base / 'fixture.vrf'
        self.source.write_bytes(fixture())

    def test_generic_envelope_is_self_contained_and_preserves_event_integer(self):
        out = self.base / 'out'
        with contextlib.redirect_stdout(io.StringIO()):
            envelope_events.run(self.source, out)
        summary = json.loads((out / 'summary.json').read_text())
        event = json.loads((out / 'events.ndjson').read_text())
        self.assertEqual(summary['source_sha256'], envelope_events.read_metadata(self.source)['source_sha256'])
        self.assertEqual(summary['event_group_counts'], {'roundStarted': 1})
        self.assertEqual(event['observed_uint32_words'], [0])
        self.assertFalse(summary['payload_packets_decoded'])

    def test_source_mutation_after_metadata_never_writes_summary(self):
        original = envelope_events.read_metadata

        def mutate(path):
            value = original(path)
            raw = bytearray(Path(path).read_bytes())
            raw[36] ^= 1  # An uninterpreted integer; structure stays parseable.
            Path(path).write_bytes(raw)
            return value

        envelope_events.read_metadata = mutate
        self.addCleanup(setattr, envelope_events, 'read_metadata', original)
        out = self.base / 'mutated'
        with self.assertRaisesRegex(ValueError, 'source changed'):
            envelope_events.run(self.source, out)
        self.assertFalse((out / 'summary.json').exists())

    def test_output_cannot_escape_repository(self):
        out = ROOT.parent / 'forbidden-envelope-output'
        with self.assertRaisesRegex(ValueError, 'repository'):
            envelope_events.run(self.source, out)
        self.assertFalse(out.exists())


if __name__ == '__main__':
    unittest.main()
