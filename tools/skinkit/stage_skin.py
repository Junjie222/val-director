"""Skin kit, last step: puts one skin's exported files into the folder the app reads. Standard library only; reads no game files.

<cosmetics>/<key>/ holds
  skin.json              (mvm-prepared-skin-1) what it is, the names the game shows, the parts left out with the reason, and every file
                         with its size and SHA-256; written last, so a folder without it is not finished
  cosmetic-manifest.json (mvm-cosmetic-rigs-1, one variant) first-person rig, the shared weapon rig under it, third-person model, magazines,
                         scope, every material with the game's own parameters and textures
  skin-clips.json        (mvm-prepared-clips-1) which clip each state plays on which rig, and the clips
  sight-manifest.json    (mvm-pov-sights-1) only for a skin with its own zoom sight
  library/               meshes, textures, material definitions and clip frames, each named by its SHA-256
Files that several skins share are one file on the disk (hard links to <cosmetics>/library/) where the drive can do that.

A mesh whose materials share a name is written with one name per slot; its geometry is not touched. A montage becomes a cut of its
sequence: the same frames with the start, length and speed the montage gives them. The files are game-derived data for this PC only."""
import hashlib, json, math, os, re, shutil, struct, sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
if str(HERE) not in sys.path: sys.path.insert(0, str(HERE))
import skinkit
from skinkit import kit, leaf
import stage_sight

SCHEMA, KIT = 'mvm-prepared-skin-1', 2  # the same number as PreparedCosmetics.Kit in the app; raise both when older skins have to be made again
CONTENT = kit.CONTENT
BASES = ('Albedo', 'Diffuse', 'BaseColor', 'Base Color', 'PM_Diffuse')


def clip_prefix(skeleton): return 'clips-' + re.sub(r'[^A-Za-z0-9]', '', leaf(skeleton))[:32] + '-' + hashlib.sha256(skeleton.lower().encode('utf-8')).hexdigest()[:6] + '-'


def drawn(sections, counts):
    """The material slot of each exported part, or None. Parts keep the order of the mesh's sections; the export leaves out triangles without an area, so a part can be a little smaller, and a section of nothing else is not there."""
    slots, rest = [], iter(sections)
    for count in counts:
        slot = next((slot for slot, triangles in rest if 0 < count <= 3 * triangles and count >= 2.7 * triangles), None)
        if slot is None: return None
        slots.append(slot)
    return slots if all(triangles <= 4 or slot in slots for slot, triangles in sections) else None


def ready(folder, version):
    """True when a finished skin of this game version and this kit is in the folder, with every file at its size."""
    try: record = json.loads((Path(folder) / 'skin.json').read_text(encoding='utf-8'))
    except (OSError, ValueError): return False
    if record.get('schema') != SCHEMA or record.get('kit') != KIT or record.get('game_version') != version: return False
    return all((Path(folder) / row['path']).is_file() and (Path(folder) / row['path']).stat().st_size == row['bytes'] for row in record['files'])


class Packer(kit.Stage):
    """The frame checks of the first-person kit (keyed and reliable bones, additive references), for one clip at a time."""
    def __init__(self, roots):
        self.totals, self.problems, self.packed, self.blob = {}, [], {}, bytearray(); self.clips = {root.name: kit.Clips(root) for root in roots}

    def take(self, name):
        """(record, raw frames) of a sequence from the export that holds it, or None. The record's `reference` is (record, frames) too."""
        for root, clips in self.clips.items():
            key = clips.by_lower.get(name.lower())
            if key is None: continue
            self.blob, self.packed = bytearray(), {}; record = self.pack(root, key)
            if record is None: return None
            cut = lambda row: bytes(self.blob[row['byte_offset']:row['byte_offset'] + row['frames'] * len(row['bones']) * kit.FLOATS * 4])
            reference = self.packed.get((root, record['_reference'])) if record['_reference'] else None
            return record, cut(record), (reference, cut(reference)) if reference else None
        return None


