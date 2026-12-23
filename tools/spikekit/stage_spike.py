"""Stages the spike library from a finished spike kit run and the prepared body library. Standard library only; reads no game files.

Usage: stage_spike.py <run-dir> <body-library-dir> <new-library-dir>
<run-dir> holds plan.json and the finished exports of spikekit.py (classes-*, models-*, arms-clips, object-*-clips).

  spike-manifest.json   (mvm-prepared-spike-1) per equipment class: its clips and montages in the hands, on the body and on the object, where
                        it is held, what each recorded effect plays, how the spike stands in the world and how its light runs; pins every file
  spike-animations.bin  the first-person and object clips, in the layout of pov-animations.bin
  library/              meshes, textures and material definitions, each named by its SHA-256

Clips, meshes, sockets, scales, the light's colour and curve and the steps of its beeps are read from the game's own classes. Inferred, and
named in the manifest's notes: which pose a half-defused spike holds, that an object stays as its drawing left it, the hands at rest while they are empty, the first-person mesh of a
totem in third person where its class names no other, and that a creature holds the spike by the socket the spike's class names for players. A body's clips lie in the body library and are only named here.

The library is game-derived data for local use only."""
import hashlib, json, math, struct, sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
for sibling in ('povkit', 'spikekit'):
    if str(HERE.parent / sibling) not in sys.path: sys.path.insert(0, str(HERE.parent / sibling))
import spikekit
import stage_pov as kit
from stage_sight import TEXTURES, unlit

SCHEMA = 'mvm-prepared-spike-1'
HAND, BACK = 'R_WeaponPointSocket', 'Bomb'  # the arms' socket for what a class puts nowhere else; the body's own socket for the spike
SLOTS = {'arms_reference': 'IdleBaseAnimSlot1P', 'arms_idle': 'IdleAdditiveAnimSlot1P', 'arms_run': 'RunAnimSlot1P', 'arms_walk': 'WalkAnimSlot1P', 'arms_crouch_walk': 'CrouchWalkAnimSlot1P'}
UPPER = ('IdleBaseUpperBody3P', 'CrouchUpperBody3P')
BLEND = .25  # the engine's own default where a montage names none
DARK = {'R': .01, 'G': .01, 'B': .01, 'A': 1}


