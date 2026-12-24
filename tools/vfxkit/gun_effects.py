"""What every match shows beside the abilities, from the installed game: muzzle flashes, character hits and wall impacts of the default
guns, and the effect containers of the spike, the orbs, the ropes and the armour (no skins, no recorded shots).

roots(paths) and FOLDERS name what to export. stage(...) writes into the shared bundle folder, beside its native-vfx.json (which holds
every system, material and mesh of these effects):

  muzzle/native-muzzle-profiles.json (mvm-native-muzzle-profiles-1)  one variant per gun with its firing states, the effect container of
      each state, the systems it plays per view with their spread limits, and the systems themselves; `shots` is empty
  muzzle/materials-manifest.json (mvm-native-effect-materials-1)     one ready sprite picture per flash material
  hits/        native-vfx.json, manifest.json, confirmed-character-selector.json: the nine non-blood character hits and their size curves
  impacts/world-impacts.json (mvm-world-impacts-1)                   surface -> system and mark for every impact class, which class each
      gun's bullet uses, and the surface of every physical material

The tables, curves and numbers are the game's own. A sprite picture is a best guess where the material does not say where its opacity
comes from (`alpha_basis` names the rule used)."""
import hashlib, re
import png_pixels
from effect_bundle import Bundle, Files, finish, number
from effect_source import leaf, package_file, package_of, reference
from mk_common import long_path, sha256, write_json

GUNS = 'ShooterGame/Content/Equippables/Guns/'
CODES = {'Doublesniper': 'DoubleSniper'}  # folder name -> the app's weapon code, where they differ (as in povkit/stage_pov.py)
FOLDERS = ['ShooterGame/Content/Blueprints/Weapons/', 'ShooterGame/Content/Characters/Global/']
BASE = re.compile(re.escape(GUNS) + r'(?:HvyMachineGuns|Rifles|Shotguns|Sidearms|SniperRifles|SubMachineGuns)/([^/_][^/]*)/([^/]+)\.uasset$')
OTHER = re.compile(r'Reload|Equip|Inspect|ModelViewer|Purchas|DmgType|Anim|Skeleton|Curve|Buff|UI|Strings|PrimaryAsset|Emote|Cycle|Prototype|Flagged|Stability|Subtract', re.I)
SURFACE = re.compile(r'ShooterGame/Content/Environment/PhysicalMaterials/M_[^/]+\.uasset$')
SHARED = re.compile(r'ShooterGame/Content/Characters/_Core/(?:FXC|Comp_FXC)_(?!CharacterSelect)[^/]+\.uasset$')
MATCH = re.compile(r'ShooterGame/Content/(?:Equippables/Bomb|GameModes/Bomb|GameObjects/CollectibleOrbs|Blueprints/Environment|Gear)/FXC_[^/]+\.uasset$')
ORB = '/Game/GameObjects/CollectibleOrbs/UltPointOrb'  # the ultimate orb that lies on the map
# Followed references stay with firing and impacts: not the guns' own models, sounds, menus or handling effects.
EXCLUDE = [r'/Console/', r'_Console\.uasset$', r'/Equippables/Guns/(?!_Core/)[^/]+/[^/]+/FXC_(?!\w*(Fire|Burst))', r'/Equippables/Guns/(?!_Core/)[^/]+/[^/]+/(?!.*VFX/)[^/]+/', r'/UI(Assets)?/', r'/ModelViewer/']
FIRING, GUN, CHARACTER_HIT, NEGATED_HIT = 'Comp_FXC_Gun_Firing_VFX', '/Game/Equippables/Guns/_Core/', '/Game/Characters/_Core/FXC_CharacterImpact_Base', '/Game/Characters/_Core/FXC_CharacterNegatedImpact_Base'
VIEWS, HIT_TABLES, HIT_KEYS = ('FXs1P', 'FXs1PZoomed', 'FXs3P'), ('Non Blood Particles', 'Non-Blood 3P Particles'), ('HeadDamage', 'BodyDamage', 'LegDamage', 'HeadKill', 'BodyKill', 'LegKill')
BULLET = ('entry', 'stop', 'reentry', 'reentry_stop', 'exit')  # the five impact slots of a bullet, named after the classes the base bullet has in them
SUFFIX = re.compile(r'_\d+_[0-9A-F]{32}$')


