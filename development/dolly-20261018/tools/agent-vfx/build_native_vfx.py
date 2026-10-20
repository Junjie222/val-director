"""Bundle native ability VFX for the app from exported VALORANT metadata (read-only inputs; writes a new source-vfx-<tag> folder).

Roots: every recorded ability actor class in source-abilities/ability-data.json plus explicitly named FXC/particle packages.
Resolution: actor blueprint components (static meshes, particle systems, relative transforms, attach parents) -> Cascade
particle systems -> emitters (LOD 0: required/spawn/typedata/modules, with properties verbatim) -> materials (MI chain:
parameters, parent blend/shading) -> textures (exported PNG) and meshes (exported GLB). Nothing is invented: unresolved
references are listed in missing.json and as a dependency export job for the approved exporter.
Usage: build_native_vfx.py <tag>"""
import hashlib, json, re, shutil, sys
from collections import defaultdict
from pathlib import Path

# MVM_VFX_PASS lets a worktree's copy of this script build against the shared export folder (outputs still go to <pass>/source-vfx-<tag>)
P = Path(__import__('os').environ['MVM_VFX_PASS']).resolve() if __import__('os').environ.get('MVM_VFX_PASS') else Path(__file__).resolve().parent
TASK = P.parent
TAG = sys.argv[1]
OUT = P / f'source-vfx-{TAG}'
if OUT.exists(): raise SystemExit('output exists')
ROOTS = [*sorted((P / 'export-agents').glob('agent-meta-*')), *sorted((P / 'export-agents').glob('export-deps-*')), *sorted((P / 'export-agents').glob('smk-deps-*')), *sorted((P / 'export-agents').glob('agent-assets-*')), P / 'export-meta-r1']
ABILITY = TASK / 'studio-polish-pass-20261019' / 'source-abilities' / 'ability-data.json'
EXPLICIT = [  # character-attached effect containers whose windows come from recorded equipment (not world actors)
    '/Game/Characters/Vampire/S0/Ability_E/FXC_Vampire_E_Escape_Active',
    '/Game/Characters/Vampire/S0/VFX/Ability_E/3P_Vampire_E_FX_Inst',
    '/Game/Characters/Vampire/S0/VFX/Ability_E/Vampire_E_Active_screen',
    '/Game/Characters/Vampire/S0/VFX/Ability_E/Vampire_E_Blind',
    '/Game/Characters/Vampire/S0/VFX/Ability_E/Vampire_E_Hud',
    '/Game/Characters/Vampire/S0/VFX/Ability_E/Vampire_E_1P_birth',
    '/Game/Characters/Vampire/S0/VFX/Ability_E/Vampire_E_Corpse_Orb',
    '/Game/Characters/Hunter/S0/Ability_Q/FXC_Hunter_Q_SonarPulse',
    # team variants the sonar ping blueprint swaps in by viewer relation (the CDO holds Enemy_NoHit)
    '/Game/Characters/Hunter/S0/VFX/Materials/ReverseDepthTest_Ally_MI_v2',
    '/Game/Characters/Hunter/S0/VFX/Materials/ReverseDepthTest_Enemy_Hit_MI_v2',
]
# Smoke dependencies resolved through the smoke actors' FXC chain (metadata only; listed so a deps job requests them when missing)
SMOKE_METADATA = ['/Game/Characters/Components/Comp_FXC_SpawnParticle_Team', '/Game/Characters/Components/Struct_ParticleStopBehavior',
                  *[f'/Game/Characters/Global/Smoke/{n}' for n in ('FXC_Global_Smoke', 'FXC_SmokeZone_EndTelegraph', 'FXC_SmokeBlindParent', 'Curve_Smoke_Expand', 'Curve_Smoke_Contract')]]

def sha(path): return hashlib.file_digest(path.open('rb'), 'sha256').hexdigest()
def pkg_of(path):  # '/Game/A/B.12', '/Game/A/B.B' or '/Game/A/B' -> '/Game/A/B'
    if not path: return None
    p = path.split("'")[0]; last = p.rsplit('/', 1)[-1]
    return p[:len(p) - len(last)] + last.split('.')[0] if '.' in last else p
