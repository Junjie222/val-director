"""Pinned producer recipe and checkpoint provenance for native replay preparation."""
# Embedded Python does not add a script directory to its isolated search path.
import sys as _sys
from pathlib import Path as _Path
_sys.path.insert(0, str(_Path(__file__).resolve().parent))

from concurrent.futures import ThreadPoolExecutor, as_completed
from contextlib import contextmanager
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import time
import uuid

from build_stream_abilities import validate_evidence as validate_typed_abilities
from build_stream_abilities_layer import (WITNESSES as ABILITY_WITNESSES, validate_layer as validate_abilities,
                                          validate_presentation as validate_ability_presentation)
from build_stream_layers import LAYERS as EXTRA_LAYERS, validate_layer as validate_extra
from build_stream_movement_state import validate_layer as validate_movement
from build_stream_recorded_effects import validate_layer as validate_recorded_effects

MIB = 1 << 20
OUTPUT_LIMIT = 1 << 30
SOURCE_LIMIT = 1 << 30
DOTNET_EPOCH = 621355968000000000
PREPARED_SCHEMA = 'mvm-replay-prepared-match-2'
PACK_FORMAT_VERSION = 'mvm-replay-pack-format-1'
RECIPE_ABI = 'mvm-replay-prepared-recipe-5'
ABSENT_LAYER = 'mvm-absent-layer-1'
PRODUCER_SCRIPTS = ('prepare_match.py', 'demo_inventory.py', 'envelope_events.py',
                    'build_stream_match.py', 'validate_stream_match.py',
                    'build_stream_weapon_state.py', 'build_stream_recorded_effects.py', 'build_stream_movement_state.py', 'native_weapon_states.py', 'build_stream_abilities.py',
                    'build_stream_abilities_layer.py', 'build_stream_layers.py')
# Used when the tools hold them; a bundle without them prepares the match without their layer.
OPTIONAL_SCRIPTS = ('build_stream_cosmetics.py',)
LAYERS_RECEIPT = 'layers/manifest.json'
EXTRA_FILES = {layer.name: ('layers/' + layer.file, layer.pack) for layer in EXTRA_LAYERS}
COSMETICS_RECEIPT = 'cosmetics/manifest.json'
COSMETICS_LAYER = 'cosmetics/cosmetic-data.json'
ABILITIES_RECEIPT = 'typed-abilities/manifest.json'
ABILITIES_EVIDENCE = 'typed-abilities/typed-ability-observations.json'
MOVEMENT_LAYER = 'movement/movement-state-data.json'
MOVEMENT_RECEIPT = 'movement/manifest.json'
FXC_RECEIPT = 'recorded-effects/manifest.json'
FXC_PREPARED_LAYER = 'recorded-effects/recorded-effects.json'
ABILITY_LAYER_RECEIPT = 'ability-layer/manifest.json'
ABILITY_LAYER = 'ability-layer/ability-data.json'
ABILITY_LAYER_EVIDENCE = ('ability-layer/ability-port-audit.json', 'ability-layer/ability-reduction-evidence.json')
ABILITY_PRESENTATION = 'ability-layer/ability_presentation/ability-presentation.json'
ABILITY_PRESENTATION_FILES = (ABILITY_PRESENTATION,
                              *('ability-layer/ability_presentation/' + name for name in ABILITY_WITNESSES))


def need(condition, message):
    if not condition:
        raise ValueError(message)