class Store:
    """Everything exported for this run, found by package, and the library the skins share."""
    def __init__(self, asset_roots, clip_roots, library, lost):
        self.assets, self.clip_roots, self.library = list(asset_roots), list(clip_roots), Path(library); self.lost = {name.lower(): reason for name, reason in lost.items()}
        self.found, self.digests, self.packers, self.taken, self.texts = {}, {}, {}, {}, {}

    def file(self, name, ending, folder='export'):
        key = (name.lower(), ending, folder)
        if key not in self.found: self.found[key] = next((path for root in self.assets for path in [root / folder / (CONTENT + name + ending)] if path.is_file()), None)
        return self.found[key]

    def why(self, name): return self.lost.get(name.lower()) or 'the export did not write it'

    def objects(self, name):
        """The metadata of an exported package's objects."""
        head, _, last = name.rpartition('/'); pattern = re.compile(re.escape(last) + r'--\d{4}--.*\.json\Z', re.I)
        for root in self.assets:
            folder = root / 'metadata' / (CONTENT + head)
            rows = sorted(path for path in folder.iterdir() if pattern.match(path.name)) if folder.is_dir() else []
            if rows: return [kit.load(path) for path in rows]
        return []

    def base(self, name):
        """The material a material takes what it does not set itself from: a package when that is another instance, '' when it is a master, None when its record is not here."""
        path = self.file(name, '.properties.json', 'materials')
        if path is None: return None
        parent = (kit.load(path).get('Properties') or {}).get('Parent') or {}
        return kit.package(parent) or '' if str(parent.get('ObjectName')).startswith('MaterialInstance') else ''

    def bases(self, name):
        """Those materials from the nearest to the farthest."""
        rows, seen = [], {name.lower()}
        while (name := self.base(name)) and name.lower() not in seen: seen.add(name.lower()); rows.append(name)
        return rows

    def slots(self, mesh):
        """(default material of each slot, slot of each drawn section with its triangle count) from the mesh's own record."""
        row = next((row for row in self.objects(mesh) if row.get('Type') in ('SkeletalMesh', 'StaticMesh')), None)
        if row is None: raise ValueError(f'{leaf(mesh)} has no mesh record')
        static = row['Type'] == 'StaticMesh'
        materials = [entry.get('MaterialInterface') for entry in (row.get('Properties') or {}).get('StaticMaterials') or []] if static else [entry.get('Material') for entry in row.get('SkeletalMaterials') or []]
        lods = (row.get('RenderData') or {}).get('LODs') if static else row.get('LODModels')
        sections = [(section['MaterialIndex'], section['NumTriangles']) for section in (lods or [{}])[0].get('Sections') or [] if section.get('NumTriangles') and not section.get('bDisabled')]
        return [kit.package(entry) for entry in materials], sections

    def packer(self, skeleton):
        prefix = clip_prefix(skeleton)
        if prefix not in self.packers: self.packers[prefix] = Packer([root for root in self.clip_roots if root.name.startswith(prefix)])
        return self.packers[prefix]

    def sequence(self, skeleton, name):
        key = (skeleton.lower(), name.lower())
        if key not in self.taken: self.taken[key] = self.packer(skeleton).take(name)
        return self.taken[key]


class Folder:
    """One skin's folder: files by content, linked to the shared library."""
    def __init__(self, store, path):
        self.store, self.path, self.files = store, Path(path), {}
        if self.path.exists(): raise ValueError(f'{self.path} already exists')
        (self.path / 'library').mkdir(parents=True)

    def put(self, source, ending):
        """Files a copy of a path, or bytes, and returns its descriptor."""
        data = source if isinstance(source, (bytes, bytearray)) else None; known = None if data is not None else self.store.digests.get(source)
        digest = known or (hashlib.sha256(data).hexdigest() if data is not None else kit.sha(source))
        if data is None: self.store.digests[source] = digest
        name = f'library/{digest}.{ending}'
        if name in self.files: return {'file': name, 'sha256': digest}
        shared, target = self.store.library / f'{digest}.{ending}', self.path / name
        def write(path):
            path.parent.mkdir(parents=True, exist_ok=True); partial = path.with_name(path.name + '.partial')
            if data is not None: partial.write_bytes(data)
            else: shutil.copyfile(source, partial)
            os.replace(partial, path)
        try:
            if not shared.is_file(): write(shared)
            os.link(shared, target)
        except OSError: write(target)
        self.files[name] = {'path': name, 'bytes': target.stat().st_size, 'sha256': digest}
        return {'file': name, 'sha256': digest}

    def write(self, name, document):
        data = (json.dumps(document, indent=1, ensure_ascii=False) + '\n').encode('utf-8'); (self.path / name).write_bytes(data)
        self.files[name] = {'path': name, 'bytes': len(data), 'sha256': hashlib.sha256(data).hexdigest()}; return self.files[name]


def glb_parts(path):
    data = Path(path).read_bytes()
    if data[:4] != b'glTF' or struct.unpack_from('<I', data, 4)[0] != 2: raise ValueError(f'{Path(path).name} is not a binary glTF 2 file')
    size = struct.unpack_from('<I', data, 12)[0]; return json.loads(data[20:20 + size]), data[20 + size:]


