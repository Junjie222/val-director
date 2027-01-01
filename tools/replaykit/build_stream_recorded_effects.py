"""Reduce observed owner FXC RPCs from a completed replay export.

The desktop v1 layer contains only exact recorded package identities and
unambiguous play/stop pairs. Missing or conflicting evidence is counted in the
independent receipt. No native asset lookup or leaf-name matching is used.
"""
# Embedded Python does not add a script directory to its isolated search path.
import sys as _sys
from pathlib import Path as _Path
_sys.path.insert(0, str(_Path(__file__).resolve().parent))


import argparse
from collections import Counter
from dataclasses import dataclass
import gzip
import hashlib
import json
import math
from pathlib import Path
import re
import sys

from build_stream_match import Budget, MAX_LINE, load, need, sha, source_stream


MANAGER = "/Script/ShooterGame.EffectManagerComponent"
PLAY = "MulticastPlayContinuousEffect"
ONESHOT = "MulticastPlayOneShotEffect"
STOP = "MulticastStopContinuousEffect"
RPCS = {PLAY, ONESHOT, STOP}
LIFETIME = {"actor_spawned", "actor_closed"}
ATTACHMENT_FIELDS = {"AttachParent", "AttachComponent", "LocationOffset", "RotationOffset", "RelativeScale3D", "Owner", "Instigator"}
RESOURCE = "/Script/ShooterGame.BlueprintResourceVisualizationComponent"
NEEDLES = tuple(name.encode("ascii") for name in RPCS | LIFETIME | ATTACHMENT_FIELDS | {RESOURCE})
NEEDLES_RE = re.compile(b"|".join(re.escape(n) for n in NEEDLES))
PACKAGE = re.compile(r"/Game/(?:[A-Za-z0-9_-]+/)*[A-Za-z0-9_-]+")
LAYER_LIMIT = 16 << 20
STREAM_LIMIT = 8 << 30
MAX_OWNER_ROWS = 400_000
MAX_CONTEXT_ACTORS = 4096
MAX_CONTEXT_OBSERVATIONS = 16384
CONTEXT_SCHEMA = "mvm-recorded-effect-context-attachment-1"
EFFECTS_V1 = "mvm-recorded-ability-effects-1"
EFFECTS_V2 = "mvm-recorded-ability-effects-2"


def uint(value, bits, minimum=0):
    return value if type(value) is int and minimum <= value < 2**bits else None


def guid(value):
    return uint(value.get("net_guid") if isinstance(value, dict) else value, 32, 1)


def package_path(value):
    return isinstance(value, str) and len(value) <= 512 and PACKAGE.fullmatch(value) is not None


def object_package(value, explicit):
    if package_path(value):
        return value
    if not isinstance(value, str) or len(value) > 1024:
        return None
    package, dot, object_name = value.partition(".")
    leaf = package.rsplit("/", 1)[-1]
    if not dot or not package_path(package):
        return None
    if object_name in (leaf, leaf + "_C"):
        return package
    # A generated class can preserve different casing from its asset package.
    # Only the separately decoded exact package can corroborate that spelling.
    if explicit == package and object_name.endswith("_C") and object_name[:-2].casefold() == leaf.casefold():
        return package
    return None


def recorded_package(payload):
    explicit = payload.get("EffectContainerPackagePath")
    reference = payload.get("EffectContainer")
    object_path = reference.get("path") if isinstance(reference, dict) else None
    if explicit is not None and not package_path(explicit):
        return None, "invalid_package"
    package = object_package(object_path, explicit)
    if object_path not in (None, "") and (package is None or guid(reference) is None):
        return None, "invalid_package"
    if explicit is not None and package is not None and explicit != package:
        return None, "conflicting_package"
    if explicit is None and package is None:
        return None, "unresolved_package"
    return explicit or package, None


def exact_number(value):
    return value if type(value) in (int, float) and abs(value) <= sys.float_info.max and math.isfinite(value) else None


def vector(value):
    if not isinstance(value, dict):
        return None
    values = [exact_number(value.get(axis)) for axis in "XYZ"]
    lower = [exact_number(value.get(axis)) for axis in "xyz"]
    if all(v is not None for v in values):
        return values if not any(axis in value for axis in "xyz") or lower == values else None
    return lower if not any(axis in value for axis in "XYZ") and all(v is not None for v in lower) else None


