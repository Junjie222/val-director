"""Stages the default zoom sight: the attachment the game shows on a weapon's Reflex bone while aiming. Standard library only; reads
no game files. stage_pov.py calls it for a finished run and gives it <library>/sights as the folder to write.

  sight-manifest.json   (mvm-pov-sights-1) the sight, its materials, its opening clips, its lens frame, and which weapon shows it; pins every file
  sight-animations.bin  the clips, in the layout of pov-animations.bin
  library/              mesh, textures and material definitions, each named by its SHA-256

The mesh, the socket and the lens effect are read from the attachment's own class; a weapon has the sight when its asset record gives it
that attachment. The lens frame is the emitter of the lens effect that stays lit: its mesh, with the material's two textures and the
emitter's colour baked into one texture. The effect's opening flash and the light beams on the wings are not made. Skins are not covered.
Anything missing or unknown raises ValueError and nothing is written; the weapons do not depend on it."""
import hashlib, json, math, struct, zlib
from pathlib import Path

import povkit
import stage_pov as kit

SCHEMA = 'mvm-pov-sights-1'
PNG = b'\x89PNG\r\n\x1a\n'
CHANNELS = {0: 1, 2: 3, 4: 2, 6: 4}  # PNG colour type -> samples per pixel, all with 8 bits
TEXTURES = ('PM_Diffuse', 'Albedo', 'PM_Normals', 'Normal', 'PM_SpecularMasks', 'MRS', 'AEM')
LENS = 'Lens'


# ---- pictures --------------------------------------------------------------------------------------------------------------
def read_png(data):
    """(width, height, RGBA bytes) of an 8-bit PNG without a palette or interlacing, as the exporter writes them."""
    if data[:8] != PNG: raise ValueError('not a PNG')
    at, packed, header = 8, bytearray(), None
    while at + 8 <= len(data):
        size, kind = struct.unpack_from('>I4s', data, at); body = data[at + 8:at + 8 + size]; at += 12 + size
        if kind == b'IHDR': header = struct.unpack('>IIBBBBB', body)
        elif kind == b'IDAT': packed += body
        elif kind == b'IEND': break
    if header is None or header[2] != 8 or header[3] not in CHANNELS or header[6] or not 0 < header[0] <= 4096 or not 0 < header[1] <= 4096: raise ValueError('a PNG of an unknown kind')
    width, height, step = header[0], header[1], CHANNELS[header[3]]; stride = width * step
    try: raw = zlib.decompress(bytes(packed))
    except zlib.error as error: raise ValueError('a damaged PNG') from error
    if len(raw) != height * (stride + 1): raise ValueError('a damaged PNG')
    pixels, before = bytearray(), bytearray(stride)
    for y in range(height):
        kind = raw[y * (stride + 1)]; line = bytearray(raw[y * (stride + 1) + 1:(y + 1) * (stride + 1)])
        if kind > 4: raise ValueError('a damaged PNG')
        for x in range(stride) if kind else ():
            left, up, corner = line[x - step] if x >= step else 0, before[x], before[x - step] if x >= step else 0
            if kind == 1: guess = left
            elif kind == 2: guess = up
            elif kind == 3: guess = (left + up) // 2
            else: guess = min((left, up, corner), key=lambda value: abs(left + up - corner - value))  # ties go to left, then up
            line[x] = (line[x] + guess) & 255
        before = line
        for x in range(0, stride, step):
            colour = line[x:x + 1] * 3 if step < 3 else line[x:x + 3]
            pixels += colour; pixels.append(line[x + step - 1] if step in (2, 4) else 255)
    return width, height, bytes(pixels)


