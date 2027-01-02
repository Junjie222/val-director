"""Turns one agent's EffectAssetExport into the effect bundle the program reads (schema mvm-native-vfx-1): every ability class with
its inherited components, every effect container, the Cascade particle systems they use, material parameters with their parent
defaults, pictures and meshes. Values are the game's own; nothing is invented. What is missing is listed with its reason."""
import hashlib, json, math, os, re, sys
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parent.parent / 'mapkit'))
from mk_common import long_path, sha256  # noqa: E402
from effect_looks import Looks  # noqa: E402
from effect_source import accepted, inner_name, leaf, package_of, reference  # noqa: E402

DRAWN = ('StaticMeshComponent', 'ParticleSystemComponent', 'SkeletalMeshComponent', 'InstancedStaticMeshComponent')
# Property that carries each component field, so a child's template overrides only what it states itself.
FIELDS = {'location': ('RelativeLocation',), 'rotation': ('RelativeRotation',), 'scale': ('RelativeScale3D',), 'visible': ('bVisible',), 'hidden': ('bHiddenInGame',), 'auto_activate': ('bAutoActivate',),
          'particle': ('Template',), 'mesh': ('StaticMesh', 'SkeletalMesh'), 'materials': ('OverrideMaterials',), 'warmup': ('WarmupTime',)}
PERSPECTIVE = {'HUD_Particle_Template': 'HUD', 'EmitterTemplate1P': '1P', 'EmitterTemplate3P': '3P', 'AllyTemplate3P': '3P', 'EnemyTemplate3P': '3P', 'Template1P': '1P', 'ParticleTemplate': 'HUD', 'Template': 'component', 'EnemyTemplate': 'team-enemy', 'AllyTemplate': 'team-ally'}
ATTACH = {'1P': ('AttachPoint1P', 'EmitterOffset1P', 'EmitterRotation1P', 'EmitterScale1P'), '3P': ('AttachPoint3P', 'EmitterOffset3P', 'EmitterRotation3P', 'EmitterScale3P')}
SPAWNERS = {'Comp_FXC_SpawnParticle_Team': ('AllyTemplate', 'EnemyTemplate'), 'EffectParticlesComponent': ('AllyTemplate3P', 'EnemyTemplate3P')}
CAMERA_SOCKETS = ('Camera', 'CameraSocket', 'VFX_Camera', 'VFX_CameraSocket')
# World-actor effect containers spawned purely from blueprint script without a CDO FXC property.
ACTOR_FXC_LINKS = {
    '/game/characters/paprika/s0/ability_4/gameobject_paprika_4_pullblast': (
        ('ActiveTelegraphFXC', '/Game/Characters/Paprika/S0/Ability_4/FXC_Paprika_4_PullBlastTelegraph'),
    ),
    '/game/characters/paprika/s0/ability_x/gameobject_paprika_x_levitatezone': (
        ('ExplosionFXC', '/Game/Characters/Paprika/S0/Ability_X/FXC_PAPRIKADOME_X_Explosion'),
    ),
}
WALL = {'height': 'WallHeight', 'height_offset': 'MaxWallHeightOffset', 'end_padding': 'WallEndPadding', 'subdivisions': 'ClientNumSubdivisions', 'masked_side': 'MaskedSideOffset', 'masked_top': 'MaskedTopOffset'}
ALLIANCE = ('SetupAllianceParticles', 'SetupParticleAlliance', 'UpdateParticlePerspective', 'UpdateAllyEnemyFresnel')
COMPONENTS = '/Game/Characters/Components/'
SKELETONS = ('/Game/Characters/_Core/1P/Models/FP_Core_Skeleton', '/Game/Characters/_Core/3P/Models/Core_Skeleton')


def number(value): return isinstance(value, (int, float)) and not isinstance(value, bool)


def quat_to_rotator(q):
    """Converts a UE quaternion dict {X, Y, Z, W} to a UE rotator dict {Pitch, Yaw, Roll} in degrees."""
    if not isinstance(q, dict): return None
    x, y, z, w = (float(q.get(k, d)) for k, d in (('X', 0.0), ('Y', 0.0), ('Z', 0.0), ('W', 1.0)))
    n = math.sqrt(x * x + y * y + z * z + w * w)
    if n < 1e-12: return {'Pitch': 0.0, 'Yaw': 0.0, 'Roll': 0.0}
    x, y, z, w = x / n, y / n, z / n, w / n
    sing = z * x - w * y
    yaw_y = 2.0 * (w * z + x * y)
    yaw_x = 1.0 - 2.0 * (y * y + z * z)
    deg = 180.0 / math.pi
    if sing < -0.4999995:
        pitch = -90.0; yaw = math.atan2(yaw_y, yaw_x) * deg; roll = -yaw - 2.0 * math.atan2(x, w) * deg
    elif sing > 0.4999995:
        pitch = 90.0; yaw = math.atan2(yaw_y, yaw_x) * deg; roll = yaw - 2.0 * math.atan2(x, w) * deg
    else:
        pitch = math.asin(max(-1.0, min(1.0, 2.0 * sing))) * deg
        yaw = math.atan2(yaw_y, yaw_x) * deg
        roll = math.atan2(-2.0 * (w * x + y * z), 1.0 - 2.0 * (x * x + y * y)) * deg
    return {'Pitch': round(pitch, 6), 'Yaw': round(yaw, 6), 'Roll': round(roll, 6)}


