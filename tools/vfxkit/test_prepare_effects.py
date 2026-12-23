"""CPU checks for the ability-effects run with a stand-in for the exporters and made-up packages. They read no game files."""
import hashlib, json, struct, tempfile, unittest, zlib
from array import array
from pathlib import Path
from unittest import mock

import png_pixels
import prepare_effects as kit
from ability_creatures import states_of
from effect_bundle import Bundle
from effect_source import Source, package_of

VERSION = '++Ares-Core+release-13.11'
A, S = '/Game/Characters/Alpha/S0/', 'ShooterGame/Content/'
CORE = '/Game/Characters/_Core/'


def ref(kind, path, name=None): return {'ObjectName': f"{kind}'{name or path.rsplit('/', 1)[-1].split('.')[0]}'", 'ObjectPath': path if '.' in path else path + '.0'}


def png(side=2, colour=7):
    chunk = lambda kind, data: struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data))
    return b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', side, side, 8, 0, 0, 0, 0)) + chunk(b'IDAT', zlib.compress((b'\0' + bytes([colour]) * side) * side)) + chunk(b'IEND', b'')


def glb(name, skinned=False):
    document = {'asset': {'version': '2.0'}, 'materials': [{'name': name}], 'nodes': [{'name': 'Root', 'children': [1]}, {'name': 'Arm', 'translation': [0, 1, 0]}]}
    body = b''
    if skinned:
        document |= {'skins': [{'joints': [0, 1], 'inverseBindMatrices': 0}], 'accessors': [{'bufferView': 0, 'count': 2}], 'bufferViews': [{'buffer': 0, 'byteLength': 128}]}
        body = struct.pack('<32f', *(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1), *(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, -1, 0, 1))
    text = json.dumps(document).encode(); text += b' ' * (-len(text) % 4)
    return b'glTF' + struct.pack('<II', 2, 28 + len(text) + len(body)) + struct.pack('<I', len(text)) + b'JSON' + text + struct.pack('<I', len(body)) + b'BIN\0' + body


def blueprint(name, parent=None, defaults=None, objects=()):
    """A class package: its class, its defaults and its component templates [(name, type, properties, extra)]."""
    rows = [(name + '_C', 'BlueprintGeneratedClass', {}, {'Super': ref('BlueprintGeneratedClass', parent + '.0', parent.rsplit('/', 1)[-1] + '_C') if parent else {'ObjectName': "Class'Actor'", 'ObjectPath': '/Script/Engine'}}), ('Default__' + name + '_C', name + '_C', defaults or {}, {})]
    return {'Kind': 'class', 'Objects': [{'Ordinal': i, 'Name': n, 'Type': t, 'Data': {'Type': t, 'Name': n, 'Properties': p, **x}} for i, (n, t, p, x) in enumerate([*rows, *((*o, {})[:4] for o in objects)])]}


def simple(kind, type_, name, props=None, facts=None, file=None, **extra):
    return {'Kind': kind, 'Objects': [{'Ordinal': 0, 'Name': name, 'Type': type_, 'Data': {'Type': type_, 'Name': name, 'Properties': props or {}, **extra}}], **({'Facts': facts} if facts else {}), **({'_file': file} if file else {})}


def particle(name, material, folder=A + 'VFX/'):
    own = folder + name; rows = [(name, 'ParticleSystem', {'Emitters': [ref('ParticleSpriteEmitter', own + '.1', 'E')]}), ('E', 'ParticleSpriteEmitter', {'EmitterName': 'Glow', 'LODLevels': [ref('ParticleLODLevel', own + '.2', 'L')]}),
            ('L', 'ParticleLODLevel', {'RequiredModule': ref('ParticleModuleRequired', own + '.3', 'R'), 'SpawnModule': ref('ParticleModuleSpawn', own + '.4', 'P'), 'Modules': []}),
            ('R', 'ParticleModuleRequired', {'Material': ref('MaterialInstanceConstant', material)}), ('P', 'ParticleModuleSpawn', {'Rate': {'Distribution': ref('DistributionFloatConstant', own + '.5', 'D'), 'Table': {}}}), ('D', 'DistributionFloatConstant', {'Constant': 12.5})]
    return {'Kind': 'particle', 'Objects': [{'Ordinal': i, 'Name': n, 'Type': t, 'Data': {'Type': t, 'Name': n, 'Properties': p}} for i, (n, t, p) in enumerate(rows)]}


BONES = [{'Index': i, 'Name': n, 'ParentIndex': i - 1, 'RotationUEQuat': [0, 0, 0, 1], 'TranslationUECm': [0, 0, 100 * i], 'Scale3D': [1, 1, 1]} for i, n in enumerate(('Root', 'Arm'))]
SOCKET = {'Name': 'WeaponPoint', 'Bone': 'Arm', 'RelativeLocationUECm': [1, 2, 3], 'RelativeRotationUEDeg': {'Pitch': 0, 'Yaw': 90, 'Roll': 0}, 'RelativeScale': [1, 1, 1]}
FRAME = [0, 0, 0, 1, 0, 0, 0, 1, 1, 1, 0, 0, 0, 1, 0, 0, 100, 1, 1, 1]