def inner_name(obj):  # "ParticleSpriteEmitter'Pkg:ParticleSpriteEmitter_1'" -> 'ParticleSpriteEmitter_1'
    m = re.search(r"'(?:[^':]*[:.])?([^':]+)'$", obj or '')
    return m.group(1) if m else None

# ---- index every exported metadata file, PNG and GLB
meta = {}; ordinals = {}; ordinal_pkgs = set(); pngs = {}; glbs = {}; matprops = {}; matdesc = {}
for root in ROOTS:
    if not root.exists(): continue
    for f in (root / 'metadata').rglob('*.json') if (root / 'metadata').exists() else []:
        rel = f.relative_to(root / 'metadata').as_posix()
        if not rel.startswith('ShooterGame/Content/'): continue
        folder, name = rel.rsplit('/', 1)
        if '--' not in name: continue
        parts = name[:-5].split('--')
        pkg = '/Game/' + folder[len('ShooterGame/Content/'):] + '/' + parts[0]
        if len(parts) == 3 and parts[1].isdigit():  # ordinal export files win over name-only ones
            ordinals.setdefault(pkg, {})[int(parts[1])] = f; meta.setdefault(pkg, {})[parts[2]] = f; ordinal_pkgs.add(pkg)
        elif pkg not in ordinal_pkgs: meta.setdefault(pkg, {}).setdefault(parts[1], f)
    for f in (root / 'materials').rglob('*.properties.json') if (root / 'materials').exists() else []:
        rel = f.relative_to(root / 'materials').as_posix()
        if rel.startswith('ShooterGame/Content/'): matprops.setdefault('/Game/' + rel[len('ShooterGame/Content/'):-len('.properties.json')], f)
    for f in (root / 'export').rglob('*') if (root / 'export').exists() else []:
        if f.suffix.lower() == '.json':  # CUE4Parse material descriptions: parameter values including the parent graph's defaults
            rel = f.relative_to(root / 'export').as_posix()
            if rel.startswith('ShooterGame/Content/'): matdesc.setdefault('/Game/' + rel[len('ShooterGame/Content/'):-5], f)
            continue
        if f.suffix.lower() not in ('.png', '.glb'): continue
        rel = f.relative_to(root / 'export').as_posix()
        if not rel.startswith('ShooterGame/Content/'): continue
        key = '/Game/' + rel[len('ShooterGame/Content/'):-4]
        (pngs if f.suffix.lower() == '.png' else glbs).setdefault(key, f)

def load(f):
    return json.loads(f.read_text(encoding='utf-8-sig'))
def norm(pkg):  # the exporter writes '+' in package names as '_' in file names
    return pkg if pkg in meta or pkg in matprops or '+' not in pkg else pkg.replace('+', '_')
def exports(pkg): return meta.get(norm(pkg), {})
def export(pkg, name):
    f = exports(pkg).get(name); return load(f) if f else None
def resolve(pkg, ref):
    """A package-local reference '<pkg>.<ordinal>' resolves exactly; otherwise by the referenced object's name."""
    path = (ref or {}).get('ObjectPath') or ''
    m = re.fullmatch(re.escape(pkg) + r'\.(\d+)', path); n = norm(pkg)
    if m and n in ordinals and int(m.group(1)) in ordinals[n]: return load(ordinals[n][int(m.group(1))])
    return export(pkg, inner_name((ref or {}).get('ObjectName')))
def main_export(pkg):
    stem = pkg.rsplit('/', 1)[1]
    for candidate in (stem, 'Default__' + stem + '_C', stem + '_C', stem.replace('+', '_')):
        if candidate in exports(pkg): return export(pkg, candidate)
    return load(matprops[norm(pkg)]) if norm(pkg) in matprops else None

missing = {}
def need(ref, kind):
    p = pkg_of(ref.get('ObjectPath')) if isinstance(ref, dict) else ref
    if p and p.startswith('/Game/'): missing.setdefault(p, kind)