def glb_bytes(document, rest):
    text = json.dumps(document, separators=(',', ':')).encode('utf-8'); text += b' ' * (-len(text) % 4)
    return struct.pack('<4sII', b'glTF', 2, 12 + 8 + len(text) + len(rest)) + struct.pack('<I4s', len(text), b'JSON') + text + rest


class Skin:
    def __init__(self, plan, store, path): self.plan, self.store, self.folder, self.left_out, self.definitions = plan, store, Folder(store, path), list(plan['left_out']), {}

    def left(self, part, reason):
        row = {'part': part, 'reason': reason}
        if row not in self.left_out: self.left_out.append(row)

    # ---- meshes and materials ------------------------------------------------------------------------------------------------
    def definition(self, source, path):
        """A material's own settings on top of those of the instances it is made from, as the game reads them. The export only writes the material's own."""
        rows = [kit.load(path)]
        for name in self.store.bases(source):
            base = self.store.file(name, '.json')
            if base is None: self.left(f'the base {leaf(name)} of material {leaf(source)}', self.store.why(name)); continue
            rows.append(kit.load(base))
        return merged(rows)

    def material(self, source, name, slot, double):
        """The app's record of one material: the game's parameters and every texture it names. None (and a line in left_out) when it was not exported."""
        path = self.store.file(source, '.json')
        if path is None: self.left(f'material {leaf(source)}', self.store.why(source)); return None
        if source.lower() not in self.definitions:
            definition, own = self.definition(source, path); textures = {}
            for role, reference in (definition.get('Textures') or {}).items():
                picture = self.store.file(kit.package(reference), '.png') if kit.package(reference) else None
                if picture is None: continue
                textures[role] = self.folder.put(picture, 'png')
                if role.startswith('MRS') and 'MRS' not in textures: textures['MRS'] = textures[role]
            if not textures and definition.get('Textures'): self.left(f'textures of {leaf(source)}', 'the export did not write them')
            record = {'source_material': '/Game/' + source, 'material_definition': self.folder.put(path if own else (json.dumps(definition, indent=1, ensure_ascii=False) + '\n').encode('utf-8'), 'json'), 'native_parameters': definition.get('Parameters') or {}, 'textures': textures}
            for field, roles in (('base_color', BASES), ('normal', ('Normal', 'PM_Normals')), ('specular_masks', ('MRS', 'PM_SpecularMasks')), ('emissive_mask', ('AEM', 'PM_Emissive'))):
                if role := next((role for role in roles if role in textures), None): record[field] = textures[role]
            self.definitions[source.lower()] = record
        record = self.definitions[source.lower()]; overrides = ((record['native_parameters'].get('Properties') or {}).get('BasePropertyOverrides')) or {}
        return dict(record, name=name, double_sided=bool(double or overrides.get('TwoSided') or overrides.get('bTwoSided')), slot_indices=[slot])

    def rig(self, mesh, overrides, what):
        """One exported mesh as a manifest rig: a glTF with one material name per slot, and the material that is shown in each."""
        source = self.store.file(mesh, '.glb')
        if source is None: raise ValueError(f'{what} ({leaf(mesh)}): {self.store.why(mesh)}')
        document, rest = glb_parts(source); defaults, sections = self.store.slots(mesh); own = document.get('materials') or []
        primitives = [primitive for entry in document.get('meshes') or [] for primitive in entry['primitives']]; accessors = document.get('accessors') or []
        slots = drawn(sections, [accessors[primitive['indices']]['count'] for primitive in primitives])
        if slots is None: raise ValueError(f'{what} ({leaf(mesh)}): its parts do not match its material slots')
        used, materials, names, records = [], {}, set(), []
        for slot, primitive in zip(slots, primitives):
            if slot not in materials:
                shown = overrides[slot] if slot < len(overrides) and overrides[slot] else defaults[slot] if slot < len(defaults) else None
                name = leaf(shown) if shown else f'empty slot {slot}'
                if name in names: name = f'{name} slot {slot}'
                names.add(name); before = own[primitive['material']] if primitive.get('material') is not None and primitive['material'] < len(own) else {}
                materials[slot] = len(used); used.append(dict(before, name=name))
                if shown and (record := self.material(shown, name, slot, before.get('doubleSided'))): records.append(record)
            primitive['material'] = materials[slot]
        document['materials'] = used
        # The pictures are in the material records; a glTF that points at texture files beside itself would be refused.
        for key in ('textures', 'images', 'samplers'): document.pop(key, None)
        for entry in used:
            for key in ('normalTexture', 'occlusionTexture', 'emissiveTexture', 'extensions'): entry.pop(key, None)
            for key in ('baseColorTexture', 'metallicRoughnessTexture'): (entry.get('pbrMetallicRoughness') or {}).pop(key, None)
        record = {'rig': self.folder.put(glb_bytes(document, rest), 'glb'), 'source_package': CONTENT + mesh, 'materials': records}
        if info := self.store.file(mesh, '.mesh-info.json', 'info'): record.update(mesh_info=self.folder.put(info, 'json'), skeleton=kit.load(info).get('SkeletonPath'))
        return record

    def part(self, entry, what, **extra):
        """A rig for a part that may be missing: then it is named and None comes back."""
        if not entry or not entry.get('mesh'): return None
        try: return dict(extra, **self.rig(entry['mesh'], entry['overrides'], what))
        except (ValueError, KeyError, IndexError, TypeError, struct.error) as error: self.left(what, str(error) if isinstance(error, ValueError) else f'its file has an unknown form ({type(error).__name__})'); return None

    # ---- clips ---------------------------------------------------------------------------------------------------------------
    def clip(self, animation, target, state):
        """One manifest row for what a state plays on one rig: a cut of the sequence with the speed the montage and the effect give it."""
        rows = []
        for segment in animation['segments']:
            taken = self.store.sequence(animation['skeleton'], segment['sequence'])
            if taken is None: raise ValueError(self.store.why(segment['sequence']))
            rows.append((segment, *taken))
        if len(rows) > 1 and len({row[1]['additive'] for row in rows}) > 1: rows = [max(rows, key=lambda row: row[1]['length'])]
        segment, record, raw, reference = rows[0]; width = len(record['bones']) * kit.FLOATS * 4; speed = animation.get('component_rate', 1)
        row = {name: record[name] for name in ('bones', 'keyed', 'reliable', 'additive', 'additive_type', 'reference_frame', 'skeleton')}; row.update(target=target, weapon=self.plan['weapon_code'], state=state, source_path=record['source_path'])
        source_rate = record['rate'] or 1.0; end = segment['to'] if segment['to'] is not None else record['length']; begin = segment['from'] or 0; rate = segment['rate'] * speed
        if len(rows) == 1 and rate > 0 and segment.get('loops', 1) == 1:
            first = min(max(0, math.floor(begin * source_rate + 1e-6)), record['frames'] - 1); last = min(max(first, math.ceil(end * source_rate - 1e-6)), record['frames'] - 1)
            length = max(0.0, end - begin) / rate; frames = last - first + 1
            row.update(byte_offset=first * width, frames=frames, length=length if frames > 1 else 0.0, rate=source_rate * rate if frames > 1 else 0.0)
        else:  # several pieces, a repeat or a clip played backwards: the frames are laid out once, at the speed of the first piece
            base, pieces, total = (record['rate'] or 30.0) * abs(rate), [], 0.0
            for segment, record, raw, _ in rows:
                rate = segment['rate'] * speed; end = segment['to'] if segment['to'] is not None else record['length']; begin = segment['from'] or 0; seconds = (end - begin) / abs(rate) if rate else 0
                for _ in range(max(1, min(int(segment.get('loops', 1)), 64))): pieces.append((total, seconds, begin if rate > 0 else end, rate, record, raw)); total += seconds
            count = max(2, min(int(round(total * base)) + 1, 8192)); laid = bytearray()
            for index in range(count):
                time = index * total / (count - 1); start, seconds, begin, rate, record, raw = next((piece for piece in reversed(pieces) if time >= piece[0]), pieces[0])
                frame = min(max(0, round((begin + (time - start) * rate) * record['rate'])), record['frames'] - 1); laid += raw[frame * width:(frame + 1) * width]
            raw = bytes(laid); row.update(byte_offset=0, frames=count, length=total, rate=(count - 1) / total if total else 0.0)
            row['reliable'] = kit.bits(all(entry[1]['reliable'][i] == '1' for entry in rows) for i in range(len(row['bones']))); row['keyed'] = kit.bits(any(entry[1]['keyed'][i] == '1' for entry in rows) for i in range(len(row['bones'])))
        return row, raw, reference

    def frames(self, raw):
        put = self.folder.put(raw, 'f32'); return {'file': put['file'], 'sha256': put['sha256']}

    # ---- the zoom sight ------------------------------------------------------------------------------------------------------
    def lens(self, frame):
        """One lit part of the lens: its mesh with the material's two textures and the emitter's colour in one picture."""
        definition = self.store.file(frame['material'], '.json')
        if definition is None: raise ValueError(f'{leaf(frame["material"])}: {self.store.why(frame["material"])}')
        definition, _ = self.definition(frame['material'], definition); parameters = definition.get('Parameters') or {}; textures, scalars, colours = definition.get('Textures') or {}, parameters.get('Scalars') or {}, parameters.get('Colors') or {}; path = self.store.file(frame['mesh'], '.glb')
        def read(role):
            picture = self.store.file(kit.package(textures[role]), '.png') if role in textures else None
            if picture is None: raise ValueError('its lens was not exported')
            return stage_sight.read_png(picture.read_bytes())
        def colour(role): return [colours[role][key] for key in 'RGB']
        gradient = mask = 1, 1, b'\xff' * 4; power, tint, alpha, whole = 1, frame['colour'], frame['alpha'], False; only = {str(value).lower(): role for role, value in textures.items()}
        if path is None: raise ValueError('its lens was not exported')
        if 'Emissive_Base' in textures and 'Alpha_Base' in textures: gradient, mask, power = read('Emissive_Base'), read('Alpha_Base'), scalars.get('Alpha_Base_Power', 1)
        elif 'Alpha' in textures and 'BaseColor' in colours:  # a shape in one colour, or between two by a drifting noise: its mean
            mask, lit, dark = read('Alpha'), colour('BaseColor'), colour('SecondaryColor') if 'SecondaryColor' in colours and 'Noise' in textures else colour('BaseColor'); alpha *= scalars.get('Alpha - Mult', 1)
            noise = read('Noise')[2][::4] if 'Noise' in textures else b'\xff'; share = sum((value / 255) ** scalars.get('Noise - Power', 1) for value in noise) / len(noise); tint = [tone * (low + (high - low) * share) for tone, low, high in zip(tint, dark, lit)]
        elif len(only) == 1 and not colours: mask = read(next(iter(only.values())))  # a shape in the emitter's colour
        elif not textures and 'Emissive_Color' in colours: tint = [tone * value for tone, value in zip(tint, colour('Emissive_Color'))]
        elif (role := next((role for role in ('Mask', 'MainTex', 'Tex') if role in textures), None)) and (made := self.drawing(read, role, textures, scalars, colours)): mask, own, whole = made; tint = [tone * value for tone, value in zip(tint, own)]
        else: raise ValueError(f'the lens material {leaf(frame["material"])} is of an unknown kind')
        picture = self.folder.put(tinted(mask, tint, alpha) if whole else stage_sight.lens_texture(gradient, mask, power, tint, alpha), 'png'); document, rest = glb_parts(path)
        for entry in document.get('materials') or []:
            for key in ('normalTexture', 'occlusionTexture', 'emissiveTexture', 'extensions'): entry.pop(key, None)
            for key in ('baseColorTexture', 'metallicRoughnessTexture'): (entry.get('pbrMetallicRoughness') or {}).pop(key, None)
        for key in ('textures', 'images', 'samplers'): document.pop(key, None)
        return {'bone': stage_sight.LENS, 'rig': self.folder.put(glb_bytes(document, rest), 'glb'), **{key: frame[key] for key in ('offset_q', 'offset_t', 'local_q', 'local_t', 'local_s')},
                'materials': [stage_sight.unlit(row.get('name', ''), frame['material'], 2, base=picture) for row in document.get('materials') or []]}

    def drawing(self, read, role, textures, scalars, colours):
        """(picture, colour, True when the picture has colours of its own) of a lit part that is one drawing: bright lines on black, or lines cut out by transparency. None when it is neither."""
        picture = read(role); data = picture[2]; lit = next((name for name in ('Bright Color', 'HeightColor', 'Variant Color') if name in colours), None); own = [colours[lit][key] for key in 'RGB'] if lit else [1, 1, 1]
        if min(data[3::4]) < 250: return (picture, own, True) if not lit else None
        if data[0] > 8 or any(abs(red - green) > 8 for red, green in zip(data[::400], data[1::400])): return None
        if lit: return picture, own, False
        def row(name, first, last, strength): width, _, table = read(name); line = [table[x * 4:x * 4 + 3] for x in range(int(first * (width - 1)), int(last * (width - 1)) + 1)]; return picture, [sum(stage_sight.to_linear(value[k] / 255) for value in line) / len(line) * strength for k in range(3)], False
        if 'LUTs' in textures and 'LUT_Min' in scalars: return row('LUTs', scalars['LUT_Min'], scalars['LUT_Min'], scalars.get('LUT Intensity', 1))  # the colour at one place of the first look's row
        if 'Color_Mask' in textures: return row('Color_Mask', 0, 1, 1)  # colours that run along the lines: their mean
        return (picture, own, False) if len(set(textures.values())) == 1 else None

    def sight(self, entry):
        """Writes sight-manifest.json and its clips; ValueError when a part it cannot do without is missing."""
        rows, blob = [], bytearray(b'MVMPOV01' + struct.pack('<II', 1, 0))
        for state, animation in (('open', entry['open']), ('open_idle', entry.get('idle') or entry['open'])):
            row, raw, _ = self.clip(animation, 'sight', state)
            if row['additive']: raise ValueError('its opening animation is a kind the app does not play')
            width = len(row['bones']) * kit.FLOATS * 4; raw = raw[row['byte_offset']:row['byte_offset'] + row['frames'] * width]
            if state == 'open_idle' and not entry.get('idle'): raw = raw[-width:]; row.update(frames=1, length=0.0, rate=0.0)  # it stays as its opening leaves it
            rows.append(dict(row, name=animation['name'] + ('' if entry.get('idle') or state == 'open' else ' open'), weapon='Sight', byte_offset=len(blob), reference=None)); blob += raw
        rig = self.rig(entry['mesh'], entry['overrides'], 'zoom sight')
        for index, record in enumerate(rig['materials']):  # the lit marks have a colour and no texture
            glow = (record['native_parameters'].get('Colors') or {}).get('ColorA')
            if glow and not record['textures']: rig['materials'][index] = stage_sight.unlit(record['name'], record['source_material'].removeprefix('/Game/'), 0, colour=[glow[key] for key in 'RGB'])
        lens = []
        for frame in entry['lens']:
            try: lens.append(self.lens(frame))
            except (ValueError, KeyError, IndexError, TypeError, struct.error) as error: self.left('lit frame of the zoom sight', str(error) if isinstance(error, ValueError) else f'its files have an unknown form ({type(error).__name__})')
        data = bytes(blob); digest = hashlib.sha256(data).hexdigest(); (self.folder.path / 'sight-animations.bin').write_bytes(data)
        self.folder.files['sight-animations.bin'] = {'path': 'sight-animations.bin', 'bytes': len(data), 'sha256': digest}; name = leaf(entry['attachment'])
        self.folder.write('sight-manifest.json', {'schema': stage_sight.SCHEMA, 'animation_binary': {'file': 'sight-animations.bin', 'sha256': digest}, 'clips': rows,
                                                  'sights': [{'id': name, 'attachment': '/Game/' + entry['attachment'], 'socket': entry['socket'], 'root_bone': 'Root', 'visibility_threshold': .25, 'open_clip': rows[0]['name'], 'open_idle_clip': rows[1]['name'], **rig, 'layers': lens}],
                                                  'by_variant': {self.plan['key']: name}, 'by_weapon': {}})

    def clips(self):
        """(rows, {state: {target: clip name}}) for every state of the plan."""
        rows, states, known = [], {}, {}
        def name_for(target, wanted, content):
            name = wanted
            while known.get((target, name), content) != content: name += '_'
            known[target, name] = content; return name
        for state, targets in self.plan['states'].items():
            for target, animation in targets.items():
                try: row, raw, reference = self.clip(animation, target, state); row.update(self.frames(raw))
                except ValueError as error: self.left(f'animation: {state.replace("_", " ")} ({ {"arms": "arms", "gun_core": "weapon"}.get(target, "skin") })', f'{leaf(animation["package"])}: {error}'); continue
                if reference:
                    held, raw = reference; content = (held['name'], hashlib.sha256(raw).hexdigest()); name = name_for(target, held['name'], content)
                    if not any(entry['name'] == name and entry['target'] == target for entry in rows):
                        rows.append({**{key: held[key] for key in ('bones', 'keyed', 'reliable', 'reference_frame', 'skeleton')}, 'additive': False, 'additive_type': None, **self.frames(raw), 'name': name, 'target': target, 'weapon': self.plan['weapon_code'], 'state': 'reference',
                                     'source_path': held['source_path'], 'byte_offset': 0, 'frames': held['frames'], 'length': held['length'], 'rate': held['rate'], 'reference': None})
                    row['reference'] = name
                else: row['reference'] = None
                content = (row['sha256'], row['byte_offset'], row['frames'], round(row['rate'], 6), row['reference']); name = name_for(target, animation['name'], content)
                if not any(entry['name'] == name and entry['target'] == target for entry in rows): rows.append(dict(row, name=name))
                states.setdefault(state, {})[target] = name
        # Without this one the app cannot hold the knife and shows the default one; the skin's record has to say so.
        if self.plan['weapon_code'] == 'Melee' and 'arms' not in states.get('idle', {}) and all(row['part'] != 'animation: idle (arms)' for row in self.left_out): self.left('animation: idle (arms)', 'its class names no animation for holding it')
        return rows, states

    # ---- the whole -------------------------------------------------------------------------------------------------------------
    def build(self, version):
        plan = self.plan; first = self.rig(plan['first']['mesh'], plan['first']['overrides'], 'first-person model')
        if not first['materials']: raise ValueError('none of its first-person materials could be exported')
        entry = {'key': plan['key'], 'weapon_code': plan['weapon_code'], 'source_tuple': plan['source_tuple'], **first}
        if core := self.part(plan['core'], 'weapon rig'): entry['core_rig'] = core
        attachments = [row for part in plan['magazines'] for row in [self.part(part, 'magazine', **placed(part))] if row]
        for part in plan['attachments']:
            if row := self.part(part, part['kind'], **fixed(part)): attachments.append(row)
        for part in plan.get('effect_meshes') or []:
            if row := self.part(part, f'effect mesh {leaf(part["mesh"])}', **placed(part)): attachments.append(row)
        other = plan.get('offhand') or {}; hand = {'socket': other.get('socket'), 'attach_to': 'arms', 'root_bone': 'Root', 'component': 'Offhand'}
        if offhand := self.part(other, 'second-hand model', **hand): attachments.append(offhand)
        entry['attachments'] = attachments
        if third := self.part(plan['third'], 'third-person model'):
            entry['third_person'] = dict(third, attachments=[row for part in plan['third_magazines'] for row in [self.part(part, 'third-person magazine', **placed(part))] if row])
            for part in plan['attachments']:
                if row := self.part(part['outside'], 'third-person ' + part['kind'], **fixed(part)): entry['third_person']['attachments'].append(row)
            if offhand := self.part(other.get('outside'), 'third-person second-hand model', **hand): entry['third_person']['attachments'].append(offhand)
        if mount := self.part(plan.get('buddy_mount'), 'buddy mount'): entry['buddy_mount'] = mount
        self.folder.write('cosmetic-manifest.json', {'schema': 'mvm-cosmetic-rigs-1', 'variants': [entry], 'units': 'glTF metres Y-up; sockets UE centimetres, left-handed Z-up, quaternion X,Y,Z,W'})
        if plan['zoom_sight']:
            before = dict(self.folder.files)
            try: self.sight(plan['zoom_sight'])
            except (ValueError, KeyError, IndexError, TypeError, AttributeError, struct.error) as error:
                self.left('zoom sight', str(error) if isinstance(error, ValueError) else f'its files have an unknown form ({type(error).__name__})')
                for name in set(self.folder.files) - set(before): (self.folder.path / name).unlink(missing_ok=True); del self.folder.files[name]
        rows, states = self.clips()
        self.folder.write('skin-clips.json', {'schema': 'mvm-prepared-clips-1', 'weapon_code': plan['weapon_code'], 'states': states, 'clips': rows,
                                              'units': 'float32 [frame][bone][qx,qy,qz,qw,tx,ty,tz,sx,sy,sz]; UE local centimetres, left-handed Z-up'})
        return self.finish(version, {'kind': 'skin', 'weapon_code': plan['weapon_code'], 'source_tuple': plan['source_tuple'], 'name': plan['names'].get('skin') or readable(plan['source_tuple']['skin']), 'names': plan['names'],
                                     'default_chroma': plan.get('default_chroma'), 'third_person': 'third_person' in entry, 'states': sorted(states)})

    def finish(self, version, facts):
        record = {'schema': SCHEMA, 'kit': KIT, 'game_version': version, 'key': self.plan['key'], **facts, 'left_out': self.left_out, 'files': sorted(self.folder.files.values(), key=lambda row: row['path'])}
        partial = self.folder.path / 'skin.json.partial'; partial.write_text(json.dumps(record, indent=1, ensure_ascii=False) + '\n', encoding='utf-8'); os.replace(partial, self.folder.path / 'skin.json')
        return record

    def build_buddy(self, version):
        parts = [row for part in self.plan['parts'] for row in [self.part(part, 'buddy', component=part['component'], **{key: part[key] for key in ('translation_ue_cm', 'rotation_ue_quat', 'scale')})] if row]
        if not parts: raise ValueError(next((row['reason'] for row in self.left_out if row['part'] == 'buddy'), 'it has no model'))
        self.folder.write('cosmetic-manifest.json', {'schema': 'mvm-buddy-1', 'key': self.plan['key'], 'parts': parts})
        return self.finish(version, {'kind': 'buddy', 'source': self.plan['source'], 'name': self.plan.get('name') or readable(self.plan['source']['charm'])})