def clip(name, skeleton, frames=3): return {**simple('animation', 'AnimSequence', name), 'Facts': {'Name': name, 'NumFrames': frames, 'IsAdditive': False, 'AdditiveAnimType': 'AAT_None', 'RefPoseSeq': None, 'RefFrameIndex': 0, 'RateScale': 1.0, 'SequenceLength': .5, 'SkeletonPath': skeleton + '.0', 'SkeletonBones': 2, 'Keyed': '11'}, '_frames': array('f', FRAME * frames).tobytes()}


def game():
    """A made-up installation: an ability with a first-person mesh, a projectile that inherits its glow, a creature and an effect container."""
    arms, body = CORE + '1P/Models/FP_Core_Skeleton', A + 'Ability_Q/3P/Models/AB_Alpha_S0_Q_Pet_Skelmesh'
    skeleton = {'Kind': 'skeleton', 'Objects': [{'Ordinal': 0, 'Name': 'S', 'Type': 'Skeleton'}, {'Ordinal': 1, 'Name': 'Socket', 'Type': 'SkeletalMeshSocket', 'Data': {'Type': 'SkeletalMeshSocket', 'Properties': {'SocketName': 'WeaponPoint', 'BoneName': 'Arm'}}}], 'Facts': {'Bones': BONES, 'BoneTranslationRetargeting': ['Animation'] * 2, 'Sockets': [SOCKET]}}
    mesh = lambda name, skeleton_=None: simple('mesh', 'SkeletalMesh' if skeleton_ else 'StaticMesh', name, facts={'Name': name, 'MaterialSlots': [{'Index': 0, 'Slot': 'x', 'Material': A + 'VFX/MI_Glow.0'}], **({'SkeletonPath': skeleton_ + '.0', 'Bones': BONES, 'Sockets': []} if skeleton_ else {})}, file=('.glb', glb('MI_Glow', bool(skeleton_))))
    values = lambda **v: [{'ParameterInfo': {'Name': k}, 'ParameterValue': x} for k, x in v.items()]
    return {
        arms: skeleton, CORE + '3P/Models/Core_Skeleton': skeleton, A + 'Ability_Q/3P/Models/Pet_Skeleton': skeleton,
        A + 'Ability_Q/Ability_Alpha_Q': blueprint('Ability_Alpha_Q', defaults={'CharacterAnims1P': [{'Key': 'E::IdleBaseAnimSlot1P', 'Value': {'AssetPathName': A + 'Ability_Q/1P/Anims/FP_Alpha_Q_Idle.FP_Alpha_Q_Idle'}}]}, objects=[('WeaponMesh1P', 'SkeletalMeshComponent', {'SkeletalMesh': ref('SkeletalMesh', body)})]),
        A + 'Ability_Q/FXC_Alpha_Q_Cast': blueprint('FXC_Alpha_Q_Cast', objects=[('Play', 'Comp_FXC_PlayAnimation_C', {'1P_Animation': ref('AnimMontage', A + 'Ability_Q/1P/Anims/FP_Alpha_Q_Cast_Montage')}), ('Spawn', 'Comp_FXC_SpawnParticle_ShooterCharacter_C', {'EmitterTemplate1P': ref('ParticleSystem', A + 'VFX/PS_Glow'), 'AttachPoint1P': 'weaponpoint'})]),
        A + 'Ability_Q/Projectile_Alpha_Base': blueprint('Projectile_Alpha_Base', defaults={'Speed': 5.0}, objects=[('Glow', 'ParticleSystemComponent', {'Template': ref('ParticleSystem', A + 'VFX/PS_Glow'), 'RelativeLocation': {'X': 1}}), ('Move_GEN_VARIABLE', 'FiniteSpeedMovementComponent', {'ProjectileSpeed': 900})]),
        A + 'Ability_Q/Projectile_Alpha_Q': blueprint('Projectile_Alpha_Q', A + 'Ability_Q/Projectile_Alpha_Base', {'LandFXC': ref('BlueprintGeneratedClass', A + 'Ability_Q/FXC_Alpha_Q_Land.0', 'FXC_Alpha_Q_Land_C')}, [('Glow', 'ParticleSystemComponent', {'RelativeScale3D': {'X': 2}}), ('Orb', 'StaticMeshComponent', {'StaticMesh': ref('StaticMesh', A + 'VFX/SM_Orb')})]),
        A + 'Ability_Q/FXC_Alpha_Q_Land': blueprint('FXC_Alpha_Q_Land', objects=[('Fx_GEN_VARIABLE', 'ParticleSystemComponent', {'Template': ref('ParticleSystem', A + 'VFX/PS_Glow')}), ('Fx_Foe_GEN_VARIABLE', 'ParticleSystemComponent', {'Template': ref('ParticleSystem', A + 'VFX/PS_Glow_FOE')})]),
        A + 'Ability_Q/Pawn_Alpha_Q_Pet': blueprint('Pawn_Alpha_Q_Pet', objects=[('Mesh', 'SkeletalMeshComponent', {'SkeletalMesh': ref('SkeletalMesh', body)})]),
        A + 'Ability_Q/Buff_Alpha_Broken': {'Kind': 'class', 'Error': 'ParserException: made up'},
        body: mesh('AB_Alpha_S0_Q_Pet_Skelmesh', A + 'Ability_Q/3P/Models/Pet_Skeleton'), A + 'VFX/SM_Orb': mesh('SM_Orb'),
        A + 'VFX/PS_Glow': particle('PS_Glow', A + 'VFX/MI_Glow'), A + 'VFX/PS_Glow_FOE': particle('PS_Glow_FOE', A + 'VFX/MI_Glow'),
        A + 'VFX/MI_Glow': {**simple('material', 'MaterialInstanceConstant', 'MI_Glow', {'Parent': ref('Material', A + 'VFX/M_Root'), 'ScalarParameterValues': values(Power=3.0), 'TextureParameterValues': values(Mask=ref('Texture2D', A + 'VFX/T_Mask')), 'BasePropertyOverrides': {'bOverride_BlendMode': True, 'BlendMode': 'EBlendMode::BLEND_Additive', 'TwoSided': True}}), 'Description': {'Textures': {'Mask': A + 'VFX/T_Mask.0', 'T_Gone': A + 'VFX/T_Gone.0'}, 'Parameters': {'Scalars': {'Power': 1.0, 'Speed': 4.0}, 'Colors': {}, 'Switches': {}}}},
        A + 'VFX/M_Root': simple('material', 'Material', 'M_Root', {'TwoSided': True, 'ShadingModel': 'EMaterialShadingModel::MSM_Unlit'}, ReferencedTextures=[ref('Texture2D', A + 'VFX/T_Gone')], CachedExpressionData={'DynamicParameterNames': ['Fade', 'None']}),
        A + 'VFX/T_Mask': simple('texture', 'Texture2D', 'T_Mask', facts={'Name': 'T_Mask', 'SRGB': False, 'Compression': 'TC_Masks'}, file=('.png', png())),
        CORE + '1P/Anims/FP_Core_Ability_IdlePose': clip('FP_Core_Ability_IdlePose', arms), A + 'Ability_Q/1P/Anims/FP_Alpha_Q_Idle': clip('FP_Alpha_Q_Idle', arms), A + 'Ability_Q/1P/Anims/FP_Alpha_Q_Cast': clip('FP_Alpha_Q_Cast', arms),
        A + 'Ability_Q/1P/Anims/FP_Alpha_Q_Cast_Montage': {**simple('animation', 'AnimMontage', 'FP_Alpha_Q_Cast_Montage', {'BlendIn': {'BlendTime': .1}}), 'Facts': {'Name': 'FP_Alpha_Q_Cast_Montage', 'LengthSeconds': .5, 'RateScale': 1.0, 'Slots': [{'Slot': 'Arms', 'Segments': [{'Animation': A + 'Ability_Q/1P/Anims/FP_Alpha_Q_Cast.0', 'StartPos': 0.0, 'AnimStartTime': 0.0, 'AnimEndTime': .5, 'AnimPlayRate': 1.0, 'LoopingCount': 1}]}], 'CompositeSections': [{'Name': 'Default', 'Next': 'None', 'TimeSeconds': 0.0}]}},
        A + 'Ability_Q/3P/Anims/ABTP_Alpha_S0_Q_Pet_Run': clip('ABTP_Alpha_S0_Q_Pet_Run', A + 'Ability_Q/3P/Models/Pet_Skeleton'), A + 'Ability_Q/3P/Anims/ABTP_Alpha_S0_Q_Pet_Idle': clip('ABTP_Alpha_S0_Q_Pet_Idle', A + 'Ability_Q/3P/Models/Pet_Skeleton'), A + 'Ability_Q/3P/Anims/ABTP_Alpha_S0_Q_Other_Attack': clip('ABTP_Alpha_S0_Q_Other_Attack', arms),
    }