def attach_transform(attach):
    """(bone, translation, rotation_deg, scale) extracted from an EffectParticlesComponent Attach3P/Attach1P struct."""
    if not isinstance(attach, dict): return None, None, None, None
    bone = attach.get('Bone')
    bone = bone if isinstance(bone, str) and bone and bone != 'None' else None
    rel = attach.get('RelativeTransform')
    if not isinstance(rel, dict): return bone, None, None, None
    loc = rel.get('Translation') if isinstance(rel.get('Translation'), dict) else None
    rot = quat_to_rotator(rel.get('Rotation')) if isinstance(rel.get('Rotation'), dict) else None
    scale = rel.get('Scale3D') if isinstance(rel.get('Scale3D'), dict) else None
    return bone, loc, rot, scale


def graph_switches(cached):
    """{name: value} of a graph's static switches: the parameter names of kind 7 beside their values."""
    names = [p.get('Name') for p in (cached.get('RuntimeEntries[7]') or {}).get('ParameterInfoSet') or []]; values = cached.get('StaticSwitchValues') or []
    return dict(zip(names, values)) if len(names) == len(values) else {}


class Bundle:
    def __init__(self, source):
        self.s = source; self.materials = {}; self.particles = {}; self.meshes = {}; self.actors = {}; self.fxc_spawns = {}; self.missing = {}; self.visiting = set(); self.hud = {}

    def need(self, path, kind):
        path = package_of(path)
        if path and path.startswith(('/Game/', '/Engine/')) and '/Console/' not in path: self.missing.setdefault(path, (kind, self.s.error(path) or ('not a flat picture' if kind == 'texture' else '')))

    def parent(self, path):
        found = self.s.name(self.s.parent(path)); return found if found and found.startswith('/Game/') and found != path else None  # a native parent is not part of a bundle

    def picture(self, path): return self.s.kind(path) == 'texture' and self.s.file(path, '.png') is not None
    def non_flat_texture(self, path):
        if self.s.file(path, '.dds') is not None: return True
        if (self.s.facts(path) or {}).get('Cube'): return True
        if any(item.get('Type') in ('TextureCube', 'TextureRenderTarget2D', 'TextureRenderTargetCube', 'CanvasRenderTarget2D') for item in self.s.objects(path)): return True
        name = leaf(path) or ''
        return 'TextureRenderTarget' in name or 'DepthTextureCapture' in name or name.startswith(('Ares_HDRI_', 'TC_CGSkies_'))
    def model(self, path): return self.s.kind(path) == 'mesh' and self.s.file(path, '.glb') is not None

    # ---- materials: the instance chain's own values first, then the root graph's defaults
    def material(self, ref):
        path = reference(ref) if isinstance(ref, dict) else package_of(ref)
        if not path: return None
        path = self.s.name(path)
        if path in self.materials: return path
        chain = []; at = path; textures = {}; named = {}; described = {}; scalars = {}; vectors = {}; switches = {}; low = ({}, {}, {}); blend = shading = clip = two_sided = dynamic = expression = None; graph = {}
        for _ in range(10):
            data = self.s.main(at) if self.s.kind(at) == 'material' else None
            if data is None: self.need(at, 'material'); chain.append({'path': at, 'missing': True}); break
            props = data.get('Properties') or {}; kind = data.get('Type'); over = props.get('BasePropertyOverrides') or {}; chain.append({'path': at, 'type': kind}); root = kind == 'Material'
            for p in props.get('ScalarParameterValues') or []: scalars.setdefault(p['ParameterInfo']['Name'], p['ParameterValue'])
            for p in props.get('VectorParameterValues') or []: vectors.setdefault(p['ParameterInfo']['Name'], p['ParameterValue'])
            for p in props.get('TextureParameterValues') or []:
                found = reference(p.get('ParameterValue'))
                if found: textures.setdefault(p['ParameterInfo']['Name'], self.s.name(found)); named.setdefault(p['ParameterInfo']['Name'], self.s.name(found))
            for p in (props.get('StaticParametersRuntime') or props.get('StaticParameters') or {}).get('StaticSwitchParameters') or []: switches.setdefault((p.get('ParameterInfo') or {}).get('Name'), p.get('Value'))
            about = self.s.description(at); values = about.get('Parameters') or {}
            for into, key in zip(low, ('Scalars', 'Colors', 'Switches')):
                for name, value in (values.get(key) or {}).items(): into.setdefault(name, value)
            for name, value in (about.get('Textures') or {}).items():
                found = package_of(value) if isinstance(value, str) else None
                if found and name != leaf(found) and not (name.startswith('PM_') and found.startswith('/Engine/')): described.setdefault(name, self.s.name(found))
            # An instance's override counts only when its flag is set; a set flag without a value means the engine's default.
            if root:
                if clip is None: clip = props.get('OpacityMaskClipValue', 0.3333)
                if two_sided is None: two_sided = bool(props.get('TwoSided', False))
                blend = blend or props.get('BlendMode') or 'EBlendMode::BLEND_Opaque'; shading = shading or props.get('ShadingModel') or 'EMaterialShadingModel::MSM_DefaultLit'
                for texture in data.get('ReferencedTextures') or []:
                    found = reference(texture)
                    if found and not found.startswith('/Engine/'): textures.setdefault('__referenced__' + leaf(found), self.s.name(found))  # the engine's own grids and test pictures only fill unused inputs
                cached = data.get('CachedExpressionData') or {}; graph = graph_switches(cached)
                if isinstance(cached.get('DynamicParameterNames'), list): dynamic = [str(x) for x in cached['DynamicParameterNames']]
                if cached.get('DynamicParameterNames') or cached.get('FunctionInfos'):
                    expression = {'dynamic_parameters': list(cached.get('DynamicParameterNames') or []), 'functions': sorted({reference((f or {}).get('Function')) for f in cached.get('FunctionInfos') or []} - {None})}
                break
            if clip is None and over.get('bOverride_OpacityMaskClipValue'): clip = over.get('OpacityMaskClipValue', 0.3333)
            if two_sided is None and over.get('bOverride_TwoSided'): two_sided = bool(over.get('TwoSided', False))
            if blend is None and over.get('bOverride_BlendMode'): blend = over.get('BlendMode') or 'EBlendMode::BLEND_Opaque'
            if shading is None and over.get('bOverride_ShadingModel'): shading = over.get('ShadingModel') or 'EMaterialShadingModel::MSM_DefaultLit'
            parent = reference(props.get('Parent'))
            if not parent: break
            at = self.s.name(parent)
        for into, found in zip((scalars, vectors, switches), low):
            for name, value in found.items(): into.setdefault(name, value)
        for name, found in described.items(): named.setdefault(name, found)
        for found in {*textures.values(), *named.values()}:
            if not self.picture(found) and not self.non_flat_texture(found): self.need(found, 'texture')
        result = {'chain': chain, 'blend': blend or 'EBlendMode::BLEND_Opaque', 'shading': shading or 'EMaterialShadingModel::MSM_DefaultLit', 'scalars': scalars, 'vectors': vectors,
                  'textures': {k: v for k, v in textures.items() if self.picture(v)}, 'switches': switches, 'clip': clip, 'two_sided': two_sided, 'texture_params': {k: v for k, v in named.items() if self.picture(v)}}
        if graph: result['switch_defaults'] = graph  # what the graph uses for a switch no instance states
        if expression: result['expression'] = expression
        if dynamic is not None: result['dynamic_names'] = dynamic
        self.materials[path] = result; return path

    # ---- particle systems: every emitter's first detail level, modules verbatim
    def particle(self, ref):
        path = reference(ref) if isinstance(ref, dict) else package_of(ref)
        if not path: return None
        path = self.s.name(path)
        if path in self.particles: return path
        system = self.s.main(path) if self.s.kind(path) == 'particle' else None
        if system is None: self.need(path, 'particle'); return path
        props = system.get('Properties') or {}; emitters = []

        def baked(value):
            # A distribution the cook left without a lookup table is evaluated from its own object, kept beside it as 'Resolved'.
            if isinstance(value, list): return [baked(x) for x in value]
            if not isinstance(value, dict): return value
            out = {k: baked(x) for k, x in value.items()}; source = value.get('Distribution'); table = value.get('Table') or {}
            if isinstance(source, dict) and source.get('ObjectPath') and not (table.get('Values') and table.get('EntryCount', 1) != 0):
                found = self.s.resolve(path, source)
                if found: out['Resolved'] = {'Type': found.get('Type'), 'Properties': found.get('Properties') or {}}
            return out

        def module(ref):
            found = self.s.resolve(path, ref) if ref else None
            return {'type': found.get('Type'), 'name': found.get('Name'), 'properties': baked(found.get('Properties') or {})} if found else None

        for item in props.get('Emitters') or []:
            emitter = self.s.resolve(path, item)
            if not emitter: continue
            own = emitter.get('Properties') or {}; levels = own.get('LODLevels') or []; level = self.s.resolve(path, levels[0]) if levels else None
            if not level: continue
            level = level.get('Properties') or {}; required, spawn, typedata = (module(level.get(k)) for k in ('RequiredModule', 'SpawnModule', 'TypeDataModule')); modules = [m for m in map(module, level.get('Modules') or []) if m]
            material = self.material(((required or {}).get('properties') or {}).get('Material')) if ((required or {}).get('properties') or {}).get('Material') else None
            if typedata and typedata['type'] == 'ParticleModuleTypeDataMesh': self.mesh(typedata['properties'].get('Mesh'))
            for m in modules:
                for override in m['properties'].get('MeshMaterials') or []: self.material(override)
            emitters.append({'name': emitter.get('Name'), 'type': emitter.get('Type'), 'enabled': level.get('bEnabled', True), 'emitter': own.get('EmitterName'), 'required': required, 'spawn': spawn, 'typedata': typedata, 'modules': modules, 'material': material})
        slots = {x['Name']: self.material(x['Material']) for x in props.get('NamedMaterialSlots') or [] if isinstance(x, dict) and x.get('Name') and isinstance(x.get('Material'), dict)}
        self.particles[path] = {'emitters': emitters, 'named_slots': slots, 'system': {k: props[k] for k in ('SystemUpdateMode', 'UpdateTime_FPS', 'WarmupTime', 'Delay', 'bOrientZAxisTowardCamera', 'FixedRelativeBoundingBox') if k in props}}
        return path

    def mesh(self, ref):
        path = reference(ref) if isinstance(ref, dict) else package_of(ref)
        if not path: return None
        path = self.s.name(path)
        if path in self.meshes: return path
        if not self.model(path): self.need(path, 'mesh'); return path
        slots = [package_of(slot.get('Material')) for slot in (self.s.facts(path) or {}).get('MaterialSlots') or []]; self.meshes[path] = {'glb': True, 'slots': [self.material(slot) if slot else None for slot in slots]}
        return path

    # ---- classes
    def fxc_reference(self, value):
        found = reference(value, 'BlueprintGeneratedClass'); return self.s.name(found) if found and inner_name(value.get('ObjectName')).startswith('FXC_') else None

    def curve(self, value):
        path = reference(value, 'CurveFloat')
        if not path: return None
        data = self.s.main(path)
        if data is None: self.need(path, 'curve'); return None
        return {'path': path, 'keys': [{'time': k.get('Time'), 'value': k.get('Value'), 'interp': k.get('InterpMode')} for k in ((data.get('Properties') or {}).get('FloatCurve') or {}).get('Keys') or []]}

    def script(self, path, objects):
        """What only the class's script names: assets of its list of used assets, and effect classes, that no object of it mentions."""
        uses = self.s.uses(path); said = json.dumps(objects) if uses else ''; found = {}
        for kind, used in uses:
            if f'"{used}.' in said: continue
            if leaf(used).startswith('FXC_') and used != self.s.name(path):
                if self.s.objects(used): self.actor(used); found.setdefault('effects', []).append(used)
                continue
            key, read = ('particles', self.particle) if kind == 'ParticleSystem' else ('meshes', self.mesh) if kind in ('StaticMesh', 'SkeletalMesh') else ('materials', self.material) if kind.startswith('Material') else (None, None)
            if key and (name := read(used)): found.setdefault(key, []).append(name)
        return found

    def component_props(self, path, name, data, depth=0):
        """A component's properties merged over its Template chain (and same-named parent-class component defaults)."""
        props = dict((data or {}).get('Properties') or {}); template = (data or {}).get('Template') or {}
        if depth < 10 and isinstance(template, dict) and template.get('ObjectPath') and self.s.has(template['ObjectPath']):
            found = self.s.resolve(template['ObjectPath'], template)
            if found and found is not data:
                for k, v in self.component_props(template['ObjectPath'], found.get('Name') or name, found, depth + 1).items():
                    props.setdefault(k, v)
        if depth == 0:
            for parent in (self.s.chain(path) or ())[1:]:
                base = self.s.named(parent, name)
                if base and base is not data:
                    for k, v in self.component_props(parent, name, base, 1).items():
                        props.setdefault(k, v)
        return props

    def actor(self, path):
        path = self.s.name(path)
        if not path or path in self.actors or path in self.visiting: return
        if not self.s.objects(path): self.need(path, 'class'); self.actors[path] = {'missing': True}; return
        self.visiting.add(path); objects = [(item['Name'], item.get('Data') or {}) for item in self.s.objects(path)]; nodes = {}; components = []; other = []; spawners = []; states = []; wall = {}; script = self.script(path, objects)
        for name, data in objects:
            if name.startswith('SCS_Node'):
                node = data.get('Properties') or {}; nodes[name] = (inner_name((node.get('ComponentTemplate') or {}).get('ObjectName')), [inner_name(c.get('ObjectName')) for c in node.get('ChildNodes') or []])
        above = {nodes[child][0]: template for template, children in nodes.values() for child in children if child in nodes}
        for name, data in objects:
            kind = data.get('Type') or ''; props = data.get('Properties') or {}
            if kind in DRAWN:
                c = {'name': name, 'type': kind, 'parent': above.get(name), 'location': props.get('RelativeLocation'), 'rotation': props.get('RelativeRotation'), 'scale': props.get('RelativeScale3D'), 'visible': props.get('bVisible', True),
                     'hidden': props.get('bHiddenInGame', False), 'auto_activate': props.get('bAutoActivate', True), 'warmup': props.get('WarmupTime'), '_keys': set(props)}
                if kind == 'ParticleSystemComponent': c['particle'] = self.particle(props.get('Template')) if props.get('Template') else None
                else: c['mesh'] = self.mesh(props.get('StaticMesh') or props.get('SkeletalMesh')); c['materials'] = [self.material(m) if m else None for m in props.get('OverrideMaterials') or []]
                components.append(c)
            elif name.endswith('_GEN_VARIABLE') and kind != 'SceneComponent':
                # Sound, montage, state and movement components are not drawn; their names tell a silent container from a missing one.
                entry = {'name': name, 'type': kind, 'assets': sorted({leaf(v['ObjectPath']) for v in props.values() if isinstance(v, dict) and isinstance(v.get('ObjectPath'), str) and v['ObjectPath'].startswith('/Game/')})}
                fxc = {k: v for k, v in ((k, self.fxc_reference(v)) for k, v in props.items()) if v}; move = {k: props[k] for k in ('ProjectileSpeed', 'ProjectileGravityScale', 'InitialSpeed', 'MaxSpeed') if number(props.get(k))}
                if fxc: entry['fxc'] = fxc
                if move and 'Movement' in kind: entry['movement'] = move
                if kind == 'BoxComponent' and props.get('BoxExtent'): entry['box'] = {'half': props['BoxExtent'], 'middle': props.get('RelativeLocation')}
                other.append(entry)
            if kind == 'WallMesh': wall = {key: props[field] for key, field in WALL.items() if number(props.get(field))}
            if 'TimerLength' in props:
                states.append({'name': name, 'type': kind, 'timer': props.get('TimerLength'), 'effects': [reference(((e or {}).get('Effect') or {}).get('EffectType')) for e in props.get('StateEffects') or []],
                               'buffs': [reference((b or {}).get('BuffClass')) for b in props.get('StateBuffs') or []]})
        defaults = self.s.defaults(path); scalars = {k: v for k, v in defaults.items() if number(v)}; flags = {k: v for k, v in defaults.items() if isinstance(v, bool)}
        templates = {k: self.particle(v) for k, v in defaults.items() if reference(v, 'ParticleSystem')}
        curves = {name: data.get('Properties') or {} for name, data in objects if name.startswith('CurveFloat') or name.endswith('_Template') and data.get('Type') == 'TimelineTemplate'}
        fxc = {k: v for k, v in ((k, self.fxc_reference(v)) for k, v in defaults.items()) if v}; curve_refs = {k: v for k, v in ((k, self.curve(v)) for k, v in defaults.items()) if v}
        synth_fxc = {}
        for name, data in objects:
            if name.startswith('Default__'): continue
            kind = data.get('Type') or ''; props = data.get('Properties') or {}
            for key in ('AppliedFXC', 'EffectClass'):
                if self.fxc_reference(props.get(key)): fxc[f'{key}:{name}'] = self.fxc_reference(props[key])
            if any(reference(props.get(k), 'ParticleSystem') for k in ('EnemyTemplate', 'AllyTemplate')):
                spawners.append({'component': name, 'type': kind, 'ally': self.particle(props.get('AllyTemplate') or {}), 'enemy': self.particle(props.get('EnemyTemplate') or {}), 'scale': props.get('Scale'), 'offset': props.get('Offset'),
                                 'rotation': props.get('Rotation'), 'stop_on_effect_stop': props.get('StopEmitterOnEffectStop'), 'stop_behavior': props.get('StopEffectBehavior')})
            if kind == 'FlashbangExplosion_PopFlash_C' or any(reference(props.get(k), 'ParticleSystem') for k in ('FlashVFX', 'FlashVFX_FOE')):
                ally_ps = self.particle(props.get('FlashVFX') or {}); enemy_ps = self.particle(props.get('FlashVFX_FOE') or {}) or ally_ps
                if ally_ps or enemy_ps:
                    spawners.append({'component': name, 'type': kind, 'ally': ally_ps, 'enemy': enemy_ps, 'scale': None, 'offset': None, 'rotation': None, 'stop_on_effect_stop': None, 'stop_behavior': None})
                    synth_key = f'{path}_FlashbangExplosion'
                    synth_scalars = {'InitialLifeSpan': float(props['FlashGrenadeDuration'])} if number(props.get('FlashGrenadeDuration')) and props['FlashGrenadeDuration'] > 0 else {}
                    self.fxc_spawns[synth_key] = {'spawners': [{'component': name, 'type': kind, 'ally': ally_ps, 'enemy': enemy_ps, 'from': path}], 'scalars': synth_scalars, 'super': None}
                    synth_fxc['DestroyedFlashExplosionFXC'] = synth_key
        for fxc_key, target in ACTOR_FXC_LINKS.get(path.lower(), ()):
            if self.s.has(target): fxc.setdefault(fxc_key, self.s.name(target))
        for key, field in (('ally', 'AllyOpaqueMaterial'), ('enemy', 'EnemyOpaqueMaterial')):
            if defaults.get(field): wall[key] = self.material(defaults[field])
        for found in list(fxc.values()): self.actor(found)
        fxc.update(synth_fxc)
        duration = ((defaults.get('DurationMagnitude') or {}).get('ScalableFloatMagnitude') or {}).get('Value')
        if number(duration): scalars['DurationMagnitude'] = duration
        parent = self.parent(path)
        if parent:
            self.actor(parent); base = self.actors.get(parent) or {'missing': True}
            if not base.get('missing'):
                own = {c['name']: c for c in components}; merged = []
                for c in base['components']:
                    c = {**c, 'inherited_from': parent}; mine = own.pop(c['name'], None)
                    if mine: c.update({k: mine[k] for k, keys in FIELDS.items() if k in mine and any(x in mine['_keys'] for x in keys)})
                    merged.append(c)
                components = merged + list(own.values()); mine = {o['name'] for o in other}; other = [o for o in base['other_components'] if o['name'] not in mine] + other
                scalars, flags, curves, templates, fxc, curve_refs = ({**(base.get(k) or {}), **v} for k, v in (('scalars', scalars), ('flags', flags), ('curves', curves), ('templates', templates), ('fxc', fxc), ('curve_refs', curve_refs)))
                wall = {**(base.get('wall') or {}), **wall}; script = {key: list(dict.fromkeys([*(base.get('script') or {}).get(key, []), *script.get(key, [])])) for key in {**(base.get('script') or {}), **script}}
                mine = {x['component'] for x in spawners}; spawners = [x for x in base.get('spawners') or [] if x['component'] not in mine] + spawners
        self.actors[path] = result = {'components': components, 'scalars': scalars, 'flags': flags, 'curves': curves, 'templates': templates, 'parent': parent, 'other_components': other}
        for key, value in (('fxc', fxc), ('spawners', spawners), ('curve_refs', curve_refs), ('states', states), ('wall', wall), ('script', script), ('alliance', sorted(name for name, _ in objects if name in ALLIANCE))):
            if value: result[key] = value
        self.visiting.discard(path)

    # ---- effect containers: particles on a player or the screen
    def container_particles(self, path):
        if path in self.hud: return self.hud[path]
        self.hud[path] = []; own = []; raw = {}
        for item in self.s.objects(path):
            data = item.get('Data') or {}
            props = self.component_props(path, item['Name'], data) if item.get('Type') == 'EffectParticlesComponent' else (data.get('Properties') or {})
            raw[item['Name']] = props
            for key, perspective in PERSPECTIVE.items():
                if not reference(props.get(key), 'ParticleSystem'): continue
                if key in ('AllyTemplate3P', 'EnemyTemplate3P') and props.get('bShowIn3P') is False: continue
                if key == 'Template1P' and props.get('bShowIn1P') is False: continue
                attach, offset, rotation, scale = ATTACH.get(perspective, (None,) * 4)
                bone, rel_t, rel_r, rel_s = attach_transform(props.get('Attach3P') if key in ('AllyTemplate3P', 'EnemyTemplate3P') else props.get('Attach1P') if key == 'Template1P' else None)
                start_active = props.get('StartActive', True)
                if props.get('bAutoStart') is False or props.get('bAutoActivate') is False: start_active = False
                own.append({'component': item['Name'], 'particle': self.particle(props[key]), 'offset': props.get('ParticleOffset') or rel_t, 'socket': props.get('AttachSocket'),
                            'attach_camera': props.get('Attach1PEffectToCamera', key.startswith('HUD') or (key == 'Template1P' and bone in CAMERA_SOCKETS)), 'key': key,
                            'perspective': perspective, 'attach_point': (props.get(attach) if attach else None) or bone, 'emitter_offset': (props.get(offset) if offset else None) or rel_t,
                            'emitter_rotation': (props.get(rotation) if rotation else None) or rel_r, 'emitter_scale': (props.get(scale) if scale else None) or rel_s,
                            'duration': props.get('ParticleDuration'), 'type': item['Type'], 'start_active': start_active, 'cosmetic_mesh': props.get('AttachToCosmeticMesh', False)})
        parent = (self.actors.get(path) or {}).get('parent'); inherited = []
        if parent and parent in self.actors and leaf(parent).startswith('FXC_'):
            mine = {(h['component'], h['key']) for h in own}
            for h in self.container_particles(parent):
                if (h['component'], h['key']) in mine: continue
                h = {**h, 'inherited_from': h.get('inherited_from') or parent}; props = raw.get(h['component']) or {}
                if 'ParticleDuration' in props: h['duration'] = props['ParticleDuration']
                if 'ParticleOffset' in props: h['offset'] = props['ParticleOffset']
                inherited.append(h)
        self.hud[path] = inherited + own; return self.hud[path]

    # ---- effect containers a world actor plays
    def container_spawns(self, path, depth=0):
        path = self.s.name(path)
        if path in self.fxc_spawns: return self.fxc_spawns[path]
        self.fxc_spawns[path] = None
        if not self.s.objects(path): self.need(path, 'class'); return None
        parent = self.parent(path); base = self.container_spawns(parent, depth + 1) if parent and depth < 8 else None
        entries = {e['component']: dict(e) for e in (base or {}).get('spawners', [])}
        for item in self.s.objects(path):
            name = item['Name']; kind = item['Type'] or ''; data = item.get('Data') or {}; spawner = next((k for k in SPAWNERS if kind.startswith(k)), None)
            if spawner is None and kind not in DRAWN[:3]: continue
            props = self.component_props(path, name, data) if spawner == 'EffectParticlesComponent' else (data.get('Properties') or {})
            e = entries.get(name) or {'component': name, 'type': spawner or kind}
            if spawner:
                for key, field in zip(SPAWNERS[spawner], ('ally', 'enemy')):
                    if reference(props.get(key), 'ParticleSystem'): e[field] = self.particle(props[key])
                copy = (('Offset', 'location'), ('Rotation', 'rotation'), ('Scale', 'scale'), ('StopEmitterOnEffectStop', 'stop_on_effect_stop'), ('bAutoStart', 'auto_start'), ('bAutoActivate', 'auto_start'), ('bShowIn1P', 'show_in_1p'))
                if spawner == 'EffectParticlesComponent':
                    bone, rel_t, rel_r, rel_s = attach_transform(props.get('Attach3P'))
                    if bone: e['bone'] = bone
                    if rel_t: e['location'] = rel_t
                    if rel_r: e['rotation'] = rel_r
                    if rel_s: e['scale'] = rel_s
            else:
                if kind == 'ParticleSystemComponent' and isinstance(props.get('Template'), dict): e['ally'] = e['enemy'] = self.particle(props['Template'])
                if isinstance(props.get('StaticMesh') or props.get('SkeletalMesh'), dict): e['mesh'] = self.mesh(props.get('StaticMesh') or props.get('SkeletalMesh'))
                copy = (('RelativeLocation', 'location'), ('RelativeRotation', 'rotation'), ('RelativeScale3D', 'scale'), ('bAutoActivate', 'auto_start'), ('bVisible', 'visible'))
            for key, field in copy:
                if key in props: e[field] = props[key]
            e['from'] = path; entries[name] = e
        # A component <X> with a sibling <X>_Foe is one spawner in two colours; the pairing is read from the names.
        for name in [n for n in entries if entries[n].get('type') == 'ParticleSystemComponent']:
            stem = name.replace('_GEN_VARIABLE', '').lower()
            if stem.endswith('_foe') or name not in entries: continue
            foe = next((n for n in entries if n != name and entries[n].get('type') == 'ParticleSystemComponent' and n.replace('_GEN_VARIABLE', '').lower() == stem + '_foe'), None)
            if foe and entries[foe].get('ally'): entries[name]['enemy'] = entries[foe]['ally']; entries[name]['foe_component'] = foe; del entries[foe]
        # One system for both sides with an enemy-coloured twin that no other component shows: an enemy sees the twin.
        for e in entries.values():
            twin = self.foe_sibling(e['ally']) if e.get('type') == 'ParticleSystemComponent' and e.get('ally') and e['ally'] == e.get('enemy') else None
            if twin and not any(twin in (x.get('ally'), x.get('enemy')) for x in entries.values()): e['enemy'] = twin; e['enemy_by_name'] = True
        scalars = {**(base or {}).get('scalars', {}), **{k: v for k, v in self.s.defaults(path).items() if number(v)}}
        self.fxc_spawns[path] = {'spawners': [e for e in entries.values() if e.get('ally') or e.get('enemy') or e.get('mesh')], 'scalars': scalars, 'super': parent}
        return self.fxc_spawns[path]

    def foe_sibling(self, path):
        """The enemy-coloured system beside this one (<name>_FOE, or <name>_FOE_VFX for <name>_VFX); which one shows is decided in script, so the pairing comes from the names."""
        folder, stem = path.rsplit('/', 1)
        for name in [stem + '_FOE'] + ([stem[:-4] + '_FOE_VFX'] if stem.lower().endswith('_vfx') else []):
            if self.s.has(f'{folder}/{name}') and self.s.kind(f'{folder}/{name}') == 'particle': return self.particle(f'{folder}/{name}')
        return None

    def build(self, classes, extra_particles=()):
        for path in classes: self.actor(path)
        for path in [p for p in self.actors if leaf(p).startswith('FXC_')]:
            if not self.actors[path].get('missing'): self.actors[path]['hud'] = self.container_particles(path)
        for path in list(self.actors):
            if self.actors[path].get('missing') or leaf(path).startswith('FXC_'): continue
            chain = []; at = path
            while at and at in self.actors and at not in chain and len(chain) < 12: chain.append(at); at = self.actors[at].get('parent')
            fxc = {k: found for c in reversed(chain) for k, found in ((k, self.fxc_reference(v)) for k, v in self.s.defaults(c).items()) if found}
            for o in self.actors[path].get('other_components') or []:
                for k, v in (o.get('fxc') or {}).items(): fxc[o['name'].replace('_GEN_VARIABLE', '') + '.' + k] = v
            merged_fxc = {**self.actors[path].get('fxc', {}), **fxc}
            if merged_fxc:
                self.actors[path]['fxc'] = merged_fxc
                for found in merged_fxc.values(): self.container_spawns(found)
        for path in extra_particles: self.particle(path)
        for actor in list(self.actors.values()):
            foe = {c['name']: f for c in actor.get('components') or [] if c.get('particle') in self.particles for f in [self.foe_sibling(c['particle'])] if f and f in self.particles}
            if foe: actor['foe_variants'] = foe
            for c in actor.get('components') or []: c.pop('_keys', None)
        for path in list(self.particles): self.foe_sibling(path)  # the program looks for the twin of any effect by its name

    def component_classes(self):
        return {path: self.s.defaults(path) for path in sorted(self.s.rows) if path.startswith(COMPONENTS) and leaf(path).startswith('Comp_FXC_') and self.s.has(path)}

    def sockets(self):
        found = {}
        for path in SKELETONS:
            rows = {}
            for item in self.s.objects(path):
                p = (item.get('Data') or {}).get('Properties') or {}
                if item['Type'] == 'SkeletalMeshSocket' and p.get('SocketName') and p.get('BoneName'): rows[p['SocketName']] = {'bone': p['BoneName'], 'location': p.get('RelativeLocation'), 'rotation': p.get('RelativeRotation'), 'scale': p.get('RelativeScale')}
            if rows: found[path] = rows
            else: self.need(path, 'skeleton')
        return found


