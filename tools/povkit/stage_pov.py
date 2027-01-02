"""Stages the first-person weapon library from a finished povkit run. Standard library only; reads no game files.

Usage: stage_pov.py <run-dir> <new-library-dir>
<run-dir> holds jobs/weapons.json and the finished exports (classes-N, meshes-<Weapon>, arms-clips, gun-clips), and for the zoom sight
jobs/sight.json with its two exports (sight, sight-clips).

Writes into the new folder:
  pov-manifest.json     the library index the app reads (weapons, their attachments, clips by weapon/target/state); pins every file
  pov-animations.bin    'MVMPOV01' + float32 [frame][bone][qx,qy,qz,qw,tx,ty,tz,sx,sy,sz] blocks (bone-local, centimetres, Z-up)
  state-bindings.json   for each weapon: its class, the animation slots read from it and where each state's clip came from
  pov-validation.json   what was checked, and every problem found
  weapons/, attachments/  meshes (glTF), mesh facts and source base-colour textures
  sights/               the default zoom sight (stage_sight.py); without it pov-validation.json says why it was left out

Which clip a weapon plays in a state is read from the weapon's own class: its animation slot tables (idle, movement, aim-down-
sights) and the effects its readying, firing and reload states start (the montage each plays on the arms and on the weapon). Where
a class names no effect for a state, the clip beside the idle pose with the state's usual name is taken and recorded as such.
When in a clip the game starts a state, and how clips blend, is not in this data.

The library is game-derived data for local use only."""
import hashlib, json, math, re, shutil, struct, sys
from array import array
from pathlib import Path

CONTENT = 'ShooterGame/Content/'
FLOATS = 10
IDENTITY = (0.0, 0.0, 0.0, 1.0)
CODES = {'Doublesniper': 'DoubleSniper'}  # folder name -> the app's weapon code, where they differ
ARMS_SKELETON = 'Characters/_Core/1P/Models/FP_Core_Skeleton'
GUN_SKELETON = 'Equippables/Guns/_Core/Models/GN_Core_Skeleton'
SCOPED = 'Equippables/Guns/_Core/Gun_Sniper'  # weapons derived from it show the picture of a scope towards the end of the aim
HIP_FOV = 103.0  # the game's horizontal field of view from the hip; a zoom divides it
MOVE_SLOTS = ('RunAnimSlot1P', 'CrouchWalkAnimSlot1P', 'WalkAnimSlot1P')
GUN_MOVE_SLOTS = ('RunAnimSlotGun1P', 'CrouchWalkAnimSlotGun1P', 'WalkAnimSlotGun1P')
STATE_NAMES = {'equip': ('Equip',), 'fire': ('Fire', 'FireAdd', 'Attack1'), 'reload': ('Reload',)}
DEFAULT_SILENCERS = ('Equippables/Guns/Attachments/Silencer/S0/1P/Models/GN_Silencer_S0_Staticmesh',
                     'Equippables/Guns/Attachments/Silencer/S0/1P/Models/GN_Silencer_S0_Skelmesh')


def number(value): return isinstance(value, (int, float)) and not isinstance(value, bool)


def sha(path): return hashlib.sha256(Path(path).read_bytes()).hexdigest()
def load(path): return json.loads(Path(path).read_text(encoding='utf-8-sig'))
def bits(values): return ''.join('1' if value else '0' for value in values)


def package(reference):
    """/Game/A/B.B, /Game/A/B.0 or ShooterGame/Content/A/B.uasset -> A/B (the package path below Content)."""
    if isinstance(reference, dict): reference = reference.get('AssetPathName') or reference.get('ObjectPath')
    if not reference or reference == 'None': return None
    reference = reference.split(':')[0]
    if reference.startswith('/Game/'): reference = reference[6:]
    elif reference.startswith(CONTENT): reference = reference[len(CONTENT):]
    else: return None
    head, _, leaf = reference.rpartition('/')
    return head + '/' + leaf.split('.')[0]


def angle(a, b):
    na = math.sqrt(sum(x * x for x in a)); nb = math.sqrt(sum(x * x for x in b))
    if na == 0 or nb == 0: return 180.0
    return math.degrees(2 * math.acos(min(1.0, abs(sum(x * y for x, y in zip(a, b))) / (na * nb))))


def glb_document(path):
    data = Path(path).read_bytes()
    if data[:4] != b'glTF' or struct.unpack_from('<I', data, 4)[0] != 2: raise ValueError(f'{path} is not a binary glTF 2 file')
    return json.loads(data[20:20 + struct.unpack_from('<I', data, 12)[0]])


def rotator_quaternion(rotation):
    """A Pitch/Yaw/Roll rotator in degrees as the engine's quaternion (X, Y, Z, W)."""
    pitch, yaw, roll = (math.radians(rotation.get(key, 0)) * .5 for key in ('Pitch', 'Yaw', 'Roll'))
    sp, cp, sy, cy, sr, cr = math.sin(pitch), math.cos(pitch), math.sin(yaw), math.cos(yaw), math.sin(roll), math.cos(roll)
    return [cr * sp * sy - sr * cp * cy, -cr * sp * cy - sr * cp * sy, cr * cp * sy - sr * sp * cy, cr * cp * cy + sr * sp * sy]


