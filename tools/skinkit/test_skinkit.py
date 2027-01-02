"""Tests for the skin kit: what a recorded skin is made of, its folder, and the run that goes on where it was stopped. Made-up data only (no game files).

Run: python -B -m unittest tools/skinkit/test_skinkit.py"""
import contextlib, hashlib, io, json, re, struct, sys, tempfile, unittest, zlib
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent))
import prepare_cosmetics, skinkit, stage_skin, stage_sight
import mk_common

C = 'ShooterGame/Content/'
GUN, SKINS, CORE = 'Equippables/Guns/Rifles/AK', 'Equippables/Guns/Rifles/AK/Gold', 'Equippables/Guns/_Core'
ARMS, RIG = skinkit.kit.ARMS_SKELETON, skinkit.kit.GUN_SKELETON
OWN = SKINS + '/Models/GN_AK_Gold_Skeleton'
SIGHT = 'Equippables/Guns/Attachments/RedDot'


def ref(package, index=0): return {'ObjectName': 'x', 'ObjectPath': f'/Game/{package}.{index}'}
def soft(package): return {'AssetPathName': f'/Game/{package}.{package.rsplit("/", 1)[-1]}', 'SubPathString': ''}
def default(name, parent=None, **properties): return {'Type': name + '_C', 'Name': f'Default__{name}_C', 'Flags': 'RF_Public | RF_ClassDefaultObject', 'Template': ref(parent, 3) if parent else {}, 'Properties': properties}
def slot(name, package): return {'Key': f"Class'/Script/ShooterGame.{name}'", 'Value': soft(package) if package else None}
def table(module, values): return {module: {'Table': {'Values': values}}}
def record(name): return f'/Game/{name}.{name.rsplit("/", 1)[-1]}'
def bodies(*sections): return [{'MaterialIndex': index, 'NumTriangles': count, 'bDisabled': False} for index, count in sections]


def png(width=2, height=2, pixel=(200, 100, 50, 255)): return stage_sight.write_png(width, height, bytes(pixel) * (width * height))


def glb(names, counts):
    """A mesh of one primitive per name; `counts` are its triangles."""
    document = {'asset': {'version': '2.0'}, 'materials': [{'name': name, 'pbrMetallicRoughness': {'baseColorTexture': {'index': 0}}} for name in names], 'textures': [{'source': 0}], 'images': [{'uri': 'x.png'}],
                'accessors': [{'count': 3 * count} for count in counts], 'meshes': [{'primitives': [{'attributes': {}, 'indices': index, 'material': index} for index in range(len(names))]}]}
    return stage_skin.glb_bytes(document, b'')


class Game:
    """A made-up installation: packages with their objects, meshes, materials and animations; `native` stands in for both exporters."""
    def __init__(self):
        self.objects, self.meshes, self.materials, self.bases, self.clips, self.jobs, self.dies_on, self.pictures = {}, {}, {}, {}, {}, [], set(), {}

    def mesh(self, name, slots, sections=((0, 1),), static=False, skeleton=None):
        rows = bodies(*sections)
        self.objects[name] = [{'Type': 'StaticMesh', 'Name': skinkit.leaf(name), 'Properties': {'StaticMaterials': [{'MaterialInterface': ref(slot) if slot else None} for slot in slots]}, 'RenderData': {'LODs': [{'Sections': rows}]}} if static else
                              {'Type': 'SkeletalMesh', 'Name': skinkit.leaf(name), 'SkeletalMaterials': [{'Material': ref(slot) if slot else None} for slot in slots], 'LODModels': [{'Sections': rows}]}]
        self.meshes[name] = (glb(['material'] * len(sections), [count for _, count in sections]), skeleton)

    def material(self, name, textures=(), colours=None): self.materials[name] = {'Textures': {role: record(f'{name}_{role}') for role in textures}, 'Parameters': {'Colors': colours or {}, 'Scalars': {'Emissive_Rotate': 0}}}; self.objects.setdefault(name, [])

    def clip(self, name, skeleton, frames=5, additive=None, seconds=1.0):
        self.clips[name] = (skeleton, frames, additive, seconds)
        self.objects[name] = [{'Type': 'AnimSequence', 'Name': skinkit.leaf(name), 'Properties': {'Skeleton': ref(skeleton), **({'AdditiveAnimType': 'EAdditiveAnimationType::AAT_LocalSpaceBase'} if additive else {})}}]

    def montage(self, name, *segments, rate=1):
        self.objects[name] = [{'Type': 'AnimMontage', 'Name': skinkit.leaf(name), 'Properties': {'Skeleton': ref(self.clips[segments[0][0]][0]), 'RateScale': rate, 'SlotAnimTracks': [{'AnimTrack': {'AnimSegments': [
            {'AnimReference': soft(clip), 'AnimStartTime': start, 'AnimEndTime': end, 'AnimPlayRate': speed, 'LoopingCount': 1} for clip, start, end, speed in segments]}}]}}]

    def native(self, tool, arguments, minutes):
        job, folder, _ = arguments; document = json.loads(Path(job).read_text(encoding='utf-8')); folder = Path(folder); folder.mkdir(parents=True); self.jobs.append((tool, [item['path'][len(C):-len('.uasset')] for item in document['items']]))
        if self.dies_on & set(self.jobs[-1][1]): return 134, ['the exporter stopped']
        return (self.assets if tool == 'character' else self.animations)(document, folder), []

    def assets(self, document, folder):
        results = []
        for item in document['items']:
            name = item['path'][len(C):-len('.uasset')]; error = None if name in self.objects else 'No game file is named so.'
            results.append({'Kind': item['kind'], 'Path': item['path'], 'Error': error})
            if error: continue
            if name in self.materials: base = self.bases.get(name); write(folder / f'materials/{C}{name}.properties.json', {'Properties': {'Parent': {'ObjectName': "MaterialInstanceConstant'x'", 'ObjectPath': f'/Game/{base}.0'} if base else {'ObjectName': "Material'x'", 'ObjectPath': '/Game/Master.0'}}})
            for index, row in enumerate(self.objects[name]): write(folder / f'metadata/{C}{name}--{index:04}--{row["Name"]}.json', row)
            if item['kind'] != 'export': continue
            shown = [name]
            if name in self.meshes:  # a mesh comes with its own materials
                data, skeleton = self.meshes[name]; write(folder / f'export/{C}{name}.glb', data); row = self.objects[name][0]
                shown = [skinkit.kit.package(slot.get('Material') or slot.get('MaterialInterface')) for slot in row.get('SkeletalMaterials') or row['Properties']['StaticMaterials']]
                if skeleton: write(folder / f'info/{C}{name}.mesh-info.json', {'SkeletonPath': record(skeleton), 'Bones': [{'Name': 'Root'}]})
            for material in filter(self.materials.get, shown):
                write(folder / f'export/{C}{material}.json', self.materials[material])
                for texture in self.materials[material]['Textures'].values(): write(folder / f'export/{C}{skinkit.kit.package(texture)}.png', self.pictures.get(skinkit.leaf(skinkit.kit.package(texture)), png()))
        write(folder / 'export-results.json', {'Results': results}); return int(any(row['Error'] for row in results))

    def animations(self, document, folder):
        items, outputs = [], []; skeleton = document['skeleton'][len(C):-len('.uasset')]
        write(folder / 'skeleton.json', {'Bones': [{'Name': 'Root', 'ParentIndex': -1, 'RotationUEQuat': [0, 0, 0, 1], 'TranslationUECm': [0, 0, 0], 'Scale3D': [1, 1, 1]}], 'BoneTranslationRetargeting': ['Animation']})
        def put(name):
            _, frames, additive, seconds = self.clips[name]; raw = b''.join(struct.pack('<10f', 0, 0, 0, 1, frame, 0, 0, 1, 1, 1) for frame in range(frames)); digest = hashlib.sha256(raw).hexdigest(); file = f'anims/{name}'
            write(folder / (file + '.f32'), raw)
            write(folder / (file + '.json'), {'Name': skinkit.leaf(name), 'SourcePath': f'{C}{name}.uasset', 'NumFrames': frames, 'SequenceLength': seconds, 'IsAdditive': bool(additive), 'AdditiveAnimType': 'AAT_LocalSpaceBase' if additive else 'AAT_None',
                                              'RefPoseSeq': record(additive) if additive else 'None', 'RefFrameIndex': 0, 'SkeletonPath': record(skeleton), 'SkeletonBones': 1, 'Bones': [{'Name': 'Root', 'SourceTrackPresent': True}], 'Frames': {'File': file + '.f32', 'Sha256': digest}})
            outputs.extend([{'Path': file + '.f32', 'Sha256': digest}, {'Path': file + '.json', 'Sha256': hashlib.sha256((folder / (file + '.json')).read_bytes()).hexdigest()}]); return {'Sequence': C + name, 'File': file + '.json'}
        for item in document['items']:
            name = item['path'][len(C):-len('.uasset')]; known = name in self.clips and self.clips[name][0] == skeleton; row = {'Path': item['path'], 'AssetType': 'AnimSequence', 'Error': None if known else 'No game file is named so.'}
            if known: row['Export'] = put(name); row['Reference'] = put(self.clips[name][2]) if self.clips[name][2] else None
            items.append(row)
        write(folder / 'export-results.json', {'Skeleton': {'File': 'skeleton.json'}, 'Items': items, 'Outputs': outputs, 'MappingSha256': 'm'}); return int(any(row['Error'] for row in items))


