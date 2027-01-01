"""Generate exact-build map routing evidence from local extraction receipts."""

import argparse
from datetime import datetime
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import struct
import tempfile


MIB = 1 << 20
MAX_WORLD_BYTES = 256 * MIB
SHA256 = re.compile(r"[0-9a-f]{64}")
MAP_PACKAGE = re.compile(r"/Game/Maps/([A-Za-z0-9_]{1,64})/\1")
RELEASE_BUILD = re.compile(r"\+\+Ares-Core\+release-[0-9]{1,3}\.[0-9]{1,3}")
SIGNED_CONTAINER = "pakchunk10-WindowsClient.utoc"
ARCHIVE_SAMPLE_SCHEMA = "mvm-native-archive-sample-1"
MAX_SAMPLED_CONTAINERS = 128
MAX_SAMPLE_BYTES = 128 * MIB


def require(condition, message):
    if not condition:
        raise ValueError(message)


def positive_integer(value):
    return type(value) is int and value > 0


def valid_sha(value):
    return isinstance(value, str) and SHA256.fullmatch(value) is not None


def archive_time_ns(value):
    match = re.fullmatch(r"(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2})(?:\.(\d{1,9}))?Z", value) if isinstance(value, str) else None
    require(match is not None, "archive write time must be an exact UTC timestamp")
    seconds = int(datetime.fromisoformat(match[1] + "+00:00").timestamp())
    return seconds * 1_000_000_000 + int((match[2] or "").ljust(9, "0"))


def signed_sample_indices(block_count):
    count = min(8, block_count)
    return [i * (block_count - 1) // (count - 1) for i in range(count)] if count > 1 else [0]


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, f"duplicate JSON property {key!r}")
        result[key] = value
    return result


def invalid_constant(value):
    raise ValueError(f"invalid JSON constant {value}")


def read_document(path, limit):
    path = Path(path).resolve(strict=True)
    info = path.stat()
    require(stat.S_ISREG(info.st_mode) and 2 <= info.st_size <= limit,
            f"invalid JSON file size or type for {path.name}")
    with path.open("rb") as stream:
        raw = stream.read(limit + 1)
    require(len(raw) == info.st_size, f"JSON file changed while reading {path.name}")
    value = json.loads(raw.decode("utf-8-sig"), object_pairs_hook=unique_object,
                       parse_constant=invalid_constant)
    require(isinstance(value, dict), f"expected a JSON object in {path.name}")
    return value, {"file": str(path), "sha256": hashlib.sha256(raw).hexdigest()}, len(raw)


def product_path(root, path, *, allow_absolute=False):
    require(isinstance(path, str) and 0 < len(path) <= 32768 and "\0" not in path,
            "invalid product path")
    # mapkit writes absolute paths in Windows' long form (\\?\). Compare both in the usual form.
    root, path = (Path(str(value).removeprefix("\\\\?\\")) for value in (root, path))
    require(allow_absolute or not path.is_absolute(), "metadata output path must be relative")
    resolved = (root / path).resolve(strict=True)
    require(resolved != root and resolved.is_relative_to(root),
            "product path escapes its receipt directory")
    return resolved


def archive_rows(rows):
    require(isinstance(rows, list) and 1 <= len(rows) <= 256,
            "archive container list is missing or oversized")
    by_name = {}
    for index, row in enumerate(rows):
        require(isinstance(row, dict), "invalid archive container entry")
        name = row.get("Name")
        require(isinstance(name, str) and re.fullmatch(r"[A-Za-z0-9_-]{1,100}\.utoc", name)
                and name.casefold() not in by_name, "invalid or duplicate archive container name")
        require(valid_sha(row.get("TocSha256")) and positive_integer(row.get("UcasBytes"))
                and row.get("UnchangedAfterRun", True) is True, "invalid archive container identity")
        by_name[name.casefold()] = (index, row)
    return by_name


