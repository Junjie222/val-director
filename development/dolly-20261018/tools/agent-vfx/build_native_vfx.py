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
ROOTS = [*sorted((P / 'export-agents').glob('agent-meta-*')), *sorted((P / 'export-agents').glob('export-deps-*')), *sorted((P / 'export-agents').glob('agent-assets-*')), P / 'export-meta-r1',
         *sorted((P / 'export-agents').glob('rey-deps-*'))]  # rey-deps-*: the Reyna stream's dependency exports (meshes the new containers use)
ABILITY = TASK / 'studio-polish-pass-20261019' / 'source-abilities' / 'ability-data.json'
EXPLICIT = [  # character-attached effect containers whose windows come from recorded equipment (not world actors)
    '/Game/Characters/Vampire/S0/Ability_E/FXC_Vampire_E_Escape_Active',
    '/Game/Characters/Vampire/S0/VFX/Ability_E/3P_Vampire_E_FX_Inst',
    '/Game/Characters/Vampire/S0/VFX/Ability_E/Vampire_E_Active_screen',
    '/Game/Characters/Vampire/S0/VFX/Ability_E/Vampire_E_Blind',
    '/Game/Characters/Vampire/S0/VFX/Ability_E/Vampire_E_Hud',
    '/Game/Characters/Vampire/S0/VFX/Ability_E/Vampire_E_1P_birth',
    '/Game/Characters/Vampire/S0/VFX/Ability_E/Vampire_E_Corpse_Orb',
    # Reyna's remaining kit containers (driven by recorded equipment intervals and recorded soul-orb lifetimes) and their templates
    '/Game/Characters/Vampire/S0/Ability_E/FXC_Vampire_E_Escape_Active_InvulnOnly',
    '/Game/Characters/Vampire/S0/Ability_E/FXC_Vampire_X_Escape_Deactivate',
    '/Game/Characters/Vampire/S0/Ability_E/FXC_Vampire_X_Escape_DeactivateUlt',
    '/Game/Characters/Vampire/S0/Ability_E/FXC_Vampire_E_Escaped_PoolConsume',
    '/Game/Characters/Vampire/S0/VFX/Ability_E/Vampire_E_3P_Outro',
    '/Game/Characters/Vampire/S0/VFX/Ability_E/Vampire_E_3P_Outro_FOE',
    '/Game/Characters/Vampire/S0/VFX/Ability_E/Vampire_E_3p_Intro',
    '/Game/Characters/Vampire/S0/VFX/Ability_E/Vampire_E_3p_ChestFlare',
    '/Game/Characters/Vampire/S0/Ability_X/FXC_Vampire_X_Frenzy_Cast',
    '/Game/Characters/Vampire/S0/Ability_X/FXC_Vampire_X_Frenzy_WorldPostProcess',
    '/Game/Characters/Vampire/S0/Ability_X/Buff_Vampire_X_Frenzy',
    '/Game/Characters/Vampire/S0/VFX/Ability_X/3P_Vampire_X_FX_Inst',
    '/Game/Characters/Vampire/S0/VFX/Ability_X/3P_Vampire_X_FX_Hair_Inst',
    '/Game/Characters/Vampire/S0/Ability_Q/FXC_Vampire_Q_Heal_Cast',
    '/Game/Characters/Vampire/S0/Ability_Q/FXC_Vampire_Q_BloodPoolInUse',
    '/Game/Characters/Vampire/S0/Ability_Q/FXC_Vampire_Heal_OrbConsumed',
    '/Game/Characters/Vampire/S0/Ability_Q/FXC_Vampire_HealPoolTimeExpire',
    '/Game/Characters/Vampire/S0/VFX/Ability_Q/Vampire_Q_Beam',
    '/Game/Characters/Vampire/S0/VFX/Ability_Q/Vampire_Q_Beam_3P',
    '/Game/Characters/Vampire/S0/VFX/Ability_Q/Vampire_Q_Beam_3P_FOE',
    '/Game/Characters/Vampire/S0/VFX/Ability_Q/Vampire_Q_OrbActivate',
    '/Game/Characters/Vampire/S0/VFX/Ability_Q/Vampire_Q_OrbActivate_3p',
    '/Game/Characters/Vampire/S0/VFX/Ability_Q/Vampire_Q_OrbActivate_3p_FOE',
    # enemy-colouring siblings of 3P templates in Reyna containers that declare an alliance/perspective setup function (the selection
    # itself is blueprint bytecode, not exported)
    '/Game/Characters/Vampire/S0/VFX/Ability_E/Vampire_E_3p_Intro_FOE',
    '/Game/Characters/Vampire/S0/VFX/Ability_X/Vampire_X_Intro_FOE',
    '/Game/Characters/Vampire/S0/VFX/Ability_X/Vampire_X_Intro_B_FOE',
    '/Game/Characters/Vampire/S0/VFX/Ability_Q/Vampire_Q_Buff_onCharacter_FOE',
    '/Game/Characters/Hunter/S0/Ability_Q/FXC_Hunter_Q_SonarPulse',
    # team variants the sonar ping blueprint swaps in by viewer relation (the CDO holds Enemy_NoHit)
    '/Game/Characters/Hunter/S0/VFX/Materials/ReverseDepthTest_Ally_MI_v2',
    '/Game/Characters/Hunter/S0/VFX/Materials/ReverseDepthTest_Enemy_Hit_MI_v2',
]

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
    files = {}
    for name, tp in textures.items():
        if tp in pngs: files[name] = tp
        else: need(tp, 'texture')
    materials[pkg] = {'chain': chain, 'blend': blend or 'EBlendMode::BLEND_Opaque', 'shading': shading or 'EMaterialShadingModel::MSM_DefaultLit',
                      'scalars': scalars, 'vectors': vectors, 'textures': files, 'switches': switches}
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
actors = {}
def actor(cls):
    pkg = pkg_of(cls)
    if not pkg or pkg in actors: return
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
             'scale': props.get('RelativeScale3D'), 'visible': props.get('bVisible', True), 'hidden': props.get('bHiddenInGame', False), 'auto_activate': props.get('bAutoActivate', True)}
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
    # Gameplay-effect duration (DurationMagnitude.ScalableFloatMagnitude.Value) kept as a scalar
    dm = ((defaults.get('DurationMagnitude') or {}).get('ScalableFloatMagnitude') or {}).get('Value')
    if isinstance(dm, (int, float)): scalars['DurationMagnitude'] = dm
    # Timeline templates: track name -> curve keys (time, value), each curve resolved by its package ordinal
    timelines = {}; states = []
    for n, f in ex.items():
        d = load(f); props = d.get('Properties', {}) or {}
        if d.get('Type') == 'TimelineTemplate':
            tracks = {}
            for tr in props.get('FloatTracks', []) or []:
                cv = resolve(pkg, tr.get('CurveFloat')) if tr.get('CurveFloat') else None
                keys = (((cv or {}).get('Properties') or {}).get('FloatCurve') or {}).get('Keys') or []
                tracks[tr.get('TrackName')] = [[k.get('Time', 0), k.get('Value', 0)] for k in keys]
            timelines[n[:-len('_Template')] if n.endswith('_Template') else n] = {'length': props.get('TimelineLength'), 'tracks': tracks}
        # Ability state components with a timer (TimedStateComponent / ApplyBuffStateComponent): timer and the effect containers they run
        elif 'TimerLength' in props:
            states.append({'name': n, 'type': d.get('Type'), 'timer': props.get('TimerLength'),
                           'effects': [pkg_of((((e or {}).get('Effect') or {}).get('EffectType') or {}).get('ObjectPath')) for e in props.get('StateEffects', []) or []],
                           'buffs': [pkg_of(((b or {}).get('BuffClass') or {}).get('ObjectPath')) for b in props.get('StateBuffs', []) or []]})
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
                    o = own.pop(c['name']); merged.append({**c, **{k: v for k, v in o.items() if v is not None and k != 'parent'}, 'inherited_from': parent})
                else: merged.append({**c, 'inherited_from': parent})
            comps = merged + list(own.values())
            scalars = {**pa.get('scalars', {}), **scalars}; curves = {**pa.get('curves', {}), **curves}; templates = {**pa.get('templates', {}), **templates}
    actors[pkg] = {'components': comps, 'scalars': scalars, 'curves': curves, 'templates': templates, 'parent': parent}
    if timelines: actors[pkg]['timelines'] = timelines
    if states: actors[pkg]['states'] = states
    # Blueprint functions that pick team/perspective variants of the container's particles (names only; bytecode is not exported)
    alliance = sorted(n for n in ex if n in ('SetupAllianceParticles', 'SetupParticleAlliance', 'UpdateParticlePerspective', 'UpdateAllyEnemyFresnel'))
    if alliance: actors[pkg]['alliance'] = alliance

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
                side = '1P' if key.endswith('1P') else '3P' if key.endswith('3P') else None
                hud.append({'component': name, 'key': key, 'particle': particle(props[key]), 'offset': props.get('ParticleOffset') or (props.get('EmitterOffset' + side) if side else None),
                            'socket': props.get('AttachSocket') or (props.get('AttachPoint' + side) if side else None), 'attach_camera': props.get('Attach1PEffectToCamera', key.startswith('HUD')),
                            'start_active': props.get('StartActive', True), 'rotation': props.get('EmitterRotation' + side) if side else None, 'cosmetic_mesh': props.get('AttachToCosmeticMesh', False)})
    actors.setdefault(pkg, {}).setdefault('hud', hud)

# ---- write bundle (copy only referenced binary files; hash everything)
OUT.mkdir(parents=True); (OUT / 'textures').mkdir(); (OUT / 'meshes').mkdir()
files = []
def copy(src, sub):
    h = sha(src); dst = OUT / sub / (h + src.suffix.lower())
    if not dst.exists(): shutil.copy2(src, dst)
    files.append({'file': f'{sub}/{dst.name}', 'sha256': h}); return f'{sub}/{dst.name}'
for m in materials.values():
    m['textures'] = {k: {'path': v, 'file': copy(pngs[v], 'textures')} for k, v in m['textures'].items()}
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
