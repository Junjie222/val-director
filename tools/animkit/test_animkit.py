"""Tests for the animation kit's job rules and library packer. Synthetic data only; no game files are read."""
import hashlib, json, struct, sys, tempfile, unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import animkit, build_clip_library

C = 'ShooterGame/Content/'
ROTATED = [0.0, 0.0, 0.70710678, 0.70710678]


def sha(data): return hashlib.sha256(data).hexdigest()


def make_export(root, tamper=False):
    """A three-bone skeleton with a plain clip, a one-frame reference pose keyed on the root only, and an additive clip on it."""
    root.mkdir(parents=True); outputs = []
    def put(rel, data):
        path = root / rel; path.parent.mkdir(parents=True, exist_ok=True); path.write_bytes(data); outputs.append({'Path': rel, 'Bytes': len(data), 'Sha256': sha(data)})
    names = ['Root', 'Hip', 'Hand']; parents = [-1, 0, 1]
    bones = [{'Index': i, 'Name': names[i], 'ParentIndex': parents[i], 'RotationUEQuat': [0, 0, 0, 1] if i != 1 else ROTATED, 'TranslationUECm': [0, 0, 10.0 * i], 'Scale3D': [1, 1, 1]} for i in range(3)]
    skeleton = {'SourcePackage': C + 'Characters/_Core/3P/Models/Core_Skeleton', 'Name': 'Core_Skeleton', 'Object': '/Game/Characters/_Core/3P/Models/Core_Skeleton.Core_Skeleton',
                'BoneCount': 3, 'Guid': 'G', 'Bones': bones, 'BoneTranslationRetargeting': ['Animation', 'Animation', 'Skeleton'], 'Sockets': []}
    put('info/skeleton.json', json.dumps(skeleton).encode())
    def clip(name, frames, keyed, additive=None):
        rel = C + 'Characters/_Core/3P/Anims/' + name
        block = b''.join(struct.pack('<10f', 0, 0, 0, 1, f, 0, 10.0 * b, 1, 1, 1) for f in range(frames) for b in range(3))
        put('anims/' + rel + '.f32', block)
        document = {'SourcePath': rel + '.uasset', 'Name': name, 'NumFrames': frames, 'FramesPerSecond': frames / 1.0, 'IsAdditive': bool(additive),
                    'AdditiveAnimType': 'AAT_LocalSpaceBase' if additive else 'AAT_None', 'RefPoseType': 'ABPT_AnimFrame' if additive else 'ABPT_None',
                    'RefPoseSeq': '/Game/Characters/_Core/3P/Anims/' + additive + '.' + additive if additive else None, 'RefFrameIndex': 0, 'RateScale': 1.0, 'SequenceLength': 1.0,
                    'Interpolation': 'Linear', 'RetargetSource': 'None', 'EnableRootMotion': False, 'SkeletonPath': skeleton['Object'], 'SkeletonBones': 3, 'Notifies': [],
                    'Bones': [{'Index': i, 'Name': names[i], 'ParentIndex': parents[i], 'SourceTrackPresent': i in keyed} for i in range(3)],
                    'Frames': {'File': 'anims/' + rel + '.f32', 'Bytes': len(block), 'Sha256': sha(block)}}
        put('anims/' + rel + '.json', json.dumps(document).encode())
        return {'Sequence': rel, 'File': 'anims/' + rel + '.json', 'NumFrames': frames}
    run = clip('Run', 3, {0, 1, 2}); ref = clip('Ref', 1, {0}); add = clip('Add', 2, {1, 2}, additive='Ref')
    summary = {'SourcePath': C + 'Characters/_Core/3P/Anims/Run_Montage.uasset', 'Name': 'Run_Montage', 'LengthSeconds': 1.0, 'RateScale': 1.0,
               'Slots': [{'Slot': 'Full', 'Segments': [{'Animation': '/Game/Characters/_Core/3P/Anims/Run.Run', 'StartPos': 0, 'AnimStartTime': 0, 'AnimEndTime': 1, 'AnimPlayRate': 1, 'LoopingCount': 1},
                                                      {'Animation': '/Game/Elsewhere/Gone.Gone', 'StartPos': 1, 'AnimStartTime': 0, 'AnimEndTime': 1, 'AnimPlayRate': 1, 'LoopingCount': 1}]}],
               'CompositeSections': [], 'Notifies': []}
    put('anims/montage.json', json.dumps(summary).encode())
    put('metadata/montage.raw.json', json.dumps({'Type': 'AnimMontage', 'Properties': {'BlendIn': {'BlendTime': 0.25}}}).encode())
    items = [{'Path': run['Sequence'] + '.uasset', 'Tag': 'core', 'AssetType': 'AnimSequence', 'Export': run, 'Passed': True},
             {'Path': add['Sequence'] + '.uasset', 'Tag': 'core', 'AssetType': 'AnimSequence', 'Export': add, 'RefPoseExports': [{'RefPoseOf': add['Sequence'], 'Export': ref}], 'Passed': True},
             {'Path': summary['SourcePath'], 'Tag': 'core', 'AssetType': 'AnimMontage', 'Summary': 'anims/montage.json', 'Raw': 'metadata/montage.raw.json', 'Segments': [{'Sequence': run['Sequence'], 'Duplicate': True}], 'Passed': True},
             {'Path': C + 'Equippables/Guns/Rifles/AK/S0/3P/Models/Gun.uasset', 'Tag': 'weapon:AK', 'Skipped': 'no animation asset', 'Passed': True}]
    if tamper: (root / run['File'].replace('.json', '.f32')).write_bytes(b'\0' * 360)
    results = {'Schema': 'mvm-animation-export-1', 'JobSchema': 'animation-export-job/1', 'JobSha256': 'j', 'MappingSha256': 'm', 'ToolSha256': 't', 'ReaderSha256': 'r', 'ConverterSha256': 'c',
               'Containers': [], 'Failed': False, 'Skeleton': {'File': 'info/skeleton.json'}, 'Items': items, 'Outputs': outputs}
    (root / 'export-results.json').write_text(json.dumps(results), encoding='utf-8')
    return root