class Classes:
    """The metadata exports: every object of a package, as the exporter wrote it."""
    def __init__(self, roots): self.roots, self.cache = roots, {}

    def objects(self, name):
        if name not in self.cache:
            rows = []
            head, _, leaf = name.rpartition('/')
            pattern = re.compile(re.escape(leaf) + r'--(\d{4})--.*\.json\Z')
            for root in self.roots:
                folder = root / 'metadata' / (CONTENT + head)
                if folder.is_dir(): rows += [(int(pattern.match(path.name).group(1)), path) for path in folder.iterdir() if pattern.match(path.name)]
                if rows: break
            self.cache[name] = [load(path) for _, path in sorted(rows)]
        return self.cache[name]

    def default_object(self, name):
        return next((row for row in self.objects(name) if row['Name'].startswith('Default__') and 'RF_ClassDefaultObject' in row.get('Flags', '')), None)

    def chain(self, name):
        """The class package and the packages of the classes it derives from, nearest first, as far as they were exported."""
        seen = []
        while name and name not in seen and self.default_object(name):
            seen.append(name); name = package((self.default_object(name).get('Template') or {}).get('ObjectPath'))
        return seen

    def slots(self, name, table):
        """A slot table (slot class name -> package) merged down the class chain; the nearest class wins."""
        merged = {}
        for owner in reversed(self.chain(name)):
            for entry in (self.default_object(owner).get('Properties') or {}).get(table) or []:
                slot = entry['Key'].rsplit('.', 1)[-1].rstrip("'")
                if entry.get('Value') is None: merged.pop(slot, None)
                elif package(entry['Value']): merged[slot] = package(entry['Value'])
        return merged

    def component(self, name, kind, prefer=None):
        """(owner package, properties) of the nearest class in the chain whose component of this type sets any property."""
        for owner in self.chain(name):
            rows = [row for row in self.objects(owner) if row.get('Type') == kind and row.get('Properties')]
            rows.sort(key=lambda row: row['Name'] != prefer)
            if rows: return owner, rows[0]['Properties'], rows[0]['Name']
        return None, {}, None

    def named(self, name, object_name):
        """Property sets of one named component down the chain, nearest first."""
        return [row.get('Properties') or {} for owner in self.chain(name) for row in self.objects(owner) if row['Name'] == object_name]


class Clips:
    """One animation export: its sequences (with frame files), montages and skeleton."""
    def __init__(self, root):
        self.root = root; self.results = load(root / 'export-results.json')
        self.hashes = {row['Path']: row['Sha256'] for row in self.results['Outputs']}
        self.records, self.kinds, self.documents = {}, {}, {}
        def walk(node):
            if isinstance(node, dict):
                if 'Sequence' in node and 'File' in node: self.records.setdefault(node['Sequence'][len(CONTENT):], node)
                for value in node.values(): walk(value)
            elif isinstance(node, list):
                for value in node: walk(value)
        for item in self.results['Items']:
            walk(item); self.kinds[item['Path'][len(CONTENT):-len('.uasset')]] = item
        self.by_lower = {key.lower(): key for key in self.records}
        self.skeleton = load(root / self.results['Skeleton']['File'])

    def document(self, key):
        if key not in self.documents: self.documents[key] = load(self.root / self.records[key]['File'])
        return self.documents[key]

    def sequence(self, name):
        """The sequence a referenced package plays: itself, or a montage's first segment. None when this export does not hold it."""
        if not name: return None
        if name in self.records: return name
        item = self.kinds.get(name)
        if item and item.get('AssetType') == 'AnimMontage' and item.get('Summary'):
            for slot in load(self.root / item['Summary']).get('Slots') or []:
                for segment in slot.get('Segments') or []:
                    target = package(segment.get('Animation'))
                    if target in self.records: return target
        return None