def write_png(width, height, pixels):
    chunk = lambda kind, body: struct.pack('>I', len(body)) + kind + body + struct.pack('>I', zlib.crc32(kind + body))
    rows = b''.join(b'\0' + pixels[y * width * 4:(y + 1) * width * 4] for y in range(height))
    return PNG + chunk(b'IHDR', struct.pack('>IIBBBBB', width, height, 8, 6, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(rows, 9)) + chunk(b'IEND', b'')


def to_linear(value): return value / 12.92 if value <= .04045 else ((value + .055) / 1.055) ** 2.4
def to_srgb(value): return value * 12.92 if value <= .0031308 else 1.055 * value ** (1 / 2.4) - .055
def to_byte(value): return int(min(max(value, 0), 1) * 255 + .5)


def lens_texture(gradient, mask, power, colour, alpha):
    """The lens frame's picture: the gradient runs down it, times the emitter's colour; the mask to the material's power is its coverage.
    A colour brighter than 1 is scaled down to its hue, because the texture cannot hold more."""
    width, height, ramp = gradient; line = min(1, height - 1) * width * 4
    stops = [[to_linear(ramp[line + x * 4 + k] / 255) for k in range(3)] for x in range(width)]
    across, down, cover = mask; pixels = bytearray()
    coverage = [to_byte((value / 255) ** power * alpha) for value in range(256)]
    for y in range(down):
        at = y / (down - 1) * (width - 1) if down > 1 else 0; low = min(int(at), width - 1); high = min(low + 1, width - 1)
        lit = [(stops[low][k] + (stops[high][k] - stops[low][k]) * (at - low)) * colour[k] for k in range(3)]; peak = max(*lit, 1)
        shade = bytes(to_byte(to_srgb(max(value, 0) / peak)) for value in lit)
        for x in range(across): pixels += shade; pixels.append(coverage[cover[(y * across + x) * 4]])
    return write_png(across, down, bytes(pixels))


# ---- the sight ---------------------------------------------------------------------------------------------------------------
def unlit(name, source, blend, base=None, colour=None):
    record = {'name': name, 'source_material': '/Game/' + source, 'double_sided': True, 'textures': {'Albedo': base} if base else {},
              'native_parameters': {'BlendMode': blend, 'Colors': {'Emissive Color': dict(zip('RGBA', (*colour, 1)))} if colour else {}, 'Scalars': {'Opacity': 1},
                                    'Properties': {'BasePropertyOverrides': {'ShadingModel': 'EMaterialShadingModel::MSM_Unlit'}}}}
    if base: record['base_color'] = base
    return record


def values(module, name, default):
    """A particle module's constant value: the first entries of its lookup table."""
    found = (((module or {}).get(name) or {}).get('Table') or {}).get('Values')
    return found if found else default


class Sight:
    def __init__(self, run):
        self.run = Path(run); self.names = kit.load(self.run / 'jobs' / 'sight.json'); self.files, self.blob, self.clips = {}, bytearray(b'MVMPOV01' + struct.pack('<II', 1, 0)), []
        if self.names['missing']: raise ValueError('this game version has no ' + ', '.join(path.rsplit('/', 1)[-1] for path in self.names['missing']))
        self.assets, clips = self.run / 'sight', self.run / 'sight-clips'; self.sources = {}
        for root in (self.assets, clips):
            if not (root / 'export-results.json').is_file(): raise ValueError('its files could not be exported')
            results = kit.load(root / 'export-results.json'); self.sources[root.name] = {'results_sha256': kit.sha(root / 'export-results.json'), 'mapping_sha256': results.get('MappingSha256')}
            if results.get('Failed') or results.get('NetworkEnabled') or results.get('GameLaunched') or not results.get('ContainersUnchanged', root is clips): raise ValueError('its files were not exported cleanly')
        self.classes, self.store = kit.Classes([self.assets]), kit.Clips(clips)
        self.records = {kit.package(path).lower(): kit.package(path) for path in self.names['records']}

    def exported(self, name, ending, folder='export'):
        path = self.assets / folder / (kit.CONTENT + name + ending) if name else None
        if path is None or not path.is_file(): raise ValueError(f'{(name or "a file it needs").rsplit("/", 1)[-1]} was not exported')
        return path

    def put(self, data, ending):
        digest = hashlib.sha256(data).hexdigest(); name = f'library/{digest}.{ending}'; self.files[name] = data
        return {'file': name, 'sha256': digest}

    def material(self, source):
        path = self.exported(source, '.json'); definition = kit.load(path); parameters, name = definition['Parameters'], source.rsplit('/', 1)[-1]
        glow = (parameters.get('Colors') or {}).get('ColorA')
        if glow and not definition.get('Textures'): return unlit(name, source, 0, colour=[glow[key] for key in 'RGB'])  # the lit marks have a colour and no texture
        textures = {}
        for key, texture in (definition.get('Textures') or {}).items():
            key = 'MRS' if key.startswith('MRS') else key
            if key in TEXTURES: textures[key] = self.put(self.exported(kit.package(texture), '.png').read_bytes(), 'png')
        base = textures.get('Albedo') or textures.get('PM_Diffuse')
        if base is None: raise ValueError(f'the material {name} has no base-colour texture')
        record = {'name': name, 'source_material': '/Game/' + source, 'material_definition': self.put(path.read_bytes(), 'json'), 'native_parameters': parameters, 'textures': textures, 'base_color': base}
        if ((parameters.get('Properties') or {}).get('BasePropertyOverrides') or {}).get('TwoSided'): record['double_sided'] = True
        return record

    def clip(self, path, state):
        key = kit.package(path); node = self.store.records.get(key)
        if node is None: raise ValueError(f'the clip {key.rsplit("/", 1)[-1]} was not exported')
        document = self.store.document(key); frames, length = document['NumFrames'], float(document['SequenceLength']); bones = document['Bones']
        raw = (self.store.root / document['Frames']['File']).read_bytes()
        if self.store.hashes.get(node['File']) != kit.sha(self.store.root / node['File']) or not hashlib.sha256(raw).hexdigest() == document['Frames']['Sha256'] == self.store.hashes.get(document['Frames']['File']): raise ValueError(f'the clip {document["Name"]} differs from its export record')
        if document.get('IsAdditive') or not 1 <= frames <= 8192 or not bones or len(raw) != frames * len(bones) * kit.FLOATS * 4 or not (math.isfinite(length) and length > 0) or not all(map(math.isfinite, struct.unpack(f'<{len(raw) // 4}f', raw))): raise ValueError(f'the clip {document["Name"]} has unknown contents')
        self.clips.append({'name': document['Name'], 'target': 'sight', 'weapon': 'Sight', 'state': state, 'byte_offset': len(self.blob), 'frames': frames, 'length': length, 'rate': (frames - 1) / length,
                           'bones': [bone['Name'] for bone in bones], 'keyed': kit.bits(bone.get('SourceTrackPresent') is True for bone in bones), 'reliable': '1' * len(bones), 'additive': False, 'source_path': document['SourcePath']})
        self.blob += raw
        return document['Name']

    def emitters(self, particle):
        """The emitters of a particle system that stay lit (a lifetime of 0 means until the effect ends)."""
        name = kit.package(particle); objects = self.classes.objects(name); system = next((row for row in objects if row.get('Type') == 'ParticleSystem'), None)
        if system is None: raise ValueError(f'the lens effect {name.rsplit("/", 1)[-1]} was not exported')
        def at(reference): return objects[int(reference['ObjectPath'].rsplit('.', 1)[1])]
        slots = {slot['Name']: slot.get('Material') for slot in system['Properties'].get('NamedMaterialSlots') or []}
        for reference in system['Properties'].get('Emitters') or []:
            level = at(at(reference)['Properties']['LODLevels'][0])['Properties']
            if level.get('bEnabled') is False: continue
            required = at(level['RequiredModule'])['Properties']; modules = {}
            for module in map(at, level.get('Modules') or []):
                if (module.get('Properties') or {}).get('bEnabled') is not False: modules[module['Type'].removeprefix('ParticleModule')] = module.get('Properties') or {}
            if values(modules.get('Lifetime'), 'Lifetime', [0])[0] != 0: continue
            named = required.get('NamedMaterialOverrides') or [None]; shape = at(level['TypeDataModule'])['Properties'] if level.get('TypeDataModule') else {}
            yield kit.package(shape.get('Mesh')), kit.package(slots.get(named[0]) or required.get('Material')), modules

    def layers(self, effect):
        """The lens frames: one record per lit emitter of the effects the sight's class puts on its lens."""
        found = []
        for row in self.classes.objects(effect):
            for entry in (row.get('Properties') or {}).get('Weapon Particle Info') or []:
                def field(name): return next((value for key, value in entry.items() if key.split('_')[0] == name), None)
                if field('VFXAttachPoint') != LENS: continue
                turn, shift = field('ParticleSpawnRotationOffset') or {}, field('ParticleSpawnLocationOffset') or {}
                for mesh, source, modules in self.emitters(field('Particle')):
                    definition = kit.load(self.exported(source, '.json')); textures, scalars = definition.get('Textures') or {}, definition['Parameters'].get('Scalars') or {}
                    if 'Emissive_Rotate' not in scalars or 'Emissive_Base' not in textures or 'Alpha_Base' not in textures: raise ValueError(f'the lens material {source.rsplit("/", 1)[-1]} is of an unknown kind')
                    gradient, mask = (read_png(self.exported(kit.package(textures[key]), '.png').read_bytes()) for key in ('Emissive_Base', 'Alpha_Base'))
                    picture = self.put(lens_texture(gradient, mask, scalars.get('Alpha_Base_Power', 1), values(modules.get('Color'), 'StartColor', [1, 1, 1]), values(modules.get('Color'), 'StartAlpha', [1])[0]), 'png')
                    path = self.exported(mesh, '.glb'); spin = values(modules.get('MeshRotation'), 'StartRotation', [0, 0, 0])
                    found.append({'bone': LENS, 'rig': self.put(path.read_bytes(), 'glb'), 'offset_q': kit.rotator_quaternion(turn), 'offset_t': [shift.get(key, 0) for key in 'XYZ'],
                                  'local_q': kit.rotator_quaternion(dict(zip(('Roll', 'Pitch', 'Yaw'), (part * 360 for part in spin)))), 'local_t': values(modules.get('Location'), 'StartLocation', [0, 0, 0]),
                                  'local_s': values(modules.get('Size'), 'StartSize', [1, 1, 1]), 'materials': [unlit(row.get('name', ''), source, 2, base=picture) for row in kit.glb_document(path).get('materials', [])]})
        if not found: raise ValueError('its class names no lit lens frame')
        return found

    def shown_by(self, weapons, records, attachment):
        """({weapon code: sight id}, where that came from), from each weapon's asset record: ForcedAttachments -> the attachment's own record -> its class."""
        named = {}
        for name, row in weapons.items():
            for path in row['classes']:
                for reference in ((records.default_object(kit.package(kit.CONTENT + path)) or {}).get('Properties') or {}).get('ForcedAttachments') or []:
                    record = self.records.get((kit.package(reference) or '').lower())
                    if record and kit.package(((self.classes.default_object(record) or {}).get('Properties') or {}).get('Attachment')) == attachment: named[kit.CODES.get(name, name)] = attachment.rsplit('/', 1)[-1]
        if named: return named, 'the asset record of each weapon'
        return {kit.CODES.get(name, name): attachment.rsplit('/', 1)[-1] for name in weapons if name in povkit.SIGHT_WEAPONS}, 'a fixed list; no asset record of this game version names the sight'

    def build(self, out, weapons, records):
        attachment = kit.package(self.names['attachment']); properties = {}
        for owner in reversed(self.classes.chain(attachment)): properties.update(self.classes.default_object(owner).get('Properties') or {})
        mesh, socket, effect = kit.package(properties.get('1pReflexMesh')), properties.get('SocketName'), kit.package(properties.get('Red Dot VFX'))
        if not mesh or not socket or not effect: raise ValueError('its class does not name its mesh, its socket or its lens effect')
        rig = self.exported(mesh, '.glb'); slots = [kit.package(slot.get('Material')) for slot in kit.load(self.exported(mesh, '.mesh-info.json', 'info'))['MaterialSlots']]
        own = [kit.package(reference) for reference in properties.get('MaterialOverrides') or []]; own += [None] * (len(slots) - len(own))
        materials = [dict(self.material(changed or slot), name=slot.rsplit('/', 1)[-1]) for slot, changed in zip(slots, own) if slot]
        if {row.get('name') for row in kit.glb_document(rig).get('materials', [])} - {row['name'] for row in materials}: raise ValueError('its mesh has a material that was not exported')
        opening, resting = (self.clip(path, state) for path, state in zip(self.names['clips'], ('open', 'open_idle')))
        by_weapon, basis = self.shown_by(weapons, records, attachment)
        sight = {'id': attachment.rsplit('/', 1)[-1], 'attachment': '/Game/' + attachment, 'socket': socket, 'root_bone': 'Root', 'visibility_threshold': .25, 'open_clip': opening, 'open_idle_clip': resting,
                 'rig': self.put(rig.read_bytes(), 'glb'), 'materials': materials, 'layers': self.layers(effect)}
        blob = bytes(self.blob); self.files['sight-animations.bin'] = blob
        manifest = {'schema': SCHEMA, 'animation_binary': {'file': 'sight-animations.bin', 'sha256': hashlib.sha256(blob).hexdigest()}, 'clips': self.clips, 'sights': [sight], 'by_variant': {}, 'by_weapon': dict(sorted(by_weapon.items())),
                    'by_weapon_basis': basis, 'sources': self.sources, 'stager_sha256': kit.sha(Path(__file__)),
                    'scope': 'The default zoom sight of one installation, without skins. When it opens follows the zoom the app rebuilds; the lens frame is baked from the source colours and textures and does not move.'}
        self.files['sight-manifest.json'] = (json.dumps(manifest, indent=1) + '\n').encode('utf-8')
        out = Path(out)
        for name, data in self.files.items(): (out / name).parent.mkdir(parents=True, exist_ok=True); (out / name).write_bytes(data)
        return manifest


def stage(run, out, weapons, records):
    """Writes the sight into the new folder `out`. Returns (the weapons that show it, None), or ([], why it was left out)."""
    try: return list(Sight(run).build(out, weapons, records)['by_weapon']), None
    except (ValueError, KeyError, IndexError, TypeError, AttributeError, OSError, struct.error) as error:
        if isinstance(error, OSError): return [], f'a file could not be read or written ({error.strerror})'
        return [], str(error) if isinstance(error, ValueError) else f'its records have an unknown form ({type(error).__name__}: {error})'