class JobRules(unittest.TestCase):
    def test_chooses_by_folder_and_tags_by_weapon(self):
        paths = [C + 'Characters/_Core/3P/Models/Core_Skeleton.uasset', C + 'Characters/_Core/3P/Anims/TP_Core_RunN_LB.uasset', C + 'Characters/_Core/3P/Anims/Rifle/Rifle_Fire.uasset',
                 C + 'Characters/_Core/Death/3P/Anims/TP_Core_Death_01.uasset', C + 'Characters/_Core/1P/Anims/FP_Core_Run.uasset',
                 C + 'Characters/Smonk/S0/Ability_X/3P/Anims/TP_Smonk_S0_X_Death_Montage.uasset', C + 'Characters/Smonk/S0/Ability_X/3P/Anims/TP_Smonk_S0_X_Cast.uasset',
                 C + 'Characters/Smonk/S0/Ability_X/1P/Anims/FP_Smonk_S0_X_Death.uasset',
                 C + 'Equippables/Melee/S0/3P/Anims/TP_Core_Melee_S0_Idle_UB.uasset', C + 'Equippables/Guns/Rifles/AK/S0/3P/Anims/TP_Core_AK_S0_Fire.uasset',
                 C + 'Equippables/Bomb/S0/3P/Anims/TP_Core_Bomb_S0_Activate_UB.uasset', C + 'Equippables/Bomb/S0/3P/Anims/EQTP_Core_Bomb_S0_Activate.uasset', C + 'Equippables/Bomb/S0/1P/Anims/FP_Core_Bomb_S0_Activate.uasset',
                 C + 'Equippables/Totems/Toy/3P/Anims/TP_Core_Totems_Toy_Idle_UB.uasset', C + 'Equippables/Totems/Toy/Anims/FP_Core_Totems_Toy_Idle.uasset',
                 C + 'Equippables/Guns/Rifles/AK/Skin9/3P/Anims/TP_Core_AK_Skin9_Fire.uasset', C + 'Equippables/Guns/Rifles/AK/S0/1P/Anims/FP_AK_Fire.uasset', 'Engine/Content/X.uasset']
        job = animkit.export_job(paths)
        self.assertEqual(job['schema'], 'animation-export-job/1'); self.assertEqual(job['skeleton'], paths[0])
        self.assertEqual({(i['path'].rsplit('/', 1)[1], i['tag']) for i in job['items']},
                         {('TP_Core_RunN_LB.uasset', 'core'), ('Rifle_Fire.uasset', 'core'), ('TP_Core_Death_01.uasset', 'death'),
                          ('TP_Smonk_S0_X_Death_Montage.uasset', 'agent-death:Smonk'),
                          ('TP_Core_Melee_S0_Idle_UB.uasset', 'weapon:Melee'), ('TP_Core_AK_S0_Fire.uasset', 'weapon:AK'),
                          ('TP_Core_Bomb_S0_Activate_UB.uasset', 'weapon:Bomb'), ('TP_Core_Totems_Toy_Idle_UB.uasset', 'weapon:Totems')})
        self.assertEqual([i['path'] for i in job['items']], sorted(i['path'] for i in job['items']))

    def test_refuses_a_listing_without_the_shared_skeleton_or_without_animations(self):
        with self.assertRaises(ValueError): animkit.export_job([C + 'Characters/_Core/3P/Anims/TP_Core_RunN_LB.uasset'])
        with self.assertRaises(ValueError): animkit.export_job([C + 'Characters/_Core/3P/Models/Core_Skeleton.uasset'])

    def test_listing_job_names_the_two_folders(self):
        self.assertEqual(animkit.listing_job(), {'schema': 'animation-listing-job/1', 'prefixes': [C + 'Characters/', C + 'Equippables/']})

    def test_never_overwrites_a_job_file(self):
        with tempfile.TemporaryDirectory() as folder:
            target = Path(folder) / 'job.json'; animkit.write_new(target, {})
            with self.assertRaises(FileExistsError): animkit.write_new(target, {})