def roots(paths): return [p for p in paths if (m := BASE.match(p)) and not OTHER.search(m[2]) or SURFACE.match(p) or SHARED.match(p) or MATCH.match(p) or p == package_file(ORB)]


def plain(value):
    """Blueprint structures carry their field's number and id in every name; the field name alone is enough."""
    if isinstance(value, dict): return {SUFFIX.sub('', k): plain(v) for k, v in value.items()}
    return [plain(v) for v in value] if isinstance(value, list) else value


def over(base, own):  # a child class states only the fields it changes, also inside a structure
    return {**base, **{k: over(base[k], v) if isinstance(v, dict) and isinstance(base.get(k), dict) and not reference(v) and not reference(base[k]) else v for k, v in own.items()}}


def component(source, path, name):
    """A component's properties in this class with everything its parents set."""
    result = {}
    for at in reversed(source.chain(path)): result = over(result, (source.named(at, name) or {}).get('Properties') or {})
    return result


def defaults(source, path):
    result = {}
    for at in reversed(source.chain(path)): result = over(result, source.defaults(at))
    return result


def references(value):
    """Every package a value names, in reading order."""
    if reference(value): return [reference(value)]
    return [x for v in (value.values() if isinstance(value, dict) else value if isinstance(value, list) else []) for x in references(v)]


# ---- which gun fires what
def states(source, path):
    names = [item['Name'] for at in source.chain(path) for item in source.objects(at) if 'FiringState' in (item['Type'] or '') and item['Name'].endswith('_GEN_VARIABLE')]; found = []
    for name in dict.fromkeys(names):
        props = component(source, path, name); effects = [reference(((e or {}).get('Effect') or {}).get('EffectType')) for e in props.get('StateEffects') or []] + references(props)
        fire = next((source.name(p) for p in effects if p and leaf(p).startswith('FXC_') and source.has(p)), None); shot = props.get('ProjectileTuning') or {}; bullet = reference(shot.get('ProjectileFired'))
        if not fire: continue
        found.append({'state': name, 'fire_fxc': fire, 'base_fire_fxc': fire, 'cosmetic_override': False, 'firing_rate': props.get('FiringRate'), 'projectiles_per_shot': shot.get('ProjectilesPerShot', 1), 'projectile': source.name(bullet) if bullet else None,
                      'other_fire_fxc': sorted({source.name(p) for p in effects if p and leaf(p).startswith('FXC_') and 'Fire' in leaf(p)} - {fire})})
    return sorted(found, key=lambda s: (s['state'] != 'FiringState_GEN_VARIABLE', s['state']))


def bullet_impacts(source, path):
    """{slot: impact class} of a projectile. The table is stored twice (one per side); both sides are kept only when they differ."""
    for name in dict.fromkeys(item['Name'] for at in source.chain(path) for item in source.objects(at) if 'WallPenetration' in (item['Type'] or '') + item['Name']):
        props = component(source, path, name); sides = []
        for side in ('ImpactEffects', 'ImpactEffects[1]'):
            table = props.get(side) or {}; row = {slot: source.name(reference(table.get('ImpactEffects' if n == 0 else f'ImpactEffects[{n}]'))) for n, slot in enumerate(BULLET) if reference(table.get('ImpactEffects' if n == 0 else f'ImpactEffects[{n}]'))}
            if row: sides.append(row)
        if sides: return {**sides[0], **({'other_side': sides[1]} if len(sides) > 1 and sides[1] != sides[0] else {})}
    return None