def write(path, data):
    path.parent.mkdir(parents=True, exist_ok=True); path.write_bytes(data if isinstance(data, bytes) else json.dumps(data).encode())


def made_up_game():
    """One gun with a skin of two levels and two colours, its own sight, silencer and rig; and a buddy."""
    game = Game(); objects = game.objects
    for name in ('Body', 'Trim', 'Gold', 'GoldBlue', 'Mag', 'Glass', 'Charm', 'Muzzle', 'MuzzleBlue', 'SightGold'): game.material(f'{SKINS}/Materials/{name}', ('Albedo', 'Normal', 'MRS-SM'))
    game.material(f'{SKINS}/Materials/Marks', colours={'ColorA': {'R': 1, 'G': .5, 'B': 0, 'A': 1}}); game.material(f'{SKINS}/Materials/Lens', ('Emissive_Base', 'Alpha_Base')); material = lambda name: f'{SKINS}/Materials/{name}'
    game.mesh(f'{GUN}/Models/GN_AK_Skelmesh', [material('Body')], skeleton=RIG); game.mesh(f'{SKINS}/Models/GN_AK_Gold_Core', [None], skeleton=RIG)
    game.mesh(f'{SKINS}/Models/GN_AK_Gold_Cosmetic', [material('Body'), material('Trim'), material('Body')], ((2, 4), (0, 2), (1, 1)), skeleton=OWN); game.mesh(f'{SKINS}/Models/TP_AK_Gold', [material('Body')], skeleton=RIG)
    game.mesh(f'{GUN}/Models/GN_AK_Magazine', [material('Mag')], static=True); game.mesh(f'{SKINS}/Models/GN_AK_Gold_Magazine', [material('Mag')], static=True)
    game.mesh(f'{SKINS}/Models/GN_Silencer', [material('Muzzle')], skeleton=SIGHT + '/Silencer_Skeleton'); game.mesh(f'{SKINS}/Models/GN_Silencer_Static', [material('Muzzle')], static=True)
    game.mesh(f'{SKINS}/Models/GN_Sight', [material('SightGold'), material('Marks')], ((0, 2), (1, 1)), skeleton=SIGHT + '/Sight_Skeleton'); game.mesh(f'{SKINS}/Models/LensPlane', [material('Lens')], static=True)
    game.mesh('Personalization/Buddies/Star/Star_Mesh', [material('Charm')], static=True); game.mesh(f'{SKINS}/Models/Outline', [material('Trim')], static=True)

    a = GUN + '/Anims/'
    for name in ('FP_IdlePose', 'FP_Walk_Ref', 'FP_Fire'): game.clip(a + name, ARMS)
    game.clip(a + 'FP_WalkAdd', ARMS, additive=a + 'FP_Walk_Ref'); game.clip(a + 'FP_RunAdd', ARMS, additive=a + 'FP_Walk_Ref'); game.clip(a + 'GN_Fire', RIG); game.clip(a + 'GN_Reload', RIG); game.clip(a + 'FP_Reload', ARMS, frames=11, seconds=2.0)
    game.clip(SKINS + '/Anims/GN_Gold_Pose', OWN); game.clip(SKINS + '/Anims/GN_Gold_IdleAdd', OWN, additive=SKINS + '/Anims/GN_Gold_Pose'); game.clip(SKINS + '/Anims/GN_Gold_Reload', OWN)
    game.montage(a + 'FP_Reload_Montage', (a + 'FP_Reload', .2, 1.8, 1), rate=2); game.montage(a + 'GN_Gold_Reload_Montage', (SKINS + '/Anims/GN_Gold_Reload', 0, 1, 1)); game.montage(a + 'GN_Reload_Montage', (a + 'GN_Reload', 0, .5, 1), (a + 'GN_Reload', 0, .5, 2))
    game.clip(SKINS + '/Anims/Sight_Open', SIGHT + '/Sight_Skeleton', frames=3, seconds=.2)

    objects[CORE + '/Gun'] = [default('Gun'), {'Type': 'SCS_Node', 'Name': 'SCS_Node_1', 'Properties': {'InternalVariableName': 'Magazine_1P', 'AttachToName': 'Magazine_Main'}}]
    play = lambda name, animation, rate=1: {'Type': 'Comp_C', 'Name': name + '_GEN_VARIABLE', 'Properties': {'1P_Animation': ref(animation), **({'1P_PlayRate': rate} if rate != 1 else {})}}
    state = lambda kind, name, key, *effects: {'Type': kind, 'Name': name + '_GEN_VARIABLE', 'Properties': {key: [{'Effect': {'EffectType': ref(effect)}} for effect in effects]}}
    objects[GUN + '/AK'] = [default('AK', CORE + '/Gun', CharacterAnims1P=[slot('IdleBaseAnimSlot1P', a + 'FP_IdlePose'), slot('WalkAnimSlot1P', a + 'FP_WalkAdd'), slot('RunAnimSlot1P', a + 'FP_RunAdd')], CharacterAnimsAltmode1P=[slot('IdleBaseAnimSlot1P', a + 'FP_IdlePose')]),
                             {'Type': 'SkeletalMeshComponent', 'Name': 'WeaponMesh1P', 'Properties': {'SkeletalMesh': ref(GUN + '/Models/GN_AK_Skelmesh')}},
                             {'Type': 'StaticMeshComponent', 'Name': 'Magazine_1P_GEN_VARIABLE', 'Properties': {'StaticMesh': ref(GUN + '/Models/GN_AK_Magazine', 2), 'RelativeLocation': {'X': 0, 'Y': 1, 'Z': 0}}},
                             state('FiringStateComponent', 'FiringState', 'StateEffects', GUN + '/FXC_Fire'), state('ReloadStateComponent', 'ReloadState', 'StateEffects', GUN + '/FXC_Reload')]
    objects[GUN + '/FXC_Fire'] = [default('FXC_Fire'), play('Arms', a + 'FP_Fire'), play('Gun', a + 'GN_Fire')]
    objects[GUN + '/FXC_Reload'] = [default('FXC_Reload'), play('Arms', a + 'FP_Reload_Montage'), play('Gun', a + 'GN_Reload_Montage')]
    objects[SKINS + '/FXC_Reload_Gold'] = [default('FXC_Reload_Gold', GUN + '/FXC_Reload'), play('Cosmetic', a + 'GN_Gold_Reload_Montage')]

    objects[GUN + '/AKPrimaryAsset'] = [default('AKPrimaryAsset', ForcedAttachments=[soft(GUN + '/ReflexRecord'), soft(GUN + '/SilencerRecord')])]
    objects[GUN + '/ReflexRecord'] = [default('ReflexRecord', Attachment=soft(SIGHT + '/Attachment_Base_Reflex_RedDot'))]; objects[GUN + '/SilencerRecord'] = [default('SilencerRecord', Attachment=soft(SIGHT + '/Silencer_Base'))]
    objects[SIGHT + '/Attachment_Base_Reflex_RedDot'] = [default('Attachment_Base_Reflex_RedDot', **{'1pReflexMesh': soft(SIGHT + '/Default_Sight'), 'SocketName': 'Reflex', 'Red Dot VFX': ref(SIGHT + '/Default_Lens')})]
    objects[SIGHT + '/Silencer_Base'] = [default('Silencer_Base', SocketName='Barrel', **{'1p Mesh': ref(SIGHT + '/Plain_Silencer'), 'Scale': {'X': 1.5, 'Y': 1.5, 'Z': 1.5}, 'MP5 Scale': {'X': 9, 'Y': 9, 'Z': 9}})]
    objects[SKINS + '/Sight_Gold'] = [default('Sight_Gold', SIGHT + '/Attachment_Base_Reflex_RedDot', **{'1pReflexMesh': soft(SKINS + '/Models/GN_Sight'), 'Red Dot VFX': ref(SKINS + '/FXC_Lens'), 'Red Dot Open': ref(SKINS + '/FXC_Open')})]
    objects[SKINS + '/Silencer_Gold'] = [default('Silencer_Gold', SIGHT + '/Silencer_Base', **{'1p Mesh': ref(SKINS + '/Models/GN_Silencer'), '3p Mesh': ref(SKINS + '/Models/GN_Silencer_Static', 2)})]
    objects[SKINS + '/Silencer_Blue'] = [default('Silencer_Blue', SKINS + '/Silencer_Gold', **{'1p MaterialOverrides': [ref(material('MuzzleBlue'))]})]
    objects[SKINS + '/FXC_Open'] = [default('FXC_Open', RedDot_Montage=ref(SKINS + '/Anims/Sight_Open'))]
    objects[SKINS + '/FXC_Lens'] = [default('FXC_Lens'), {'Type': 'Particles', 'Name': 'Particle_GEN_VARIABLE', 'Properties': {'Weapon Particle Info': [{'Particle_2_X': ref(SKINS + '/PS_Lens', 0), 'VFXAttachPoint_3_X': 'Lens', 'ParticleSpawnLocationOffset_4_X': {'X': 0, 'Y': 0, 'Z': 2}}]}}]
    objects[SKINS + '/PS_Lens'] = [{'Type': 'ParticleSystem', 'Name': 'PS_Lens', 'Properties': {'Emitters': [ref(SKINS + '/PS_Lens', 1)], 'NamedMaterialSlots': []}}, {'Type': 'Emitter', 'Name': 'E', 'Properties': {'LODLevels': [ref(SKINS + '/PS_Lens', 2)]}},
                                   {'Type': 'Level', 'Name': 'L', 'Properties': {'RequiredModule': ref(SKINS + '/PS_Lens', 3), 'Modules': [ref(SKINS + '/PS_Lens', 4)], 'TypeDataModule': ref(SKINS + '/PS_Lens', 5)}}, {'Type': 'Required', 'Name': 'R', 'Properties': {'Material': ref(material('Lens'))}},
                                   {'Type': 'ParticleModuleLifetime', 'Name': 'T', 'Properties': table('Lifetime', [0])}, {'Type': 'MeshData', 'Name': 'M', 'Properties': {'Mesh': ref(SKINS + '/Models/LensPlane', 2)}}]

    objects[SKINS + '/Skin_Gold'] = [default('Skin_Gold', **{'Weapon 1P Cosmetic': ref(SKINS + '/Models/GN_AK_Gold_Cosmetic'), 'Weapon 1P': ref(SKINS + '/Models/GN_AK_Gold_Core'), 'Weapon 3P': ref(SKINS + '/Models/TP_AK_Gold'), 'Magazine 1P': ref(SKINS + '/Models/GN_AK_Gold_Magazine', 2),
                                      'Character 1P AnimationOverridesMap': [slot('RunAnimSlot1P', None)], 'Cosmetic Gun 1P Animation Overrides Map': [slot('IdleAnimSlotGun1P', SKINS + '/Anims/GN_Gold_IdleAdd')],
                                      'VFX Meshes': [{'Mesh_2_X': ref(SKINS + '/Models/Outline', 2), 'AttachSocket_6_X': 'None', 'Material_9_X': None, 'Offset_17_X': {'X': 0, 'Y': 0, 'Z': 3}, 'Rotation_18_X': {'Pitch': 0, 'Yaw': 0, 'Roll': 0}, 'Scale_21_X': {'X': 2, 'Y': 2, 'Z': 2}}],
                                      'EffectContainerOverrides': [{'Key': record(GUN + '/FXC_Reload') + '_C', 'Value': ref(SKINS + '/FXC_Reload_Gold')}]})]
    objects['Equippables/Melee/Ability_Melee_Base'] = [default('Ability_Melee_Base')]; knife = 'Equippables/Melee/_Core/'
    objects[knife + 'Plain_PrimaryAsset'] = [default('Plain_PrimaryAsset', Levels=[soft(knife + 'Plain_Lv1_PrimaryAsset')])]; objects[knife + 'Plain_Lv1_PrimaryAsset'] = [default('Plain_Lv1_PrimaryAsset', SkinAttachment=soft(knife + 'Plain_Skin'))]
    objects[knife + 'Plain_Skin'] = [default('Plain_Skin', Socket='Root')]; objects[knife + 'Plain_Standard'] = [default('Plain_Standard')]
    objects[SKINS + '/Chroma_Blue'] = [default('Chroma_Blue', MaterialOverrides=[None, None, ref(material('GoldBlue'))], **{'VFX Spawned Mesh Material Override': [ref(material('GoldBlue'))], '3p Material Overrides': [ref(material('GoldBlue'))]})]
    objects[SKINS + '/Gold_UI'] = [default('Gold_UI', DisplayName={'LocalizedString': 'Gold\nRifle '})]; skins, levels = SKINS + '/Gold_PrimaryAsset', [SKINS + f'/Levels/Gold_Lv{n}_PrimaryAsset' for n in (1, 2, 3)]
    objects[skins] = [default('Gold_PrimaryAsset', UIData=ref(SKINS + '/Gold_UI'), Levels=[soft(level) for level in levels], Chromas=[soft(SKINS + '/Gold_Standard'), soft(SKINS + '/Gold_Blue')], DefaultChroma=soft(SKINS + '/Gold_Standard'),
                              AttachmentOverrides=[{'Key': record(SIGHT + '/Attachment_Base_Reflex_RedDot') + '_C', 'Value': soft(SKINS + '/Sight_Gold')}, {'Key': record(SIGHT + '/Silencer_Base') + '_C', 'Value': soft(SKINS + '/Silencer_Gold')}])]
    objects[levels[0]] = [default('Gold_Lv1_PrimaryAsset')]; objects[levels[1]] = [default('Gold_Lv2_PrimaryAsset', SkinAttachment=soft(SKINS + '/Skin_Gold'), UIData=ref(SKINS + '/Gold_Lv2_UI'))]; objects[SKINS + '/Gold_Lv2_UI'] = [default('Gold_Lv2_UI', DisplayName={'LocalizedString': 'Gold Rifle Level 2\nGlows for the leader'})]; objects[levels[2]] = [default('Gold_Lv3_PrimaryAsset')]
    objects[SKINS + '/Gold_Standard'] = [default('Gold_Standard')]
    objects[SKINS + '/Gold_Blue'] = [default('Gold_Blue', EquippableSkinChroma=soft(SKINS + '/Chroma_Blue'), AttachmentOverrides=[{'Key': record(SIGHT + '/Silencer_Base') + '_C', 'Value': soft(SKINS + '/Silencer_Blue')}])]
    star = 'Personalization/Buddies/Star/'
    objects[star + 'Star_PrimaryAsset'] = [default('Star_PrimaryAsset')]; objects[star + 'Star_Lv1'] = [default('Star_Lv1', CharmAttachment=soft(star + 'Star_Charm'))]
    objects[star + 'Star_Charm'] = [default('Star_Charm', Charm=soft(star + 'Star_Mesh'))]
    return game


