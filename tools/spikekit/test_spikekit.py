"""Tests for the spike kit: the jobs it chooses and the library it stages, on a small made-up game (no game files).

Run: python -B -m unittest tools/spikekit/test_spikekit.py"""
import hashlib, json, struct, sys, tempfile, unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import spikekit, stage_spike

C = 'ShooterGame/Content/'
BOMB, TOY, ORBS = 'Equippables/Bomb/', 'Equippables/Totems/Toy/', 'GameObjects/CollectibleOrbs/'
ARMS, BODY, SPIKE, TOYS = 'Characters/_Core/1P/Models/FP_Core_Skeleton', 'Characters/_Core/3P/Models/Core_Skeleton', BOMB + 'S0/1P/Models/Spike_Skeleton', TOY + 'Toy_Skeleton'
ONE, THREE = BOMB + 'S0/1P/Anims/', BOMB + 'S0/3P/Anims/'
HANDS, OBJECT = 'Comp_FXC_PlayAnimation_ShooterCharacter_C', 'Comp_FXC_PlayAnimation_Equippable_C'
CLEAN = {'Failed': False, 'NetworkEnabled': False, 'GameLaunched': False, 'ContainersUnchanged': True, 'MappingSha256': 'm'}


def sha(data): return hashlib.sha256(data).hexdigest()
def game(package): return {'ObjectPath': f'/Game/{package}.0'}
def table(name, **slots): return {name: [{'Key': f"Class'/Script/ShooterGame.{slot}'", 'Value': game(package)} for slot, package in slots.items()]}
def default(package, properties, parent=None): return {'Type': spikekit.leaf(package) + '_C', 'Name': f'Default__{spikekit.leaf(package)}_C', 'Flags': 'RF_ClassDefaultObject', **({'Template': game(parent)} if parent else {}), 'Properties': properties}
def part(name, kind, **properties): return {'Type': kind, 'Name': name, 'Properties': properties}
def plays(kind, **views): return part('Play_GEN_VARIABLE', kind, **{f'{view}_Animation': game(package) for view, package in ((key[1:], value) for key, value in views.items())})