class Files:
    """The binary files of a bundle folder, stored once under their hash. A file another agent already has is the same file on disk."""
    def __init__(self, folder, shared=None): self.folder = Path(folder); self.shared = shared if shared is not None else {}; self.rows = {}; self.hashes = {}

    def add(self, source, sub):
        source = Path(source); key = str(source); digest = self.hashes.get(key) or sha256(long_path(source)); self.hashes[key] = digest; name = f'{sub}/{digest}{source.suffix.lower()}'
        if name not in self.rows:
            target = self.folder / name
            if not target.exists(): link(self.shared.get(digest) or source, target)
            self.shared.setdefault(digest, target); self.rows[name] = digest
        return name

    def text(self, text, sub, ending):
        data = text.encode('utf-8'); name = f'{sub}/{hashlib.sha256(data).hexdigest()}{ending}'
        return name if name in self.rows else self.write(name, data)

    def write(self, name, data):
        target = self.folder / name; target.parent.mkdir(parents=True, exist_ok=True); target.write_bytes(data); self.rows[name] = sha256(target); return name


def link(source, target):
    target = Path(target); target.parent.mkdir(parents=True, exist_ok=True)
    try: os.link(long_path(source), long_path(target))
    except OSError:
        import shutil; shutil.copyfile(long_path(source), long_path(target))


