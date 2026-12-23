"""Sample stored signed IoStore block hashes from a local VALORANT install."""

import argparse
import csv
import hashlib
import os
from pathlib import Path
import stat
import struct
import subprocess
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parent))  # the bundled Python does not add a script's own folder
from installed_native_build_scan import scan, source_identity, unchanged  # noqa: E402
from map_compatibility_evidence import (  # noqa: E402
    ARCHIVE_SAMPLE_SCHEMA, MAX_SAMPLE_BYTES, MIB,
    archive_rows, archive_time_ns, matching_archive_rows, positive_integer, product_path,
    publish, read_document, require, require_sampleable_archives, signed_sample_indices, valid_sha,
)


MAX_TOC_BYTES = 128 * MIB
MAX_TOTAL_TOC_BYTES = 256 * MIB
DEADLINE_SECONDS = 1200  # reads the program three times and every sampled index once
TOC_MAGIC = b"-==--==--==--==-"
TOC_HEADER_BYTES = 144
BLOCK_ENTRY_BYTES = 12


def assert_game_closed():
    if os.name == "nt":
        processes = subprocess.run(["tasklist", "/FO", "CSV", "/NH"], capture_output=True,
                                   text=True, errors="replace", check=True, timeout=5).stdout
        names = {row[0].casefold() for row in csv.reader(processes.splitlines()) if row}
        require(not names.intersection({"valorant.exe", "valorant-win64-shipping.exe"}),
                "close VALORANT before sampling its installation")


def regular_file_stat(path):
    info = path.stat()
    require(stat.S_ISREG(info.st_mode), "expected a regular installation file")
    return info


def opened_stat(path, before, stream):
    opened = os.fstat(stream.fileno())
    require(source_identity(opened) == source_identity(before),
            f"installation file changed before opening: {path.name}")
    return opened


def assert_unchanged(path, before, stream=None, opened=None):
    require(unchanged(before, path.stat())
            and (stream is None or unchanged(opened, os.fstat(stream.fileno()))),
            f"installation file changed during sampling: {path.name}")


def read_exact(stream, count, deadline):
    require(time.monotonic() <= deadline, "native archive sample reached its time limit")
    data = stream.read(count)
    require(len(data) == count, "installation file was truncated during sampling")
    return data


def read_at(stream, offset, count, deadline):
    stream.seek(offset)
    return read_exact(stream, count, deadline)


def verify_sha256(stream, size, pin, label, deadline):
    stream.seek(0)
    digest = hashlib.sha256()
    for offset in range(0, size, MIB):
        digest.update(read_exact(stream, min(MIB, size - offset), deadline))
    require(not stream.read(1) and digest.hexdigest() == pin, f"{label} SHA-256 differs from its receipt")


def verify_build_scan(receipt, exe, stamp, deadline):
    size, mtime_ns = stamp.st_size, stamp.st_mtime_ns
    require(receipt.get("schema") == "mvm-installed-native-build-scan-1"
            and receipt.get("complete_scan") is True and receipt.get("source_unchanged_by_stat") is True
            and receipt.get("stop_reason") is None and valid_sha(receipt.get("source_sha256"))
            and positive_integer(receipt.get("source_bytes")) and receipt["source_bytes"] == size
            and positive_integer(receipt.get("scanned_bytes")) and receipt["scanned_bytes"] == size
            and type(receipt.get("source_mtime_ns")) is int and receipt["source_mtime_ns"] == mtime_ns,
            "installed executable size or identity differs from the complete build scan")
    require(time.monotonic() <= deadline, "native archive sample reached its time limit")
    fresh = scan(exe)
    require(time.monotonic() <= deadline, "native archive sample reached its time limit")
    require(all(fresh[key] == receipt[key] for key in ("source_bytes", "source_mtime_ns", "source_sha256")),
            "installed executable SHA-256 or identity differs from the build scan")
    require(fresh["matches"] == receipt.get("matches")
            and all(type(row["offset"]) is int and type(row["bytes"]) is int for row in receipt["matches"]),
            "installed executable build markers differ from the complete build scan")
    return fresh["matches"][0]["value"]