def matching_archive_rows(census_archives, export_archives, *, match_layout=True):
    fields = ("TocSha256", "TocBytes", "UcasBytes", "UcasLastWriteUtc")
    if match_layout:
        fields += ("Name", "TocFlags", "TocVersion")
    for name in census_archives.keys() & export_archives.keys():
        census_row = census_archives[name][1]
        export_row = export_archives[name][1]
        require(all(census_row.get(key) == export_row.get(key) for key in fields),
                f"census and metadata archive identities differ for {name}")
    return census_archives | export_archives


def require_sampleable_archives(archives):
    require(1 <= len(archives) <= MAX_SAMPLED_CONTAINERS, "source archive count is outside the sample limit")
    require(all(type(row.get("TocFlags")) is int and row["TocFlags"] & 4 and not row["TocFlags"] & ~13
                and type(row.get("TocVersion")) is int and row["TocVersion"] == 5
                for _, row in archives.values()), "source archive sample needs signed, unencrypted IoStore version 5 containers")


def verify_world(world, root):
    require(isinstance(world, dict) and world.get("product") == "world",
            "scene manifest has no world product")
    size, pin = world.get("bytes"), world.get("sha256")
    require(type(size) is int and 12 <= size <= MAX_WORLD_BYTES and valid_sha(pin),
            "invalid world GLB size or SHA-256 in scene manifest")
    path = product_path(root, world.get("glb"), allow_absolute=True)
    info = path.stat()
    require(stat.S_ISREG(info.st_mode) and info.st_size == size,
            "world GLB size differs from scene manifest")
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        header = stream.read(12)
        require(len(header) == 12 and struct.unpack("<4sII", header) == (b"glTF", 2, size),
                "invalid world GLB header")
        digest.update(header)
        remaining = size - len(header)
        while remaining:
            chunk = stream.read(min(MIB, remaining))
            require(chunk, "world GLB was truncated while reading")
            digest.update(chunk)
            remaining -= len(chunk)
        require(not stream.read(1), "world GLB grew while reading")
    require(digest.hexdigest() == pin, "world GLB SHA-256 differs from scene manifest")
    return pin


def edge(source, pointer, value):
    return {"source": source, "json_pointer": pointer, "value": value}


def verify_archive_sample(receipt, source, census_archives, export_archives, census_source,
                          provenance_source, build_source):
    require(receipt.get("census_sha256") == census_source["sha256"]
            and receipt.get("provenance_sha256") == provenance_source["sha256"]
            and receipt.get("build_scan_sha256") == build_source["sha256"],
            "signed archive sample must pin the census, metadata provenance and build scan")
    archives = matching_archive_rows(census_archives, export_archives)
    require_sampleable_archives(archives)
    containers = receipt.get("containers")
    require(isinstance(containers, list) and len(containers) == len(archives),
            "signed archive sample must cover every census and metadata container")
    checks = [edge(source, "/census_sha256", census_source["sha256"]),
              edge(source, "/provenance_sha256", provenance_source["sha256"]),
              edge(source, "/build_scan_sha256", build_source["sha256"])]
    seen = set()
    total_blocks = total_bytes = 0
    for i, container in enumerate(containers):
        name = container.get("name") if isinstance(container, dict) else None
        require(isinstance(name, str) and name.casefold() in archives and name.casefold() not in seen,
                "unexpected or duplicate sampled archive")
        key = name.casefold()
        seen.add(key)
        _, archive = archives[key]
        require(name == archive["Name"] and container.get("toc_sha256") == archive["TocSha256"]
                and positive_integer(container.get("toc_bytes")) and container["toc_bytes"] == archive.get("TocBytes")
                and positive_integer(container.get("ucas_bytes")) and container["ucas_bytes"] == archive["UcasBytes"]
                and type(container.get("ucas_modified_ns")) is int
                and container["ucas_modified_ns"] == archive_time_ns(archive.get("UcasLastWriteUtc")),
                f"signed sample archive identity differs for {name}")
        blocks = container.get("signed_block_count")
        samples = container.get("sample_blocks")
        require(positive_integer(blocks) and blocks <= container["toc_bytes"] // 20
                and isinstance(samples, list) and len(samples) == min(8, blocks), "invalid signed block sample count")
        for sample, ordinal in zip(samples, signed_sample_indices(blocks)):
            require(isinstance(sample, dict) and type(sample.get("index")) is int and sample["index"] == ordinal
                    and type(sample.get("offset")) is int and sample["offset"] >= 0
                    and positive_integer(sample.get("bytes")) and sample["bytes"] <= MIB and sample["bytes"] % 16 == 0
                    and sample["offset"] + sample["bytes"] <= container["ucas_bytes"]
                    and isinstance(sample.get("sha1"), str) and re.fullmatch(r"[0-9a-f]{40}", sample["sha1"]),
                    f"invalid signed block sample for {name}")
            total_bytes += sample["bytes"]
        total_blocks += len(samples)
        checks.append(edge(source, f"/containers/{i}/toc_sha256", archive["TocSha256"]))
        if key in census_archives:
            checks.append(edge(census_source, f"/Archives/Containers/{census_archives[key][0]}/TocSha256", archive["TocSha256"]))
        if key in export_archives:
            checks.append(edge(provenance_source, f"/Containers/{export_archives[key][0]}/TocSha256", archive["TocSha256"]))
    require(total_blocks == receipt["unique_signed_blocks"] and total_bytes == receipt["sample_bytes"]
            and total_bytes <= MAX_SAMPLE_BYTES, "signed sample totals differ from the receipt or exceed the byte limit")
    return checks