# ---- materials
materials = {}
def material(ref):
    pkg = pkg_of(ref.get('ObjectPath')) if isinstance(ref, dict) else ref
    if not pkg or pkg in materials: return pkg
    chain = []; current = pkg; textures = {}; scalars = {}; vectors = {}; blend = shading = None; switches = {}; defaults_s = {}; defaults_v = {}; defaults_w = {}; defaults_t = {}
    clip = two_sided = None; named_t = {}; desc_named_t = {}; dyn_names = None
    for _ in range(8):
        m = main_export(current)
        if m is None: need(current, 'material'); chain.append({'path': current, 'missing': True}); break
        props = m.get('Properties', {}); chain.append({'path': current, 'type': m.get('Type')})
        for p in props.get('ScalarParameterValues', []): scalars.setdefault(p['ParameterInfo']['Name'], p['ParameterValue'])
        for p in props.get('VectorParameterValues', []): vectors.setdefault(p['ParameterInfo']['Name'], p['ParameterValue'])
        for p in props.get('TextureParameterValues', []):
            tp = pkg_of((p.get('ParameterValue') or {}).get('ObjectPath'))
            if tp: textures.setdefault(p['ParameterInfo']['Name'], tp)
        for s in (props.get('StaticParametersRuntime') or props.get('StaticParameters') or {}).get('StaticSwitchParameters', []) or []:
            switches.setdefault(s.get('ParameterInfo', {}).get('Name'), s.get('Value'))
        # lowest priority: the converted description of this chain element (its own and its parents' default parameter values)
        desc = matdesc.get(norm(current)) or matdesc.get(current)
        if desc:
            try: dp = (load(desc).get('Parameters') or {})
            except Exception: dp = {}
            if isinstance(dp, dict):
                for k, v in (dp.get('Scalars') or {}).items(): defaults_s.setdefault(k, v)
                for k, v in (dp.get('Colors') or {}).items(): defaults_v.setdefault(k, v)
                for k, v in (dp.get('Switches') or {}).items(): defaults_w.setdefault(k, v)
                for k, v in (dp.get('Textures') or {}).items():
                    tp = pkg_of(v) if isinstance(v, str) else None
                    if tp: defaults_t.setdefault(k, tp)
        o = props.get('BasePropertyOverrides') or {}
        # OpacityMaskClipValue / TwoSided along the chain (override struct on instances, plain properties on the parent material;
        # UE applies an instance's override value only when its bOverride_* flag is set; an unset value is the struct default)
        if m.get('Type') == 'Material':
            # the root graph's own names for the particle DynamicParameter slots (CachedExpressionData; native, authoritative over emitter labels)
            if dyn_names is None and isinstance((m.get('CachedExpressionData') or {}).get('DynamicParameterNames'), list): dyn_names = m['CachedExpressionData']['DynamicParameterNames']
            if clip is None: clip = props.get('OpacityMaskClipValue', 0.3333)
            if two_sided is None: two_sided = bool(props.get('TwoSided', False))
        else:
            if clip is None and o.get('bOverride_OpacityMaskClipValue'): clip = o.get('OpacityMaskClipValue', 0.3333)
            if two_sided is None and o.get('bOverride_TwoSided'): two_sided = bool(o.get('TwoSided', False))
        # Texture parameters by name: the instance chain's TextureParameterValues, then the description's top-level Textures map
        # (keys that are parameter names, not the asset's own name)
        for p in props.get('TextureParameterValues', []):
            tp = pkg_of((p.get('ParameterValue') or {}).get('ObjectPath'))
            if tp: named_t.setdefault(p['ParameterInfo']['Name'], tp)
        if desc:
            try: dt = load(desc).get('Textures') or {}
            except Exception: dt = {}
            for k, v in (dt.items() if isinstance(dt, dict) else []):
                tp = pkg_of(v) if isinstance(v, str) else None
                if tp and k != tp.rsplit('/', 1)[1]: desc_named_t.setdefault(k, tp)
        # UE serializes override values only when they differ from FMaterialInstanceBasePropertyOverrides defaults (Opaque,
        # DefaultLit); a set bOverride_* with no value means the default. Without bOverride_* the parent's value applies.
        if m.get('Type') == 'Material':
            blend = blend or props.get('BlendMode') or 'EBlendMode::BLEND_Opaque'; shading = shading or props.get('ShadingModel') or 'EMaterialShadingModel::MSM_DefaultLit'
        else:
            if blend is None and o.get('bOverride_BlendMode'): blend = o.get('BlendMode') or 'EBlendMode::BLEND_Opaque'
            if shading is None and o.get('bOverride_ShadingModel'): shading = o.get('ShadingModel') or 'EMaterialShadingModel::MSM_DefaultLit'
        if m.get('Type') == 'Material':
            for t in m.get('ReferencedTextures', []) or []:
                tp = pkg_of((t or {}).get('ObjectPath'));
                if tp: textures.setdefault('__referenced__' + tp.rsplit('/', 1)[1], tp)
            break
        parent = props.get('Parent')
        if not parent: break
        current = pkg_of(parent.get('ObjectPath'))
    for k, v in defaults_s.items(): scalars.setdefault(k, v)
    for k, v in defaults_v.items(): vectors.setdefault(k, v)
    for k, v in defaults_w.items(): switches.setdefault(k, v)
    for k, tp in defaults_t.items():
        if tp not in textures.values(): textures.setdefault('__default__' + k, tp)
    for k, tp in desc_named_t.items(): named_t.setdefault(k, tp)
    params = {}
    for name, tp in named_t.items():
        if tp in pngs: params[name] = tp
        else: need(tp, 'texture')
    files = {}
    for name, tp in textures.items():
        if tp in pngs: files[name] = tp
        else: need(tp, 'texture')
    materials[pkg] = {'chain': chain, 'blend': blend or 'EBlendMode::BLEND_Opaque', 'shading': shading or 'EMaterialShadingModel::MSM_DefaultLit',
                      'scalars': scalars, 'vectors': vectors, 'textures': files, 'switches': switches, 'clip': clip, 'two_sided': two_sided, 'texture_params': params}
    if dyn_names is not None: materials[pkg]['dynamic_names'] = dyn_names
    return pkg

