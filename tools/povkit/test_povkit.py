"""Tests for the first-person kit: the job writer and the stager, on made-up data only (no game files).

Run: python -B -m unittest tools/povkit/test_povkit.py"""
import hashlib, json, struct, sys, tempfile, unittest, zlib
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import povkit, stage_pov, stage_sight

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

RECORD = GUN + '/Attachments/Reflex/Attachment_Test_ReflexPrimaryAsset'
SIGHT_LISTING = LISTING + [C + path for path in (*povkit.SIGHT_CLASSES, *povkit.SIGHT_MESHES, *povkit.SIGHT_CLIPS, povkit.SIGHT_SKELETON)] + [
    C + RECORD + '.uasset', C + GUN + '/Attachments/Reflex/Attachment_Test_ReflexUIData.uasset']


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
        self.assertEqual(sorted(documents), ['arms-clips.job.json', 'classes-1.job.json', 'gun-clips.job.json', 'meshes-Melee.job.json', 'meshes-Test.job.json', 'sight.json', 'weapons.json'])
        classes = [item['path'] for item in documents['classes-1.job.json']['items']]
        self.assertEqual(classes[:2], [C + 'Equippables/Guns/_Core/Gun.uasset', C + 'Equippables/Melee/Ability_Melee_Base.uasset'])  # shared classes present in the listing come first
        self.assertEqual(len(classes), len(set(classes))); self.assertIn(C + GUN + '/TestGun.uasset', classes)
        self.assertTrue(all(item['kind'] == 'metadata' for item in documents['classes-1.job.json']['items']))
        self.assertEqual([item['path'][len(C):] for item in documents['meshes-Test.job.json']['items']],
                         [GUN + '/S0/1P/Models/GN_Test_S0_Skelmesh.uasset', GUN + '/S0/1P/Models/GN_Test_Magazine_S0_Staticmesh.uasset', GUN + '/S0/1P/Models/GN_Test_SniperScope_S0_Skelmesh.uasset'])
        arms, gun = documents['arms-clips.job.json'], documents['gun-clips.job.json']
        self.assertEqual(arms['items'], gun['items']); self.assertEqual(arms['skeleton'], povkit.ARMS_SKELETON); self.assertEqual(gun['skeleton'], povkit.GUN_SKELETON)
        self.assertEqual({item['tag'] for item in arms['items']}, {'weapon:Test', 'weapon:Melee'})

    def test_the_picture_of_a_scope_is_exported_with_its_weapon(self):
        own, skin = GUN + '/S0/1P/Models/GN_Test_Scope_Overlay_Mesh.uasset', GUN + '/Gold/1P/Models/GN_Test_Gold_Scope_Overlay_Mesh.uasset'; listing = LISTING + [C + own, C + skin]
        self.assertEqual((povkit.weapons(listing)['Test']['scope_pictures'], povkit.weapons(LISTING)['Test']['scope_pictures']), ([own], []))
        before, after = ({item['path'] for item in povkit.job_documents(paths)['meshes-Test.job.json']['items']} for paths in (LISTING, listing)); self.assertEqual(after - before, {C + own})
        material = GUN + '/S0/1P/Materials/Test_S0_Scope_Overlay_MI.uasset'; self.assertEqual([povkit.weapons(paths + [C + material, C + GUN + '/S0/1P/Materials/Test_S0_Scope_MI.uasset'])['Test']['scope_materials'] for paths in (listing, LISTING)], [[material], []])
        self.assertIn({'path': C + material, 'kind': 'export'}, povkit.job_documents(listing + [C + material])['meshes-Test.job.json']['items'])

    def test_class_jobs_are_split(self):
        listing = LISTING + [C + GUN + f'/Extra{i}.uasset' for i in range(300)]
        documents = povkit.job_documents(listing)
        sizes = [len(documents[name]['items']) for name in sorted(documents) if name.startswith('classes-')]
        self.assertEqual(sizes, [256, 48])

    def test_sight_jobs(self):
        documents = povkit.job_documents(SIGHT_LISTING); without = povkit.job_documents(LISTING)
        self.assertEqual(set(documents) - set(without), set(povkit.SIGHT_JOBS)); self.assertEqual({name: documents[name] for name in without if name not in ('sight.json', 'classes-1.job.json')}, {name: without[name] for name in without if name not in ('sight.json', 'classes-1.job.json')})
        kinds = {item['path'][len(C):]: item['kind'] for item in documents['sight.job.json']['items']}
        self.assertEqual(kinds, {**dict.fromkeys([*povkit.SIGHT_CLASSES, RECORD + '.uasset'], 'metadata'), **dict.fromkeys(povkit.SIGHT_MESHES, 'export')})
        self.assertEqual((documents['sight-clips.job.json']['skeleton'], [item['path'][len(C):] for item in documents['sight-clips.job.json']['items']]), (C + povkit.SIGHT_SKELETON, povkit.SIGHT_CLIPS))
        self.assertEqual((documents['sight.json']['records'], documents['sight.json']['missing']), ([C + RECORD + '.uasset'], []))

    def test_a_build_without_part_of_the_sight_has_no_sight_jobs(self):
        lacking = C + povkit.SIGHT_MESHES[1]
        documents = povkit.job_documents([path for path in SIGHT_LISTING if path != lacking])
        self.assertEqual(documents['sight.json']['missing'], [lacking]); self.assertFalse(set(povkit.SIGHT_JOBS) & set(documents)); self.assertIn('meshes-Test.job.json', documents)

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


