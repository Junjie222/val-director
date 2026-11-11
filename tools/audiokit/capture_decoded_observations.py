"""Preserve exported effect RPC evidence, without claiming audible events.

This deliberately does NOT produce mvm-native-audio-events-1 or a playable bank.
Only schema-9 decoder JSON is read. No game files, archives, media or network.
"""
import argparse
import gzip
import hashlib
import json
import os
from pathlib import Path
import re

PREFIXES = (
    '/Script/ShooterGame.ReplayEffectComponent:',
    '/Script/ShooterGame.EffectManagerComponent:',
    '/Script/ShooterGame.LocationalEffectManagerComponent:',
    '/Game/Audio/VOComponent/BaseVOComponent.BaseVOComponent_C:',
)
MAX_LINE = 2 * 1024 * 1024
MAX_EXPANDED = 2 * 1024 * 1024 * 1024
MAX_EVENTS = 100000


def require(ok, message):
    if not ok:
        raise ValueError(message)


def load(data):
    def reject(value):
        raise ValueError('Nonfinite JSON number')
    def pairs(items):
        result = {}
        for key, value in items:
            require(key not in result, 'Duplicate JSON key')
            result[key] = value
        return result
    return json.loads(data, parse_constant=reject, object_pairs_hook=pairs)


def regular(path):
    path = Path(os.path.abspath(path))
    for ancestor in (path, *path.parents):
        require(not ancestor.is_symlink() and not getattr(ancestor, 'is_junction', lambda: False)(),
                'Linked paths are not allowed')
    return path


def digest(path):
    h = hashlib.sha256()
    with path.open('rb') as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b''):
            h.update(block)
    return h.hexdigest()


def collect(manifest, rows):
    require(manifest.get('schema_version') == 9, 'Requires schema-9 decoder manifest')
    sha = manifest.get('source_sha256', '')
    require(isinstance(sha, str) and re.fullmatch('[0-9a-f]{64}', sha), 'Invalid replay hash')
    require(isinstance(manifest.get('replay_build'), str) and manifest['replay_build'], 'Missing replay build')
    duration = manifest.get('duration_ms')
    require(type(duration) is int and 0 < duration <= 86400000, 'Invalid duration')
    result = []
    row_count = 0
    for index, row in enumerate(rows):
        row_count += 1
        require(isinstance(row, dict), 'Event must be an object')
        path = row.get('function_export_path')
        if row.get('type') != 'rpc_received' or not isinstance(path, str) or not path.startswith(PREFIXES):
            continue
        when = row.get('time_ms')
        require(type(when) is int and 0 <= when <= duration + 1, 'Invalid delivery time')
        for key in ('packet_id', 'actor_net_guid', 'object_net_guid'):
            require(type(row.get(key)) is int and 0 <= row[key] <= 0xffffffff, 'Invalid RPC identity')
        payload = row.get('payload')
        require(payload is None or isinstance(payload, dict), 'Invalid decoded payload')
        identity = json.dumps([sha, index, row['packet_id'], path], separators=(',', ':')).encode()
        result.append({
            'observation_id': hashlib.sha256(identity).hexdigest(),
            'source_row_index': index, 'decoded_rpc': row,
            'delivery_time_ms': when,
            'native_event_reference': None, 'selected_media_id': None,
            'audio_start_ms': None, 'audio_stop_ms': None,
            'audible_start_sample': None, 'audible_stop_sample': None,
            'status': 'decoded_effect_observation_audio_binding_unverified',
        })
        require(len(result) <= MAX_EVENTS, 'Observation count exceeds bound')
    require(row_count == manifest.get('counts', {}).get('events'), 'Decoder event count mismatch')
    return {
        'schema': 'mvm-decoded-audio-observations-1',
        'source_replay_sha256': sha, 'source_replay_build': manifest['replay_build'],
        'duration_ms': duration, 'decoder_parse_status': manifest.get('parse_status'),
        'capture_complete': False, 'playable': False,
        'counts': {'source_rows': row_count, 'observations': len(result), 'playable': 0},
        'observations': result,
        'limitations': [
            'Effect RPCs can be visual only; these are not proven sound events.',
            'Only exported decoded RPCs are observed; VO and raw selector coverage are unverified.',
            'Decoder completion does not establish complete native audio capture.',
            'Delivery time and native clock fields are not audible start or stop times.',
            'Native event, media, queue, locale, listener and mix resolution remain unknown.',
            'No synthesized audio, guessed clips or default values are generated.',
        ],
    }


def build(export, app_root, output):
    export, root, output = map(regular, (export, app_root, output))
    require(root.is_dir() and root != Path(root.anchor), 'Requires existing non-volume app root')
    require(output.is_relative_to(root) and output != root and output.parent.is_dir(), 'Output must be under app root')
    require(not output.exists(), 'Output already exists')
    manifest_path = regular(export / 'manifest.json')
    event_path = regular(export / 'events.ndjson.gz')
    require(manifest_path.stat().st_size <= 4 * 1024 * 1024, 'Manifest too large')
    require(event_path.stat().st_size <= MAX_EXPANDED, 'Compressed events too large')
    pins = {p.name: digest(p) for p in (manifest_path, event_path)}
    def rows():
        total = 0
        with gzip.open(event_path, 'rb') as stream:
            while line := stream.readline(MAX_LINE + 1):
                total += len(line)
                require(len(line) <= MAX_LINE and total <= MAX_EXPANDED, 'Expanded events exceed bound')
                yield load(line)
    document = collect(load(manifest_path.read_bytes()), rows())
    require(pins == {p.name: digest(p) for p in (manifest_path, event_path)}, 'Inputs changed during observation')
    document['inputs'] = pins
    data = json.dumps(document, separators=(',', ':'), allow_nan=False).encode()
    require(len(data) <= 128 * 1024 * 1024, 'Output exceeds bound')
    with output.open('xb') as stream:
        stream.write(data)
    return document['counts']


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--export', required=True)
    parser.add_argument('--app-root', required=True)
    parser.add_argument('--output', required=True)
    args = parser.parse_args()
    print(json.dumps(build(args.export, args.app_root, args.output)))