def named(payload, collection, tag, convert, counts):
    rows = payload.get(collection)
    if not isinstance(rows, list):
        return None
    values = [row.get("Value") for row in rows if isinstance(row, dict) and
              isinstance(row.get("Name"), dict) and row["Name"].get("TagName") == tag]
    if len(values) > 1:
        counts["ambiguous_parameters"] += 1
        return None
    value = convert(values[0]) if values else None
    if values and value is None:
        counts["invalid_parameters"] += 1
    return value


def continuous_key(row, payload, effect_id):
    component = guid(row.get("object_net_guid"))
    source = payload.get("SourceId")
    local = payload.get("IsLocalEffect")
    transient = payload.get("IsTransient")
    if (component is None or effect_id is None or (source is not None and not isinstance(source, str)) or
            (local is not None and type(local) is not bool) or (transient is not None and type(transient) is not bool)):
        return None
    return component, effect_id, source, local, transient


@dataclass(frozen=True)
class Owner:
    stable_guid: int
    player: int
    start_ms: int
    end_ms: int

    def contains(self, time_ms):
        return self.start_ms <= time_ms <= self.end_ms


def roster_owners(match):
    players = match["players"]
    duration = match["duration_ms"]
    need(type(duration) is int and 0 < duration < 2**31, "invalid replay duration")
    need(1 <= len(players) <= 10 and all(type(player.get("index")) is int for player in players) and
         sorted(player["index"] for player in players) == list(range(len(players))), "1 to 10 indexed match players required")
    owners = {uint(player["character_guid"], 31, 1): player["index"] for player in players}
    need(len(owners) == len(players) and None not in owners, "unique positive int32 match GUIDs required")
    version = EFFECTS_V2 if any("actor_generations" in player for player in players) else EFFECTS_V1
    native = {}
    for player in players:
        stable = player["character_guid"]
        if "actor_generations" in player:
            generations = player["actor_generations"]
            need(isinstance(generations, list) and len(generations) >= 2 and
                 generations[0].get("character_guid") == stable, "invalid native actor generation roster")
        else:
            end = duration
            lifecycle = player.get("actor_lifecycle")
            if version == EFFECTS_V2 and lifecycle is not None:
                end = lifecycle.get("available_until_ms")
                need(type(end) is int and lifecycle.get("destroyed_ms") == end + 1 <= duration,
                     "invalid native actor generation terminal bound")
            generations = [{"character_guid": stable, "start_ms": 0, "end_ms": end}]
        previous_end = -1
        for generation in generations:
            actor, start, end = (generation.get(k) for k in ("character_guid", "start_ms", "end_ms"))
            need(uint(actor, 31, 1) is not None and actor not in native and
                 type(start) is int and type(end) is int and previous_end < start <= end <= duration,
                 "invalid or overlapping native actor generation")
            native[actor] = Owner(stable, player["index"], start, end)
            previous_end = end
    return version, owners, native


def valid_pin(value):
    return isinstance(value, str) and re.fullmatch(r"[a-f0-9]{64}", value) is not None


def source_position(row):
    value = row.get("_source")
    if (isinstance(value, dict) and type(value.get("line")) is int and value["line"] > 0 and
            valid_pin(value.get("sha256")) and uint(row.get("packet_id"), 63) is not None):
        return {"time_ms": row["time_ms"], "packet": row["packet_id"],
                "source": {"line": value["line"], "sha256": value["sha256"]}}
    return None


def attachment_value(name, value):
    if name in {"AttachParent", "AttachComponent", "Owner", "Instigator"}:
        if not isinstance(value, dict) or uint(value.get("net_guid"), 31, 1) is None:
            return None
        path = value.get("path")
        if path is not None and (not isinstance(path, str) or len(path) > 512 or "\0" in path):
            return None
        return {"net_guid": value["net_guid"], "path": path}
    if name == "RotationOffset":
        if not isinstance(value, dict):
            return None
        upper, lower = (tuple(value.get(axis) for axis in keys) for keys in
                        (("Pitch", "Yaw", "Roll"), ("pitch", "yaw", "roll")))
        if all(exact_number(v) is not None for v in upper) and not any(k in value for k in ("pitch", "yaw", "roll")):
            return list(upper)
        if all(exact_number(v) is not None for v in lower) and not any(k in value for k in ("Pitch", "Yaw", "Roll")):
            return list(lower)
        return None
    return vector(value)