# ---- particle systems
particles = {}
def particle(ref):
    pkg = pkg_of(ref.get('ObjectPath')) if isinstance(ref, dict) else ref
    if not pkg or pkg in particles: return pkg
    system = main_export(pkg)
    if system is None or system.get('Type') != 'ParticleSystem': need(pkg, 'particle'); return pkg
    sp = system.get('Properties', {}); emitters = []
    for eref in sp.get('Emitters', []):
        e = resolve(pkg, eref)
        if e is None: continue
        ep = e.get('Properties', {}); lods = ep.get('LODLevels', [])
        lod = resolve(pkg, lods[0]) if lods else None
        if lod is None: continue
        lp = lod.get('Properties', {})
        def mod(ref):
            if not ref: return None
            x = resolve(pkg, ref)
            return {'type': x.get('Type'), 'name': x.get('Name'), 'properties': x.get('Properties', {})} if x else None
        required = mod(lp.get('RequiredModule')); spawn = mod(lp.get('SpawnModule')); typedata = mod(lp.get('TypeDataModule'))
        modules = [m for m in (mod(r) for r in lp.get('Modules', [])) if m]
        mat = (required or {}).get('properties', {}).get('Material')
        if mat: material(mat)
        if typedata and typedata['type'] == 'ParticleModuleTypeDataMesh':
            mesh = pkg_of((typedata['properties'].get('Mesh') or {}).get('ObjectPath'))
            if mesh and mesh not in glbs: need(mesh, 'static_mesh')
            if mesh: mesh_material(mesh)
        for m in modules:  # mesh material overrides and nested distributions referencing other objects are kept verbatim
            for o in m['properties'].get('MeshMaterials', []) or []: material(o)
        emitters.append({'name': e.get('Name'), 'type': e.get('Type'), 'enabled': lp.get('bEnabled', True), 'emitter': ep.get('EmitterName'),
                         'required': required, 'spawn': spawn, 'typedata': typedata, 'modules': modules,
                         'material': pkg_of(mat.get('ObjectPath')) if mat else None})
    particles[pkg] = {'emitters': emitters, 'system': {k: sp.get(k) for k in ('SystemUpdateMode', 'UpdateTime_FPS', 'WarmupTime', 'Delay', 'bOrientZAxisTowardCamera', 'FixedRelativeBoundingBox') if k in sp}}
    return pkg