def finish(bundle, files, tag, extra=None):
    """Writes the pictures, meshes and native-vfx.json of a built bundle; returns the document's counts."""
    s = bundle.s; used = {}

    def picture(path):
        if path not in used:
            source = s.file(path, '.png'); why = accepted(source); facts = s.facts(path) or {}
            if why: bundle.missing[path] = ('texture', why)
            used[path] = None if why else {'path': path, 'file': files.add(source, 'textures'), 'srgb': bool(facts.get('SRGB', True)), 'compression': (facts.get('Compression') or 'TC_Default').split('::')[-1]}
        return used[path]
    looks = Looks(s, files); looks.walls = {m for a in bundle.actors.values() if a.get('wall') for m in (a['wall'].get('ally'), a['wall'].get('enemy'), *(a.get('script') or {}).get('materials', [])) if m}
    for system in bundle.particles.values():  # a mark on the ground can name the setting its particle's colour goes into
        for own in ((e.get('typedata') or {}).get('properties') or {} for e in system.get('emitters') or []):
            if own.get('bIsDecal') and own.get('DecalColorName') not in (None, 'None'): looks.open.setdefault(own['DecalColorName'], 'c')
    for path, m in bundle.materials.items(): looks.add(path, m)
    looks.teams(bundle.particles, bundle.meshes)
    for m in bundle.materials.values():
        for key in ('textures', 'texture_params'): m[key] = {k: found for k, found in ((k, picture(v)) for k, v in m[key].items()) if found}
    for path, mesh in bundle.meshes.items():
        source = s.file(path, '.glb'); why = accepted(source)
        if why: bundle.missing[path] = ('mesh', why)
        mesh['file'] = None if why else files.add(source, 'meshes')
    document = {'schema': 'mvm-native-vfx-1', 'tag': tag, 'component_classes': bundle.component_classes(), 'skeleton_sockets': bundle.sockets(), 'actors': bundle.actors, 'fxc_spawns': {k: v for k, v in bundle.fxc_spawns.items() if v},
                'particles': bundle.particles, 'materials': bundle.materials, 'meshes': bundle.meshes, 'looks': looks.document(), **(extra or {}),
                'evidence': 'Read from the installed game: class descriptions, parameters, pictures and meshes. The program translates the particle systems and material graphs.'}
    files.write('native-vfx.json', json.dumps(document, separators=(',', ':'), ensure_ascii=False).encode('utf-8'))
    return {'actors': len(bundle.actors), 'fxc_spawns': len(document['fxc_spawns']), 'particles': len(bundle.particles), 'emitters': sum(len(p['emitters']) for p in bundle.particles.values()), 'materials': len(bundle.materials),
            'meshes': len(bundle.meshes), 'looks': len(looks.rows), 'pictures': len([v for v in used.values() if v]), 'missing': len(bundle.missing)}