def layer(*levels, chroma='Gold_Blue', charm=True):
    """The cosmetics layer of a made-up replay: one gun per level."""
    rows, weapons = [], []
    for index, level in enumerate(levels):
        names = {'skin': record(SKINS + '/Gold_PrimaryAsset'), 'level': record(SKINS + f'/Levels/Gold_Lv{level}_PrimaryAsset'), 'chroma': record(f'{SKINS}/{chroma}')}; key = skinkit.tuple_key(**names)
        rows.append({'key': key, **names, 'class_path': '/Game/' + GUN + '/AK', 'primary': record(GUN + '/AKPrimaryAsset'), 'weapon_guids': [index]})
        fields = {'charm': {'path': record('Personalization/Buddies/Star/Star_PrimaryAsset')}, 'charm_level': {'path': record('Personalization/Buddies/Star/Star_Lv1')}} if charm else {}
        weapons.append({'guid': index, 'appearance_states': [{'time_ms': 0, 'asset_tuple_key': key, 'fields': fields}]})
    return {'asset_tuples': rows, 'weapons': weapons}


class PlanTests(unittest.TestCase):
    def setUp(self):
        self.folder = tempfile.TemporaryDirectory(); self.addCleanup(self.folder.cleanup); self.game = made_up_game(); root = Path(self.folder.name) / 'all'
        self.game.assets({'items': [{'path': f'{C}{name}.uasset', 'kind': 'metadata'} for name in self.game.objects]}, root); self.resolver = skinkit.Resolver(skinkit.Packages([root], {SIGHT + '/Default_Sight': 'x'}))

    def plan(self, level=2, **arguments): return self.resolver.plan(skinkit.wanted([layer(level, **arguments)])[0][0])

    def test_meshes_and_colours(self):
        plan = self.plan(); self.assertEqual((plan['status'], plan['weapon_code'], plan['names']['skin'], plan['left_out']), ('skin', 'AK', 'Gold Rifle', []))
        self.assertEqual((plan['first']['mesh'], plan['core']['mesh'], plan['third']['mesh']), tuple(SKINS + '/Models/' + name for name in ('GN_AK_Gold_Cosmetic', 'GN_AK_Gold_Core', 'TP_AK_Gold')))
        self.assertEqual(plan['first']['overrides'], [None, None, SKINS + '/Materials/GoldBlue']); self.assertEqual(self.plan(chroma='Gold_Standard')['first']['overrides'], [])
        self.assertEqual([(row['mesh'], row['socket'], row['translation_ue_cm']) for row in plan['magazines']], [(SKINS + '/Models/GN_AK_Gold_Magazine', 'Magazine_Main', [0, 1, 0])])

    def test_meshes_worn_on_top(self):
        worn, = self.plan()['effect_meshes']; self.assertEqual((worn['mesh'], worn['socket'], worn['overrides'], worn['translation_ue_cm'], worn['scale']), (SKINS + '/Models/Outline', 'None', [SKINS + '/Materials/GoldBlue'], [0, 0, 3], [2, 2, 2]))
        self.assertEqual(self.plan(chroma='Gold_Standard')['effect_meshes'][0]['overrides'], []); self.assertEqual(self.plan()['names']['level'], 'Gold Rifle Level 2')

    def test_a_plain_knife_is_no_skin(self):
        knife = 'Equippables/Melee/_Core/Plain'; names = {'skin': record(knife + '_PrimaryAsset'), 'level': record(knife + '_Lv1_PrimaryAsset'), 'chroma': record(knife + '_Standard')}
        self.assertEqual(self.resolver.plan(dict(names, key=skinkit.tuple_key(**names)))['status'], 'default')

    def test_what_a_knife_has_in_the_other_hand(self):
        name = lambda text: f'Equippables/Melee/Twin/{text}'; objects = self.game.objects; hand = {'Slot_10_X': 'Left', '1PMaterials_7_X': [ref(name('Blue'))], '3PMaterials_9_X': [None, ref(name('BlueFar'))]}
        objects[name('Twin_PrimaryAsset')] = [default('Twin_PrimaryAsset', Levels=[soft(name('Twin_Lv1_PrimaryAsset'))])]; objects[name('Twin_Lv1_PrimaryAsset')] = [default('Twin_Lv1_PrimaryAsset', SkinAttachment=soft(name('Look')))]
        objects[name('Twin_Blue')] = [default('Twin_Blue', EquippableSkinChroma=soft(name('Colours')))]; objects[name('Colours')] = [default('Colours', **{'Attachment Component Material Overrides': [hand], 'Offhand Overrides': [ref(name('Blue'))]})]
        objects[name('Left')] = [default('Left', **{'1P Mesh': ref(name('LeftMesh')), 'Attach Point': 'L_WeaponPointSocket', '1P Material Overrides': [ref(name('Red')), ref(name('Edge'))], '3P Material Overrides': [ref(name('RedFar'))]})]
        names = {'skin': record(name('Twin_PrimaryAsset')), 'level': record(name('Twin_Lv1_PrimaryAsset')), 'chroma': record(name('Twin_Blue'))}; mesh = {'NewMesh': ref(name('RightMesh'))}
        def plan(**look):
            objects[name('Look')] = [default('Look', **mesh, **look)]; root = Path(self.folder.name) / f'twin{len(list(Path(self.folder.name).iterdir()))}'; self.game.assets({'items': [{'path': f'{C}{package}.uasset', 'kind': 'metadata'} for package in objects]}, root)
            return skinkit.Resolver(skinkit.Packages([root], {name('Gone').lower(): 'gone'})).plan(dict(names, key=skinkit.tuple_key(**names)))
        made = plan(**{'Ares Equippable Mesh Attachment Component Map': [{'Key': 'Left', 'Value': ref(name('Left'))}]}); self.assertEqual(made['offhand'], {'mesh': name('LeftMesh'), 'socket': 'L_WeaponPoint', 'overrides': [name('Blue'), name('Edge')], 'outside': {'mesh': name('LeftMesh'), 'overrides': [name('RedFar'), name('BlueFar')]}})
        self.assertIn(name('BlueFar'), skinkit.assets(made)[1]); own = {'mesh': name('LeftMesh'), 'overrides': [name('Blue')]}; pair = {'Offhand Weapon': ref(name('LeftMesh'))}
        self.assertEqual(plan(**pair)['offhand'], dict(own, socket='L_WeaponPoint', outside=own)); self.assertIsNone(plan(**pair, **{'3p Mesh': ref(name('Both'))})['offhand']['outside'])
        self.assertNotIn('offhand', plan())

    def test_a_level_without_a_look_uses_the_one_below(self):
        plan = self.plan(3); self.assertEqual(plan['used_level'], SKINS + '/Levels/Gold_Lv2_PrimaryAsset'); self.assertIn('level_note', plan)
        self.assertEqual(self.plan(1)['status'], 'default')  # nothing at or below it has a look: the game shows the plain gun

    def test_attachments_come_from_the_gun_and_are_replaced_by_the_skin(self):
        silencer, = self.plan()['attachments']; self.assertEqual((silencer['kind'], silencer['socket'], silencer['scale'], silencer['mesh'], silencer['outside']['mesh']), ('silencer', 'Barrel', [1.5] * 3, SKINS + '/Models/GN_Silencer', SKINS + '/Models/GN_Silencer_Static'))
        self.assertEqual(silencer['overrides'], [SKINS + '/Materials/MuzzleBlue']); self.assertEqual(self.plan(chroma='Gold_Standard')['attachments'][0]['overrides'], [])  # the colours' own replacement comes before the skin's
        rows = self.resolver.sights('MP5', GUN + '/AKPrimaryAsset'); self.assertEqual([(row['kind'], row['replaced'], row['scale'][0]) for row in rows], [('sight', False, 1), ('silencer', False, 9)])
        own = [{'Key': record(SIGHT + '/Silencer_Base') + '_C', 'Value': soft(SKINS + '/Silencer_Gold')}]; variant = [{'Key': record(SKINS + '/Silencer_Gold') + '_C', 'Value': soft(SKINS + '/Silencer_Blue')}, {'Key': record(SKINS + '/Silencer_Blue') + '_C', 'Value': soft(SKINS + '/Silencer_Gold')}]
        self.assertEqual(self.resolver.sights('AK', GUN + '/AKPrimaryAsset', variant[:1], own)[1]['overrides'], [SKINS + '/Materials/MuzzleBlue'])  # colours that name the skin's own silencer instead of the gun's
        self.assertEqual(self.resolver.sights('AK', GUN + '/AKPrimaryAsset', variant, own)[1]['kind'], 'silencer')  # tables that name each other end

    def test_zoom_sight(self):
        sight = self.plan()['zoom_sight']; self.assertEqual((sight['mesh'], sight['socket'], sight['open']['name'], sight['idle']), (SKINS + '/Models/GN_Sight', 'Reflex', 'Sight_Open', None))
        self.assertEqual([(frame['mesh'], frame['material'], frame['offset_t']) for frame in sight['lens']], [(SKINS + '/Models/LensPlane', SKINS + '/Materials/Lens', [0, 0, 2])])
        def again(name):
            self.game.objects[SKINS + '/' + name] = [default(name)]; root = Path(self.folder.name) / name; self.game.assets({'items': [{'path': f'{C}{package}.uasset', 'kind': 'metadata'} for package in self.game.objects]}, root)
            self.resolver = skinkit.Resolver(skinkit.Packages([root])); plan = self.plan(); return plan['zoom_sight'], [row['part'] for row in plan['left_out']]
        sight, left = again('FXC_Lens'); self.assertEqual((sight['lens'], left), ([], ['lit frame of the zoom sight']))  # a sight without a frame of light is still the skin's own
        sight, left = again('FXC_Open'); self.assertIsNone(sight); self.assertEqual(left, ['zoom sight'])

    def test_states(self):
        states = self.plan()['states']; played = {state: {target: row['name'] for target, row in targets.items()} for state, targets in states.items()}
        self.assertEqual(played['idle'], {'arms': 'FP_IdlePose'}); self.assertEqual(played['idle_loop'], {'gun': 'GN_Gold_IdleAdd'})  # an additive clip moves the resting pose, it is not one
        self.assertEqual(played['reload'], {'arms': 'FP_Reload_Montage', 'gun_core': 'GN_Reload_Montage', 'gun': 'GN_Gold_Reload_Montage'})
        self.assertNotIn('run', played); self.assertEqual(played['walk'], {'arms': 'FP_WalkAdd'})  # the skin leaves its run slot empty
        self.assertEqual(played['fire_ads'], {'arms': 'FP_Fire'}); self.assertEqual(states['reload']['arms']['segments'][0]['rate'], 2)

    def test_what_is_missing_is_asked_for_once_and_then_named(self):
        packages = skinkit.Packages([Path(self.folder.name) / 'all'], {SKINS + '/Chroma_Blue': 'the installed game does not contain it'}); packages.cache[(SKINS + '/Chroma_Blue').lower()] = []
        plan = skinkit.Resolver(packages).plan(skinkit.wanted([layer(2)])[0][0]); self.assertEqual(plan['status'], 'skin'); self.assertEqual(plan['left_out'], [{'part': 'variant colours', 'reason': 'the installed game does not contain it'}])
        empty = skinkit.Packages([]); plan = skinkit.Resolver(empty).plan(skinkit.wanted([layer(2)])[0][0]); self.assertEqual(plan['status'], 'unreadable'); self.assertIn((SKINS + '/Gold_PrimaryAsset').lower(), empty.missing)

    def test_the_weapon_of_a_skin(self):
        self.assertEqual(skinkit.weapon_code({'skin': record('Equippables/Melee/Fan/Fan_PrimaryAsset')}), 'Melee'); self.assertEqual(skinkit.weapon_code({'skin': record(SKINS + '/x')}), 'AK'); self.assertIsNone(skinkit.weapon_code({'skin': '/Game/Other/x.x'}))

    def test_wanted_is_most_used_first(self):
        first, second = layer(1, 2), layer(2); skins, buddies = skinkit.wanted([first, second]); self.assertEqual([row['key'] for row in skins], [first['asset_tuples'][1]['key'], first['asset_tuples'][0]['key']]); self.assertEqual(len(buddies), 1)