meshes = {}
def mesh_material(mesh):
    if mesh in meshes: return
    info = None
    for root in ROOTS:
        f = root / 'info' / ('ShooterGame/Content/' + mesh[len('/Game/'):] + '.static-mesh-info.json')
        if f.exists(): info = load(f); break
    meshes[mesh] = {'glb': mesh in glbs, 'slots': [pkg_of(s.get('Material')) for s in (info or {}).get('MaterialSlots', []) or []]}
    for slot in meshes[mesh]['slots']:
        if slot: material(slot)

# ---- actors (blueprint components)
actors = {}; visiting = set()
FIELD_KEYS = {'location': ('RelativeLocation',), 'rotation': ('RelativeRotation',), 'scale': ('RelativeScale3D',), 'visible': ('bVisible',), 'hidden': ('bHiddenInGame',),
              'auto_activate': ('bAutoActivate',), 'particle': ('Template',), 'mesh': ('StaticMesh', 'SkeletalMesh'), 'materials': ('OverrideMaterials',), 'warmup': ('WarmupTime',)}
def class_ref(v, prefix):  # "BlueprintGeneratedClass'FXC_...'" reference -> package
    return pkg_of(v.get('ObjectPath')) if isinstance(v, dict) and (v.get('ObjectName') or '').startswith("BlueprintGeneratedClass'" + prefix) else None
def curve_keys(v):  # CurveFloat reference in another package -> its float curve keys (None when not exported)
    if not (isinstance(v, dict) and (v.get('ObjectName') or '').startswith("CurveFloat'")): return None
    c = main_export(pkg_of(v.get('ObjectPath')))
    if c is None: need(pkg_of(v.get('ObjectPath')), 'metadata'); return None
    return {'path': pkg_of(v.get('ObjectPath')), 'keys': [{'time': k.get('Time'), 'value': k.get('Value'), 'interp': k.get('InterpMode')} for k in ((c.get('Properties') or {}).get('FloatCurve') or {}).get('Keys', [])]}