class LibraryPacker(unittest.TestCase):
    def test_packs_blocks_masks_and_references(self):
        with tempfile.TemporaryDirectory() as folder:
            export = make_export(Path(folder) / 'export'); out = Path(folder) / 'library'
            validation = build_clip_library.build(export, out)
            self.assertTrue(validation['passed'], validation['problems'])
            index = json.loads((out / 'clips-library.json').read_text(encoding='utf-8')); data = (out / 'clips-library.bin').read_bytes()
            self.assertEqual(struct.unpack_from('<8sIIIIII', data, 0), (b'MVMCLIPS', 1, 32, 3, 3, 10, 0))
            self.assertEqual(index['binary']['sha256'], sha(data)); self.assertEqual([c['name'] for c in index['clips']], ['Add', 'Ref', 'Run'])
            self.assertEqual(json.loads((out / 'library-manifest.json').read_text(encoding='utf-8')), {'schema': 'mvm-body-library-1',
                'clips_json': {'file': 'clips-library.json', 'sha256': sha((out / 'clips-library.json').read_bytes())}, 'clips_bin': {'file': 'clips-library.bin', 'sha256': sha(data)}})
            add, ref, run = index['clips']
            self.assertTrue(all(c['byteOffset'] % 16 == 0 and c['byteLength'] == c['frameCount'] * 3 * 40 for c in index['clips']))
            self.assertEqual(struct.unpack_from('<10f', data, run['byteOffset'] + 2 * 120 + 40), (0, 0, 0, 1, 2, 0, 10, 1, 1, 1))  # frame 2, bone 1
            self.assertEqual((run['keyedBones'], run['keyRateHz'], run['isAdditive'], run['additiveUnreliableBones']), ('111', 2.0, False, None))
            # The reference pose keys only the root: the rotated hip and the offset hip translation make the hip unreliable; the hand
            # takes its translation from the skeleton and has an unrotated bind, so it stays usable.
            self.assertEqual((add['refPoseClipIndex'], add['refKeyedBones'], add['additiveUnreliableBones']), (1, '100', '010'))
            self.assertEqual(index['montages'][0]['slots'][0]['segments'][0]['clipIndex'], 2)
            self.assertIsNone(index['montages'][0]['slots'][0]['segments'][1]['clipIndex'])
            self.assertEqual(index['montages'][0]['nativeMontageProperties'], {'BlendIn': {'BlendTime': 0.25}})
            self.assertEqual(validation['referencesOutsideTheLibrary'], [{'owner': index['montages'][0]['sourcePath'], 'animation': '/Game/Elsewhere/Gone.Gone'}])
            self.assertEqual(validation['counts']['jobItemsSkipped'], {'no animation asset': 1})
            with self.assertRaises(FileExistsError): build_clip_library.build(export, out)

    def test_a_changed_frame_file_fails_the_checks(self):
        with tempfile.TemporaryDirectory() as folder:
            validation = build_clip_library.build(make_export(Path(folder) / 'export', tamper=True), Path(folder) / 'library')
            self.assertFalse(validation['passed']); self.assertIn('files_match_export_record', {p['check'] for p in validation['problems']})

    def test_refuses_an_export_that_recorded_failures(self):
        with tempfile.TemporaryDirectory() as folder:
            export = make_export(Path(folder) / 'export'); results = json.loads((export / 'export-results.json').read_text(encoding='utf-8')); results['Failed'] = True
            (export / 'export-results.json').write_text(json.dumps(results), encoding='utf-8')
            with self.assertRaises(ValueError): build_clip_library.build(export, Path(folder) / 'library')


if __name__ == '__main__':
    unittest.main()
