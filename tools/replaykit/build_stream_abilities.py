"""Preserve typed flash/wall decoder observations without inventing native VFX.

This is an evidence product, NOT an mvm-ability-data-1 desktop layer. In
particular, decoded cast/explosion events are not mesh activation windows,
actor-destroyed fallback is not an observed flash detonation, and blindness
configuration correlation is not exact projectile ownership. No supplemental
abilities entry is produced. Distinct decoder flash variants stay distinct.
"""
import sys
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parent))

import argparse
from collections import Counter
import gzip
import hashlib
import json
import math
import re

from build_stream_match import Budget, MAX_LINE, need, sha, source_stream


SCHEMA = "mvm-typed-ability-observations-1"
MANIFEST_SCHEMA = "mvm-source-typed-abilities-manifest-1"
MAX_ROWS = 20_000
MAX_OUTPUT = 8 << 20
STREAM_LIMIT = 8 << 30
PREFIXES = (b"valorant_flash_", b"valorant_wall_", b"valorant_nearsight_")
PREFIXES_RE = re.compile(b"|".join(re.escape(p) for p in PREFIXES))
IDENTITY = {"type", "time_ms", "packet_id"}
CASTER = {"caster_character_net_guid", "caster_player_state_net_guid"}
FLASH = {"flash_actor_net_guid", "flash_kind"}
WALL = {"wall_actor_net_guid", "wall_kind"}
TRANSFORM = {"location", "rotation"}
ANCHORS = {"wall_start", "wall_end", "impact_normal"}
FIELDS = {
    "valorant_flash_cast": FLASH | CASTER | TRANSFORM | {"velocity"},
    "valorant_flash_path_updated": FLASH | TRANSFORM | {
        "sample_index", "source", "linear_velocity", "angular_velocity", "server_frame"},
    "valorant_flash_exploded": FLASH | {"location", "evidence", "max_flash_duration_seconds"},
    "valorant_flash_player_hit": FLASH | {
        "target_character_net_guid", "target_player_state_net_guid", "initial_duration_seconds",
        "blind_id", "effect_id", "blind_config_net_guid", "causing_actor_net_guid",
        "start_net_movement_time", "correlation", "duration_source"},
    "valorant_wall_placed": WALL | CASTER | TRANSFORM | ANCHORS | {"impact_point", "evidence"},
    "valorant_wall_segment_spawned": TRANSFORM | {
        "wall_actor_net_guid", "segment_actor_net_guid", "segment_index"},
    "valorant_wall_activated": WALL | TRANSFORM | ANCHORS | {
        "active_wall_actor_net_guid", "trigger_character_net_guid", "trigger_player_state_net_guid", "evidence"},
    "valorant_wall_segment_destroyed": {
        "wall_actor_net_guid", "segment_actor_net_guid", "segment_index", "location",
        "lifetime_seconds", "evidence"},
    "valorant_wall_destroyed": WALL | {
        "active_wall_actor_net_guid", "location", "lifetime_seconds", "active_duration_seconds", "evidence"},
}
VECTORS = {"location", "velocity", "linear_velocity", "angular_velocity", "wall_start", "wall_end",
           "impact_point", "impact_normal"}