def read_toc_layout(stream, size, census_row, deadline):
    header = read_at(stream, 0, TOC_HEADER_BYTES, deadline)
    flags = struct.unpack_from("<I", header, 80)[0]
    require(header[:16] == TOC_MAGIC and header[16] == census_row["TocVersion"]
            and flags == census_row["TocFlags"], "IoStore TOC layout or flags differ from the source receipt")
    header_bytes, entries, blocks, entry_bytes, method_count, method_bytes, block_bytes, index_bytes, partitions = (
        struct.unpack_from("<9I", header, 20)
    )
    seeds, partition_bytes, overflow = struct.unpack_from("<IQI", header, 84)
    require(header_bytes == TOC_HEADER_BYTES and entry_bytes == BLOCK_ENTRY_BYTES
            and blocks > 0 and 0 < block_bytes <= MIB and method_count <= 16
            and (method_count == 0 or method_bytes > 0) and method_bytes <= 256
            and partitions == 1 and partition_bytes > 0, "unsupported signed v5 TOC layout or partition count")
    block_table = header_bytes + entries * 22 + (seeds + overflow) * 4
    signatures = block_table + blocks * entry_bytes + method_count * method_bytes
    require(signatures + 4 <= size, "signed TOC signature table exceeds file bounds")
    signature_bytes = struct.unpack("<I", read_at(stream, signatures, 4, deadline))[0]
    hashes = signatures + 4 + 2 * signature_bytes
    require(0 < signature_bytes <= 4096 and hashes + blocks * 20 + index_bytes <= size,
            "signed TOC block hash table exceeds file bounds")
    return blocks, block_table, hashes, method_count, block_bytes, partition_bytes


def sample_container(paks, row, deadline, remaining_budget):
    name = row["Name"]
    toc_path = product_path(paks, name)
    ucas_path = product_path(paks, Path(name).with_suffix(".ucas").name)
    toc_stamp = regular_file_stat(toc_path)
    ucas_stamp = regular_file_stat(ucas_path)
    toc_size = toc_stamp.st_size
    ucas_size, ucas_mtime = ucas_stamp.st_size, ucas_stamp.st_mtime_ns
    require(TOC_HEADER_BYTES <= toc_size <= MAX_TOC_BYTES and toc_size == row["TocBytes"],
            f"TOC length differs from the source receipt for {name}")
    require(ucas_size == row["UcasBytes"] and ucas_mtime == archive_time_ns(row.get("UcasLastWriteUtc")),
            f"UCAS length or timestamp differs from the source receipt for {name}")

    samples = []
    with toc_path.open("rb") as toc, ucas_path.open("rb") as ucas:
        toc_opened = opened_stat(toc_path, toc_stamp, toc)
        ucas_opened = opened_stat(ucas_path, ucas_stamp, ucas)
        verify_sha256(toc, toc_size, row["TocSha256"], name, deadline)
        blocks, table, hashes, methods, block_bytes, partition_bytes = read_toc_layout(toc, toc_size, row, deadline)
        for index in signed_sample_indices(blocks):
            raw = read_at(toc, table + index * BLOCK_ENTRY_BYTES, BLOCK_ENTRY_BYTES, deadline)
            offset = int.from_bytes(raw[:5], "little")
            compressed = int.from_bytes(raw[5:8], "little")
            decoded = int.from_bytes(raw[8:11], "little")
            method = raw[11]
            padded = (compressed + 15) & ~15
            require(0 < padded <= MIB and 0 < decoded <= block_bytes and method <= methods
                    and (method != 0 or compressed == decoded)
                    and offset + padded <= min(ucas_size, partition_bytes),
                    f"signed block {index} exceeds block or partition bounds for {name}")
            require(padded <= remaining_budget, "signed archive samples exceed their total byte limit")
            remaining_budget -= padded
            expected = read_at(toc, hashes + index * 20, 20, deadline)
            digest = hashlib.sha1(read_at(ucas, offset, padded, deadline)).digest()
            require(digest == expected, f"signed block hash differs for {name} ordinal {index}")
            samples.append({"index": index, "offset": offset, "bytes": padded, "sha1": digest.hex()})
        verify_sha256(toc, toc_size, row["TocSha256"], name, deadline)
        assert_unchanged(toc_path, toc_stamp, toc, toc_opened)
        assert_unchanged(ucas_path, ucas_stamp, ucas, ucas_opened)

    return ({"name": name, "toc_sha256": row["TocSha256"], "toc_bytes": toc_size,
             "ucas_bytes": ucas_size, "ucas_modified_ns": ucas_mtime, "signed_block_count": blocks,
             "sample_blocks": samples}, ((toc_path, toc_stamp), (ucas_path, ucas_stamp)), remaining_budget)


