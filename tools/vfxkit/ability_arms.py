"""The first-person side of an agent's abilities for an effect bundle (ability-pov/, schema mvm-ability-pov-2): which hand and
equipment animations a class names, the equipment mesh with its attachments, and the particles that ride on hands or equipment.

  find(source, classes)                    the abilities, and the animations a second export has to read for them
  stage(source, clips, abilities, files)   ability-pov.json and ability-pov.bin

An ability's effect containers are the ones its class or its parents name, and those in its own folders; no replay is read. Which one
plays when comes from the replay at run time, so recorded_effects is always empty here. Rules that the game's data does not state
(default hand socket, Sova's bow hold pose, attach target by bone name) carry a note in the result."""
import json, math, re, struct, sys
from array import array
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parent))
from effect_source import game_path, leaf, package_file, package_of, reference  # noqa: E402

PREFIX, HUNTER = 'ab1p:', '/Game/Characters/Hunter/S0/'  # supplementary clip names never collide with the main hand library
ARMS = '/Game/Characters/_Core/1P/Models/FP_Core_Skeleton'
CORE_POSE = '/Game/Characters/_Core/1P/Anims/FP_Core_Ability_IdlePose'
DEFAULT_ATTACH = 'WeaponPoint'  # best guess: the class default is not in the files, and this is the hand socket no class ever names
ARMS_SLOTS = {'arms_reference': 'IdleBaseAnimSlot1P', 'arms_idle': 'IdleAdditiveAnimSlot1P', 'arms_run': 'RunAnimSlot1P', 'arms_walk': 'WalkAnimSlot1P', 'arms_crouch_walk': 'CrouchWalkAnimSlot1P'}
AIM_SLOTS = {'arms_aim': 'IdleBaseAnimSlot1P', 'arms_aim_run': 'RunAnimSlot1P', 'arms_aim_walk': 'WalkAnimSlot1P', 'arms_aim_crouch_walk': 'CrouchWalkAnimSlot1P'}  # the second set of slots, of a gun that zooms
GUN_SLOTS = {'gun_idle': 'IdleAnimSlotGun1P', 'gun_run': 'RunAnimSlotGun1P'}
HIP_FOV, SCOPED = 103., '/Game/Equippables/Guns/_Core/Gun_Sniper'  # the game's lens from the hip, which a zoom divides; guns that show the picture of a scope towards the end of the aim
SIGHT_SOCKET, SIGHT_POINT = 'Reflex', 'ScopeTarget'  # where a sight sits on a gun, and the bone of a sight that the eye looks through
# Sova's bow is posed by an animation graph, which is code: its hold clip and slot filters are named here (best guess).
BOW = {'hold': HUNTER + 'Ability_Q/1P/Anims/AB_Hunter_S0_Q_Bow_DrawHoldV2', 'graph': HUNTER + '1P/Models/AB_Hunter_S0_Bow_AnimGraph', 'filters': {'OverrideWingSlot': 'AnimGraphNode_LayeredBoneBlend', 'FlapSlot': 'AnimGraphNode_LayeredBoneBlend_1'}}
SPECIAL = {'Ability_Hunter_Q_RevealBolt_Signature': {**BOW, 'hide': {'ArrowMeshComponent': HUNTER + 'Ability_Q/FXC_Hunter_Q_SonarBoltFire'}},
           'Ability_Hunter_4_BoltExplosive': {**BOW, 'hide': {'ArrowMeshComponent': HUNTER + 'Ability_4/FXC_Hunter_4_MolotovBoltFire'}}}
BLEND = .25  # the engine's montage blend time; the reader omits values that equal it
CAMERA = ('None', 'Camera', 'CameraSocket', 'VFX_Camera', 'VFX_CameraSocket')
MAX_BINARY = 192 << 20
CLEAR = re.compile(r'(^|_)Clear(_|$)')  # the game's own see-through material, put on meshes that only carry others


def owner(path):
    m = re.search(r'/Characters/([^/]+)/', path or ''); return m.group(1) if m else None


def with_defaults(source, data, depth=0):
    """A component's properties over those of its template chain (component, class defaults, parent class defaults)."""
    props = dict(data.get('Properties') or {}); template = data.get('Template') or {}
    if depth < 10 and template.get('ObjectPath') and source.has(template['ObjectPath']):
        found = source.resolve(template['ObjectPath'], template)
        if found and found is not data:
            for k, v in with_defaults(source, found, depth + 1).items(): props.setdefault(k, v)
    return props


def component_props(source, effect, name, data):
    """A component's properties over its Template chain and any same-named component in parent effect classes."""
    props = with_defaults(source, data)
    for parent in (source.chain(effect) or ())[1:]:
        base = source.named(parent, name)
        if base and base is not data:
            for k, v in with_defaults(source, base).items(): props.setdefault(k, v)
    return props


def auto_active(props):
    """False when a particle component explicitly disables auto-activation (activated only by blueprint script)."""
    return props.get('bAutoActivate') is not False and props.get('bAutoStart') is not False


