"""Tests for the first-person kit: the job writer and the stager, on made-up data only (no game files).

Run: python -B -m unittest tools/povkit/test_povkit.py"""
import hashlib, json, struct, sys, tempfile, unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import povkit, stage_pov

C = 'ShooterGame/Content/'
GUN = 'Equippables/Guns/Rifles/Test'
ANIMS = GUN + '/S0/1P/Anims/'
LISTING = [C + path + '.uasset' for path in [
    'Equippables/Guns/_Core/Gun', 'Equippables/Guns/_Core/Models/GN_Core_Skeleton', 'Equippables/Guns/_Core/Curves/SomeCurve',
    GUN + '/TestGun', GUN + '/FXC_Test_Fire', GUN + '/S0/1P/Models/GN_Test_S0_Skelmesh', GUN + '/S0/1P/Models/GN_Test_BaseMesh_S0_Skelmesh',
    GUN + '/S0/1P/Models/GN_Test_Magazine_S0_Staticmesh', GUN + '/S0/1P/Models/GN_Test_SniperScope_S0_Skelmesh', GUN + '/S0/3P/Anims/TP_Core_Test_S0_Fire',
    ANIMS + 'FP_Core_Test_S0_IdlePose', ANIMS + 'GN_Core_Test_S0_Fire', GUN + '/Skins/Gold/1P/Models/GN_Test_Gold_Skelmesh',
    'Equippables/Guns/Attachments/RedDot/S0/1P/Models/GN_RedDot_S0_Skelmesh', 'Equippables/Guns/Rifles/Other/S0/1P/Models/GN_Else_S0_Skelmesh',
    'Equippables/Melee/Ability_Melee_Base', 'Equippables/Melee/S0/1P/Models/EQ_Melee_S0_Skelmesh', 'Equippables/Melee/S0/1P/Anims/FP_Core_Melee_S0_Tactical_IdlePose']]


def sha(data): return hashlib.sha256(data).hexdigest()


class JobTests(unittest.TestCase):
    def test_weapons_are_found_by_folder(self):
        found = povkit.weapons(LISTING)
        self.assertEqual(sorted(found), ['Melee', 'Test'])  # not the attachment folder, the shared folder, or a mesh named after another weapon
        self.assertEqual(found['Test']['classes'], [GUN + '/FXC_Test_Fire.uasset', GUN + '/TestGun.uasset'])
        self.assertEqual(found['Test']['parts'], [GUN + '/S0/1P/Models/GN_Test_Magazine_S0_Staticmesh.uasset', GUN + '/S0/1P/Models/GN_Test_SniperScope_S0_Skelmesh.uasset'])
        self.assertEqual(found['Test']['clips'], [ANIMS + 'FP_Core_Test_S0_IdlePose.uasset', ANIMS + 'GN_Core_Test_S0_Fire.uasset'])
        self.assertEqual(found['Melee']['folder'], 'Equippables/Melee')

    def test_jobs(self):
        documents = povkit.job_documents(LISTING)
        self.assertEqual(sorted(documents), ['arms-clips.job.json', 'classes-1.job.json', 'gun-clips.job.json', 'meshes-Melee.job.json', 'meshes-Test.job.json', 'weapons.json'])
        classes = [item['path'] for item in documents['classes-1.job.json']['items']]
        self.assertEqual(classes[:2], [C + 'Equippables/Guns/_Core/Gun.uasset', C + 'Equippables/Melee/Ability_Melee_Base.uasset'])  # shared classes present in the listing come first
        self.assertEqual(len(classes), len(set(classes))); self.assertIn(C + GUN + '/TestGun.uasset', classes)
        self.assertTrue(all(item['kind'] == 'metadata' for item in documents['classes-1.job.json']['items']))
        self.assertEqual([item['path'][len(C):] for item in documents['meshes-Test.job.json']['items']],
                         [GUN + '/S0/1P/Models/GN_Test_S0_Skelmesh.uasset', GUN + '/S0/1P/Models/GN_Test_Magazine_S0_Staticmesh.uasset', GUN + '/S0/1P/Models/GN_Test_SniperScope_S0_Skelmesh.uasset'])
        arms, gun = documents['arms-clips.job.json'], documents['gun-clips.job.json']
        self.assertEqual(arms['items'], gun['items']); self.assertEqual(arms['skeleton'], povkit.ARMS_SKELETON); self.assertEqual(gun['skeleton'], povkit.GUN_SKELETON)
        self.assertEqual({item['tag'] for item in arms['items']}, {'weapon:Test', 'weapon:Melee'})

    def test_class_jobs_are_split(self):
        listing = LISTING + [C + GUN + f'/Extra{i}.uasset' for i in range(300)]
        documents = povkit.job_documents(listing)
        sizes = [len(documents[name]['items']) for name in sorted(documents) if name.startswith('classes-')]
        self.assertEqual(sizes, [256, 48])

    def test_listing_without_weapons_is_refused(self):
        with self.assertRaises(ValueError): povkit.job_documents([C + 'Equippables/Guns/_Core/Gun.uasset'])
        with self.assertRaises(ValueError): povkit.job_documents([path for path in LISTING if 'GN_Core_Skeleton' not in path])