def actor(cls):
    pkg = pkg_of(cls)
    if not pkg or pkg in actors or pkg in visiting: return
    visiting.add(pkg)
    ex = exports(pkg)
    if not ex: need(pkg, 'metadata'); actors[pkg] = {'missing': True}; return
    nodes = {}; comps = []
    for name, f in ex.items():
        if not name.startswith('SCS_Node'): continue
        n = load(f).get('Properties', {})
        tmpl = inner_name((n.get('ComponentTemplate') or {}).get('ObjectName'))
        nodes[name] = {'template': tmpl, 'variable': n.get('InternalVariableName'), 'parent': n.get('ParentComponentOrVariableName'),
                       'children': [inner_name(c.get('ObjectName')) for c in n.get('ChildNodes', [])], 'socket': n.get('AttachToName')}
    parent_of = {}
    for name, n in nodes.items():
        for c in n['children']:
            if c in nodes: parent_of[nodes[c]['template']] = n['template']
    for name, f in ex.items():
        d = load(f); t = d.get('Type'); props = d.get('Properties', {})
        if t not in ('StaticMeshComponent', 'ParticleSystemComponent', 'SkeletalMeshComponent', 'InstancedStaticMeshComponent'): continue
        c = {'name': name, 'type': t, 'parent': parent_of.get(name), 'location': props.get('RelativeLocation'), 'rotation': props.get('RelativeRotation'),
             'scale': props.get('RelativeScale3D'), 'visible': props.get('bVisible', True), 'hidden': props.get('bHiddenInGame', False), 'auto_activate': props.get('bAutoActivate', True),
             'warmup': props.get('WarmupTime'), '_keys': set(props)}
        if t == 'ParticleSystemComponent':
            c['particle'] = particle(props.get('Template')) if props.get('Template') else None
        else:
            sm = props.get('StaticMesh') or props.get('SkeletalMesh')
            c['mesh'] = pkg_of(sm.get('ObjectPath')) if sm else None
            if c['mesh']:
                if c['mesh'] not in glbs: need(c['mesh'], 'static_mesh' if t != 'SkeletalMeshComponent' else 'skeletal_mesh')
                else: mesh_material(c['mesh'])
            c['materials'] = [material(m) if m else None for m in props.get('OverrideMaterials', []) or []]
        comps.append(c)
    defaults = next((load(f).get('Properties', {}) for n, f in ex.items() if n.startswith('Default__')), {})
    scalars = {k: v for k, v in defaults.items() if isinstance(v, (int, float)) and not isinstance(v, bool)}
    templates = {k: particle(v) for k, v in defaults.items() if isinstance(v, dict) and 'ParticleSystem' in (v.get('ObjectName') or '')}
    curves = {n: load(f).get('Properties', {}) for n, f in ex.items() if n.startswith('CurveFloat') or n.endswith('_Template') and n.startswith('Timeline')}
    # Effect containers the class plays (CDO FXC class references, e.g. the smoke's start telegraph/intro loop/end telegraph/outro), the
    # FXC a component applies (AppliedFXC) or plays until a trigger (EffectClass), team particle spawners (EnemyTemplate/AllyTemplate
    # with their Scale/stop behaviour) and CDO curve assets from other packages (smoke expand/contract/blind curves): native data only.
    fxc = {k: class_ref(v, 'FXC_') for k, v in defaults.items() if class_ref(v, 'FXC_')}
    spawners = []; curve_refs = {k: c for k, c in ((k, curve_keys(v)) for k, v in defaults.items()) if c}
    for name, f in ex.items():
        if name.startswith('Default__'): continue
        d = load(f); props = d.get('Properties', {})
        for key in ('AppliedFXC', 'EffectClass'):
            if class_ref(props.get(key), 'FXC_'): fxc[f'{key}:{name}'] = class_ref(props[key], 'FXC_')
        if any(isinstance(props.get(k), dict) and 'ParticleSystem' in (props[k].get('ObjectName') or '') for k in ('EnemyTemplate', 'AllyTemplate')):
            spawners.append({'component': name, 'type': d.get('Type'), 'ally': particle(props['AllyTemplate']) if isinstance(props.get('AllyTemplate'), dict) else None,
                             'enemy': particle(props['EnemyTemplate']) if isinstance(props.get('EnemyTemplate'), dict) else None, 'scale': props.get('Scale'), 'offset': props.get('Offset'), 'rotation': props.get('Rotation'),
                             'stop_on_effect_stop': props.get('StopEmitterOnEffectStop'), 'stop_behavior': props.get('StopEffectBehavior')})
    for x in list(fxc.values()): actor(x)
    # Blueprint inheritance: the parent class's components (its SCS, recursively), overridden by name where this class carries an
    # inherited-component template (InheritableComponentHandler export); parent defaults under this class's own.
    stem = pkg.rsplit('/', 1)[1]; cls_export = export(pkg, stem + '_C') or {}
    parent = pkg_of((cls_export.get('Super') or {}).get('ObjectPath'))
    if parent and parent.startswith('/Game/') and parent != pkg:
        actor(parent); pa = actors.get(parent, {})
        if pa.get('missing'): pass
        else:
            own = {c['name']: c for c in comps}
            merged = []
            for c in pa.get('components', []):
                if c['name'] in own:
                    # An inherited-component template (or a default subobject) serializes only the properties that differ from the parent's
                    # template: override a parent field only when the child's export carries its source property.
                    o = own.pop(c['name']); m = {**c, 'inherited_from': parent}
                    for k, keys in FIELD_KEYS.items():
                        if k in o and any(x in o['_keys'] for x in keys): m[k] = o[k]
                    merged.append(m)
                else: merged.append({**c, 'inherited_from': parent})
            comps = merged + list(own.values())
            scalars = {**pa.get('scalars', {}), **scalars}; curves = {**pa.get('curves', {}), **curves}; templates = {**pa.get('templates', {}), **templates}
            fxc = {**pa.get('fxc', {}), **fxc}; curve_refs = {**pa.get('curve_refs', {}), **curve_refs}
            mine = {x['component'] for x in spawners}; spawners = [x for x in pa.get('spawners', []) if x['component'] not in mine] + spawners
    actors[pkg] = {'components': comps, 'scalars': scalars, 'curves': curves, 'templates': templates, 'parent': parent}
    if fxc: actors[pkg]['fxc'] = fxc
    if spawners: actors[pkg]['spawners'] = spawners
    if curve_refs: actors[pkg]['curve_refs'] = curve_refs

