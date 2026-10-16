"""Seek sparse, observed actor fields without interpreting animation semantics."""

from bisect import bisect_right


FIELDS = ("CrouchHeld", "ReplicatedMovementMode")


class ActorStateTrack:
    def __init__(self, source_replay_sha256, actor_guid, streams):
        self.source_replay_sha256 = source_replay_sha256
        self.actor_guid = actor_guid
        self._streams = streams

    @classmethod
    def from_export(cls, export):
        actor_guid = export["actor_guid"]
        streams = {field: [] for field in FIELDS}
        for event in export["events"]:
            if event["actor_net_guid"] != actor_guid:
                raise ValueError("event actor GUID does not match track")
            time_ms, packet_id = event["time_ms"], event["packet_id"]
            if not isinstance(time_ms, int) or time_ms < 0 or not isinstance(packet_id, int):
                raise ValueError("invalid source time or packet ID")
            for field, value in event["values"].items():
                if field not in streams:
                    raise ValueError(f"unrecognized observed field: {field}")
                if field == "CrouchHeld" and not isinstance(value, bool):
                    raise ValueError("CrouchHeld must be a raw boolean")
                if field == "ReplicatedMovementMode" and (not isinstance(value, int) or isinstance(value, bool)):
                    raise ValueError("ReplicatedMovementMode must be a raw integer")
                streams[field].append((time_ms, packet_id, value))
        for field, entries in streams.items():
            entries.sort(key=lambda row: row[:2])
            streams[field] = ([(row[0], row[1]) for row in entries], entries)
        return cls(export["source_replay_sha256"], actor_guid, streams)

    def at(self, time_ms):
        """Latest observed value at or before time_ms; None if not observed yet."""
        if not isinstance(time_ms, int) or time_ms < 0:
            raise ValueError("seek time must be nonnegative integer milliseconds")
        result = {}
        for field, (keys, entries) in self._streams.items():
            index = bisect_right(keys, (time_ms, float("inf"))) - 1
            if index < 0:
                result[field] = None
            else:
                observed_ms, packet_id, value = entries[index]
                result[field] = {"value": value, "time_ms": observed_ms, "packet_id": packet_id}
        return result
