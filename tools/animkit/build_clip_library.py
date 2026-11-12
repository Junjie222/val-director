"""Packs one finished animation export (AnimationAssetExport) into the clip library the app reads.

  build_clip_library.py <export-dir> <new-out-dir>

Writes four new files:
  clips-library.bin      header + float32 [frame][bone][qx,qy,qz,qw,tx,ty,tz,sx,sy,sz] blocks (bone-local, centimetres, Z-up)
  clips-library.json     index: skeleton, per-clip facts, offsets and bone masks, blend spaces, montages
  library-manifest.json  the two files above with their hashes; the app reads the library through it
  clips-validation.json  what was checked, and every problem found

Standard library only. It reads no game files, decodes no animation graph, chooses no clips and makes up no tracks: the values
are the export's converted local poses, byte for byte. It exits 1 when a check fails."""
import hashlib, json, math, struct, sys
from array import array
from pathlib import Path

MAGIC = b'MVMCLIPS'; VERSION = 1; HEADER = 32; FLOATS = 10; ALIGN = 16
IDENTITY = (0.0, 0.0, 0.0, 1.0)


def sha(path): return hashlib.sha256(Path(path).read_bytes()).hexdigest()
def load(path): return json.loads(Path(path).read_text(encoding='utf-8-sig'))
def r6(x): return None if x is None else round(float(x), 6)
def mask(bits): return ''.join('1' if b else '0' for b in bits)


def package_of(object_path):
    """/Game/A/B.B -> ShooterGame/Content/A/B"""
    if not object_path: return None
    p = object_path.split(':')[0]
    if '.' in p.rsplit('/', 1)[-1]: p = p[:p.rfind('.')]
    return 'ShooterGame/Content/' + p[len('/Game/'):] if p.startswith('/Game/') else p


def angle(a, b):
    na = math.sqrt(sum(x * x for x in a)); nb = math.sqrt(sum(x * x for x in b))
    if na == 0 or nb == 0: return 180.0
    return math.degrees(2 * math.acos(min(1.0, abs(sum(x * y for x, y in zip(a, b))) / (na * nb))))


def walk(node, found, tags, tag, role):
    """Collects every exported sequence record below one job item, with the roles it was reached by."""
    if isinstance(node, dict):
        if 'Sequence' in node:
            tags.setdefault(node['Sequence'], set()).add(tag); found.setdefault(node['Sequence'], []).append((role, node))
        for key, value in node.items():
            walk(value, found, tags, tag, {'SampleExports': 'blendspace-sample', 'Segments': 'montage-segment', 'RefPoseExports': 'additive-ref-pose'}.get(key, role))
    elif isinstance(node, list):
        for value in node: walk(value, found, tags, tag, role)