class ContextAttachments:
    """Retain observed context attachment facts, never a particle start or guessed transform."""
    def __init__(self, duration, counts):
        self.duration, self.counts = duration, counts
        self.actors, self.invalid, self.seen = {}, set(), set()
        self.observations = 0
        self.exhausted = False

    def observe(self, row):
        if self.exhausted:
            return
        actor = uint(row.get("actor_net_guid"), 31, 1)
        kind, time = row.get("type"), row.get("time_ms")
        if actor is None or kind not in LIFETIME | {"export_group_received"}:
            return
        if type(time) is not int or not 0 <= time <= self.duration:
            return
        position = source_position(row)
        if position is None:
            return
        channel = uint(row.get("channel"), 31)
        if kind == "actor_spawned":
            if actor in self.seen:
                self.invalid.add(actor)
                return
            if len(self.seen) >= MAX_CONTEXT_ACTORS:
                self.exhausted = True
                self.actors.clear()
                self.counts["context_attachment_budget_exceeded"] += 1
                return
            self.seen.add(actor)
            path = row.get("replication_class_path")
            if channel is None or not package_path(path):
                return
            self.actors[actor] = {"schema": CONTEXT_SCHEMA, "context_guid": actor,
                "class_path": path, "channel": channel, "spawn": position,
                "closed": None, "observations": [], "particle_activation": "unverified"}
            return
        context = self.actors.get(actor)
        if context is None or actor in self.invalid:
            return
        if kind == "actor_closed":
            if context["channel"] != channel:
                return
            previous = context["observations"][-1] if context["observations"] else context["spawn"]
            if (context["closed"] is not None or time < previous["time_ms"] or position["packet"] < previous["packet"] or
                    position["source"]["line"] <= previous["source"]["line"]):
                self.invalid.add(actor)
                return
            context["closed"] = position
            return
        payload = row.get("payload")
        if not isinstance(payload, dict) or not ATTACHMENT_FIELDS.intersection(payload):
            return
        if row.get("is_actor") is not True or uint(row.get("object_net_guid"), 31, 1) != actor:
            return
        # Subobjects and incompletely decoded payloads cannot establish an actor attachment.
        previous = context["observations"][-1] if context["observations"] else context["spawn"]
        if (row.get("was_decoded") is not True or context["channel"] != channel or
                row.get("class_path") != context["class_path"] or context["closed"] is not None or
                uint(row.get("payload_bits"), 31) is None or row["payload_bits"] != row.get("parsed_bits") or
                time < previous["time_ms"] or position["packet"] < previous["packet"] or
                position["source"]["line"] <= previous["source"]["line"]):
            self.invalid.add(actor)
            return
        fields = {name: attachment_value(name, payload[name]) for name in sorted(ATTACHMENT_FIELDS.intersection(payload))}
        if any(value is None for value in fields.values()):
            self.invalid.add(actor)
            return
        self.observations += 1
        if self.observations > MAX_CONTEXT_OBSERVATIONS:
            self.exhausted = True
            self.actors.clear()
            self.counts["context_attachment_budget_exceeded"] += 1
            return
        context["observations"].append(position | {"fields": fields})

    def finish(self, effects, native):
        if self.exhausted:
            return []
        joined = {}
        for index, effect in enumerate(effects):
            context = self.actors.get(effect["context_guid"])
            if context is None or context["context_guid"] in self.invalid or not context["observations"]:
                continue
            owner = native[effect.get("native_character_guid", effect["character_guid"])]
            end = effect["stop_ms"] if effect["stop_ms"] is not None else owner.end_ms
            if (context["spawn"]["time_ms"] > end or
                    context["closed"] is not None and context["closed"]["time_ms"] < effect["time_ms"]):
                continue
            if not any({"AttachParent", "AttachComponent"}.intersection(row["fields"]) for row in context["observations"]):
                continue
            joined.setdefault(context["context_guid"], context | {"effect_rows": []})["effect_rows"].append(index)
        self.counts["context_attachment_invalid_actors"] = len(self.invalid)
        self.counts["context_attachments"] = len(joined)
        return [joined[key] for key in sorted(joined)]