def variants(source, classes):
    found = {}
    for path in sorted(classes):
        m = re.match(r'/Game/Equippables/Guns/[^/_]+/([^/]+)/[^/]+$', path)
        if not m or leaf(path).startswith('FXC_') or not any(at.startswith(GUN) and leaf(at) == 'Gun' for at in source.chain(path)): continue
        rows = states(source, path)
        if rows and m[1] not in found: found[m[1]] = {'asset_tuple_key': 'base:' + m[1], 'weapon_code': CODES.get(m[1], m[1]), 'weapon_class': path, 'states': rows, 'source_forced_silencer': any('Silenced' in leaf(s['fire_fxc']) for s in rows), 'silencer_attachments': [], 'fire_override_chain': []}
    return list(found.values())


# ---- muzzle flashes
def bindings(source, path):
    rows = []; own = {}
    for name in dict.fromkeys(item['Name'] for at in source.chain(path) for item in source.objects(at) if (item['Type'] or '').startswith(FIRING) and not item['Name'].startswith('Default__')):
        props = component(source, path, name)
        for key, value in props.items():
            if key not in VIEWS and isinstance(value, (str, int, float, bool)): own[key] = value
        for view in VIEWS:
            for row in plain(props.get(view) or []):
                particle = reference(row.get('FX'))
                if particle: rows.append({'perspective': view, 'particle': source.name(particle), 'attach_point': row.get('AttachPointName'), 'stability': row.get('StabilityRange'), 'error_type': row.get('ErrorType'), 'attach_vfx_camera': bool(row.get('AttachToVFX_Camera')),
                                          'spawn_transform': row.get('SpawnTransform'), 'particle_overrides': row.get('ParticleOverrides') or [], 'variant_color': row.get('VariantColor'), 'component': name})
    return {'fxc': path, 'native_properties': own, 'bindings': rows}


def spread(value, vector):
    """The smallest and largest value a baked distribution can give."""
    value = value or {}; a, b = (value.get(k) for k in (('MinValueVec', 'MaxValueVec') if vector else ('MinValue', 'MaxValue')))
    if vector and isinstance(a, dict) and isinstance(b, dict): a, b = ([float(v.get(k) or 0) for k in 'XYZ'] for v in (a, b))
    if (number(a) and number(b)) or isinstance(a, list): basis = 'smallest and largest stated value'
    else:
        table = value.get('Table') or {}; values = table.get('Values') or []; width = 3 if vector else 1; rows = [values[i:i + width] for i in range(0, len(values) - width + 1, width)]
        if not rows: return None
        a, b = [min(r[i] for r in rows) for i in range(width)], [max(r[i] for r in rows) for i in range(width)]; basis = 'smallest and largest value of the lookup table'
        if not vector: a, b = a[0], b[0]
    low, high = (([min(x, y) for x, y in zip(a, b)], [max(x, y) for x, y in zip(a, b)]) if vector else (min(a, b), max(a, b)))
    return {'min': low, 'max': high, 'basis': basis}


def flash(path, particle):
    emitters = []
    for e in particle['emitters']:
        def value(kind, field, vector=False):
            found = [r for m in e['modules'] if m['type'] == kind and m['properties'].get('bEnabled') is not False for r in [spread(m['properties'].get(field), vector)] if r]
            if not found: return None
            pick = (lambda f, k: [f(r[k][i] for r in found) for i in range(3)]) if vector else (lambda f, k: f(r[k] for r in found))
            return {'min': pick(min, 'min'), 'max': pick(max, 'max'), 'basis': found[0]['basis']}
        life = value('ParticleModuleLifetime', 'Lifetime')
        if life and life['min'] < 0: life = None
        on = e['enabled'] is not False and ((e['required'] or {}).get('properties') or {}).get('bEnabled') is not False
        emitters.append({'name': e.get('emitter') or e['name'], 'object_name': e['name'], 'enabled': on, 'enabled_basis': 'first detail level and its required module', 'required': e['required'] or {'properties': {}}, 'spawn': e['spawn'], 'typedata': e['typedata'], 'modules': e['modules'],
                         'lifetime_seconds': life, 'start_size_cm': value('ParticleModuleSize', 'StartSize', True), 'material_path': e['material']})
    return {'path': path, 'name': leaf(path), 'properties': particle['system'], 'emitters': emitters}