def generate(provenance, census, scene_manifest, build_scan, archive_receipt):
    """Validate retained receipts and return one map compatibility evidence document."""
    census, census_source, _ = read_document(census, 32 * MIB)
    require(census.get("Schema") == "mapkit-census/1"
            and type(census.get("ExitCode")) is int and census["ExitCode"] == 0
            and not census.get("Errors"), "expected a successful MapCensus receipt")
    package = census.get("Map")
    match = MAP_PACKAGE.fullmatch(package) if isinstance(package, str) else None
    require(match is not None, "census map package must identify one native map codename")
    code = match[1]
    game_path = f"ShooterGame/Content/Maps/{code}"
    persistent = f"{game_path}/{code}.umap"
    levels = census.get("Levels")
    require(census.get("MapPackage") == persistent and isinstance(levels, list) and levels
            and isinstance(levels[0], dict) and levels[0].get("Package") == persistent,
            "census persistent world package differs from the native map package")
    classes = levels[0].get("ExportClasses")
    require(isinstance(classes, dict) and type(classes.get("World")) is int and classes["World"] == 1,
            "census persistent package must contain one World export")
    archives = census.get("Archives")
    require(isinstance(archives, dict) and archives.get("Refused") is None and archives.get("Fatal") is None,
            "census archive mount was refused or failed")
    census_archives = archive_rows(archives.get("Containers"))

    provenance, provenance_source, _ = read_document(provenance, 8 * MIB)
    require(provenance.get("Schema") == "agent-asset-export-provenance/1"
            and type(provenance.get("ExitCode")) is int and provenance["ExitCode"] == 0
            and provenance.get("FatalError") is None and provenance.get("ContainersUnchanged") is True,
            "expected a successful native export provenance with unchanged archives")
    export_archives = archive_rows(provenance.get("Containers"))

    primary_name = f"{code}_PrimaryAsset"
    primary_type = f"{primary_name}_C"
    default_name = f"Default__{primary_type}"
    primary_package = f"/Game/Maps/{code}/{primary_name}"
    items = provenance.get("Items")
    require(isinstance(items, list) and 1 <= len(items) <= 4096,
            "native export item list is missing or oversized")
    item_matches = [(index, item) for index, item in enumerate(items)
                    if isinstance(item, dict) and item.get("Kind") == "metadata"
                    and item.get("Path") == f"{game_path}/{primary_name}.uasset"]
    require(len(item_matches) == 1 and item_matches[0][1].get("Passed") is True,
            "native export provenance must identify one successful PrimaryAsset metadata item")

    outputs = provenance.get("Outputs")
    require(isinstance(outputs, list) and 1 <= len(outputs) <= 4096,
            "native export output list is missing or oversized")
    output_pattern = re.compile(re.escape(f"metadata/{game_path}/{primary_name}--")
                                + r"[0-9]{4}--" + re.escape(f"{default_name}.json"))
    output_matches = [(index, output) for index, output in enumerate(outputs)
                      if isinstance(output, dict) and isinstance(output.get("Path"), str)
                      and output_pattern.fullmatch(output["Path"])]
    require(len(output_matches) == 1, "native export must identify one default PrimaryAsset metadata output")
    output_index, metadata_output = output_matches[0]
    metadata_path = product_path(Path(provenance_source["file"]).parent, metadata_output["Path"])
    metadata, metadata_source, metadata_size = read_document(metadata_path, MIB)
    require(metadata_output.get("Sha256") == metadata_source["sha256"]
            and type(metadata_output.get("Bytes")) is int and metadata_output["Bytes"] == metadata_size,
            "native PrimaryAsset metadata SHA-256 or size differs from export provenance")
    properties = metadata.get("Properties")
    require(metadata.get("Package") == primary_package and metadata.get("Name") == default_name
            and metadata.get("Type") == primary_type and isinstance(properties, dict)
            and properties.get("MapURL") == package,
            "native PrimaryAsset package or MapURL differs from the census map")

    build_scan, build_source, _ = read_document(build_scan, MIB)
    require(build_scan.get("schema") == "mvm-installed-native-build-scan-1"
            and build_scan.get("complete_scan") is True and build_scan.get("source_unchanged_by_stat") is True
            and build_scan.get("stop_reason") is None and valid_sha(build_scan.get("source_sha256")),
            "expected a complete, unchanged installed executable build scan")
    matches = build_scan.get("matches")
    require(isinstance(matches, list) and 1 <= len(matches) <= 256
            and all(isinstance(row, dict) and isinstance(row.get("value"), str)
                    and RELEASE_BUILD.fullmatch(row["value"]) for row in matches),
            "build scan must contain a full release build marker")
    build = matches[0]["value"]
    require(all(row["value"] == build for row in matches), "build scan contains ambiguous release builds")

    receipt, archive_source, _ = read_document(archive_receipt, MIB)
    receipt_schema = receipt.get("schema")
    require(receipt_schema in (ARCHIVE_SAMPLE_SCHEMA, "private-lotus-repair-signed-sample-1")
            and receipt.get("all_samples_matched") is True
            and positive_integer(receipt.get("unique_signed_blocks")) and positive_integer(receipt.get("sample_bytes")),
            "expected a successful signed archive sample receipt")
    require(receipt.get("build") == build
            and receipt.get("installed_executable_sha256") == build_scan["source_sha256"],
            "signed archive receipt does not match the scanned executable build and SHA-256")
    if receipt_schema == ARCHIVE_SAMPLE_SCHEMA:
        archive_checks = verify_archive_sample(receipt, archive_source, census_archives, export_archives,
                                               census_source, provenance_source, build_source)
    else:
        require(census_archives.keys() <= export_archives.keys(),
                "legacy signed receipt requires metadata provenance for the census archives")
        matching_archive_rows(census_archives, export_archives, match_layout=False)
        anchor = SIGNED_CONTAINER.casefold()
        require(anchor in census_archives, "census is missing the signed archive container")
        census_index, archive = census_archives[anchor]
        provenance_index, _ = export_archives[anchor]
        require(receipt.get("chunk10_toc_sha256") == archive["TocSha256"]
                and type(receipt.get("chunk10_ucas_bytes")) is int and receipt["chunk10_ucas_bytes"] == archive["UcasBytes"],
                "signed archive receipt does not match the native archive snapshot")
        archive_checks = [
            edge(census_source, f"/Archives/Containers/{census_index}/TocSha256", archive["TocSha256"]),
            edge(provenance_source, f"/Containers/{provenance_index}/TocSha256", archive["TocSha256"]),
            edge(archive_source, "/chunk10_toc_sha256", archive["TocSha256"]),
            edge(archive_source, "/chunk10_ucas_bytes", archive["UcasBytes"]),
        ]

    scene, scene_source, _ = read_document(scene_manifest, MIB)
    require(scene.get("schema") == "mapkit-scene-manifest/1" and scene.get("map") == package
            and scene.get("code") == code and scene.get("census_sha256") == census_source["sha256"]
            and scene.get("failed_export_items") == {},
            "scene manifest must match the map, census SHA-256 and a successful export")
    products = scene.get("products")
    require(isinstance(products, dict), "scene manifest is missing products")
    world = products.get("world")
    scene_sha = verify_world(world, Path(scene_source["file"]).parent)

    return {
        "schema": "mvm-map-compatibility-evidence-1",
        "codename": code,
        "kind": "source_native_metadata",
        "native_package": package,
        "replay_builds": [build],
        "asset_source_build": build,
        "scene_sha256": scene_sha,
        "native_property_proof": (
            "The cooked PrimaryAsset MapURL matches the census persistent world. The scene manifest "
            "binds the verified world GLB to that census. Matching archive identities and the signed "
            "sample receipt tie the native source to the installed executable's exact release marker."
        ),
        "route_scope": "exact_native_package_and_build",
        "property_chain": [
            edge(metadata_source, "/Package", primary_package),
            edge(metadata_source, "/Properties/MapURL", package),
            edge(provenance_source, f"/Outputs/{output_index}/Sha256", metadata_source["sha256"]),
            edge(census_source, "/Levels/0/Package", persistent),
            edge(census_source, "/Levels/0/ExportClasses/World", 1),
            *archive_checks,
            edge(build_source, "/matches/0/value", build),
            edge(build_source, "/source_sha256", build_scan["source_sha256"]),
            edge(archive_source, "/installed_executable_sha256", build_scan["source_sha256"]),
            edge(archive_source, "/all_samples_matched", True),
            edge(scene_source, "/census_sha256", census_source["sha256"]),
            edge(scene_source, "/products/world/sha256", scene_sha),
            edge(scene_source, "/products/world/bytes", world["bytes"]),
        ],
    }


