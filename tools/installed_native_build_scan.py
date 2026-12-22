"""Hash a local executable and identify its one observed full release build."""

import argparse
import hashlib
import os
from pathlib import Path
import re
import stat
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parent))  # the bundled Python does not add a script's own folder
from map_compatibility_evidence import publish  # noqa: E402


CHUNK_BYTES = 65536
OVERLAP_BYTES = 1024
MAX_BYTES = 1 << 30
MAX_SECONDS = 600  # seconds on a normal PC; a slow or busy drive needs far longer
MATCH_LIMIT = 256
PREFIX = "++Ares-Core+release-"
PATTERNS = (
    ("ascii", PREFIX.encode("ascii"), re.compile(rb"[0-9]{1,3}\.[0-9]{1,3}(?![A-Za-z0-9_.+\-])")),
    ("utf16-le", PREFIX.encode("utf-16-le"), re.compile(
        rb"(?:[0-9]\x00){1,3}\.\x00(?:[0-9]\x00){1,3}(?![A-Za-z0-9_.+\-]\x00)"
    )),
)


def find_builds(buffer, start_limit, origin):
    """Inspect markers starting before the retained lookahead region."""
    for encoding, marker, version in PATTERNS:
        start = buffer.find(marker)
        while 0 <= start < start_limit:
            match = version.match(buffer, start + len(marker))
            if match is None:
                raise ValueError(f"invalid or partial release build at byte {origin + start} ({encoding})")
            end = match.end()
            yield {
                "encoding": encoding,
                "offset": origin + start,
                "bytes": end - start,
                "value": buffer[start:end].decode("ascii" if encoding == "ascii" else "utf-16-le"),
            }
            start = buffer.find(marker, end)


def source_identity(info):
    return (info.st_dev, info.st_ino, stat.S_IFMT(info.st_mode), info.st_size, info.st_mtime_ns)


def unchanged(before, after):
    return source_identity(before) == source_identity(after) and before.st_ctime_ns == after.st_ctime_ns


def scan(executable):
    """Return a receipt only for a complete, stable, unambiguous source."""
    source = Path(os.path.abspath(executable))
    start = time.monotonic()
    before = source.stat()
    if not stat.S_ISREG(before.st_mode):
        raise ValueError("source executable must be a regular file")
    if before.st_size > MAX_BYTES:
        raise ValueError("source executable exceeds the scan byte limit")

    def check_deadline():
        if time.monotonic() - start > MAX_SECONDS:
            raise ValueError("source executable scan exceeded its wall deadline")

    digest = hashlib.sha256()
    scanned = 0
    tail = b""
    matches = []
    observed = None
    with source.open("rb") as stream:
        opened = os.fstat(stream.fileno())
        # Windows path and handle stat can disagree on execute permissions and
        # ctime. Compare file identity here, then check each view against itself.
        if source_identity(opened) != source_identity(before):
            raise ValueError("source executable changed before opening")
        while scanned < before.st_size:
            check_deadline()
            data = stream.read(min(CHUNK_BYTES, before.st_size - scanned))
            if not data:
                raise ValueError("source executable changed during the scan")
            digest.update(data)
            buffer = tail + data
            origin = scanned - len(tail)
            scanned += len(data)
            # Assign each start offset to one buffer. At intermediate reads the
            # retained suffix supplies enough bytes for the marker and its boundary.
            start_limit = len(buffer) if scanned == before.st_size else max(0, len(buffer) - OVERLAP_BYTES)
            for row in find_builds(buffer, start_limit, origin):
                if len(matches) >= MATCH_LIMIT:
                    raise ValueError("release build match limit exceeded")
                if observed is not None and row["value"] != observed:
                    raise ValueError("ambiguous release builds in source executable")
                observed = row["value"]
                matches.append(row)
            tail = buffer[start_limit:]
        if stream.read(1) or not unchanged(opened, os.fstat(stream.fileno())) or not unchanged(before, source.stat()):
            raise ValueError("source executable changed during the scan")
    check_deadline()
    if not matches:
        raise ValueError("no full release build in source executable")

    return {
        "schema": "mvm-installed-native-build-scan-1",
        "source": str(source),
        "source_bytes": before.st_size,
        "source_mtime_ns": before.st_mtime_ns,
        "source_sha256": digest.hexdigest(),
        "complete_scan": True,
        "source_unchanged_by_stat": True,
        "scanned_bytes": scanned,
        "seconds": round(time.monotonic() - start, 3),
        "stop_reason": None,
        "matches": sorted(matches, key=lambda row: row["offset"]),
        "limits": {
            "chunk_bytes": CHUNK_BYTES, "overlap_bytes": OVERLAP_BYTES,
            "max_bytes": MAX_BYTES, "seconds": MAX_SECONDS, "match_count": MATCH_LIMIT,
        },
        "read_only": True,
        "gpu_used": False,
        "game_launched": False,
        "registration_enabled": False,
    }


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--executable", required=True, type=Path, help="local executable file to scan")
    parser.add_argument("--output", required=True, type=Path, help="new build scan receipt JSON file")
    args = parser.parse_args(argv)
    try:
        if os.path.lexists(args.output):
            raise FileExistsError(f"receipt already exists: {args.output}")
        publish(args.output, scan(args.executable))
    except (OSError, ValueError) as error:
        parser.exit(1, f"installed build scan: {error}\n")


if __name__ == "__main__":
    main()
