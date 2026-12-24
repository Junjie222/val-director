"""Skin kit: works out what a recorded weapon, knife or buddy skin is made of. Standard library only; reads no game files itself.

A skin is recorded as three packages: the skin, its upgrade level and its variant (chroma). What they mean is written in the game's own
classes, read here from metadata exports (CharacterAssetExport, kind "metadata"):

  level     -> SkinAttachment, the class with the skin's meshes, materials, effects and animation tables; a level without one uses the
               level below it. A skin without any is the default gun and needs no files.
  chroma    -> EquippableSkinChroma, the class whose materials and effects replace the skin's.
  gun class -> where magazines sit, which effect each state plays, and the animations a skin does not replace.
  effects   -> the montage each plays on the arms, on the weapon and on a skin's own rig.

Nothing is looked up by a list of skins, so a skin that comes with a later game version is read the same way. Packages the resolver
needs and does not have are collected in `Packages.missing`; prepare_cosmetics.py exports them and asks again until nothing is new. A
package the game does not give is a part left out, named with its reason, never a reason to give up the skin.

  skinkit.py list <cosmetic-data.json>...     the skins and buddies of one or more replays, as prepare_cosmetics.py takes them"""
import hashlib, json, re, sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
if str(HERE.parent / 'povkit') not in sys.path: sys.path.insert(0, str(HERE.parent / 'povkit'))
import stage_pov as kit, stage_sight

PLAN_SCHEMA = 'mvm-skin-plan-1'
MELEE_CLASS = 'Equippables/Melee/Ability_Melee_Base'
GUN_FOLDER = re.compile(r'Equippables/Guns/[^/]+/([^/]+)/')
SKELETONS = {kit.ARMS_SKELETON.lower(): 'arms', kit.GUN_SKELETON.lower(): 'gun_core'}
# The app's name of each animation slot of the arms, and of the same slot on the weapon.
SLOTS = {'IdleBaseAnimSlot1P': 'idle', 'IdleAdditiveAnimSlot1P': 'idle_loop', 'WalkAnimSlot1P': 'walk', 'RunAnimSlot1P': 'run', 'CrouchWalkAnimSlot1P': 'crouch_walk',
         'CrouchIdleAnimSlot1P': 'crouch_idle', 'CrouchAnimSlot1P': 'crouch_in', 'StandUpAnimSlot1P': 'crouch_out'}
GUN_SLOTS = {'IdleAnimSlotGun1P': 'idle', 'WalkAnimSlotGun1P': 'walk', 'RunAnimSlotGun1P': 'run', 'CrouchWalkAnimSlotGun1P': 'crouch_walk'}
SILENCER_SCALES = {'MP5': 'MP5 Scale', 'Carbine': 'Carbine Scale'}  # the silencer class has one size for all guns and its own for these two
MAGAZINES = ('Magazine_1P', 'SecondaryMagazine_1P')
DEFAULT_SIGHT = 'equippables/guns/attachments/reddot/attachment_base_reflex_reddot'  # the first-person kit makes this one for every gun


def tuple_key(skin, level, chroma): return hashlib.sha256('\n'.join((skin, level, chroma)).encode('utf-8')).hexdigest()[:20]
def buddy_key(charm, level): return hashlib.sha256('\n'.join(('buddy', charm, level)).encode('utf-8')).hexdigest()[:20]
def leaf(name): return (name or '').rsplit('/', 1)[-1]


def wanted(documents):
    """The distinct skins and buddies of the cosmetics layers of one or more replays, most used first: (skins, buddies)."""
    skins, buddies, used = {}, {}, {}
    for document in documents:
        if document.get('schema') == 'mvm-cosmetic-tuples-1':  # only the names, as the app hands them over; a buddy is a row without colours
            for row in document['tuples']:
                if row.get('chroma'): skins.setdefault(row['key'], {'key': row['key'], 'skin': row['skin'], 'level': row['level'], 'chroma': row['chroma'], 'class_path': row.get('class_path'), 'primary': row.get('primary')})
                else: buddies.setdefault(row['key'], {'key': row['key'], 'charm': row['skin'], 'level': row['level']})
        for row in document.get('asset_tuples') or []:
            if not (row.get('skin') and row.get('level') and row.get('chroma')): continue
            entry = skins.setdefault(row['key'], {'key': row['key'], 'skin': row['skin'], 'level': row['level'], 'chroma': row['chroma'], 'class_path': row.get('class_path'), 'primary': row.get('primary')})
            entry['class_path'] = entry['class_path'] or row.get('class_path'); entry['primary'] = entry['primary'] or row.get('primary')
            used[row['key']] = used.get(row['key'], 0) + len(row.get('weapon_guids') or [])
        for weapon in document.get('weapons') or []:
            for state in weapon.get('appearance_states') or []:
                charm, level = ((state.get('fields') or {}).get(name) or {} for name in ('charm', 'charm_level'))
                if not charm.get('path') or not level.get('path'): continue
                key = buddy_key(charm['path'], level['path']); buddies.setdefault(key, {'key': key, 'charm': charm['path'], 'level': level['path']}); used[key] = used.get(key, 0) + 1
    order = lambda rows: sorted(rows.values(), key=lambda row: (-used.get(row['key'], 0), row['key']))
    return order(skins), order(buddies)