class Stage(kit.Stage):
    def __init__(self, run, body):
        self.run = Path(run).resolve(); plan = kit.load(self.run / 'plan.json'); self.totals, self.problems, self.sources = {}, [], {}
        self.left = [{'part': name, 'reason': reason} for name, reason in sorted(plan['left_out'].items())]; roots = {}
        for results in sorted(self.run.glob('*/export-results.json')):
            name = results.parent.name; document = kit.load(results)
            if name in plan['left_out'] or '.incomplete-' in name or name == 'listing': continue
            if document.get('Failed') or document.get('NetworkEnabled') or document.get('GameLaunched') or not document.get('ContainersUnchanged', name.endswith('-clips')): raise ValueError(f'{name} is not a clean finished export')
            roots[name] = results.parent; self.sources[name] = {'results_sha256': kit.sha(results), 'mapping_sha256': document.get('MappingSha256')}
        self.classes = kit.Classes([root for name, root in roots.items() if name.startswith('classes-')]); self.plan = spikekit.Plan(self.classes, plan['paths'])
        self.models = [root for name, root in roots.items() if name.startswith('models-')]
        self.clips = {name: kit.Clips(root) for name, root in roots.items() if name.endswith('-clips')}
        self.arms = [name for name in self.clips if name.startswith('arms-')]; self.objects = [name for name in self.clips if name.startswith('object-')]
        if 'arms-clips' not in self.clips: raise ValueError('the run holds no clips on the arms\' skeleton')
        self.body = kit.load(Path(body) / 'clips-library.json'); self.body_clips = {row['sourcePath']: row for row in self.body['clips']}; self.body_montages = {row['sourcePath']: row for row in self.body['montages']}
        self.blob = bytearray(b'MVMPOV01' + struct.pack('<II', 1, 0)); self.packed = {}; self.rows = {}; self.files = {}; self.lamps = {}

    # ---- files and materials -----------------------------------------------------------------------------------------------
    def put(self, data, ending):
        digest = hashlib.sha256(data).hexdigest(); name = f'library/{digest}.{ending}'; self.files[name] = data
        return {'file': name, 'sha256': digest}

    def exported(self, name, ending, folder='export'):
        return next((path for root in self.models if name and (path := root / folder / (kit.CONTENT + name + ending)).is_file()), None)

    def material(self, name, source, lit=False):
        """One material record, or None when nothing the app can show was exported. The spike's lamps have a colour and a power, no texture."""
        path = self.exported(source, '.json')
        if path is None: return None
        definition = kit.load(path); parameters = definition['Parameters']; colours, scalars = parameters.get('Colors') or {}, parameters.get('Scalars') or {}
        glow = colours.get('Tritium Color')
        if glow and 'EmissivePower' in scalars and not definition.get('Textures'):
            colour, power = [glow[key] for key in 'RGB'], scalars['EmissivePower']
            if power <= 0: self.lamps[name] = colour
            if power > 0 or lit: return unlit(name, source, 0, colour=[value * (power if power > 0 else 1) for value in colour])
            return {'name': name, 'source_material': '/Game/' + source, 'textures': {}, 'native_parameters': {'BlendMode': 0, 'Colors': {'Base Color': DARK}, 'Scalars': {}, 'Properties': {}}}
        textures = {}
        for key, texture in (definition.get('Textures') or {}).items():
            key = 'MRS' if key.startswith('MRS') else 'Albedo' if key == 'Base' else key; picture = self.exported(kit.package(texture), '.png') if key in TEXTURES else None
            if picture: textures[key] = self.put(picture.read_bytes(), 'png')
        base = textures.get('Albedo') or textures.get('PM_Diffuse')
        if base is None and not any(key in colours for key in ('DiffuseColor', 'Base Color', 'BaseColor', 'Glass Tint')): return None
        record = {'name': name, 'source_material': '/Game/' + source, 'material_definition': self.put(path.read_bytes(), 'json'), 'native_parameters': parameters, 'textures': textures}
        if base: record['base_color'] = base
        if ((parameters.get('Properties') or {}).get('BasePropertyOverrides') or {}).get('TwoSided'): record['double_sided'] = True
        return record

    def rig(self, mesh, lit=False):
        """A mesh with its materials as the app reads them, or None when it was not exported."""
        path = self.exported(mesh['mesh'], '.glb'); info = self.exported(mesh['mesh'], '.mesh-info.json', 'info')
        if path is None or info is None: return None
        slots = [kit.package(slot.get('Material')) for slot in kit.load(info)['MaterialSlots']]; own = [*mesh['materials'], *[None] * len(slots)]
        records, omitted, names = [], [], {row.get('name') for row in kit.glb_document(path).get('materials', [])}
        for slot, changed in zip(slots, own):
            name = kit.package('/Game/' + slot).rsplit('/', 1)[-1] if slot else None
            if name not in names or name in {row['name'] for row in records}: continue
            record = self.material(name, changed or slot, lit) or (self.material(name, slot, lit) if changed else None)
            records.append(record) if record else omitted.append(name)
        if not records: return None
        turn, shift, size = mesh['offset']
        found = {'rig': self.put(path.read_bytes(), 'glb'), 'materials': records, 'source_package': kit.CONTENT + mesh['mesh'],
                 'component_relative': {'rotation_ue_quat': kit.rotator_quaternion(turn), 'translation_ue_cm': [shift.get(key, 0) for key in 'XYZ'], 'scale': [size.get(key, 1) for key in 'XYZ']}}
        if omitted: found['omitted_materials'] = omitted
        return found

    @staticmethod
    def socket(skeleton, name):
        row = next((row for row in skeleton if row['Name'] == name), None)
        if row is None: raise ValueError(f'the skeleton has no socket {name}')
        return {'bone': row['Bone'], 'rotation_ue_quat': kit.rotator_quaternion(row['RelativeRotationUEDeg']), 'translation_ue_cm': row['RelativeLocationUECm'], 'scale': row['RelativeScale']}

    # ---- clips and montages ------------------------------------------------------------------------------------------------
    def clip(self, target, package, additive=None):
        """The name under which a sequence is packed for a target ('arms', 'gun', 'object'), or None. additive: what it has to be."""
        store = next((name for name in (self.arms if target == 'arms' else self.objects) if package in self.clips[name].records), None)
        record = self.pack(store, package) if store else None
        if record is None or additive is not None and record['additive'] != additive: return None
        if (target, record['name']) not in self.rows:
            self.rows[target, record['name']] = {**{key: value for key, value in record.items() if not key.startswith('_')}, 'target': target, 'weapon': 'Spike', 'state': 'spike'}
            if record['_reference']: self.clip(target, record['_reference'])
        return record['name']

    def rest(self, segment):
        """The pose in which a segment leaves an object, as a clip of one frame of the same values."""
        row = self.rows['gun', segment['clip']]; name = row['name'] + '_End'; at = min(row['frames'] - 1, max(0, round(segment['anim_end'] * row['rate'])))
        if row['additive']: return None
        self.rows['gun', name] = {**row, 'name': name, 'byte_offset': row['byte_offset'] + at * len(row['bones']) * kit.FLOATS * 4, 'frames': 1}
        return name

    @staticmethod
    def timing(action, name, length, rate, properties, sections):
        return {'action': action, 'montage': name, 'length': length, 'rate_scale': rate or 1, 'play_rate': 1, 'blend_in': (properties.get('BlendIn') or {}).get('BlendTime', BLEND),
                'blend_out': (properties.get('BlendOut') or {}).get('BlendTime', BLEND), 'auto_blend_out': properties.get('bEnableAutoBlendOut', True),
                'sections': [{'name': row, 'next': '' if following in (None, 'None') else following, 'time': time} for row, following, time in sections]}

    @staticmethod
    def segments(rows):
        """(clip, start, first, last, rate, loops) rows with every repeat as a segment of its own."""
        found = []
        for clip, start, first, last, rate, loops in rows:
            rate = rate or 1; span = (last - first) / abs(rate)
            found += [{'clip': clip, 'start_pos': start + n * span, 'anim_start': first, 'anim_end': last, 'rate': rate} for n in range(max(1, int(loops or 1)))]
        return found

    def montage(self, action, target, package):
        """The rows (one per animation slot) of a montage played on the hands or an object; empty when it was not exported."""
        for store in map(self.clips.get, self.arms if target == 'arms' else self.objects):
            item = store.kinds.get(package) or {}
            if item.get('AssetType') != 'AnimMontage' or not item.get('Summary') or not item.get('Raw'): continue
            document = kit.load(store.root / item['Summary']); properties = kit.load(store.root / item['Raw']).get('Properties') or {}
            timing = self.timing(action, document['Name'], document['LengthSeconds'], document['RateScale'], properties, [(row['Name'], row['Next'], row['TimeSeconds']) for row in document['CompositeSections']])
            found = []
            for slot in document['Slots']:
                rows = [(self.clip(target, kit.package(row['Animation'])), row['StartPos'], row['AnimStartTime'], row['AnimEndTime'], row['AnimPlayRate'], row['LoopingCount']) for row in slot['Segments']]
                if rows and all(row[0] for row in rows): found.append({**timing, 'target': target, 'segments': self.segments(rows)})
            return found
        return []

    def body_montage(self, action, package):
        """The same for the body, whose clips lie in the body library: a slot for the whole body moves both halves."""
        document = self.body_montages.get(f'{kit.CONTENT}{package}.uasset')
        if document is None: return []
        timing = self.timing(action, document['name'], document['lengthSeconds'], document['rateScale'], document.get('nativeMontageProperties') or {}, [(row['name'], row['next'], row['timeSeconds']) for row in document['sections']]); found = []
        for slot in document['slots']:
            rows = [(self.body['clips'][row['clipIndex']]['name'] if row['clipIndex'] is not None else None, row['startPos'], row['animStartTime'], row['animEndTime'], row['playRate'], row['loopingCount']) for row in slot['segments']]
            if not rows or not all(row[0] for row in rows): continue
            half = {'UpperBody': ('upper',), 'LowerBody': ('lower',)}.get(slot['slot'], ('upper', 'lower'))
            found += [{**timing, 'target': target, 'segments': self.segments(rows)} for target in half]
        return found

    def body_clip(self, package): return (self.body_clips.get(f'{kit.CONTENT}{package}.uasset') or {}).get('name') if package else None

    def creature(self, spike, socket):
        """How the creature that carries the spike holds it: its skeleton with its bind pose, its run with the spike and the socket on it."""
        path = self.exported(spikekit.CREATURE, '.glb'); store = self.clips.get('creature-clips')
        if path is None or store is None or spikekit.CREATURE_RUN not in store.records: raise ValueError('its mesh or its run with the spike was not exported')
        record = self.pack('creature-clips', spikekit.CREATURE_RUN); held = self.socket(store.skeleton['Sockets'], socket)
        if record is None or held['bone'] not in {node.get('name') for node in kit.glb_document(path)['nodes']}: raise ValueError('its mesh has no bone for the spike')
        self.rows['object', record['name']] = {**{key: value for key, value in record.items() if not key.startswith('_')}, 'target': 'object', 'weapon': 'Spike', 'state': 'spike'}
        return {'mesh': '/Game/' + spikekit.CREATURE, 'rig': self.put(path.read_bytes(), 'glb'), 'run': record['name'], 'object': spike['object'], 'socket': held, 'bone': held['bone'], 'component_relative': spike['component_relative'], 'clip': spike['clip']}

    # ---- the library -------------------------------------------------------------------------------------------------------
    def light(self):
        """How the planted spike's lamps run: the power while planting, and the beeps by the seconds left."""
        values = {}
        for owner in reversed(self.classes.chain(spikekit.PLANTED)): values.update(self.classes.default_object(owner).get('Properties') or {})
        steps = [(values.get(f'{at}BombTickSpeedUpTimeRemaining'), values.get(f'BombTickSeconds{pace}')) for at, pace in (('First', 'Fast'), ('Second', 'Faster'), ('Third', 'Fastest'), ('Detonation', 'Detonation'))]
        total, normal = values.get('BombExplodeTotalTime'), values.get('BombTickSecondsNormal')
        if not total or not normal or any(not left or not every for left, every in steps): raise ValueError('its class names no beeps of a kind this tool knows')
        curve = next((row['Properties']['FloatCurve']['Keys'] for row in self.classes.objects(spikekit.PLANT) if row.get('Type') == 'CurveFloat'), None) or []
        return {'fuse_seconds': total, 'beeps': [[round(left, 6), round(every, 6)] for left, every in [(total, normal), *steps]], 'plant_power': [[round(key.get('Time', 0), 6), round(key.get('Value', 0), 6)] for key in curve]}

    def build(self, out):
        sockets = {'arms': self.clips['arms-clips'].skeleton['Sockets'], 'body': self.body['skeleton']['sockets']}; notes = []
        rigs, objects, first, held, bodies = [], [], [], [], []
        for row in self.plan.equipment:
            own = {action: self.plan.effects.get(effect, {'character': {}, 'object': {}}) for effect, (package, action) in spikekit.OWN.items() if package == row.package}; mesh = row.meshes['1P'] or row.meshes['3P']
            slots = {name: found for name, slot in SLOTS.items() if (found := self.clip('arms', row.slots.get(slot), additive=name != 'arms_reference'))}
            if 'arms_reference' not in slots:
                resting = self.clip('arms', spikekit.RESTING, additive=False)
                if row.slots or resting is None: self.left.append({'part': row.code, 'reason': 'its hands\' pose was not exported'}); continue
                slots = {'arms_reference': resting}; notes.append(f'{row.code} names no pose; its hands rest, out of view, unless a recorded effect moves them')
            entry = {'equipment_class': row.code, 'rig': None, 'slots': slots, 'montages': []}; rig = self.rig(mesh) if mesh else None
            if rig:
                attach = self.socket(sockets['arms'], row.properties.get('EquippableAttachPoint1P') or HAND); rigs.append({'code': row.code, **rig, 'attach_socket': attach}); entry['rig'] = row.code
                if row.package == spikekit.CARRIED and self.lamps: rigs.append({'code': row.code + 'Lit', **self.rig(mesh, True), 'attach_socket': attach}); entry['rig_lit'] = row.code + 'Lit'
            elif row.package != spikekit.UNARMED: self.left.append({'part': row.code, 'reason': 'its mesh could not be made' if mesh else 'its class names no mesh; the hands are shown without it'})
            for action, found in own.items():
                for target, view in (('arms', 'character'), ('gun', 'object')): entry['montages'] += self.montage(action, target, found[view].get('1P')) if target == 'arms' or rig else []
            drawn = next((montage for montage in entry['montages'] if (montage['action'], montage['target']) == ('equip', 'gun')), None)
            if drawn and (rest := self.rest(drawn['segments'][-1])): slots['gun_idle'] = rest; notes.append(f'{row.code} stays in the hands as its drawing leaves it, as its own animation graph begins')
            first.append(entry)
            if rig:
                shown = self.rig(row.meshes['3P']) if row.meshes['3P'] else None
                if shown is None: notes.append(f'{row.code} is shown in third person with its first-person mesh')
                worn = row.meshes['3P'] if shown else mesh; shown = shown or rig; objects.append({'id': row.code, **{key: value for key, value in shown.items() if key != 'component_relative'}})
                mount = {'equipment_class': row.code, 'object': row.code, 'socket': self.socket(sockets['body'], row.properties.get('EquippableAttachPoint3P') or HAND), 'component_relative': shown['component_relative'],
                         'clip': self.clip('object', worn['pose'], additive=False) if worn['pose'] else None, 'montages': [montage for action, found in own.items() if found['object'].get('3P') for montage in self.montage(action, 'object', found['object']['3P'])]}
                mount['bone'] = mount['socket']['bone']; held.append(mount)
            upper = next(filter(None, (self.body_clip(row.body_slots.get(slot)) for slot in UPPER)), None)
            body = {'equipment_class': row.code, 'slots': {'upper_idle': upper} if upper else {}, 'montages': [montage for action, found in own.items() if found['character'].get('3P') for montage in self.body_montage(action, found['character']['3P'])]}
            if body['slots'] or body['montages']: bodies.append(body)
        spike = next((row for row in held if row['equipment_class'] == spikekit.leaf(spikekit.CARRIED)), None)
        if spike is None: raise ValueError('the spike\'s mesh could not be made')
        creatures = []
        if self.plan.creature and not any('creature' in row['part'] for row in self.left):
            try: creatures.append(self.creature(spike, self.plan.equipment[0].properties.get('EquippableAttachPoint3P') or HAND)); notes.append('a creature that carries the spike holds it by the socket the spike\'s class names for a player')
            except (ValueError, KeyError) as error: self.left.append({'part': 'creature', 'reason': str(error)})
        effects = {'first_person': [], 'body': [], 'object': []}
        for package, found in sorted(self.plan.effects.items()):
            if package in spikekit.OWN: continue
            action = spikekit.leaf(package)
            for target, kind in (('arms', 'character'), ('gun', 'object')):
                if found[kind].get('1P'): effects['first_person'] += self.montage(action, target, found[kind]['1P'])
            if found['character'].get('3P'): effects['body'] += self.body_montage(action, found['character']['3P'])
            if found['object'].get('3P'): effects['object'] += self.montage(action, 'object', found['object']['3P'])
        ground = self.plan.equipment[0].properties.get('ScaleOnGround', 1); relative = lambda scale: {'scale': [scale] * 3}
        planted = self.plan.planted; size = planted['offset'][2] if planted else {}
        stand = lambda package: {'object': spike['object'], 'clip': self.clip('object', package, additive=False), 'component_relative': {'scale': [size.get(key, 1) for key in 'XYZ']}} if package else None
        poses = {'dropped': {'object': spike['object'], 'clip': spike['clip'], 'component_relative': relative(ground)}, 'planted': stand(planted and planted['pose']), 'defuse_first': stand(self.plan.defusing[0]), 'defuse_second': stand(self.plan.defusing[1])}
        poses = {name: pose for name, pose in poses.items() if pose and (pose['clip'] or name == 'dropped')}
        if 'planted' not in poses: raise ValueError('the planted spike\'s pose was not exported')
        if 'defuse_first' in poses: notes.append('the poses of a spike that is being defused are chosen by their names in the game files')
        blob = bytes(self.blob); self.files['spike-animations.bin'] = blob
        manifest = {'schema': SCHEMA, 'animation_binary': {'file': 'spike-animations.bin', 'sha256': hashlib.sha256(blob).hexdigest()}, 'clips': list(self.rows.values()), 'rigs': rigs, 'objects': objects, 'first_person': first,
                    'third_person': {'held': held, 'back': {'object': spike['object'], 'socket': (back := self.socket(sockets['body'], BACK)), 'bone': back['bone'], 'component_relative': spike['component_relative'], 'clip': spike['clip']}, 'bodies': bodies, 'creatures': creatures},
                    'effects': effects, 'world': {'poses': poses, 'lamps': [{'name': name, 'colour': colour} for name, colour in self.lamps.items()], 'light': self.light()}, 'left_out': self.left, 'notes': notes, 'sources': self.sources,
                    'body_library_sha256': self.body['binary']['sha256'], 'stager_sha256': kit.sha(Path(__file__)),
                    'scope': 'The default spike, defuser and totems of one installation. When a clip starts follows the replay\'s recorded equipment, plants, defuses and effects. The defuser\'s projected screen, sparks and hand glows are not made.'}
        self.verify(manifest)
        if self.problems: raise ValueError(f'{len(self.problems)} checks failed, the first: {self.problems[0]["check"]} ({self.problems[0]["subject"]})')
        self.files['spike-manifest.json'] = (json.dumps(manifest, indent=1) + '\n').encode('utf-8'); out = Path(out)
        if out.exists(): raise FileExistsError(f'{out} already exists; choose a new folder')
        for name, data in self.files.items(): (out / name).parent.mkdir(parents=True, exist_ok=True); (out / name).write_bytes(data)
        return manifest

    def verify(self, manifest):
        """Every clip a pose or montage names is there, and every number is one."""
        names = {(row['target'], row['name']) for row in manifest['clips']}; body = {row['name'] for row in self.body['clips']}; hands = [montage for row in manifest['first_person'] for montage in row['montages']] + manifest['effects']['first_person']
        for row in hands: self.check('hand_montage_clips', all((row['target'], part['clip']) in names for part in row['segments']), row['montage'])
        for row in [montage for mount in manifest['third_person']['held'] for montage in mount['montages']] + manifest['effects']['object']: self.check('object_montage_clips', all(('object', part['clip']) in names for part in row['segments']), row['montage'])
        for row in [montage for part in manifest['third_person']['bodies'] for montage in part['montages']] + manifest['effects']['body']: self.check('body_montage_clips', all(part['clip'] in body for part in row['segments']), row['montage'])
        for name in ('equip', 'plant'): self.check('the_spike_is_drawn_and_planted', any(row['action'] == name for row in manifest['first_person'][0]['montages']), name)
        for row in manifest['clips']: self.check('additive_clips_keep_their_reference', not row['additive'] or (row['target'], row['reference']) in names, row['name'])
        try: json.dumps(manifest, allow_nan=False)
        except ValueError: self.check('numbers_are_finite', False, 'manifest')


def main(argv=None):
    argv = sys.argv[1:] if argv is None else argv
    if len(argv) != 3: raise SystemExit(__doc__)
    try: manifest = Stage(argv[0], argv[1]).build(argv[2])
    except (ValueError, KeyError, IndexError, TypeError, AttributeError, OSError, struct.error) as error:
        raise SystemExit(str(error) if isinstance(error, (ValueError, FileExistsError)) else f'its records have an unknown form ({type(error).__name__}: {error})')
    print(json.dumps({'equipment': len(manifest['first_person']), 'objects': len(manifest['objects']), 'clips': len(manifest['clips']), 'effects': {name: len(rows) for name, rows in manifest['effects'].items()}, 'left_out': len(manifest['left_out'])}))


if __name__ == '__main__':
    main()