def containers(source, chain, listed):
    """The effect containers of an ability: named by its classes, or lying in their folders."""
    agent = owner(chain[0]); own = [c for c in chain if owner(c) == agent]; folders = {c.rsplit('/', 1)[0] + '/' for c in own}; found = set()

    def walk(value):
        if isinstance(value, list):
            for x in value: walk(x)
        elif isinstance(value, dict):
            path = reference(value)
            if path and leaf(path).startswith('FXC_') and owner(path) == agent: found.add(source.name(path))
            for x in value.values():
                if isinstance(x, (dict, list)): walk(x)
    for c in own:
        for item in source.objects(c): walk(item.get('Data'))
    found |= {c for c in listed if leaf(c).startswith('FXC_') and any(c.startswith(f) for f in folders)}
    return sorted(c for c in found if source.has(c))


def components(source, effect):
    """The component templates of an effect container and of the containers it is made from; the nearest one counts."""
    seen = set()
    for c in source.chain(effect) or [effect]:
        for item in source.objects(c):
            if item['Name'] not in seen: seen.add(item['Name']); yield item


COMPASS = {'N': 0, 'NE': 45, 'E': 90, 'SE': 135, 'S': 180, 'SW': -135, 'W': -90, 'NW': -45}


def heading(name):  # 'TP_X_Dash_NorthWest_Montage' -> -45, 'FP_X_DashN_Montage' -> 0
    m = re.search(r'(?:_|Dash)(N(?:orth)?|S(?:outh)?)?(E(?:ast)?|W(?:est)?)?(?:_Montage)?$', name); return COMPASS.get(''.join(p[0] for p in m.groups() if p)) if m else None


def by_direction(source, effect, side):
    """[(property, play rate, montage, [degrees])]: what an effect container plays by the direction its owner moves in. The keys are
    unnamed numbers; what they stand for is read from the names of the map that spells most directions out."""
    maps = {}; rates = {}
    for c in source.chain(effect):
        for key, value in source.defaults(c).items():
            rows = [(str(r.get('Key')), reference(r.get('Value'), 'AnimMontage', 'AnimSequence')) for r in value if isinstance(r, dict)] if isinstance(value, list) else []
            if rows and all(k.startswith('Enum_MovementDirection::') for k, _ in rows) and any(p for _, p in rows): maps.setdefault(key, {k: p for k, p in rows if p})
            elif isinstance(value, (int, float)) and re.fullmatch(r'AnimPlayRate[13]P', key): rates.setdefault(key[-2:], float(value))
    named = max(({k: heading(leaf(p)) for k, p in m.items()} for m in maps.values()), key=lambda m: len({v for v in m.values() if v is not None}), default={}); found = {}
    for key, rows in maps.items():
        for k, p in rows.items():
            if key.endswith(side) and named.get(k) is not None: found.setdefault((key, p), []).append(named[k])
    return [(key, rates.get(side, 1.0), p, sorted(degrees, key=lambda d: (abs(d), d))) for (key, p), degrees in found.items()]


def slot_name(key):  # a slot is written as an object reference or as that object's path
    if isinstance(key, dict): key = key.get('ObjectName') or key.get('AssetPathName') or key.get('ObjectPath') or ''
    return re.split(r"[.:']", str(key).rstrip("'"))[-1]


def slot_map(source, chain, key):
    slots = {}
    for c in chain:
        for row in source.defaults(c).get(key) or []:
            if isinstance(row, dict): slots.setdefault(slot_name(row.get('Key')), reference(row.get('Value')))
    return {k: v for k, v in slots.items() if v}


def equipment(source, chain, component):
    """(mesh, the component's own values, the static meshes hung on it) of the model an ability holds."""
    own = {}
    for c in reversed(chain):
        for name in (component, component + '_GEN_VARIABLE'): own.update((source.named(c, name) or {}).get('Properties') or {})
    mesh = reference(own.get('SkeletalMesh')); attachments = []; seen = set()
    for c in reversed(chain) if mesh else ():
        for item in source.objects(c):
            node = (item.get('Data') or {}).get('Properties') or {}; variable = node.get('InternalVariableName')
            if not item['Name'].startswith('SCS_Node') or node.get('ParentComponentOrVariableName') != component or not variable or variable in seen: continue
            part = next((p for p in ((source.named(k, variable + '_GEN_VARIABLE') or {}) for k in chain) if p.get('Type') == 'StaticMeshComponent' and reference((p.get('Properties') or {}).get('StaticMesh'))), None)
            if part:
                seen.add(variable); p = part['Properties']
                attachments.append({'variable': variable, 'socket': node.get('AttachToName'), 'mesh': reference(p['StaticMesh']), 'overrides': replaced(p), 'location': p.get('RelativeLocation'), 'rotation': p.get('RelativeRotation'), 'scale': p.get('RelativeScale3D')})
    return mesh, own, attachments


def zoom(source, chain):
    """{'zoom_levels': [{'world_fov', 'first_person_fov'}], 'scope_from'} of a gun an ability holds, nearest class first; {} for one that cannot
    aim. scope_from (0 to 1) is how far the zoom has come when the picture of a scope takes the gun's place."""
    layers = [(source.named(c, 'ZoomMultiplier_GEN_VARIABLE') or {}).get('Properties') or {} for c in chain]; number = lambda v: isinstance(v, (int, float)) and not isinstance(v, bool)
    steps = next((layer['ZoomLevelInfo'] for layer in layers if layer.get('ZoomLevelInfo')), None) or []
    if not steps or not all(isinstance(s, dict) and number(s.get('Multiplier')) and 1 <= s['Multiplier'] <= 50 for s in steps): return {}
    found = {'zoom_levels': [{'world_fov': HIP_FOV / s['Multiplier'], **({'first_person_fov': float(s['Fov1P'])} if number(s.get('Fov1P')) and s['Fov1P'] > 1 and not s.get('bUseDefaultFov1P') else {})} for s in steps]}
    share = next((s['CosmeticZoomInTriggerPercent'] for s in (layer.get('ZoomTransitionSettings') or {} for layer in layers) if number(s.get('CosmeticZoomInTriggerPercent'))), None) if any(c.lower() == SCOPED.lower() for c in chain) else None
    return {**found, 'scope_from': float(share)} if share is not None and 0 < share <= 1 else found