class AbilityResources:
    """The count an ability shows on its own model (Jett's knives), as recorded on the ability actor."""
    def __init__(self, duration, counts):
        self.duration, self.counts, self.abilities, self.last, self.rows = duration, counts, set(), {}, []

    def observe(self, row):
        actor, time = uint(row.get("actor_net_guid"), 31, 1), row.get("time_ms")
        if row.get("type") == "actor_spawned" and "/Characters/" in (row.get("replication_class_path") or ""):
            self.abilities.add(actor)
        payload = row.get("payload")
        if row.get("export_group_path") != RESOURCE or actor not in self.abilities or not isinstance(payload, dict):
            return
        values = [uint(payload[name], 31) if name in payload else previous
                  for name, previous in zip(("Ammo", "MaxAmmo"), self.last.get(actor, (None, None)))]
        if (type(time) is not int or not 0 <= time <= self.duration or
                any(name in payload and uint(payload[name], 31) is None for name in ("Ammo", "MaxAmmo"))):
            self.counts["invalid_resource_rows"] += 1
        elif tuple(values) != self.last.get(actor, (None, None)):
            self.last[actor] = tuple(values)
            self.rows.append({"time_ms": time, "actor_guid": actor, "ammo": values[0], "max_ammo": values[1]})


def reduce_recorded_effects(rows, match, *, match_sha256=None):
    """Return (optional desktop layer, reduction receipt fields)."""
    version, owners, native = roster_owners(match)
    duration = match["duration_ms"]
    if version == EFFECTS_V2:
        need(valid_pin(match_sha256), "recorded-effects v2 requires the exact match pin")
    counts = Counter()
    contexts, resources = ContextAttachments(duration, counts), AbilityResources(duration, counts)

    def withheld(reason):
        return None, {"status": "withheld", "reason": reason, "counts": dict(counts)}

    opened, seen = {}, set()
    pending = {actor: {} for actor in native}
    ambiguous = {actor: set() for actor in native}
    effects = []
    for row in rows:
        contexts.observe(row)
        resources.observe(row)
        actor = uint(row.get("actor_net_guid"), 31, 1)
        owner = native.get(actor)
        if owner is None:
            continue
        kind = row.get("type")
        function = row.get("function_name")
        if kind not in LIFETIME and (kind != "rpc_received" or function not in RPCS):
            continue
        time = row.get("time_ms")
        if type(time) is not int or not 0 <= time <= duration:
            counts["outside_replay_time"] += 1
            continue
        channel = uint(row.get("channel"), 31)
        if kind == "actor_spawned":
            if actor in seen or channel is None:
                return withheld("Recorded effects cannot establish a unique owner actor generation.")
            opened[actor] = channel
            seen.add(actor)
            continue
        if kind == "actor_closed":
            if actor in opened and opened[actor] == channel:
                del opened[actor]
                pending[actor].clear()
            continue
        if (row.get("was_decoded") is not True or row.get("class_path") != MANAGER or
                row.get("function_export_path") != MANAGER + ":" + function):
            counts["unverified_rpc"] += 1
            continue
        counts["owner_rpc_rows"] += 1
        need(counts["owner_rpc_rows"] <= MAX_OWNER_ROWS, "owner FXC rows exceed bounded reducer limit")
        if actor not in opened or opened[actor] != channel or not owner.contains(time):
            counts["outside_owner_lifetime"] += 1
            continue
        payload = row.get("payload")
        if not isinstance(payload, dict):
            counts["unverified_rpc"] += 1
            continue
        effect_id = uint(payload.get("EffectId"), 64)
        key = continuous_key(row, payload, effect_id)
        if function == STOP:
            index = pending[actor].pop(key, None)
            if index is None or time < effects[index]["time_ms"]:
                counts["unmatched_stops"] += 1
            else:
                effects[index]["stop_ms"] = time
                counts["paired_stops"] += 1
            continue
        counts["observed_plays"] += 1
        path, omission = recorded_package(payload)
        if omission:
            counts[omission] += 1
        if function == PLAY and key is not None:
            if key in ambiguous[actor]:
                counts["blocked_ambiguous_plays"] += 1
                continue
            if key in pending[actor]:
                previous = pending[actor].pop(key)
                if previous is not None:
                    effects[previous] = None
                ambiguous[actor].add(key)
                counts["ambiguous_continuous_identity"] += 1
                continue
            pending[actor][key] = len(effects) if path is not None else None
        if path is None:
            continue
        if function == PLAY and key is None:
            counts["continuous_without_pairing_identity"] += 1
        context = lambda value: uint(guid(value), 31, 1)
        effect = {
            "time_ms": time, "character_guid": owner.stable_guid, "player": owner.player,
            "kind": "play" if function == PLAY else "oneshot",
            "effect_id": uint(effect_id, 31), "path": path, "path_basis": "recorded",
            "stop_ms": None, "packet": uint(row.get("packet_id"), 63),
            "timed_state_duration": named(payload, "FunctionFloatValues", "FXC.TimedStateDuration", exact_number, counts),
            "buff_duration": named(payload, "FunctionFloatValues", "FXC.Buff.Duration", exact_number, counts),
            "context_guid": named(payload, "FunctionObjectValues", "FXC.EffectContext", context, counts),
            "final_location_ue": named(payload, "FunctionVectorValues", "FXC.FinalLocation", vector, counts),
        }
        if effect_id is not None and effect["effect_id"] is None:
            effect["source_effect_id"] = str(effect_id)
        if version == EFFECTS_V2:
            effect["native_character_guid"] = actor
        if (position := source_position(row)) is not None:
            effect["source"] = position["source"]
        effects.append(effect)
    effects = sorted((effect for effect in effects if effect is not None), key=lambda effect: effect["time_ms"])
    counts["effects"] = len(effects)
    counts["resources"] = len(resources.rows)
    counts["continuous_without_stop"] = sum(e["kind"] == "play" and e["stop_ms"] is None for e in effects)
    if not effects:
        counts["resources"] = 0
        return withheld("No exact replay-owned FXC play survived identity and lifecycle checks.")
    layer = {
        "schema": version,
        "source_replay_sha256": match["source_replay_sha256"],
        "duration_ms": duration,
        "participants": [{"character_guid": actor, "player": player}
                         for actor, player in sorted(owners.items(), key=lambda item: item[1])],
        "effects": effects,
        "resources": sorted(resources.rows, key=lambda row: row["time_ms"]),
    }
    if version == EFFECTS_V2:
        layer["source_match_sha256"] = match_sha256
    attachments = contexts.finish(effects, native)
    if attachments:
        layer["context_attachments"] = attachments
    return layer, {"status": "reduced", "counts": dict(counts)}


