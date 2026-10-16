"""Original, dependency-free movement adapter. Does not parse or execute .vrf files.

Input: ValorantReplayParser CLI schema 8 movement.ndjson, audited at 68a248da.
Coordinates remain UE left-handed Z-up centimetres; view angles are not body pose.
"""
from bisect import bisect_left
from dataclasses import dataclass, replace
import hashlib
import json
import math
from pathlib import Path

SUPPORTED_BUILDS = frozenset(
    "++Ares-Core+release-" + build for build in (
        "11.06", "11.07", "11.08", "11.09", "11.10", "11.11",
        "12.00", "12.01", "12.02", "12.03", "12.04", "12.05", "12.06",
        "12.07", "12.08", "12.09", "12.10", "12.11", "13.00", "13.01",
        "13.02", "13.04", "13.05", "china-13.05", "13.06"))


@dataclass(frozen=True)
class Sample:
    time_ms: int
    packet_id: int
    update_index: int
    move_index: int
    server_tick: int
    position_cm: tuple
    view_yaw_deg: float
    view_pitch_deg: float
    velocity_cm_s: tuple | None
    movement_state: int
    move_type: int
    segment: int = 0
    active: bool = True
    actor_class_path: str | None = None
    boundary_before: str | None = None


@dataclass(frozen=True)
class Pose:
    position_cm: tuple
    view_yaw_deg: float
    view_pitch_deg: float
    evidence: str
    actor_class_path: str | None = None


class LoadedTracks(dict):
    """Tracks with retained diagnostic scope; warning admission is never implicit."""
    def __init__(self, tracks, manifest, unsupported_fields=()):
        super().__init__(tracks)
        self.diagnostics = tuple(manifest.get('diagnostics', ()))
        self.unsupported_fields = tuple(unsupported_fields)
        self.source_sha256 = manifest['source_sha256']


def _integer(value, label, minimum=0, maximum=0xffffffff):
    if type(value) is not int or not minimum <= value <= maximum:
        raise ValueError(f"{label}: expected integer in [{minimum}, {maximum}]")
    return value


def _number(value, label):
    if type(value) not in (int, float) or not math.isfinite(value):
        raise ValueError(f"{label}: expected finite number")
    return float(value)


def _vector(value, label):
    if not isinstance(value, dict):
        raise ValueError(f"{label}: expected x/y/z object")
    return tuple(_number(value.get(axis), label + "." + axis) for axis in "xyz")