def weapon_code(row):
    """The app's code for the weapon a skin belongs to, from the recorded weapon class or else the skin's folder."""
    for reference in (row.get('class_path'), row.get('primary'), row['skin']):
        name = kit.package(reference) or ''
        if name.startswith('Equippables/Melee/'): return 'Melee'
        if match := GUN_FOLDER.match(name): return kit.CODES.get(match.group(1), match.group(1))
    return None


class Packages(kit.Classes):
    """The metadata exports made so far. A package none of them holds is remembered in `missing`, unless the game did not give it (`failed`)."""
    def __init__(self, roots, failed=()):
        super().__init__([Path(root) for root in roots]); self.failed = {name.lower(): reason for name, reason in dict(failed).items()}; self.missing = {}

    def objects(self, name):
        key = name.lower()
        if key not in self.cache:
            rows, (head, _, last) = [], name.rpartition('/'); pattern = re.compile(re.escape(last) + r'--(\d{4})--.*\.json\Z', re.I)
            for root in self.roots:
                folder = root / 'metadata' / (kit.CONTENT + head)
                if folder.is_dir(): rows = sorted((int(match.group(1)), str(path)) for path in folder.iterdir() for match in [pattern.match(path.name)] if match)
                if rows: break
            self.cache[key] = [kit.load(path) for _, path in rows]
        if not self.cache[key] and key not in self.failed: self.missing.setdefault(key, name)
        return self.cache[key]

    def has(self, name): return bool(name) and bool(self.objects(name))


def is_map(value): return isinstance(value, list) and all(isinstance(entry, dict) and set(entry) == {'Key', 'Value'} for entry in value)
def map_key(entry): return (kit.package(entry['Key']) or str(entry['Key']).rsplit('.', 1)[-1].rstrip("'")).lower()