def valid_source(value):
    return (isinstance(value, dict) and set(value) == {"line", "sha256"} and
            type(value.get("line")) is int and value["line"] > 0 and valid_pin(value.get("sha256")))


def validate_context_attachments(value, effects, native, duration):
    need(isinstance(value, list) and 0 < len(value) <= MAX_CONTEXT_ACTORS,
         "recorded context attachment count exceeds its bound")
    seen, total = set(), 0

    def position(row, observations=False):
        keys = {"time_ms", "packet", "source"} | ({"fields"} if observations else set())
        need(isinstance(row, dict) and set(row) == keys and type(row.get("time_ms")) is int and
             0 <= row["time_ms"] <= duration and uint(row.get("packet"), 63) is not None and valid_source(row.get("source")),
             "recorded context attachment has invalid source position")
        return row["time_ms"], row["packet"], row["source"]["line"]

    def ordered(previous, current):
        need(previous[0] <= current[0] and previous[1] <= current[1] and previous[2] < current[2],
             "recorded context attachment source order is invalid")

    for context in value:
        need(isinstance(context, dict) and set(context) == {"schema", "context_guid", "class_path", "channel", "spawn",
             "closed", "observations", "particle_activation", "effect_rows"} and context.get("schema") == CONTEXT_SCHEMA and
             uint(context.get("context_guid"), 31, 1) is not None and context["context_guid"] not in seen and
             package_path(context.get("class_path")) and uint(context.get("channel"), 31) is not None and
             context.get("particle_activation") == "unverified",
             "recorded context attachment identity or activation claim is invalid")
        seen.add(context["context_guid"])
        previous = position(context["spawn"])
        observations = context["observations"]
        need(isinstance(observations, list) and 0 < len(observations) <= MAX_CONTEXT_OBSERVATIONS,
             "recorded context attachment observations exceed their bound")
        total += len(observations)
        need(total <= MAX_CONTEXT_OBSERVATIONS, "recorded context attachment observations exceed their bound")
        attachment = False
        for observation in observations:
            current = position(observation, observations=True)
            ordered(previous, current)
            previous = current
            fields = observation["fields"]
            need(isinstance(fields, dict) and fields and fields.keys() <= ATTACHMENT_FIELDS,
                 "recorded context attachment fields are invalid")
            attachment |= bool({"AttachParent", "AttachComponent"}.intersection(fields))
            for name, field in fields.items():
                if name in {"AttachParent", "AttachComponent", "Owner", "Instigator"}:
                    need(isinstance(field, dict) and set(field) == {"net_guid", "path"} and
                         attachment_value(name, field) == field, "recorded context attachment object reference is invalid")
                else:
                    need(isinstance(field, list) and len(field) == 3 and all(exact_number(v) is not None for v in field),
                         "recorded context attachment vector is invalid")
        need(attachment, "recorded context attachment has no observed attachment field")
        closed = context["closed"]
        if closed is not None:
            ordered(previous, position(closed))
        rows = context["effect_rows"]
        need(isinstance(rows, list) and rows and len(rows) <= len(effects) and
             all(type(index) is int and 0 <= index < len(effects) for index in rows) and rows == sorted(set(rows)),
             "recorded context attachment effect-row join is invalid")
        for index in rows:
            effect = effects[index]
            owner = native[effect.get("native_character_guid", effect["character_guid"])]
            end = effect["stop_ms"] if effect["stop_ms"] is not None else owner.end_ms
            need(effect["context_guid"] == context["context_guid"] and valid_source(effect.get("source")) and
                 context["spawn"]["time_ms"] <= end and (closed is None or closed["time_ms"] >= effect["time_ms"]),
                 "recorded context attachment does not overlap its exact effect identity")