CLASSES = {
    spikekit.CARRIED: [default(spikekit.CARRIED, {**table('CharacterAnims1P', IdleBaseAnimSlot1P=ONE + 'Hold', IdleAdditiveAnimSlot1P=ONE + 'HoldAdd'), **table('CharacterAnimsUpperBody3P', IdleBaseUpperBody3P=THREE + 'TP_Hold_UB'),
                                                  'EquippableAttachPoint3P': 'L_WeaponMasterSocket', 'ScaleOnGround': 1.5}),
                       part('WeaponMesh1P', 'SkeletalMeshComponent', SkeletalMesh=game(BOMB + 'Spike')), part('WeaponMesh3P', 'SkeletalMeshComponent', SkeletalMesh=game(BOMB + 'Spike'), AnimationData={'AnimToPlay': game(THREE + 'EQTP_Idle')}),
                       part('Equip_GEN_VARIABLE', 'EquipState', Effect=game(spikekit.EQUIP), Use=game(spikekit.PLANT))],
    spikekit.DEFUSER: [default(spikekit.DEFUSER, table('CharacterAnims1P', IdleBaseAnimSlot1P=ONE + 'Hold')), part('WeaponMesh1P', 'SkeletalMeshComponent', SkeletalMesh=game(BOMB + 'Defuser'))],
    spikekit.UNARMED: [default(spikekit.UNARMED, {})],
    spikekit.TOTEM_BASE: [default(spikekit.TOTEM_BASE, {**table('CharacterAnims1P', IdleBaseAnimSlot1P='Equippables/Totems/Idle'), 'EquippableAttachPoint1P': 'R_WeaponPointSocket'})],
    TOY + 'Equippable_Toy': [default(TOY + 'Equippable_Toy', {}, spikekit.TOTEM_BASE), part('WeaponMesh1P', 'SkeletalMeshComponent', SkeletalMesh=game(TOY + 'Toy'), RelativeRotation={'Yaw': 90})],
    'Equippables/Totems/Bare/Equippable_Bare': [default('Equippables/Totems/Bare/Equippable_Bare', {}, spikekit.TOTEM_BASE)],
    'Equippables/Totems/Other/Equippable_Other': [default('Equippables/Totems/Other/Equippable_Other', {})],
    spikekit.EQUIP: [plays(HANDS, _1P=ONE + 'Draw_Montage', _3P=THREE + 'TP_Draw_Montage'), {**plays(OBJECT, _1P=ONE + 'EQ_Draw_Montage'), 'Name': 'Object_GEN_VARIABLE'}],
    spikekit.PLANT: [plays(HANDS, _1P=ONE + 'Plant_Montage', _3P=THREE + 'TP_Plant_Montage'), {**plays(OBJECT, _1P=ONE + 'EQ_Plant_Montage', _3P=THREE + 'EQTP_Plant_Montage'), 'Name': 'Object_GEN_VARIABLE'},
                     part('CurveFloat_0', 'CurveFloat', FloatCurve={'Keys': [{'Time': 0}, {'Time': 2.1, 'Value': 0}, {'Time': 2.13, 'Value': 5}]})],
    spikekit.DEFUSE: [plays(HANDS, _1P=ONE + 'Defuse_Montage')],
    ORBS + 'FXC_UseOrb': [plays(HANDS, _1P=ONE + 'Draw_Montage', _3P=THREE + 'TP_Full_Montage')],
    ORBS + 'FXC_Orb_AtLocation': [plays(HANDS, _1P=ONE + 'Draw_Montage')], ORBS + 'FXC_Light': [part('Light', 'PointLight')],
    TOY + 'FXC_Toy_Action': [plays(HANDS, _1P=TOY + 'Wave_Montage'), {**plays(OBJECT, _1P=TOY + 'Toy_Wave_Montage'), 'Name': 'Object_GEN_VARIABLE'}],
    'GameModes/Bomb/PlantedBomb': [default('GameModes/Bomb/PlantedBomb', {'BombTickSecondsNormal': 1.0, 'BombTickSecondsFast': .5, 'BombTickSecondsFaster': .25, 'BombTickSecondsFastest': .15000000596046448, 'BombTickSecondsDetonation': .1, 'BombExplodeTotalTime': 45.0}),
                                   part('Bomb_Spike_GEN_VARIABLE', 'SkeletalMeshComponent', SkeletalMesh=game(BOMB + 'Spike'), AnimationData={'AnimToPlay': game(THREE + 'EQTP_Plant_Idle')}, RelativeScale3D={'X': 1.25, 'Y': 1.25, 'Z': 1.25})],
    spikekit.PLANTED: [default(spikekit.PLANTED, {'FirstBombTickSpeedUpTimeRemaining': 20.0, 'SecondBombTickSpeedUpTimeRemaining': 10.0, 'ThirdBombTickSpeedUpTimeRemaining': 5.0, 'DetonationBombTickSpeedUpTimeRemaining': 1.0}, 'GameModes/Bomb/PlantedBomb')],
}
WING = spikekit.CREATURE + '_Skeleton'
MESHES = {spikekit.CREATURE: (WING, ['Shell_MI']), BOMB + 'Spike': (SPIKE, ['Shell_MI', 'Lamp_MI', 'Core_MI']), BOMB + 'Defuser': (SPIKE, ['Shell_MI', 'Odd_MI']), TOY + 'Toy': (TOYS, ['Shell_MI', 'Rose_MI'])}
TRITIUM = {'Tritium Color': {'R': .75, 'G': 9, 'B': 15, 'A': 0}}
MATERIALS = {'Shell_MI': {'Textures': {'Albedo': f'/Game/{BOMB}Shell_DF.Shell_DF', 'Weird': f'/Game/{BOMB}Weird.Weird'}, 'Parameters': {'Properties': {'BasePropertyOverrides': {'TwoSided': True}}}},
             'Rose_MI': {'Textures': {'Base': f'/Game/{BOMB}Shell_DF.Shell_DF'}, 'Parameters': {}},
             'Lamp_MI': {'Textures': {}, 'Parameters': {'Colors': TRITIUM, 'Scalars': {'EmissivePower': 0.0}}}, 'Core_MI': {'Textures': {}, 'Parameters': {'Colors': TRITIUM, 'Scalars': {'EmissivePower': 1.0}}}, 'Odd_MI': {'Textures': {}, 'Parameters': {}}}
