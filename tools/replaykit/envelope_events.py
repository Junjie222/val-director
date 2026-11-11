"""Bounded, read-only replay envelope/event inventory; never decrypts payloads."""
# Embedded Python does not add a script directory to its isolated search path.
import sys as _sys
from pathlib import Path as _Path
_sys.path.insert(0, str(_Path(__file__).resolve().parent))

import argparse
import collections
import datetime
import hashlib
import json
import pathlib
import struct
from demo_inventory import _Reader, read_metadata

WORDS = {'characterDeath': 2, 'characterUltimateUsed': 1,
         'roundStarted': 1, 'switchTeams': 1}


def run(source, out, root=None):
    source, out = pathlib.Path(source).resolve(), pathlib.Path(out).resolve()
    root = pathlib.Path(root).resolve() if root is not None else out.parent
    if root is None or out == root or not out.is_relative_to(root):
        raise ValueError('Envelope output must stay inside the repository')
    if source.stat().st_size > 256 * 1024 * 1024:
        raise ValueError('Envelope source exceeds the 256 MiB input budget')
    out.mkdir(parents=True, exist_ok=False)
    metadata = read_metadata(source)
    size = source.stat().st_size
    groups, chunks, rows, raw_ticks = collections.Counter(), collections.Counter(), [], None
    with source.open('rb') as stream:
        r = _Reader(stream, size)
        assert r.number('I') == 0x43F4EFDD and r.number('I') == 7
        custom = r.number('i')
        if not 0 <= custom <= 1024:
            raise ValueError('Invalid custom version count')
        r.skip(custom * 20)
        duration = r.number('i')
        r.skip(8)
        r.string()
        r.flag()
        raw_ticks = r.number('q')
        r.flag()
        r.flag()
        r.skip(r.number('i'))  # Encryption material is never retained or printed.
        while stream.tell() < size:
            if size - stream.tell() < 8:
                raise ValueError('Trailing incomplete chunk header')
            kind, span = r.number('I'), r.number('i')
            start = stream.tell()
            if span < 0 or start + span > size:
                raise ValueError('Invalid chunk span')
            chunks[kind] += 1
            if kind == 3:
                event = _Reader(stream, start + span)
                event.string()  # ID skipped; not interpreted as match or player identity.
                group = event.string()
                event.string()  # Metadata skipped; no player names or account data exported.
                t0, t1, count = event.number('I'), event.number('I'), event.number('i')
                if count < 0 or count > 16 * 1024 * 1024:
                    raise ValueError('Event payload budget exceeded')
                groups[group] += 1
                words = WORDS.get(group, 0)
                if words and count < 4 + 4 * words:
                    raise ValueError('Known event payload is too short')
                refs = []
                if words:
                    event.skip(4)
                    refs = [event.number('I') for _ in range(words)]
                    event.skip(count - 4 - words * 4)
                else:
                    event.skip(count)
                rows.append(dict(group=group, time_ms=t0, end_ms=t1,
                                 observed_uint32_words=refs, source_chunk_offset=start - 8,
                                 payload_bytes=count))
            stream.seek(start + span)
    digest = hashlib.sha256()
    with source.open('rb') as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b''):
            digest.update(block)
    if source.stat().st_size != size or digest.hexdigest() != metadata['source_sha256']:
        raise ValueError('Replay source changed during envelope read')
    if duration != metadata['duration_ms']:
        raise ValueError('Envelope duration mismatch')
    ticks_epoch = datetime.datetime(1, 1, 1, tzinfo=datetime.timezone.utc)
    timestamp = ticks_epoch + datetime.timedelta(microseconds=raw_ticks // 10)
    event_path = out / 'events.ndjson'
    with event_path.open('w', encoding='utf-8', newline='\n') as target:
        for row in rows:
            target.write(json.dumps(row, separators=(',', ':')) + '\n')
    summary = dict(schema='mvm-envelope-events-1', source_file=source.name,
                   source_sha256=metadata['source_sha256'], source_size_bytes=size,
                   duration_ms=duration, replay_timestamp_raw_ticks=raw_ticks,
                   replay_timestamp_utc=timestamp.isoformat(), chunk_counts=dict(chunks),
                   event_group_counts=dict(groups), events=len(rows),
                   first_event_ms=min((v['time_ms'] for v in rows), default=None),
                   last_event_ms=max((v['time_ms'] for v in rows), default=None),
                   events_sha256=hashlib.sha256(event_path.read_bytes()).hexdigest(),
                   payload_packets_decoded=False,
                   limitations=['Envelope event timestamps and raw integer references only.',
                                'Integer word roles follow the existing audited plaintext event reader.',
                                'No player-name, team, winner, alive-state, POV-owner or camera inference.'])
    (out / 'summary.json').write_text(json.dumps(summary, indent=2) + '\n', encoding='utf-8')
    print(json.dumps(summary, indent=2))


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('source')
    parser.add_argument('out')
    parser.add_argument('--root')
    args = parser.parse_args()
    run(args.source, args.out, args.root)