class HelperTests(unittest.TestCase):
    def test_package(self):
        self.assertEqual(stage_pov.package('/Game/A/B.B'), 'A/B'); self.assertEqual(stage_pov.package('/Game/A/B.0'), 'A/B')
        self.assertEqual(stage_pov.package(C + 'A/B.uasset'), 'A/B'); self.assertEqual(stage_pov.package({'AssetPathName': '/Game/A/B.B_C'}), 'A/B')
        self.assertIsNone(stage_pov.package('None')); self.assertIsNone(stage_pov.package('/Script/ShooterGame')); self.assertIsNone(stage_pov.package(None))

    def test_rotator_quaternion(self):
        self.assertEqual(stage_pov.rotator_quaternion({}), [0.0, 0.0, 0.0, 1.0])
        x, y, z, w = stage_pov.rotator_quaternion({'Yaw': 90})
        self.assertAlmostEqual(z, 2 ** -.5); self.assertAlmostEqual(w, 2 ** -.5); self.assertAlmostEqual(x, 0); self.assertAlmostEqual(y, 0)


def write(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data if isinstance(data, bytes) else json.dumps(data).encode())


def clip_export(root, skeleton, bones, sequences, montages):
    """A made-up animation export: sequences is {name: (frames, additive reference or None)}; montages is {name: sequence name}."""
    outputs, items = [], []
    table = [{'Name': name, 'ParentIndex': index - 1, 'RotationUEQuat': [0, 0, 0, 1], 'TranslationUECm': [0, 0, 0], 'Scale3D': [1, 1, 1]} for index, name in enumerate(bones)]
    write(root / f'info/{C}{skeleton}.skeleton.json', {'Bones': table, 'BoneTranslationRetargeting': ['Animation'] * len(bones)})
    for name, (frames, reference) in sequences.items():
        key = ANIMS + name; raw = b''.join(struct.pack('<10f', 0, 0, 0, 1, frame, bone, 0, 1, 1, 1) for frame in range(frames) for bone in range(len(bones)))
        document = {'Name': name, 'SourcePath': C + key + '.uasset', 'NumFrames': frames, 'SequenceLength': 0.5, 'IsAdditive': reference is not None,
                    'AdditiveAnimType': 'AAT_RotationOffsetMeshSpace' if reference else 'AAT_None', 'RefPoseSeq': f'/Game/{ANIMS}{reference}.{reference}' if reference else 'None',
                    'RefFrameIndex': 0, 'SkeletonPath': f'/Game/{skeleton}.X', 'SkeletonBones': len(bones), 'Bones': [{'Name': bone, 'SourceTrackPresent': True} for bone in bones],
                    'Frames': {'File': f'anims/{C}{key}.f32', 'Sha256': sha(raw)}}
        write(root / f'anims/{C}{key}.f32', raw); write(root / f'anims/{C}{key}.json', document)
        outputs += [{'Path': f'anims/{C}{key}.f32', 'Sha256': sha(raw)}, {'Path': f'anims/{C}{key}.json', 'Sha256': sha((root / f'anims/{C}{key}.json').read_bytes())}]
        items.append({'Path': C + key + '.uasset', 'AssetType': 'AnimSequence', 'Export': {'Sequence': C + key, 'File': f'anims/{C}{key}.json'}})
    for name, sequence in montages.items():
        write(root / f'anims/{C}{ANIMS}{name}.montage.json', {'Slots': [{'Segments': [{'Animation': f'/Game/{ANIMS}{sequence}.{sequence}'}]}]})
        items.append({'Path': C + ANIMS + name + '.uasset', 'AssetType': 'AnimMontage', 'Summary': f'anims/{C}{ANIMS}{name}.montage.json'})
    write(root / 'export-results.json', {'Schema': 'mvm-animation-export-1', 'JobSchema': 'animation-export-job/1', 'Failed': False, 'MappingSha256': 'm',
                                         'Skeleton': {'Skeleton': C + skeleton, 'File': f'info/{C}{skeleton}.skeleton.json'}, 'Outputs': outputs, 'Items': items})