def normalize(rows, events=(), max_step_cm=1000, max_gap_ms=250):
    """Return GUID -> immutable chronological samples; no player identity inference.

    Co-timed samples choose the last (packet, update, move) on the wire, rather
    than relying on input iteration order. Conflicting equal wire keys are refused.
    Original NDJSON remains authoritative for all raw/unmodelled fields.
    """
    max_step_cm = _number(max_step_cm, 'max_step_cm')
    if max_step_cm <= 0:
        raise ValueError('max_step_cm must be positive')
    max_gap_ms = _number(max_gap_ms, 'max_gap_ms')
    if max_gap_ms <= 0:
        raise ValueError('max_gap_ms must be positive')
    lifecycle = {}
    rounds = []
    for event in events:
        if not isinstance(event, dict):
            raise ValueError('expected event object')
        kind = event.get('type')
        if kind in ('actor_spawned', 'actor_closed'):
            guid = _integer(event.get('actor_net_guid'), 'lifecycle target', minimum=1)
            life = dict(time_ms=_integer(event.get('time_ms'), 'event time'),
                        packet_id=_integer(event.get('packet_id'), 'event packet'),
                        kind='spawn' if kind == 'actor_spawned' else 'close:' + str(event.get('reason')),
                        class_path=event.get('replication_class_path'))
            lifecycle.setdefault(guid, []).append(life)
        elif (kind == 'rpc_received' and event.get('was_decoded') is True
              and event.get('class_path') == '/Game/GameModes/Bomb/BombGameState.BombGameState_C'
              and event.get('function_name') in ('ClientResetRound', 'ClientRoundStart')):
            rounds.append(dict(time_ms=_integer(event.get('time_ms'), 'round time'),
                               packet_id=_integer(event.get('packet_id'), 'round packet'),
                               kind='round:' + event['function_name']))
    grouped = {}
    for row in rows:
        if not isinstance(row, dict) or row.get("type") != "remote_character_movement":
            raise ValueError("expected remote_character_movement row")
        if row.get("error_sentinel") is not False:
            raise ValueError("missing or invalid error_sentinel")
        guid = _integer(row.get("shooter_character_net_guid"), "target GUID", minimum=1)
        sample = Sample(
            _integer(row.get("time_ms"), "time_ms", maximum=0x7fffffffffffffff),
            _integer(row.get("packet_id"), "packet_id"),
            _integer(row.get("update_index"), "update_index"),
            _integer(row.get("move_index"), "move_index"),
            _integer(row.get("timestamp"), "timestamp"),
            _vector(row.get("position"), "position"),
            _number(row.get("yaw"), "yaw") % 360,
            _number(row.get("pitch"), "pitch") % 360,
            None if row.get("velocity") is None else _vector(row["velocity"], "velocity"),
            _integer(row.get("movement_state"), "movement_state", maximum=255),
            _integer(row.get("move_type"), "move_type", maximum=1))
        key = (sample.time_ms, sample.packet_id, sample.update_index, sample.move_index)
        slots = grouped.setdefault(guid, {})
        if key in slots and slots[key] != sample:
            raise ValueError("conflicting movement values at identical wire key")
        slots[key] = sample
    result = {}
    for guid in sorted(grouped):
        by_time = {}
        for key in sorted(grouped[guid]):
            by_time[key[0]] = grouped[guid][key]
        life = sorted(lifecycle.get(guid, ()), key=lambda e: (e['time_ms'], e['packet_id'], e['kind']))
        boundaries = sorted(rounds + life, key=lambda e: (e['time_ms'], e['packet_id'], e['kind']))
        segment = cursor = life_cursor = 0
        active = not any(e['kind'] == 'spawn' for e in life)
        actor_class = None
        annotated = []
        for sample in by_time.values():
            reason = None
            while (cursor < len(boundaries)
                   and (boundaries[cursor]['time_ms'], boundaries[cursor]['packet_id'])
                   <= (sample.time_ms, sample.packet_id)):
                reason = boundaries[cursor]['kind']
                segment += 1
                cursor += 1
            # Destruction is inclusive at the millisecond boundary: no post-close pose.
            # Dormancy closes replication, not the actor's physical lifetime.
            while life_cursor < len(life) and life[life_cursor]['time_ms'] <= sample.time_ms:
                event = life[life_cursor]
                if event['kind'] == 'spawn':
                    active, actor_class = True, event['class_path']
                elif event['kind'] == 'close:destroyed':
                    active = False
                life_cursor += 1
            if annotated:
                previous = annotated[-1]
                if sample.server_tick <= previous.server_tick:
                    reason = 'tick-reset'; segment += 1
                elif math.dist(previous.position_cm, sample.position_cm) > max_step_cm:
                    reason = 'displacement'; segment += 1
                elif sample.time_ms - previous.time_ms > max_gap_ms:
                    reason = 'missing-interval'; segment += 1
            annotated.append(replace(sample, segment=segment, active=active,
                                     actor_class_path=actor_class, boundary_before=reason))
        result[guid] = tuple(annotated)
    return result


def seek(track, time_ms, max_gap_ms=250):
    """Stateless O(log n) lookup. Unknown outside coverage, long gaps or tick reset.

    Interpolation is a display estimate, not an observed pose. A gap threshold is
    policy (250 ms initially), not a claim about the replay's sampling frequency.
    Samples carry captured lifecycle/round boundaries and conservative displacement
    cuts. Displacement cuts are not a claim that a specific teleport was decoded.
    """
    time_ms = _number(time_ms, "seek time")
    max_gap_ms = _number(max_gap_ms, "max_gap_ms")
    if max_gap_ms <= 0:
        raise ValueError("max_gap_ms must be positive")
    i = bisect_left(track, time_ms, key=lambda sample: sample.time_ms)
    if i < len(track) and track[i].time_ms == time_ms:
        s = track[i]
        if not s.active:
            return None
        return Pose(s.position_cm, s.view_yaw_deg, s.view_pitch_deg, "observed", s.actor_class_path)
    if i == 0 or i == len(track):
        return None
    left, right = track[i - 1], track[i]
    gap = right.time_ms - left.time_ms
    if (gap > max_gap_ms or right.server_tick <= left.server_tick
            or left.segment != right.segment or not left.active or not right.active):
        return None
    alpha = (time_ms - left.time_ms) / gap
    def angle(a, b):
        return (a + (((b - a + 180) % 360) - 180) * alpha) % 360
    return Pose(tuple(a + (b - a) * alpha for a, b in zip(left.position_cm, right.position_cm)),
                angle(left.view_yaw_deg, right.view_yaw_deg),
                angle(left.view_pitch_deg, right.view_pitch_deg), "interpolated", left.actor_class_path)


