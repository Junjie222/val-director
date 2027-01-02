"""CPU checks for the ability-effects run with a stand-in for the exporters and made-up packages. They read no game files."""
import hashlib, json, re, shutil, struct, tempfile, unittest, zlib
from array import array
from pathlib import Path
from unittest import mock

import png_pixels
import prepare_effects as kit
import mk_common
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


def clip(name, skeleton, frames=3, bones=2, **facts): return {**simple('animation', 'AnimSequence', name), 'Facts': {'Name': name, 'NumFrames': frames, 'IsAdditive': False, 'AdditiveAnimType': 'AAT_None', 'RefPoseSeq': None, 'RefFrameIndex': 0, 'RateScale': 1.0, 'SequenceLength': .5, 'SkeletonPath': skeleton + '.0', 'SkeletonBones': bones, 'Keyed': '1' * bones, **facts}, '_frames': array('f', (FRAME + FRAME[10:] * (bones - 2)) * frames).tobytes()}


def montage(name, clips, blend=.1):  # clips: {slot: sequence package}
    return {**simple('animation', 'AnimMontage', name, {'BlendIn': {'BlendTime': blend}}), 'Facts': {'Name': name, 'LengthSeconds': .5, 'RateScale': 1.0, 'Slots': [{'Slot': slot, 'Segments': [{'Animation': c + '.0', 'StartPos': 0.0, 'AnimStartTime': 0.0, 'AnimEndTime': .5, 'AnimPlayRate': 1.0, 'LoopingCount': 1}]} for slot, c in clips.items()], 'CompositeSections': [{'Name': 'Default', 'Next': 'None', 'TimeSeconds': 0.0}]}}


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


BODY = [{**BONES[0], 'Index': i, 'Name': n, 'ParentIndex': i - 1} for i, n in enumerate(('Root', 'Spine1', 'R_Hand', 'L_Hand'))]


def bodies():
    """What other players see of the made-up ability: held poses, a cast by view angle, a dash by direction and a model with a part on it."""
    skeleton, q, anims = CORE + '3P/Models/Core_Skeleton', A + 'Ability_Q/', A + 'Ability_Q/3P/Anims/'; model, part = q + '3P/Models/ABTP_Alpha_S0_Q_Skelmesh', q + '3P/Models/SM_Part'; made = game()
    body = {**made[skeleton], 'Facts': {'Bones': BODY, 'Sockets': [{**SOCKET, 'Name': 'L_Point', 'Bone': 'L_Hand'}]}}; ability = made[q + 'Ability_Alpha_Q']
    ability['Objects'][1]['Data']['Properties'] |= {'EquippableAttachPoint3P': 'L_Point', 'CharacterAnimsUpperBody3P': [{'Key': f"Class'/Script/ShooterGame.{key}'", 'Value': ref(kind, anims + name)} for key, kind, name in (('IdleBaseUpperBody3P', 'AnimSequence', 'TP_Alpha_Q_Idle_UB'), ('RunUpperBody3P', 'BlendSpace', 'TP_Alpha_Q_Nav_UB'), ('CrouchUpperBody3P', 'AnimSequence', 'TP_Alpha_Q_Lean_Add'))],
                                                    'CharacterAnimsLowerBody3P': [{'Key': "Class'/Script/ShooterGame.IdleLowerBody3P'", 'Value': ref('AnimSequence', anims + 'TP_Core_Stand')}]}
    ability['Objects'] += [{'Ordinal': 3 + i, 'Name': n, 'Type': t, 'Data': {'Type': t, 'Name': n, 'Properties': p}} for i, (n, t, p) in enumerate((('WeaponMesh3P', 'SkeletalMeshComponent', {'SkeletalMesh': ref('SkeletalMesh', model), 'OverrideMaterials': [ref('MaterialInstanceConstant', '/Game/VFX/Materials/2_Clear_MI')]}),
                                   ('SCS_Node_4', 'SCS_Node', {'InternalVariableName': 'Part_3P', 'ParentComponentOrVariableName': 'WeaponMesh3P', 'AttachToName': 'Arm'}), ('Part_3P_GEN_VARIABLE', 'StaticMeshComponent', {'StaticMesh': ref('StaticMesh', part), 'RelativeLocation': {'X': 4.0}})))]
    cast = {'3P_Animation': ref('AnimMontage', anims + 'TP_Alpha_Q_Cast_Montage'), 'UseAngleMatching3P_Animation': True, 'AngleTo3P_Animation': [{'Key': key, 'Value': ref('AnimMontage', anims + name)} for key, name in (('0', 'TP_Alpha_Q_Cast_Montage'), ('45', 'TP_Alpha_Q_Cast_N45_Montage'))], '3P_PlayRate': 1.5}
    ways = lambda side, names: [{'Key': f'Enum_MovementDirection::NewEnumerator{n}', 'Value': ref('AnimMontage', f'{q}{side}/Anims/{name}')} for n, name in names.items()]
    return {
        skeleton: body, q + 'Ability_Alpha_Q': ability, model: {**made[q + '3P/Models/AB_Alpha_S0_Q_Pet_Skelmesh'], 'Facts': {**made[q + '3P/Models/AB_Alpha_S0_Q_Pet_Skelmesh']['Facts'], 'Name': 'ABTP_Alpha_S0_Q_Skelmesh'}}, part: made[A + 'VFX/SM_Orb'],
        q + 'FXC_Alpha_Q_CastBase': blueprint('FXC_Alpha_Q_CastBase', objects=[('Body_GEN_VARIABLE', 'Comp_FXC_PlayAnimation_ShooterCharacter_C', {'StopAnimWhenEffectIsDestroyed': True}), ('Held_GEN_VARIABLE', 'Comp_FXC_PlayAnimation_Equippable_C', {'3P_Animation': ref('AnimMontage', anims + 'ABTP_Alpha_Q_Open_Montage')})]),
        q + 'FXC_Alpha_Q_Throw': blueprint('FXC_Alpha_Q_Throw', q + 'FXC_Alpha_Q_CastBase', objects=[('Default__Aaa_C', 'SceneComponent', {'AnimPlayRate3P': 9}), ('Body_GEN_VARIABLE', 'Comp_FXC_PlayAnimation_ShooterCharacter_C', cast, {'Template': ref('Comp_FXC_PlayAnimation_ShooterCharacter_C', q + 'FXC_Alpha_Q_CastBase.2', 'FXC_Alpha_Q_CastBase_C:Body_GEN_VARIABLE')})]),
        q + 'FXC_Alpha_Q_Dash': blueprint('FXC_Alpha_Q_Dash', defaults={'AnimPlayRate1P': .5, 'AnimPlayRate3P': .75, 'AnimationMontages3P': ways('3P', {8: 'TP_Alpha_Dash_North_Montage', 7: 'TP_Alpha_Dash_NorthWest_Montage'}), 'AnimationMontages1P': ways('1P', {8: 'FP_Alpha_DashN_Montage', 7: 'FP_Alpha_DashN_Montage'})}),
        **{anims + name: montage(name, {'UpperBody': anims + 'TP_Alpha_Q_Cast_UB', 'LowerBody': anims + 'TP_Core_Stand'}) for name in ('TP_Alpha_Q_Cast_Montage', 'TP_Alpha_Q_Cast_N45_Montage')}, **{anims + name: montage(name, {'FullBody': anims + 'TP_Alpha_Q_Cast_UB'}) for name in ('TP_Alpha_Dash_North_Montage', 'TP_Alpha_Dash_NorthWest_Montage')},
        anims + 'ABTP_Alpha_Q_Open_Montage': montage('ABTP_Alpha_Q_Open_Montage', {'DefaultSlot': anims + 'ABTP_Alpha_Q_Open'}), q + '1P/Anims/FP_Alpha_DashN_Montage': montage('FP_Alpha_DashN_Montage', {'Arms': q + '1P/Anims/FP_Alpha_Q_Cast'}),
        **{anims + name: clip(name, skeleton, bones=4) for name in ('TP_Alpha_Q_Idle_UB', 'TP_Alpha_Q_Walk_UB', 'TP_Alpha_Q_Run_UB', 'TP_Alpha_Q_Cast_UB', 'TP_Core_Stand')}, anims + 'TP_Alpha_Q_Lean_Add': clip('TP_Alpha_Q_Lean_Add', skeleton, bones=4, IsAdditive=True, RefPoseSeq=anims + 'TP_Alpha_Q_Idle_UB.0'),
        **{anims + name: clip(name, q + '3P/Models/Pet_Skeleton') for name in ('ABTP_Alpha_Q_Open', 'ABTP_Alpha_S0_Q_Idle')},
        anims + 'TP_Alpha_Q_Nav_UB': {**simple('animation', 'BlendSpace', 'TP_Alpha_Q_Nav_UB'), 'Facts': {'Name': 'TP_Alpha_Q_Nav_UB', 'Samples': [{'Animation': f'{anims}TP_Alpha_Q_{name}_UB.0', 'SampleValue': [x, y, 0], 'RateScale': rate} for name, x, y, rate in (('Idle', 0, 0, 1), ('Run', 0, 500, 1.25), ('Walk', 0, 200, 1), ('Cast', 90, 500, 1))]}},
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
        '/Game/GameObjects/CollectibleOrbs/BaseToyOrb': blueprint('BaseToyOrb', objects=[('Orb_GEN_VARIABLE', 'StaticMeshComponent', {'StaticMesh': ref('StaticMesh', A + 'VFX/SM_Orb')})]),
        '/Game/GameObjects/CollectibleOrbs/UltPointOrb': blueprint('UltPointOrb', '/Game/GameObjects/CollectibleOrbs/BaseToyOrb', objects=[('Glow_GEN_VARIABLE', 'ParticleSystemComponent', {'Template': ref('ParticleSystem', A + 'VFX/PS_Glow')})]),
    }