STRINGS = {"flash_kind", "wall_kind", "source", "evidence", "correlation", "duration_source"}
OPTIONAL_IDS = {"blind_id", "effect_id", "server_frame", "sample_index", "segment_index"}
SUBJECTS = {"caster_subject", "target_subject", "trigger_subject"}
UNSUPPORTED_FAMILIES = [
    {"family": "flashes", "reason": "No native class/archetype binding, activation/deactivation windows, or validated POV blindness presentation. Path observations remain samples, not a reconstructed flight."},
    {"family": "walls", "reason": "Placement, collision state and actor destruction do not prove native mesh/particle activation, fortification, break animation or visual lifetime."},
    {"family": "nearsights", "reason": "Typed nearsight events are counted only; no native presentation or target-effect reduction is implemented here."},
    {"family": "smokes", "reason": "No audited smoke lifecycle, geometry and native component activation reduction."},
    {"family": "damage_zones_and_explosions", "reason": "No audited area shape, damage lifetime and native presentation reduction."},
    {"family": "deployables_traps_and_ability_pawns", "reason": "No generic native binding, activation, owner and movement reduction."},
    {"family": "ability_equipment", "reason": "No verified ability-equipment ownership intervals or resource reduction."},
    {"family": "iso_objects_and_realms", "reason": "No generic arena/orb/shield/cover lifecycle and player realm interval reduction."},
    {"family": "other_agent_abilities", "reason": "All other agent ability families remain outside this typed flash/wall evidence subset."},
]
LIMITATIONS = [
    "Evidence only: no generic desktop ability layer or rendered ability coverage is generated.",
    "Original decoder event times and source order are preserved; timestamps can be retrospective and are not activation windows.",
    "Null and absent values remain unknown. No owner is inferred, roster-remapped, or filled from agent identity.",
    "Explosion evidence and hit correlation labels retain decoder semantics, including fallbacks and ambiguity.",
    "Native class/archetype identity, equipment/realm intervals and component activation are not present in this typed subset.",
    "Source subject strings are intentionally omitted; numeric recorded actor references remain unchanged.",
]


def pin(value):
    return isinstance(value, str) and re.fullmatch(r"[a-f0-9]{64}", value) is not None


def integer(value, high, low=0):
    return type(value) is int and low <= value < high


def finite(value):
    return type(value) in (int, float) and abs(value) <= sys.float_info.max and math.isfinite(value)


def encode(value):
    return (json.dumps(value, ensure_ascii=True, separators=(",", ":"), allow_nan=False) + "\n").encode("ascii")


def field_valid(key, value):
    if value is None:
        return True
    if key in STRINGS:
        return isinstance(value, str) and 0 < len(value) <= 128
    if key in VECTORS or key == "rotation":
        axes = ("pitch", "yaw", "roll") if key == "rotation" else ("x", "y", "z")
        return isinstance(value, dict) and set(value) == set(axes) and all(finite(value[a]) for a in axes)
    if key.endswith("_net_guid"):
        return integer(value, 2**32)
    if key in OPTIONAL_IDS:
        return integer(value, 2**64 if key == "effect_id" else 2**32)
    return finite(value)