def switches(material): return {**material.get('switch_defaults', {}), **material['switches']}


def sprite(material, open_picture):
    """(picture path, how it was chosen, alpha rule) for a flash material, or None: its colour picture and where the opacity comes from."""
    named = {k: v for k, v in material['texture_params'].items()}; every = {k: v for k, v in material['textures'].items()}; blank = lambda path: all(len(set(open_picture(path)[2][c::4])) == 1 for c in range(3))
    pick = named.get('Emissive Color') and (named['Emissive Color'], 'the parameter Emissive Color')
    if not pick and named.get('Emissive_Base'):
        pick = (named['Emissive_Base'], 'the parameter Emissive_Base')
        if blank(named['Emissive_Base']) and named.get('Alpha_Base'): pick = (named['Alpha_Base'], 'the parameter Alpha_Base (Emissive_Base is one flat colour)')
    if not pick and named.get('Alpha'): pick = (named['Alpha'], 'the parameter Alpha')
    alone = sorted({v for v in every.values() if 'LUT' not in leaf(v)})
    if not pick and len(alone) == 1: pick = (alone[0], 'the only picture of the material')
    if not pick: return None
    return (*pick, 'alpha' if switches(material).get('Use Alpha Channel') is True else 'red')


def pictures(bundle, source, wanted, out):
    """The ready sprite pictures of the flash materials: the game's picture with its colours unchanged and one opacity channel."""
    cache = {}; rows = []; left = []; files = {}

    def open_picture(path):
        if path not in cache: cache[path] = png_pixels.read(long_path(source.file(path, '.png')).read_bytes())
        return cache[path]
    for path in sorted(wanted):
        material = bundle.materials.get(path); choice = sprite(material, open_picture) if material else None
        if not choice: left.append({'class': path, 'reason': 'flash material without one clear sprite picture'}); continue
        picture, how, alpha = choice; width, height, pixels = open_picture(picture); key = (picture, alpha)
        if max(width, height) > 4096: left.append({'class': path, 'reason': 'its picture is larger than 4096 pixels'}); continue
        if key not in files:
            if alpha == 'alpha': files[key] = out.add(source.file(picture, '.png'), 'textures')
            else:
                result = bytearray(pixels); result[3::4] = pixels[0::4]; data = png_pixels.write(width, height, bytes(result)); files[key] = out.write('textures/' + hashlib.sha256(data).hexdigest() + '.png', data)
        rows.append({'material_path': path, 'file': files[key], 'sha256': out.rows[files[key]], 'width': width, 'height': height, 'native_texture_path': picture, 'native_texture_selection': how,
                     'alpha_basis': 'the picture\'s own alpha channel (the material says so)' if alpha == 'alpha' else 'best guess: the picture\'s red channel (the material does not use its alpha channel)', 'scalars': material['scalars'], 'vectors': material['vectors'], 'switches': switches(material),
                     'textures': material['texture_params'], 'blend': material['blend']})
    return rows, left


# ---- character hits
def curve(source, path):
    data = source.main(path) or {}; keys = ((data.get('Properties') or {}).get('FloatCurve') or {}).get('Keys'); return {'Keys': keys} if keys else None