data = json.loads(ABILITY.read_text(encoding='utf-8'))
recorded = sorted({o['class_path'] for o in data['objects'] if o['class_path'].startswith('/Game/')})
for cls in recorded: actor(cls)
# Components whose mesh is bound at runtime by the equipped cosmetic (empty in the blueprint): bind the base S0 asset, labelled.
RUNTIME = []  # (class, component, mesh). Sova's stuck bolt needs none: Hunter_Q_BoltImpact_VFX draws the arrow as native mesh particles.
for cls, comp, mesh in RUNTIME:
    for c in actors.get(cls, {}).get('components', []):
        if c['name'] == comp and not c.get('mesh'):
            c['mesh'] = mesh; c['binding'] = 'base S0 cosmetic asset; the runtime skin binding is not recorded'
            if mesh not in glbs: need(mesh, 'static_mesh')
            else: mesh_material(mesh)
for path in EXPLICIT:
    m = main_export(path)
    if m is None: need(path, 'metadata'); continue
    if m.get('Type') == 'ParticleSystem': particle(path)
    elif m.get('Type') in ('MaterialInstanceConstant', 'Material'): material(path)
    else: actor(path)
# FXC containers keep particle components inside actor() through ParticleSystemComponent; HUD particle components carry
# their template in HUD_Particle_Template / EmitterTemplate1P properties. Collect those explicitly.
for pkg in [p for p in actors if p.rsplit('/', 1)[1].startswith('FXC_')]:
    hud = []
    for name, f in exports(pkg).items():
        props = load(f).get('Properties', {})
        for key in ('HUD_Particle_Template', 'EmitterTemplate1P', 'EmitterTemplate3P', 'ParticleTemplate', 'Template'):
            if isinstance(props.get(key), dict) and 'ParticleSystem' in (props[key].get('ObjectName') or ''):
                hud.append({'component': name, 'particle': particle(props[key]), 'offset': props.get('ParticleOffset'), 'socket': props.get('AttachSocket'), 'attach_camera': props.get('Attach1PEffectToCamera', key.startswith('HUD'))})
    actors.setdefault(pkg, {}).setdefault('hud', hud)

for path in SMOKE_METADATA:
    if not exports(path): need(path, 'metadata')
for a in actors.values():
    for c in a.get('components', []): c.pop('_keys', None)
# ---- write bundle (copy only referenced binary files; hash everything)
OUT.mkdir(parents=True); (OUT / 'textures').mkdir(); (OUT / 'meshes').mkdir()
files = []
def copy(src, sub):
    h = sha(src); dst = OUT / sub / (h + src.suffix.lower())
    if not dst.exists(): shutil.copy2(src, dst)
    files.append({'file': f'{sub}/{dst.name}', 'sha256': h}); return f'{sub}/{dst.name}'