class Resolver:
    def __init__(self, packages): self.packages = packages

    # ---- classes -----------------------------------------------------------------------------------------------------------
    def properties(self, name):
        """The defaults of a class with everything it inherits: the nearest class wins, tables are merged entry by entry."""
        merged = {}
        for owner in reversed(self.packages.chain(name)) if name else ():
            for key, value in (self.packages.default_object(owner).get('Properties') or {}).items():
                if is_map(value) and value and is_map(merged.get(key)):
                    held = {map_key(entry): entry for entry in merged[key]}; held.update((map_key(entry), entry) for entry in value); merged[key] = list(held.values())
                else: merged[key] = value
        return merged

    def label(self, name, short=False):
        """The name the game shows for a record, from its UIData. `short`: without the explanation some levels carry in the lines below the name."""
        text = self.properties(kit.package(self.properties(name).get('UIData'))).get('DisplayName')
        found = [text[key] for key in ('LocalizedString', 'SourceString', 'CultureInvariantString') if isinstance(text.get(key), str)] if isinstance(text, dict) else [text] if isinstance(text, str) else []
        return next((' '.join((value.strip().splitlines()[0] if short else value).split()) for value in found if value.strip()), None)

    # ---- animations --------------------------------------------------------------------------------------------------------
    def animation(self, name):
        """{'name', 'skeleton', 'segments': [{sequence, from, to, rate}]} of a sequence or montage; None when it is empty or not there."""
        rows = self.packages.objects(name) if name else []
        row = next((row for row in rows if row.get('Type') in ('AnimSequence', 'AnimMontage') and row['Name'].lower() == leaf(name).lower()), None) or next((row for row in rows if row.get('Type') in ('AnimSequence', 'AnimMontage')), None)
        if row is None: return None
        properties = row.get('Properties') or {}; skeleton = kit.package(properties.get('Skeleton') or row.get('Skeleton')); rate = properties.get('RateScale', 1) or 1
        if row['Type'] == 'AnimSequence': return {'name': row['Name'], 'skeleton': skeleton, 'segments': [{'sequence': name, 'from': 0, 'to': None, 'rate': 1}], 'additive': not str(properties.get('AdditiveAnimType') or 'AAT_None').endswith('AAT_None')}
        segments = []
        for track in properties.get('SlotAnimTracks') or []:
            for segment in (track.get('AnimTrack') or {}).get('AnimSegments') or []:
                sequence = kit.package(segment.get('AnimReference'))
                if sequence: segments.append({'sequence': sequence, 'from': segment.get('AnimStartTime', 0), 'to': segment.get('AnimEndTime'), 'rate': (segment.get('AnimPlayRate', 1) or 1) * rate, 'loops': segment.get('LoopingCount', 1) or 1})
            if segments: break  # a second slot plays the same montage on other body parts
        return {'name': row['Name'], 'skeleton': skeleton, 'segments': segments} if segments else None

    def effect(self, name, view='1P_Animation'):
        """The animations one effect class starts in first person: [(animation, play rate)], a component of a nearer class before the inherited one."""
        found = {}
        for owner in reversed(self.packages.chain(name)) if name else ():
            for row in self.packages.objects(owner):
                properties = row.get('Properties') or {}
                if view in properties or '1P_PlayRate' in properties: found.setdefault(row['Name'], {}).update(properties)
        rows = []
        for properties in found.values():
            reference = kit.package(properties.get(view)); rate = properties.get('1P_PlayRate', 1)
            if reference and rate: rows.append((reference, rate))
        return rows

    def state_effects(self, class_name, melee):
        """{state: [effect class]} from the weapon's own state components."""
        def effects(properties, key): return [effect for name in properties if name == key for value in [properties[name]] for entry in (value if isinstance(value, list) else [value]) for effect in [kit.package(((entry or {}).get('Effect') or {}).get('EffectType'))] if effect]
        merged = {}
        for owner in reversed(self.packages.chain(class_name)):
            for row in self.packages.objects(owner):
                if row.get('Type', '').endswith('Component') or 'State' in row.get('Type', ''): merged.setdefault(row['Name'].removesuffix('_GEN_VARIABLE'), {'type': row['Type'], 'properties': {}})['properties'].update(row.get('Properties') or {})
        result = {}
        for name, row in sorted(merged.items()):
            if row['type'] == 'ReadyingStateComponent':
                for index, state in enumerate(('equip', 'fast_equip', 'instant_equip')):
                    if found := effects(row['properties'], 'ReadyingEffects' + (f'[{index}]' if index else '')): result.setdefault(state, found)
            elif row['type'] == 'ReloadStateComponent' and name == 'ReloadState' or row['type'] == 'ReloadStateComponent' and 'reload' not in result:
                if found := effects(row['properties'], 'StateEffects'): result['reload'] = found
            elif row['type'] == 'FiringStateComponent':
                state = 'fire' if name == 'FiringState' else 'fire_ads' if 'Zoom' in name else 'fire_alt'
                if found := effects(row['properties'], 'StateEffects'): result.setdefault(state, found)
            elif melee and row['type'] == 'AnimTriggeredStateComponent' and (match := re.fullmatch(r'AnimTriggeredState(\d|_Alt)', name)):
                if found := effects(row['properties'], 'StateEffects'): result['attack_alt' if match.group(1) == '_Alt' else 'attack' + match.group(1)] = found
        inspect = kit.package(self.properties(class_name).get('Weapon Inspect') or self.properties(class_name).get('WeaponInspect') or self.properties(class_name).get('InspectEffect'))
        if inspect: result['inspect'] = [inspect]
        return result

    # ---- one skin ----------------------------------------------------------------------------------------------------------
    def attachment_class(self, skin, level):
        """(the level whose class is used, that class): the recorded level's own, or that of the nearest level below it."""
        levels = [kit.package(entry) for entry in skin.get('Levels') or []]; lowered = [(name or '').lower() for name in levels]
        below = levels[:lowered.index(level.lower())] if level.lower() in lowered else []
        for name in [level, *reversed(below)]:
            if found := name and kit.package(self.properties(name).get('SkinAttachment')): return name, found
        return None, None

    def magazines(self, class_name, meshes, materials):
        """The gun class's magazine components with the skin's mesh: [{component, socket, placement, mesh, overrides}]."""
        rows = []; owners = self.packages.chain(class_name)
        nodes = {(node.get('Properties') or {}).get('InternalVariableName'): node['Properties'] for owner in owners for node in self.packages.objects(owner) if node.get('Type') == 'SCS_Node'}
        for component in MAGAZINES:
            layers = self.packages.named(class_name, component + '_GEN_VARIABLE'); own = next((kit.package(layer['StaticMesh']) for layer in layers if layer.get('StaticMesh')), None)
            if own is None and component != 'Magazine_1P' or not layers: continue
            mesh = meshes.get(component) or own; node = nodes.get(component) or {}
            if mesh is None or not node.get('AttachToName'): continue
            value = lambda key, default: next((layer[key] for layer in layers if key in layer), default)
            location, scale = value('RelativeLocation', {}), value('RelativeScale3D', {})
            rows.append({'component': component + '_GEN_VARIABLE', 'socket': node['AttachToName'], 'translation_ue_cm': [location.get(key, 0) for key in 'XYZ'], 'rotation_ue_quat': kit.rotator_quaternion(value('RelativeRotation', {})),
                         'scale': [scale.get(key, 1) for key in 'XYZ'], 'mesh': mesh, 'overrides': materials})
        return rows

    def overrides(self, *arrays):
        """One material package or None per slot: the first array that names a material for the slot decides."""
        arrays = [[kit.package(entry) for entry in array or []] for array in arrays]
        return [next((array[index] for array in arrays if index < len(array) and array[index]), None) for index in range(max(map(len, arrays), default=0))]

    def second_hand(self, values, colour, plan, left):
        """What a knife has in the other hand: {mesh, overrides, socket, outside: {mesh, overrides} or None}. The skin names a model for it, or a class of its own. None: nothing."""
        if mesh := kit.package(values.get('Offhand Weapon')):
            part = {'mesh': mesh, 'overrides': self.overrides(colour.get('Offhand Overrides'), colour.get('Offhand MaterialOverrides'), values.get('Offhand MaterialOverrides'))}
            return dict(part, socket='L_WeaponPoint', outside=part if plan['third'] and plan['third']['mesh'] == plan['first']['mesh'] else None)  # a model of its own for the others to see is whole
        def field(row, name): return next((value for key, value in row.items() if key.split('_')[0] == name), None)
        for entry in values.get('Ares Equippable Mesh Attachment Component Map') or []:
            name = kit.package(entry.get('Value')); part = self.properties(name) if name else {}; mesh = kit.package(part.get('1P Mesh'))
            if mesh is None:
                if name and not self.packages.has(name): left('second-hand model', self.why(name))
                continue
            shown = next((row for row in colour.get('Attachment Component Material Overrides') or [] if field(row, 'Slot') == entry.get('Key')), {})
            if part.get('VFX Meshes'): left('glass on the second-hand model', 'the app hangs still parts on the main model only')
            return {'mesh': mesh, 'overrides': self.overrides(field(shown, '1PMaterials'), part.get('1P Material Overrides')), 'socket': (part.get('Attach Point') or 'L_WeaponPointSocket').removesuffix('Socket'),
                    'outside': {'mesh': kit.package(part.get('3P Mesh')) or mesh, 'overrides': self.overrides(field(shown, '3PMaterials'), part.get('3P Material Overrides'))}}
        return None

    def effect_meshes(self, entries, colours):
        """The still meshes a skin wears on top of its own (panels, glass, drawn outlines): [{mesh, overrides, socket, placement}]. `socket` "None": the weapon's own origin."""
        rows = []; colours = [kit.package(entry) for entry in colours or []]
        for index, entry in enumerate(entries or []):
            def field(name): return next((value for key, value in entry.items() if key.split('_')[0] == name), None)
            mesh = kit.package(field('Mesh')); offset, scale = field('Offset') or {}, field('Scale') or {}
            if mesh is None: continue
            material = next((name for name in (colours[index] if index < len(colours) else None, kit.package(field('Material'))) if name), None)
            rows.append({'component': 'Effect', 'mesh': mesh, 'overrides': [material] if material else [], 'socket': field('AttachSocket') or 'None', 'translation_ue_cm': [offset.get(key, 0) for key in 'XYZ'],
                         'rotation_ue_quat': kit.rotator_quaternion(field('Rotation') or {}), 'scale': [scale.get(key, 1) for key in 'XYZ']})
        return rows

    def sights(self, code, primary, *tables):
        """The attachments the gun always carries, as the skin replaces them: [{kind, attachment, base, socket, scale, mesh, overrides, outside: {mesh, overrides}}].
        `kind`: 'silencer' and 'scope' are always there; a 'sight' has a lens effect and folds open while aiming."""
        replaced = {}
        for table in reversed(tables):
            for entry in table or []:
                if is_map([entry]) and kit.package(entry['Value']): replaced[map_key(entry)] = kit.package(entry['Value'])
        rows = []
        for reference in self.properties(primary).get('ForcedAttachments') or []:
            record = kit.package(reference); base = kit.package(self.properties(record).get('Attachment'))
            if base is None: continue
            # A variant names the attachment of its own skin, which in turn replaced the gun's: follow the tables to the end.
            chosen, names, seen = None, (record, base), set()
            while (found := next((replaced[name.lower()] for name in names if name.lower() in replaced and name.lower() not in seen), None)):
                seen.update(name.lower() for name in names); chosen = found; inner = kit.package(self.properties(found).get('Attachment')); names = (found, inner) if inner else (found,)
                chosen = inner or found
            values = self.properties(chosen or base); row = {'attachment': chosen or base, 'base': base, 'replaced': bool(chosen), 'socket': values.get('SocketName')}
            if '1p Mesh' in values or '3p Mesh' in values:
                size = values.get(SILENCER_SCALES.get(code)) or values.get('Scale') or {}; first, outside = kit.package(values.get('1p Mesh')), kit.package(values.get('3p Mesh'))
                row.update(kind='silencer', scale=[size.get(key, 1) for key in 'XYZ'], mesh=first or outside, overrides=self.overrides(values.get('1p MaterialOverrides')), outside={'mesh': outside or first, 'overrides': self.overrides(values.get('3p MaterialOverrides'))})
            else:
                first, outside, lens = kit.package(values.get('1pReflexMesh')), kit.package(values.get('3pReflexMesh')), kit.package(values.get('Red Dot VFX'))
                row.update(kind='sight' if lens else 'scope', scale=[1, 1, 1], mesh=first or outside, overrides=self.overrides(values.get('MaterialOverrides')), outside={'mesh': outside or first, 'overrides': self.overrides(values.get('3pMaterialOverrides') if outside else values.get('MaterialOverrides'))})
                if lens: row.update(lens_effect=lens, open=self.opening(kit.package(values.get('Red Dot Open'))), idle=self.animation(kit.package(values.get('Idle Sequence'))))
            if row['mesh'] and row['socket']: rows.append(row)
        return rows

    def lens(self, effect):
        """The parts of a sight's lens effect that stay lit: [{mesh, material, turn, shift, spin, start, size, colour, alpha}]. ValueError: it has none, or its form is not known."""
        parts, frames = {}, []
        for owner in reversed(self.packages.chain(effect)):
            for row in self.packages.objects(owner):
                if info := (row.get('Properties') or {}).get('Weapon Particle Info'): parts[row['Name']] = info
        reader = object.__new__(stage_sight.Sight); reader.classes = self.packages; constant = stage_sight.values
        for entry in (entry for info in parts.values() for entry in info):
            def field(name): return next((value for key, value in entry.items() if key.split('_')[0] == name), None)
            if field('VFXAttachPoint') != stage_sight.LENS or not kit.package(field('Particle')): continue
            turn, shift = field('ParticleSpawnRotationOffset') or {}, field('ParticleSpawnLocationOffset') or {}
            for mesh, material, modules in reader.emitters(field('Particle')):
                if not mesh or not material: continue
                frames.append({'mesh': mesh, 'overrides': [material], 'material': material, 'offset_q': kit.rotator_quaternion(turn), 'offset_t': [shift.get(key, 0) for key in 'XYZ'],
                               'local_q': kit.rotator_quaternion(dict(zip(('Roll', 'Pitch', 'Yaw'), (part * 360 for part in constant(modules.get('MeshRotation'), 'StartRotation', [0, 0, 0]))))),
                               'local_t': constant(modules.get('Location'), 'StartLocation', [0, 0, 0]), 'local_s': constant(modules.get('Size'), 'StartSize', [1, 1, 1]),
                               'colour': constant(modules.get('Color'), 'StartColor', [1, 1, 1]), 'alpha': constant(modules.get('Color'), 'StartAlpha', [1])[0]})
        if not frames: raise ValueError('its class names no lit lens frame')
        return frames

    def zoom_sight(self, rows, left):
        """The skin's own folding sight. None (named in left_out): the app shows the sight the gun has without a skin."""
        row = next((row for row in rows if row['kind'] == 'sight'), None)
        if row is None or row['attachment'].lower() == DEFAULT_SIGHT: return None
        if self.packages.failed.get(row['attachment'].lower()): left('zoom sight', self.why(row['attachment'])); return None
        if row['open'] is None: left('zoom sight', 'its class names no opening animation'); return None
        try: return dict(row, lens=self.lens(row['lens_effect']))
        except (ValueError, KeyError, IndexError, TypeError, AttributeError) as error: left('lit frame of the zoom sight', str(error) if isinstance(error, ValueError) else f'its lens effect has an unknown form ({type(error).__name__})'); return dict(row, lens=[])

    def opening(self, effect):
        """The animation a sight's opening effect plays on the sight itself."""
        for name, rate in [*((name, 1) for name in [kit.package(self.properties(effect).get('RedDot_Montage'))] if name), *self.effect(effect)]:
            if (animation := self.animation(name)) and SKELETONS.get((animation['skeleton'] or '').lower()) is None: return dict(animation, component_rate=rate)
        return None

    def plan(self, row):
        """What one recorded skin needs. `status`: 'skin', 'default' (the gun as it comes, nothing to prepare) or 'unreadable' with a reason."""
        skin, level, chroma = (kit.package(row[name]) for name in ('skin', 'level', 'chroma')); code = weapon_code(row); melee = code == 'Melee'
        plan = {'schema': PLAN_SCHEMA, 'key': row['key'], 'weapon_code': code, 'source_tuple': {name: row[name] for name in ('skin', 'level', 'chroma')}, 'left_out': []}
        left = lambda part, reason: plan['left_out'].append({'part': part, 'reason': reason})
        if code is None: return dict(plan, status='unreadable', reason='the weapon this skin belongs to is not known')
        record = self.properties(skin)
        if not self.packages.has(skin): return dict(plan, status='unreadable', reason=self.why(skin))
        used, look = self.attachment_class(record, level); variant = self.properties(chroma); colour = self.properties(kit.package(variant.get('EquippableSkinChroma')))
        plan['names'] = {name: self.label(package, name == 'level') for name, package in (('skin', skin), ('level', level), ('chroma', chroma))}
        if look is None: return dict(plan, status='default') if self.packages.has(level) else dict(plan, status='unreadable', reason=self.why(level))
        if not self.packages.has(look): return dict(plan, status='unreadable', reason=self.why(look))
        values = self.properties(look); plan.update(status='skin', skin_class=look, chroma_class=kit.package(variant.get('EquippableSkinChroma')), used_level=used, chromas=[kit.package(entry) for entry in record.get('Chromas') or []], default_chroma=kit.package(record.get('DefaultChroma')))
        if used != level: plan['level_note'] = 'the recorded level has no look of its own; it uses the level below it'
        if plan['chroma_class'] and not self.packages.has(plan['chroma_class']): left('variant colours', self.why(plan['chroma_class']))
        class_name = MELEE_CLASS if melee else kit.package(row.get('class_path')); plan['weapon_class'] = class_name
        if class_name and not self.packages.has(class_name): left('weapon class', self.why(class_name)); class_name = None
        own = self.packages.named(class_name, 'WeaponMesh1P') if class_name else []
        gun_mesh = next((kit.package(layer.get('SkeletalMesh') or layer.get('SkinnedAsset')) for layer in own if layer.get('SkeletalMesh') or layer.get('SkinnedAsset')), None)
        if melee:
            first, core, third = kit.package(values.get('NewMesh')), None, kit.package(values.get('3p Mesh'))
        else:
            first, core, third = kit.package(values.get('Weapon 1P Cosmetic')), kit.package(values.get('Weapon 1P')), kit.package(values.get('Weapon 3P'))
            if first is None: first, core = core or gun_mesh, None
        plan['first'] = {'mesh': first, 'overrides': self.overrides(colour.get('MaterialOverrides'), values.get('1p MaterialOverrides'))}
        plan['core'] = {'mesh': core, 'overrides': []} if core else None
        shown = third or (None if melee else gun_mesh)
        plan['third'] = {'mesh': shown, 'overrides': self.overrides(colour.get('3p Material Overrides'), values.get('3p Material Overrides')), 'own_mesh': bool(third)} if shown else None
        if melee and shown is None and first: plan['third'] = dict(plan['first'], own_mesh=False)
        plan['magazines'], plan['third_magazines'], plan['attachments'], plan['zoom_sight'] = [], [], [], None
        if class_name and not melee:
            mesh, secondary = kit.package(values.get('Magazine 1P')), kit.package(values.get('SpeedLoader'))
            plan['magazines'] = self.magazines(class_name, {'Magazine_1P': mesh, 'SecondaryMagazine_1P': secondary or mesh}, self.overrides(colour.get('1pMagazine MaterialOverrides'), values.get('1pMagazine MaterialOverrides')))
            if 'SpeedLoader' in values and secondary is None and code == 'Revolver': plan['magazines'] = [entry for entry in plan['magazines'] if not entry['component'].startswith('Secondary')]
            outside = kit.package(values.get('Magazine 3P')) or mesh
            plan['third_magazines'] = [entry for entry in self.magazines(class_name, {'Magazine_1P': outside}, self.overrides(colour.get('3pMagazineMaterial Overrides'), values.get('3pMagazineMaterial Overrides'))) if not entry['component'].startswith('Secondary')]
            forced = self.sights(code, kit.package(row.get('primary')), variant.get('AttachmentOverrides'), record.get('AttachmentOverrides'))
            plan['attachments'] = [entry for entry in forced if entry['kind'] != 'sight']; plan['zoom_sight'] = self.zoom_sight(forced, left)
        if melee and (offhand := self.second_hand(values, colour, plan, left)): plan['offhand'] = offhand
        mount = {'mesh': kit.package(values.get('BuddyMount')), 'overrides': self.overrides([colour.get('BuddyMountMaterial') or values.get('BuddyMountMaterial')])}
        plan['buddy_mount'] = mount if mount['mesh'] else None
        plan['effect_meshes'] = self.effect_meshes(values.get('VFX Meshes'), colour.get('VFX Spawned Mesh Material Override'))
        plan['states'] = self.states(class_name, values, colour, melee, left)
        # A class without a model of its own leaves the weapon as it comes, like the plain knife.
        if plan['first']['mesh'] is None: return dict(plan, status='default') if values and class_name else dict(plan, status='unreadable', reason='its class names no first-person mesh')
        return plan

    def why(self, name): return self.packages.failed.get((name or '').lower()) or f'{leaf(name) or "a class"} was not read'

    def states(self, class_name, values, colour, melee, left):
        """{state: {target: animation}}: what the arms, the shared weapon rig and the skin's own rig play in each state."""
        states, empty = {}, set()  # a slot the skin leaves empty on purpose: the weapon's own animation must not take its place
        def bind(state, name, rate=1, basis=''):
            """Files one animation under the rig it moves. Returns the rig, or None when it is empty or not there."""
            animation = self.animation(name)
            if animation is None: return None
            target = SKELETONS.get((animation['skeleton'] or '').lower(), 'gun')
            if target not in states.setdefault(state, {}): states[state][target] = dict(animation, package=name, component_rate=rate, basis=basis)
            return target
        def slots(table, names, alternate=False):
            for entry in table or []:
                slot = map_key(entry); state = names.get(slot); name = kit.package(entry.get('Value'))
                if alternate: state = 'ads_idle' if state == 'idle' else None
                if state is None or (state, slot) in empty: continue
                if name is None: empty.add((state, slot)); continue
                # A weapon rests in its mesh's own pose; an additive clip in its idle slot is a movement on top of that.
                if state == 'idle' and slot in gun and (animation := self.animation(name)) and animation.get('additive'): state = 'idle_loop'
                bind(state, name, basis='animation slot')
        lowered = lambda names: {name.lower(): state for name, state in names.items()}
        arms, gun = lowered(SLOTS), lowered(GUN_SLOTS); base = self.properties(class_name) if class_name else {}
        # The skin's own tables first; an entry that is already filed is not replaced by the weapon's.
        if melee: slots(values.get('AnimationOverridesMap'), arms); slots(values.get('Equippable AnimationOverridesMap'), {**arms, **gun})
        else:
            slots(values.get('Character 1P AnimationOverridesMap'), arms); slots(values.get('Character 1P Altmode AnimationOverridesMap'), arms, True)
            slots(values.get('Cosmetic Gun 1P Animation Overrides Map'), gun); slots(values.get('Gun 1P Animation Overrides Map'), gun); slots(values.get('Cosmetic Gun 1P Animation Altmode Overrides Map'), gun, True)
        slots(base.get('CharacterAnims1P'), arms); slots(base.get('CharacterAnimsAltmode1P'), arms, True); slots(base.get('GunAnims1P'), gun)
        replaced = {}
        for table in (values.get('EffectContainerOverrides'), values.get('EffectOverrides'), colour.get('EffectContainerOverrides'), colour.get('EffectOverrides')):
            for entry in table or []:
                if kit.package(entry.get('Value')): replaced[map_key(entry)] = kit.package(entry['Value'])
        for state, effects in self.state_effects(class_name, melee).items() if class_name else ():
            for effect in effects:
                chosen, seen = effect, set()
                while chosen.lower() in replaced and chosen.lower() not in seen: seen.add(chosen.lower()); chosen = replaced[chosen.lower()]
                for name, rate in self.effect(chosen): bind(state, name, rate, leaf(chosen))
                for name, rate in self.effect(chosen, 'Zoomed_1P_Animation') if state in ('fire', 'fire_alt') else (): bind('fire_ads' if state == 'fire' else 'fire_alt_ads', name, rate, leaf(chosen) + ' (aiming)')
                if self.packages.failed.get(chosen.lower()): left('animation: ' + state.replace('_', ' '), self.why(chosen))
        if 'fire' in states and 'arms' in states['fire'] and 'arms' not in states.get('fire_ads', {}): states.setdefault('fire_ads', {})['arms'] = states['fire']['arms']
        return {state: targets for state, targets in states.items() if targets}

    # ---- one buddy ---------------------------------------------------------------------------------------------------------
    def buddy(self, row):
        """What one recorded buddy needs: its mesh, materials and how it hangs, or status 'unreadable' with a reason."""
        charm, level = kit.package(row['charm']), kit.package(row['level'])
        plan = {'schema': PLAN_SCHEMA, 'key': row['key'], 'source': {'charm': row['charm'], 'level': row['level']}, 'left_out': []}
        look = kit.package(self.properties(level).get('CharmAttachment')) or kit.package(self.properties(charm).get('CharmAttachment'))
        plan['name'] = self.label(charm) or self.label(level)
        if look is None: return dict(plan, status='unreadable', reason=self.why(level) if not self.packages.has(level) else 'its record names no buddy class')
        if not self.packages.has(look): return dict(plan, status='unreadable', reason=self.why(look))
        values, meshes = self.properties(look), []
        for owner in self.packages.chain(look):
            for component in self.packages.objects(owner):
                properties = component.get('Properties') or {}
                if component.get('Type') in ('StaticMeshComponent', 'SkeletalMeshComponent') and (mesh := kit.package(properties.get('StaticMesh') or properties.get('SkeletalMesh') or properties.get('SkinnedAsset'))):
                    meshes.append({'component': component['Name'], 'mesh': mesh, 'overrides': self.overrides(properties.get('OverrideMaterials')), 'translation_ue_cm': [(properties.get('RelativeLocation') or {}).get(key, 0) for key in 'XYZ'],
                                   'rotation_ue_quat': kit.rotator_quaternion(properties.get('RelativeRotation') or {}), 'scale': [(properties.get('RelativeScale3D') or {}).get(key, 1) for key in 'XYZ']})
        named = next(({'component': None, 'mesh': kit.package(values[key]), 'overrides': self.overrides(values.get('MaterialOverrides')), 'translation_ue_cm': [0, 0, 0], 'rotation_ue_quat': [0, 0, 0, 1], 'scale': [1, 1, 1]}
                      for key in ('Charm', *values) if (key == 'Charm' or re.search('mesh', key, re.I)) and isinstance(values.get(key), dict) and kit.package(values[key])), None)
        if named: meshes = [named]  # the class every buddy derives from takes its mesh from this field
        if not meshes: return dict(plan, status='unreadable', reason='its class names no mesh')
        return dict(plan, status='buddy', buddy_class=look, parts=meshes, values={key: value for key, value in values.items() if key not in ('UberGraphFrame',)})