def selector(source, path):
    """The hit tables of the impact class: per body part and outcome the system, its size over distance and its direction."""
    props = plain(defaults(source, path)); tables = {}; curves = {}
    for name, table in props.items():
        if not isinstance(table, dict) or 'HeadDamage' not in table: continue
        tables[name] = {key: {'particle': ((table.get(key) or {}).get('ParticleSystem') or {}).get('ObjectPath'), 'distance_curve': ((table.get(key) or {}).get('ScaleDistance') or {}).get('ObjectPath'), 'orientation': (table.get(key) or {}).get('Orientation')} for key in HIT_KEYS}
    other = {k: v for k, v in props.items() if k.endswith('ByNormalizedDamage') or k == 'SplatterDistance'}
    for found in [package_of(row['distance_curve']) for table in tables.values() for row in table.values() if row['distance_curve']] + references(other):
        data = curve(source, found)
        if data: curves[source.name(found)] = data
    return {'source': path, 'selection_tables': tables, 'curves': curves, 'other_cdo': other, 'unresolved': 'Which table a viewer sees is decided in script; the non-blood tables are the ones used here.'}


# ---- wall impacts
def impact_tables(source, bundle, classes):
    result = {}
    for path in sorted(classes):
        if not re.match(r'/Game/Blueprints/Weapons/FXC_Impact', path): continue
        props = plain(defaults(source, path)); row = {'particles': {}, 'marks': {}}
        for key, into in (('ImpactParticleMap', 'particles'), ('ImpactParticle', 'particles'), ('ImpactDecalMap', 'marks'), ('ImpactDecal', 'marks')):
            for entry in props.get(key) or []:
                surface = str(entry.get('Key') or '').split('::')[-1]; value = entry.get('Value') or {}
                if into == 'particles':
                    particle = bundle.particle(value.get('ParticleSystem')) if value.get('ParticleSystem') else None
                    if particle: row[into][surface] = {'particle': particle, 'distance_curve': source.name(reference(value.get('ScaleDistance'))), 'orientation': value.get('Orientation')}
                else:
                    materials = [bundle.material(m) for m in ([value['DecalMaterial']] if value.get('DecalMaterial') else value.get('Mat') or []) if m]
                    if materials: row[into][surface] = {'materials': materials, 'distance_curve': source.name(reference(value.get('ScaleDistance'))), **{k: v for k, v in value.items() if k not in ('DecalMaterial', 'Mat', 'ScaleDistance')}}
        if row['particles'] or row['marks']: result[path] = row
    return result


def surfaces(source):
    """{physical material: surface number}; the number's name comes from the material of the same name, else it stays unnamed."""
    rows = {}
    for path in sorted(source.rows):
        if not re.match(r'/Game/Environment/PhysicalMaterials/M_', path) or not source.has(path): continue
        m = re.search(r'SurfaceType(\d+)$', str(((source.main(path) or {}).get('Properties') or {}).get('SurfaceType') or '')); rows[path] = int(m[1]) if m else 0
    return rows


def surface_names(numbers, named, enum):
    """{surface number: name}: from the game's own list when the export has it, otherwise by the materials' names."""
    if enum: return {str(k): v.split('::')[-1] for k, v in sorted(enum.items(), key=lambda x: int(x[0])) if not v.endswith('_MAX')}
    squeezed = {re.sub(r'[^a-z]', '', n.lower()): n for n in named}; return {str(number_): squeezed[key] for path, number_ in numbers.items() if (key := re.sub(r'[^a-z]', '', leaf(path)[2:].lower())) in squeezed}