def validate_layer(path, match, *, match_sha256=None):
    """Validate the bounded desktop contract and exact match roster."""
    with Path(path).open("rb") as stream:
        data = stream.read(LAYER_LIMIT)
    need(2 <= len(data) < LAYER_LIMIT, "desktop byte limit exceeded: recorded-effects.json")
    value = json.loads(data)
    duration = match["duration_ms"]
    version, owners, native = roster_owners(match)
    need(value.get("schema") == version and
         value.get("source_replay_sha256") == match["source_replay_sha256"] and
         value.get("duration_ms") == duration, "recorded-effects layer source identity mismatch")
    if version == EFFECTS_V2:
        need(valid_pin(match_sha256) and value.get("source_match_sha256") == match_sha256,
             "recorded-effects v2 layer match pin mismatch")
    participants = {p["character_guid"]: p["player"] for p in value["participants"]}
    need(len(value["participants"]) == len(participants) == len(owners) == len(match["players"]) and
         participants == owners and
         all(type(p["player"]) is int and uint(p["character_guid"], 31, 1) is not None for p in value["participants"]),
         "recorded-effects layer roster mismatch")
    effects, resources = value["effects"], value["resources"]
    need(isinstance(effects, list) and isinstance(resources, list) and effects,
         "recorded-effects layer has no observed FXC plays")
    previous = -1
    for row in effects:
        time, stop = row["time_ms"], row["stop_ms"]
        need(type(time) is int and max(previous, 0) <= time <= duration and
             uint(row["character_guid"], 31, 1) is not None and type(row["player"]) is int and
             owners.get(row["character_guid"]) == row["player"] and
             row["kind"] in ("play", "oneshot") and row["path_basis"] == "recorded" and package_path(row["path"]) and
             (stop is None or row["kind"] == "play" and type(stop) is int and time <= stop <= duration),
             "recorded-effects layer invalid effect identity, order or lifetime")
        if version == EFFECTS_V2:
            owner = native.get(uint(row.get("native_character_guid"), 31, 1))
            need(owner is not None and owner.stable_guid == row["character_guid"] and
                 owner.player == row["player"] and owner.contains(time) and (stop is None or owner.contains(stop)),
                 "recorded-effects layer invalid native effect generation")
        for key in ("effect_id", "context_guid"):
            parameter = row.get(key)
            need(parameter is None or uint(parameter, 31) is not None, "recorded-effects layer invalid ID")
        for key in ("timed_state_duration", "buff_duration"):
            parameter = row.get(key)
            need(parameter is None or exact_number(parameter) is not None, "recorded-effects layer invalid duration parameter")
        location = row.get("final_location_ue")
        need(location is None or isinstance(location, list) and len(location) == 3 and
             all(exact_number(v) is not None for v in location), "recorded-effects layer invalid location")
        need("source" not in row or valid_source(row["source"]), "recorded-effects layer invalid raw source provenance")
        previous = time
    previous = -1
    for row in resources:
        time = row["time_ms"]
        need(type(time) is int and max(previous, 0) <= time <= duration and
             uint(row["actor_guid"], 31, 1) is not None and
             all(row.get(k) is None or uint(row[k], 31) is not None for k in ("ammo", "max_ammo")),
             "recorded-effects layer invalid resource identity, order or bounds")
        previous = time
    result = {"effects": len(effects), "resources": len(resources)}
    if "context_attachments" in value:
        validate_context_attachments(value["context_attachments"], effects, native, duration)
        result["context_attachments"] = len(value["context_attachments"])
    return result