def file_name(path): return S + path[6:] + '.uasset'


class PrepareEffectsTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(); self.addCleanup(folder.cleanup); self.root = Path(folder.name); self.calls = []; self.batch_calls = []; self.failing = {}; self.stop_at = None; self.rss_abort_at = None; self.enums = {'EAresSurfaceType': {'0': 'EAresSurfaceType::Default', '6': 'EAresSurfaceType::Toy_Wood', '7': 'EAresSurfaceType::EAresSurfaceType_MAX'}}; self.game = game() | bodies() | guns(); self.agents = ('Alpha', 'Beta')
        for name in ('progress', 'log'): patch = mock.patch.object(kit, name, lambda text: None); patch.start(); self.addCleanup(patch.stop)
        for name, value in (('AT_ONCE', 1), ('free_memory', lambda: 1 << 40), ('SECONDS_BETWEEN_STARTS', 0.0), ('TURN', f'Local\\mvm-test-{id(self)}')):  # never the real mutex
            patch = mock.patch.object(mk_common, name, value); patch.start(); self.addCleanup(patch.stop)

    def _run_one_native(self, tool, job_path, folder):
        job = json.loads(Path(job_path).read_text(encoding='utf-8')); folder = Path(folder); name = '/'.join(folder.parts[-2:]); self.calls.append((str(tool), name))
        if self.stop_at == name: raise kit.Stopped('VALORANT was started.')
        if self.rss_abort_at == name:
            self.rss_abort_at = None
            return 97, ['GUARD: own process RSS limit', 'exit=97']
        folder.mkdir(parents=True)
        said = self.failing.get(name); said = (said.pop(0) if said else None) if isinstance(said, list) else said  # a list: one answer for each try
        if said: return 1, [said, 'exit=1']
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

    def native(self, tool, arguments, minutes):
        if arguments[0] == '--batch':
            batch_path = Path(arguments[1])
            manifest = json.loads(batch_path.read_text(encoding='utf-8'))
            self.assertEqual(manifest['schema'], 'mvm-exporter-batch/1')
            entries = manifest['jobs']
            self.batch_calls.append([('/'.join(Path(e['out']).parts[-2:])) for e in entries])
            results, lines, exit_code = [], [], 0
            for idx, entry in enumerate(entries, 1):
                code, out_lines = self._run_one_native(tool, entry['job'], entry['out'])
                if code == 97:
                    return 97, lines + out_lines
                err = None if code == 0 else out_lines[0]
                if code != 0: exit_code = 1
                results.append({'index': idx, 'job': entry['job'], 'out': entry['out'], 'exitCode': code, 'passed': code == 0, 'seconds': 0.01, 'error': err})
                lines.append(f'BATCH_DONE {idx}/{len(entries)} {entry["out"]}')
            Path(str(batch_path) + '.results.json').write_text(json.dumps({'schema': 'mvm-exporter-batch-results/1', 'batch': str(batch_path), 'containersUnchanged': True, 'exitCode': exit_code, 'fatalError': None, 'jobs': results}), encoding='utf-8')
            lines.append(f'exit={exit_code}')
            return exit_code, lines
        return self._run_one_native(tool, arguments[0], arguments[1])

    def run_kit(self, wanted='Alpha'):
        kit.prepare(kit.Run(self.root / 'work', self.native), self.root / 'pack', VERSION, 'animation', 'effect', wanted)
        return json.loads((self.root / 'pack' / 'effects-manifest.json').read_text(encoding='utf-8'))

    def bundle(self, name='native-vfx.json'): return json.loads((self.root / 'pack' / 'Alpha' / name).read_text(encoding='utf-8'))

    def test_a_whole_run_writes_one_bundle_per_agent_with_its_hashes(self):
        manifest = self.run_kit(); row = manifest['agents'][0]; folder = self.root / 'pack' / 'Alpha'
        self.assertEqual((manifest['schema'], manifest['replay_builds'], row['code'], row['manifest'], row['classes_in_game'], row['classes_exported']), ('mvm-effects-set-1', [VERSION], 'Alpha', 'Alpha/native-vfx.json', 10, 9))
        self.assertEqual((row['sha256'], row['bytes']), (hashlib.sha256((folder / 'native-vfx.json').read_bytes()).hexdigest(), (folder / 'native-vfx.json').stat().st_size))
        pinned = self.bundle('manifest.json'); self.assertEqual((pinned['native-vfx.json'], pinned['replay_builds']), (row['sha256'], [VERSION]))
        self.assertEqual(sorted(f['file'] for f in pinned['files']), sorted(p.relative_to(folder).as_posix() for p in folder.rglob('*') if p.is_file() and p.name not in ('manifest.json', 'native-vfx.json')))
        for file in pinned['files']: self.assertEqual(file['sha256'], hashlib.sha256((folder / file['file']).read_bytes()).hexdigest())
        self.assertIn({'agent': 'Alpha', 'class': 'Buff_Alpha_Broken', 'reason': 'ParserException: made up', 'part': 'Alpha Buff_Alpha_Broken'}, manifest['left_out'])

    def test_agents_made_at_the_same_time_give_the_same_set(self):
        self.agents = [*self.agents, 'Beta', 'Gamma']; self.failing = {'Beta/classes': 'No classes', 'Gamma/classes': 'No classes either'}
        with mock.patch.object(mk_common, 'AT_ONCE', 3): manifest = self.run_kit('Alpha,Beta,Gamma')
        self.assertEqual(manifest['made'], ['Alpha', '_Common']); self.assertEqual([row['agent'] for row in manifest['left_out'] if row['agent'] != 'Alpha'][:2], ['Beta', 'Gamma']); self.assertEqual(len(self.calls), len(set(self.calls)))

    def test_a_match_asks_only_for_what_it_lacks(self):
        self.agents = [*self.agents, 'Beta']; wanted = self.root / 'wanted.json'
        def asked(*names): wanted.write_text(json.dumps({'schema': kit.WANTED, 'agents': names}), encoding='utf-8'); return kit.read_wanted(wanted)
        def made(*names): kit.prepare(kit.Run(self.root / 'work', self.native), self.root / 'pack', VERSION, 'animation', 'effect', asked=asked(*names)); return json.loads((self.root / 'pack' / 'effects-manifest.json').read_text(encoding='utf-8'))
        first = made('Alpha', 'Alpha'); self.assertEqual((first['asked'], first['made'], (self.root / 'pack' / '_Common').exists()), (['Alpha'], ['Alpha'], False)); self.assertFalse([name for _, name in self.calls if 'Beta' in name or '_Common' in name])
        self.assertEqual((made('_Common')['made'], made('Alpha', '_Common', 'Nobody')['made']), (['_Common'], ['Alpha', '_Common'])); self.assertIn({'agent': 'Nobody', 'class': None, 'reason': 'The installed game has no agent of this name', 'part': 'Nobody'}, made('Alpha', 'Nobody')['left_out'])
        self.assertNotIn('asked', self.run_kit())
        for bad in ({'schema': 'other', 'agents': ['Alpha']}, {'schema': kit.WANTED, 'agents': []}, {'schema': kit.WANTED, 'agents': ['../Alpha']}, [], {'schema': kit.WANTED, 'agents': [1]}):
            wanted.write_text(json.dumps(bad), encoding='utf-8')
            with self.assertRaises(SystemExit): kit.read_wanted(wanted)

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

    def test_the_enemy_coloured_twin_of_an_effect_is_read_though_nothing_names_it(self):
        folder = f'{S}Characters/Alpha/'; paths = [folder + name + '.uasset' for name in ('VFX/PS_Glow', 'VFX/PS_Glow_FOE', 'VFX/PS_Ray_VFX', 'VFX/PS_Ray_FOE_VFX', 'VFX/PS_Lonely_Foe', 'UI/T_Icon', 'UI/T_Icon_FOE')] + [f'{S}Characters/Beta/VFX/PS_Glow{end}.uasset' for end in ('', '_FOE')]
        self.assertEqual(kit.classes_job('Alpha', paths)['roots'], sorted({*kit.SKELETONS, folder + 'VFX/PS_Glow_FOE.uasset', folder + 'VFX/PS_Ray_FOE_VFX.uasset'}))
        glow, foe, q = A + 'VFX/PS_Glow', A + 'VFX/PS_Glow_FOE', A + 'Ability_Q/'; part = lambda name, system: (name, 'ParticleSystemComponent', {'Template': ref('ParticleSystem', system)})
        self.game[q + 'FXC_Alpha_Q_Land'] = blueprint('FXC_Alpha_Q_Land', objects=[part('Only', glow)]); self.run_kit(); spawner, = self.bundle()['fxc_spawns'][q + 'FXC_Alpha_Q_Land']['spawners']; self.assertEqual((spawner['ally'], spawner['enemy'], spawner['enemy_by_name']), (glow, foe, True))
        self.game[q + 'FXC_Alpha_Q_Land'] = blueprint('FXC_Alpha_Q_Land', objects=[part('Friends', glow), part('Others', foe)]); shutil.rmtree(self.root / 'work'); self.run_kit(); self.assertEqual([(s['ally'], s['enemy']) for s in self.bundle()['fxc_spawns'][q + 'FXC_Alpha_Q_Land']['spawners']], [(glow, glow), (foe, foe)])

    def test_a_wall_brings_its_size_and_what_only_its_script_names(self):
        base, wall, look, foe = A + 'Ability_E/Object_Wall_Base', A + 'Ability_E/Object_Wall', A + 'VFX/MI_Wall', A + 'VFX/MI_Wall_Foe'
        made = simple('material', 'Material', 'MI_Wall', {'BlendMode': 'EBlendMode::BLEND_Translucent'})
        packages = {base: {**blueprint('Object_Wall_Base', objects=[('WallMesh_GEN_VARIABLE', 'WallMesh', {'WallHeight': 675.0, 'WallEndPadding': 125.0, 'bUseSimpleBoxCollision': True}),
                                                                               ('Area_GEN_VARIABLE', 'BoxComponent', {'BoxExtent': {'X': 450.0, 'Y': 4.0, 'Z': 3.0}})]),
                           'Uses': [{'Class': 'MaterialInstanceConstant', 'Package': look}, {'Class': 'BlueprintGeneratedClass', 'Package': A + 'FXC_Other'}]},
                    wall: {**blueprint('Object_Wall', base, {'EnemyOpaqueMaterial': ref('MaterialInstanceConstant', foe)}, [('WallMesh_GEN_VARIABLE', 'WallMesh', {'WallHeight': 800.0})]),
                           'Uses': [{'Class': 'MaterialInstanceConstant', 'Package': foe}]}, look: made, foe: made}
        packages[A + 'FXC_Other'] = blueprint('FXC_Other')
        folder = self.root / 'walls'; (folder / 'p').mkdir(parents=True); rows = []
        for index, (path, document) in enumerate(packages.items()):
            (folder / f'p/{index}.json').write_text(json.dumps(document), encoding='utf-8'); rows.append({'Package': path, 'Kind': document['Kind'], 'File': f'p/{index}.json', 'Files': [], 'Error': None})
        (folder / 'export-results.json').write_text(json.dumps({'Schema': 'mvm-effect-export-1', 'Failed': False, 'Classes': [base, wall], 'Packages': rows}), encoding='utf-8')
        made = Bundle(Source([folder])); made.build([wall])
        self.assertEqual((made.actors[wall]['wall'], made.actors[wall]['script']), ({'height': 800.0, 'end_padding': 125.0, 'enemy': foe}, {'materials': [look], 'effects': [A + 'FXC_Other']})); self.assertIn(A + 'FXC_Other', made.actors)
        self.assertEqual([o['box'] for o in made.actors[wall]['other_components'] if 'box' in o], [{'half': {'X': 450.0, 'Y': 4.0, 'Z': 3.0}, 'middle': None}])
        self.assertEqual(sorted(made.materials), [look, foe]); self.assertNotIn('enemy', made.actors[base]['wall'])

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
        self.assertEqual((ability['equipment_class'], ability['slots'], [m['montage'] for m in ability['montages']], ability['montages'][0]['blend_in']), ('Ability_Alpha_Q', {'arms_reference': 'ab1p:FP_Alpha_Q_Idle'}, ['FP_Alpha_Q_Cast_Montage', 'FP_Alpha_DashN_Montage'], .1))
        self.assertEqual((ability['particles'][0]['target'], ability['particles'][0]['socket']['bone'], ability['attach_inferred'], pov['rigs'][0]['attach_socket']['translation_ue_cm']), ('arms', 'Arm', True, [1, 2, 3]))
        self.assertEqual(raw[:8], b'MVMPOV01'); self.assertEqual(sum(c['frames'] * len(c['bones']) * 40 for c in pov['clips']) + 16, len(raw))

    def test_an_ability_whose_held_thing_is_not_there_says_so(self):
        ability = A + 'Ability_Q/Ability_Alpha_Q'; row = lambda manifest: [r['reason'] for r in manifest['left_out'] if r['class'] == 'Ability_Alpha_Q']; pov = lambda: self.bundle('ability-pov/ability-pov.json')
        self.assertEqual(row(self.run_kit()), []); self.assertNotIn('mesh_missing', pov()['abilities'][0])
        for change, reason in (({'WeaponMesh1P': {'SkeletalMesh': ref('SkeletalMesh', A + 'Ability_Q/1P/Models/Gone')}}, 'Equipment mesh not exported: Gone'), ({'Default__Ability_Alpha_Q_C': {'EquippableAttachPoint1P': 'Nowhere'}}, 'The equipment mesh has no known place on the hands: Nowhere')):
            self.game = game(); made = self.game[ability]['Objects']; self.assertTrue(set(change) <= {o['Name'] for o in made})
            for item in made: item['Data']['Properties'] = {**item['Data'].get('Properties', {}), **change.get(item['Name'], {})}
            shutil.rmtree(self.root / 'work'); manifest = self.run_kit(); made, = pov()['abilities']
            self.assertEqual((row(manifest), made['mesh_missing'], 'rig' in made, pov()['rigs']), ([reason], True, False, []))

    def test_a_gun_an_ability_holds_says_how_it_is_aimed(self):
        q = A + 'Ability_Q/'; guns_core = '/Game/Equippables/Guns/_Core/'; pet = q + '3P/Models/AB_Alpha_S0_Q_Pet_Skelmesh'; bone = lambda i, name, cm: {'Index': i, 'Name': name, 'ParentIndex': i - 1, 'RotationUEQuat': [0, 0, 0, 1], 'TranslationUECm': cm, 'Scale3D': [1, 1, 1]}
        self.game[pet]['Facts']['Bones'] = [bone(0, 'Root', [0, 0, 0]), bone(1, 'Reflex', [0, 0, 9])]
        self.game[q + '1P/Models/AB_Alpha_S0_Q_Sight_Skelmesh'] = simple('mesh', 'SkeletalMesh', 'AB_Alpha_S0_Q_Sight_Skelmesh', facts={'Name': 'x', 'MaterialSlots': [], 'Bones': [bone(0, 'ScopeRoot', [0, 0, 1]), bone(1, 'ScopeTarget', [.5, 0, 4])]}, file=('.glb', glb('MI_Glow', True)))
        self.game[q + '1P/Anims/FP_Alpha_Q_Aim'] = clip('FP_Alpha_Q_Aim', CORE + '1P/Models/FP_Core_Skeleton')
        aim = {'CharacterAnimsAltmode1P': [{'Key': "Class'/Script/ShooterGame.IdleBaseAnimSlot1P'", 'Value': {'AssetPathName': q + '1P/Anims/FP_Alpha_Q_Aim.FP_Alpha_Q_Aim'}}]}
        parts = [{'Name': n, 'Type': t, 'Data': {'Type': t, 'Name': n, 'Properties': v}} for n, t, v in (('Sight_GEN_VARIABLE', 'Attachment_Toy_C', {'1pReflexMesh': {'AssetPathName': q + '1P/Models/AB_Alpha_S0_Q_Sight_Skelmesh.x'}}), ('ZoomMultiplier_GEN_VARIABLE', 'ZoomMultiplierComponent', {'ZoomLevelInfo': [{'Multiplier': 2.0, 'bUseDefaultFov1P': False, 'Fov1P': 25.0}, {'Multiplier': 4.0, 'bUseDefaultFov1P': True, 'Fov1P': 9.0}]}))]
        ability = self.game[q + 'Ability_Alpha_Q']; ability['Objects'][1]['Data']['Properties'] |= aim
        self.run_kit(); made, = self.bundle('ability-pov/ability-pov.json')['abilities']; self.assertNotIn('arms_aim', made['slots']); self.assertNotIn('zoom_levels', made)  # a second set of slots alone is not an aim
        ability['Objects'] += parts; again = lambda: (shutil.rmtree(self.root / 'work'), self.run_kit(), self.bundle('ability-pov/ability-pov.json'))[-1]
        pov = again(); made, = pov['abilities']; self.assertEqual((made['slots']['arms_aim'], made['zoom_levels'], 'scope_from' in made), ('ab1p:FP_Alpha_Q_Aim', [{'world_fov': 51.5, 'first_person_fov': 25.0}, {'world_fov': 25.75}], False))
        self.assertEqual((pov['rigs'][0]['sight']['bone'], pov['rigs'][0]['sight']['translation_ue_cm']), ('Reflex', [.5, 0, 5]))
        self.game[guns_core + 'Gun_Sniper'] = blueprint('Gun_Sniper', objects=[('ZoomMultiplier_GEN_VARIABLE', 'ZoomMultiplierComponent', {'ZoomTransitionSettings': {'CosmeticZoomInTriggerPercent': .85}})]); self.game[q + 'Ability_Alpha_Q'] = blueprint('Ability_Alpha_Q', guns_core + 'Gun_Sniper', ability['Objects'][1]['Data']['Properties'], [(o['Name'], o['Type'], o['Data']['Properties']) for o in ability['Objects'][2:]])
        self.assertEqual(again()['abilities'][0]['scope_from'], .85)

    def test_a_dash_plays_the_hands_of_its_direction(self):
        self.run_kit(); dash = self.bundle('ability-pov/ability-pov.json')['abilities'][0]['montages'][-1]
        self.assertEqual((dash['motion_directions_degrees'], dash['play_rate'], dash['target']), ([0, -45], .5, 'arms'))

    def supplement(self): return self.bundle('ability-3p/supplement.json')

    def test_a_cast_is_written_for_every_slot_and_view_angle(self):
        manifest = self.run_kit(); document = self.supplement(); routes = [r for r in document['third_person'] if r['fxc'].endswith('_Throw')]
        self.assertEqual([(r['native_slot'], r['pitch_variant_degrees'], r['segments'][0]['clip']) for r in routes], [(slot, angle, clip_) for angle in (0.0, 45.0) for slot, clip_ in (('UpperBody', 'ab3p:TP_Alpha_Q_Cast_UB'), ('LowerBody', 'ab3p:Alpha.TP_Core_Stand'))])
        self.assertEqual({(r['play_rate'], r['stop_with_effect'], r['equipment_class'], r['agent'], r['blend_in']) for r in routes}, {(1.5, True, 'Ability_Alpha_Q', 'Alpha', .1)})
        self.assertEqual([(r['native_slot'], r['motion_direction_degrees'], r['play_rate']) for r in document['third_person'] if r['fxc'].endswith('_Dash')], [('FullBody', 0, .75), ('FullBody', -45, .75)])
        self.assertEqual([(r['fxc'].rsplit('_', 1)[1], r['equipment_class'], r['segments'][0]['clip']) for r in document['third_person_equippable']], [(name, 'Ability_Alpha_Q', 'ab3p:ABTP_Alpha_Q_Open') for name in ('CastBase', 'Throw')])
        listed, = manifest['ability_supplements']; raw = (self.root / 'pack' / listed['file']).read_bytes(); self.assertEqual((listed['agent'], listed['sha256']), ('Alpha', hashlib.sha256(raw).hexdigest()))
        self.assertEqual(self.bundle('manifest.json')['ability_supplements'], [{'agent': 'Alpha', 'file': 'ability-3p/supplement.json', 'sha256': listed['sha256']}])

    def test_a_montage_is_written_so_that_the_program_can_play_it(self):
        name = next(n for n, d in self.game.items() if n.rsplit('/', 1)[1] == 'TP_Alpha_Dash_North_Montage'); cast = next(n for n, d in self.game.items() if n.rsplit('/', 1)[1] == 'TP_Alpha_Dash_NorthWest_Montage')
        self.game[name]['Objects'][0]['Data']['Properties']['BlendOut'] = {'BlendTime': -.2}; self.game[cast]['Facts']['Slots'][0]['Segments'][0]['AnimPlayRate'] = -1.0; manifest = self.run_kit()
        route, = [r for r in self.supplement()['third_person'] if r['fxc'].endswith('_Dash')]; self.assertEqual((route['montage'], route['blend_out']), ('TP_Alpha_Dash_North_Montage', 0.0))
        self.assertIn('third-person movement not readable: TP_Alpha_Dash_NorthWest_Montage (played backwards, which the program does not show)', [r['reason'] for r in manifest['left_out']])

    def test_every_third_person_clip_lies_on_its_skeleton_inside_the_file(self):
        self.run_kit(); document = self.supplement(); folder = self.root / 'pack/Alpha/ability-3p'; raw = (folder / document['animation_binary']['file']).read_bytes()
        self.assertEqual((raw[:8], hashlib.sha256(raw).hexdigest()), (b'MVMPOV01', document['animation_binary']['sha256'])); self.assertEqual(sum(c['frames'] * len(c['bones']) * 40 for c in document['clips']) + 16, len(raw))
        self.assertEqual(len({c['name'] for c in document['clips']}), len(document['clips']))
        for c in document['clips']:
            skeleton = (folder / c['source_skeleton']['file']).read_bytes(); self.assertEqual(hashlib.sha256(skeleton).hexdigest(), c['source_skeleton']['sha256'])
            self.assertLessEqual(set(c['bones']), {b['Name'] for b in json.loads(skeleton)['Bones']}); self.assertIn('/3P/', c['source_path'])

    def test_a_body_clip_carries_only_the_bones_it_moves(self):
        name = A + 'Ability_Q/3P/Anims/TP_Alpha_Q_Cast_UB'; self.game[name]['Facts']['Keyed'] = '0101'; row = array('f', [*FRAME[:10], *(0, 0, 0, 1, 7, 0, 0, 1, 1, 1), *FRAME[10:], *(0, 0, 0, 1, 9, 0, 0, 1, 1, 1)]).tobytes(); self.game[name]['_frames'] = row * 3
        self.run_kit(); document = self.supplement(); found = next(c for c in document['clips'] if c['name'] == 'ab3p:TP_Alpha_Q_Cast_UB'); raw = (self.root / 'pack/Alpha/ability-3p/ability-3p.bin').read_bytes()
        values = array('f'); values.frombytes(raw[found['byte_offset']:found['byte_offset'] + 3 * 2 * 40]); self.assertEqual((found['bones'], found['keyed'], found['reliable'], [values[i] for i in range(4, 60, 10)]), (['Spine1', 'L_Hand'], '11', '11', [7, 9] * 3))
        self.assertNotIn('ab3p:TP_Alpha_Q_Lean_Add', [c['name'] for c in document['clips']])  # nothing plays it

    def test_a_held_ability_has_its_poses_and_its_model_on_the_hand(self):
        self.run_kit(); document = self.supplement(); held, = document['third_person_bases']; rig, = document['third_person_rigs']
        self.assertEqual({k: (v['clip'], v['rate_scale']) for k, v in held['upper_slots'].items()}, {'idle': ('ab3p:TP_Alpha_Q_Idle_UB', 1.0), 'walk': ('ab3p:TP_Alpha_Q_Walk_UB', 1.0), 'run': ('ab3p:TP_Alpha_Q_Run_UB', 1.25)})  # an additive clip is no pose
        self.assertEqual((list(held['lower_slots']), rig['source_3p'], rig['attach_socket']['bone'], rig['third_person_slots']['gun_idle']), (['idle'], A + 'Ability_Q/Ability_Alpha_Q:WeaponMesh3P', 'L_Hand', 'ab3p:ABTP_Alpha_S0_Q_Idle'))
        part, = rig['attachments']; self.assertEqual((part['component'], part['socket_bone'], part['component_relative']['translation_ue_cm'], part['materials'][0]['source_material']), ('Part_3P', 'Arm', [4.0, 0, 0], A + 'VFX/MI_Glow'))
        self.assertEqual(rig['materials'], [{'name': 'MI_Glow', 'source_material': '/Game/VFX/Materials/2_Clear_MI', 'missing': 'the class makes this part see-through'}])

    def test_a_point_only_the_agents_own_model_has_is_found_on_it(self):
        turn = [0, 0, .5 ** .5, .5 ** .5]; ring = {'Index': 2, 'Name': 'Ring', 'ParentIndex': 1, 'RotationUEQuat': turn, 'TranslationUECm': [0, 0, 100], 'Scale3D': [1, 1, 1]}; own = lambda name: {**self.game[A + 'Ability_Q/3P/Models/AB_Alpha_S0_Q_Pet_Skelmesh'], 'Facts': {'Name': name, 'MaterialSlots': [], 'Bones': [*BONES, ring], 'Sockets': [{**SOCKET, 'Name': 'RingPoint', 'Bone': 'Ring', 'RelativeLocationUECm': [1, 0, 0], 'RelativeRotationUEDeg': {}}]}}
        ability = self.game[A + 'Ability_Q/Ability_Alpha_Q']['Objects'][1]['Data']['Properties']; spawn = self.game[A + 'Ability_Q/FXC_Alpha_Q_Cast']['Objects'][-1]['Data']['Properties']
        ability['EquippableAttachPoint1P'] = 'RingPoint'; ability['EquippableAttachPoint3P'] = 'RingPoint'; spawn['AttachPoint1P'] = 'Ring'; self.assertIn('no known place', str(self.run_kit()['left_out']))
        for side, prefix in (('1P', 'FP'), ('3P', 'TP')): self.game[f'{A}{side}/Models/{prefix}_Alpha_S0_Skelmesh'] = own(f'{prefix}_Alpha_S0_Skelmesh')
        shutil.rmtree(self.root / 'work'); manifest = self.run_kit(); self.assertNotIn('no known place', str(manifest['left_out'])); rig, = self.bundle('ability-pov/ability-pov.json')['rigs']; at = rig['attach_socket']; held, = self.supplement()['third_person_rigs']
        self.assertEqual((at['bone'], [round(v, 4) for v in at['translation_ue_cm']], [round(v, 4) for v in at['rotation_ue_quat']]), ('Arm', [0, 1, 100], [round(v, 4) for v in turn])); self.assertEqual(held['attach_socket']['bone'], 'Root')
        particle, = [p for p in self.bundle('ability-pov/ability-pov.json')['abilities'][0]['particles'] if p['fxc'].endswith('_Cast')]; self.assertEqual((particle['target'], particle['socket']['bone'], particle['socket']['translation_ue_cm']), ('arms', 'Arm', [0, 0, 100]))

    def test_an_effect_without_a_point_sits_at_the_origin_of_the_held_model(self):
        held = self.game[A + 'Ability_Q/3P/Models/AB_Alpha_S0_Q_Pet_Skelmesh']['Facts']; held['Bones'] = [{**held['Bones'][0], 'RotationUEQuat': [0, 0, .5 ** .5, .5 ** .5], 'TranslationUECm': [2, 0, 0]}, *held['Bones'][1:]]
        glow = lambda **at: {'Template1P': ref('ParticleSystem', A + 'VFX/PS_Glow'), 'Attach1P': {**at, 'RelativeTransform': {}}}; self.game[A + 'Ability_Q/FXC_Alpha_Q_Equip'] = blueprint('FXC_Alpha_Q_Equip', objects=[('Core_GEN_VARIABLE', 'EffectParticlesComponent', glow(Bone='None')), ('Unsaid_GEN_VARIABLE', 'EffectParticlesComponent', glow()),
            *((name, 'Comp_FXC_SpawnParticle_Equippable_C', {'EmitterTemplate1P': ref('ParticleSystem', A + 'VFX/PS_Glow'), **at}) for name, at in (('Plain_GEN_VARIABLE', {}), ('Gone_GEN_VARIABLE', {'AttachPoint1P': 'MuzzlePoint'})))])
        manifest = self.run_kit(); found = [p for p in self.bundle('ability-pov/ability-pov.json')['abilities'][0]['particles'] if p['fxc'].endswith('_Equip')]
        self.assertEqual({(p['component'].split('_')[0], p['target'], p['socket']['bone'], *(round(v, 4) for v in p['socket']['rotation_ue_quat'] + p['socket']['translation_ue_cm']), 'best guess' in p['socket']['evidence']) for p in found}, {(name, 'gun', 'Root', 0, 0, -.7071, .7071, 0, 2, 0, guess) for name, guess in (('Core', False), ('Plain', False), ('Gone', True))})
        self.assertEqual([r['reason'] for r in manifest['left_out'] if 'sits' in r['reason']], ['the class does not say where it sits (PS_Glow)'])

    def test_first_person_clips_never_reach_a_body(self):
        self.game[A + 'Ability_Q/FXC_Alpha_Q_Dash']['Objects'][1]['Data']['Properties']['AnimationMontages3P'][1]['Value'] = ref('AnimMontage', A + 'Ability_Q/1P/Anims/FP_Alpha_DashNW_Montage'); self.game[A + 'Ability_Q/1P/Anims/FP_Alpha_DashNW_Montage'] = montage('FP_Alpha_DashNW_Montage', {'Arms': A + 'Ability_Q/1P/Anims/FP_Alpha_Q_Cast'})
        manifest = self.run_kit(); self.assertFalse([c for c in self.supplement()['clips'] if '/1P/' in c['source_path']]); self.assertIn('clip: not a third-person animation', [row['reason'] for row in manifest['left_out'] if row['class'] == 'FP_Alpha_Q_Cast'])

    def test_what_an_ability_placed_moves_no_body(self):
        q = A + 'Ability_Q/'; self.game[q + 'FXC_Alpha_Q_PetBite'] = blueprint('FXC_Alpha_Q_PetBite', objects=[('Play', 'Comp_FXC_PlayAnimation_ShooterCharacter_C', {'3P_Animation': ref('AnimSequence', q + '3P/Anims/ABTP_Alpha_S0_Q_Pet_Run')}), ('Gone', 'Comp_FXC_PlayAnimation_ShooterCharacter_C', {'3P_Animation': ref('AnimSequence', q + '3P/Anims/TP_Gone')})])
        manifest = self.run_kit(); self.assertFalse([r for r in self.supplement()['third_person'] if r['fxc'].endswith('_PetBite')])
        self.assertEqual({row['class']: row['reason'] for row in manifest['left_out'] if row['class'] in ('FXC_Alpha_Q_PetBite', 'ABTP_Alpha_S0_Q_Pet_Run')}, {'FXC_Alpha_Q_PetBite': 'third-person movement not readable: TP_Gone (not in the export)', 'ABTP_Alpha_S0_Q_Pet_Run': 'clip: moves something the ability placed, not the body'})

    def test_a_creature_is_named_by_its_class_and_moves_on_its_own_skeleton(self):
        self.run_kit(); rig, = self.bundle('creatures/creatures.json')['rigs']
        self.assertEqual((rig['classes'], {k: v['clip'] for k, v in rig['clips'].items()}, rig['joints']), ([A + 'Ability_Q/Pawn_Alpha_Q_Pet'], {'run': 'ABTP_Alpha_S0_Q_Pet_Run', 'idle': 'ABTP_Alpha_S0_Q_Pet_Idle'}, 2))
        values = array('f'); values.frombytes((self.root / 'pack/Alpha/creatures/creatures.bin').read_bytes()); self.assertEqual(len(values), 2 * 3 * 2 * 12)
        for got, want in zip(values[:24], (1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0) * 2): self.assertAlmostEqual(got, want, 4)

    def test_a_creature_plays_the_clips_its_class_or_its_graph_names(self):
        q, pet = A + 'Ability_Q/', self.game[A + 'Ability_Q/Pawn_Alpha_Q_Pet']['Objects'][-1]['Data']['Properties']; states = lambda: {k: v['clip'] for k, v in self.bundle('creatures/creatures.json')['rigs'][0]['clips'].items()}
        for name in ('ABTP_Alpha_S0_Q_Pet_Big_Idle', 'ABTP_Alpha_S0_Q_Pet_Big_Walk', 'ABTP_Alpha_S0_Q_Pet_Odd'): self.game[q + '3P/Anims/' + name] = clip(name, q + '3P/Models/Pet_Skeleton')
        blend, graph = q + '3P/Anims/ABTP_Alpha_S0_Q_Pet_NavSet', q + '3P/Models/Pet_AnimGraph'; self.game[blend] = {**simple('animation', 'BlendSpace', 'ABTP_Alpha_S0_Q_Pet_NavSet'), 'Facts': {'Name': 'ABTP_Alpha_S0_Q_Pet_NavSet', 'Samples': [{'Animation': q + '3P/Anims/ABTP_Alpha_S0_Q_Pet_Big_Walk.0', 'SampleValue': [0, 100, 0]}]}}
        self.game[graph] = {**blueprint('Pet_AnimGraph', defaults={'AnimGraphNode_SequencePlayer': {'Sequence': ref('AnimSequence', q + '3P/Anims/ABTP_Alpha_S0_Q_Pet_Big_Idle')}, 'AnimGraphNode_BlendSpacePlayer': {'BlendSpace': ref('BlendSpace', blend)}}), 'Kind': 'animgraph'}
        pet['AnimClass'] = ref('AnimBlueprintGeneratedClass', graph); pet['AnimationData'] = {'AnimToPlay': ref('AnimSequence', q + '3P/Anims/ABTP_Alpha_S0_Q_Pet_Odd')}; self.run_kit(); self.assertEqual(states(), {**dict.fromkeys(('run', 'walk'), 'ABTP_Alpha_S0_Q_Pet_Big_Walk'), 'idle': 'ABTP_Alpha_S0_Q_Pet_Big_Idle'})
        pet['AnimationMode'] = 'EAnimationMode::AnimationSingleNode'; shutil.rmtree(self.root / 'work'); self.run_kit(); self.assertEqual(states(), dict.fromkeys(('run', 'idle'), 'ABTP_Alpha_S0_Q_Pet_Odd'))

    def test_state_names_are_not_mixed_up(self):
        names = [f'ABTP_X_S0_4_Pet_{s}' for s in ('Attack_Intro', 'Attack_Loop', 'Idle_Loop', 'Activate_Intro', 'Intro', 'Run_N', 'Run_NE')]
        self.assertEqual(states_of(names), {'run': names[5], 'idle': names[2], 'intro': names[4], 'attack_intro': names[0], 'attack': names[1]})
        names = [f'ABTP_X_S0_E_Orb_{s}' for s in ('Non_Active', 'Active', 'Fire')]; self.assertEqual(states_of(names), {'idle': names[1], 'attack': names[2]})
        names = [f'ABTP_X_S0_Q_Wolf_{s}' for s in ('Jump_Loop', 'Jump_Land_to_Idle', 'Run_N', 'Idle')]; self.assertEqual(states_of(names, graph=names[:2]), {'fall': names[0], 'run': names[2], 'idle': names[3]})

    def test_an_agent_that_cannot_be_exported_is_left_out_with_its_reason(self):
        self.failing = {'Beta/classes': 'No such folder'}; manifest = self.run_kit('Beta,Alpha,Gamma')
        self.assertEqual(manifest['made'], ['Alpha', '_Common']); reasons = {row['agent']: row['reason'] for row in manifest['left_out'] if row['class'] is None}
        self.assertEqual(reasons, {'Beta': 'No such folder', 'Gamma': 'The installed game has no agent of this name'})

    def test_without_animations_the_effects_are_still_made(self):
        self.failing = {'Alpha/clips': 'out of memory'}; manifest = self.run_kit(); self.assertFalse((self.root / 'pack/Alpha/ability-pov').exists()); self.assertTrue(self.bundle()['particles'])
        row, = [r for r in manifest['agents'] if r['code'] == 'Alpha']; self.assertEqual((manifest['made'], row['first_person'], row['creatures']), (['Alpha', '_Common'], 0, 0))
        reasons = {r['class']: r['reason'] for r in manifest['left_out'] if r['agent'] == 'Alpha' and 'animations' in r['reason']}
        self.assertEqual(reasons, {'animations': 'its animations could not be exported: out of memory', 'Ability_Alpha_Q': 'its animations could not be exported', 'AB_Alpha_S0_Q_Pet_Skelmesh': 'its animations could not be exported'})

    def test_the_set_has_the_kit_number_the_app_asks_for(self):
        text = (Path(__file__).resolve().parents[2] / 'Effects/EffectSets.cs').read_text(encoding='utf-8-sig'); self.assertEqual((int(re.search(r'const int Kit=(\d+);', text)[1]), self.run_kit()['kit']), (kit.KIT, kit.KIT))

    def test_animations_that_failed_are_tried_again(self):
        self.failing = {'Alpha/clips': ['out of memory']}; manifest = self.run_kit('Alpha,Beta'); names = [name for _, name in self.calls]  # once more in the same run, after the others
        self.assertEqual((names.count('Alpha/clips'), names.index('Beta/classes') < len(names) - 1 - names[::-1].index('Alpha/clips'), manifest['made']), (2, True, ['Alpha', 'Beta', '_Common'])); self.assertFalse([r for r in manifest['left_out'] if 'animations' in r['reason']]); self.assertTrue(self.bundle('ability-pov/ability-pov.json')['abilities'])

    def test_an_agent_without_its_animations_is_not_finished(self):
        self.failing = {'Alpha/clips': 'out of memory'}; self.run_kit(); self.assertFalse((self.root / 'work/agents/Alpha/finished').exists()); before = len(self.calls); self.failing = {}
        manifest = self.run_kit(); self.assertEqual([name for _, name in self.calls[before:]], ['Alpha/clips']); self.assertFalse([r for r in manifest['left_out'] if 'animations' in r['reason']]); self.assertTrue((self.root / 'work/agents/Alpha/finished').is_file())

    def test_arms_that_cannot_be_read_name_every_ability(self):
        del self.game[CORE + '1P/Models/FP_Core_Skeleton']; manifest = self.run_kit(); self.assertLessEqual({'first-person abilities', 'Ability_Alpha_Q'}, {r['class'] for r in manifest['left_out']})

    def common(self, name): return json.loads((self.root / 'pack/_Common' / name).read_text(encoding='utf-8'))

    def test_guns_spike_and_orbs_are_one_shared_bundle(self):
        row = self.run_kit()['agents'][-1]; folder = self.root / 'pack'
        self.assertEqual((row['code'], row['manifest'], row['guns'], row['muzzle'], row['hits'], row['impacts']), ('_Common', '_Common/native-vfx.json', 1, '_Common/muzzle/native-muzzle-profiles.json', '_Common/hits/native-vfx.json', '_Common/impacts/world-impacts.json'))
        self.assertIn('/Game/Equippables/Bomb/FXC_Toy_Plant', self.common('native-vfx.json')['actors']); pinned = self.common('manifest.json')
        self.assertEqual(sorted(f['file'] for f in pinned['files']), sorted(p.relative_to(folder / '_Common').as_posix() for p in (folder / '_Common').rglob('*') if p.is_file() and p.relative_to(folder / '_Common').as_posix() not in ('manifest.json', 'native-vfx.json')))
        self.assertEqual(kit.common_job([file_name(p) for p in self.game])['roots'], sorted({*kit.SKELETONS, *(file_name(p) for p in self.game if p.startswith(('/Game/Equippables/Guns/Rifles/Toy/')) and '/S0/' not in p or p.startswith(('/Game/Environment/', '/Game/Equippables/Bomb/')) or p.rsplit('/', 1)[-1] in ('FXC_CharacterImpact_Base', 'UltPointOrb'))}))

    def test_the_ultimate_orb_is_made_with_its_parents_parts(self):
        self.run_kit(); orb = self.common('native-vfx.json')['actors']['/Game/GameObjects/CollectibleOrbs/UltPointOrb']
        self.assertEqual([(c['name'], c.get('mesh') or c.get('particle')) for c in orb['components']], [('Orb_GEN_VARIABLE', A + 'VFX/SM_Orb'), ('Glow_GEN_VARIABLE', A + 'VFX/PS_Glow')])

    def test_a_gun_fires_its_own_effect_with_the_parents_other_values(self):
        self.run_kit(); document = self.common('muzzle/native-muzzle-profiles.json'); gun, = document['variants']; state, = gun['states']; toy = '/Game/Equippables/Guns/Rifles/Toy/'
        self.assertEqual((gun['weapon_code'], gun['source_forced_silencer'], state['fire_fxc'], state['firing_rate'], state['projectiles_per_shot'], state['projectile'], document['shots']), ('Toy', True, toy + 'FXC_Toy_Silenced_Fire', 9.5, 2, toy + 'Projectile_Toy', []))
        binding, = document['components'][0]['bindings']; self.assertEqual((binding['perspective'], binding['particle'], binding['attach_point'], binding['error_type']), ('FXs1P', toy + 'S0/VFX/MFlash_Toy', 'MuzzlePoint', 'E0'))
        picture, = self.common('muzzle/materials-manifest.json')['materials']; self.assertEqual((picture['native_texture_path'], picture['switches'], picture['alpha_basis'].startswith('best guess')), (toy + 'S0/VFX/T_Flash', {'Use Alpha Channel': True}, False))

    def test_a_gun_is_written_under_the_apps_code(self):
        def moved(value): return value.replace('/Rifles/Toy/', '/SniperRifles/Doublesniper/') if isinstance(value, str) else {moved(k): moved(v) for k, v in value.items()} if isinstance(value, dict) else type(value)(moved(v) for v in value) if isinstance(value, (list, tuple)) else value
        self.game = moved(self.game); self.run_kit()
        self.assertEqual(([v['weapon_code'] for v in self.common('muzzle/native-muzzle-profiles.json')['variants']], list(self.common('impacts/world-impacts.json')['guns'])), (['DoubleSniper'], ['DoubleSniper']))

    def test_hits_and_impacts_keep_the_games_tables(self):
        self.run_kit(); toy = '/Game/Equippables/Guns/Rifles/Toy/'; tables = self.common('hits/confirmed-character-selector.json')
        self.assertEqual({f['file']: f['sha256'] for f in self.common('hits/manifest.json')['files']}['confirmed-character-selector.json'], hashlib.sha256((self.root / 'pack/_Common/hits/confirmed-character-selector.json').read_bytes()).hexdigest())
        self.assertEqual((sorted(self.common('hits/native-vfx.json')['particles']), tables['selection_tables']['Non Blood Particles']['HeadKill']['orientation'], list(tables['curves'])), ([A + 'VFX/PS_Glow', A + 'VFX/PS_Glow_FOE', toy + 'S0/VFX/MFlash_Toy'], 'Out', ['/Game/VFX/Curves/Size_CURVE']))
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
        self.stop_at = None; before = len(self.calls); self.run_kit(); self.assertEqual([name for _, name in self.calls[before:]], ['Alpha/clips'])
        before = len(self.calls); self.run_kit(); self.assertEqual(self.calls[before:], []); self.assertTrue((self.root / 'pack.incomplete-1').is_dir())

    def test_what_another_version_of_the_tool_made_is_made_again(self):
        self.run_kit(); before = len(self.calls); folder = self.root / 'work/agents/Alpha'
        with mock.patch.object(kit, 'scripts', lambda: 'newer'): self.run_kit()
        self.assertEqual(self.calls[before:], []); self.assertTrue((folder / 'bundle.incomplete-1').is_dir()); self.assertEqual((folder / 'finished').read_text(), 'newer')  # same exports, new bundle
        write = lambda text: ((self.root / 'EffectAssetExport.exe').write_text(text), kit.prepare(kit.Run(self.root / 'work', self.native), self.root / 'pack', VERSION, 'animation', self.root / 'EffectAssetExport.exe', 'Alpha'))
        write('one'); self.assertEqual([name for _, name in self.calls[before:]], ['_Common/classes', 'Alpha/classes', 'Alpha/clips']); before = len(self.calls); write('one'); self.assertEqual(self.calls[before:], [])
        job = json.loads((folder / 'clips.job.json').read_text(encoding='utf-8')); job['roots'].pop(); (folder / 'clips.job.json').write_text(json.dumps(job), encoding='utf-8'); (folder / 'finished').unlink(); write('one'); self.assertEqual([name for _, name in self.calls[before:]], ['Alpha/clips'])

    def test_classes_are_listed_from_the_game_and_other_platforms_are_left_out(self):
        import re
        job = kit.classes_job('Alpha'); self.assertEqual(job['folders'], ['ShooterGame/Content/Characters/Alpha/']); out = lambda path: any(re.search(x, path, re.I) for x in job['exclude'])
        base = 'ShooterGame/Content/Characters/Alpha/'
        self.assertTrue(all(map(out, [base + 'S0/Ability_Q/Console/A.uasset', base + 'Alpha_PC.uasset', base + 'S0/3P/Models/TP_Alpha_S0_Skelmesh.uasset', base + 'S0/VFX/PS_AgentSelect/P.uasset'])))
        self.assertFalse(any(map(out, [base + 'S0/Ability_Q/FXC_Alpha.uasset', base + 'S0/Ability_Q/1P/Models/AB_Alpha_S0_Q_Pet_Skelmesh.uasset', base + 'S0/VFX/PS_Q/P.uasset'])))

    def test_names_that_differ_in_letter_case_are_the_same_package(self):
        self.run_kit(); source = Source([self.root / 'work/agents/Alpha/classes']); self.assertEqual(source.name(A + 'vfx/ps_glow.0'), A + 'VFX/PS_Glow'); self.assertEqual(package_of('/Game/A/B.12'), '/Game/A/B')
        bundle = Bundle(source); self.assertEqual(bundle.particle(A + 'vfx/PS_GLOW'), A + 'VFX/PS_Glow'); self.assertEqual(list(bundle.particles), [A + 'VFX/PS_Glow'])

    def test_multi_agent_run_batches_classes_and_clips_into_single_mounts(self):
        manifest = self.run_kit('Alpha,Beta')
        self.assertEqual(manifest['made'], ['Alpha', 'Beta', '_Common'])
        self.assertIn(['_Common/classes', 'Alpha/classes', 'Beta/classes'], self.batch_calls)

    def test_mid_batch_stop_preserves_finished_agents_on_resume(self):
        self.stop_at = 'Beta/classes'
        with self.assertRaises(kit.Stopped): self.run_kit('Alpha,Beta')
        self.stop_at = None; before = len(self.calls)
        manifest = self.run_kit('Alpha,Beta')
        self.assertEqual(manifest['made'], ['Alpha', 'Beta', '_Common'])
        resumed = [name for _, name in self.calls[before:]]
        self.assertNotIn('_Common/classes', resumed)
        self.assertNotIn('Alpha/classes', resumed)
        self.assertIn('Beta/classes', resumed)

    def test_mid_batch_rss_abort_preserves_finished_and_splits_remaining(self):
        self.agents = ('Alpha', 'Beta', 'Gamma')
        self.rss_abort_at = 'Beta/classes'
        manifest = self.run_kit('Alpha,Beta,Gamma')
        self.assertEqual(manifest['made'], ['Alpha', 'Beta', 'Gamma', '_Common'])
        # _Common and Alpha finished before Beta hit RSS abort, so they were NOT repeated!
        names = [name for _, name in self.calls]
        self.assertEqual(names.count('_Common/classes'), 1)
        self.assertEqual(names.count('Alpha/classes'), 1)

    def test_batch_chunking_splits_large_agent_lists(self):
        self.agents = ('Alpha', 'Beta', 'Gamma')
        with mock.patch.object(kit, 'CLASSES_BATCH_CHUNK', 2):
            manifest = self.run_kit('Alpha,Beta,Gamma')
        self.assertEqual(manifest['made'], ['Alpha', 'Beta', 'Gamma', '_Common'])
        self.assertEqual(self.batch_calls[:2], [['_Common/classes', 'Alpha/classes'], ['Beta/classes', 'Gamma/classes']])

    def test_paprika_effect_particles_perspective_attach3p_and_actor_links(self):
        pap = '/Game/Characters/Paprika/S0/'
        bead_ps = pap + 'VFX/C/Paprika_C_AnchorBeadGlow_PS'
        flash_ps = pap + 'VFX/Q/Paprika_Q_FlashExplode_PS'
        dome_ps = pap + 'VFX/X/Paprika_X_DomeExplode_PS'
        glow_mi = A + 'VFX/MI_Glow'
        q90 = {'X': 0.0, 'Y': 0.0, 'Z': 0.5 ** 0.5, 'W': 0.5 ** 0.5}
        packages = {
            bead_ps: particle('Paprika_C_AnchorBeadGlow_PS', glow_mi, pap + 'VFX/C/'),
            flash_ps: particle('Paprika_Q_FlashExplode_PS', glow_mi, pap + 'VFX/Q/'),
            dome_ps: particle('Paprika_X_DomeExplode_PS', glow_mi, pap + 'VFX/X/'),
            glow_mi: self.game[glow_mi], A + 'VFX/M_Root': self.game[A + 'VFX/M_Root'], A + 'VFX/T_Mask': self.game[A + 'VFX/T_Mask'],
            pap + 'Ability_4/GameObject_Paprika_4_PullBlast': blueprint('GameObject_Paprika_4_PullBlast'),
            pap + 'Ability_4/FXC_Paprika_4_PullBlastTelegraph': blueprint('FXC_Paprika_4_PullBlastTelegraph', defaults={'InitialLifeSpan': 1.0}, objects=[
                ('BeadVFX_01_GEN_VARIABLE', 'EffectParticlesComponent', {
                    'AllyTemplate3P': ref('ParticleSystem', bead_ps), 'EnemyTemplate3P': ref('ParticleSystem', bead_ps),
                    'Attach3P': {'Bone': 'Bead_01', 'RelativeTransform': {'Translation': {'X': 12.0, 'Y': -4.0, 'Z': 8.0}, 'Rotation': q90, 'Scale3D': {'X': 1.5, 'Y': 1.5, 'Z': 1.5}}},
                }),
                ('BeadVFX_02_GEN_VARIABLE', 'EffectParticlesComponent', {
                    'AllyTemplate3P': ref('ParticleSystem', bead_ps), 'Template1P': ref('ParticleSystem', bead_ps),
                    'Attach3P': {'Bone': 'Bead_02', 'RelativeTransform': {'Translation': {'X': -12.0, 'Y': 4.0, 'Z': 8.0}, 'Rotation': {'X': 0, 'Y': 0, 'Z': 0, 'W': 1}, 'Scale3D': {'X': 1.0, 'Y': 1.0, 'Z': 1.0}}},
                    'Attach1P': {'Bone': 'Bead_02', 'RelativeTransform': {'Translation': {'X': 2.0, 'Y': 3.0, 'Z': 4.0}}},
                }),
                ('Hidden3P_GEN_VARIABLE', 'EffectParticlesComponent', {'bShowIn3P': False, 'AllyTemplate3P': ref('ParticleSystem', bead_ps), 'Template1P': ref('ParticleSystem', bead_ps), 'Attach1P': {'Bone': 'VFX_Camera'}}),
                ('Dormant_GEN_VARIABLE', 'EffectParticlesComponent', {'bAutoActivate': False, 'AllyTemplate3P': ref('ParticleSystem', bead_ps), 'Attach3P': {'Bone': 'Bead_03'}}),
            ]),
            pap + 'Ability_Q/Projectile_Paprika_Q_RedirectFlash': blueprint('Projectile_Paprika_Q_RedirectFlash', objects=[
                ('FlashbangExplosion_GEN_VARIABLE', 'FlashbangExplosion_PopFlash_C', {'FlashGrenadeDuration': 0.4, 'FlashVFX': ref('ParticleSystem', flash_ps), 'FlashVFX_FOE': ref('ParticleSystem', flash_ps)}),
            ]),
            pap + 'Ability_Q/Projectile_Paprika_Q_RedirectFlash_Underhand': blueprint('Projectile_Paprika_Q_RedirectFlash_Underhand', pap + 'Ability_Q/Projectile_Paprika_Q_RedirectFlash'),
            pap + 'Ability_X/GameObject_Paprika_X_LevitateZone': blueprint('GameObject_Paprika_X_LevitateZone'),
            pap + 'Ability_X/FXC_PAPRIKADOME_X_Explosion': {**blueprint('FXC_PAPRIKADOME_X_Explosion', defaults={'InitialLifeSpan': 2.5}), 'Uses': [{'Class': 'ParticleSystem', 'Package': dome_ps}]},
        }
        folder = self.root / 'paprika'; (folder / 'p').mkdir(parents=True); rows = []
        for idx, (path, document) in enumerate(packages.items()):
            doc = dict(document); file_data = doc.pop('_file', None); files = []
            if file_data:
                suffix, raw = file_data; t = folder / f'e/{idx}{suffix}'; t.parent.mkdir(parents=True, exist_ok=True); t.write_bytes(raw); files.append(f'e/{idx}{suffix}')
            (folder / f'p/{idx}.json').write_text(json.dumps({'Package': path, **doc}), encoding='utf-8')
            rows.append({'Package': path, 'Kind': doc['Kind'], 'File': f'p/{idx}.json', 'Files': files, 'Error': None})
        classes = [p for p, d in packages.items() if d['Kind'] == 'class']
        (folder / 'export-results.json').write_text(json.dumps({'Schema': 'mvm-effect-export-1', 'Failed': False, 'Classes': classes, 'Packages': rows}), encoding='utf-8')
        made = Bundle(Source([folder])); made.build(classes)

        # 1. AllyTemplate3P / EnemyTemplate3P / Template1P + Attach3P bone & transform in hud & fxc_spawns
        fxc_tele = pap + 'Ability_4/FXC_Paprika_4_PullBlastTelegraph'
        hud = made.actors[fxc_tele]['hud']
        bead1_ally = next(h for h in hud if h['component'] == 'BeadVFX_01_GEN_VARIABLE' and h['key'] == 'AllyTemplate3P')
        self.assertEqual((bead1_ally['perspective'], bead1_ally['attach_point'], bead1_ally['offset'], bead1_ally['emitter_offset'], bead1_ally['emitter_scale'], bead1_ally['start_active']),
                         ('3P', 'Bead_01', {'X': 12.0, 'Y': -4.0, 'Z': 8.0}, {'X': 12.0, 'Y': -4.0, 'Z': 8.0}, {'X': 1.5, 'Y': 1.5, 'Z': 1.5}, True))
        self.assertAlmostEqual(bead1_ally['emitter_rotation']['Yaw'], 90.0, places=3)
        self.assertTrue(any(h['component'] == 'BeadVFX_01_GEN_VARIABLE' and h['key'] == 'EnemyTemplate3P' and h['perspective'] == '3P' for h in hud))
        bead2_1p = next(h for h in hud if h['component'] == 'BeadVFX_02_GEN_VARIABLE' and h['key'] == 'Template1P')
        self.assertEqual((bead2_1p['perspective'], bead2_1p['attach_point'], bead2_1p['emitter_offset']), ('1P', 'Bead_02', {'X': 2.0, 'Y': 3.0, 'Z': 4.0}))
        self.assertFalse(any(h['component'] == 'Hidden3P_GEN_VARIABLE' and h['perspective'] == '3P' for h in hud))
        hidden_1p = next(h for h in hud if h['component'] == 'Hidden3P_GEN_VARIABLE' and h['key'] == 'Template1P')
        self.assertTrue(hidden_1p['attach_camera'])
        dormant = next(h for h in hud if h['component'] == 'Dormant_GEN_VARIABLE')
        self.assertFalse(dormant['start_active'])

        # 2. GameObject_Paprika_4_PullBlast -> FXC_Paprika_4_PullBlastTelegraph + Attach3P in fxc_spawns
        pull = made.actors[pap + 'Ability_4/GameObject_Paprika_4_PullBlast']
        self.assertEqual(pull['fxc']['ActiveTelegraphFXC'], fxc_tele)
        sp1 = next(s for s in made.fxc_spawns[fxc_tele]['spawners'] if s['component'] == 'BeadVFX_01_GEN_VARIABLE')
        sp2 = next(s for s in made.fxc_spawns[fxc_tele]['spawners'] if s['component'] == 'BeadVFX_02_GEN_VARIABLE')
        self.assertEqual((sp1['bone'], sp1['location'], sp1['scale']), ('Bead_01', {'X': 12.0, 'Y': -4.0, 'Z': 8.0}, {'X': 1.5, 'Y': 1.5, 'Z': 1.5}))
        self.assertAlmostEqual(sp1['rotation']['Yaw'], 90.0, places=3)
        self.assertEqual((sp2['bone'], sp2['location']), ('Bead_02', {'X': -12.0, 'Y': 4.0, 'Z': 8.0}))

        # 3. FlashbangExplosion_PopFlash_C -> Paprika_Q_FlashExplode_PS + DestroyedFlashExplosionFXC (inherited by Underhand too)
        self.assertIn(flash_ps, made.particles)
        for proj_path in (pap + 'Ability_Q/Projectile_Paprika_Q_RedirectFlash', pap + 'Ability_Q/Projectile_Paprika_Q_RedirectFlash_Underhand'):
            synth = made.actors[proj_path]['fxc']['DestroyedFlashExplosionFXC']
            self.assertEqual(made.fxc_spawns[synth]['spawners'][0]['ally'], flash_ps)
            self.assertEqual(made.fxc_spawns[synth]['scalars']['InitialLifeSpan'], 0.4)

        # 4. GameObject_Paprika_X_LevitateZone -> FXC_PAPRIKADOME_X_Explosion
        dome_fxc = pap + 'Ability_X/FXC_PAPRIKADOME_X_Explosion'
        self.assertEqual(made.actors[pap + 'Ability_X/GameObject_Paprika_X_LevitateZone']['fxc']['ExplosionFXC'], dome_fxc)
        self.assertIn(dome_ps, made.particles)
        self.assertEqual(made.actors[dome_fxc]['script']['particles'], [dome_ps])
        self.assertEqual(made.fxc_spawns[dome_fxc]['scalars']['InitialLifeSpan'], 2.5)

    def test_ability_arms_honors_bautoactivate_and_bautostart_false(self):
        q = A + 'Ability_Q/'
        glow = lambda **extra: {'Template1P': ref('ParticleSystem', A + 'VFX/PS_Glow'), 'Attach1P': {'Bone': 'Arm', 'RelativeTransform': {}}, **extra}
        # Base container sets bAutoActivate/bAutoStart False on dormant directional components; child overrides only Template1P/Attach1P.
        self.game[q + 'FXC_Alpha_Q_RedirectBase'] = blueprint('FXC_Alpha_Q_RedirectBase', objects=[
            ('EffectParticles45_GEN_VARIABLE', 'EffectParticlesComponent', {'bAutoActivate': False}),
            ('EffectParticles90_GEN_VARIABLE', 'EffectParticlesComponent', {'bAutoStart': False}),
        ])
        self.game[q + 'FXC_Alpha_Q_RedirectCast'] = blueprint('FXC_Alpha_Q_RedirectCast', q + 'FXC_Alpha_Q_RedirectBase', objects=[
            ('EffectParticles45_GEN_VARIABLE', 'EffectParticlesComponent', glow(), {'Template': ref('EffectParticlesComponent', q + 'FXC_Alpha_Q_RedirectBase.2', 'EffectParticles45_GEN_VARIABLE')}),
            ('EffectParticles90_GEN_VARIABLE', 'EffectParticlesComponent', glow()),
            ('Particles_Fizzle1P_GEN_VARIABLE', 'EffectParticlesComponent', glow(bAutoActivate=False)),
            ('Particles_FizzleStart_GEN_VARIABLE', 'EffectParticlesComponent', glow(bAutoStart=False)),
            ('Particles_Active_GEN_VARIABLE', 'EffectParticlesComponent', glow()),
        ])
        self.run_kit()
        particles = [p['component'] for p in self.bundle('ability-pov/ability-pov.json')['abilities'][0]['particles'] if p['fxc'].endswith('_RedirectCast')]
        self.assertEqual(particles, ['Particles_Active_GEN_VARIABLE'])


if __name__ == '__main__': unittest.main()