def png(width, height, kind, samples, filters):
    """A PNG whose rows use the given filters; samples are the plain bytes."""
    step = stage_sight.CHANNELS[kind]; stride = width * step; rows = b''; before = bytes(stride)
    for y in range(height):
        line = samples[y * stride:(y + 1) * stride]; rows += bytes([filters[y % len(filters)]])
        for x in range(stride):
            left, up, corner = line[x - step] if x >= step else 0, before[x], before[x - step] if x >= step else 0; about = left + up - corner
            paeth = left if abs(about - left) <= abs(about - up) and abs(about - left) <= abs(about - corner) else up if abs(about - up) <= abs(about - corner) else corner
            rows += bytes([(line[x] - (0, left, up, (left + up) // 2, paeth)[filters[y % len(filters)]]) & 255])
        before = line
    chunk = lambda name, body: struct.pack('>I', len(body)) + name + body + struct.pack('>I', zlib.crc32(name + body))
    return stage_sight.PNG + chunk(b'IHDR', struct.pack('>IIBBBBB', width, height, 8, kind, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(rows)) + chunk(b'IEND', b'')


def made_up_sight(run, forced=True):
    """Adds a made-up zoom sight to a made-up run: every record in the exporter's form, with invented values."""
    game = lambda path, tail='0': {'ObjectPath': f'/Game/{path[:-len(".uasset")] if path.endswith(".uasset") else path}.{tail}'}
    soft = lambda path: {'AssetPathName': f'/Game/{path}.{path.rsplit("/", 1)[-1]}_C', 'SubPathString': ''}
    write(run / 'jobs/sight.json', povkit.job_documents(SIGHT_LISTING)['sight.json'])
    sight, clips = run / 'sight', run / 'sight-clips'; mesh, frame, glow = (path[:-len('.uasset')] for path in povkit.SIGHT_MESHES); attachment = povkit.SIGHT[:-len('.uasset')]
    write(sight / 'export-results.json', {'Schema': 'mvm-bounded-job-export-1', 'ContainersUnchanged': True, 'Failed': False, 'NetworkEnabled': False, 'GameLaunched': False, 'MappingSha256': 'm'})
    def record(path, *objects):
        path = path[:-len('.uasset')] if path.endswith('.uasset') else path
        for index, row in enumerate(objects): write(sight / f'metadata/{C}{path}--{index:04}--{row["Name"]}.json', row)
    default = lambda name, properties, template=None: {'Type': name + '_C', 'Name': f'Default__{name}_C', 'Flags': 'RF_ClassDefaultObject', 'Template': template, 'Properties': properties}
    record(povkit.SIGHT_CLASSES[1], default('Attachment_Base_Reflex', {'SocketName': 'Reflex', '1pReflexMesh': soft(mesh)}))
    record(povkit.SIGHT, default('Attachment_Base_Reflex_RedDot', {'Red Dot VFX': game(povkit.SIGHT_CLASSES[2])}, game(povkit.SIGHT_CLASSES[1])))
    where = lambda bone, particle: {'Particle_1_AB': soft(particle), 'VFXAttachPoint_2_AB': bone, 'ParticleSpawnLocationOffset_3_AB': {'X': 1, 'Y': 2, 'Z': 3}, 'ParticleSpawnRotationOffset_4_AB': {'Roll': 90}}
    record(povkit.SIGHT_CLASSES[2], {'Type': 'Reflex_C', 'Name': 'Reflex_GEN_VARIABLE', 'Properties': {'Weapon Particle Info': [where('L_Wing', 'Not/Exported'), where('Lens', povkit.SIGHT_CLASSES[3][:-len('.uasset')])]}})
    effect = povkit.SIGHT_CLASSES[3]; table = lambda *numbers: {'Table': {'Values': list(numbers)}}; objects = [{'Type': 'ParticleSystem', 'Name': 'Panel', 'Properties': {
        'Emitters': [game(effect, index) for index in (1, 7, 13)], 'NamedMaterialSlots': [{'Name': 'Panel', 'Material': game(glow)}]}}]
    for lifetime, enabled in ((.15, True), (0, True), (0, False)):  # an opening flash, the lit frame, and one that is switched off
        at = len(objects)
        objects += [{'Type': 'ParticleSpriteEmitter', 'Name': f'E{at}', 'Properties': {'LODLevels': [game(effect, at + 1)]}},
                    {'Type': 'ParticleLODLevel', 'Name': f'L{at}', 'Properties': {'bEnabled': enabled, 'RequiredModule': game(effect, at + 2), 'Modules': [game(effect, at + 3), game(effect, at + 4)], 'TypeDataModule': game(effect, at + 5)}},
                    {'Type': 'ParticleModuleRequired', 'Name': f'R{at}', 'Properties': {'NamedMaterialOverrides': ['Panel']}},
                    {'Type': 'ParticleModuleLifetime', 'Name': f'T{at}', 'Properties': {'Lifetime': table(lifetime)}},
                    {'Type': 'ParticleModuleColor', 'Name': f'C{at}', 'Properties': {'StartColor': table(10, 10, 10), 'StartAlpha': table(.5)}},
                    {'Type': 'ParticleModuleTypeDataMesh', 'Name': f'M{at}', 'Properties': {'Mesh': game(frame, 2)}}]
    record(effect, *objects)
    record(RECORD, default('Attachment_Test_ReflexPrimaryAsset', {'Attachment': soft(attachment)}))
    if forced: write(run / f'classes-1/metadata/{C}{GUN}/TestGun--0003--Default__Purchase_C.json', {'Type': 'X', 'Name': 'Other', 'Properties': {}}); write(
        run / f'classes-1/metadata/{C}{GUN}/FXC_Test_Fire--0009--Default__Record_C.json', default('Record', {'ForcedAttachments': [{'AssetPathName': '', 'SubPathString': ''}, soft(RECORD.replace('Reflex/', 'REFLEX/'))]}))
    def glb(materials):
        document = json.dumps({'asset': {'version': '2.0'}, 'materials': [{'name': name} for name in materials]}).encode(); document += b' ' * (-len(document) % 4)
        return b'glTF' + struct.pack('<II', 2, 20 + len(document)) + struct.pack('<II', len(document), 0x4e4f534a) + document
    write(sight / f'export/{C}{mesh}.glb', glb(['Body_MI', 'Mark_MI'])); write(sight / f'export/{C}{frame}.glb', glb(['Grid']))
    write(sight / f'info/{C}{mesh}.mesh-info.json', {'MaterialSlots': [{'Slot': 'Body', 'Material': '/Game/M/Body_MI.Body_MI'}, {'Slot': 'Mark', 'Material': '/Game/M/Mark_MI.Mark_MI'}]})
    write(sight / f'export/{C}M/Body_MI.json', {'Textures': {'Albedo': '/Game/M/Body_DF.Body_DF', 'MRS_2': '/Game/M/Body_MRS.Body_MRS', 'Unused': '/Game/M/Gone.Gone'}, 'Parameters': {'BlendMode': 0}})
    write(sight / f'export/{C}M/Body_DF.png', b'body'); write(sight / f'export/{C}M/Body_MRS.png', b'masks')
    write(sight / f'export/{C}M/Mark_MI.json', {'Textures': {}, 'Parameters': {'Colors': {'ColorA': {'R': 1, 'G': .5, 'B': 0, 'A': 0}}}})
    write(sight / f'export/{C}{glow}.json', {'Textures': {'Emissive_Base': '/Game/M/Ramp.Ramp', 'Alpha_Base': '/Game/M/Mask.Mask'}, 'Parameters': {'Scalars': {'Emissive_Rotate': .25, 'Alpha_Base_Power': 2}}})
    write(sight / f'export/{C}M/Ramp.png', png(2, 2, 2, bytes([9] * 6 + [255, 0, 0, 0, 0, 255]), [0])); write(sight / f'export/{C}M/Mask.png', png(1, 3, 0, bytes([0, 128, 255]), [0]))
    bones = ['Root', 'Lens']; outputs, items = [], []
    write(clips / 'info/skeleton.json', {'Bones': [{'Name': name} for name in bones]})
    for path, frames in zip(povkit.SIGHT_CLIPS, (3, 2)):
        key = path[:-len('.uasset')]; raw = struct.pack('<10f', 0, 0, 0, 1, 0, 0, 0, 1, 1, 1) * frames * 2; name = f'anims/{key}'
        write(clips / (name + '.f32'), raw); write(clips / (name + '.json'), {'Name': key.rsplit('/', 1)[-1], 'SourcePath': C + path, 'NumFrames': frames, 'SequenceLength': .5, 'IsAdditive': False,
              'Bones': [{'Name': 'Root', 'SourceTrackPresent': True}, {'Name': 'Lens', 'SourceTrackPresent': False}], 'Frames': {'File': name + '.f32', 'Sha256': sha(raw)}})
        outputs += [{'Path': name + ending, 'Sha256': sha((clips / (name + ending)).read_bytes())} for ending in ('.f32', '.json')]
        items.append({'Path': C + path, 'AssetType': 'AnimSequence', 'Export': {'Sequence': C + key, 'File': name + '.json'}})
    write(clips / 'export-results.json', {'Schema': 'mvm-animation-export-1', 'JobSchema': 'animation-export-job/1', 'Failed': False, 'MappingSha256': 'm', 'Skeleton': {'Skeleton': C + 'S', 'File': 'info/skeleton.json'}, 'Outputs': outputs, 'Items': items})


class PictureTests(unittest.TestCase):
    def test_every_filter_and_kind_of_png_is_read(self):
        for kind, step in stage_sight.CHANNELS.items():
            samples = bytes((x * 37 + x * x) & 255 for x in range(5 * 6 * step)); width, height, pixels = stage_sight.read_png(png(5, 6, kind, samples, [0, 1, 2, 3, 4]))
            whole = [samples[at:at + step] for at in range(0, len(samples), step)]
            self.assertEqual((width, height, pixels), (5, 6, b''.join((p[:1] * 3 if step < 3 else p[:3]) + (p[-1:] if step in (2, 4) else b'\xff') for p in whole)))
        self.assertEqual(stage_sight.read_png(stage_sight.write_png(1, 2, b'abcdefgh')), (1, 2, b'abcdefgh'))

    def test_unknown_pngs_are_refused(self):
        good = png(2, 2, 6, bytes(16), [0])
        for bad in (b'made up', good[:24] + b'\x10' + good[25:], good[:25] + b'\x03' + good[26:], good[:-20]):
            with self.assertRaises(ValueError): stage_sight.read_png(bad)


class SightTests(unittest.TestCase):
    def stage(self, change=None, forced=True):
        folder = tempfile.TemporaryDirectory(); self.addCleanup(folder.cleanup); run, out = Path(folder.name) / 'run', Path(folder.name) / 'library'
        made_up_run(run); made_up_sight(run, forced)
        if change: change(run)
        failed, _ = stage_pov.Stage(run, out).build(); self.assertEqual(failed, []); self.assertTrue((out / 'pov-manifest.json').is_file())  # the weapons never depend on the sight
        return out, json.loads((out / 'pov-validation.json').read_text(encoding='utf-8'))['sight']

    def test_the_sight_of_a_made_up_run(self):
        out, said = self.stage(); self.assertEqual(said, {'weapons': ['Test'], 'left_out': None})
        manifest = json.loads((out / 'sights/sight-manifest.json').read_text(encoding='utf-8')); sight = manifest['sights'][0]; binary = (out / 'sights/sight-animations.bin').read_bytes()
        self.assertEqual((manifest['schema'], manifest['by_weapon'], manifest['by_variant'], manifest['by_weapon_basis']), ('mvm-pov-sights-1', {'Test': sight['id']}, {}, 'the asset record of each weapon'))
        self.assertEqual((sight['id'], sight['socket'], sight['open_clip'], sight['open_idle_clip']), ('Attachment_Base_Reflex_RedDot', 'Reflex', 'GN_RedDot_S0_Open', 'GN_RedDot_S0_Open_Idle'))
        self.assertEqual([(clip['state'], clip['target'], clip['byte_offset'], clip['frames'], clip['rate'], clip['keyed']) for clip in manifest['clips']], [('open', 'sight', 16, 3, 4.0, '10'), ('open_idle', 'sight', 256, 2, 2.0, '10')])
        self.assertEqual((binary[:8], len(binary)), (b'MVMPOV01', 416))
        body, mark = sight['materials']; self.assertEqual((body['name'], sorted(body['textures']), mark['name'], mark['native_parameters']['Colors']['Emissive Color']), ('Body_MI', ['Albedo', 'MRS'], 'Mark_MI', {'R': 1, 'G': .5, 'B': 0, 'A': 1}))
        layer, = sight['layers']; self.assertEqual((layer['bone'], layer['offset_t'], layer['local_s'], [material['name'] for material in layer['materials']]), ('Lens', [1, 2, 3], [1, 1, 1], ['Grid']))
        self.assertAlmostEqual(layer['offset_q'][0], -2 ** -.5)
        picture = stage_sight.read_png((out / 'sights' / layer['materials'][0]['base_color']['file']).read_bytes())
        self.assertEqual((picture[:2], [tuple(picture[2][at:at + 4]) for at in (0, 4, 8)]), ((1, 3), [(255, 0, 0, 0), (255, 0, 255, 32), (0, 0, 255, 128)]))  # down the gradient's second row; coverage = mask squared, halved
        def pins(node):
            if isinstance(node, dict):
                if set(node) == {'file', 'sha256'}: yield node
                for value in node.values(): yield from pins(value)
            elif isinstance(node, list):
                for value in node: yield from pins(value)
        named = {pin['file'] for pin in pins(manifest)}
        for pin in pins(manifest): self.assertEqual(sha((out / 'sights' / pin['file']).read_bytes()), pin['sha256'])
        self.assertEqual({path.relative_to(out / 'sights').as_posix() for path in (out / 'sights').rglob('*') if path.is_file()}, named | {'sight-manifest.json'})

    def test_weapons_come_from_the_list_when_no_record_names_the_sight(self):
        def rename(run): (run / 'jobs/weapons.json').write_text((run / 'jobs/weapons.json').read_text(encoding='utf-8').replace('"Test"', '"AK"', 1), encoding='utf-8'); (run / 'meshes-Test').rename(run / 'meshes-AK')
        out, said = self.stage(rename, forced=False); self.assertEqual(said, {'weapons': ['AK'], 'left_out': None})
        self.assertIn('fixed list', json.loads((out / 'sights/sight-manifest.json').read_text(encoding='utf-8'))['by_weapon_basis'])

    def test_a_sight_that_cannot_be_made_is_left_out_with_its_reason(self):
        def failed(run): (run / 'sight/export-results.json').write_text(json.dumps({'Failed': True}), encoding='utf-8')
        def frames(run): path = next((run / 'sight-clips').rglob('*_Open.f32')); path.write_bytes(path.read_bytes()[:-1] + b'\1')
        def missing(run): path = run / 'jobs/sight.json'; path.write_text(json.dumps({**json.loads(path.read_text(encoding='utf-8')), 'missing': [C + povkit.SIGHT_MESHES[0]]}), encoding='utf-8')
        for change, reason in ((failed, 'not exported cleanly'), (frames, 'differs from its export record'), (missing, 'has no GN_RedDot_S0_Skelmesh.uasset'), (lambda run: (run / 'sight/export-results.json').unlink(), 'could not be exported'),
                               (lambda run: (run / f'sight/export/{C}M/Ramp.png').write_bytes(b'x'), 'not a PNG'), (lambda run: write(run / f'sight/export/{C}M/Body_MI.json', {'Textures': {}}), 'unknown form'),
                               (lambda run: (run / f'sight/export/{C}M/Body_DF.png').unlink(), 'Body_DF was not exported')):
            with self.subTest(reason=reason):
                out, said = self.stage(change); self.assertEqual(said['weapons'], []); self.assertIn(reason, said['left_out']); self.assertFalse((out / 'sights').exists())

    def test_an_export_that_was_set_aside_is_not_read(self):
        out, said = self.stage(lambda run: write(run / 'sight.incomplete-1/export-results.json', {'Failed': True})); self.assertIsNone(said['left_out'])


class StageTests(unittest.TestCase):
    def test_an_additive_clip_measured_from_its_own_frame(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder) / 'arms'; clip_export(root, 'Arms/Skeleton', ['Root', 'Hand'], {'FP_Own': (3, 'FP_Own'), 'FP_A': (2, 'FP_B'), 'FP_B': (2, 'FP_A')}, {})
            stage = stage_pov.Stage.__new__(stage_pov.Stage); stage.totals, stage.problems, stage.packed, stage.blob, stage.clips = {}, [], {}, bytearray(), {'arms': stage_pov.Clips(root)}
            own = stage.pack('arms', ANIMS + 'FP_Own'); self.assertEqual((own['additive'], own['reference'], own['_reference'], own['reliable'], stage.problems), (True, 'FP_Own', ANIMS + 'FP_Own', '11', []))
            stage.pack('arms', ANIMS + 'FP_A'); self.assertTrue(stage.problems); self.assertIsNone(stage.packed['arms', ANIMS + 'FP_B']['reference'])  # two that name each other have no base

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
            weapon = manifest['weapons'][0]; self.assertEqual(weapon['class_path'], '/Game/' + bindings['class'])
            self.assertEqual([material['name'] for material in weapon['materials']], ['Test_MI']); self.assertTrue(weapon['materials'][0]['double_sided'])
            self.assertEqual(weapon['omitted_materials'], [{'slot': 'Glow_MI', 'reason': 'no base-colour texture parameter'}])
            magazine = weapon['attachments'][0]
            self.assertEqual((magazine['socket'], magazine['component'], magazine['mount'], magazine['translation_ue_cm'], magazine['rotation_ue_quat'], magazine['scale']), ('Magazine_Main', 'Magazine_1P_GEN_VARIABLE', 'component', [1, 2, 3], [0.0, 0.0, 0.0, 1.0], [1, 1, 1]))
            for pin in [weapon['rig'], weapon['mesh_info'], weapon['materials'][0]['base_color'], magazine['rig'], manifest['bindings']]:
                self.assertEqual(sha((out / pin['file']).read_bytes()), pin['sha256'])
            self.assertNotIn('recoil_profiles', manifest)
            self.assertTrue(json.loads((out / 'pov-validation.json').read_text(encoding='utf-8'))['passed'])

    def test_luger_silencer_1p_attachment_from_forced_attachment_and_component(self):
        def glb(materials):
            document = json.dumps({'asset': {'version': '2.0'}, 'materials': [{'name': name} for name in materials]}).encode(); document += b' ' * (-len(document) % 4)
            return b'glTF' + struct.pack('<II', 2, 20 + len(document)) + struct.pack('<II', len(document), 0x4e4f534a) + document

        # Path B: Luger via ForcedAttachments -> Attachment_Base_Muzzle_Silencer -> GN_Silencer_S0_Staticmesh
        with tempfile.TemporaryDirectory() as folder:
            run, out = Path(folder) / 'run', Path(folder) / 'library'; made_up_run(run)
            sil = 'Equippables/Guns/Attachments/Silencer/S0/1P/Models/GN_Silencer_S0_Staticmesh'
            att_rec = GUN + '/Attachments/Silencer/Attachment_Luger_Silencer_PrimaryAsset'
            att_cls = 'Equippables/Guns/Attachments/Silencer/Attachment_Base_Muzzle_Silencer'
            # Rename weapon to Luger in weapons.json + meshes folder, add LugerPrimaryAsset with ForcedAttachments
            wj = json.loads((run / 'jobs/weapons.json').read_text(encoding='utf-8'))
            luger = wj['weapons'].pop('Test'); luger['classes'].append(GUN + '/LugerPrimaryAsset.uasset')
            wj['weapons']['Luger'] = luger; write(run / 'jobs/weapons.json', wj)
            (run / 'meshes-Test').rename(run / 'meshes-Luger')
            # Add MuzzlePoint -> Muzzle socket to gun skeleton
            sk_path = run / f'gun-clips/info/{C}{stage_pov.GUN_SKELETON}.skeleton.json'
            sk = json.loads(sk_path.read_text(encoding='utf-8'))
            sk['Sockets'] = [{'Name': 'MuzzlePoint', 'Bone': 'Muzzle', 'RelativeLocationUECm': [0, 0, 0], 'RelativeRotationUEDeg': {'Pitch': 0, 'Yaw': 0, 'Roll': 0}, 'RelativeScale': [1, 1, 1]}]
            write(sk_path, sk)
            meta = run / 'classes-1/metadata' / C
            write(meta / (GUN + '/LugerPrimaryAsset--0000--Default__LugerPrimaryAsset_C.json'), {'Type': 'LugerPrimaryAsset_C', 'Name': 'Default__LugerPrimaryAsset_C', 'Flags': 'RF_ClassDefaultObject',
                  'Properties': {'ForcedAttachments': [{'AssetPathName': f'/Game/{att_rec}.Attachment_Luger_Silencer_PrimaryAsset_C'}]}})
            write(meta / (att_rec + '--0000--Default__Attachment_Luger_Silencer_PrimaryAsset_C.json'), {'Type': 'Attachment_Luger_Silencer_PrimaryAsset_C', 'Name': 'Default__Attachment_Luger_Silencer_PrimaryAsset_C', 'Flags': 'RF_ClassDefaultObject',
                  'Properties': {'Attachment': {'AssetPathName': f'/Game/{att_cls}.Attachment_Base_Muzzle_Silencer_C'}}})
            write(meta / (att_cls + '--0000--Default__Attachment_Base_Muzzle_Silencer_C.json'), {'Type': 'Attachment_Base_Muzzle_Silencer_C', 'Name': 'Default__Attachment_Base_Muzzle_Silencer_C', 'Flags': 'RF_ClassDefaultObject',
                  'Properties': {'SocketName': 'MuzzlePoint', '1p Mesh': {'ObjectPath': f'/Game/{sil}.0'}, 'Scale': {'X': 1.0, 'Y': 1.0, 'Z': 1.0}}})
            write(run / f'meshes-Luger/export/{C}{sil}.glb', glb(['Silencer_MI']))
            write(run / f'meshes-Luger/export/{C}Equippables/Guns/Attachments/Silencer/S0/1P/Materials/Silencer_MI.json', {'Textures': {'Albedo': '/Game/Equippables/Guns/Attachments/Silencer/S0/1P/Materials/Silencer_DF.Silencer_DF'}, 'Parameters': {}})
            write(run / f'meshes-Luger/export/{C}Equippables/Guns/Attachments/Silencer/S0/1P/Materials/Silencer_DF.png', b'\x89PNG\r\n\x1a\nsilencer')
            failed, summary = stage_pov.Stage(run, out).build(); self.assertEqual(failed, []); self.assertEqual(summary['attachments'], 2)
            weapon, = json.loads((out / 'pov-manifest.json').read_text(encoding='utf-8'))['weapons']
            silencer = next(a for a in weapon['attachments'] if a['component'] == 'Silencer_1P_GEN_VARIABLE')
            self.assertEqual((silencer['socket'], silencer['socket_bone'], silencer['mount'], silencer['rig']['file']), ('MuzzlePoint', 'Muzzle', 'component', 'attachments/GN_Silencer_S0_Staticmesh.glb'))
            self.assertEqual(sha((out / silencer['rig']['file']).read_bytes()), silencer['rig']['sha256'])

        # Path A: Explicit Silencer_1P_GEN_VARIABLE + SCS_Node on a weapon class
        with tempfile.TemporaryDirectory() as folder:
            run, out = Path(folder) / 'run', Path(folder) / 'library'; made_up_run(run)
            sil = GUN + '/S0/1P/Models/GN_Test_Silencer_S0_Staticmesh'
            meta = run / 'classes-1/metadata' / C
            write(meta / 'Equippables/Guns/_Core/Gun--0003--SCS_Node_2.json', {'Type': 'SCS_Node', 'Name': 'SCS_Node_2', 'Properties': {'InternalVariableName': 'Silencer_1P', 'AttachToName': 'MuzzlePoint'}})
            write(meta / (GUN + '/TestGun--0004--Silencer_1P_GEN_VARIABLE.json'), {'Type': 'StaticMeshComponent', 'Name': 'Silencer_1P_GEN_VARIABLE', 'Properties': {'StaticMesh': {'ObjectPath': f'/Game/{sil}.0'}, 'RelativeLocation': {'X': 5, 'Y': 0, 'Z': 0}}})
            write(run / f'meshes-Test/export/{C}{sil}.glb', glb(['Test_MI']))
            failed, _ = stage_pov.Stage(run, out).build(); self.assertEqual(failed, [])
            weapon, = json.loads((out / 'pov-manifest.json').read_text(encoding='utf-8'))['weapons']
            silencer = next(a for a in weapon['attachments'] if a['component'] == 'Silencer_1P_GEN_VARIABLE')
            self.assertEqual((silencer['socket'], silencer['socket_bone'], silencer['mount'], silencer['translation_ue_cm']), ('MuzzlePoint', 'Muzzle', 'component', [5, 0, 0]))

    def test_tritium_and_holo_translucent_materials_are_staged(self):
        with tempfile.TemporaryDirectory() as folder:
            run, out = Path(folder) / 'run', Path(folder) / 'library'; made_up_run(run)
            mesh = GUN + '/S0/1P/Models/GN_Test_S0_Skelmesh'; meshes = run / 'meshes-Test'
            document = json.dumps({'asset': {'version': '2.0'}, 'materials': [{'name': n} for n in ('Test_MI', 'Tritium_MI', 'Weapon_Holo_Translucent_Mi', 'MaskedNoTex_MI', 'Glow_MI')]}).encode()
            document += b' ' * (-len(document) % 4)
            write(meshes / f'export/{C}{mesh}.glb', b'glTF' + struct.pack('<II', 2, 20 + len(document)) + struct.pack('<II', len(document), 0x4e4f534a) + document)
            mat_dir = meshes / f'export/{C}{GUN}/S0/1P/Materials'
            write(meshes / f'info/{C}{mesh}.mesh-info.json', {'SkeletonPath': '/Game/Equippables/Guns/_Core/Models/GN_Core_Skeleton.GN_Core_Skeleton',
                  'MaterialSlots': [{'Slot': n, 'Material': f'/Game/{GUN}/S0/1P/Materials/{n}.{n}'} for n in ('Test_MI', 'Tritium_MI', 'Weapon_Holo_Translucent_Mi', 'MaskedNoTex_MI', 'Glow_MI')], 'Bones': []})
            write(mat_dir / 'Tritium_MI.json', {'Textures': {}, 'Parameters': {'BlendMode': 0, 'Colors': {'ColorA': {'R': 1.0, 'G': 0.1337, 'B': 0.0, 'A': 0.0}, 'ColorB': {'R': 1.5, 'G': 1.45, 'B': 0.15, 'A': 0.0}},
                  'Scalars': {'Fresnel Exponent': 3.0}, 'Properties': {'BasePropertyOverrides': {'TwoSided': True}}}})
            write(mat_dir / 'Weapon_Holo_Translucent_Mi.json', {'Textures': {}, 'Parameters': {'BlendMode': 2, 'Colors': {'BaseColor': {'R': 0.83, 'G': 0.21, 'B': 0.006, 'A': 1.0}},
                  'Scalars': {'Opacity': 0.492661}, 'Properties': {'BasePropertyOverrides': {'TwoSided': True, 'BlendMode': 'EBlendMode::BLEND_TranslucentGreyTransmittance'}}}})
            write(mat_dir / 'MaskedNoTex_MI.json', {'Textures': {}, 'Parameters': {'BlendMode': 1, 'Colors': {'BaseColor': {'R': 1, 'G': 0, 'B': 0, 'A': 1}}}})
            failed, _ = stage_pov.Stage(run, out).build(); self.assertEqual(failed, [])
            weapon, = json.loads((out / 'pov-manifest.json').read_text(encoding='utf-8'))['weapons']
            by_name = {m['name']: m for m in weapon['materials']}
            self.assertEqual(sorted(by_name), ['Test_MI', 'Tritium_MI', 'Weapon_Holo_Translucent_Mi'])
            self.assertTrue(by_name['Tritium_MI']['double_sided'])
            self.assertEqual(by_name['Tritium_MI']['native_parameters']['Colors']['ColorA']['R'], 1.0)
            self.assertEqual(by_name['Weapon_Holo_Translucent_Mi']['native_parameters']['BlendMode'], 2)
            self.assertAlmostEqual(by_name['Weapon_Holo_Translucent_Mi']['native_parameters']['Scalars']['Opacity'], 0.492661)
            self.assertEqual([row['slot'] for row in weapon['omitted_materials']], ['MaskedNoTex_MI', 'Glow_MI'])

    def test_recoil_profiles_are_exported_when_gun_metadata_present(self):
        with tempfile.TemporaryDirectory() as folder:
            run, out = Path(folder) / 'run', Path(folder) / 'library'; made_up_run(run); meta = run / 'classes-1/metadata' / C
            fs_path = meta / (GUN + '/TestGun--0001--FiringState_GEN_VARIABLE.json')
            fs = json.loads(fs_path.read_text(encoding='utf-8'))
            fs['Properties']['AnimPunchTuning'] = {'Punch': -5.0, 'Height': 0.0, 'Rotation': -1.15, 'ADSPunch': -2.5}
            write(fs_path, fs)
            write(meta / (GUN + '/TestGun--0005--Stability_GEN_VARIABLE.json'), {'Type': 'StabilityComponent', 'Name': 'Stability_GEN_VARIABLE', 'Properties': {'GunRecoveryTimeInSeconds': 0.375}})
            write(meta / (GUN + '/TestGun--0006--StabilityVisualization_GEN_VARIABLE.json'), {'Type': 'StabilityVisualizationComponent', 'Name': 'StabilityVisualization_GEN_VARIABLE',
                  'Properties': {'CameraTuning': {'CameraPopTuning': {'PitchMinPop': 5.0, 'PitchMaxPop': 7.0, 'YawMaxPop': 2.0,
                      'PitchPopCurve': {'EditorCurveData': {'Keys': [{'Time': 0.0, 'Value': 0.0, 'InterpMode': 'RCIM_Linear', 'ArriveTangent': 0.0, 'LeaveTangent': 0.0},
                                                                     {'Time': 0.01, 'Value': 0.25, 'InterpMode': 'RCIM_Cubic', 'ArriveTangent': -0.059, 'LeaveTangent': -0.059}]},
                                        'ExternalCurve': {'ObjectName': "CurveFloat'Pop15'", 'ObjectPath': '/Game/Equippables/Guns/_Core/Pop15.0'}}},
                      'AdsCameraPopTuning': {'WeaponPitchCameraPopPercent': 0.8}, 'bAdsAnimationEnabled': True}}})
            failed, _ = stage_pov.Stage(run, out).build(); self.assertEqual(failed, [])
            manifest = json.loads((out / 'pov-manifest.json').read_text(encoding='utf-8'))
            pin = manifest['recoil_profiles']; self.assertEqual(pin['file'], 'pov-recoil-profiles.json')
            raw = (out / pin['file']).read_bytes(); self.assertEqual(sha(raw), pin['sha256'])
            recoil = json.loads(raw.decode('utf-8'))
            self.assertEqual(recoil['schema'], 'mvm-pov-recoil-profiles-1')
            row, = recoil['profiles']
            self.assertEqual((row['weapon'], row['punch'], row['ads_punch'], row['rotation'], row['recovery_seconds'], row['pitch_min_pop'], row['ads_animation_enabled']),
                             ('Test', -5.0, -2.5, -1.15, 0.375, 5.0, True))
            self.assertEqual(len(row['pitch_pop_curve']), 2)
            self.assertEqual(row['pitch_pop_external_curve']['ObjectPath'], '/Game/Equippables/Guns/_Core/Pop15.0')

    def zoomed(self, levels, scoped, settings=None):
        """The weapon row of a made-up run whose class zooms in these steps; scoped puts the shared scoped class between it and the shared weapon class."""
        with tempfile.TemporaryDirectory() as folder:
            run, out = Path(folder) / 'run', Path(folder) / 'library'; made_up_run(run); meta = run / 'classes-1/metadata' / C
            write(meta / (GUN + '/TestGun--0003--ZoomMultiplier_GEN_VARIABLE.json'), {'Type': 'ZoomMultiplierComponent', 'Name': 'ZoomMultiplier_GEN_VARIABLE', 'Properties': {'ZoomLevelInfo': levels, 'ZoomTransitionSettings': settings or {'ZoomInInitialTimeDuration': .1}}})
            if scoped:
                path = meta / (GUN + '/TestGun--0000--Default__TestGun_C.json'); path.write_text(path.read_text().replace('_Core/Gun.3', '_Core/Gun_Sniper.0'))
                write(meta / 'Equippables/Guns/_Core/Gun_Sniper--0000--Default__Gun_Sniper_C.json', {'Type': 'Gun_Sniper_C', 'Name': 'Default__Gun_Sniper_C', 'Flags': 'RF_ClassDefaultObject', 'Template': {'ObjectPath': '/Game/Equippables/Guns/_Core/Gun.0'}, 'Properties': {}})
                write(meta / 'Equippables/Guns/_Core/Gun_Sniper--0001--ZoomMultiplier_GEN_VARIABLE.json', {'Type': 'ZoomMultiplierComponent', 'Name': 'ZoomMultiplier_GEN_VARIABLE', 'Properties': {'ZoomTransitionSettings': {'CosmeticZoomInTriggerPercent': .85}}})
            failed, _ = stage_pov.Stage(run, out).build(); self.assertEqual(failed, [])
            weapon, = json.loads((out / 'pov-manifest.json').read_text(encoding='utf-8'))['weapons']; return weapon.get('zoom_levels'), weapon.get('scope_from')

    def test_zoom_steps_come_from_the_class(self):
        step = lambda zoom, hands, usual=False: {'Multiplier': zoom, 'bUseDefaultFov1P': usual, 'Fov1P': hands}
        self.assertEqual(self.zoomed([step(1.25, 55)], False), ([{'world_fov': 82.4, 'first_person_fov': 55.0}], None))
        self.assertEqual(self.zoomed([step(2, 5), step(4, 7, True)], True), ([{'world_fov': 51.5, 'first_person_fov': 5.0}, {'world_fov': 25.75}], .85))
        self.assertEqual(self.zoomed([step(2, 5)], True, {'CosmeticZoomInTriggerPercent': .75})[1], .75)  # the weapon's own setting comes first
        for unknown in ([], [step(0, 5)], [step('2', 5)], [None]): self.assertEqual(self.zoomed(unknown, True), (None, None))

    def test_the_picture_of_a_scope_is_staged(self):
        def made(definition, pictures=('Card_DF', 'Card_AEM'), slot='Card_MI'):
            with tempfile.TemporaryDirectory() as folder:
                run, out = Path(folder) / 'run', Path(folder) / 'library'; made_up_run(run); card = GUN + '/S0/1P/Models/GN_Test_Scope_Overlay_Mesh'; at = run / f'meshes-Test/export/{C}{GUN}/S0/1P/Materials'
                jobs = run / 'jobs/weapons.json'; document = json.loads(jobs.read_text()); document['weapons']['Test'].update(scope_pictures=[card + '.uasset'], scope_materials=[GUN + '/S0/1P/Materials/Card_MI.uasset']); jobs.write_text(json.dumps(document))
                text = json.dumps({'materials': [{'name': slot}, {'name': 'Bend_MI'}]}).encode(); text += b' ' * (-len(text) % 4)
                write(run / f'meshes-Test/export/{C}{card}.glb', b'glTF' + struct.pack('<II', 2, 20 + len(text)) + struct.pack('<II', len(text), 0x4e4f534a) + text)
                write(at / 'Bend_MI.json', {'Textures': {}, 'Parameters': {'BlendMode': 2}}); write(at / 'Card_MI.json', definition)
                for name in pictures: write(at / (name + '.png'), name.encode())
                failed, _ = stage_pov.Stage(run, out).build(); self.assertEqual(failed, []); weapon, = json.loads((out / 'pov-manifest.json').read_text(encoding='utf-8'))['weapons']; found = weapon.get('scope_picture')
                if found: self.assertEqual([(out / found[key]['file']).read_bytes() for key in ('picture', 'mask')], [b'Card_DF', b'Card_AEM'])
                return found and found['clip']
        textures = {role: f'/Game/{GUN}/S0/1P/Materials/{name}.{name}' for role, name in (('Albedo', 'Card_DF'), ('AEM', 'Card_AEM'))}; cut = {'BlendMode': 1, 'Properties': {'BasePropertyOverrides': {'OpacityMaskClipValue': .4}}}
        self.assertEqual(made({'Textures': textures, 'Parameters': cut}), .4); self.assertAlmostEqual(made({'Textures': textures, 'Parameters': {'BlendMode': 1}}), 1 / 3)
        self.assertEqual(made({'Textures': textures, 'Parameters': cut}, slot='None'), .4)  # the mesh names no material, the weapon has one for it
        self.assertIsNone(made({'Textures': textures, 'Parameters': {'BlendMode': 0}}))  # a card that is not cut out would hide everything
        self.assertIsNone(made({'Textures': textures, 'Parameters': cut}, ('Card_DF',))); self.assertIsNone(made({'Textures': {'Albedo': textures['Albedo']}, 'Parameters': cut}))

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