def reduce_typed_abilities(rows, match, match_sha256):
    """Retain exact supported fields. Never pair rows into presumed lifetimes."""
    duration = match.get("duration_ms")
    need(match.get("schema") == "mvm-match-data-1" and pin(match.get("source_replay_sha256")) and
         pin(match_sha256) and integer(duration, 2**31, 1), "invalid canonical match identity")
    observations, event_types, flash_kinds, wall_kinds = [], Counter(), Counter(), Counter()
    evidence, correlations, missing, unsupported, discarded = (Counter() for _ in range(5))
    selected_bytes, previous_line = 0, 0
    for row in rows:
        need(isinstance(row, dict), "typed ability row must be an object")
        kind = row.get("type")
        if kind not in FIELDS:
            if isinstance(kind, str) and kind.startswith(("valorant_flash_", "valorant_wall_", "valorant_nearsight_")):
                need(len(kind) <= 128, "typed event type limit")
                unsupported[kind] += 1
            continue
        time_ms, packet = row.get("time_ms"), row.get("packet_id")
        source = row.get("_source")
        need(integer(time_ms, duration + 1) and integer(packet, 2**31), "typed ability time/packet bounds")
        need(isinstance(source, dict) and integer(source.get("line"), 2**63, previous_line + 1) and
             pin(source.get("sha256")), "typed ability source line/hash missing or out of order")
        previous_line = source["line"]
        fields = FIELDS[kind]
        for key in fields:
            need(field_valid(key, row.get(key)), "invalid typed ability field: " + key)
            if row.get(key) is None:
                missing[kind + ":" + key] += 1
        # Keep absence distinct from explicit null, and never retain subject strings.
        clean = {key: row[key] for key in sorted(IDENTITY | fields) if key in row}
        clean["_source"] = {"line": source["line"], "sha256": source["sha256"]}
        observations.append(clean)
        selected_bytes += len(encode(clean))
        need(len(observations) <= MAX_ROWS and selected_bytes <= MAX_OUTPUT // 2, "typed ability observation budget exceeded")
        event_types[kind] += 1
        if row.get("flash_kind") is not None:
            flash_kinds[row["flash_kind"]] += 1
        if row.get("wall_kind") is not None:
            wall_kinds[row["wall_kind"]] += 1
        if row.get("evidence") is not None:
            evidence[kind + ":" + row["evidence"]] += 1
        if row.get("correlation") is not None:
            correlations[row["correlation"]] += 1
        for key in row.keys() - IDENTITY - fields - SUBJECTS - {"_source", "time_seconds"}:
            need(isinstance(key, str) and len(key) <= 128, "typed event field-name limit")
            discarded[kind + ":" + key] += 1
    counts = {"observations": len(observations), "event_types": dict(sorted(event_types.items())),
              "flash_kind_observations": dict(sorted(flash_kinds.items())),
              "wall_kind_observations": dict(sorted(wall_kinds.items())),
              "decoder_evidence": dict(sorted(evidence.items())),
              "hit_correlations": dict(sorted(correlations.items())),
              "missing_or_null_fields": dict(sorted(missing.items())),
              "unsupported_typed_event_types": dict(sorted(unsupported.items())),
              "unretained_fields": dict(sorted(discarded.items()))}
    status = "evidence_only" if observations else "unavailable"
    data = {"schema": SCHEMA, "source_replay_sha256": match["source_replay_sha256"],
            "match_data_sha256": match_sha256, "replay_build": match.get("replay_build"),
            "duration_ms": duration, "status": status, "rendering_supported": False,
            "observations": observations, "counts": counts,
            "unsupported_families": UNSUPPORTED_FAMILIES, "limitations": LIMITATIONS}
    report = {"status": status, "rendering_supported": False, "counts": counts,
              "unsupported_families": UNSUPPORTED_FAMILIES, "limitations": LIMITATIONS}
    return data, report


def selected_rows(path, expected_events, statistics):
    """One bounded streaming pass; source line hashes cover original bytes."""
    opener = gzip.open if path.suffix == ".gz" else open
    budget, digest = Budget(), hashlib.sha256()
    total, count = 0, 0
    prefix_search = PREFIXES_RE.search
    with opener(path, "rb") as stream:
        for count, line in enumerate(iter(lambda: stream.readline(MAX_LINE + 1), b""), 1):
            total += len(line)
            need(len(line) <= MAX_LINE and total <= STREAM_LIMIT, "typed ability stream byte limit")
            need(count <= expected_events, "export event count differs from manifest")
            digest.update(line)
            if count % 4096 == 0:
                budget.check()
            if prefix_search(line) is not None:
                row = json.loads(line)
                need(isinstance(row, dict), "typed source row must be an object")
                row["_source"] = {"line": count, "sha256": hashlib.sha256(line).hexdigest()}
                yield row
    need(count == expected_events, "export event count differs from manifest")
    budget.check()
    statistics.update(events=count, uncompressed_bytes=total, uncompressed_sha256=digest.hexdigest(),
                      file_sha256=sha(path), completed=True, peak_working_set_bytes=budget.peak)


def bounded_load(path, limit):
    with path.open("rb") as stream:
        content = stream.read(limit + 1)
    need(1 <= len(content) <= limit, "typed ability input metadata size limit")
    return json.loads(content), hashlib.sha256(content).hexdigest()


def validate_evidence(path, match, match_sha256):
    """Validate a cached diagnostic without upgrading it to render support.

    The caller must also verify the receipt's source/producer and output hashes.
    This check re-derives every reconstructable count from the saved rows, and
    rejects added fields, fabricated timeline fields and changed limitations.
    """
    data, _ = bounded_load(Path(path), MAX_OUTPUT - 1)
    need(isinstance(data, dict) and isinstance(data.get("observations"), list) and
         len(data["observations"]) <= MAX_ROWS, "invalid typed ability evidence shape")
    counts = data.get("counts")
    need(isinstance(counts, dict), "invalid typed ability counts")
    # These counters refer to deliberately omitted source content. Validate the
    # bounded counter schema; they cannot be re-derived from retained rows.
    external_counts = {}
    for name in ("unsupported_typed_event_types", "unretained_fields"):
        values = counts.get(name)
        need(isinstance(values, dict) and len(values) <= 1024, "invalid typed ability omitted counter")
        for key, value in values.items():
            need(isinstance(key, str) and integer(value, 2**63, 1), "invalid typed ability omitted count")
            if name == "unsupported_typed_event_types":
                need(len(key) <= 128 and key not in FIELDS and
                     key.startswith(("valorant_flash_", "valorant_wall_", "valorant_nearsight_")),
                     "invalid unsupported typed ability kind")
            else:
                event_type, colon, field = key.partition(":")
                need(colon and event_type in FIELDS and 0 < len(field) <= 128 and
                     field not in FIELDS[event_type] | IDENTITY | SUBJECTS | {"_source", "time_seconds"},
                     "invalid unretained typed ability field")
        external_counts[name] = values
    regenerated, _ = reduce_typed_abilities(data["observations"], match, match_sha256)
    regenerated["counts"].update(external_counts)
    # JSON booleans compare equal to integers in Python. Canonical bytes make
    # malformed count types (and changed evidence) fail rather than pass ==.
    canonical = lambda d: json.dumps(d, sort_keys=True, ensure_ascii=True, allow_nan=False, separators=(",", ":"))
    need(canonical(data) == canonical(regenerated), "typed ability evidence identity, fields or counts changed")
    return {"status": data["status"], "rendering_supported": False, "counts": counts}


def build(export, match_path, out):
    export, match_path, out = Path(export), Path(match_path), Path(out)
    need(not out.exists(), "typed abilities output directory must be new")
    manifest, manifest_sha = bounded_load(export / "manifest.json", 4 << 20)
    match, match_sha = bounded_load(match_path, 8 << 20)
    need(manifest.get("schema_version") in (8, 9) and manifest.get("parse_status") == "completed" and
         manifest.get("total_diagnostic_count") == 0, "completed diagnostic-free schema 8 or 9 export required")
    need(pin(manifest.get("source_sha256")) and match.get("source_replay_sha256") == manifest["source_sha256"] and
         match.get("replay_build") == manifest.get("replay_build") and
         match.get("duration_ms") == manifest.get("duration_ms"), "typed ability match/export identity mismatch")
    event_count = manifest.get("counts", {}).get("events")
    need(integer(event_count, 2**63, 1), "invalid export event count")
    events, statistics = source_stream(export, "events.ndjson"), {"completed": False}
    data, report = reduce_typed_abilities(selected_rows(events, event_count, statistics), match, match_sha)
    encoded = encode(data)
    need(len(encoded) < MAX_OUTPUT, "typed ability evidence byte limit")
    output = {"file": "typed-ability-observations.json", "sha256": hashlib.sha256(encoded).hexdigest(), "bytes": len(encoded)}
    report.update(schema=MANIFEST_SCHEMA, source_replay_sha256=match["source_replay_sha256"],
                  replay_build=match.get("replay_build"), duration_ms=match["duration_ms"],
                  parser_schema_version=manifest["schema_version"], producer_sha256=sha(Path(__file__)),
                  inputs={"match_sha256": match_sha, "export_manifest_sha256": manifest_sha, "events": statistics},
                  output=output)
    out.mkdir(parents=True)
    (out / output["file"]).write_bytes(encoded)
    (out / "manifest.json").write_text(json.dumps(report, indent=2, allow_nan=False) + "\n", encoding="ascii")
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--export", type=Path, required=True)
    parser.add_argument("--match", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    print(json.dumps(build(args.export, args.match, args.out)))