def sight(source, chain):
    """The mesh of the sight a gun carries, from the nearest class that has one."""
    return next((m for c in chain for o in source.objects(c) if o['Name'].endswith('_GEN_VARIABLE') and (m := reference(((o.get('Data') or {}).get('Properties') or {}).get('1pReflexMesh')))), None)


def sight_point(sight_facts, gun_facts):
    """Where the eye looks through the sight, from the bone of the gun it sits on; None without such a bone on either."""
    bones = (sight_facts or {}).get('Bones') or []; i = next((n for n, b in enumerate(bones) if b['Name'] == SIGHT_POINT), -1); seat = next((b['Name'] for b in (gun_facts or {}).get('Bones') or [] if b['Name'] == SIGHT_SOCKET), None); t = [0., 0., 0.]
    if i < 0 or not seat: return None
    while i >= 0: b = bones[i]; t = [o + r for o, r in zip(b['TranslationUECm'], turned(b['RotationUEQuat'], [k * v for k, v in zip(b['Scale3D'], t)]))]; i = b['ParentIndex']
    return {'bone': seat, 'translation_ue_cm': t, 'evidence': "The aiming bone of the gun's own sight"}


def replaced(component): return [reference(m) for m in component.get('OverrideMaterials') or []]  # by material slot; None keeps the mesh's own


def find(source, classes):
    found = []
    for path in classes:
        name = leaf(path)
        if not re.match(r'(Ability|Equippable|Gun)_', name): continue
        chain = source.chain(path); arms = slot_map(source, chain, 'CharacterAnims1P'); gun = slot_map(source, chain, 'GunAnims1P'); mesh, own, attachments = equipment(source, chain, 'WeaponMesh1P')
        montages = []; particles = []; effects = containers(source, chain, classes)
        for effect in effects:
            for name_, rate, clip, degrees in by_direction(source, effect, '1P'):
                montages.append({'fxc': effect, 'component': name_, 'component_type': 'class defaults', 'target': 'arms', 'montage': clip, 'stop_with_effect': False, 'play_rate': rate, 'motion_direction_degrees': degrees[0], 'motion_directions_degrees': degrees})
            for item in components(source, effect):
                kind = item['Type'] or ''; data = item.get('Data') or {}; at = {'fxc': effect, 'component': item['Name'], 'component_type': kind}
                if kind.startswith('Comp_FXC_PlayAnimation') and 'Attachment' not in kind:
                    p = with_defaults(source, data); clip = reference(p.get('1P_Animation'))
                    if clip: montages.append({**at, 'target': 'gun' if 'Equippable' in kind else 'arms', 'montage': clip, 'stop_with_effect': bool(p.get('StopAnimWhenEffectIsDestroyed', False)), 'play_rate': p.get('1P_PlayRate', 1.0)})
                elif kind in ('Comp_FXC_SpawnParticle_ShooterCharacter_C', 'Comp_FXC_SpawnParticle_Equippable_C'):
                    p = component_props(source, effect, item['Name'], data); system = reference(p.get('EmitterTemplate1P'))
                    if system and auto_active(p): particles.append({**at, 'particle': system, 'kind': 'spawn', 'target': 'gun' if 'Equippable' in kind else 'arms', 'attach': p.get('AttachPoint1P'), 'camera': bool(p.get('Attach1PEffectToCamera', False)), 'offset': p.get('EmitterOffset1P'),
                                                 'rotation': p.get('EmitterRotation1P'), 'scale': p.get('EmitterScale1P'), 'stop_behavior': p.get('StopEffectBehavior')})
                elif kind.startswith('Comp_FXC_HUD_Particle'):
                    # Screen particles ride the camera; only a socket the component names itself puts one on the hands.
                    p = component_props(source, effect, item['Name'], data); system = reference(p.get('HUD_Particle_Template')); socket = (data.get('Properties') or {}).get('AttachSocket')
                    if system and socket and socket not in CAMERA and auto_active(p): particles.append({**at, 'particle': system, 'kind': 'spawn', 'target': 'arms', 'attach': socket, 'camera': False, 'offset': p.get('ParticleOffset'), 'rotation': p.get('ParticleRotation'), 'scale': p.get('ParticleScale'), 'stop_behavior': None})
                elif kind == 'EffectParticlesComponent':
                    p = component_props(source, effect, item['Name'], data); system = reference(p.get('Template1P')); a = p.get('Attach1P') or {}
                    if system and p.get('bShowIn1P') is not False and auto_active(p): particles.append({**at, 'particle': system, 'kind': 'effect', 'attach': a.get('Bone'), 'runtime': ((a.get('Component') or {}).get('Mode') or '').endswith('Property'), 'transform': a.get('RelativeTransform') or {}})
        special = SPECIAL.get(name, {}); wanted = {v for role, k in ARMS_SLOTS.items() if (v := arms.get(k))} | {v for k in GUN_SLOTS.values() if (v := gun.get(k))} | {m['montage'] for m in montages}
        if not wanted: continue
        lens = zoom(source, chain); aim = slot_map(source, chain, 'CharacterAnimsAltmode1P') if lens else {}; wanted |= {v for k in AIM_SLOTS.values() if (v := aim.get(k))}
        attach = next((v for c in chain if (v := source.defaults(c).get('EquippableAttachPoint1P'))), None)
        found.append({'class': name, 'package': source.name(path), 'agent': owner(path), 'chain': chain, 'arms': arms, 'gun': gun, 'attach': attach or DEFAULT_ATTACH, 'attach_inferred': attach is None, 'mesh': mesh, 'overrides': replaced(own), 'attachments': attachments, 'fxc': effects, 'zoom': lens, 'aim': aim, 'sight': sight(source, chain) if lens else None,
                      'montages': montages, 'particles': particles, 'clips': sorted(wanted | {CORE_POSE} | ({special['hold'], special['graph']} if special else set()))})
    return found