# package: (skeleton, additive reference or None)
CLIPS = {spikekit.RESTING: (ARMS, None), ONE + 'Hold': (ARMS, None), ONE + 'HoldAdd': (ARMS, ONE + 'Hold'), ONE + 'Draw': (ARMS, None), ONE + 'Plant': (ARMS, None), ONE + 'Defuse': (ARMS, None), 'Equippables/Totems/Idle': (ARMS, None), TOY + 'Wave': (ARMS, None),
         ONE + 'EQ_Draw': (SPIKE, None), ONE + 'EQ_Plant': (SPIKE, None), THREE + 'EQTP_Plant': (SPIKE, None), THREE + 'EQTP_Idle': (SPIKE, None), THREE + 'EQTP_Plant_Idle': (SPIKE, None), THREE + 'EQTP_Defuse01_Idle': (SPIKE, None), THREE + 'EQTP_Defuse02_Idle': (SPIKE, None), spikekit.CREATURE_RUN: (WING, None), TOY + 'Toy_Wave': (TOYS, None)}
MONTAGES = {name + '_Montage': name for name in (ONE + 'Draw', ONE + 'Plant', ONE + 'Defuse', TOY + 'Wave', ONE + 'EQ_Draw', ONE + 'EQ_Plant', THREE + 'EQTP_Plant', TOY + 'Toy_Wave')}
LISTING = [f'{C}{path}.uasset' for path in (*CLASSES, *CLIPS, *MONTAGES, spikekit.CREATURE, 'Characters/Other/S0/Ability_1/FXC_Other_Cast', TOY + 'FXC_Toy_ModeViewer')]
SOCKETS = [{'Name': name, 'Bone': bone, 'RelativeLocationUECm': [0, 0, 0], 'RelativeRotationUEDeg': {'Pitch': 90, 'Yaw': 0, 'Roll': -90}, 'RelativeScale': [1, 1, 1]} for name, bone in (('R_WeaponPointSocket', 'R_WeaponPoint'), ('L_WeaponMasterSocket', 'L_WeaponMaster'), ('Bomb', 'Spine3'))]


def write(path, data):
    path.parent.mkdir(parents=True, exist_ok=True); path.write_bytes(data if isinstance(data, bytes) else json.dumps(data).encode()); return path


def glb(materials):
    document = json.dumps({'asset': {'version': '2.0'}, 'nodes': [{'name': 'L_WeaponMaster'}], 'materials': [{'name': name} for name in materials]}).encode(); document += b' ' * (-len(document) % 4)
    return b'glTF' + struct.pack('<II', 2, 20 + len(document)) + struct.pack('<II', len(document), 0x4e4f534a) + document


def models(root, job):
    for item in job['items']:
        package = item['path'][len(C):-7]
        if item['kind'] == 'metadata':
            for index, row in enumerate(CLASSES.get(package, [])): write(root / 'metadata' / C / f'{package}--{index:04d}--{row["Name"]}.json', row)
        elif package in MESHES:
            skeleton, materials = MESHES[package]; write(root / 'export' / C / (package + '.glb'), glb(materials)); write(root / 'export' / C / (BOMB + 'Shell_DF.png'), b'picture')
            write(root / 'info' / C / (package + '.mesh-info.json'), {'SourcePackage': C + package, 'SkeletonPath': f'/Game/{skeleton}.X', 'MaterialSlots': [{'Slot': 'Slot_' + name, 'Material': f'/Game/{BOMB}{name}.{name}'} for name in materials]})
            for name in materials: write(root / 'export' / C / (BOMB + name + '.json'), MATERIALS[name])
    write(root / 'export-results.json', {'Schema': 'mvm-bounded-job-export-1', **CLEAN})