def build(export, out):
    export = Path(export).resolve(); out = Path(out).resolve()
    if out.exists(): raise FileExistsError(f'{out} already exists; choose a new folder')
    results_path = export / 'export-results.json'; results = load(results_path)
    if results.get('Schema') != 'mvm-animation-export-1' or results.get('JobSchema') != 'animation-export-job/1': raise ValueError('Not a finished animation export.')
    if results['Failed']: raise ValueError('The export recorded failures; fix or rerun it first.')
    hashes = {o['Path']: o['Sha256'] for o in results['Outputs']}
    found, tags = {}, {}
    for item in results['Items']: walk(item, found, tags, item.get('Tag') or '', 'sequence')
    records = {key: next((node for _, node in rows if 'File' in node), None) for key, rows in found.items()}
    records = {key: node for key, node in records.items() if node}
    roles = {key: sorted({role for role, _ in found[key]}) for key in records}
    skeleton_file = results['Skeleton']['File']; sk = load(export / skeleton_file)
    bones = sk['Bones']; nb = len(bones); names = [b['Name'] for b in bones]; parents = [b['ParentIndex'] for b in bones]
    retarget = sk['BoneTranslationRetargeting']
    bind = [(tuple(b['RotationUEQuat']), tuple(b['TranslationUECm']), tuple(b['Scale3D'])) for b in bones]
    ancestors = []
    for i in range(nb):
        chain, j = [], i
        while j >= 0: chain.append(j); j = parents[j]
        ancestors.append(chain)
    # Inside an additive clip the converter gives a base bone without reference-pose keys an identity rotation (and a zero
    # translation where the bone takes its translation from the animation). That only matters where the bind pose differs.
    bind_rotated = [angle(bind[i][0], IDENTITY) > 1e-3 for i in range(nb)]
    bind_offset = [retarget[i] == 'Animation' and math.sqrt(sum(x * x for x in bind[i][1])) > 1e-3 for i in range(nb)]
    keys = sorted(records); index_of = {key: i for i, key in enumerate(keys)}
    totals, problems = {}, []

    def check(name, ok, subject):
        totals.setdefault(name, [0, 0]); totals[name][0] += 1
        if ok: totals[name][1] += 1
        else: problems.append({'check': name, 'subject': subject})

    documents = {}
    def document(key):
        if key not in documents: documents[key] = load(export / records[key]['File'])
        return documents[key]

    blob = bytearray(HEADER); clips = []; stride = nb * FLOATS
    for ci, key in enumerate(keys):
        rel = records[key]['File']; d = document(key); frames_file = d['Frames']['File']
        raw = (export / frames_file).read_bytes(); raw_sha = hashlib.sha256(raw).hexdigest()
        check('files_match_export_record', hashes.get(rel) == sha(export / rel) and hashes.get(frames_file) == raw_sha == d['Frames']['Sha256'], key)
        n = d['NumFrames']; fps = d['FramesPerSecond']; length = d['SequenceLength']
        check('source_path_matches_record', d['SourcePath'] == key + '.uasset' and d['Name'] == key.rsplit('/', 1)[-1], key)
        check('bone_table_matches_skeleton', d['SkeletonBones'] == nb and [(b['Index'], b['Name'], b['ParentIndex']) for b in d['Bones']] == [(i, names[i], parents[i]) for i in range(nb)], key)
        check('frame_block_size', 1 <= n <= 8192 and n == records[key]['NumFrames'] and len(raw) == n * stride * 4, key)
        check('rate_and_length_positive_finite', math.isfinite(fps) and fps > 0 and math.isfinite(length) and length > 0, key)
        if len(raw) != n * stride * 4: continue
        values = array('f'); values.frombytes(raw)
        if sys.byteorder != 'little': values.byteswap()
        keyed = [b['SourceTrackPresent'] is True for b in d['Bones']]
        finite = all(math.isfinite(x) for x in values); deviation = 0.0; low = math.inf; degenerate = [False] * nb
        for at in range(0, len(values), FLOATS):
            j = (at // FLOATS) % nb
            qn = math.sqrt(values[at] ** 2 + values[at + 1] ** 2 + values[at + 2] ** 2 + values[at + 3] ** 2)
            sx, sy, sz = values[at + 7], values[at + 8], values[at + 9]
            if qn < 0.5 or max(abs(sx), abs(sy), abs(sz)) < 1e-6: degenerate[j] = True  # a zero quaternion or all-zero scale is not a pose
            else: deviation = max(deviation, abs(qn - 1))
            low = min(low, sx, sy, sz)
        check('all_values_finite', finite, key); check('scale_not_negative', low >= 0, key)
        check('quaternions_unit_within_1e-2', deviation < 1e-2, key)
        while len(blob) % ALIGN: blob += b'\0'
        offset = len(blob); blob += raw

        def sample(frame, bone): at = (frame * nb + bone) * FLOATS; return values[at:at + 4], values[at + 4:at + 7]
        def travel(bone):
            q0, t0 = sample(0, bone); q1, t1 = sample(n - 1, bone)
            return {'bone': names[bone], 'firstToLastTranslationCm': [r6(b - a) for a, b in zip(t0, t1)],
                    'maxTranslationFromFirstCm': r6(max(math.dist(sample(f, bone)[1], t0) for f in range(n))), 'firstToLastRotationDeg': r6(angle(q0, q1))}
        additive = d['IsAdditive']; kind = d['AdditiveAnimType']; ref_key = package_of(d['RefPoseSeq']); ref_index = index_of.get(ref_key) if ref_key else None
        unreliable = [False] * nb; ref_keyed = None
        if additive:
            check('additive_reference_pose_is_in_the_library', ref_index is not None, key)
            if ref_index is not None:
                ref_keyed = [b['SourceTrackPresent'] is True for b in document(ref_key)['Bones']]
                bad_rotation = [not ref_keyed[i] and bind_rotated[i] for i in range(nb)]
                bad_translation = [not ref_keyed[i] and bind_offset[i] for i in range(nb)]
                if kind == 'AAT_RotationOffsetMeshSpace':  # mesh-space accumulation runs through every ancestor's base rotation
                    unreliable = [bad_translation[i] or any(bad_rotation[a] for a in ancestors[i]) for i in range(nb)]
                else:
                    unreliable = [bad_translation[i] or bad_rotation[i] for i in range(nb)]
            unreliable = [u or g for u, g in zip(unreliable, degenerate)]
        clips.append({
            'index': ci, 'name': d['Name'], 'sourcePath': d['SourcePath'], 'sourceJson': rel, 'sourceJsonSha256': hashes.get(rel),
            'jobTags': sorted(tags.get(key, [])), 'roles': roles[key],
            'frameCount': n, 'sequenceLengthSeconds': length, 'keyRateHz': (n - 1) / length if n > 1 else 0.0, 'keyIntervalSeconds': length / (n - 1) if n > 1 else 0.0,
            'converterFramesPerSecond': fps, 'rateScale': d['RateScale'], 'interpolation': d['Interpolation'],
            'enableRootMotion': d['EnableRootMotion'], 'rootTracks': [travel(0), travel(1)] if nb > 1 else [travel(0)],
            'isAdditive': additive, 'additiveAnimType': kind, 'refPoseType': d['RefPoseType'], 'refPoseSeq': d['RefPoseSeq'],
            'refPoseClipIndex': ref_index, 'refFrameIndex': d['RefFrameIndex'], 'retargetSource': d['RetargetSource'],
            'keyedBones': mask(keyed), 'keyedBoneCount': sum(keyed), 'refKeyedBones': mask(ref_keyed) if ref_keyed else None,
            'additiveUnreliableBones': mask(unreliable) if additive else None, 'additiveUnreliableBoneCount': sum(unreliable) if additive else 0,
            'degenerateBones': mask(degenerate) if any(degenerate) else None, 'converterDegenerate': any(degenerate),
            'notifies': [{'name': x['Name'], 'timeSeconds': r6(x['TimeSeconds']), 'durationSeconds': r6(x['Duration'])} for x in d['Notifies']],
            'byteOffset': offset, 'byteLength': len(raw),
        })
        if not additive: documents.pop(key, None)
    if len(clips) != len(keys): problems.append({'check': 'every_clip_packed', 'subject': 'all'})
    struct.pack_into('<8sIIIIII', blob, 0, MAGIC, VERSION, HEADER, nb, len(clips), FLOATS, 0)

    blend_spaces, montages, unresolved = [], [], []
    def clip_index(object_path, owner):
        found_index = index_of.get(package_of(object_path))
        if found_index is None: unresolved.append({'owner': owner, 'animation': object_path})
        return found_index
    for item in results['Items']:
        if 'Summary' not in item: continue
        s = load(export / item['Summary'])
        if item.get('AssetType') == 'BlendSpace':
            blend_spaces.append({'name': s['Name'], 'sourcePath': s['SourcePath'], 'class': s['Class'], 'jobTag': item.get('Tag'), 'animLength': s['AnimLength'],
                                 'parameters': [{'name': p['DisplayName'], 'min': p['Min'], 'max': p['Max'], 'gridNum': p['GridNum'], 'snapToGrid': p['bSnapToGrid'], 'wrapInput': p['bWrapInput']} for p in s['BlendParameters']],
                                 'samples': [{'clipIndex': clip_index(x['Animation'], s['SourcePath']), 'animation': x['Animation'], 'value': x['SampleValue'], 'rateScale': x['RateScale']} for x in s['Samples']]})
        elif item.get('AssetType') == 'AnimMontage':
            native = {}
            if item.get('Raw'):  # the montage's own serialized properties (blend in and out, sections, slots), unchanged
                properties = load(export / item['Raw']).get('Properties')
                check('montage_properties_file_matches_export_record', hashes.get(item['Raw']) == sha(export / item['Raw']) and isinstance(properties, dict), s['SourcePath'])
                if isinstance(properties, dict): native = {'nativeMontageProperties': properties, 'sourcePropertiesFile': item['Raw'], 'sourcePropertiesSha256': hashes.get(item['Raw'])}
            montages.append({**native, 'name': s['Name'], 'sourcePath': s['SourcePath'], 'jobTag': item.get('Tag'), 'lengthSeconds': s['LengthSeconds'], 'rateScale': s['RateScale'],
                             'slots': [{'slot': slot['Slot'], 'segments': [{'clipIndex': clip_index(g['Animation'], s['SourcePath']), 'animation': g['Animation'], 'startPos': g['StartPos'], 'animStartTime': g['AnimStartTime'],
                                                                           'animEndTime': g['AnimEndTime'], 'playRate': g['AnimPlayRate'], 'loopingCount': g['LoopingCount']} for g in slot['Segments']]} for slot in s['Slots']],
                             'sections': [{'name': c['Name'], 'next': c['Next'], 'timeSeconds': c['TimeSeconds']} for c in s['CompositeSections']],
                             'notifies': [{'name': x['Name'], 'timeSeconds': r6(x['TimeSeconds']), 'durationSeconds': r6(x['Duration'])} for x in s['Notifies']]})
    blend_spaces.sort(key=lambda b: b['sourcePath']); montages.sort(key=lambda m: m['sourcePath'])

    out.mkdir(parents=True)
    (out / 'clips-library.bin').write_bytes(bytes(blob)); bin_sha = sha(out / 'clips-library.bin')
    index = {
        'schema': 'mvm-clip-library/1', 'name': 'core-3p-clips',
        'binary': {'file': 'clips-library.bin', 'bytes': len(blob), 'sha256': bin_sha, 'magic': MAGIC.decode(), 'version': VERSION, 'headerBytes': HEADER,
                   'header': '<8s magic, u32 version, u32 headerBytes, u32 boneCount, u32 clipCount, u32 floatsPerSample, u32 reserved> little-endian',
                   'blockLayout': 'per clip at byteOffset: float32 LE [frameCount][boneCount][qx,qy,qz,qw,tx,ty,tz,sx,sy,sz]; blocks 16-byte aligned, ordered by clip index',
                   'floatsPerSample': FLOATS},
        'space': {'units': 'Bone-local space: centimetres, left-handed Z-up; quaternion X,Y,Z,W', 'toGltf': 'q=(x,z,y,-w); t=(tx,tz,ty)*0.01 m; s=(sx,sz,sy)'},
        'source': {'exportResultsSha256': sha(results_path), 'toolSha256': results['ToolSha256'], 'readerSha256': results['ReaderSha256'], 'converterSha256': results['ConverterSha256'],
                   'mappingSha256': results['MappingSha256'], 'jobSha256': results['JobSha256'], 'containers': results['Containers']},
        'labels': {
            'values': 'Converted local poses as exported, stored as the same float32 values.',
            'rate': 'keyRateHz = (frameCount-1)/sequenceLength: frame k is at k*keyIntervalSeconds. converterFramesPerSecond = frameCount/sequenceLength is kept for traceability only.',
            'additive': 'Additive clips are stored as absolute poses (the additive accumulated onto its reference frame). Bones flagged in additiveUnreliableBones depend on base bones without keys in the reference pose and are not usable as absolute pose. Raw additive deltas are not in this library.',
            'degenerate': 'degenerateBones marks bones whose samples are a zero quaternion or all-zero scale; never sample them.',
            'translationRetargeting': "Per-bone translation retargeting is not applied to plain clips: keyed bones in 'Skeleton' mode carry the animation's own translation.",
            'selection': 'Clip choice, phase, blend weights, layering masks and the animation graph are not decoded; any use of these clips for recorded players is an inference.',
        },
        'skeleton': {'name': sk['Name'], 'object': sk['Object'], 'guid': sk['Guid'], 'infoSha256': sha(export / skeleton_file), 'boneCount': nb,
                     'bones': [{'index': i, 'name': names[i], 'parent': parents[i], 'translationRetargeting': retarget[i],
                                'bindRotationUEQuat': list(bind[i][0]), 'bindTranslationUECm': list(bind[i][1]), 'bindScale': list(bind[i][2])} for i in range(nb)],
                     'sockets': sk['Sockets']},
        'clipCount': len(clips), 'totalFrames': sum(c['frameCount'] for c in clips), 'clips': clips, 'blendSpaces': blend_spaces, 'montages': montages,
    }
    def dump(name, value): (out / name).write_text(json.dumps(value, indent=1, ensure_ascii=True) + '\n', encoding='utf-8', newline='\n')
    dump('clips-library.json', index)
    dump('library-manifest.json', {'schema': 'mvm-body-library-1', 'clips_json': {'file': 'clips-library.json', 'sha256': sha(out / 'clips-library.json')},
                                   'clips_bin': {'file': 'clips-library.bin', 'sha256': bin_sha}})
    back = (out / 'clips-library.bin').read_bytes()
    readback = struct.unpack_from('<8sIIIIII', back, 0) == (MAGIC, VERSION, HEADER, nb, len(clips), FLOATS, 0) and all(
        hashlib.sha256(back[c['byteOffset']:c['byteOffset'] + c['byteLength']]).hexdigest() == load(export / c['sourceJson'])['Frames']['Sha256'] for c in clips)
    skipped = {}
    for item in results['Items']:
        if 'Skipped' in item: skipped[item['Skipped']] = skipped.get(item['Skipped'], 0) + 1
    validation = {
        'scope': 'Checks of one animation export (files, frames, rate, bone table, values) and of the packed library read back. No judgement of animation quality or of the animation graph.',
        'passed': not problems and readback, 'checks': {name: {'passed': v[1], 'of': v[0]} for name, v in sorted(totals.items())}, 'problems': problems, 'readback': readback,
        'counts': {'clips': len(clips), 'frames': index['totalFrames'], 'additive': sum(c['isAdditive'] for c in clips), 'withDegenerateBones': sum(c['converterDegenerate'] for c in clips),
                   'blendSpaces': len(blend_spaces), 'montages': len(montages), 'jobItems': len(results['Items']), 'jobItemsSkipped': skipped},
        'referencesOutsideTheLibrary': unresolved,
    }
    dump('clips-validation.json', validation)
    return validation


def main(argv=None):
    argv = sys.argv[1:] if argv is None else argv
    if len(argv) != 2: raise SystemExit(__doc__)
    try: validation = build(argv[0], argv[1])
    except (FileExistsError, ValueError) as error: raise SystemExit(str(error))
    print(json.dumps({'passed': validation['passed'], **validation['counts'], 'problems': len(validation['problems']), 'referencesOutsideTheLibrary': len(validation['referencesOutsideTheLibrary'])}))
    if not validation['passed']: raise SystemExit(1)


if __name__ == '__main__':
    main()