def guns():
    """What belongs to no agent in the made-up installation: a gun with its flash, its bullet, a wall impact and a character hit."""
    core, gun, wall = '/Game/Equippables/Guns/_Core/', '/Game/Equippables/Guns/Rifles/Toy/', '/Game/Blueprints/Weapons/'; tag = lambda name: name + '_7_' + 'A0' * 16
    hit = lambda system: {tag(key): {'ParticleSystem': ref('ParticleSystem', system), 'ScaleDistance': ref('CurveFloat', '/Game/VFX/Curves/Size_CURVE'), 'Orientation': 'Out'} for key in ('HeadDamage', 'BodyDamage', 'LegDamage', 'HeadKill', 'BodyKill', 'LegKill')}
    flash_material = {**simple('material', 'MaterialInstanceConstant', 'MI_Flash', {'Parent': ref('Material', gun + 'S0/VFX/M_Flash'), 'TextureParameterValues': [{'ParameterInfo': {'Name': 'Emissive Color'}, 'ParameterValue': ref('Texture2D', gun + 'S0/VFX/T_Flash')}]})}
    return {
        core + 'Gun': blueprint('Gun', objects=[('FiringState_GEN_VARIABLE', 'FiringStateComponent', {'FiringRate': 1.0, 'ProjectileTuning': {'ProjectilesPerShot': 2}})]),
        gun + 'ToyRifle': blueprint('ToyRifle', core + 'Gun', objects=[('FiringState_GEN_VARIABLE', 'FiringStateComponent', {'FiringRate': 9.5, 'ProjectileTuning': {'ProjectileFired': ref('BlueprintGeneratedClass', gun + 'Projectile_Toy.0', 'Projectile_Toy_C')}, 'StateEffects': [{'Effect': {'EffectType': ref('BlueprintGeneratedClass', gun + 'FXC_Toy_Silenced_Fire.0', 'FXC_Toy_Silenced_Fire_C')}}]})]),
        gun + 'FXC_Toy_Silenced_Fire': blueprint('FXC_Toy_Silenced_Fire', objects=[('Flash_GEN_VARIABLE', 'Comp_FXC_Gun_Firing_VFX_C', {'FiringParticleFrequency': 'Once', 'FXs1P': [{tag('FX'): {'AssetPathName': gun + 'S0/VFX/MFlash_Toy.MFlash_Toy'}, tag('AttachPointName'): 'MuzzlePoint', tag('ErrorType'): 'E0'}]})]),
        core + 'Projectile_Gun': blueprint('Projectile_Gun', objects=[('WallPenetrationComponent_GEN_VARIABLE', 'WallPenetrationComponent', {'ImpactEffects': {'ImpactEffects': ref('BlueprintGeneratedClass', wall + 'FXC_Impact_Toy.0', 'FXC_Impact_Toy_C'), 'ImpactEffects[1]': ref('BlueprintGeneratedClass', wall + 'FXC_Impact_Toy_NoPen.0', 'FXC_Impact_Toy_NoPen_C')}})]),
        gun + 'Projectile_Toy': blueprint('Projectile_Toy', core + 'Projectile_Gun'),
        wall + 'FXC_Impact_Toy': blueprint('FXC_Impact_Toy', defaults={'ImpactParticleMap': [{'Key': 'EAresSurfaceType::Toy_Wood', 'Value': {'ParticleSystem': ref('ParticleSystem', gun + 'S0/VFX/MFlash_Toy'), 'ScaleDistance': ref('CurveFloat', '/Game/VFX/Curves/Size_CURVE'), 'Orientation': 'Out'}}], 'ImpactDecalMap': [{'Key': 'EAresSurfaceType::Toy_Wood', 'Value': {'DecalMaterial': ref('MaterialInstanceConstant', gun + 'S0/VFX/MI_Flash'), 'DecalSize': 4.0}}]}),
        wall + 'FXC_Impact_Toy_NoPen': blueprint('FXC_Impact_Toy_NoPen', wall + 'FXC_Impact_Toy'),
        CORE + 'FXC_CharacterImpact_Base': blueprint('FXC_CharacterImpact_Base', defaults={'Non Blood Particles': hit(gun + 'S0/VFX/MFlash_Toy'), 'Non-Blood 3P Particles': hit(A + 'VFX/PS_Glow')}),
        '/Game/VFX/Curves/Size_CURVE': simple('curve', 'CurveFloat', 'Size_CURVE', {'FloatCurve': {'Keys': [{'Time': 0.0, 'Value': 1.0}]}}),
        '/Game/Environment/PhysicalMaterials/M_ToyWood': simple('', 'PhysicalMaterial', 'M_ToyWood', {'SurfaceType': 'EPhysicalSurface::SurfaceType6'}),
        gun + 'S0/VFX/MFlash_Toy': particle('MFlash_Toy', gun + 'S0/VFX/MI_Flash', gun + 'S0/VFX/'),
        gun + 'S0/VFX/MI_Flash': flash_material, gun + 'S0/VFX/T_Flash': simple('texture', 'Texture2D', 'T_Flash', facts={'Name': 'T_Flash', 'SRGB': True, 'Compression': 'TC_Default'}, file=('.png', png(colour=90))),
        gun + 'S0/VFX/M_Flash': simple('material', 'Material', 'M_Flash', ReferencedTextures=[ref('Texture2D', '/Engine/EngineMaterials/DefaultDiffuse')], CachedExpressionData={'RuntimeEntries' + (f'[{i}]' if i else ''): {'ParameterInfoSet': [{'Name': 'Use Alpha Channel'}] if i == 7 else []} for i in range(8)} | {'StaticSwitchValues': [True]}),
        '/Game/Equippables/Bomb/FXC_Toy_Plant': blueprint('FXC_Toy_Plant', objects=[('Fx_GEN_VARIABLE', 'ParticleSystemComponent', {'Template': ref('ParticleSystem', A + 'VFX/PS_Glow')})]),
    }