def animations(root, job):
    skeleton = job['skeleton'][len(C):-7]; bones = ['Root', 'Hand']; outputs, items, done = [], [], set()
    def put(rel, data): outputs.append({'Path': rel, 'Sha256': sha(write(root / rel, data).read_bytes())}); return rel
    def clip(package):
        if package in done: return
        done.add(package); reference = CLIPS[package][1]; raw = b''.join(struct.pack('<10f', 0, 0, 0, 1, frame, bone, 0, 1, 1, 1) for frame in range(3) for bone in range(2)); put(f'anims/{C}{package}.f32', raw)
        document = {'Name': spikekit.leaf(package), 'SourcePath': f'{C}{package}.uasset', 'NumFrames': 3, 'SequenceLength': 1.0, 'IsAdditive': reference is not None, 'AdditiveAnimType': 'AAT_LocalSpaceBase' if reference else 'AAT_None', 'RefPoseSeq': f'/Game/{reference}.X' if reference else None,
                    'RefFrameIndex': 0, 'SkeletonPath': f'/Game/{skeleton}.X', 'SkeletonBones': 2, 'Bones': [{'Name': bone, 'SourceTrackPresent': True} for bone in bones], 'Frames': {'File': f'anims/{C}{package}.f32', 'Sha256': sha(raw)}}
        put(f'anims/{C}{package}.json', document); items.append({'Path': f'{C}{package}.uasset', 'AssetType': 'AnimSequence', 'Export': {'Sequence': C + package, 'File': f'anims/{C}{package}.json'}})
        if reference: clip(reference)
    for item in job['items']:
        package = item['path'][len(C):-7]
        if package in CLIPS and CLIPS[package][0] == skeleton: clip(package)
        elif package in MONTAGES and CLIPS[MONTAGES[package]][0] == skeleton:
            clip(MONTAGES[package]); summary = {'Name': spikekit.leaf(package), 'LengthSeconds': 2.0, 'RateScale': 1, 'CompositeSections': [{'Name': 'Default', 'Next': 'None', 'TimeSeconds': 0}],
                                               'Slots': [{'Slot': 'BaseSlot', 'Segments': [{'Animation': f'/Game/{MONTAGES[package]}.X', 'StartPos': 0, 'AnimStartTime': 0, 'AnimEndTime': 1, 'AnimPlayRate': 1, 'LoopingCount': 2}]}]}
            items.append({'Path': item['path'], 'AssetType': 'AnimMontage', 'Summary': put(f'anims/{C}{package}.montage.json', summary), 'Raw': put(f'metadata/{C}{package}.raw.json', {'Properties': {'BlendOut': {'BlendTime': .1}}})})
        else: items.append({'Path': item['path'], 'Skipped': 'other skeleton'})
    info = put('info/skeleton.json', {'Bones': [{'Name': bone, 'ParentIndex': index - 1, 'RotationUEQuat': [0, 0, 0, 1], 'TranslationUECm': [0, 0, 0], 'Scale3D': [1, 1, 1]} for index, bone in enumerate(bones)], 'BoneTranslationRetargeting': ['Animation'] * 2, 'Sockets': SOCKETS})
    write(root / 'export-results.json', {'Schema': 'mvm-animation-export-1', 'JobSchema': 'animation-export-job/1', 'Failed': False, 'Skeleton': {'Skeleton': C + skeleton, 'File': info}, 'Outputs': outputs, 'Items': items})