def made_up_run(run):
    mesh = GUN + '/S0/1P/Models/GN_Test_S0_Skelmesh'; magazine = GUN + '/S0/1P/Models/GN_Test_Magazine_S0_Staticmesh'
    write(run / 'jobs/weapons.json', {'weapons': {'Test': {'folder': GUN, 'mesh': mesh + '.uasset', 'parts': [magazine + '.uasset'],
                                                            'classes': [GUN + '/TestGun.uasset', GUN + '/FXC_Test_Fire.uasset'], 'clips': []}}})
    clean = {'Schema': 'mvm-bounded-job-export-1', 'ContainersUnchanged': True, 'Failed': False, 'NetworkEnabled': False, 'GameLaunched': False, 'MappingSha256': 'm'}
    meta = run / 'classes-1/metadata' / C
    slot = lambda name, clip: {'Key': f"Class'/Script/ShooterGame.{name}'", 'Value': {'AssetPathName': f'/Game/{ANIMS}{clip}.{clip}', 'SubPathString': ''}}
    write(run / 'classes-1/export-results.json', clean)
    write(meta / (GUN + '/TestGun--0000--Default__TestGun_C.json'), {'Type': 'TestGun_C', 'Name': 'Default__TestGun_C', 'Flags': 'RF_Public | RF_ClassDefaultObject',
          'Template': {'ObjectPath': '/Game/Equippables/Guns/_Core/Gun.3'}, 'Properties': {'CharacterAnims1P': [slot('IdleBaseAnimSlot1P', 'FP_Core_Test_S0_IdlePose'), slot('RunAnimSlot1P', 'FP_Core_Test_S0_RunAdd')]}})
    write(meta / (GUN + '/TestGun--0001--FiringState_GEN_VARIABLE.json'), {'Type': 'FiringStateComponent', 'Name': 'FiringState_GEN_VARIABLE',
          'Properties': {'StateEffects': [{'Effect': {'EffectType': {'ObjectPath': f'/Game/{GUN}/FXC_Test_Fire.0'}}}]}})
    write(meta / (GUN + '/TestGun--0002--Magazine_1P_GEN_VARIABLE.json'), {'Type': 'StaticMeshComponent', 'Name': 'Magazine_1P_GEN_VARIABLE', 'Properties': {'StaticMesh': {'ObjectPath': f'/Game/{magazine}.2'}}})
    for index, montage in enumerate(('FP_Core_Test_S0_Fire_Montage', 'GN_Core_Test_S0_Fire_Montage')):
        write(meta / (GUN + f'/FXC_Test_Fire--000{index}--Play{index}_GEN_VARIABLE.json'), {'Type': 'Comp_C', 'Name': f'Play{index}_GEN_VARIABLE', 'Properties': {'1P_Animation': {'ObjectPath': f'/Game/{ANIMS}{montage}.0'}}})
    core = meta / 'Equippables/Guns/_Core'
    write(core / 'Gun--0000--Default__Gun_C.json', {'Type': 'Gun_C', 'Name': 'Default__Gun_C', 'Flags': 'RF_ClassDefaultObject', 'Properties': {}})
    write(core / 'Gun--0001--SCS_Node_1.json', {'Type': 'SCS_Node', 'Name': 'SCS_Node_1', 'Properties': {'InternalVariableName': 'Magazine_1P', 'AttachToName': 'Magazine_Main'}})
    write(core / 'Gun--0002--Magazine_1P_GEN_VARIABLE.json', {'Type': 'StaticMeshComponent', 'Name': 'Magazine_1P_GEN_VARIABLE', 'Properties': {'RelativeLocation': {'X': 1, 'Y': 2, 'Z': 3}}})
    meshes = run / 'meshes-Test'; write(meshes / 'export-results.json', clean)
    def glb(materials):
        document = json.dumps({'asset': {'version': '2.0'}, 'materials': [{'name': name} for name in materials]}).encode(); document += b' ' * (-len(document) % 4)
        return b'glTF' + struct.pack('<II', 2, 20 + len(document)) + struct.pack('<II', len(document), 0x4e4f534a) + document
    write(meshes / f'export/{C}{mesh}.glb', glb(['Test_MI', 'Glow_MI'])); write(meshes / f'export/{C}{magazine}.glb', glb(['Test_MI']))
    write(meshes / f'info/{C}{mesh}.mesh-info.json', {'SkeletonPath': '/Game/Equippables/Guns/_Core/Models/GN_Core_Skeleton.GN_Core_Skeleton',
          'MaterialSlots': [{'Slot': 'Body', 'Material': f'/Game/{GUN}/S0/1P/Materials/Test_MI.Test_MI'}, {'Slot': 'Glow', 'Material': f'/Game/{GUN}/S0/1P/Materials/Glow_MI.Glow_MI'}], 'Bones': []})
    write(meshes / f'export/{C}{GUN}/S0/1P/Materials/Test_MI.json', {'Textures': {'Albedo': f'/Game/{GUN}/S0/1P/Materials/Test_DF.Test_DF'}, 'Parameters': {'Properties': {'BasePropertyOverrides': {'TwoSided': True}}}})
    write(meshes / f'export/{C}{GUN}/S0/1P/Materials/Glow_MI.json', {'Textures': {}, 'Parameters': {}})
    write(meshes / f'export/{C}{GUN}/S0/1P/Materials/Test_DF.png', b'\x89PNG\r\n\x1a\nmade up')
    clip_export(run / 'arms-clips', stage_pov.ARMS_SKELETON, ['Root', 'Hand'], {'FP_Core_Test_S0_IdlePose': (2, None), 'FP_Core_Test_S0_RunAdd': (3, 'FP_Core_Test_S0_IdlePose'),
                'FP_Core_Test_S0_Fire': (4, None), 'FP_Core_Test_S0_Reload': (5, None)}, {'FP_Core_Test_S0_Fire_Montage': 'FP_Core_Test_S0_Fire'})
    clip_export(run / 'gun-clips', stage_pov.GUN_SKELETON, ['Root', 'Bolt', 'Trigger'], {'GN_Core_Test_S0_Fire': (4, None)}, {'GN_Core_Test_S0_Fire_Montage': 'GN_Core_Test_S0_Fire'})