def generate(install_root, census, build_scan, provenance):
    """Verify deterministic signed blocks without decoding or copying game content."""
    deadline = time.monotonic() + DEADLINE_SECONDS
    census, census_source, _ = read_document(census, 32 * MIB)
    build_receipt, scan_source, _ = read_document(build_scan, MIB)
    provenance, provenance_source, _ = read_document(provenance, 8 * MIB)
    archives = census.get("Archives")
    require(census.get("Schema") == "mapkit-census/1"
            and type(census.get("ExitCode")) is int and census["ExitCode"] == 0 and not census.get("Errors")
            and isinstance(archives, dict) and archives.get("Fatal") is None and archives.get("Refused") is None,
            "expected a successful MapCensus archive receipt")
    require(provenance.get("Schema") == "agent-asset-export-provenance/1"
            and type(provenance.get("ExitCode")) is int and provenance["ExitCode"] == 0
            and provenance.get("FatalError") is None and provenance.get("ContainersUnchanged") is True,
            "expected a successful native export provenance with unchanged archives")
    rows = matching_archive_rows(archive_rows(archives.get("Containers")),
                                 archive_rows(provenance.get("Containers")))
    require_sampleable_archives(rows)
    signed = [row for _, row in rows.values()]
    require(all(type(row.get("TocBytes")) is int and TOC_HEADER_BYTES <= row["TocBytes"] <= MAX_TOC_BYTES
                for row in signed) and sum(row["TocBytes"] for row in signed) <= MAX_TOTAL_TOC_BYTES,
            "native TOC lengths exceed the read budget")

    root = Path(install_root).resolve(strict=True)
    require(root.is_dir(), "VALORANT installation root must be a directory")
    paks = product_path(root, "ShooterGame/Content/Paks")
    exe = product_path(root, "ShooterGame/Binaries/Win64/VALORANT-Win64-Shipping.exe")
    exe_stamp = regular_file_stat(exe)
    results = []
    source_stamps = []
    remaining = MAX_SAMPLE_BYTES
    with exe.open("rb") as stream:
        exe_opened = opened_stat(exe, exe_stamp, stream)
        build = verify_build_scan(build_receipt, exe, exe_stamp, deadline)
        for row in signed:
            result, stamps, remaining = sample_container(paks, row, deadline, remaining)
            results.append(result)
            source_stamps.extend(stamps)
        verify_sha256(stream, exe_stamp.st_size, build_receipt["source_sha256"], "installed executable", deadline)
        assert_unchanged(exe, exe_stamp, stream, exe_opened)
    for path, stamp in source_stamps:
        assert_unchanged(path, stamp)
    require(time.monotonic() <= deadline, "native archive sample reached its time limit")

    return {"schema": ARCHIVE_SAMPLE_SCHEMA, "build": build, "installed_executable_sha256": build_receipt["source_sha256"],
            "build_scan_sha256": scan_source["sha256"], "census_sha256": census_source["sha256"],
            "provenance_sha256": provenance_source["sha256"],
            "all_samples_matched": True, "containers": results,
            "unique_signed_blocks": sum(len(row["sample_blocks"]) for row in results),
            "sample_bytes": MAX_SAMPLE_BYTES - remaining}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--install-root", required=True, type=Path, help="VALORANT live installation directory")
    parser.add_argument("--census", required=True, type=Path, help="MapCensus receipt JSON")
    parser.add_argument("--build-scan", required=True, type=Path, help="installed executable build scan JSON")
    parser.add_argument("--provenance", required=True, type=Path, help="native metadata export provenance JSON")
    parser.add_argument("--output", required=True, type=Path, help="new signed archive sample receipt JSON file")
    args = parser.parse_args(argv)
    try:
        require(not args.output.resolve().is_relative_to(args.install_root.resolve()),
                "write the sample receipt outside the installation directory")
        assert_game_closed()
        receipt = generate(args.install_root, args.census, args.build_scan, args.provenance)
        assert_game_closed()
        publish(args.output, receipt)
    except (OSError, ValueError, RuntimeError, subprocess.SubprocessError) as error:
        parser.exit(1, f"native archive sample: {error}\n")


if __name__ == "__main__":
    main()