def selected_rows(path, expected_events, statistics):
    opener = gzip.open if path.suffix == ".gz" else open
    budget, digest = Budget(), hashlib.sha256()
    total_bytes = 0
    count = 0
    needles_search = NEEDLES_RE.search
    with opener(path, "rb") as stream:
        for count, line in enumerate(iter(lambda: stream.readline(MAX_LINE + 1), b""), 1):
            total_bytes += len(line)
            need(len(line) <= MAX_LINE and total_bytes <= STREAM_LIMIT, "events exceed bounded FXC scan limit")
            need(count <= expected_events, "export event count differs from manifest")
            digest.update(line)
            if count % 4096 == 0:
                budget.check()
            if needles_search(line) is not None:
                row = json.loads(line)
                row["_source"] = {"line": count, "sha256": hashlib.sha256(line).hexdigest()}
                yield row
    need(count == expected_events, "export event count differs from manifest")
    statistics.update(events=count, uncompressed_bytes=total_bytes, uncompressed_sha256=digest.hexdigest(),
                      file_sha256=sha(path), completed=True)


def build(export, match_path, out):
    export, match_path, out = Path(export), Path(match_path), Path(out)
    need(not out.exists(), "recorded-effects output directory must be new")
    manifest_path = export / "manifest.json"
    manifest = load(manifest_path)
    with match_path.open("rb") as stream:
        match_bytes = stream.read((8 << 20) + 1)
    need(2 <= len(match_bytes) <= 8 << 20, "desktop byte limit exceeded: match-data.json")
    match = json.loads(match_bytes)
    match_sha256 = hashlib.sha256(match_bytes).hexdigest()
    need(manifest.get("schema_version") in (8, 9) and manifest.get("parse_status") == "completed" and
         manifest.get("total_diagnostic_count") == 0, "requires completed schema 8 or 9 export without diagnostics")
    source = manifest["source_sha256"]
    need(valid_pin(source) and
         match.get("schema") == "mvm-match-data-1" and match.get("source_replay_sha256") == source and
         match.get("replay_build") == manifest.get("replay_build") and
         match.get("duration_ms") == manifest.get("duration_ms"), "recorded-effects match/export identity mismatch")
    event_count = manifest["counts"]["events"]
    need(type(event_count) is int and event_count > 0, "invalid export event count")
    events = source_stream(export, "events.ndjson")
    statistics = {"completed": False}
    layer, report = reduce_recorded_effects(selected_rows(events, event_count, statistics), match, match_sha256=match_sha256)
    report.update(schema="mvm-source-recorded-effects-manifest-1", source_replay_sha256=source,
                  replay_build=manifest["replay_build"], duration_ms=match["duration_ms"],
                  parser_schema_version=manifest["schema_version"],
                  inputs={"match_sha256": match_sha256, "export_manifest_sha256": sha(manifest_path),
                          "events": statistics},
                  limitations=["Only exact owner FXC identities with observed actor lifetimes are included.",
                               "Unpaired plays carry no invented stop or native montage phase.",
                               "Context attachments retain ordered raw observations; particle activation and unobserved component transforms remain unverified.",
                               "Resource counts are the recorded number on the ability actor; which model part each one hides is a presentation rule."])
    if layer is not None:
        data = (json.dumps(layer, ensure_ascii=True, separators=(",", ":"), allow_nan=False) + "\n").encode("ascii")
        need(len(data) < LAYER_LIMIT, "recorded-effects layer exceeds desktop size bound")
        report["output"] = {"file": "recorded-effects.json", "sha256": hashlib.sha256(data).hexdigest(),
                            "bytes": len(data)}
    out.mkdir(parents=True)
    if layer is not None:
        (out / "recorded-effects.json").write_bytes(data)
    (out / "manifest.json").write_text(json.dumps(report, indent=2, allow_nan=False) + "\n", encoding="ascii")
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--export", type=Path, required=True)
    parser.add_argument("--match", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    print(json.dumps(build(args.export, args.match, args.out)))