class RunTests(unittest.TestCase):
    def setUp(self):
        self.folder = tempfile.TemporaryDirectory(); self.addCleanup(self.folder.cleanup); self.root = Path(self.folder.name); self.game = made_up_game()
        for name, value in (('AT_ONCE', 1), ('free_memory', lambda: 1 << 40), ('SECONDS_BETWEEN_STARTS', 0.0), ('TURN', f'Local\\mvm-test-{id(self)}')):  # never the real mutex
            patch = mock.patch.object(mk_common, name, value); patch.start(); self.addCleanup(patch.stop)

    def prepare(self, *layers, version='release-1'):
        skins, buddies = skinkit.wanted(layers)
        with contextlib.redirect_stdout(io.StringIO()): return prepare_cosmetics.prepare(prepare_cosmetics.SkinRun(self.root / 'work', self.game.native), self.root / 'pack', version, skins, buddies, 'character', 'animation')

    def folder_of(self, row): return self.root / 'pack' / row['key']

    def test_a_skin_becomes_a_folder(self):
        document = layer(2, 1); report = self.prepare(document); skin, plain = (self.folder_of(row) for row in document['asset_tuples'])
        self.assertEqual((len(report['made']), len(report['default']), report['left_out']), (2, 1, [])); record_ = json.loads((skin / 'skin.json').read_text(encoding='utf-8'))
        self.assertEqual((record_['kind'], record_['name'], record_['weapon_code'], record_['third_person'], record_['left_out'], record_['kit']), ('skin', 'Gold Rifle', 'AK', True, [], stage_skin.KIT)); self.assertEqual(json.loads((plain / 'skin.json').read_text(encoding='utf-8'))['kind'], 'default')
        self.assertEqual({row['path'] for row in record_['files']} | {'skin.json'}, {path.relative_to(skin).as_posix() for path in skin.rglob('*') if path.is_file()})
        for row in record_['files']: self.assertEqual(hashlib.sha256((skin / row['path']).read_bytes()).hexdigest(), row['sha256'])
        entry, = json.loads((skin / 'cosmetic-manifest.json').read_text(encoding='utf-8'))['variants']; document_, _ = stage_skin.glb_parts(skin / entry['rig']['file'])
        # The parts are drawn in the mesh's order; the same material in two slots gets two names, and the blue colours only replace the third slot.
        self.assertEqual([row['name'] for row in document_['materials']], ['GoldBlue', 'Body', 'Trim']); self.assertNotIn('images', document_); self.assertEqual({row['name']: row['slot_indices'] for row in entry['materials']}, {'GoldBlue': [2], 'Body': [0], 'Trim': [1]})
        self.assertIn('MRS', entry['materials'][0]['textures']); self.assertIn('base_color', entry['materials'][0])
        self.assertEqual([(row['component'], row['socket']) for row in entry['attachments']], [('Magazine_1P_GEN_VARIABLE', 'Magazine_Main'), ('Silencer', 'Barrel'), ('Effect', 'None')]); self.assertEqual([entry['attachments'][1][key] for key in ('mount', 'translation_ue_cm', 'rotation_ue_quat', 'scale')], ['component', [0, 0, 0], [0, 0, 0, 1], [1.5] * 3])  # the app reads a size only beside a rotation
        self.assertEqual([row['component'] for row in entry['third_person']['attachments']], ['Magazine_1P_GEN_VARIABLE', 'Silencer']); self.assertEqual(entry['third_person']['materials'][0]['name'], 'GoldBlue')

    def test_a_material_takes_the_rest_from_what_it_is_made_from(self):
        name = lambda text: f'{SKINS}/Materials/{text}'; red, blue = {'R': 1, 'G': 0, 'B': 0, 'A': 1}, {'R': 0, 'G': 0, 'B': 1, 'A': 1}; game = self.game; document = layer(2)
        game.material(name('Root'), ('Albedo', 'Normal', 'AEM'), {'Emissive Color': red, 'Tint': red}); game.material(name('Middle'), ('Albedo',), {'Tint': blue}); game.material(name('Trim'), ('MRS',), {'Shade': blue}); game.bases = {name('Trim'): name('Middle'), name('Middle'): name('Root')}
        for path in (name('Middle'), name('Root'), name('Trim')): game.materials[path]['Textures'].update({skinkit.leaf(path) + '_' + role: value for role, value in game.materials[path]['Textures'].items()})  # the exporter lists each picture by its own name too
        self.prepare(document); skin = self.folder_of(document['asset_tuples'][0]); entry, = json.loads((skin / 'cosmetic-manifest.json').read_text(encoding='utf-8'))['variants']; trim = next(row for row in entry['materials'] if row['name'] == 'Trim')
        made = json.loads((skin / trim['material_definition']['file']).read_text(encoding='utf-8')); self.assertEqual({role: skinkit.leaf(path).split('.')[0] for role, path in made['Textures'].items()}, {'Albedo': 'Middle_Albedo', 'Normal': 'Root_Normal', 'AEM': 'Root_AEM', 'MRS': 'Trim_MRS'})
        self.assertEqual(trim['native_parameters']['Colors'], {'Emissive Color': red, 'Tint': blue, 'Shade': blue}); self.assertEqual(set(trim['textures']), {'Albedo', 'Normal', 'AEM', 'MRS'}); self.assertIn('emissive_mask', trim)
        self.assertEqual(json.loads((skin / next(row for row in entry['materials'] if row['name'] == 'Body')['material_definition']['file']).read_text(encoding='utf-8')), game.materials[name('Body')])
        jobs = len(game.jobs); self.prepare(document, version='release-2'); self.assertEqual(len(game.jobs), jobs)  # all of it is there already
        del game.objects[name('Root')]; self.root /= 'again'; self.root.mkdir(); report = self.prepare(document); self.assertEqual({part['part'] for row in report['made'] for part in row['left_out']}, {'the base Root of material Trim'})

    def test_clips_and_cuts(self):
        document = layer(2); self.prepare(document); skin = self.folder_of(document['asset_tuples'][0]); clips = json.loads((skin / 'skin-clips.json').read_text(encoding='utf-8')); rows = {(row['target'], row['name']): row for row in clips['clips']}
        cut = rows['arms', 'FP_Reload_Montage']; self.assertEqual((cut['frames'], cut['byte_offset'], cut['reference']), (9, 40, None)); self.assertAlmostEqual(cut['length'], .8); self.assertAlmostEqual(cut['rate'], 10.0)  # frames 1..9 of 11, at twice the speed
        walk = rows['arms', 'FP_WalkAdd']; self.assertTrue(walk['additive']); self.assertEqual(walk['reference'], 'FP_Walk_Ref'); self.assertIn(('arms', 'FP_Walk_Ref'), rows)
        two = rows['gun_core', 'GN_Reload_Montage']; self.assertAlmostEqual(two['length'], .75)  # half a second, then the same again at double speed
        values = struct.unpack(f'<{two["frames"] * 10}f', (skin / two['file']).read_bytes()); self.assertEqual((values[4], values[-6]), (0.0, 2.0)); self.assertEqual(clips['states']['idle_loop'], {'gun': 'GN_Gold_IdleAdd'})

    def test_parts_keep_their_slots_without_the_empty_triangles(self):
        self.assertEqual(stage_skin.drawn([(1, 100), (2, 20), (0, 500)], [300, 57, 1497]), [1, 2, 0]); self.assertEqual(stage_skin.drawn([(1, 2), (0, 500)], [1500]), [0])
        for counts in ([300, 60], [300, 30, 1500], [303, 60, 1500], [1500, 60, 300], [300, 60, 1500, 3]): self.assertIsNone(stage_skin.drawn([(1, 100), (2, 20), (0, 500)], counts))

    def test_a_clip_measured_from_its_own_frame(self):
        self.game.clip(SKINS + '/Anims/GN_Gold_IdleAdd', OWN, additive=SKINS + '/Anims/GN_Gold_IdleAdd'); document = layer(2); report = self.prepare(document); self.assertEqual([row['left_out'] for row in report['made']], [[], []])
        clips = json.loads((self.folder_of(document['asset_tuples'][0]) / 'skin-clips.json').read_text(encoding='utf-8')); rows = {(row['target'], row['name']): row for row in clips['clips']}
        idle = rows['gun', clips['states']['idle_loop']['gun']]; base = rows['gun', idle['reference']]; self.assertTrue(idle['additive']); self.assertEqual((base['state'], base['additive'], base['file']), ('reference', False, idle['file']))

    def test_the_sight_has_its_own_manifest(self):
        document = layer(2); self.prepare(document); skin = self.folder_of(document['asset_tuples'][0]); manifest = json.loads((skin / 'sight-manifest.json').read_text(encoding='utf-8')); sight, = manifest['sights']; data = (skin / 'sight-animations.bin').read_bytes()
        self.assertEqual((manifest['schema'], sight['socket'], sight['open_clip']), ('mvm-pov-sights-1', 'Reflex', 'Sight_Open')); self.assertEqual(hashlib.sha256(data).hexdigest(), manifest['animation_binary']['sha256']); self.assertEqual(data[:8], b'MVMPOV01')
        opening, resting = manifest['clips']; self.assertEqual((opening['byte_offset'], opening['frames'], resting['byte_offset'], resting['frames']), (16, 3, 16 + 3 * 40, 1)); self.assertEqual(struct.unpack_from('<f', data, resting['byte_offset'] + 16)[0], 2.0)  # it stays as its opening leaves it
        self.assertEqual({row['name'] for row in sight['materials']}, {'SightGold', 'Marks'}); marks = next(row for row in sight['materials'] if row['name'] == 'Marks'); self.assertEqual(marks['native_parameters']['Colors']['Emissive Color']['G'], .5)
        self.assertEqual(sight['layers'][0]['offset_t'], [0, 0, 2]); self.assertTrue((skin / sight['layers'][0]['materials'][0]['base_color']['file']).is_file())

    def test_lens_materials_of_other_kinds(self):
        lens = SKINS + '/Materials/Lens'; green = {'R': 0, 'G': 1, 'B': 0, 'A': 1}; dark = {'R': 0, 'G': 0, 'B': 0, 'A': 1}; shown = lambda pixel: tuple(round(value / 255, 2) for value in pixel)
        # A shape between two colours by a noise, a shape alone, a plain colour, and a kind the kit does not know: that one only loses its lit frame.
        for textures, colours, pixel in ((('Alpha', 'Noise'), {'BaseColor': green, 'SecondaryColor': dark}, (0, .9, 0, .78)), (('Frame_TEX',), {}, (1, 1, 1, .78)), ((), {'Emissive_Color': green}, (0, 1, 0, 1)), (('A_TEX', 'B_TEX'), {}, None)):
            with self.subTest(textures=textures):
                self.game = made_up_game(); self.game.material(lens, textures, colours); self.root = Path(self.folder.name) / f'lens{len(textures)}{len(colours)}'; document = layer(2); self.prepare(document); skin = self.folder_of(document['asset_tuples'][0])
                sight, = json.loads((skin / 'sight-manifest.json').read_text(encoding='utf-8'))['sights']; left = [row['part'] for row in json.loads((skin / 'skin.json').read_text(encoding='utf-8'))['left_out']]
                if pixel is None: self.assertEqual((sight['layers'], left), ([], ['lit frame of the zoom sight']))
                else: self.assertEqual(left, []); self.assertEqual(shown(stage_sight.read_png((skin / sight['layers'][0]['materials'][0]['base_color']['file']).read_bytes())[2][:4]), pixel)

    def test_a_lens_drawn_in_one_picture(self):
        lens = SKINS + '/Materials/Lens'; green = {'R': 0, 'G': 2, 'B': 0, 'A': 1}; lines = stage_sight.write_png(2, 1, bytes((0, 0, 0, 255, 255, 255, 255, 255))); cut = stage_sight.write_png(2, 1, bytes((9, 9, 200, 0, 255, 0, 0, 255))); table = stage_sight.write_png(2, 2, bytes((0, 0, 0, 255, 0, 0, 255, 255)) * 2)
        # Bright lines take the colour the material names, or the one at a place of its table; a cut-out picture keeps its own; a picture without an empty ground is no drawing.
        for name, textures, colours, scalars, pictures, pixel in (('named', ('Mask',), {'Bright Color': green}, {}, {'Lens_Mask': lines}, (0, 255, 0)), ('table', ('MainTex', 'LUTs'), {}, {'LUT_Min': 1, 'LUT Intensity': 1}, {'Lens_MainTex': lines, 'Lens_LUTs': table}, (0, 0, 255)),
                                                                  ('own', ('Tex', 'DIss'), {}, {}, {'Lens_Tex': cut}, (255, 0, 0)), ('unknown', ('Tex', 'DIss'), {'Param': green}, {}, {}, None)):
            with self.subTest(name):
                self.game = made_up_game(); self.game.material(lens, textures, colours); self.game.materials[lens]['Parameters']['Scalars'] = scalars; self.game.pictures = pictures; self.root = Path(self.folder.name) / name; document = layer(2); self.prepare(document); skin = self.folder_of(document['asset_tuples'][0])
                sight, = json.loads((skin / 'sight-manifest.json').read_text(encoding='utf-8'))['sights']; self.assertEqual(len(sight['layers']), int(pixel is not None))
                if pixel: shown = stage_sight.read_png((skin / sight['layers'][0]['materials'][0]['base_color']['file']).read_bytes())[2]; self.assertEqual((shown[3], tuple(shown[4:7])), (0, pixel)); self.assertGreater(shown[7], 100)

    def test_a_second_run_only_adds_what_is_new(self):
        first = layer(2); self.prepare(first); jobs = len(self.game.jobs); skin = self.folder_of(first['asset_tuples'][0]); before = (skin / 'skin.json').stat().st_mtime_ns
        report = self.prepare(first); self.assertEqual((len(report['kept']), len(report['made']), len(self.game.jobs)), (2, 0, jobs)); self.assertEqual((skin / 'skin.json').stat().st_mtime_ns, before)
        report = self.prepare(first, layer(2, chroma='Gold_Standard')); self.assertEqual((len(report['kept']), len(report['made'])), (2, 1)); self.assertTrue(all('Gold_Cosmetic' not in name for _, names in self.game.jobs[jobs:] for name in names))  # its mesh is already exported
        report = self.prepare(first, version='release-2'); self.assertEqual((len(report['kept']), len(report['made'])), (0, 2)); self.assertFalse(list((self.root / 'pack').glob('*.before')))

    def test_parts_exported_at_the_same_time_give_the_same_skins(self):
        def files(): return {path.relative_to(self.root / 'pack').as_posix(): path.read_bytes() for path in sorted((self.root / 'pack').glob('*/**/*')) if path.is_file()}
        document = layer(2, 1); self.game.dies_on = {SKINS + '/Materials/GoldBlue'}
        with mock.patch.object(prepare_cosmetics, 'ASSETS_PER_JOB', 2): self.prepare(document); one = files(); jobs = len(self.game.jobs)
        for name in ('pack', 'work'): (self.root / name).rename(self.root / (name + '-one'))
        with mock.patch.object(prepare_cosmetics, 'ASSETS_PER_JOB', 2), mock.patch.object(mk_common, 'AT_ONCE', 4): report = self.prepare(document)
        self.assertEqual((files(), len(self.game.jobs)), (one, 2 * jobs)); self.assertEqual(report['left_out'], []); names = sorted(path.name for path in (self.root / 'work' / 'assets').glob('batch-???.job.json')); self.assertEqual(names, [f'batch-{n:03}.job.json' for n in range(1, len(names) + 1)]); self.assertGreater(len(names), 3)

    def test_what_the_game_lacks_is_left_out_and_named(self):
        del self.game.objects[SKINS + '/Models/TP_AK_Gold'], self.game.objects[SKINS + '/Anims/GN_Gold_Reload'], self.game.clips[SKINS + '/Anims/GN_Gold_Reload']; document = layer(2); report = self.prepare(document); self.assertEqual(report['left_out'], [])
        record_ = json.loads((self.folder_of(document['asset_tuples'][0]) / 'skin.json').read_text(encoding='utf-8')); self.assertFalse(record_['third_person']); self.assertEqual([row['part'] for row in record_['left_out']], ['third-person model', 'animation: reload (skin)'])
        self.assertIn('the installed game does not contain it', record_['left_out'][0]['reason'])

    def test_one_failing_skin_does_not_stop_the_others(self):
        good, bad = layer(2), layer(2, chroma='Gold_Standard', charm=False); self.game.meshes['Personalization/Buddies/Star/Star_Mesh'] = (glb(['material'], [7]), None)  # not what its record says
        report = self.prepare(good, bad); self.assertEqual(len(report['made']), 2); row, = report['left_out']; self.assertIn('do not match', row['reason']); self.assertFalse((self.root / 'pack' / row['key']).exists())

    def test_a_package_the_exporter_dies_on_is_found_and_left_out(self):
        self.game.dies_on = {SKINS + '/Materials/GoldBlue'}; document = layer(2); report = self.prepare(document); self.assertEqual(len(report['made']), 2); row = next(row for row in report['made'] if row['name'] == 'Gold Rifle')
        self.assertEqual([part['part'] for part in row['left_out']], ['material GoldBlue']); self.assertIn('the exporter stopped', row['left_out'][0]['reason'])

    def test_a_list_from_the_app_ends_in_one_manifest(self):
        document = layer(2, 1); _, (buddy,) = skinkit.wanted([document]); rows = [{key: row[key] for key in ('key', 'skin', 'level', 'chroma', 'class_path', 'primary')} for row in document['asset_tuples']]
        gone = {'key': '0' * 20, 'skin': '/Game/Gone/Gone_PrimaryAsset', 'level': '/Game/Gone/Level', 'chroma': '/Game/Gone/Chroma', 'class_path': None, 'primary': None}; wanted = {'schema': 'mvm-cosmetic-tuples-1', 'tuples': [*rows, gone, {'key': buddy['key'], 'skin': buddy['charm'], 'level': buddy['level'], 'chroma': ''}]}
        skins, buddies = skinkit.wanted([wanted]); self.assertEqual(buddies, [buddy]); self.assertEqual(len(skins), 3); pack = self.root / 'pack'
        with contextlib.redirect_stdout(io.StringIO()): report = prepare_cosmetics.prepare(prepare_cosmetics.SkinRun(self.root / 'work', self.game.native), pack, 'release-1', skins, buddies, 'character', 'animation')
        (pack / 'half').mkdir(); prepare_cosmetics.close(pack, 'release-1', skins + buddies, report); manifest = json.loads((pack / 'cosmetics-manifest.json').read_text(encoding='utf-8'))
        self.assertEqual((manifest['schema'], manifest['game_version'], manifest['kit'], manifest['made']), ('mvm-cosmetics-1', 'release-1', stage_skin.KIT, sorted([row['key'] for row in rows] + [buddy['key']]))); row, = manifest['left_out']; self.assertEqual(row['part'], gone['key']); self.assertTrue(row['reason'])
        self.assertEqual({row['path'] for row in manifest['files']} | {'cosmetics-manifest.json'}, {path.relative_to(pack).as_posix() for path in pack.rglob('*') if path.is_file()})
        for row in manifest['files']: self.assertEqual(hashlib.sha256((pack / row['path']).read_bytes()).hexdigest(), row['sha256'])
        for key in manifest['made']: self.assertTrue((pack / key / 'cosmetic-manifest.json').is_file())
        self.assertEqual({path.name for path in pack.iterdir()}, {*manifest['made'], 'cosmetics-manifest.json'})
        # The weapon comes with the list, so the skin has all it has when it is made from the replay itself.
        skin = pack / rows[0]['key']; entry, = json.loads((skin / 'cosmetic-manifest.json').read_text(encoding='utf-8'))['variants']; clips = json.loads((skin / 'skin-clips.json').read_text(encoding='utf-8'))
        self.assertEqual([row['component'] for row in entry['attachments']], ['Magazine_1P_GEN_VARIABLE', 'Silencer', 'Effect']); self.assertEqual([row['component'] for row in entry['third_person']['attachments']], ['Magazine_1P_GEN_VARIABLE', 'Silencer'])
        self.assertTrue((skin / 'sight-manifest.json').is_file()); self.assertEqual(clips['states']['idle'], {'arms': 'FP_IdlePose'}); self.assertEqual(set(clips['states']['reload']), {'arms', 'gun_core', 'gun'})

    def test_a_list_of_which_nothing_can_be_made_still_ends_in_its_reasons(self):
        gone = {'key': '0' * 20, 'skin': '/Game/Gone/Gone_PrimaryAsset', 'level': '/Game/Gone/Level', 'chroma': '/Game/Gone/Chroma'}; write(self.root / 'list.json', {'schema': 'mvm-cosmetic-tuples-1', 'tuples': [gone]}); run = prepare_cosmetics.SkinRun(self.root / 'work', self.game.native)
        with contextlib.redirect_stdout(io.StringIO()), mock.patch.object(prepare_cosmetics, 'SkinRun', lambda *_, **__: run), mock.patch.object(prepare_cosmetics.base, 'game_version', lambda _: 'release-1'), mock.patch.object(prepare_cosmetics.base, 'tool', lambda name: 'character' if 'CHARACTER' in name else 'animation'):
            self.assertEqual(prepare_cosmetics.main(['--out', str(self.root / 'work'), '--pack', str(self.root / 'pack'), '--build-scan', 'x', '--tuples', str(self.root / 'list.json')]), 0)
        manifest = json.loads((self.root / 'pack/cosmetics-manifest.json').read_text(encoding='utf-8')); self.assertEqual((manifest['made'], [row['part'] for row in manifest['left_out']]), ([], [gone['key']])); self.assertTrue(manifest['left_out'][0]['reason'])

    def test_the_app_reads_the_skins_of_this_kit(self):
        text = (Path(__file__).resolve().parents[2] / 'Characters/PreparedCosmetics.cs').read_text(encoding='utf-8-sig'); self.assertEqual(int(re.search(r'const int Kit = (\d+);', text)[1]), stage_skin.KIT)

    def test_a_knife_that_cannot_be_held_says_so(self):
        knife = stage_skin.Skin.__new__(stage_skin.Skin); knife.plan, knife.left_out = {'weapon_code': 'Melee', 'states': {}}, []; self.assertEqual(knife.clips(), ([], {})); self.assertEqual([row['part'] for row in knife.left_out], ['animation: idle (arms)'])
        knife.left_out = [{'part': 'animation: idle (arms)', 'reason': 'x'}]; knife.clips(); self.assertEqual(len(knife.left_out), 1); knife.plan['weapon_code'], knife.left_out = 'AK', []; knife.clips(); self.assertEqual(knife.left_out, [])

    def test_a_folder_is_only_ready_when_its_files_are(self):
        document = layer(2); self.prepare(document); skin = self.folder_of(document['asset_tuples'][0]); self.assertTrue(stage_skin.ready(skin, 'release-1')); self.assertFalse(stage_skin.ready(skin, 'release-2'))
        next((skin / 'library').iterdir()).unlink(); self.assertFalse(stage_skin.ready(skin, 'release-1'))

    def test_skins_share_files_and_leftovers_are_removed(self):
        self.prepare(layer(2), layer(2, chroma='Gold_Standard')); library = self.root / 'pack/library'; linked = [path for path in library.iterdir() if path.stat().st_nlink > 2]
        if not linked: self.skipTest('this drive has no hard links')
        stray = library / ('0' * 64 + '.png'); stray.write_bytes(b'x'); self.prepare(layer(3)); self.assertFalse(stray.exists()); self.assertTrue(all(path.is_file() for path in linked))

    def test_parallel_staging_matches_single_threaded_output(self):
        layers = (layer(2), layer(2, chroma='Gold_Standard'), layer(3, charm=False))
        with mock.patch.object(prepare_cosmetics.os, 'cpu_count', return_value=1):
            r_seq = self.prepare(*layers)
        seq_files = {p.relative_to(self.root / 'pack').as_posix(): p.read_bytes()
                     for p in sorted((self.root / 'pack').rglob('*')) if p.is_file() and p.name != 'cosmetics-report.json'}
        (self.root / 'pack').rename(self.root / 'pack-seq')
        with mock.patch.object(prepare_cosmetics.os, 'cpu_count', return_value=8):
            r_par = self.prepare(*layers)
        par_files = {p.relative_to(self.root / 'pack').as_posix(): p.read_bytes()
                     for p in sorted((self.root / 'pack').rglob('*')) if p.is_file() and p.name != 'cosmetics-report.json'}
        self.assertEqual([row['key'] for row in r_par['made']], [row['key'] for row in r_seq['made']])
        self.assertEqual(par_files, seq_files)


if __name__ == '__main__':
    unittest.main()