def tinted(picture, tint, alpha):
    """A picture in its own colours times a light's; one brighter than 1 is scaled down to its hue."""
    width, height, data = picture; pixels = bytearray(data); peak = max(*tint, 1)
    for k in range(3): pixels[k::4] = data[k::4].translate(bytes(stage_sight.to_byte(stage_sight.to_srgb(stage_sight.to_linear(value / 255) * max(tint[k], 0) / peak)) for value in range(256)))
    pixels[3::4] = data[3::4].translate(bytes(stage_sight.to_byte(value / 255 * alpha) for value in range(256)))
    return stage_sight.write_png(width, height, bytes(pixels))


def merged(rows):
    """(settings, True when they are only the material's own) of a material and the instances it is made from, nearest first."""
    own = rows[0]
    if len(rows) == 1: return own, True
    textures, parameters = {}, dict(own.get('Parameters') or {})
    for row in reversed(rows):
        theirs = row.get('Textures') or {}; names = {leaf(kit.package(value)) for value in theirs.values()}
        # A picture is listed by what the material uses it for and once more by its own name, which would stay behind when another picture takes its place.
        textures.update((role, value) for role, value in theirs.items() if role not in names)
    for field in ('Colors', 'Scalars', 'Switches'):
        parameters[field] = {name: value for row in reversed(rows) for name, value in ((row.get('Parameters') or {}).get(field) or {}).items()}
    return dict(own, Textures=textures, Parameters=parameters), False


