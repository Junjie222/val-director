"""Source evidence for a lamp's baked contribution; never infer Mobility from a missing property."""
import hashlib
import json
import re
from pathlib import Path


def _read(path, cap=128 << 20):
    path = Path(path)
    if not 2 <= path.stat().st_size <= cap:
        raise ValueError('bounded source JSON required')
    data = path.read_bytes()
    if len(data) > cap:
        raise ValueError('source JSON grew')
    return json.loads(data), hashlib.sha256(data).hexdigest(), len(data)


def lamp_bake_evidence(out, map_path, level, component_file, component_sha):
    result = dict(verified=False, status='unverified', mobility=None,
                  cooked_file=str(component_file), cooked_sha256=component_sha)
    try:
        obj, digest, _ = _read(component_file, 1 << 20)
        if digest != component_sha:
            raise ValueError('component pin changed')
        props = obj.get('Properties') or {}
        mobility = props.get('Mobility')
        result['mobility'] = mobility
        if mobility == 'EComponentMobility::Static':
            return dict(result, verified=True, status='explicit_static', basis='Native cooked Mobility is explicitly Static.')
        if mobility not in (None, 'EComponentMobility::Stationary'):
            raise ValueError('explicit mobility does not establish baked coverage')
        guid = props.get('LightGuid')
        if not isinstance(guid, str) or not re.fullmatch('[0-9A-Fa-f-]{32,36}', guid):
            raise ValueError('exact native LightGuid required')
        key = guid.replace('-', '').upper()
        if not re.fullmatch('[0-9A-F]{32}', key):
            raise ValueError('invalid LightGuid')
        folder = (Path(out) / 'builtdata').resolve()
        source, source_sha, _ = _read(folder / 'builtdata.json', 32 << 20)
        a, s = source['Archives'], source['Safety']
        if (source['Schema'] != 'mapkit-builtdata/1' or source['Map'] != map_path or source['ExitCode'] != 0 or
                source['Counts']['Errors'] != 0 or a.get('Fatal') or a.get('Refused') or a['PakFilesRegistered'] != 0 or
                not a['Containers'] or not all(c['UnchangedAfterRun'] for c in a['Containers']) or
                not s['OriginalsOpenedReadOnly'] or not s['GameProcessAbsentAtStart'] or
                not s['GameProcessAbsentAtEnd'] or s['KeysUsed'] != 0):
            raise ValueError('native BuiltData source did not pass')
        levels = [l for l in source['Levels'] if l['Level'] == level]
        if len(levels) != 1:
            raise ValueError('own level registry required')
        pin = levels[0]['Registry']['Written']
        rel = Path(pin['File'])
        if rel.is_absolute() or '..' in rel.parts:
            raise ValueError('registry path escaped source')
        registry = (folder / rel).resolve()
        if not registry.is_relative_to(folder):
            raise ValueError('registry escaped source')
        for p in (registry, *registry.parents):
            if p == folder:
                break
            if p.is_symlink() or p.is_junction():
                raise ValueError('registry reparse point refused')
        doc, reg_sha, reg_bytes = _read(registry)
        if reg_sha != pin['Sha256'] or reg_bytes != pin['Bytes']:
            raise ValueError('registry pin changed')
        entries = [(k, v) for k, v in (doc.get('LightBuildData') or {}).items()
                   if k.replace('-', '').upper() == key]
        if len(entries) != 1:
            raise ValueError('exact LightGuid absent or ambiguous in own registry')
        registry_key, entry = entries[0]
        depth = entry['DepthMap']
        x, y, samples, channel = depth['ShadowMapSizeX'], depth['ShadowMapSizeY'], depth['DepthSamples'], entry['ShadowMapChannel']
        if (type(channel) is not int or not 0 <= channel <= 3 or type(x) is not int or type(y) is not int or
                not 1 <= x <= 8192 or not 1 <= y <= 8192 or len(samples) != x * y):
            raise ValueError('native baked shadow evidence incomplete')
        return dict(result, verified=True, status='native_baked_shadow', light_guid=guid,
                    registry_file=str(registry), registry_sha256=reg_sha,
                    registry_pointer='/LightBuildData/' + registry_key.replace('~', '~0').replace('/', '~1'),
                    builtdata_file=str(folder / 'builtdata.json'), builtdata_sha256=source_sha,
                    shadow_map_channel=channel, depth_size=[x, y], depth_samples=len(samples),
                    basis='Exact native LightGuid in its own level registry has a baked shadow channel and depth samples. '
                          'Mobility remains as cooked, including unknown; no Static default is inferred.')
    except (OSError, ValueError, KeyError, TypeError, AttributeError) as e:
        result['reason'] = str(e)
        return result