def clip_packages(abilities): return sorted({package_file(c) for a in abilities for c in a['clips']} | {package_file(ARMS)}) if abilities else []


def rotator(r):  # the engine's rotator to quaternion X, Y, Z, W
    pitch, yaw, roll = (math.radians((r or {}).get(k) or 0) / 2 for k in ('Pitch', 'Yaw', 'Roll')); sp, cp, sy, cy, sr, cr = math.sin(pitch), math.cos(pitch), math.sin(yaw), math.cos(yaw), math.sin(roll), math.cos(roll)
    return [cr * sp * sy - sr * cp * cy, -cr * sp * cy - sr * cp * sy, cr * cp * sy - sr * sp * cy, cr * cp * cy + sr * sp * sy]


def vector(v, default): return [float(v.get(k, d)) for k, d in zip('XYZ', default)] if isinstance(v, dict) else list(default)


class Clips:
    """The poses of every used clip, one after another; a clip is stored once per target. named(path) is the name it gets, refused(path,
    target) why it may not be used."""
    def __init__(self, clips, named=lambda path: PREFIX + leaf(path), refused=lambda path, target: None): self.s = clips; self.named = named; self.refused = refused; self.data = bytearray(b'MVMPOV01' + struct.pack('<II', 1, 0)); self.rows = {}; self.missing = {}

    def skeleton(self, path):
        facts = self.s.facts(path)
        if not facts or not facts.get('Bones'): raise ValueError('the skeleton was not exported')
        return facts

    def add(self, path, target, library):
        """The stored clip's record, or None when it cannot be used; the reason is kept."""
        path = self.s.name(path); key = path, target
        if key in self.rows: return self.rows[key]
        if path in self.missing: return None
        try:
            if why := self.refused(path, target): raise ValueError(why)
            record = self.read(path, target, library)
        except (OSError, ValueError, KeyError, TypeError) as error: self.missing[path] = str(error)[:200] or 'unreadable'; return None
        self.rows[key] = record; return record

    def read(self, path, target, library):
        found = self.s.clip(path)
        if not found: raise ValueError(self.s.error(path) or 'not an animation sequence')
        facts, file = found; skeleton = self.skeleton(facts['SkeletonPath']); bones = skeleton['Bones']; names = [b['Name'] for b in bones]; count = facts['NumFrames']; keyed = facts['Keyed']; raw = file.read_bytes()
        if len(names) != facts['SkeletonBones'] or len(keyed) != len(names) or len(set(names)) != len(names) or len(raw) != count * len(names) * 40 or not facts['SequenceLength'] > 0: raise ValueError('the clip has an unexpected size')
        if len(self.data) + len(raw) > MAX_BINARY: raise ValueError('the animations of this agent are larger than the program accepts')
        values = array('f'); values.frombytes(raw)
        if sys.byteorder != 'little': values.byteswap()
        if not all(map(math.isfinite, values)): raise ValueError('the clip holds an invalid pose')
        reliable = [True] * len(names); width = 10 * len(names)
        for at in range(0, len(values), 10):
            q = values[at:at + 4]; s = values[at + 7:at + 10]
            if q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3] < .25 or max(map(abs, s)) < 1e-6: reliable[at % width // 10] = False
        reference = None; additive = bool(facts.get('IsAdditive')); own = additive and package_of(facts.get('RefPoseSeq')) == path
        if additive:
            bits = ''.join('1' if r else '0' for r in reliable)
            reference = {'name': self.named(path), 'keyed': keyed, 'reliable': bits, 'bones': names} if own else self.add(facts['RefPoseSeq'], target, library) if facts.get('RefPoseSeq') else None
            if reference is None or reference['bones'] != names: raise ValueError('the base pose of this additive clip was not exported')
            # A bone the base pose does not key and whose bind pose is not neutral cannot be told apart from a lost track.
            modes = skeleton.get('BoneTranslationRetargeting') or ['Animation'] * len(bones); rotation = []; place = []
            for i, b in enumerate(bones):
                q = b['RotationUEQuat']; n = math.sqrt(sum(v * v for v in q)); turned = n < .5 or math.degrees(2 * math.acos(min(1., abs(q[3]) / n))) > 1e-3; moved = modes[i] == 'Animation' and math.dist(b['TranslationUECm'], (0, 0, 0)) > 1e-3
                rotation.append(reference['keyed'][i] == '0' and turned); place.append(reference['keyed'][i] == '0' and moved)
            for i in range(len(names)):
                bad = rotation[i] or place[i] or reference['reliable'][i] == '0'
                if facts.get('AdditiveAnimType') == 'AAT_RotationOffsetMeshSpace':
                    parent = bones[i]['ParentIndex']
                    while parent >= 0: bad = bad or rotation[parent]; parent = bones[parent]['ParentIndex']
                reliable[i] = reliable[i] and not bad
        offset = len(self.data); self.data += raw
        return {'name': self.named(path), 'target': target, 'weapon': library, 'state': 'sequence', 'byte_offset': offset, 'frames': count, 'length': float(facts['SequenceLength']), 'rate': (count - 1) / facts['SequenceLength'] if count > 1 else 0., 'rate_scale': float(facts.get('RateScale') or 1.),
                'bones': names, 'keyed': keyed, 'reliable': ''.join('1' if r else '0' for r in reliable), 'additive': additive, 'reference': reference['name'] if reference else None, 'reference_frame': int(facts.get('RefFrameIndex') or 0), 'additive_type': facts.get('AdditiveAnimType'),
                'source_path': package_file(path), 'skeleton': facts['SkeletonPath']}


def montages(clips, path, target, library):
    """A montage as sections and segments, one record for each slot it plays in; none when it or its clips were not exported."""
    facts = clips.s.facts(path); data = clips.s.main(path)
    if not facts or 'Slots' not in facts or data is None:
        single = clips.add(path, target, library)  # some containers name a sequence directly
        return [] if single is None else [{'montage': leaf(path), 'length': single['length'], 'rate_scale': 1., 'blend_in': BLEND, 'blend_out': BLEND, 'auto_blend_out': True, 'slots': ['DefaultSlot'], 'sections': [{'name': 'Default', 'next': 'None', 'time': 0.}],
                                           'segments': [{'clip': single['name'], 'start_pos': 0., 'anim_start': 0., 'anim_end': single['length'], 'rate': 1., 'loops': 1}]}]
    props = data.get('Properties') or {}; slots = []

    def blend(key): v = props.get(key); return max(float(v['BlendTime']), 0.0) if isinstance(v, dict) and 'BlendTime' in v else BLEND  # some state a time below zero, which the engine plays as none
    for slot in facts['Slots']:
        segments = []
        for s in slot['Segments']:
            if s.get('Animation') and not (s['AnimPlayRate'] > 0 and 0 <= s['AnimStartTime'] <= s['AnimEndTime']): clips.missing[clips.s.name(path)] = 'played backwards, which the program does not show'; continue
            clip = clips.add(package_of(s['Animation']), target, library) if s.get('Animation') else None
            if clip: segments.append({'clip': clip['name'], 'start_pos': s['StartPos'], 'anim_start': s['AnimStartTime'], 'anim_end': s['AnimEndTime'], 'rate': s['AnimPlayRate'], 'loops': s['LoopingCount']})
        if segments: slots.append((slot['Slot'], segments))
    sections = [{'name': c['Name'], 'next': c['Next'], 'time': c['TimeSeconds']} for c in facts['CompositeSections']]
    if not sections or not facts['LengthSeconds'] > 0: return []
    return [{'montage': facts['Name'], 'length': facts['LengthSeconds'], 'rate_scale': facts['RateScale'], 'blend_in': blend('BlendIn'), 'blend_out': blend('BlendOut'), 'auto_blend_out': props.get('bEnableAutoBlendOut', True), 'slots': [slot], 'segments': segments, 'sections': sections} for slot, segments in slots]


def montage(clips, path, target, library):
    """The same as one record, for hands and equipment, which play one slot: the one with most segments, with every slot's name."""
    rows = montages(clips, path, target, library); return {**max(rows, key=lambda r: len(r['segments'])), 'slots': [r['slots'][0] for r in rows]} if rows else None


def materials(source, files, mesh, overrides=(), sub='ability-pov'):
    """How the program paints a held mesh: by the native parameters and pictures of its material slots, or of what a class puts there."""
    path = source.file(mesh, '.glb'); raw = path.read_bytes(); document = json.loads(raw[20:20 + struct.unpack_from('<I', raw, 12)[0]]); slots = [(package_of(s['Material']), overrides[i] if i < len(overrides) else None) for i, s in enumerate((source.facts(mesh) or {}).get('MaterialSlots') or []) if s.get('Material')]; rows = []

    def picture(name):
        file = source.file(name, '.png') if isinstance(name, str) else None
        if not file: return None
        stored = files.add(file, sub); return {'file': stored.split('/', 1)[1], 'sha256': files.rows[stored]}
    for material in document.get('materials') or []:
        name = material.get('name') or ''; found, instead = next((s for s in slots if leaf(s[0]).lower() == name.lower()), (None, None)); found = instead or found
        if instead and CLEAR.search(leaf(instead)): rows.append({'name': name, 'source_material': instead, 'missing': 'the class makes this part see-through'}); continue
        about = source.description(found) if found else {}
        if not about: rows.append({'name': name, 'missing': 'material description not exported'}); continue
        params = about.get('Parameters') or {}; pictures = about.get('Textures') or {}; over = (params.get('Properties') or {}).get('BasePropertyOverrides') or {}; switches = params.get('Switches') or {}; two = bool(over.get('TwoSided', False)); base = {'name': name, 'source_material': found, 'double_sided': two}
        if str(over.get('ShadingModel', '')).endswith('MSM_Unlit') and switches.get('Emissive_aToggle') and picture(pictures.get('Emissive_Base')):
            blend = over.get('BlendMode', 'EBlendMode::BLEND_Opaque' if over.get('bOverride_BlendMode') else 'EBlendMode::BLEND_Translucent'); colour = (params.get('Colors') or {}).get('Emissive_ColorMult') or {'R': 1, 'G': 1, 'B': 1}; n = params.get('Scalars') or {}
            rows.append({**base, 'vfx_emissive': {'texture': picture(pictures['Emissive_Base']), 'emission_linear': [colour['R'], colour['G'], colour['B']], 'power': n.get('Emissive_Base_Power', 1.), 'blend': blend.rsplit('_', 1)[-1].lower(), 'rotate_turns': n.get('Emissive_Rotate', 0.),
                         'offset': [n.get('Emissive_OffsetU', 0.), n.get('Emissive_OffsetV', 0.)], 'scale': [n.get('Emissive_ScaleU', 1.), n.get('Emissive_ScaleV', 1.)], 'scroll_per_second': [n.get('Emissive_ScrollU', 0.), n.get('Emissive_ScrollV', 0.)], 'alpha_enabled': bool(switches.get('Alpha_aToggle', False)),
                         'vertex_color_switch': bool(switches.get('StaticMeshColor_aToggle', False)), 'evidence': 'Material parameters; the order of the picture transform is a best guess'}}); continue
        roles = {k: p for k, p in ((k, picture(v)) for k, v in pictures.items()) if p}
        for want, keys in (('Albedo', ('Albedo', 'PM_Diffuse', 'Diffuse_Base', 'BC_Texture')), ('MRS', ('MRS', 'PM_SpecularMasks')), ('Normal', ('Normal', 'PM_Normals', 'Normal_Base'))):
            if want not in roles and (k := next((k for k in keys if k in roles), None)): roles[want] = roles[k]
        rows.append({**base, 'native_parameters': params, 'textures': roles})
    return rows


def own_model(code, side, paths):
    """The package of an agent's own hands (1P) or body (3P): some abilities sit on a point only that model has."""
    prefix = 'FP' if side == '1P' else 'TP'; folder = f'/Game/Characters/{code}/S0/{side}/Models/'.lower(); fits = [p for p in map(game_path, paths) if p.lower().startswith(folder) and re.fullmatch(rf'{prefix}_{code}(_New)?_S0_Skelmesh\d?', leaf(p), re.I)]
    return next((p for p in fits if leaf(p).lower() == f'{prefix}_{code}_S0_Skelmesh'.lower()), fits[0] if len(fits) == 1 else None)


def turned(q, v):
    x, y, z, w = q; a = [2 * (y * v[2] - z * v[1]), 2 * (z * v[0] - x * v[2]), 2 * (x * v[1] - y * v[0])]
    return [v[0] + w * a[0] + y * a[2] - z * a[1], v[1] + w * a[1] + z * a[0] - x * a[2], v[2] + w * a[2] + x * a[1] - y * a[0]]


def joined(p, q):
    (a, b, c, d), (x, y, z, w) = p, q; return [d * x + a * w + b * z - c * y, d * y - a * z + b * w + c * x, d * z + a * y - b * x + c * w, d * w - a * x - b * y - c * z]


def own_point(own, shared, name, note):
    """A point of the agent's own model, told from the nearest bone the shared skeleton has too, as the parts between them do not move."""
    at = attach_point(own or {}, name, note)
    if not at: return None
    bones = own['Bones']; index = {b['Name']: i for i, b in enumerate(bones)}; known = {b['Name'] for b in shared.get('Bones') or []}; i = index.get(at['bone'], -1); q, t, s = at['rotation_ue_quat'], at['translation_ue_cm'], at['scale']
    while i >= 0 and bones[i]['Name'] not in known:
        b = bones[i]; t = [o + r for o, r in zip(b['TranslationUECm'], turned(b['RotationUEQuat'], [k * v for k, v in zip(b['Scale3D'], t)]))]; q = joined(b['RotationUEQuat'], q); s = [k * v for k, v in zip(b['Scale3D'], s)]; i = b['ParentIndex']
    return {**at, 'bone': bones[i]['Name'], 'rotation_ue_quat': q, 'translation_ue_cm': t, 'scale': s, 'evidence': at['evidence'] + ", on the agent's own model"} if i >= 0 else None


def on_model(exported, shared, code, side, name, note):
    """A point on the shared skeleton, or on the agent's own model when only that has it (and the second export holds it)."""
    at = attach_point(shared, name, note); own = None if at or not name else own_model(code, side, exported.rows); return at or (own_point(exported.facts(own), shared, name, note) if own else None)


def needs_own(source, abilities):
    """Whether an ability names a point on the hands that the shared skeleton does not have."""
    facts = source.facts(ARMS) or {}; names = {a['attach'] for a in abilities if a['mesh']} | {p.get('attach') for a in abilities for p in a['particles'] if not p.get('camera') and p.get('target') != 'gun' and not p.get('runtime')}
    return any(n and n != 'None' and not attach_point(facts, n, '') for n in names)


def attach_point(facts, name, note):
    """A socket or bone name on a skeleton as {bone, transform}; None when neither exists."""
    if not name or name == 'None': return None
    s = next((s for s in facts.get('Sockets') or [] if (s.get('Name') or '').lower() == name.lower()), None)
    if s: return {'name': name, 'bone': s['Bone'], 'rotation_ue_quat': rotator(s['RelativeRotationUEDeg']), 'translation_ue_cm': s['RelativeLocationUECm'], 'scale': s['RelativeScale'], 'evidence': note + ' (socket)'}
    b = next((b['Name'] for b in facts.get('Bones') or [] if b['Name'].lower() == name.lower()), None)
    return {'name': name, 'bone': b, 'rotation_ue_quat': [0, 0, 0, 1], 'translation_ue_cm': [0, 0, 0], 'scale': [1, 1, 1], 'evidence': note + ' (bone)'} if b else None


def origin(facts, note):
    """The place of a held model itself, told from its first bone."""
    bone = facts['Bones'][0]; x, y, z, w = bone['RotationUEQuat']; back = [-x, -y, -z, w]
    return {'name': bone['Name'], 'bone': bone['Name'], 'rotation_ue_quat': back, 'translation_ue_cm': turned(back, [-v for v in bone['TranslationUECm']]), 'scale': [1, 1, 1], 'evidence': note}


def stage(source, exported, abilities, files):
    """Writes ability-pov/ through files. Returns (classes staged, what was left out and why)."""
    clips = Clips(exported); arms_facts = clips.skeleton(ARMS); rows = []; rigs = []; systems = set(); left = []

    def itemless(record, why): record['mesh_missing'] = True; record['notes'].append(why); left.append({'class': record['library'], 'reason': why})  # the app draws no hands that hold nothing
    for a in abilities:
        name = a['class']; notes = []; slots = {}; special = SPECIAL.get(name, {})

        def slot(role, path, target='arms'):
            clip = clips.add(path, target, name) if path else None
            if clip: slots[role] = clip['name']
            return clip
        base = slot('arms_reference', a['arms'].get(ARMS_SLOTS['arms_reference']))
        for role, key in list(ARMS_SLOTS.items())[1:]: slot(role, a['arms'].get(key))
        for role, key in AIM_SLOTS.items(): slot(role, a['aim'].get(key))
        if base and base['additive']:
            slots.setdefault('arms_idle', base['name']); slots['arms_reference'] = base['reference']; notes.append('The base slot holds an additive clip: its base pose is used and the clip plays as the idle motion (best guess)')
        montages = []
        for m in a['montages']:
            row = montage(clips, m['montage'], m['target'], name) if m['target'] != 'gun' or a['mesh'] else None
            if row: montages.append({**row, **{k: m[k] for k in ('fxc', 'component', 'component_type', 'target', 'stop_with_effect', 'play_rate', 'motion_direction_degrees', 'motion_directions_degrees') if k in m}})
        if 'arms_reference' not in slots:
            slot('arms_reference', CORE_POSE); notes.append('No base pose of its own: the shared ability pose is used (best guess)')
        missing = sorted({p for p in a['clips'] if exported.name(p) in clips.missing or not exported.has(p)})
        if 'arms_reference' not in slots or not montages and 'arms_idle' not in slots: left.append({'class': name, 'reason': 'no readable first-person pose or movement'}); continue
        record = {'equipment_class': name, 'agent': a['agent'], 'library': name, 'slots': slots, 'montages': montages, 'cdo_chain': a['chain'], 'fxc': a['fxc'], 'attach_point': a['attach'], 'attach_inferred': a['attach_inferred'], 'missing_animations': missing, **a['zoom'],
                  'evidence': 'Class animation slots and the montages of its effect containers; the replay supplies when they play', 'notes': notes}
        rig_facts = {}
        if a['mesh'] and source.file(a['mesh'], '.glb') and source.facts(a['mesh']):
            rig_facts = source.facts(a['mesh'])
            for role, key in GUN_SLOTS.items(): slot(role, a['gun'].get(key), 'gun')
            if special: slot('gun_hold', special['hold'], 'gun')
            graph = exported.defaults(special['graph']) if special else {}
            if graph:
                filters = {s: [f['BoneName'] for layer in (graph.get(node) or {}).get('LayerSetup') or [] for f in layer.get('BranchFilters') or []] for s, node in special['filters'].items()}
                for m in montages: m['bone_filter'] = sorted({b for s in m['slots'] for b in filters[s]}) if m['target'] == 'gun' and all(s in filters for s in m['slots']) else []
            at = on_model(exported, arms_facts, a['agent'], '1P', a['attach'], 'Class attach point' + (' (best guess)' if a['attach_inferred'] else ''))
            if at:
                stored = files.add(source.file(a['mesh'], '.glb'), 'ability-pov'); rig = {'code': name, 'rig': {'file': stored.split('/', 1)[1], 'sha256': files.rows[stored]}, 'materials': materials(source, files, a['mesh'], a['overrides']), 'source_package': package_file(a['mesh'])[:-7], 'skeleton': rig_facts.get('SkeletonPath'),
                       'attach_socket': {'socket': a['attach'], **{k: at[k] for k in ('bone', 'rotation_ue_quat', 'translation_ue_cm', 'scale', 'evidence')}}, 'attachments': []}
                for part in a['attachments']:
                    on = attach_point(rig_facts, part['socket'], 'Attach socket on the equipment mesh'); mesh = source.file(part['mesh'], '.glb')
                    if not on or not mesh: notes.append(f"attachment left out: {part['variable']} ({'socket' if mesh else 'mesh'} not found)"); continue
                    stored = files.add(mesh, 'ability-pov')
                    entry = {'socket': on['name'], 'socket_bone': on['bone'], 'component': part['variable'], 'parent_component': 'WeaponMesh1P', 'rig': {'file': stored.split('/', 1)[1], 'sha256': files.rows[stored]}, 'materials': materials(source, files, part['mesh'], part['overrides']), 'source_package': package_file(part['mesh'])[:-7],
                             **{k: on[k] for k in ('rotation_ue_quat', 'translation_ue_cm', 'scale')}, 'component_relative': {'rotation_ue_quat': rotator(part['rotation']), 'translation_ue_cm': vector(part['location'], (0, 0, 0)), 'scale': vector(part['scale'], (1, 1, 1))}}
                    if part['variable'] in special.get('hide', {}): entry['hide_from_fxc'] = special['hide'][part['variable']]; entry['hide_note'] = 'Best guess: hidden from the recorded shot until the ability is put away'
                    rig['attachments'].append(entry)
                if a['sight'] and (eye := sight_point(source.facts(a['sight']), rig_facts)): rig['sight'] = eye
                rigs.append(rig); record['rig'] = name
            else: itemless(record, 'The equipment mesh has no known place on the hands: ' + a['attach'])
        elif a['mesh']: itemless(record, 'Equipment mesh not exported: ' + leaf(a['mesh']))
        parts = []
        for p in a['particles']:
            system = source.name(p['particle'])
            if p.get('runtime'): left.append({'class': name, 'particle': system, 'reason': 'its place is chosen by script at run time'}); continue
            on = None; target = 'camera' if p.get('camera') else p.get('target')
            if target != 'camera' and (target == 'gun' or p['kind'] == 'effect') and record.get('rig'):
                if p['attach'] == 'None' or target == 'gun' and not p['attach']: on = origin(rig_facts, 'The effect names no attach point: the origin of the equipment mesh')
                else: on = attach_point(rig_facts, p['attach'], 'Attach point on the equipment mesh') or (origin(rig_facts, 'The equipment mesh has no such point, so the effect sits at its origin (best guess)') if target == 'gun' else None)
                target = 'gun' if on else target
            if target == 'gun' and not on and not a['mesh'] and p['attach'] and p['attach'] != 'Root': on = on_model(exported, arms_facts, a['agent'], '1P', p['attach'], 'Attach point on the hands, as the ability holds nothing (best guess)'); target = 'arms' if on else target
            elif target not in ('camera', 'gun'): target = 'arms'; on = on_model(exported, arms_facts, a['agent'], '1P', p['attach'] or ('Root' if p['kind'] == 'spawn' else None), 'Attach point on the hands')
            if target != 'camera' and on is None: left.append({'class': name, 'particle': system, 'reason': f"attach point {p['attach']!r} was not found" if p['attach'] else 'the class does not say where it sits'}); continue
            if p['kind'] == 'spawn': relative = {'rotation_ue_quat': rotator(p['rotation']), 'translation_ue_cm': vector(p['offset'], (0, 0, 0)), 'scale': vector(p['scale'], (1, 1, 1))}
            else: t = p['transform']; q = t.get('Rotation') or {}; relative = {'rotation_ue_quat': [q.get('X', 0), q.get('Y', 0), q.get('Z', 0), q.get('W', 1)], 'translation_ue_cm': vector(t.get('Translation'), (0, 0, 0)), 'scale': vector(t.get('Scale3D'), (1, 1, 1))}
            parts.append({'fxc': p['fxc'], 'component': p['component'], 'component_type': p['component_type'], 'particle': system, 'target': target, 'socket': on, 'relative': relative, 'stop_behavior': p.get('stop_behavior')}); systems.add(system)
        record['particles'] = parts; rows.append(record)
    if not rows: return [], left
    binary = files.write('ability-pov/ability-pov.bin', bytes(clips.data))
    document = {'schema': 'mvm-ability-pov-2', 'animation_binary': {'file': 'ability-pov.bin', 'sha256': files.rows[binary]}, 'units': 'Animation: centimetres, left-handed Z-up, quaternion X,Y,Z,W, bone-local. Meshes: glTF metres, Y up. Sockets: the engine\'s units.',
                'clips': list(clips.rows.values()), 'rigs': rigs, 'abilities': rows, 'recorded_effects': [], 'particles': sorted(systems), 'unstaged': left}
    files.write('ability-pov/ability-pov.json', json.dumps(document, separators=(',', ':'), ensure_ascii=False).encode('utf-8'))
    return [r['equipment_class'] for r in rows], left + [{'class': leaf(p), 'reason': 'clip: ' + why} for p, why in sorted(clips.missing.items())]