def stage(source, classes, out, version, held=None):
    """Writes everything under `out` and returns (Bundle, Files, counts, left out). The caller writes the shared manifest."""
    everything = [p for p in source.rows if source.kind(p) == 'particle' and source.has(p)]; bundle = Bundle(source); guns = variants(source, classes); left = []
    bundle.build([c for c in classes if leaf(c).startswith('FXC_') or c == ORB or c.startswith('/Game/Characters/Global/')], sorted(everything)); impacts = impact_tables(source, bundle, classes); files = Files(out, held)
    # muzzle
    containers = sorted({f for v in guns for s in v['states'] for f in [s['fire_fxc'], *s['other_fire_fxc']]} | {c for c in classes if re.match(r'/Game/Equippables/Guns/[^/_]+/[^/]+/FXC_[^/]*(Fire|Burst)', c)})
    components = [row for row in (bindings(source, c) for c in containers) if row['bindings']]; systems = sorted({b['particle'] for c in components for b in c['bindings']})
    for path in systems:
        if path not in bundle.particles: left.append({'class': path, 'reason': 'flash system: ' + source.error(path)})
    particles = [flash(p, bundle.particles[p]) for p in systems if p in bundle.particles]; muzzle = Files(out / 'muzzle'); (out / 'muzzle').mkdir(parents=True, exist_ok=True)
    rows, missing = pictures(bundle, source, {e['material_path'] for p in particles for e in p['emitters'] if e['enabled'] and e['material_path'] and not e['typedata']}, muzzle); left += missing
    write_json(out / 'muzzle' / 'materials-manifest.json', {'schema': 'mvm-native-effect-materials-1', 'replay_builds': [version], 'materials': rows, 'limits': 'One sprite picture per flash material; the material graph itself is not run.'})
    write_json(out / 'muzzle' / 'native-muzzle-profiles.json', {'schema': 'mvm-native-muzzle-profiles-1', 'replay_builds': [version], 'variants': guns, 'shots': [], 'components': components, 'particles': particles,
               'limits': ['Default guns only; a skin with its own firing effects needs its own set.', 'Which spread limits apply needs the shot\'s inaccuracy, which a replay does not state.']})
    # hits
    hits = None
    if source.has(CHARACTER_HIT):
        tables = selector(source, CHARACTER_HIT); nine = sorted({source.name(package_of(tables['selection_tables'][t][k]['particle'])) for t in HIT_TABLES for k in HIT_KEYS if (tables['selection_tables'].get(t) or {}).get(k, {}).get('particle')})
        small = Bundle(source); small.build([], nine); hit_files = Files(out / 'hits', held if held is not None else files.shared); (out / 'hits').mkdir(); hits = finish(small, hit_files, 'generated hits'); document = hit_files.rows.pop('native-vfx.json')
        if source.has(NEGATED_HIT): tables['negated_tables'] = selector(source, NEGATED_HIT)['selection_tables']
        write_json(out / 'hits' / 'confirmed-character-selector.json', tables); hit_files.rows['confirmed-character-selector.json'] = sha256(out / 'hits' / 'confirmed-character-selector.json')
        write_json(out / 'hits' / 'manifest.json', {'schema': 'mvm-native-vfx-manifest-1', 'replay_builds': [version], 'native-vfx.json': document, 'files': [{'file': n, 'sha256': d} for n, d in sorted(hit_files.rows.items())]})
    else: left.append({'class': leaf(CHARACTER_HIT), 'reason': source.error(CHARACTER_HIT)})
    # impacts
    bullets = {s['projectile'] for v in guns for s in v['states'] if s['projectile']}; numbers = surfaces(source); named = {n for row in impacts.values() for table in row.values() for n in table}
    curves = {p: c for p in sorted({e.get('distance_curve') for row in impacts.values() for table in row.values() for e in table.values()} - {None}) for c in [curve(source, p)] if c}
    (out / 'impacts').mkdir(exist_ok=True)
    write_json(out / 'impacts' / 'world-impacts.json', {'schema': 'mvm-world-impacts-1', 'replay_builds': [version], 'surface_names': surface_names(numbers, named, source.enums.get('EAresSurfaceType')), 'physical_materials': numbers, 'classes': impacts, 'curves': curves,
               'bullets': {b: row for b in sorted(bullets) for row in [bullet_impacts(source, b)] if row}, 'guns': {v['weapon_code']: {s['state']: s['projectile'] for s in v['states']} for v in guns},
               'limits': 'The slot names of a bullet (entry, stop, reentry, reentry_stop, exit) are read from the class names in them. The surface Default is the game\'s own entry for an unlisted surface.'})
    counts = {'guns': len(guns), 'flash_containers': len(components), 'flash_systems': len(particles), 'flash_pictures': len(rows), 'hits': hits, 'impact_classes': len(impacts), 'surfaces': len(named)}
    return bundle, files, counts, left