# A long match on a slow PC is still a valid match, so time, memory and disk follow the replay size.
# tools/replay-decoder/Program.cs holds the same decoder formulas.
def decode_seconds(source_bytes):
    return 600 + 30*((source_bytes + MIB - 1)//MIB)


def decode_memory(source_bytes):
    return 800*MIB + 2*source_bytes


def reducer_memory(source_bytes):
    """The safety stop of one reducer: 350 MiB up to about 25 minutes, then in step with the replay."""
    return 350*MIB*max(1, source_bytes/(40*MIB))


def output_limit(source_bytes):
    return max(OUTPUT_LIMIT, 24*source_bytes)


def stage_scale(source_bytes):
    """Multiplier for the reducers' own time limits; 1 up to a 16 MiB replay."""
    return max(1.0, source_bytes/(16*MIB))*3


def sha(path):
    digest = hashlib.sha256()
    with Path(path).open('rb') as stream:
        for block in iter(lambda: stream.read(MIB), b''):
            digest.update(block)
    return digest.hexdigest()


def load(path):
    return json.loads(Path(path).read_text(encoding='utf-8-sig'))


def prepared_recipe(tools):
    """Project the full toolchain pins only after all pinned bytes are verified."""
    files = sorted((pin for pin in tools['files']
                    if pin['path'] in PRODUCER_SCRIPTS + OPTIONAL_SCRIPTS or pin['path'].startswith('decoder/')),
                   key=lambda pin: pin['path'])
    need(set(PRODUCER_SCRIPTS).issubset(pin['path'] for pin in files), 'prepared recipe lacks required scripts')
    return {'abi': RECIPE_ABI, 'python_sha256': tools['python']['sha256'], 'files': files}


def recipe_digest(recipe):
    return hashlib.sha256(json.dumps(recipe, sort_keys=True, separators=(',', ':')).encode()).hexdigest()


def atomic_json(path, value):
    path = Path(path)
    pending = path.with_name(f'{path.name}.{os.getpid()}.{uuid.uuid4().hex[:8]}.pending')
    try:
        with pending.open('w', encoding='utf-8', newline='\n') as stream:
            json.dump(value, stream, indent=1, ensure_ascii=True, allow_nan=False)
            stream.write('\n')
            stream.flush()
            os.fsync(stream.fileno())
        delay = 0.015
        for attempt in range(12):
            try:
                os.replace(pending, path)
                return
            except PermissionError:
                if attempt == 11:
                    raise
                time.sleep(delay)
                delay = min(0.15, delay * 1.5)
    except BaseException:
        pending.unlink(missing_ok=True)
        raise


def bounded(path, root):
    path, root = Path(path).resolve(), Path(root).resolve()
    need(path.is_relative_to(root), 'path escape outside workspace: ' + str(path))
    return path


def relative_file(root, relative):
    need(isinstance(relative, str) and relative and not Path(relative).is_absolute(), 'relative path escape')
    return bounded(Path(root) / relative, root)


def verify_source(request):
    path = Path(request['source_file'])
    before = path.stat()
    need(0 < before.st_size <= SOURCE_LIMIT and before.st_size == request['source_bytes'], 'source changed or exceeds 1 GiB')
    if request.get('source_modified_utc_ticks') is not None:
        need(before.st_mtime_ns // 100 + DOTNET_EPOCH == request['source_modified_utc_ticks'], 'source changed (modified time)')
    need(sha(path) == request['source_sha256'], 'source changed (SHA-256)')
    after = path.stat()
    need((before.st_size, before.st_mtime_ns) == (after.st_size, after.st_mtime_ns), 'source changed while hashing')


# Versions whose real replays went through this whole preparation. Any other version may run too and is marked as not tested.
# The same list is in Projects/DataPacks.cs (ReplayPack.TestedVersions).
TESTED_VERSIONS = frozenset('++Ares-Core+release-' + version for version in ('12.08', '12.10', '12.11', '13.00', '13.01', '13.08', '13.09', '13.11'))
NOT_TESTED = 'Not tested with this game version.'


def was_tested(build, preparation):
    """The same question for a pack made earlier: its version may have been tested since."""
    return build in TESTED_VERSIONS or preparation.get('version_tested') is not False


class VersionRefused(ValueError):
    """No known way to read this replay version. The text is for the user."""


def about_version(error):
    """A trial read that stops for one of these reasons says nothing about the replay version."""
    return not (getattr(error, 'for_user', False) or
                re.match('waiting_for_resources|source changed', str(error)) or re.search('budget exceeded|limit', str(error)))


def version_numbers(build):
    match = re.fullmatch(r'\+\+Ares-Core\+release-(\d{1,3})\.(\d{1,3})', build or '')
    return (int(match.group(1)), int(match.group(2))) if match else None


def version_refusal(metadata):
    build = metadata.get('replay_build') or ''
    name = build.rsplit('release-', 1)[-1] if 'release-' in build and len(build) <= 64 else ''
    version, newest = version_numbers(build), version_numbers(metadata.get('newest_version'))
    if version and newest and version > newest:
        return VersionRefused('This replay is from VALORANT ' + name + ', which is newer than this Valorant Director can read. Get a newer Valorant Director, then choose Retry.')
    if name:
        return VersionRefused('This Valorant Director cannot read replays from VALORANT ' + name + '. Choose a replay from another game version.')
    return VersionRefused('This file does not name a VALORANT version that Valorant Director can read. Choose another replay.')


def stand_in_version(metadata, outcome):
    """The registered version whose transform read this replay, or None when the replay's own version is known."""
    used = (outcome.get('detail') or {}).get('stand_in_version')
    if metadata.get('full_parse_support_status') == 'Supported':
        need(used is None, 'a known replay version used a stand-in')
    else:
        need(isinstance(used, str) and used in metadata.get('untested_candidates', []), 'replay version is not supported')
    return used


def verify_export(export, request):
    outcome, manifest = load(export / 'run-result.json'), load(export / 'manifest.json')
    need(outcome.get('status') == 'completed', 'decoder process did not complete')
    need(manifest.get('schema_version') in (8, 9) and manifest.get('parse_status') == 'completed', 'parser did not complete a supported schema 8 or 9 traversal')
    need(manifest.get('total_diagnostic_count') == 0, 'parser diagnostics are not zero')
    need(manifest.get('source_sha256') == request['source_sha256'] and
         manifest.get('source_size_bytes') == request['source_bytes'] and
         outcome.get('source_sha256') == request['source_sha256'], 'decoder source identity mismatch')
    return manifest


def map_identity(metadata):
    packages = set()
    for level in metadata.get('levels', []):
        package = level.get('package', '')
        match = re.fullmatch(r'/Game/Maps/([A-Za-z0-9_]+)/\1(?:\.\1)?', package)
        if match:
            packages.add((package.split('.')[0], match.group(1)))
    need(len(packages) == 1, 'unsupported map layout: no unique native main map package')
    return next(iter(packages))


def verify_desktop_sizes(match, weapon=None):
    # Ten players at 128 samples a second need about 128 MiB for 70 minutes.
    for name, maximum, strict in [('match-data.json', 8*MIB, False), ('player-tracks.bin', 256*MIB, False),
                                  ('gunfire.json', 16*MIB, True), ('manifest.json', MIB, False)]:
        size = (match / name).stat().st_size
        need(size >= 2 and (size < maximum if strict else size <= maximum), 'desktop byte limit exceeded: ' + name)
    if weapon is not None:
        need(2 <= weapon.stat().st_size < 128*MIB, 'desktop byte limit exceeded: weapon-state-data.json')

def write_absent_layer(folder, match, producer, reason):
    """Stands in for the receipt of a layer whose reducer stopped, so the match itself still opens."""
    if folder.exists():
        shutil.rmtree(folder)
    folder.mkdir()
    atomic_json(folder/'manifest.json', dict(schema=ABSENT_LAYER, status='absent', producer=producer,
        source_replay_sha256=match['source_replay_sha256'], reason=reason, reasons=[reason]))


def absent_layer(directory, pins, receipt_name, match):
    """That stand-in receipt, or None when the reducer finished and its own rules apply."""
    path = directory/receipt_name
    need(2 <= path.stat().st_size <= 4*MIB, 'layer receipt size limit')
    receipt = load(path)
    if receipt.get('schema') != ABSENT_LAYER:
        return None
    folder = receipt_name.split('/')[0] + '/'
    need({name for name in pins if name.startswith(folder)} == {receipt_name} and receipt.get('status') == 'absent' and
         receipt.get('source_replay_sha256') == match['source_replay_sha256'] and isinstance(receipt.get('reason'), str) and
         0 < len(receipt['reason']) <= 512 and receipt.get('reasons') == [receipt['reason']], 'absent layer receipt declares a product')
    return receipt


def prepared_recorded_effects(directory, pins, match, exported):
    fxc_pins = {name for name in pins if name.startswith('recorded-effects/')}
    if not fxc_pins:
        need(not (directory/'recorded-effects').exists(), 'recorded-effects checkpoint is unpinned')
        return None
    need(FXC_RECEIPT in fxc_pins and fxc_pins <= {FXC_RECEIPT, FXC_PREPARED_LAYER},
         'recorded-effects checkpoint pins are incomplete or unknown')
    if (absent := absent_layer(directory, pins, FXC_RECEIPT, match)) is not None:
        return absent
    receipt_path = relative_file(directory, FXC_RECEIPT)
    need(2 <= receipt_path.stat().st_size <= MIB, 'recorded-effects receipt byte limit exceeded')
    receipt = load(receipt_path)
    need(receipt.get('schema') == 'mvm-source-recorded-effects-manifest-1' and
         receipt.get('source_replay_sha256') == match['source_replay_sha256'] and
         receipt.get('duration_ms') == match['duration_ms'] and receipt.get('replay_build') == match['replay_build'] and
         receipt.get('parser_schema_version') == exported['schema_version'], 'recorded-effects receipt source identity mismatch')
    inputs = receipt['inputs']
    need(inputs['match_sha256'] == pins['match/match-data.json']['sha256'] and
         inputs['export_manifest_sha256'] == pins['export/manifest.json']['sha256'], 'recorded-effects receipt input pins mismatch')
    counts = receipt.get('counts')
    need(isinstance(counts, dict) and all(type(n) is int and n >= 0 for n in counts.values()),
         'recorded-effects receipt counts are invalid')
    events = inputs['events']
    need(isinstance(events, dict) and type(events.get('completed')) is bool,
         'recorded-effects receipt traversal state is invalid')
    if events['completed']:
        need(events.get('events') == exported['counts']['events'] and
             type(events.get('uncompressed_bytes')) is int and events['uncompressed_bytes'] > 0 and
             all(isinstance(events.get(key), str) and re.fullmatch('[0-9a-f]{64}', events[key])
                 for key in ('uncompressed_sha256', 'file_sha256')), 'recorded-effects receipt traversal pins are invalid')
    layer_path = directory/FXC_PREPARED_LAYER
    if receipt.get('status') == 'withheld':
        need(FXC_PREPARED_LAYER not in fxc_pins and 'output' not in receipt and not layer_path.exists() and
             counts.get('effects', 0) == 0 and counts.get('resources', 0) == 0 and
             isinstance(receipt.get('reason'), str) and 0 < len(receipt['reason']) <= 512,
             'withheld recorded-effects checkpoint declares an invalid layer')
        return receipt
    need(receipt.get('status') == 'reduced' and FXC_PREPARED_LAYER in fxc_pins and events['completed'],
         'recorded-effects receipt lacks complete source traversal')
    output, pin = receipt['output'], pins[FXC_PREPARED_LAYER]
    need(output.get('file') == 'recorded-effects.json' and output.get('sha256') == pin['sha256'] and
         output.get('bytes') == pin['bytes'], 'recorded-effects receipt output pin mismatch')
    actual = validate_recorded_effects(layer_path, match, match_sha256=pins['match/match-data.json']['sha256'])
    need(all(counts.get(key) == n for key, n in actual.items()),
         'recorded-effects checkpoint counts mismatch')
    return receipt


def verify_prepared(directory, request, recipe):
    receipt_path = relative_file(directory, 'prepared-match.json')
    with receipt_path.open('rb') as stream:
        raw = stream.read(MIB + 1)
    need(2 <= len(raw) <= MIB, 'prepared match receipt byte limit exceeded')
    receipt = json.loads(raw.decode('utf-8-sig'))
    need(isinstance(receipt, dict) and receipt.get('schema') == PREPARED_SCHEMA,
         'unsupported prepared match schema')
    for key in ('source_sha256', 'source_bytes'):
        need(receipt.get(key) == request[key], 'prepared match identity mismatch: ' + key)
    producer = receipt.get('producer_tool_version')
    need(isinstance(producer, str) and 0 < len(producer) <= 128 and
         receipt.get('recipe') == recipe and receipt.get('recipe_sha256') == recipe_digest(recipe),
         'prepared match producer recipe differs')
    files = receipt.get('files')
    need(isinstance(files, list) and 1 <= len(files) <= 64 and
         all(isinstance(pin, dict) and isinstance(pin.get('path'), str) for pin in files),
         'invalid prepared match file pins')
    pins = {pin['path']: pin for pin in files}
    need(len(pins) == len(files), 'duplicate prepared match file pins')
    match_outputs = ('match-data.json', 'player-tracks.bin', 'gunfire.json')
    required = {'match/' + name for name in (*match_outputs, 'manifest.json')} | {
        'weapon/weapon-state-data.json', 'weapon/weapon-state-summary.json', 'export/manifest.json',
        'export/run-result.json', 'metadata/metadata.json', 'validation.json', FXC_RECEIPT, MOVEMENT_RECEIPT, ABILITIES_RECEIPT, ABILITY_LAYER_RECEIPT, LAYERS_RECEIPT}
    if any(pin['path'] == 'build_stream_cosmetics.py' for pin in recipe['files']):
        required.add(COSMETICS_RECEIPT)
    optional = {'match/nonprimary-movement.ndjson.gz', FXC_PREPARED_LAYER, MOVEMENT_LAYER, 'movement/supplemental-layers.json',
                'movement/movement-observations.json', ABILITIES_EVIDENCE,
                ABILITY_LAYER, *ABILITY_LAYER_EVIDENCE, *ABILITY_PRESENTATION_FILES,
                *(name for name, _ in EXTRA_FILES.values())} | ({COSMETICS_LAYER} if COSMETICS_RECEIPT in required else set())
    need(required <= pins.keys() <= required | optional, 'prepared match file closure differs')
    total = 0
    for name, pin in pins.items():
        path = relative_file(directory, name)
        size, digest = pin.get('bytes'), pin.get('sha256')
        need(type(size) is int and 2 <= size <= OUTPUT_LIMIT and isinstance(digest, str) and
             re.fullmatch('[0-9a-f]{64}', digest), 'invalid prepared match file pin')
        total += size
        need(total <= OUTPUT_LIMIT and path == directory/name and path.is_file() and
             path.stat().st_size == size and sha(path) == digest, 'prepared match pin mismatch: ' + name)
    exported = verify_export(directory/'export', request)
    metadata = load(directory/'metadata/metadata.json')
    need(metadata.get('source_sha256') == request['source_sha256'] and
         metadata.get('source_size_bytes') == request['source_bytes'] and
         metadata.get('replay_build') == exported.get('replay_build'), 'prepared match header identity mismatch')
    stand_in_version(metadata, load(directory/'export/run-result.json'))
    map_identity(metadata)
    verify_desktop_sizes(directory/'match', directory/'weapon/weapon-state-data.json')
    validation = load(directory/'validation.json')
    need(validation.get('schema') == 'mvm-source-match-validation-1' and
         validation.get('status') == 'passed' and validation.get('source_sha256') == request['source_sha256'] and
         validation.get('match_data_sha256') == pins['match/match-data.json']['sha256'] and
         validation.get('manifest_sha256') == pins['match/manifest.json']['sha256'],
         'prepared match validation receipt mismatch')
    match = load(directory/'match/match-data.json')
    need(match.get('schema') == 'mvm-match-data-1' and
         match.get('source_replay_sha256') == request['source_sha256'] and
         match.get('replay_build') == exported['replay_build'] and
         match.get('duration_ms') == exported.get('duration_ms') and
         match.get('parser_schema_version') == exported['schema_version'] and
         match.get('parser_version') == exported['parser_version'] and 1 <= len(match.get('players', [])) <= 10 and
         match.get('counts', {}).get('track_samples', 0) >= 2*len(match['players']), 'prepared match source/roster mismatch')
    need(receipt['agent_codes'] == sorted({p['agent_codename'] for p in match['players']}),
         'prepared match roster mismatch')
    expected = {pin['path']: pin['sha256'] for pin in recipe['files']}
    match_manifest = load(directory/'match/manifest.json')
    source = match_manifest['inputs']['replay']
    export_pin = pins['export/manifest.json']
    need(match_manifest.get('schema') == 'mvm-source-match-manifest-1' and
         match_manifest.get('builder_sha256') == expected['build_stream_match.py'] and
         source.get('sha256') == request['source_sha256'] and source.get('bytes') == request['source_bytes'] and
         match_manifest['inputs']['manifest'].get('sha256') == export_pin['sha256'] and
         all(match_manifest['outputs'].get(name) ==
             {key: pins['match/' + name][key] for key in ('bytes', 'sha256')} for name in match_outputs),
         'prepared match builder receipt differs from pinned inputs or outputs')
    weapon = load(directory/'weapon/weapon-state-summary.json')
    weapon_pin = pins['weapon/weapon-state-data.json']
    need(weapon.get('schema') == 'mvm-stream-weapon-state-build-1' and
         weapon.get('source_replay_sha256') == request['source_sha256'] and
         weapon.get('duration_ms') == match['duration_ms'] and
         weapon['builder'].get('sha256') == expected['build_stream_weapon_state.py'] and
         weapon['builder'].get('dependencies') == {'native_weapon_states.py':expected['native_weapon_states.py']} and
         weapon['inputs']['export_manifest'].get('sha256') == export_pin['sha256'] and
         weapon['inputs']['match'].get('sha256') == pins['match/match-data.json']['sha256'] and
         weapon['output'] == {'file': 'weapon-state-data.json', 'sha256': weapon_pin['sha256'],
                              'bytes': weapon_pin['bytes']}, 'prepared weapon receipt differs from pinned inputs or output')
    prepared_recorded_effects(directory, pins, match, exported)
    prepared_movement(directory, pins, match, exported, expected)
    prepared_typed_abilities(directory, pins, match, exported, expected)
    prepared_ability_layer(directory, pins, match, exported, expected)
    prepared_extra_layers(directory, pins, match, exported, expected)
    prepared_cosmetics(directory, pins, match, expected)
    return receipt | {'metadata': metadata, 'duration_ms': match['duration_ms'],
                      'manifest_sha256': hashlib.sha256(raw).hexdigest()}


@contextmanager
def cache_write_lock(path):
    """Bound a short commit window. The OS releases its lock on worker exit."""
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open('a+b') as stream:
        if os.name == 'nt':
            import msvcrt
            def lock():
                msvcrt.locking(stream.fileno(), msvcrt.LK_NBLCK, 1)
        else:
            import fcntl
            def lock():
                fcntl.flock(stream.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
        deadline = time.monotonic() + 5
        while True:
            try:
                lock()
                break
            except OSError:
                need(time.monotonic() < deadline, 'waiting_for_resources: replay cache commit is busy')
                time.sleep(.1)
        yield


def prepared_movement(directory, pins, match, exported, expected):
    if (absent := absent_layer(directory, pins, MOVEMENT_RECEIPT, match)) is not None:
        return absent
    receipt=load(directory/MOVEMENT_RECEIPT)
    need(receipt.get('schema') == 'mvm-movement-reduction-1' and
         receipt.get('source_replay_sha256') == match['source_replay_sha256'] and
         receipt.get('match_data_sha256') == pins['match/match-data.json']['sha256'] and
         receipt.get('producer_sha256') == expected['build_stream_movement_state.py'] and
         receipt.get('source_manifest_sha256') == pins['export/manifest.json']['sha256'], 'movement receipt identity')
    events=receipt.get('source_events',{})
    need(events.get('completed') is True and events.get('lines') == exported['counts']['events'] and
         all(isinstance(events.get(k),str) and re.fullmatch('[0-9a-f]{64}',events[k]) for k in ('sha256','uncompressed_sha256')), 'movement traversal receipt')
    evidence=pins['movement/movement-observations.json']
    need(receipt.get('evidence') == {'file':'movement-observations.json','sha256':evidence['sha256']}, 'movement evidence pin')
    if receipt.get('status') == 'unavailable':
        need(isinstance(receipt.get('reasons'),list) and receipt['reasons'] and
             MOVEMENT_LAYER not in pins and 'movement/supplemental-layers.json' not in pins and 'layer' not in receipt, 'unavailable movement declares layer')
    else:
        need(receipt.get('status') == 'ready' and receipt.get('reasons') == [] and MOVEMENT_LAYER in pins and
             receipt.get('layer') == {'file':'movement-state-data.json','sha256':pins[MOVEMENT_LAYER]['sha256']} and
             pins[MOVEMENT_LAYER]['sha256'] == evidence['sha256'], 'movement output pin')
        need(validate_movement(directory/MOVEMENT_LAYER,match,pins['match/match-data.json']['sha256']) ==
             {'rows':receipt.get('observed_rows')}, 'movement output counts')


def prepared_typed_abilities(directory, pins, match, exported, expected):
    """Keep diagnostic native observations pinned without claiming a visual layer."""
    if (absent := absent_layer(directory, pins, ABILITIES_RECEIPT, match)) is not None:
        return absent
    path = directory/ABILITIES_RECEIPT
    need(2 <= path.stat().st_size <= MIB, 'typed ability receipt size limit')
    receipt = load(path)
    need(receipt.get('schema') == 'mvm-source-typed-abilities-manifest-1' and
         receipt.get('source_replay_sha256') == match['source_replay_sha256'] and
         receipt.get('replay_build') == match['replay_build'] and
         receipt.get('duration_ms') == match['duration_ms'] and
         receipt.get('parser_schema_version') == exported['schema_version'] and
         receipt.get('producer_sha256') == expected['build_stream_abilities.py'], 'typed ability receipt identity')
    inputs = receipt.get('inputs', {})
    need(inputs.get('match_sha256') == pins['match/match-data.json']['sha256'] and
         inputs.get('export_manifest_sha256') == pins['export/manifest.json']['sha256'], 'typed ability input pins')
    events = inputs.get('events', {})
    need(events.get('completed') is True and events.get('events') == exported['counts']['events'] and
         type(events.get('uncompressed_bytes')) is int and events['uncompressed_bytes'] > 0 and
         all(isinstance(events.get(key), str) and re.fullmatch('[0-9a-f]{64}', events[key])
             for key in ('file_sha256', 'uncompressed_sha256')), 'typed ability complete traversal required')
    pin = pins[ABILITIES_EVIDENCE]
    need(receipt.get('output') == {'file':'typed-ability-observations.json',
         'sha256':pin['sha256'], 'bytes':pin['bytes']}, 'typed ability evidence pin mismatch')
    actual = validate_typed_abilities(directory/ABILITIES_EVIDENCE, match, pins['match/match-data.json']['sha256'])
    need(receipt.get('rendering_supported') is False and receipt.get('status') in ('evidence_only', 'unavailable'),
         'typed ability evidence cannot claim rendering support')
    canonical = lambda value: json.dumps(value, sort_keys=True, allow_nan=False, separators=(',', ':'))
    need(all(canonical(receipt.get(key)) == canonical(actual[key]) for key in ('status', 'rendering_supported', 'counts')),
         'typed ability receipt counts/status mismatch')
    return receipt


def prepared_ability_layer(directory, pins, match, exported, expected):
    """A reduced layer must pass its desktop contract again; a withheld one must leave no product."""
    if (absent := absent_layer(directory, pins, ABILITY_LAYER_RECEIPT, match)) is not None:
        return absent
    path = directory/ABILITY_LAYER_RECEIPT
    need(2 <= path.stat().st_size <= MIB, 'ability layer receipt size limit')
    receipt = load(path)
    need(receipt.get('schema') == 'mvm-source-ability-layer-manifest-1' and
         receipt.get('source_replay_sha256') == match['source_replay_sha256'] and
         receipt.get('replay_build') == match['replay_build'] and
         receipt.get('duration_ms') == match['duration_ms'] and
         receipt.get('parser_schema_version') == exported['schema_version'] and
         receipt.get('producer_sha256') == expected['build_stream_abilities_layer.py'], 'ability layer receipt identity')
    inputs = receipt.get('inputs', {})
    match_sha256 = pins['match/match-data.json']['sha256']
    need(inputs.get('match_sha256') == match_sha256 and
         inputs.get('export_manifest_sha256') == pins['export/manifest.json']['sha256'], 'ability layer input pins')
    events = inputs.get('events', {})
    need(events.get('completed') is True and events.get('events') == exported['counts']['events'] and
         type(events.get('uncompressed_bytes')) is int and events['uncompressed_bytes'] > 0 and
         all(isinstance(events.get(key), str) and re.fullmatch('[0-9a-f]{64}', events[key])
             for key in ('file_sha256', 'uncompressed_sha256')), 'ability layer complete traversal required')
    present = {name for name in pins if name.startswith('ability-layer/')}
    reason = lambda value: isinstance(value, str) and 0 < len(value) <= 512
    if receipt.get('status') == 'withheld':
        need(present == {ABILITY_LAYER_RECEIPT} and reason(receipt.get('reason')) and
             not any(key in receipt for key in ('output', 'evidence', 'counts', 'presentation')),
             'withheld ability layer checkpoint declares a product')
        return receipt
    pinned = lambda name: {'file': name.removeprefix('ability-layer/'), 'sha256': pins[name]['sha256'],
                           'bytes': pins[name]['bytes']}
    need(receipt.get('status') == 'reduced' and {ABILITY_LAYER, *ABILITY_LAYER_EVIDENCE} <= present and
         receipt.get('output') == pinned(ABILITY_LAYER) and
         receipt.get('evidence') == [pinned(name) for name in ABILITY_LAYER_EVIDENCE],
         'ability layer receipt output pin mismatch')
    canonical = lambda value: json.dumps(value, sort_keys=True, allow_nan=False, separators=(',', ':'))
    need(canonical(receipt.get('counts')) == canonical(validate_abilities(directory/ABILITY_LAYER, match, match_sha256)),
         'ability layer checkpoint counts mismatch')
    audit, layer = load(directory/ABILITY_LAYER_EVIDENCE[0]), load(directory/ABILITY_LAYER)
    need(audit.get('generator_sha256') == receipt['producer_sha256'] and
         audit.get('source_reduction_sha256') == pins[ABILITY_LAYER_EVIDENCE[1]]['sha256'] and
         layer.get('source_audit_sha256') == pins[ABILITY_LAYER_EVIDENCE[0]]['sha256'] and
         layer.get('source_events_sha256') == events['uncompressed_sha256'], 'ability layer evidence chain mismatch')
    presentation = receipt.get('presentation')
    need(isinstance(presentation, dict), 'ability layer receipt lacks a presentation outcome')
    supplement = present - {ABILITY_LAYER_RECEIPT, ABILITY_LAYER, *ABILITY_LAYER_EVIDENCE}
    if presentation.get('status') == 'withheld':
        need(not supplement and set(presentation) == {'status', 'reason'} and reason(presentation['reason']),
             'withheld ability presentation checkpoint declares a product')
        return receipt
    need(presentation.get('status') == 'reduced' and supplement == set(ABILITY_PRESENTATION_FILES) and
         presentation == pinned(ABILITY_PRESENTATION) | {'status': 'reduced', 'counts': presentation.get('counts'),
             'witnesses': [pinned(name) for name in ABILITY_PRESENTATION_FILES[1:]]},
         'ability presentation receipt output pin mismatch')
    need(canonical(presentation['counts']) == canonical(validate_ability_presentation(
        directory/ABILITY_PRESENTATION, directory/ABILITY_LAYER, match, match_sha256)),
         'ability presentation checkpoint counts mismatch')
    return receipt


def prepared_extra_layers(directory, pins, match, exported, expected):
    """Every recorded extra is written, empty or withheld on its own; a written one must count the same again."""
    if (absent := absent_layer(directory, pins, LAYERS_RECEIPT, match)) is not None:
        return absent
    receipt, match_sha256 = load(directory/LAYERS_RECEIPT), pins['match/match-data.json']['sha256']
    need(receipt.get('schema') == 'mvm-replay-layers-manifest-1' and receipt.get('source_replay_sha256') == match['source_replay_sha256'] and
         receipt.get('source_match_sha256') == match_sha256 and receipt.get('generator_sha256') == expected['build_stream_layers.py'] and
         receipt.get('events', {}).get('rows') == exported['counts']['events'] and
         isinstance(receipt.get('layers'), dict) and receipt['layers'].keys() == EXTRA_FILES.keys(), 'recorded extras receipt identity')
    for name, entry in receipt['layers'].items():
        pin = pins.get(EXTRA_FILES[name][0])
        if entry.get('status') != 'reduced':
            need(entry.get('status') in ('empty', 'withheld') and pin is None, 'recorded extra without data declares a file: ' + name)
            continue
        need(pin is not None and (entry.get('sha256'), entry.get('bytes')) == (pin['sha256'], pin['bytes']) and
             entry.get('counts') == validate_extra(name, directory/pin['path'], match, match_sha256), 'recorded extra differs from its receipt: ' + name)
    return receipt


def validate_cosmetics(path, match):
    """Pack counts of the weapon appearance layer; its players must be the match's own, in order."""
    need(2 <= Path(path).stat().st_size < 32*MIB, 'cosmetics layer byte limit')
    data = load(path)
    roster = [player.get('character_guid') for player in data.get('players', [])]
    need(data.get('schema') == 'mvm-source-cosmetics-1' and data.get('source_replay_sha256') == match['source_replay_sha256'] and
         data.get('duration_ms') == match['duration_ms'] and roster == [player['character_guid'] for player in match['players']],
         'cosmetics layer belongs to another match')
    return {'asset_tuples': len(data['asset_tuples']), 'weapons': len(data['weapons']), 'roster': roster}


def prepared_cosmetics(directory, pins, match, expected):
    if COSMETICS_RECEIPT not in pins:
        return None
    if (absent := absent_layer(directory, pins, COSMETICS_RECEIPT, match)) is not None:
        return absent
    receipt, pin = load(directory/COSMETICS_RECEIPT), pins.get(COSMETICS_LAYER)
    need(pin is not None and receipt.get('source_replay_sha256') == match['source_replay_sha256'] and
         receipt.get('builder', {}).get('sha256') == expected['build_stream_cosmetics.py'] and
         receipt.get('inputs') == {'export_manifest': pins['export/manifest.json']['sha256'], 'match': pins['match/match-data.json']['sha256'],
                                   'weapon_state': pins['weapon/weapon-state-data.json']['sha256']} and
         receipt.get('output') == {'file': 'cosmetic-data.json', 'sha256': pin['sha256'], 'bytes': pin['bytes']}, 'cosmetics receipt differs from its inputs or output')
    validate_cosmetics(directory/COSMETICS_LAYER, match)
    return receipt


def save_prepared(work, destination, codes, request, recipe):
    verify_source(request)
    pending = destination.with_name(destination.name + '-pending-' + uuid.uuid4().hex)
    pending.mkdir(parents=True)
    try:
        inputs = [(work/name, pending/name) for name in ('match', 'weapon', 'recorded-effects', 'movement', 'typed-abilities', 'ability-layer', 'layers', 'cosmetics')
                  if name != 'cosmetics' or (work/name).exists()]
        copies = {'metadata/metadata.json': 'metadata/metadata.json', 'export/manifest.json': 'export/manifest.json',
                  'export/run-result.json': 'export/run-result.json', 'validation.json': 'validate_match.log'}
        size = sum(p.stat().st_size for source, _ in inputs for p in source.rglob('*') if p.is_file())
        size += sum((work/name).stat().st_size for name in copies.values())
        need(size + sum(p.stat().st_size for p in work.rglob('*') if p.is_file()) <= output_limit(request['source_bytes']),
             'prepared match copy would exceed the attempt output limit')
        for source, target in inputs:
            shutil.copytree(source, target)
        for target, source in copies.items():
            (pending/target).parent.mkdir(exist_ok=True)
            shutil.copyfile(work/source, pending/target)
        receipt = dict(schema=PREPARED_SCHEMA, source_sha256=request['source_sha256'], source_bytes=request['source_bytes'],
            producer_tool_version=request['tool_version'], recipe=recipe, recipe_sha256=recipe_digest(recipe),
            agent_codes=codes, files=[dict(path=p.relative_to(pending).as_posix(), sha256=sha(p), bytes=p.stat().st_size)
                                      for p in sorted(pending.rglob('*')) if p.is_file()])
        atomic_json(pending/'prepared-match.json', receipt)
        verified = verify_prepared(pending, request, recipe)
        verify_source(request)
        with cache_write_lock(destination.with_suffix('.lock')):
            rejected = None
            if destination.exists():
                try:
                    return verify_prepared(destination, request, recipe)
                except (OSError, ValueError, KeyError, TypeError, AttributeError):
                    rejected = destination.with_name(destination.name + '-rejected-' + uuid.uuid4().hex)
                    os.replace(destination, rejected)
            try:
                os.rename(pending, destination)
            except BaseException:
                if rejected is not None:
                    os.replace(rejected, destination)
                raise
            # Best-effort GC of superseded checkpoints for the same replay SHA.
            try:
                for sibling in destination.parent.iterdir():
                    if sibling == destination or '-pending-' in sibling.name:
                        continue
                    if sibling.is_dir() and (sibling.name.startswith('prep-v2-') or re.fullmatch('[0-9a-f]{64}', sibling.name)):
                        shutil.rmtree(sibling, ignore_errors=True)
                        sibling.with_suffix('.lock').unlink(missing_ok=True)
            except OSError:
                pass
            return verified
    finally:
        if pending.exists():
            shutil.rmtree(pending)


def build_checkpoint(runner, prepared, root, bundle, decoder, python, request, recipe, result):
    work = runner.work

    size = request['source_bytes']

    def script(stage, name, arguments, timeout=120):
        return runner.run(stage, [python, '-B', '-E', '-S', '-X', 'pycache_prefix=' + str(work/'tmp'), bundle/name, *arguments],
                          timeout=timeout, memory=reducer_memory(size))

    disk = output_limit(size) + 128*MIB
    need(shutil.disk_usage(root).free >= disk, 'waiting_for_resources: this replay needs ' + str(disk//MIB) + ' MiB of free disk space')
    runner.run('metadata', [decoder, 'metadata', request['source_file'], work/'metadata', 'default'], memory=decode_memory(size))
    metadata=load(work/'metadata/metadata.json')
    need(metadata['source_sha256']==request['source_sha256'] and metadata['source_size_bytes']==request['source_bytes'],'metadata source identity mismatch')
    candidates = [None]
    if metadata.get('full_parse_support_status')!='Supported':
        candidates = metadata.get('untested_candidates') or []
        result.update(unsupported_reason=metadata.get('full_parse_unsupported_reason'))
        if not candidates:
            raise version_refusal(metadata)
    package, code = map_identity(metadata)
    result.update(map_codename=code, map_package=package, replay_build=metadata['replay_build'])
    for candidate in candidates:
        try:
            runner.run('decode',[decoder,'export',request['source_file'],work/'export','default',*(['as='+candidate] if candidate else [])],
                       timeout=decode_seconds(size),memory=decode_memory(size))
            exported = verify_export(work/'export', request)
            break
        except ValueError as error:
            # A wrong payload transform stops on the first field it cannot read. Resource and time stops are not an answer about the version.
            if candidate is None or not about_version(error):
                raise
            if (work/'export').exists():
                shutil.rmtree(work/'export')
    else:
        raise version_refusal(metadata)
    stand_in_version(metadata, load(work/'export/run-result.json'))
    try:
        return build_products(runner, script, prepared, root, metadata, exported, request, recipe, result)
    except ValueError as error:
        # The other layers check the match itself. If one refuses a trial read, the version is the reason.
        if candidates == [None] or not about_version(error):
            raise
        raise version_refusal(metadata) from error


def build_products(runner, script, prepared, root, metadata, exported, request, recipe, result):
    work = runner.work
    need(exported['replay_build'] == metadata['replay_build'], 'decoder replay build differs from header')
    verify_source(request)
    result.update(parser_completed=True,parser_diagnostics=0)
    script('envelope','envelope_events.py',[request['source_file'],work/'envelope','--root',root])
    compact_events = work/'tmp/events-compact.ndjson'
    script('build_match','build_stream_match.py',['--export',work/'export','--vrf',request['source_file'],
           '--envelope-events',work/'envelope/events.ndjson','--out',work/'match','--compact-events',compact_events],timeout=300)
    verify_desktop_sizes(work/'match')
    match=load(work/'match/match-data.json')
    codes=sorted({p['agent_codename'] for p in match['players']})
    inputs = ['--export', work/'export', '--match', work/'match/match-data.json', '--out']
    has_cosmetics = any(pin['path'] == 'build_stream_cosmetics.py' for pin in recipe['files'])
    def optional(stage, name, folder, *arguments):
        """The match opens without this layer. Only a cancel, a changed file or a PC short of resources still stops the import."""
        try:
            script(stage, name, [*inputs, work/folder, *arguments], timeout=180)
        except ValueError as error:
            if re.match('waiting_for_resources|source changed|preparation exceeded', str(error)):
                raise
            write_absent_layer(work/folder, match, name, 'This layer could not be built for this replay; the rest of the match is complete.')
    def run_validate():
        script('validate_match','validate_stream_match.py',[work/'match','--root',root],timeout=180)
        validation=load(work/'validate_match.log')
        need(validation.get('status')=='passed' and validation.get('source_sha256')==request['source_sha256'],'match validator did not pass source identity')
    def run_weapon_and_cosmetics():
        script('build_weapon_state','build_stream_weapon_state.py',['--export',work/'export','--match',
            work/'match/match-data.json','--out',work/'weapon','--repo-root',root],timeout=180)
        if has_cosmetics:
            optional('build_cosmetics', 'build_stream_cosmetics.py', 'cosmetics', '--weapon-state', work/'weapon/weapon-state-data.json')
    tasks = [
        run_validate,
        run_weapon_and_cosmetics,
        lambda: optional('build_recorded_effects', 'build_stream_recorded_effects.py', 'recorded-effects'),
        lambda: optional('build_movement_state', 'build_stream_movement_state.py', 'movement', '--root', root),
        lambda: optional('build_typed_abilities', 'build_stream_abilities.py', 'typed-abilities'),
        lambda: optional('build_ability_layer', 'build_stream_abilities_layer.py', 'ability-layer'),
        lambda: optional('build_layers', 'build_stream_layers.py', 'layers'),
    ]
    stage_order = {name: i for i, name in enumerate((
        'validate_match', 'build_weapon_state', 'build_recorded_effects', 'build_movement_state',
        'build_typed_abilities', 'build_ability_layer', 'build_layers', 'build_cosmetics'))}
    stage_mark = len(runner.stages)
    workers = min(6, max(1, (os.cpu_count() or 2) // 2))
    try:
        if workers == 1:
            for task in tasks:
                task()
        else:
            with ThreadPoolExecutor(max_workers=workers) as pool:
                futures = [pool.submit(task) for task in tasks]
                try:
                    for future in as_completed(futures):
                        future.result()
                except BaseException:
                    runner.stop()
                    for future in futures:
                        future.cancel()
                    raise
    finally:
        for temp_compact in (compact_events, compact_events.with_suffix(compact_events.suffix + '.json')):
            try:
                temp_compact.unlink(missing_ok=True)
            except OSError:
                pass
    runner.stages[stage_mark:] = sorted(runner.stages[stage_mark:], key=lambda entry: stage_order.get(entry['stage'], 99))
    verify_desktop_sizes(work/'match',work/'weapon/weapon-state-data.json')
    receipt = save_prepared(work, prepared, codes, request, recipe)
    runner.additional_output_bytes=sum(pin['bytes'] for pin in receipt['files'])+(prepared/'prepared-match.json').stat().st_size
    return receipt