def movement_warning_scope(manifest):
    """Admit only the exact observed old-build RoundResults raw fallbacks.

    This limits the semantic warning's scope, not a completeness guarantee for motion.
    Unknown diagnostics, suppressed entries and transport errors remain fatal.
    """
    branch = manifest.get('replay_build')
    if branch not in ('++Ares-Core+release-12.10', '++Ares-Core+release-12.11'):
        raise ValueError('warning branch not audited')
    diagnostics = manifest.get('diagnostics', [])
    if (not diagnostics or manifest.get('total_diagnostic_count') != len(diagnostics)
            or manifest.get('suppressed_diagnostic_count') != 0):
        raise ValueError('missing or suppressed warning evidence')
    release = branch.rsplit('-', 1)[1]
    message = (f"Field 'RoundResults' fell back to raw payload for VALORANT release {release} "
               "using RoundResults layout '13.01': Unknown FAresRoundResult field handle 97.")
    for diagnostic in diagnostics:
        if (diagnostic.get('code') != 'raw_payload_fallback'
                or diagnostic.get('field_name') != 'RoundResults'
                or diagnostic.get('export_group_path') != '/Game/GameModes/Bomb/BombGameState.BombGameState_C'
                or diagnostic.get('message') != message):
            raise ValueError('diagnostic affects unaudited field or layout')
    return ('RoundResults',)


def load_export(directory, replay_path, allow_round_summary_warnings=False):
    """Read an already produced export; never invoke an external parser or game.

    Fail closed on schema drift, warnings, incomplete exports, or source mismatch.
    An exporter manifest is evidence of export completion, not semantic fidelity.
    GUIDs are scoped to this replay; retain manifest source_sha256 with the result.
    """
    directory = Path(directory)
    manifest = json.loads((directory / "manifest.json").read_text(encoding="utf-8"))
    if (manifest.get("schema_version") != 8 or manifest.get("replay_version") != "5.3.2"
            or manifest.get("replay_build") not in SUPPORTED_BUILDS
            or manifest.get("parse_status") not in ("completed", "completed_with_warnings")):
        raise ValueError("unsupported or incomplete parser export")
    unsupported = ()
    if manifest.get('parse_status') == 'completed_with_warnings':
        if not allow_round_summary_warnings:
            raise ValueError('warning export refused by strict policy')
        unsupported = movement_warning_scope(manifest)
    for key in ("total_diagnostic_count", "suppressed_diagnostic_count"):
        expected = len(manifest['diagnostics']) if unsupported and key == 'total_diagnostic_count' else 0
        if type(manifest.get(key)) is not int or manifest[key] != expected:
            raise ValueError(f"export has unknown or nonzero {key}")
    stats = manifest.get("stats", {})
    for key in ("malformed_packet_count", "partial_error_count"):
        if type(stats.get(key)) is not int or stats[key] != 0:
            raise ValueError(f"export has unknown or nonzero {key}")
    digest = hashlib.sha256()
    with Path(replay_path).open("rb") as replay:
        for block in iter(lambda: replay.read(1024 * 1024), b""):
            digest.update(block)
    if manifest.get("source_sha256") != digest.hexdigest():
        raise ValueError("supplied replay does not match export source hash")
    event_path = directory / 'events.ndjson'
    with event_path.open(encoding='utf-8') as event_data:
        events = [json.loads(line) for line in event_data if line.strip()]
    with (directory / "movement.ndjson").open(encoding="utf-8") as data:
        tracks = normalize((json.loads(line) for line in data if line.strip()), events=events)
    if not tracks:
        raise ValueError("no movement tracks observed")
    return LoadedTracks(tracks, manifest, unsupported)