def file_name(path): return S + path[6:] + '.uasset'


class PrepareEffectsTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(); self.addCleanup(folder.cleanup); self.root = Path(folder.name); self.calls = []; self.failing = {}; self.stop_at = None; self.enums = {'EAresSurfaceType': {'0': 'EAresSurfaceType::Default', '6': 'EAresSurfaceType::Toy_Wood', '7': 'EAresSurfaceType::EAresSurfaceType_MAX'}}; self.game = game() | guns(); self.agents = ('Alpha', 'Beta')
        for name in ('progress', 'log'): patch = mock.patch.object(kit, name, lambda text: None); patch.start(); self.addCleanup(patch.stop)

    def native(self, tool, arguments, minutes):
        job, folder = json.loads(Path(arguments[0]).read_text(encoding='utf-8')), Path(arguments[1]); name = '/'.join(folder.parts[-2:]); self.calls.append((str(tool), name))
        if self.stop_at == name: raise kit.Stopped('VALORANT was started.')
        folder.mkdir(parents=True)
        if self.failing.get(name): return 1, [self.failing[name], 'exit=1']
        if job['schema'] == 'animation-listing-job/1':
            (folder / 'listing.json').write_text(json.dumps({'Paths': [file_name(p) for p in self.game] + [f'{S}Characters/{a}/{a}_UIData.uasset' for a in self.agents]}), encoding='utf-8'); (folder / 'export-results.json').write_text('{}', encoding='utf-8'); return 0, ['exit=0']
        rows = []; classes = [p for p, d in self.game.items() if d['Kind'] == 'class' and any(file_name(p).startswith(f) for f in job.get('folders', []))]
        for path in (list(self.game) if job['follow'] and classes else [p for p in self.game if file_name(p) in job['roots'] or self.game[p]['Kind'] in ('animation', 'skeleton') and not job['follow']]):
            document = dict(self.game[path]); error = document.pop('Error', None); files = []; stem = file_name(path)[:-7]
            for sub, key in (('export', '_file'), ('clips', '_frames')):
                data = document.pop(key, None)
                if data is None: continue
                suffix, data = data if key == '_file' else ('.f32', data); target = folder / sub / (stem + suffix); target.parent.mkdir(parents=True, exist_ok=True); target.write_bytes(data)
                if key == '_file': files.append(f'{sub}/{stem}{suffix}')
                else: document['Facts'] = {**document['Facts'], 'Frames': f'{sub}/{stem}{suffix}', 'Bytes': len(data)}
            target = folder / 'packages' / (stem + '.json'); target.parent.mkdir(parents=True, exist_ok=True)
            if not error: target.write_text(json.dumps({'Package': path, **document}), encoding='utf-8')
            rows.append({'Package': path, 'Kind': document['Kind'], 'File': None if error else f'packages/{stem}.json', 'Files': files, 'Error': error})
        (folder / 'export-results.json').write_text(json.dumps({'Schema': 'mvm-effect-export-1', 'Failed': False, 'Classes': classes, 'Unreadable': [], 'Enums': self.enums, 'Packages': rows}), encoding='utf-8'); return 0, ['exit=0']

    def run_kit(self, wanted='Alpha'):
        kit.prepare(kit.Run(self.root / 'work', self.native), self.root / 'pack', VERSION, 'animation', 'effect', wanted)
        return json.loads((self.root / 'pack' / 'effects-manifest.json').read_text(encoding='utf-8'))

    def bundle(self, name='native-vfx.json'): return json.loads((self.root / 'pack' / 'Alpha' / name).read_text(encoding='utf-8'))

    def test_a_whole_run_writes_one_bundle_per_agent_with_its_hashes(self):
        manifest = self.run_kit(); row = manifest['agents'][0]; folder = self.root / 'pack' / 'Alpha'
        self.assertEqual((manifest['schema'], manifest['replay_builds'], row['code'], row['manifest'], row['classes_in_game'], row['classes_exported']), ('mvm-effects-set-1', [VERSION], 'Alpha', 'Alpha/native-vfx.json', 7, 6))
        self.assertEqual((row['sha256'], row['bytes']), (hashlib.sha256((folder / 'native-vfx.json').read_bytes()).hexdigest(), (folder / 'native-vfx.json').stat().st_size))
        pinned = self.bundle('manifest.json'); self.assertEqual((pinned['native-vfx.json'], pinned['replay_builds']), (row['sha256'], [VERSION]))
        self.assertEqual(sorted(f['file'] for f in pinned['files']), sorted(p.relative_to(folder).as_posix() for p in folder.rglob('*') if p.is_file() and p.name not in ('manifest.json', 'native-vfx.json')))
        for file in pinned['files']: self.assertEqual(file['sha256'], hashlib.sha256((folder / file['file']).read_bytes()).hexdigest())
        self.assertIn({'agent': 'Alpha', 'class': 'Buff_Alpha_Broken', 'reason': 'ParserException: made up', 'part': 'Alpha Buff_Alpha_Broken'}, manifest['left_out'])

    def test_the_manifest_names_every_file_of_the_set(self):
        manifest = self.run_kit(); root = self.root / 'pack'; self.assertEqual((manifest['game_version'], manifest['made']), (VERSION, ['Alpha', '_Common']))
        self.assertEqual({f['path'] for f in manifest['files']} | {'effects-manifest.json'}, {p.relative_to(root).as_posix() for p in root.rglob('*') if p.is_file()})
        for f in manifest['files']: data = (root / f['path']).read_bytes(); self.assertEqual((f['bytes'], f['sha256']), (len(data), hashlib.sha256(data).hexdigest()))

    def test_no_recorded_data_is_in_a_generated_set(self):
        self.run_kit(); self.assertFalse([key for key in self.bundle() if key.startswith('recorded')]); self.assertEqual(self.bundle('ability-pov/ability-pov.json')['recorded_effects'], [])

    def test_a_class_inherits_its_parents_components_and_overrides_only_what_it_states(self):
        self.run_kit(); actor = self.bundle()['actors'][A + 'Ability_Q/Projectile_Alpha_Q']; glow = next(c for c in actor['components'] if c['name'] == 'Glow')
        self.assertEqual((glow['particle'], glow['location'], glow['scale'], glow['inherited_from']), (A + 'VFX/PS_Glow', {'X': 1}, {'X': 2}, A + 'Ability_Q/Projectile_Alpha_Base'))
        self.assertEqual((actor['scalars']['Speed'], actor['other_components'][0]['movement'], actor['fxc'], actor['foe_variants']), (5.0, {'ProjectileSpeed': 900}, {'LandFXC': A + 'Ability_Q/FXC_Alpha_Q_Land'}, {'Glow': A + 'VFX/PS_Glow_FOE'}))
        self.assertTrue(all('_keys' not in c for a in self.bundle()['actors'].values() for c in a['components']))

    def test_an_effect_a_world_actor_plays_pairs_its_enemy_colour(self):
        self.run_kit(); spawner, = self.bundle()['fxc_spawns'][A + 'Ability_Q/FXC_Alpha_Q_Land']['spawners']
        self.assertEqual((spawner['ally'], spawner['enemy'], spawner['foe_component']), (A + 'VFX/PS_Glow', A + 'VFX/PS_Glow_FOE', 'Fx_Foe_GEN_VARIABLE'))

    def test_materials_keep_the_instances_values_over_the_parents(self):
        self.run_kit(); material = self.bundle()['materials'][A + 'VFX/MI_Glow']
        self.assertEqual((material['scalars'], material['blend'], material['shading'], material['two_sided'], material['dynamic_names']), ({'Power': 3.0, 'Speed': 4.0}, 'EBlendMode::BLEND_Additive', 'EMaterialShadingModel::MSM_Unlit', True, ['Fade', 'None']))
        self.assertEqual((material['texture_params']['Mask']['srgb'], material['texture_params']['Mask']['compression'], list(material['textures'])), (False, 'TC_Masks', ['Mask']))
        self.assertIn(A + 'VFX/T_Gone', [row['class'] for row in kit.read_json(self.root / 'pack' / 'effects-manifest.json')['left_out']])

    def test_an_unbaked_distribution_is_kept_beside_its_reference(self):
        self.run_kit(); emitter, = self.bundle()['particles'][A + 'VFX/PS_Glow']['emitters']
        self.assertEqual((emitter['emitter'], emitter['material'], emitter['spawn']['properties']['Rate']['Resolved']), ('Glow', A + 'VFX/MI_Glow', {'Type': 'DistributionFloatConstant', 'Properties': {'Constant': 12.5}}))

    def test_first_person_abilities_come_from_the_class_not_from_a_replay(self):
        self.run_kit(); pov = self.bundle('ability-pov/ability-pov.json'); ability, = pov['abilities']; raw = (self.root / 'pack/Alpha/ability-pov/ability-pov.bin').read_bytes()
        self.assertEqual((ability['equipment_class'], ability['slots'], [m['montage'] for m in ability['montages']], ability['montages'][0]['blend_in']), ('Ability_Alpha_Q', {'arms_reference': 'ab1p:FP_Alpha_Q_Idle'}, ['FP_Alpha_Q_Cast_Montage'], .1))
        self.assertEqual((ability['particles'][0]['target'], ability['particles'][0]['socket']['bone'], ability['attach_inferred'], pov['rigs'][0]['attach_socket']['translation_ue_cm']), ('arms', 'Arm', True, [1, 2, 3]))
        self.assertEqual(raw[:8], b'MVMPOV01'); self.assertEqual(sum(c['frames'] * len(c['bones']) * 40 for c in pov['clips']) + 16, len(raw))

    def test_a_creature_is_named_by_its_class_and_moves_on_its_own_skeleton(self):
        self.run_kit(); rig, = self.bundle('creatures/creatures.json')['rigs']
        self.assertEqual((rig['classes'], {k: v['clip'] for k, v in rig['clips'].items()}, rig['joints']), ([A + 'Ability_Q/Pawn_Alpha_Q_Pet'], {'run': 'ABTP_Alpha_S0_Q_Pet_Run', 'idle': 'ABTP_Alpha_S0_Q_Pet_Idle'}, 2))
        values = array('f'); values.frombytes((self.root / 'pack/Alpha/creatures/creatures.bin').read_bytes()); self.assertEqual(len(values), 2 * 3 * 2 * 12)
        for got, want in zip(values[:24], (1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0) * 2): self.assertAlmostEqual(got, want, 4)

    def test_state_names_are_not_mixed_up(self):
        names = [f'ABTP_X_S0_4_Pet_{s}' for s in ('Attack_Intro', 'Attack_Loop', 'Idle_Loop', 'Activate_Intro', 'Intro', 'Run_N', 'Run_NE')]
        self.assertEqual(states_of(names), {'run': names[5], 'idle': names[2], 'intro': names[4], 'attack_intro': names[0], 'attack': names[1]})

    def test_an_agent_that_cannot_be_exported_is_left_out_with_its_reason(self):
        self.failing = {'Beta/classes': 'No such folder'}; manifest = self.run_kit('Beta,Alpha,Gamma')
        self.assertEqual(manifest['made'], ['Alpha', '_Common']); reasons = {row['agent']: row['reason'] for row in manifest['left_out'] if row['class'] is None}
        self.assertEqual(reasons, {'Beta': 'No such folder', 'Gamma': 'The installed game has no agent of this name'})

    def test_without_animations_the_effects_are_still_made(self):
        self.failing = {'Alpha/clips': 'out of memory'}; self.run_kit(); self.assertFalse((self.root / 'pack/Alpha/ability-pov').exists()); self.assertTrue(self.bundle()['particles'])

    def common(self, name): return json.loads((self.root / 'pack/_Common' / name).read_text(encoding='utf-8'))

    def test_guns_spike_and_orbs_are_one_shared_bundle(self):
        row = self.run_kit()['agents'][-1]; folder = self.root / 'pack'
        self.assertEqual((row['code'], row['manifest'], row['guns'], row['muzzle'], row['hits'], row['impacts']), ('_Common', '_Common/native-vfx.json', 1, '_Common/muzzle/native-muzzle-profiles.json', '_Common/hits/native-vfx.json', '_Common/impacts/world-impacts.json'))
        self.assertIn('/Game/Equippables/Bomb/FXC_Toy_Plant', self.common('native-vfx.json')['actors']); pinned = self.common('manifest.json')
        self.assertEqual(sorted(f['file'] for f in pinned['files']), sorted(p.relative_to(folder / '_Common').as_posix() for p in (folder / '_Common').rglob('*') if p.is_file() and p.relative_to(folder / '_Common').as_posix() not in ('manifest.json', 'native-vfx.json')))
        self.assertEqual(kit.common_job([file_name(p) for p in self.game])['roots'], sorted({*kit.SKELETONS, *(file_name(p) for p in self.game if p.startswith(('/Game/Equippables/Guns/Rifles/Toy/')) and '/S0/' not in p or p.startswith(('/Game/Environment/', '/Game/Equippables/Bomb/')) or p.rsplit('/', 1)[-1] == 'FXC_CharacterImpact_Base')}))

    def test_a_gun_fires_its_own_effect_with_the_parents_other_values(self):
        self.run_kit(); document = self.common('muzzle/native-muzzle-profiles.json'); gun, = document['variants']; state, = gun['states']; toy = '/Game/Equippables/Guns/Rifles/Toy/'
        self.assertEqual((gun['weapon_code'], gun['source_forced_silencer'], state['fire_fxc'], state['firing_rate'], state['projectiles_per_shot'], state['projectile'], document['shots']), ('Toy', True, toy + 'FXC_Toy_Silenced_Fire', 9.5, 2, toy + 'Projectile_Toy', []))
        binding, = document['components'][0]['bindings']; self.assertEqual((binding['perspective'], binding['particle'], binding['attach_point'], binding['error_type']), ('FXs1P', toy + 'S0/VFX/MFlash_Toy', 'MuzzlePoint', 'E0'))
        picture, = self.common('muzzle/materials-manifest.json')['materials']; self.assertEqual((picture['native_texture_path'], picture['switches'], picture['alpha_basis'].startswith('best guess')), (toy + 'S0/VFX/T_Flash', {'Use Alpha Channel': True}, False))

    def test_hits_and_impacts_keep_the_games_tables(self):
        self.run_kit(); toy = '/Game/Equippables/Guns/Rifles/Toy/'; tables = self.common('hits/confirmed-character-selector.json')
        self.assertEqual({f['file']: f['sha256'] for f in self.common('hits/manifest.json')['files']}['confirmed-character-selector.json'], hashlib.sha256((self.root / 'pack/_Common/hits/confirmed-character-selector.json').read_bytes()).hexdigest())
        self.assertEqual((sorted(self.common('hits/native-vfx.json')['particles']), tables['selection_tables']['Non Blood Particles']['HeadKill']['orientation'], list(tables['curves'])), ([A + 'VFX/PS_Glow', toy + 'S0/VFX/MFlash_Toy'], 'Out', ['/Game/VFX/Curves/Size_CURVE']))
        impacts = self.common('impacts/world-impacts.json'); wall = '/Game/Blueprints/Weapons/FXC_Impact_Toy'
        self.assertEqual((impacts['surface_names'], impacts['physical_materials']), ({'0': 'Default', '6': 'Toy_Wood'}, {'/Game/Environment/PhysicalMaterials/M_ToyWood': 6}))
        self.assertEqual((impacts['bullets'], impacts['guns']), ({toy + 'Projectile_Toy': {'entry': wall, 'stop': wall + '_NoPen'}}, {'Toy': {'FiringState_GEN_VARIABLE': toy + 'Projectile_Toy'}}))
        self.assertEqual((impacts['classes'][wall + '_NoPen']['particles']['Toy_Wood']['particle'], impacts['classes'][wall]['marks']['Toy_Wood']), (toy + 'S0/VFX/MFlash_Toy', {'materials': [toy + 'S0/VFX/MI_Flash'], 'distance_curve': None, 'DecalSize': 4.0}))

    def test_a_flash_picture_without_its_own_opacity_takes_the_red_channel(self):
        material = self.game['/Game/Equippables/Guns/Rifles/Toy/S0/VFX/M_Flash']['Objects'][0]['Data']; material['CachedExpressionData']['StaticSwitchValues'] = [False]; self.run_kit(); picture, = self.common('muzzle/materials-manifest.json')['materials']
        self.assertTrue(picture['alpha_basis'].startswith('best guess')); self.assertEqual(png_pixels.read((self.root / 'pack/_Common/muzzle' / picture['file']).read_bytes()), (2, 2, bytes([90, 90, 90, 90] * 4)))

    def test_pictures_are_read_whatever_their_rows_are_packed_with(self):
        width, height, rows = 3, 5, [bytes((7 * x * x + 40 * y + 13 * x) & 255 for x in range(12)) for y in range(5)]; packed = b''; before = bytes(12)
        for y, row in enumerate(rows):  # one row per rule: as it is, left, above, mean, nearest
            left = lambda i, r: r[i - 4] if i >= 4 else 0; guess = [lambda i: 0, lambda i: left(i, row), lambda i: before[i], lambda i: (left(i, row) + before[i]) // 2, lambda i: png_pixels.paeth(left(i, row), before[i], left(i, before))][y]
            packed += bytes([y]) + bytes((row[i] - guess(i)) & 255 for i in range(12)); before = row
        picture = lambda colour, data: png_pixels.SIGNATURE + png_pixels.chunk(b'IHDR', struct.pack('>IIBBBBB', width, height, 8, colour, 0, 0, 0)) + png_pixels.chunk(b'IDAT', zlib.compress(data)) + png_pixels.chunk(b'IEND', b'')
        self.assertEqual(png_pixels.read(picture(6, packed)), (3, 5, b''.join(rows))); self.assertEqual(png_pixels.read(png_pixels.write(3, 5, b''.join(rows))), (3, 5, b''.join(rows)))
        self.assertEqual(png_pixels.read(picture(2, (b'\0' + bytes(range(9))) * 5))[2][:8], bytes([0, 1, 2, 255, 3, 4, 5, 255]))
        for bad in (b'GIF', picture(3, packed), picture(6, packed[:-1])):
            with self.assertRaises(ValueError): png_pixels.read(bad)

    def test_surfaces_without_the_games_list_are_named_by_their_materials(self):
        self.enums = {}; self.run_kit(); self.assertEqual(self.common('impacts/world-impacts.json')['surface_names'], {'6': 'Toy_Wood'})

    def test_without_the_guns_the_agents_are_still_made(self):
        self.failing = {'_Common/classes': 'Broken'}; manifest = self.run_kit(); self.assertEqual(manifest['made'], ['Alpha']); self.assertIn({'agent': '_Common', 'class': None, 'reason': 'Broken', 'part': '_Common'}, manifest['left_out'])

    def test_the_engines_own_pictures_are_not_part_of_a_material(self):
        self.run_kit(); material = self.common('native-vfx.json')['materials']['/Game/Equippables/Guns/Rifles/Toy/S0/VFX/MI_Flash']
        self.assertEqual((list(material['textures']), material['switches'], material['switch_defaults']), (['Emissive Color'], {}, {'Use Alpha Channel': True})); self.assertFalse([r for r in kit.read_json(self.root / 'pack/effects-manifest.json')['left_out'] if '/Engine/' in (r['class'] or '')])

    def test_a_class_of_the_engine_is_no_parent(self):
        self.run_kit(); actor = self.bundle()['actors'][A + 'Ability_Q/Projectile_Alpha_Base']; self.assertIsNone(actor.get('parent')); self.assertEqual(self.bundle()['actors'][A + 'Ability_Q/Projectile_Alpha_Q']['parent'], A + 'Ability_Q/Projectile_Alpha_Base')

    def test_no_agent_is_no_pack(self):
        self.failing = {'Alpha/classes': 'Broken', 'Beta/classes': 'Broken'}
        with self.assertRaises(SystemExit): self.run_kit(None)
        self.assertFalse((self.root / 'pack').exists())

    def test_a_stopped_run_goes_on_without_repeating_finished_parts(self):
        self.stop_at = 'Alpha/clips'
        with self.assertRaises(kit.Stopped): self.run_kit()
        self.stop_at = None; before = len(self.calls); self.run_kit(); self.assertEqual([name for _, name in self.calls[before:]], ['Alpha/clips', '_Common/classes'])
        before = len(self.calls); self.run_kit(); self.assertEqual(self.calls[before:], []); self.assertTrue((self.root / 'pack.incomplete-1').is_dir())

    def test_classes_are_listed_from_the_game_and_other_platforms_are_left_out(self):
        import re
        job = kit.classes_job('Alpha'); self.assertEqual(job['folders'], ['ShooterGame/Content/Characters/Alpha/']); out = lambda path: any(re.search(x, path, re.I) for x in job['exclude'])
        base = 'ShooterGame/Content/Characters/Alpha/'
        self.assertTrue(all(map(out, [base + 'S0/Ability_Q/Console/A.uasset', base + 'Alpha_PC.uasset', base + 'S0/3P/Models/TP_Alpha_S0_Skelmesh.uasset', base + 'S0/VFX/PS_AgentSelect/P.uasset'])))
        self.assertFalse(any(map(out, [base + 'S0/Ability_Q/FXC_Alpha.uasset', base + 'S0/Ability_Q/1P/Models/AB_Alpha_S0_Q_Pet_Skelmesh.uasset', base + 'S0/VFX/PS_Q/P.uasset'])))

    def test_names_that_differ_in_letter_case_are_the_same_package(self):
        self.run_kit(); source = Source([self.root / 'work/agents/Alpha/classes']); self.assertEqual(source.name(A + 'vfx/ps_glow.0'), A + 'VFX/PS_Glow'); self.assertEqual(package_of('/Game/A/B.12'), '/Game/A/B')
        bundle = Bundle(source); self.assertEqual(bundle.particle(A + 'vfx/PS_GLOW'), A + 'VFX/PS_Glow'); self.assertEqual(list(bundle.particles), [A + 'VFX/PS_Glow'])


if __name__ == '__main__': unittest.main()