def body_library(folder):
    clip = lambda name: {'name': name, 'sourcePath': f'{C}{THREE}{name}.uasset'}; clips = [clip(name) for name in ('TP_Hold_UB', 'TP_Draw_UB', 'TP_Draw_LB', 'TP_Plant_UB', 'TP_Full')]
    montage = lambda name, **slots: {'name': name, 'sourcePath': f'{C}{THREE}{name}.uasset', 'lengthSeconds': 1.0, 'rateScale': 1.0, 'nativeMontageProperties': {'BlendIn': {'BlendTime': 0.0}}, 'sections': [{'name': 'Default', 'next': 'None', 'timeSeconds': 0}],
                                     'slots': [{'slot': slot, 'segments': [{'clipIndex': index, 'startPos': 0, 'animStartTime': 0, 'animEndTime': 1, 'playRate': 1, 'loopingCount': 1}]} for slot, index in slots.items()]}
    write(folder / 'clips-library.json', {'clips': clips, 'montages': [montage('TP_Draw_Montage', UpperBody=1, LowerBody=2), montage('TP_Plant_Montage', UpperBody=3, LowerBody=None), montage('TP_Full_Montage', DefaultSlot=4)], 'binary': {'sha256': 'b'}, 'skeleton': {'sockets': SOCKETS}})
    return folder


class SpikeKitTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(); self.addCleanup(folder.cleanup); self.root = Path(folder.name); self.work = self.root / 'run'; self.jobs = {}; self.broken = {}

    def export(self, kind, document, name):
        self.jobs[name] = document
        if name in self.broken: return self.broken[name]
        (animations if kind == 'clip' else models)(self.work / name[:-len('.job.json')], document)
        return None

    def prepare(self): self.work.mkdir(exist_ok=True); return spikekit.prepare(self.work, LISTING, self.export)
    def stage(self): return stage_spike.Stage(self.work, body_library(self.root / 'body')).build(self.root / 'made')
    def packages(self, name): return [item['path'][len(C):-7] for item in self.jobs[name]['items']]

    def test_the_jobs_follow_what_the_classes_name(self):
        self.assertIsNone(self.prepare())
        self.assertEqual(sorted(self.jobs), ['arms-clips.job.json', 'arms-totems-clips.job.json', 'classes-1.job.json', 'creature-clips.job.json', 'models-creature.job.json', 'models-spike.job.json', 'models-totems.job.json', 'object-Spike_Skeleton-clips.job.json', 'object-Toy_Skeleton-clips.job.json'])
        self.assertNotIn('Characters/Other/S0/Ability_1/FXC_Other_Cast', self.packages('classes-1.job.json')); self.assertIn(ORBS + 'FXC_UseOrb', self.packages('classes-1.job.json'))
        self.assertEqual((self.packages('models-spike.job.json'), self.packages('models-totems.job.json')), ([BOMB + 'Spike', BOMB + 'Defuser'], [TOY + 'Toy']))
        self.assertCountEqual(self.packages('arms-clips.job.json'), [spikekit.RESTING, ONE + 'Hold', ONE + 'HoldAdd', ONE + 'Defuse_Montage', ONE + 'Draw_Montage', ONE + 'Plant_Montage'])
        self.assertCountEqual(self.packages('object-Spike_Skeleton-clips.job.json'), [ONE + 'EQ_Draw_Montage', ONE + 'EQ_Plant_Montage', THREE + 'EQTP_Plant_Montage', THREE + 'EQTP_Plant_Idle', THREE + 'EQTP_Defuse01_Idle', THREE + 'EQTP_Defuse02_Idle', THREE + 'EQTP_Idle'])

    def test_many_classes_are_read_in_parts(self):
        jobs = spikekit.class_jobs(LISTING + [f'{C}{TOY}FXC_Extra{n}.uasset' for n in range(300)]); self.assertEqual(len(jobs['classes-1.job.json']['items']), 256); self.assertEqual(len(jobs), 2)
        with self.assertRaises(ValueError): spikekit.class_jobs([path for path in LISTING if 'BombEquippable' not in path])

    def test_a_whole_library(self):
        self.prepare(); manifest = self.stage(); library = self.root / 'made'
        first = {row['equipment_class']: row for row in manifest['first_person']}; spike = first['BombEquippable']
        self.assertEqual(sorted(first), ['BombEquippable', 'Bomb_Defuser', 'Equippable_Bare', 'Equippable_Toy', 'Equippable_Unarmed'])  # not the one that is no totem
        self.assertEqual((spike['rig'], spike['rig_lit'], spike['slots']), ('BombEquippable', 'BombEquippableLit', {'arms_reference': 'Hold', 'arms_idle': 'HoldAdd', 'gun_idle': 'EQ_Draw_End'}))
        self.assertEqual([(row['action'], row['target'], [part['start_pos'] for part in row['segments']], row['blend_in'], row['blend_out']) for row in spike['montages']],
                         [('equip', 'arms', [0, 1.0], .25, .1), ('equip', 'gun', [0, 1.0], .25, .1), ('plant', 'arms', [0, 1.0], .25, .1), ('plant', 'gun', [0, 1.0], .25, .1)])  # a repeat is a segment of its own; no blend named = the engine's default
        self.assertEqual((first['Equippable_Unarmed']['rig'], first['Equippable_Unarmed']['slots']), (None, {'arms_reference': 'FP_Core_NullBase'})); self.assertIsNone(first['Equippable_Bare']['rig'])
        self.assertEqual({row['action'] for row in first['Bomb_Defuser']['montages']}, {'defuse'})
        held = {row['equipment_class']: row for row in manifest['third_person']['held']}; self.assertEqual((held['BombEquippable']['bone'], held['BombEquippable']['clip'], held['Equippable_Toy']['bone']), ('L_WeaponMaster', 'EQTP_Idle', 'R_WeaponPoint'))
        self.assertAlmostEqual(held['Equippable_Toy']['component_relative']['rotation_ue_quat'][2], 2 ** -.5); self.assertEqual(manifest['third_person']['back']['bone'], 'Spine3')
        bodies = {row['equipment_class']: row for row in manifest['third_person']['bodies']}; self.assertEqual(bodies['BombEquippable']['slots'], {'upper_idle': 'TP_Hold_UB'})
        self.assertEqual([(row['action'], row['target'], row['segments'][0]['clip']) for row in bodies['BombEquippable']['montages']], [('equip', 'upper', 'TP_Draw_UB'), ('equip', 'lower', 'TP_Draw_LB'), ('plant', 'upper', 'TP_Plant_UB')])
        self.assertEqual({(row['action'], row['target']) for row in manifest['effects']['first_person']}, {('FXC_UseOrb', 'arms'), ('FXC_Toy_Action', 'arms'), ('FXC_Toy_Action', 'gun')})
        self.assertEqual({(row['action'], row['target']) for row in manifest['effects']['body']}, {('FXC_UseOrb', 'upper'), ('FXC_UseOrb', 'lower')})  # one slot for the whole body moves both halves
        poses = manifest['world']['poses']; self.assertEqual({name: (pose['clip'], pose['component_relative']['scale'][0]) for name, pose in poses.items()}, {'dropped': ('EQTP_Idle', 1.5), 'planted': ('EQTP_Plant_Idle', 1.25), 'defuse_first': ('EQTP_Defuse01_Idle', 1.25), 'defuse_second': ('EQTP_Defuse02_Idle', 1.25)})
        self.assertEqual(manifest['world']['light'], {'fuse_seconds': 45.0, 'beeps': [[45.0, 1.0], [20.0, .5], [10.0, .25], [5.0, .15], [1.0, .1]], 'plant_power': [[0, 0], [2.1, 0], [2.13, 5]]})
        self.assertEqual([row['part'] for row in manifest['left_out']], ['Equippable_Bare']); self.assertTrue(any('Equippable_Toy' in note for note in manifest['notes']))
        for path in library.rglob('*'):
            if path.is_file() and path.parent.name == 'library': self.assertEqual(path.stem, sha(path.read_bytes()))
        binary = (library / 'spike-animations.bin').read_bytes(); self.assertEqual((binary[:8], manifest['animation_binary']['sha256']), (b'MVMPOV01', sha(binary)))
        for row in manifest['clips']: self.assertLessEqual(row['byte_offset'] + row['frames'] * len(row['bones']) * 40, len(binary))

    def test_a_held_object_stays_as_its_drawing_leaves_it(self):
        self.prepare(); manifest = self.stage(); clips = {(row['target'], row['name']): row for row in manifest['clips']}; whole, rest = clips['gun', 'EQ_Draw'], clips['gun', 'EQ_Draw_End']
        self.assertEqual((rest['frames'], rest['byte_offset'] - whole['byte_offset']), (1, 2 * 2 * 40)); binary = (self.root / 'made' / 'spike-animations.bin').read_bytes()
        self.assertEqual(struct.unpack_from('<10f', binary, rest['byte_offset'])[4:6], (2, 0))  # the third of three frames, its first bone
        self.assertNotIn('gun_idle', next(row for row in manifest['first_person'] if row['equipment_class'] == 'Bomb_Defuser')['slots'])

    def test_the_lamps_are_dark_until_a_plant(self):
        self.prepare(); manifest = self.stage(); rigs = {row['code']: {material['name']: material for material in row['materials']} for row in manifest['rigs']}
        emission = lambda material: (material['native_parameters']['Colors'].get('Emissive Color') or {}).get('B', 0)
        self.assertEqual((emission(rigs['BombEquippable']['Lamp_MI']), emission(rigs['BombEquippable']['Core_MI']), emission(rigs['BombEquippableLit']['Lamp_MI'])), (0, 15, 15))
        self.assertEqual(manifest['world']['lamps'], [{'name': 'Lamp_MI', 'colour': [.75, 9, 15]}])
        shell = rigs['BombEquippable']['Shell_MI']; self.assertEqual((sorted(shell['textures']), shell['double_sided']), (['Albedo'], True)); self.assertEqual(shell['base_color'], shell['textures']['Albedo'])
        self.assertEqual(rigs['Equippable_Toy']['Rose_MI']['base_color'], shell['base_color'])  # a surface picture that is only called its base
        self.assertEqual(next(row for row in manifest['rigs'] if row['code'] == 'Bomb_Defuser')['omitted_materials'], ['Odd_MI'])

    def test_the_spike_is_made_without_totems_that_fail(self):
        self.broken = {'models-totems.job.json': 'No such package', 'arms-totems-clips.job.json': 'Broken'}
        self.assertIsNone(self.prepare()); manifest = self.stage()
        self.assertEqual([row['equipment_class'] for row in manifest['first_person']], ['BombEquippable', 'Bomb_Defuser', 'Equippable_Unarmed'])
        self.assertEqual({row['part'] for row in manifest['left_out']}, {'models-totems', 'arms-totems-clips', 'Equippable_Toy', 'Equippable_Bare'})

    def test_no_spike_without_its_own_files(self):
        for name in ('classes-1.job.json', 'models-spike.job.json', 'arms-clips.job.json'):
            with self.subTest(name=name): self.broken = {name: 'Broken'}; self.assertEqual(self.prepare(), 'Broken')

    def test_a_creature_carries_the_spike(self):
        self.prepare(); found = self.stage()['third_person']['creatures']; self.assertEqual((self.packages('models-creature.job.json'), self.packages('creature-clips.job.json')), ([spikekit.CREATURE], [spikekit.CREATURE_RUN]))
        self.assertEqual([(row['mesh'], row['bone'], row['object'], row['run']) for row in found], [('/Game/' + spikekit.CREATURE, 'L_WeaponMaster', 'BombEquippable', spikekit.leaf(spikekit.CREATURE_RUN))])

    def test_the_spike_is_made_without_its_creature(self):
        self.broken = {'models-creature.job.json': 'No such package'}; self.assertIsNone(self.prepare()); manifest = self.stage()
        self.assertEqual((manifest['third_person']['creatures'], [row['part'] for row in manifest['left_out'] if 'creature' in row['part']]), ([], ['models-creature'])); self.assertNotIn('creature-clips.job.json', self.jobs)

    def test_a_changed_clip_is_refused(self):
        self.prepare(); path = next(self.work.rglob('Plant.f32')); path.write_bytes(path.read_bytes()[:-4] + b'\0\0\0\0')
        with self.assertRaises(ValueError): self.stage()
        self.assertFalse((self.root / 'made').exists())


if __name__ == '__main__':
    unittest.main()