def publish(output, evidence):
    """Publish a complete document at a new path without replacing existing evidence."""
    output = Path(output)
    temp_path = None
    try:
        with tempfile.NamedTemporaryFile(mode="w", encoding="utf-8", newline="\n", dir=output.parent,
                                         prefix=".map-compatibility-", suffix=".tmp", delete=False) as stream:
            temp_path = Path(stream.name)
            json.dump(evidence, stream, indent=2, ensure_ascii=True)
            stream.write("\n")
            stream.flush()
            os.fsync(stream.fileno())
        os.link(temp_path, output)
    finally:
        if temp_path is not None:
            temp_path.unlink(missing_ok=True)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--provenance", required=True, type=Path, help="native metadata export provenance JSON")
    parser.add_argument("--census", required=True, type=Path, help="MapCensus receipt JSON")
    parser.add_argument("--scene-manifest", required=True, type=Path, help="MapKit scene manifest JSON")
    parser.add_argument("--build-scan", required=True, type=Path, help="installed executable build scan JSON")
    parser.add_argument("--archive-receipt", required=True, type=Path, help="signed archive sample receipt JSON")
    parser.add_argument("--output", required=True, type=Path, help="new compatibility evidence JSON file")
    args = parser.parse_args(argv)
    try:
        evidence = generate(args.provenance, args.census, args.scene_manifest, args.build_scan, args.archive_receipt)
        publish(args.output, evidence)
    except (OSError, ValueError, RecursionError) as error:
        parser.exit(1, f"map compatibility evidence: {error}\n")


if __name__ == "__main__":
    main()