class StageTests(unittest.TestCase):
    def test_library_from_a_made_up_run(self):
        with tempfile.TemporaryDirectory() as folder:
            run, out = Path(folder) / 'run', Path(folder) / 'library'; made_up_run(run)
            failed, summary = stage_pov.Stage(run, out).build()
            self.assertEqual(failed, []); self.assertEqual(summary['weapons'], 1)
            manifest = json.loads((out / 'pov-manifest.json').read_text(encoding='utf-8')); binary = (out / 'pov-animations.bin').read_bytes()
            self.assertEqual(manifest['schema'], 'mvm-pov-rigs-1'); self.assertEqual(manifest['agents'], []); self.assertEqual(binary[:8], b'MVMPOV01')
            self.assertEqual(manifest['animation_binary'], {'file': 'pov-animations.bin', 'sha256': sha(binary), 'bytes': len(binary)})
            rows = {(row['target'], row['state'], row.get('slot'), row['name']) for row in manifest['clips']}
            self.assertEqual(rows, {('arms', 'idle', None, 'FP_Core_Test_S0_IdlePose'), ('arms', 'move', None, 'FP_Core_Test_S0_RunAdd'), ('arms', 'move', 'RunAnimSlot1P', 'FP_Core_Test_S0_RunAdd'),
                                    ('arms', 'reference', None, 'FP_Core_Test_S0_IdlePose'), ('arms', 'fire', None, 'FP_Core_Test_S0_Fire'), ('arms', 'reload', None, 'FP_Core_Test_S0_Reload'),
                                    ('gun', 'fire', None, 'GN_Core_Test_S0_Fire'), ('gun', 'idle', None, 'GN_Core_Test_S0_Fire_Frame0')})
            self.assertTrue(all(row['weapon'] == 'Test' for row in manifest['clips']))
            run_add = next(row for row in manifest['clips'] if row['name'] == 'FP_Core_Test_S0_RunAdd' and not row.get('slot'))
            self.assertEqual((run_add['additive'], run_add['reference'], run_add['frames'], run_add['bones'], run_add['keyed'], run_add['reliable']), (True, 'FP_Core_Test_S0_IdlePose', 3, ['Root', 'Hand'], '11', '11'))
            self.assertEqual(struct.unpack_from('<10f', binary, run_add['byte_offset'] + 40 * 3), (0, 0, 0, 1, 1, 1, 0, 1, 1, 1))  # frame 1, bone 1
            bindings = json.loads((out / 'state-bindings.json').read_text(encoding='utf-8'))['weapons']['Test']
            self.assertEqual(bindings['states']['arms']['fire']['basis'], 'class effect FXC_Test_Fire')
            self.assertEqual(bindings['states']['arms']['reload']['basis'], 'named beside the idle pose; the class names no effect clip')
            self.assertEqual(bindings['states']['gun']['idle']['basis'], 'first frame of the fire clip; the weapon has no idle pose')
            weapon = manifest['weapons'][0]
            self.assertEqual([material['name'] for material in weapon['materials']], ['Test_MI']); self.assertTrue(weapon['materials'][0]['double_sided'])
            self.assertEqual(weapon['omitted_materials'], [{'slot': 'Glow_MI', 'reason': 'no base-colour texture parameter'}])
            magazine = weapon['attachments'][0]
            self.assertEqual((magazine['socket'], magazine['component'], magazine['translation_ue_cm'], magazine['rotation_ue_quat'], magazine['scale']), ('Magazine_Main', 'Magazine_1P_GEN_VARIABLE', [1, 2, 3], [0.0, 0.0, 0.0, 1.0], [1, 1, 1]))
            for pin in [weapon['rig'], weapon['mesh_info'], weapon['materials'][0]['base_color'], magazine['rig'], manifest['bindings']]:
                self.assertEqual(sha((out / pin['file']).read_bytes()), pin['sha256'])
            self.assertTrue(json.loads((out / 'pov-validation.json').read_text(encoding='utf-8'))['passed'])

    def test_changed_frame_file_fails_the_library(self):
        with tempfile.TemporaryDirectory() as folder:
            run, out = Path(folder) / 'run', Path(folder) / 'library'; made_up_run(run)
            frames = run / f'arms-clips/anims/{C}{ANIMS}FP_Core_Test_S0_Fire.f32'; frames.write_bytes(frames.read_bytes()[:-4] + b'\0\0\0\0')
            failed, _ = stage_pov.Stage(run, out).build()
            self.assertEqual(failed, ['clip_files_match_export_record']); self.assertFalse((out / 'pov-manifest.json').exists())

    def test_existing_output_is_refused(self):
        with tempfile.TemporaryDirectory() as folder:
            run = Path(folder) / 'run'; made_up_run(run)
            with self.assertRaises(FileExistsError): stage_pov.Stage(run, folder)


if __name__ == '__main__':
    unittest.main()