def placed(part): return {**{key: part[key] for key in ('socket', 'component', 'translation_ue_cm', 'rotation_ue_quat', 'scale')}, 'mount': 'component'}


def fixed(part):
    """A silencer or scope: straight on its socket by its own origin, only its size differs."""
    return {'socket': part['socket'], 'component': part['kind'].title(), 'translation_ue_cm': [0, 0, 0], 'rotation_ue_quat': [0, 0, 0, 1], 'scale': part['scale'], 'mount': 'component'}


def readable(package):
    """A name from the skin's folder when the game's record has none: .../AK/Champions2023/AK_Champions2023_PrimaryAsset -> Champions 2023."""
    parts = package.split('/'); name = parts[-2] if len(parts) > 1 else package
    return re.sub(r'(?<=[a-z])(?=[A-Z0-9])', ' ', name.replace('_', ' '))


def stage(plan, store, folder, version):
    """Makes the folder of one skin or buddy; returns its skin.json. ValueError: it cannot be made, and why."""
    skin = Skin(plan, store, folder); return skin.build_buddy(version) if plan['status'] == 'buddy' else skin.build(version)


def stage_default(plan, folder, version):
    """The record of a skin the game itself shows as the plain gun: no models, so that the app knows it is not missing."""
    folder = Path(folder); folder.mkdir(parents=True); tuple_ = plan['source_tuple']
    record = {'schema': SCHEMA, 'kit': KIT, 'game_version': version, 'key': plan['key'], 'kind': 'default', 'weapon_code': plan['weapon_code'], 'source_tuple': tuple_, 'name': plan['names'].get('skin') or readable(tuple_['skin']), 'names': plan['names'],
              'third_person': False, 'left_out': [], 'files': []}
    # An empty list of models: every finished folder holds this file, so that whoever moves the folders finds this one too.
    data = b'{"schema": "mvm-cosmetic-rigs-1", "variants": []}\n'; (folder / 'cosmetic-manifest.json').write_bytes(data); record['files'].append({'path': 'cosmetic-manifest.json', 'bytes': len(data), 'sha256': hashlib.sha256(data).hexdigest()})
    partial = folder / 'skin.json.partial'; partial.write_text(json.dumps(record, indent=1, ensure_ascii=False) + '\n', encoding='utf-8'); os.replace(partial, folder / 'skin.json'); return record


def sweep(library):
    """Removes library files no skin links to any more (a skin that was made again, or one that did not get finished). Only where the drive counts links."""
    freed = 0; library = Path(library)
    for path in library.iterdir() if library.is_dir() else ():
        if path.is_file() and re.fullmatch(r'[0-9a-f]{64}\.\w+(\.partial)?', path.name) and (facts := path.stat()).st_nlink == 1: freed += facts.st_size; path.unlink()
    return freed