def assets(plan):
    """(meshes, materials) a plan needs exported, in a fixed order."""
    meshes, materials = {}, {}
    def add(entry):
        if not entry: return
        if entry.get('mesh'): meshes.setdefault(entry['mesh'].lower(), entry['mesh'])
        for name in entry.get('overrides') or []:
            if name: materials.setdefault(name.lower(), name)
        add(entry.get('outside'))
    for part in ('first', 'core', 'third', 'offhand', 'buddy_mount', 'zoom_sight'): add(plan.get(part))
    for entry in (plan.get('zoom_sight') or {}).get('lens') or []: add(entry)
    for part in ('magazines', 'third_magazines', 'attachments', 'effect_meshes', 'parts'):
        for entry in plan.get(part) or []: add(entry)
    return list(meshes.values()), list(materials.values())


def animations(plan):
    """{skeleton package: {sequence package}} of a plan."""
    found = {}; sight = plan.get('zoom_sight') or {}
    for animation in [*(animation for targets in (plan.get('states') or {}).values() for animation in targets.values()), *(sight[name] for name in ('open', 'idle') if sight.get(name))]:
        for segment in animation['segments']: found.setdefault(animation['skeleton'], {}).setdefault(segment['sequence'].lower(), segment['sequence'])
    return {skeleton: sorted(rows.values()) for skeleton, rows in found.items() if skeleton}


def main(argv=None):
    arguments = sys.argv[1:] if argv is None else argv
    if len(arguments) < 2 or arguments[0] != 'list': raise SystemExit(__doc__)
    skins, buddies = wanted(json.loads(Path(path).read_text(encoding='utf-8-sig')) for path in arguments[1:])
    print(json.dumps({'skins': skins, 'buddies': buddies}, indent=1)); return 0


if __name__ == '__main__':
    sys.exit(main())