def texinfo(path):  # how the game samples the texture, where its Texture2D metadata is exported: SRGB (UE default true) and CompressionSettings
    t = main_export(path); props = t.get('Properties') if isinstance(t, dict) and t.get('Type') == 'Texture2D' else None
    return {} if props is None else {'srgb': props.get('SRGB', True), 'compression': (props.get('CompressionSettings') or 'TC_Default').split('::')[-1]}
def texentry(v): return {'path': v, 'file': copy(pngs[v], 'textures'), **texinfo(v)}
for m in materials.values():
    m['textures'] = {k: texentry(v) for k, v in m['textures'].items()}
    if m.get('texture_params'): m['texture_params'] = {k: texentry(v) for k, v in m['texture_params'].items()}
mesh_files = {k: copy(glbs[k], 'meshes') for k in meshes if k in glbs}
for c in (c for a in actors.values() for c in a.get('components', [])):
    if c.get('mesh') in glbs and c['mesh'] not in mesh_files: mesh_files[c['mesh']] = copy(glbs[c['mesh']], 'meshes')
for p in particles.values():
    for e in p['emitters']:
        td = e.get('typedata')
        if td and td['type'] == 'ParticleModuleTypeDataMesh':
            mp = pkg_of((td['properties'].get('Mesh') or {}).get('ObjectPath'))
            if mp in glbs and mp not in mesh_files: mesh_files[mp] = copy(glbs[mp], 'meshes')
bundle = {'schema': 'mvm-native-vfx-1', 'tag': TAG, 'source_ability_data_sha256': sha(ABILITY), 'recorded_classes': recorded, 'actors': actors,
          'particles': particles, 'materials': materials, 'meshes': {k: {**v, 'file': mesh_files.get(k)} for k, v in meshes.items()} | {k: {'file': f, 'glb': True, 'slots': []} for k, f in mesh_files.items() if k not in meshes},
          'evidence': 'Native exported metadata, parameters, textures and meshes; Cascade execution and material graphs are evaluated by the app as a documented translation.'}
(OUT / 'native-vfx.json').write_text(json.dumps(bundle, indent=0), encoding='utf-8')
(OUT / 'missing.json').write_text(json.dumps(missing, indent=1), encoding='utf-8')
kinds = {'texture': 'texture', 'material': 'material_instance', 'static_mesh': 'static_mesh', 'skeletal_mesh': 'skeletal_mesh', 'particle': 'metadata', 'metadata': 'metadata'}
items = [{'kind': kinds[k], 'path': 'ShooterGame/Content/' + p[len('/Game/'):] + '.uasset', 'tag': 'dep:' + k} for p, k in sorted(missing.items()) if ' ' not in p]
for it in items:
    if it['kind'] in ('static_mesh', 'skeletal_mesh'): it.update(geometry=True, materials=True, materialProperties=True)
    if it['kind'] == 'material_instance': it.update(textures=True)
(OUT / 'deps-job.json').write_text(json.dumps({'schema': 'agent-asset-export-job/1', 'name': f'agent-vfx-deps-{TAG}', 'purpose': 'Shared dependencies referenced by recorded ability VFX (materials, textures, meshes, particle systems) outside agent folders. Private, read-only, offline.',
    'containers': ['global.utoc', 'pakchunk0-WindowsClient.utoc', 'pakchunk1-WindowsClient.utoc', 'pakchunk2-WindowsClient.utoc', 'pakchunk10-WindowsClient.utoc'], 'items': items}, indent=1), encoding='utf-8')
manifest = {'native-vfx.json': sha(OUT / 'native-vfx.json'), 'files': files}
(OUT / 'manifest.json').write_text(json.dumps(manifest, indent=0), encoding='utf-8')
print(json.dumps({'actors': len(actors), 'particles': len(particles), 'emitters': sum(len(p['emitters']) for p in particles.values()), 'materials': len(materials), 'meshes': len(mesh_files), 'textures': len({f['file'] for f in files if f['file'].startswith('textures')}), 'missing': len(missing), 'missing_kinds': {k: list(missing.values()).count(k) for k in set(missing.values())}}))