class Stage:
    def __init__(self, run, out):
        self.run, self.out = Path(run).resolve(), Path(out).resolve()
        if self.out.exists(): raise FileExistsError(f'{self.out} already exists; choose a new folder')
        self.totals, self.problems, self.sources = {}, [], {}
        self.weapons = load(self.run / 'jobs' / 'weapons.json')['weapons']
        asset_roots, self.meshes, clip_roots = [], {}, {}
        for results in sorted(self.run.glob('*/export-results.json')):
            document = load(results); root = results.parent
            if root.name in ('sight', 'sight-clips') or '.incomplete-' in root.name: continue  # stage_sight.py reads the sight's; the other is an export that was made again
            self.sources[root.name] = {'results_sha256': sha(results), 'mapping_sha256': document.get('MappingSha256')}
            if document.get('Failed') or document.get('NetworkEnabled') or document.get('GameLaunched'): raise ValueError(f'{root.name} is not a clean finished export.')
            if document.get('Schema') == 'mvm-bounded-job-export-1':
                if not document.get('ContainersUnchanged'): raise ValueError(f'{root.name}: the installation changed during the export.')
                if root.name.startswith('meshes-'): self.meshes[root.name[len('meshes-'):]] = root
                else: asset_roots.append(root)
            elif document.get('Schema') == 'mvm-animation-export-1' and document.get('JobSchema') == 'animation-export-job/1':
                clip_roots[document['Skeleton']['Skeleton'][len(CONTENT):]] = root
        if not asset_roots: raise ValueError('The run holds no weapon class export.')
        for label, key in (('arms', ARMS_SKELETON), ('weapon', GUN_SKELETON)):
            if key not in clip_roots: raise ValueError(f'The run holds no clip export on the {label} skeleton.')
        self.asset_roots = asset_roots
        self.classes = Classes(asset_roots)
        self.clips = {'arms': Clips(clip_roots[ARMS_SKELETON]), 'gun': Clips(clip_roots[GUN_SKELETON])}
        self.blob = bytearray(b'MVMPOV01' + struct.pack('<II', 1, 0)); self.packed = {}; self.rows = []; self.aliases = set()

    def check(self, name, ok, subject):
        self.totals.setdefault(name, [0, 0]); self.totals[name][0] += 1
        if ok: self.totals[name][1] += 1
        else: self.problems.append({'check': name, 'subject': subject})
        return ok

    # ---- files -------------------------------------------------------------------------------------------------------------
    def copy(self, source, relative):
        target = self.out / relative; target.parent.mkdir(parents=True, exist_ok=True)
        if target.exists():
            if target.read_bytes() != Path(source).read_bytes(): raise ValueError(f'Two different sources for {relative}')
        else: shutil.copyfile(source, target)
        return {'file': Path(relative).as_posix(), 'sha256': sha(target)}

    @staticmethod
    def untextured_material(label, params, double_sided, source_material):
        """Native parameter-only material record for iron-sight glow dots (Tritium_MI) and translucent optic glass
        (Weapon_Holo_Translucent_Mi) when no base-colour texture exists. Returns None for unknown untextured slots."""
        if not isinstance(params, dict): return None
        colours = params.get('Colors') or {}
        if not isinstance(colours, dict) or not colours: return None
        blend = params.get('BlendMode', 0)
        if ('ColorA' in colours and 'ColorB' in colours) or 'Tritium Color' in colours:
            return {'name': label, 'textures': {}, 'native_parameters': params, 'double_sided': double_sided, 'source_material': source_material}
        if 'ColorA' in colours and label.lower().startswith('tritium'):
            glow = colours['ColorA']
            overrides = {**((params.get('Properties') or {}).get('BasePropertyOverrides') or {}), 'ShadingModel': 'EMaterialShadingModel::MSM_Unlit'}
            synthesized = {**params, 'BlendMode': 0, 'Colors': {**colours, 'Emissive Color': {'R': glow.get('R', 1), 'G': glow.get('G', 1), 'B': glow.get('B', 1), 'A': 1}},
                           'Properties': {**(params.get('Properties') or {}), 'BasePropertyOverrides': overrides}}
            return {'name': label, 'textures': {}, 'native_parameters': synthesized, 'double_sided': double_sided, 'source_material': source_material}
        if blend != 1 and any(key in colours for key in ('BaseColor', 'Base Color', 'DiffuseColor', 'Glass Tint')):
            return {'name': label, 'textures': {}, 'native_parameters': params, 'double_sided': double_sided, 'source_material': source_material}
        return None

    def rig(self, root, name, relative):
        """One exported mesh as a manifest rig record: the glTF, its facts and the base-colour texture of each material."""
        source = root / 'export' / (CONTENT + name + '.glb')
        info_path = root / 'info' / (CONTENT + name + '.mesh-info.json')
        info = load(info_path) if info_path.is_file() else None
        definitions = {path.stem: path for path in (root / 'export').rglob('*.json')}
        materials, omitted = [], []
        for material in glb_document(source).get('materials', []):
            label = material.get('name', '')
            slots = [slot for slot in (info or {}).get('MaterialSlots') or [] if slot.get('Material') and (package(slot['Material']).rsplit('/', 1)[-1] == label or slot.get('Slot') == label)]
            paths = {slot['Material'] for slot in slots}
            definition = root / 'export' / (CONTENT + package(next(iter(paths))) + '.json') if len(paths) == 1 else definitions.get(label)
            if definition is None or not definition.is_file(): omitted.append({'slot': label, 'reason': 'no exported material definition'}); continue
            properties = load(definition); textures = properties.get('Textures') or {}; params = properties.get('Parameters') or {}
            overrides = (params.get('Properties') or {}).get('BasePropertyOverrides') or {}
            double_sided = bool(material.get('doubleSided') or overrides.get('TwoSided') or overrides.get('bTwoSided'))
            source_material = next(iter(paths)) if len(paths) == 1 else definition.stem
            diffuse = textures.get('Albedo') or textures.get('PM_Diffuse')
            texture = root / 'export' / (CONTENT + package(diffuse) + '.png') if package(diffuse) else None
            if texture is None or not texture.is_file():
                if native := self.untextured_material(label, params, double_sided, source_material):
                    materials.append(native); continue
                omitted.append({'slot': label, 'reason': 'no base-colour texture parameter'}); continue
            safe = re.sub(r'[^A-Za-z0-9_.-]', '_', label)
            materials.append({'name': label, 'base_color': self.copy(texture, str(Path(relative).with_suffix('')) + '-' + safe + '.png'),
                              'double_sided': double_sided, 'source_material': source_material})
        record = {'rig': self.copy(source, relative), 'materials': materials, 'source_package': CONTENT + name}
        if info: record.update(mesh_info=self.copy(info_path, str(Path(relative).with_suffix('.mesh-info.json'))), skeleton=info.get('SkeletonPath'))
        else: record['skeleton'] = None
        if omitted: record['omitted_materials'] = omitted
        return record

    def scope_picture(self, root, name, relative, own=()):
        """{'picture', 'mask', 'clip'} of the flat card a player looks through while the zoom of a scoped weapon is complete, or None. The
        card's material is cut out: the blue channel of its AEM picture says where it is solid. own names the weapon's scope material, for a
        card whose mesh names none."""
        source = root / 'export' / (CONTENT + name + '.glb')
        if not source.is_file(): return None
        definitions = {path.stem: path for path in (root / 'export').rglob('*.json')}
        for material in [*(item.get('name', '') for item in glb_document(source).get('materials', [])), *own]:
            path = definitions.get(material); definition = load(path) if path else {}; textures = definition.get('Textures') or {}; parameters = definition.get('Parameters') or {}
            files = [root / 'export' / (CONTENT + key + '.png') if key else None for key in (package(textures.get(role)) for role in ('Albedo', 'AEM'))]
            if parameters.get('BlendMode') != 1 or not all(file and file.is_file() for file in files): continue
            clip = ((parameters.get('Properties') or {}).get('BasePropertyOverrides') or {}).get('OpacityMaskClipValue')
            return {'picture': self.copy(files[0], relative + '.png'), 'mask': self.copy(files[1], relative + '-mask.png'), 'clip': clip if isinstance(clip, (int, float)) and 0 < clip < 1 else 1 / 3,
                    'source_package': CONTENT + name}
        return None

    # ---- clips -------------------------------------------------------------------------------------------------------------
    def pack(self, target, key):
        """Appends one sequence's frames to the binary once and returns its record."""
        if (target, key) in self.packed: return self.packed[target, key]
        store = self.clips[target]; node = store.records[key]; document = store.document(key)
        skeleton = store.skeleton['Bones']; count = len(skeleton); names = [bone['Name'] for bone in skeleton]
        raw = (store.root / document['Frames']['File']).read_bytes(); frames = document['NumFrames']; length = float(document['SequenceLength'])
        self.check('clip_files_match_export_record', store.hashes.get(node['File']) == sha(store.root / node['File']) and hashlib.sha256(raw).hexdigest() == document['Frames']['Sha256'] == store.hashes.get(document['Frames']['File']), key)
        self.check('clip_bones_match_skeleton', [bone['Name'] for bone in document['Bones']] == names and document['SkeletonBones'] == count, key)
        if not self.check('clip_frame_block', 1 <= frames <= 8192 and len(raw) == frames * count * FLOATS * 4 and math.isfinite(length) and length > 0, key): return None
        values = array('f'); values.frombytes(raw)
        if sys.byteorder != 'little': values.byteswap()
        keyed = [bone.get('SourceTrackPresent') is True for bone in document['Bones']]; reliable = [True] * count; unit = True
        for at in range(0, len(values), FLOATS):
            norm = math.sqrt(sum(values[at + i] ** 2 for i in range(4)))
            if norm < .5 or max(abs(values[at + 7]), abs(values[at + 8]), abs(values[at + 9])) < 1e-6: reliable[(at // FLOATS) % count] = False
            elif abs(norm - 1) >= .01: unit = False
        self.check('clip_values_finite_and_unit', unit and all(math.isfinite(value) for value in values), key)
        additive = bool(document.get('IsAdditive')); reference, own = None, False
        if additive:
            reference_key = package(document.get('RefPoseSeq')); own = reference_key.lower() == key.lower() if reference_key else False
            self.packed[target, key] = None  # two clips that name each other end here
            reference = {'name': document['Name'], 'keyed': bits(keyed), 'reliable': bits(reliable)} if own else self.pack(target, reference_key) if reference_key in store.records else None
            if self.check('additive_reference_in_export', reference is not None, key) and not own:  # a clip measured from its own frame has the same base in both
                modes = store.skeleton.get('BoneTranslationRetargeting') or ['Animation'] * count
                # Inside an additive clip a base bone without keys in the reference pose is given an identity rotation (and a zero
                # translation where the bone takes its translation from the animation); that only matters where the bind pose differs.
                rotated = [reference['keyed'][i] == '0' and angle(skeleton[i]['RotationUEQuat'], IDENTITY) > 1e-3 for i in range(count)]
                moved = [reference['keyed'][i] == '0' and modes[i] == 'Animation' and math.sqrt(sum(x * x for x in skeleton[i]['TranslationUECm'])) > 1e-3 for i in range(count)]
                for i in range(count):
                    bad = rotated[i] or moved[i] or reference['reliable'][i] == '0'
                    if document.get('AdditiveAnimType') == 'AAT_RotationOffsetMeshSpace':  # mesh-space accumulation runs through every ancestor
                        parent = skeleton[i]['ParentIndex']
                        while parent >= 0: bad = bad or rotated[parent]; parent = skeleton[parent]['ParentIndex']
                    reliable[i] = reliable[i] and not bad
        offset = len(self.blob); self.blob += raw
        record = {'name': document['Name'], 'byte_offset': offset, 'frames': frames, 'length': length, 'rate': (frames - 1) / length if frames > 1 else 0.0,
                  'bones': names, 'keyed': bits(keyed), 'reliable': bits(reliable), 'additive': additive, 'reference': reference['name'] if reference else None,
                  'reference_frame': int(document.get('RefFrameIndex') or 0), 'source_path': document['SourcePath'], 'source_sha256': store.hashes.get(node['File']),
                  'skeleton': document['SkeletonPath'], 'additive_type': document.get('AdditiveAnimType'), '_reference': (key if own else reference_key) if reference else None}
        self.packed[target, key] = record
        return record

    def alias(self, code, target, state, key, slot=None, first_frame=False):
        source = self.pack(target, key)
        identity = (code, target, state, key, slot, first_frame)
        if source is None or identity in self.aliases: return
        self.aliases.add(identity)
        row = {name: value for name, value in source.items() if not name.startswith('_')}
        row.update(weapon=code, target=target, state=state)
        if slot: row['slot'] = slot
        if first_frame: row.update(name=source['name'] + '_Frame0', frames=1, length=0.0, rate=0.0, additive=False, reference=None, reference_frame=0, fallback='first frame of the fire clip')
        self.rows.append(row)
        if source['_reference'] and not first_frame: self.alias(code, target, 'reference', source['_reference'])

    # ---- one weapon --------------------------------------------------------------------------------------------------------
    def effect_clips(self, effect, view='1P_Animation'):
        """{'arms': sequence, 'gun': sequence} played by one effect class's components in first person, or with view '3P_Animation'
        in third person (there only the weapon's own clip is on a skeleton this run exports)."""
        found = {}
        for row in self.classes.objects(effect) if effect else []:
            reference = package((row.get('Properties') or {}).get(view))
            for target, store in self.clips.items():
                sequence = store.sequence(reference)
                if sequence and target not in found: found[target] = sequence
        return found

    def state_effects(self, class_name):
        """{'equip'|'fire'|'reload': [effect packages in the class's order]} from the weapon's state components."""
        def effects(properties, key):
            rows = []
            for name in sorted((name for name in properties if name == key or name.startswith(key + '[')), key=lambda name: (len(name), name)):
                value = properties[name]
                for entry in value if isinstance(value, list) else [value]:
                    effect = package(((entry or {}).get('Effect') or {}).get('EffectType'))
                    if effect and effect not in rows: rows.append(effect)
            return rows
        result = {}
        for state, kind, key, prefer in (('equip', 'ReadyingStateComponent', 'ReadyingEffects', 'ReadyingState_GEN_VARIABLE'),
                                         ('fire', 'FiringStateComponent', 'StateEffects', 'FiringState_GEN_VARIABLE'),
                                         ('reload', 'ReloadStateComponent', 'StateEffects', 'ReloadState_GEN_VARIABLE')):
            for owner in self.classes.chain(class_name):
                rows = [row for row in self.classes.objects(owner) if row.get('Type') == kind and effects(row.get('Properties') or {}, key)]
                rows.sort(key=lambda row: row['Name'] != prefer)
                if rows: result[state] = effects(rows[0]['Properties'], key); break
        return result

    def zoom(self, class_name):
        """{'zoom_levels': [{'world_fov', 'first_person_fov'}], 'scope_from'} from a weapon's zoom component, nearest class first; {} for a
        weapon that cannot aim. scope_from (0 to 1) is how far the zoom has come when the picture of a scope takes the weapon's place."""
        layers = self.classes.named(class_name, 'ZoomMultiplier_GEN_VARIABLE'); number = lambda value: isinstance(value, (int, float)) and not isinstance(value, bool)
        steps = next((layer['ZoomLevelInfo'] for layer in layers if layer.get('ZoomLevelInfo')), None) or []
        if not steps or not all(isinstance(step, dict) and number(step.get('Multiplier')) and 1 <= step['Multiplier'] <= 50 for step in steps): return {}
        found = {'zoom_levels': [dict(world_fov=HIP_FOV / step['Multiplier'], **({'first_person_fov': float(step['Fov1P'])} if number(step.get('Fov1P')) and step['Fov1P'] > 1 and not step.get('bUseDefaultFov1P') else {})) for step in steps]}
        if SCOPED in self.classes.chain(class_name):
            share = next((settings['CosmeticZoomInTriggerPercent'] for settings in (layer.get('ZoomTransitionSettings') or {} for layer in layers) if number(settings.get('CosmeticZoomInTriggerPercent'))), None)
            if share is not None and 0 < share <= 1: found['scope_from'] = float(share)
        return found

    def gun_socket(self, socket_name):
        """(bone, translation_ue_cm, rotation_ue_quat, scale) for a named socket on GN_Core_Skeleton, or None."""
        if not socket_name: return None
        for row in self.clips['gun'].skeleton.get('Sockets') or []:
            if (row.get('Name') or '').lower() == socket_name.lower() and row.get('Bone'):
                return (row['Bone'], list(row.get('RelativeLocationUECm') or [0, 0, 0]),
                        rotator_quaternion(row.get('RelativeRotationUEDeg') or {}), list(row.get('RelativeScale') or [1, 1, 1]))
        return None

    def mesh_root_for(self, part, preferred=None):
        """The export root holding `part`'s glTF, preferring the weapon's own mesh export folder."""
        if not part: return None
        candidates = []
        if preferred is not None: candidates.append(preferred)
        for root in (*self.meshes.values(), *self.asset_roots, self.run / 'silencer', self.run / 'sight'):
            if root not in candidates and root.is_dir(): candidates.append(root)
        suffix = Path('export') / (CONTENT + part + '.glb')
        return next((root for root in candidates if (root / suffix).is_file()), None)

    def silencer_attachment(self, name, code, class_name, row, root, parts, nodes):
        """Silencer_1P attachment record for weapons that declare Silencer_1P_GEN_VARIABLE, or for Luger (Ghost) via
        ForcedAttachments / exported silencer mesh. Returns None when no silencer mesh was exported."""
        layers = self.classes.named(class_name, 'Silencer_1P_GEN_VARIABLE')
        part = next((package(layer.get('StaticMesh') or layer.get('SkeletalMesh')) for layer in layers if layer.get('StaticMesh') or layer.get('SkeletalMesh')), None) if layers and (layers[0].get('StaticMesh') or layers[0].get('SkeletalMesh')) else None
        if part is not None:
            part_root = self.mesh_root_for(part, root)
            socket = (nodes.get('Silencer_1P') or {}).get('AttachToName') or 'MuzzlePoint'
            if not self.check('silencer_mesh_exported', part_root is not None, f'{name}: {part}'): return None
            value = lambda key, default: next((layer[key] for layer in layers if key in layer), default)
            location, scale = value('RelativeLocation', {}), value('RelativeScale3D', {})
            sock = self.gun_socket(socket)
            socket_bone = sock[0] if sock else ('Muzzle' if socket == 'MuzzlePoint' else None)
            extra = {'socket_bone': socket_bone} if socket_bone and socket_bone != socket else {}
            return dict(socket=socket, **extra, component='Silencer_1P_GEN_VARIABLE', mount='component',
                        socket_status='the weapon class places this silencer on this socket',
                        translation_ue_cm=[location.get(key, 0) for key in ('X', 'Y', 'Z')], rotation_ue_quat=rotator_quaternion(value('RelativeRotation', {})),
                        scale=[scale.get(key, 1) for key in ('X', 'Y', 'Z')], **self.rig(part_root, part, 'attachments/' + part.rsplit('/', 1)[-1] + '.glb'))
        if code != 'Luger': return None
        # Luger (Ghost): ForcedAttachments -> Attachment_Luger_Silencer_PrimaryAsset -> Attachment_Base_Muzzle_Silencer -> 1p Mesh,
        # else an exported silencer part in Luger's parts or the shared S0 silencer path.
        lookup = Classes([*self.asset_roots, *(folder for folder in (self.run / 'silencer', self.run / 'sight') if folder.is_dir())])
        socket, scale_vec, part = 'MuzzlePoint', None, None
        for cls_path in row.get('classes') or []:
            props = (self.classes.default_object(cls_path[:-len('.uasset')]) or {}).get('Properties') or {}
            for ref in props.get('ForcedAttachments') or []:
                rec_pkg = package(ref)
                att_pkg = package(((lookup.default_object(rec_pkg) or {}).get('Properties') or {}).get('Attachment')) if rec_pkg else None
                if not att_pkg: continue
                merged = {}
                for owner in reversed(lookup.chain(att_pkg)): merged.update((lookup.default_object(owner) or {}).get('Properties') or {})
                mesh_pkg = package(merged.get('1p Mesh') or merged.get('3p Mesh'))
                if mesh_pkg and 'silencer' in (att_pkg + '/' + mesh_pkg).lower():
                    part = mesh_pkg; socket = merged.get('SocketName') or 'MuzzlePoint'
                    size = merged.get('Scale') or {}
                    scale_vec = [size.get(key, 1) for key in ('X', 'Y', 'Z')]
                    break
            if part: break
        if part is None:
            part = next((p for p in sorted(parts) if re.search(r'_Silencer_S0_(?:Staticmesh|Skelmesh)\Z', p.rsplit('/', 1)[-1], re.I)), None)
        part_root = self.mesh_root_for(part, root) if part else None
        if part_root is None:
            for default_part in DEFAULT_SILENCERS:
                if (found_root := self.mesh_root_for(default_part, root)) is not None:
                    part, part_root = default_part, found_root; break
        if part is None or part_root is None: return None
        sock = self.gun_socket(socket)
        socket_bone = sock[0] if sock else ('Muzzle' if socket == 'MuzzlePoint' else None)
        extra = {'socket_bone': socket_bone} if socket_bone and socket_bone != socket else {}
        return dict(socket=socket, **extra, component='Silencer_1P_GEN_VARIABLE', mount='component',
                    socket_status='default Ghost silencer attachment on the muzzle socket',
                    translation_ue_cm=sock[1] if sock else [0, 0, 0], rotation_ue_quat=sock[2] if sock else [0.0, 0.0, 0.0, 1.0],
                    scale=scale_vec if scale_vec is not None else (sock[3] if sock else [1, 1, 1]),
                    **self.rig(part_root, part, 'attachments/' + part.rsplit('/', 1)[-1] + '.glb'))

    def recoil_profile(self, code, class_name):
        """Extracts native mvm-pov-recoil-profiles-1 row from AnimPunchTuning / GunRecoveryTimeInSeconds / CameraTuning, or None."""
        firing_layers = self.classes.named(class_name, 'FiringState_GEN_VARIABLE')
        stab_layers = self.classes.named(class_name, 'Stability_GEN_VARIABLE')
        vis_layers = self.classes.named(class_name, 'StabilityVisualization_GEN_VARIABLE')
        punch_tuning = {}
        for layer in reversed(firing_layers):
            if isinstance(layer.get('AnimPunchTuning'), dict): punch_tuning.update(layer['AnimPunchTuning'])
        recovery = next((float(layer['GunRecoveryTimeInSeconds']) for layer in stab_layers if number(layer.get('GunRecoveryTimeInSeconds'))), None)
        camera_tuning, pop_tuning = {}, {}
        for layer in reversed(vis_layers):
            ct = layer.get('CameraTuning')
            if not isinstance(ct, dict): continue
            camera_tuning.update({k: v for k, v in ct.items() if k != 'CameraPopTuning'})
            if isinstance(ct.get('CameraPopTuning'), dict): pop_tuning.update(ct['CameraPopTuning'])
        if not punch_tuning and recovery is None and not camera_tuning and not pop_tuning: return None
        def curve_keys(curve):
            keys = ((curve or {}).get('EditorCurveData') or {}).get('Keys') if isinstance(curve, dict) else None
            if not isinstance(keys, list): return []
            return [{'time': float(k.get('Time', 0.0)), 'value': float(k.get('Value', 0.0)), 'interp': str(k.get('InterpMode') or ''),
                     'arrive_tangent': float(k.get('ArriveTangent', 0.0)), 'leave_tangent': float(k.get('LeaveTangent', 0.0))}
                    for k in keys if isinstance(k, dict)]
        def ext_curve(curve):
            ext = (curve or {}).get('ExternalCurve') if isinstance(curve, dict) else None
            return ext if isinstance(ext, dict) and ext.get('ObjectPath') else None
        num = lambda mapping, *keys: next((float(mapping[k]) for k in keys if number(mapping.get(k))), None)
        return {'weapon': code, 'native_class': class_name.rsplit('/', 1)[-1],
                'punch': num(punch_tuning, 'Punch'), 'height': num(punch_tuning, 'Height'), 'rotation': num(punch_tuning, 'Rotation'),
                'ads_punch': num(punch_tuning, 'ADSPunch', 'AdsPunch'), 'recovery_seconds': recovery,
                'pitch_min_pop': num(pop_tuning, 'PitchMinPop'), 'pitch_max_pop': num(pop_tuning, 'PitchMaxPop'), 'yaw_max_pop': num(pop_tuning, 'YawMaxPop'),
                'pitch_pop_curve': curve_keys(pop_tuning.get('PitchPopCurve')), 'yaw_pop_curve': curve_keys(pop_tuning.get('YawPopCurve')),
                'pitch_pop_external_curve': ext_curve(pop_tuning.get('PitchPopCurve')), 'yaw_pop_external_curve': ext_curve(pop_tuning.get('YawPopCurve')),
                'camera_follow_tuning': camera_tuning.get('CameraFollowTuning') if isinstance(camera_tuning.get('CameraFollowTuning'), dict) else None,
                'ads_camera_pop_tuning': camera_tuning.get('AdsCameraPopTuning') if isinstance(camera_tuning.get('AdsCameraPopTuning'), dict) else None,
                'ads_animation_enabled': camera_tuning.get('bAdsAnimationEnabled') if isinstance(camera_tuning.get('bAdsAnimationEnabled'), bool) else None}

    def weapon(self, name, row):
        code = CODES.get(name, name); mesh = row['mesh'][:-len('.uasset')]; root = self.meshes.get(name)
        if not self.check('weapon_mesh_exported', root is not None and (root / 'export' / (CONTENT + mesh + '.glb')).is_file(), name): return None, None
        candidates = [path[:-len('.uasset')] for path in row['classes'] if 'CharacterAnims1P' in ((self.classes.default_object(path[:-len('.uasset')]) or {}).get('Properties') or {})]
        if not self.check('one_weapon_class_with_animation_slots', len(candidates) == 1, name): return None, None
        class_name = candidates[0]
        record = dict(code=code, class_path='/Game/' + class_name, **self.rig(root, mesh, f'weapons/{code}.glb')); record['attachments'] = []  # class_path: how a replay names a gun on the ground
        record.update(self.zoom(class_name))
        self.check('weapon_has_a_textured_material', bool(record['materials']), name)
        for card in row.get('scope_pictures') or []:
            if picture := self.scope_picture(root, card[:-len('.uasset')], f'attachments/{code}-scope', [Path(path).stem for path in row.get('scope_materials') or []]): record['scope_picture'] = picture
        parts = {path[:-len('.uasset')] for path in row['parts']}; static_magazine = False
        nodes = {(node.get('Properties') or {}).get('InternalVariableName'): node['Properties'] for owner in self.classes.chain(class_name) for node in self.classes.objects(owner) if node.get('Type') == 'SCS_Node'}
        for component in ('Magazine_1P', 'SecondaryMagazine_1P'):
            layers = self.classes.named(class_name, component + '_GEN_VARIABLE')
            part = next((package(layer['StaticMesh']) for layer in layers if layer.get('StaticMesh')), None) if layers and layers[0].get('StaticMesh') else None
            if part is None: continue
            if not self.check('magazine_mesh_exported', part in parts and component in nodes and nodes[component].get('AttachToName'), f'{name}: {part}'): continue
            value = lambda key, default: next((layer[key] for layer in layers if key in layer), default)
            location, scale = value('RelativeLocation', {}), value('RelativeScale3D', {})
            static_magazine = True
            record['attachments'].append(dict(socket=nodes[component]['AttachToName'], component=component + '_GEN_VARIABLE', mount='component', socket_status='the shared weapon class places this component on this socket',
                                              translation_ue_cm=[location.get(key, 0) for key in ('X', 'Y', 'Z')], rotation_ue_quat=rotator_quaternion(value('RelativeRotation', {})),
                                              scale=[scale.get(key, 1) for key in ('X', 'Y', 'Z')], **self.rig(root, part, 'attachments/' + part.rsplit('/', 1)[-1] + '.glb')))
        if silencer := self.silencer_attachment(name, code, class_name, row, root, parts, nodes):
            record['attachments'].append(silencer)
        for part in sorted(parts):
            leaf = part.rsplit('/', 1)[-1]
            if re.search(r'_SniperScope_S0_Skelmesh\Z', leaf, re.I): socket, bone = 'Reflex', 'ScopeRoot'
            elif re.search(r'_Magazine_S0_Skelmesh\Z', leaf, re.I) and not static_magazine: socket, bone = 'Magazine_Main', 'Magazine_Attachment'
            else: continue
            record['attachments'].append(dict(socket=socket, root_bone=bone, socket_status='placed by the part\'s name; the class names no component for it', **self.rig(root, part, 'attachments/' + leaf + '.glb')))

        arms, gun = self.clips['arms'], self.clips['gun']
        slots = self.classes.slots(class_name, 'CharacterAnims1P'); alternate = self.classes.slots(class_name, 'CharacterAnimsAltmode1P'); gun_slots = self.classes.slots(class_name, 'GunAnims1P')
        binding = {'class': class_name, 'class_chain': self.classes.chain(class_name), 'character_slots': slots, 'character_alternate_slots': alternate, 'gun_slots': gun_slots, 'states': {}}
        def bind(target, state, key, basis, slot=None):
            if key is None: return False
            self.alias(code, target, state, key, slot)
            binding['states'].setdefault(target, {})[state + (':' + slot if slot else '')] = {'clip': key, 'basis': basis}
            return True
        idle = arms.sequence(slots.get('IdleBaseAnimSlot1P'))
        self.check('arms_idle_pose_bound', bind('arms', 'idle', idle, 'class slot IdleBaseAnimSlot1P'), name)
        bind('arms', 'move', arms.sequence(slots.get('RunAnimSlot1P')), 'class slot RunAnimSlot1P')
        for slot in MOVE_SLOTS: bind('arms', 'move', arms.sequence(slots.get(slot)), 'class slot ' + slot, slot)
        bind('arms', 'idle_loop', arms.sequence(slots.get('IdleAdditiveAnimSlot1P')), 'class slot IdleAdditiveAnimSlot1P')
        bind('arms', 'ads_idle', arms.sequence(alternate.get('IdleBaseAnimSlot1P')), 'class alternate-mode slot IdleBaseAnimSlot1P')
        effects = self.state_effects(class_name); binding['state_effects'] = effects
        prefix = {'arms': idle[:-len('IdlePose')] if idle and idle.endswith('IdlePose') else None}
        gun_idle = gun.sequence(gun_slots.get('IdleAnimSlotGun1P')); basis = 'class slot IdleAnimSlotGun1P'; gun_loop = None
        folder = (row['folder'] + '/S0/1P/Anims/').lower()
        named = sorted(key for lower, key in gun.by_lower.items() if lower.startswith(folder) and re.search(r'/gn_core_[^/]*_idlepose\Z', lower))
        # The app rests the weapon on its idle pose. A longer clip in the idle slot is the idle loop; the pose is then the one in the folder.
        if named and (gun_idle is None or gun.document(gun_idle)['NumFrames'] > 2):
            gun_loop, gun_idle, basis = gun_idle, named[0], 'the idle pose in the weapon\'s own folder'
        prefix['gun'] = gun_idle[:-len('IdlePose')] if gun_idle and gun_idle.endswith('IdlePose') else None
        for state in ('equip', 'fire', 'reload'):
            played = {}
            for effect in effects.get(state, []):
                for target, sequence in self.effect_clips(effect).items(): played.setdefault(target, (sequence, 'class effect ' + effect.rsplit('/', 1)[-1]))
            for target, store in self.clips.items():
                if target not in played and prefix[target]:
                    named = next((prefix[target] + suffix for suffix in STATE_NAMES[state] if prefix[target] + suffix in store.records), None)
                    if named: played[target] = (named, 'named beside the idle pose; the class names no effect clip')
                if target in played: bind(target, state, played[target][0], played[target][1])
            # The weapon's own third-person clip for the state (the magazine leaving and returning in a reload, a bolt, a pump):
            # the effect's 3P_Animation, else the clip of that name in the weapon's third-person folder.
            outside = next(((sequence, 'class effect ' + effect.rsplit('/', 1)[-1] + ' (third person)') for effect in effects.get(state, [])
                            for sequence in [self.effect_clips(effect, '3P_Animation').get('gun')] if sequence), None)
            if outside is None:
                beside = (row['folder'] + '/S0/3P/Anims/').lower()
                named = sorted(key for lower, key in gun.by_lower.items() if lower.startswith(beside)
                               and re.search(r'/gn(tp)?_core_[^/]*_s0_(' + '|'.join(STATE_NAMES[state]).lower() + r')\Z', lower))
                if named: outside = (named[0], 'named for the state in the weapon\'s third-person folder; the class names no effect clip')
            if outside: bind('gun', 'tp_' + state, outside[0], outside[1])
        fire = binding['states'].get('gun', {}).get('fire', {}).get('clip')
        if gun_idle: bind('gun', 'idle', gun_idle, basis)
        elif fire:
            self.alias(code, 'gun', 'idle', fire, first_frame=True); binding['states'].setdefault('gun', {})['idle'] = {'clip': fire, 'basis': 'first frame of the fire clip; the weapon has no idle pose'}
        else:  # a rigid weapon (the default melee): it follows the hand in its mesh's reference pose
            info = load(root / 'info' / (CONTENT + mesh + '.mesh-info.json')); offset = len(self.blob)
            for bone in info['Bones']: self.blob += struct.pack('<10f', *(bone['RotationUEQuat'] + bone['TranslationUECm'] + bone['Scale3D']))
            count = len(info['Bones'])
            self.rows.append({'name': mesh.rsplit('/', 1)[-1] + '_BindPose', 'target': 'gun', 'weapon': code, 'state': 'idle', 'byte_offset': offset, 'frames': 1, 'length': 0.0, 'rate': 0.0,
                              'bones': [bone['Name'] for bone in info['Bones']], 'keyed': '1' * count, 'reliable': '1' * count, 'additive': False, 'reference': None, 'reference_frame': 0,
                              'fallback': 'mesh reference pose'})
            binding['states'].setdefault('gun', {})['idle'] = {'clip': None, 'basis': 'mesh reference pose; the weapon has no clip on the weapons\' skeleton'}
        bind('gun', 'idle_loop', gun_loop, 'class idle slot of the weapon (additive)')
        for slot in GUN_MOVE_SLOTS: bind('gun', 'move', gun.sequence(gun_slots.get(slot)), 'class slot ' + slot, slot)
        return record, binding

    def build(self):
        self.out.mkdir(parents=True)
        manifest = {'schema': 'mvm-pov-rigs-1', 'agents': [], 'weapons': [], 'clips': self.rows,
                    'scope': 'Default weapons from one installation. Clips are chosen from each weapon\'s own class; when a clip starts and how clips blend is inferred by the app.',
                    'units': 'Animation: UE local centimetres, left-handed Z-up, quaternion X,Y,Z,W. Rigs: glTF metres Y-up.'}
        bindings = {'schema': 'mvm-pov-state-bindings-1', 'weapons': {}}
        recoil_profiles = []
        for name in sorted(self.weapons):
            record, binding = self.weapon(name, self.weapons[name])
            if record:
                manifest['weapons'].append(record); bindings['weapons'][record['code']] = binding
                if profile := self.recoil_profile(record['code'], binding['class']): recoil_profiles.append(profile)
        for row in self.rows:
            self.check('clip_block_inside_binary', row['byte_offset'] >= 16 and row['byte_offset'] % 4 == 0 and row['byte_offset'] + row['frames'] * len(row['bones']) * FLOATS * 4 <= len(self.blob), row['name'])
        self.check('library_has_weapons_and_clips', bool(manifest['weapons']) and bool(self.rows), 'library')
        def write(relative, data):
            (self.out / relative).write_bytes(data); return {'file': relative, 'sha256': hashlib.sha256(data).hexdigest()}
        dump = lambda document: (json.dumps(document, indent=1) + '\n').encode('utf-8')
        manifest['bindings'] = write('state-bindings.json', dump(bindings))
        if recoil_profiles:
            manifest['recoil_profiles'] = write('pov-recoil-profiles.json', dump({'schema': 'mvm-pov-recoil-profiles-1', 'profiles': recoil_profiles}))
        manifest['animation_binary'] = dict(write('pov-animations.bin', bytes(self.blob)), bytes=len(self.blob))
        if str(Path(__file__).resolve().parent) not in sys.path: sys.path.insert(0, str(Path(__file__).resolve().parent))  # an embedded Python does not add a script's own folder
        import stage_sight
        shown, left_out = stage_sight.stage(self.run, self.out / 'sights', self.weapons, self.classes) if (self.run / 'jobs' / 'sight.json').is_file() else ([], 'this run did not ask for it')
        manifest['sources'] = self.sources; manifest['stager_sha256'] = sha(Path(__file__))
        failed = sorted(name for name, (total, passed) in self.totals.items() if passed != total)
        summary = {'weapons': len(manifest['weapons']), 'clips': len(self.rows), 'sequences': len(self.packed), 'animation_bytes': len(self.blob),
                   'attachments': sum(len(weapon['attachments']) for weapon in manifest['weapons'])}
        summary['weapons_with_sight'] = len(shown)
        write('pov-validation.json', dump({'schema': 'mvm-pov-validation-1', 'passed': not failed, 'summary': summary, 'sight': {'weapons': shown, 'left_out': left_out},
                                           'checks': {name: {'checked': total, 'passed': passed} for name, (total, passed) in sorted(self.totals.items())}, 'problems': self.problems}))
        if not failed: write('pov-manifest.json', dump(manifest))
        return failed, summary


def main(argv=None):
    arguments = sys.argv[1:] if argv is None else argv
    if len(arguments) != 2: raise SystemExit(__doc__)
    try: failed, summary = Stage(arguments[0], arguments[1]).build()
    except (ValueError, FileExistsError, FileNotFoundError) as error: raise SystemExit(str(error))
    print(json.dumps(dict(summary, failed_checks=failed)))
    return 1 if failed else 0


if __name__ == '__main__':
    sys.exit(main())
