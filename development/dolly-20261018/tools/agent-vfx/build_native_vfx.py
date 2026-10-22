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
ROOTS = [*sorted((P / 'export-agents').glob('agent-meta-*')), *sorted((P / 'export-agents').glob('export-deps-*')), *sorted((P / 'export-agents').glob('iso-deps-*')), *sorted((P / 'export-agents').glob('smk-deps-*')), *sorted((P / 'export-agents').glob('agent-assets-*')), P / 'export-meta-r1', *sorted((P / 'export-agents').glob('rey-deps-*')), *sorted((P / 'export-agents').glob('aud-deps-*'))]
# MVM_VFX_EXCLUDE_ROOTS (comma-separated export folder names) reproduces an earlier bundle's inputs when later export waves exist
ROOTS = [r for r in ROOTS if r.name not in set(filter(None, __import__('os').environ.get('MVM_VFX_EXCLUDE_ROOTS', '').split(',')))]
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
    # Iso ultimate (Kill Contract): the effect containers the replay records on both participants (recorded-effects.json), the arena
    # cover/dome containers the arena blueprint plays, the 3P teleport dissolve component and the particle systems they reference.
    *[f'/Game/Characters/Sequoia/S0/Ability_X/{n}' for n in ('FXC_Sequoia_X_Equipped_Idle', 'FXC_Sequoia_X_Cast', 'FXC_Sequoia_X_TeleportScreenVFX_Base',
      'FXC_Sequoia_X_TeleportToArenaScreenVFX', 'FXC_Sequoia_X_TeleportFromArenaScreenVFX', 'FXC_Sequoia_X_TeleportToArena', 'FXC_Sequoia_X_TeleportFromArena',
      'FXC_Sequoia_Player_Suppressed', 'FXC_Sequoia_X_TeleportMarker', 'FXC_Sequoia_X_TeleportMarkerFinish', 'FXC_Sequoia_X_ArenaWallVFX', 'FXC_Sequoia_X_ArenaIntro',
      'FXC_Sequoia_X_ArenaOutro', 'FXC_Sequoia_X_LoserKillEffect', 'FXC_Sequoia_X_SequoiaWinnerCelebration', 'GameObject_Sequoia_X_ArenaCover', 'Comp_FXC_Sequoia_X_3PTeleportDissolve',
      # g6: the remaining recorded ult containers (montage/audio/state only; bundled so the app can show why they draw nothing)
      'FXC_Sequoia_X_WhileInArena', 'FXC_Sequoia_X_Targeting', 'FXC_Sequoia_X_ForceCorpseAnim', 'FXC_Sequoia_X_TeleportTo_Sequoia_PreTeleportAnims',
      'FXC_Sequoia_X_TeleportTo_NonSequoia_PreTeleportAnims', 'FXC_Sequoia_X_TeleportTo_Sequoia_PostTeleportAnims', 'FXC_Sequoia_X_TeleportTo_NonSequoia_PostTeleportAnims')],
    '/Game/Characters/Sequoia/S0/VFX/X/Materials/SEQ_X_TP_MI',
    *[f'/Game/Characters/Sequoia/S0/VFX/X/{n}' for n in ('SEQ_X_Wave_Idle_PS', 'SEQ_X_1P_transitionToRadianiteWorld_PS', 'SEQ_X_1p_Surpress_PS', 'SEQ_X_3p_Marker_PS',
      'SEQ_X_3p_MarkerOutro_PS', 'SEQ_X_Killshot_PS', 'SEQ_X_1P_Idle_PS', 'SEQ_X_1P_equip_PS', 'SEQ_X_3P_Idle_PS', 'SEQ_X_3P_equip_PS')],
    '/Game/Characters/Grenadier/S0/VFX/Ability_X/ps_suppressed_3P',
    # FXC component class defaults (default HUD offset, team template switch): metadata only
    *[f'/Game/Characters/Components/{n}' for n in ('Comp_FXC_HUD_Particle', 'Comp_FXC_SpawnParticle_Team', 'Comp_FXC_SpawnParticle_ShooterCharacter', 'Comp_FXC_SpawnParticle_Equippable', 'Comp_FXC_PlayspaceVisibility')],
]
# Recorded per-participant effect timeline of Iso's ultimate (stage_iso_ult_effects.py over the corrected parser export); copied into the
# bundle and hash-pinned when present.
# r2 adds the recorded loser-kill death override (parser-r2 probe); r1 is kept for older bundles.
RECORDED_EFFECTS = next((f for f in (TASK / 'iso-ult-pass-20261019' / n for n in ('iso-ult-effects-r2.json', 'iso-ult-effects-r1.json')) if f.exists()), TASK / 'iso-ult-pass-20261019' / 'iso-ult-effects-r1.json')
# Skeletons whose SkeletalMeshSocket exports are bundled (socket -> parent bone + relative transform in UE bone space): FXC components
# attach particles to sockets by name (e.g. Iso's ult hands at L_Palm_VFX/R_Palm_VFX on the core 1P skeleton the agent arms follow).
SOCKET_SKELETONS = ['/Game/Characters/_Core/1P/Models/FP_Core_Skeleton', '/Game/Characters/_Core/3P/Models/Core_Skeleton']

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
    # the main export's name can differ from the package name in case only (Aggrobot_E_bubbleForm_FOE holds Aggrobot_E_bubbleForm_Foe)
    for name in exports(pkg):
        if name.lower() == stem.lower(): return export(pkg, name)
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
    clip = two_sided = None; named_t = {}; desc_named_t = {}; dyn_names = None; expression = None; dynamic_names = None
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
            # The base material's cooked CachedExpressionData (the graph itself is editor-only and not cooked): the names of its particle
            # dynamic-parameter slots and the material functions the graph calls (package paths), verbatim.
            ced = m.get('CachedExpressionData') or (load(matprops[norm(current)]).get('CachedExpressionData') if norm(current) in matprops else None) or {}
            if ced.get('DynamicParameterNames') or ced.get('FunctionInfos'):
                expression = {'dynamic_parameters': list(ced.get('DynamicParameterNames') or []),
                              'functions': sorted({pkg_of(((f or {}).get('Function') or {}).get('ObjectPath')) for f in ced.get('FunctionInfos') or []} - {None})}
            # the graph's per-particle dynamic parameter names (CachedExpressionData.DynamicParameterNames, slot order): a Cascade
            # ParameterDynamic module whose ParamName is None feeds them by index (e.g. Sova's AOE_Sphere: Fresnel, FadeDist)
            ced = m.get('CachedExpressionData') or {}
            if not ced.get('DynamicParameterNames') and norm(current) in matprops:
                try: ced = load(matprops[norm(current)]).get('CachedExpressionData') or {}
                except Exception: ced = {}
            if isinstance(ced.get('DynamicParameterNames'), list) and ced['DynamicParameterNames']: dynamic_names = [str(x) for x in ced['DynamicParameterNames']]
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
    if expression: materials[pkg]['expression'] = expression
    if dynamic_names: materials[pkg]['dynamic_names'] = dynamic_names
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
        def unbaked(v):
            # A distribution the cook did not bake into a lookup table (no Values, or EntryCount 0) is evaluated by UE from its
            # Distribution object (DistributionFloatConstant/ConstantCurve/Uniform/ParticleParameter, vector forms): attach that
            # exported object verbatim as 'Resolved' so the app can evaluate it. Baked tables are left untouched.
            if isinstance(v, list): return [unbaked(x) for x in v]
            if not isinstance(v, dict): return v
            out = {k: unbaked(x) for k, x in v.items()}
            d = v.get('Distribution'); t = v.get('Table') or {}
            if isinstance(d, dict) and d.get('ObjectPath') and not (t.get('Values') and t.get('EntryCount', 1) != 0):
                x = resolve(pkg, d)
                if x: out['Resolved'] = {'Type': x.get('Type'), 'Properties': x.get('Properties', {})}
            return out
        def mod(ref):
            if not ref: return None
            x = resolve(pkg, ref)
            return {'type': x.get('Type'), 'name': x.get('Name'), 'properties': unbaked(x.get('Properties', {}))} if x else None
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
    # NamedMaterialSlots: emitters select a slot by name through their required module's NamedMaterialOverrides (kept verbatim)
    named = {x.get('Name'): material(x['Material']) for x in sp.get('NamedMaterialSlots', []) or [] if isinstance(x, dict) and x.get('Name') and isinstance(x.get('Material'), dict)}
    particles[pkg] = {'emitters': emitters, 'named_slots': named, 'system': {k: sp.get(k) for k in ('SystemUpdateMode', 'UpdateTime_FPS', 'WarmupTime', 'Delay', 'bOrientZAxisTowardCamera', 'FixedRelativeBoundingBox') if k in sp}}
    return pkg

meshes = {}
def mesh_material(mesh):
    if mesh in meshes: return
    info = None
    # material slots: static meshes in <mesh>.static-mesh-info.json, skeletal meshes in <mesh>.mesh-info.json (both MaterialSlots)
    for suffix in ('.static-mesh-info.json', '.mesh-info.json'):
        for root in ROOTS:
            f = root / 'info' / ('ShooterGame/Content/' + mesh[len('/Game/'):] + suffix)
            if f.exists(): info = load(f); break
        if info: break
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
    # Components the app does not draw (audio, montage, state/visibility FXC components): class and referenced asset names only, so a
    # recorded container that carries no particle or mesh can be told apart from a missing export (g6+).
    other = []
    for name, f in ex.items():
        if not name.endswith('_GEN_VARIABLE'): continue
        d = load(f); t = d.get('Type') or ''
        if t in ('StaticMeshComponent', 'ParticleSystemComponent', 'SkeletalMeshComponent', 'InstancedStaticMeshComponent', 'SceneComponent'): continue
        props = d.get('Properties', {}) or {}
        assets = sorted({v['ObjectPath'].split('.')[0].rsplit('/', 1)[-1] for v in props.values() if isinstance(v, dict) and isinstance(v.get('ObjectPath'), str) and v['ObjectPath'].startswith('/Game/')})
        entry = {'name': name, 'type': t, 'assets': assets}
        fx = {k: pkg_of(v['ObjectPath']) for k, v in props.items() if isinstance(v, dict) and isinstance(v.get('ObjectPath'), str) and (v.get('ObjectName') or '').startswith("BlueprintGeneratedClass'FXC_")}
        if fx: entry['fxc'] = fx
        # projectile movement the class sets itself (FiniteSpeedMovement: ProjectileSpeed cm/s, ProjectileGravityScale), kept verbatim
        mv = {k: props[k] for k in ('ProjectileSpeed', 'ProjectileGravityScale', 'InitialSpeed', 'MaxSpeed') if isinstance(props.get(k), (int, float)) and not isinstance(props.get(k), bool)}
        if mv and 'Movement' in t: entry['movement'] = mv
        other.append(entry)
    defaults = next((load(f).get('Properties', {}) for n, f in ex.items() if n.startswith('Default__')), {})
    scalars = {k: v for k, v in defaults.items() if isinstance(v, (int, float)) and not isinstance(v, bool)}
    templates = {k: particle(v) for k, v in defaults.items() if isinstance(v, dict) and 'ParticleSystem' in (v.get('ObjectName') or '')}
    # curves and every timeline template (track name -> curve export), so FXC timelines (fades, dissolves) resolve by track name
    curves = {n: load(f).get('Properties', {}) for n, f in ex.items() if n.startswith('CurveFloat') or n.endswith('_Template') and load(f).get('Type') == 'TimelineTemplate'}
    flags = {k: v for k, v in defaults.items() if isinstance(v, bool)}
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
    # Gameplay-effect duration (DurationMagnitude.ScalableFloatMagnitude.Value) kept as a scalar
    dm = ((defaults.get('DurationMagnitude') or {}).get('ScalableFloatMagnitude') or {}).get('Value')
    if isinstance(dm, (int, float)): scalars['DurationMagnitude'] = dm
    states = []
    for n, f in ex.items():
        d = load(f); props = d.get('Properties', {}) or {}
        # Ability state components with a timer (TimedStateComponent / ApplyBuffStateComponent): timer and the effect containers they run
        if 'TimerLength' in props:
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
                    # An inherited-component template (or a default subobject) serializes only the properties that differ from the parent's
                    # template: override a parent field only when the child's export carries its source property.
                    o = own.pop(c['name']); m = {**c, 'inherited_from': parent}
                    for k, keys in FIELD_KEYS.items():
                        if k in o and any(x in o['_keys'] for x in keys): m[k] = o[k]
                    merged.append(m)
                else: merged.append({**c, 'inherited_from': parent})
            comps = merged + list(own.values())
            mine = {o['name'] for o in other}; other = [o for o in pa.get('other_components', []) if o['name'] not in mine] + other
            scalars = {**pa.get('scalars', {}), **scalars}; curves = {**pa.get('curves', {}), **curves}; templates = {**pa.get('templates', {}), **templates}; flags = {**pa.get('flags', {}), **flags}
            fxc = {**pa.get('fxc', {}), **fxc}; curve_refs = {**pa.get('curve_refs', {}), **curve_refs}
            mine = {x['component'] for x in spawners}; spawners = [x for x in pa.get('spawners', []) if x['component'] not in mine] + spawners
    actors[pkg] = {'components': comps, 'scalars': scalars, 'flags': flags, 'curves': curves, 'templates': templates, 'parent': parent, 'other_components': other}
    if fxc: actors[pkg]['fxc'] = fxc
    if spawners: actors[pkg]['spawners'] = spawners
    if curve_refs: actors[pkg]['curve_refs'] = curve_refs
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
# Each entry also keeps its template key and perspective (HUD / 1P / 3P / team-enemy / team-ally / component), the perspective's attach
# point, emitter offset/rotation/scale and ParticleDuration. A child FXC inherits its parent FXC's entries by component name; the child's
# export of the same component overrides only the properties it carries.
PERSPECTIVE = {'HUD_Particle_Template': 'HUD', 'EmitterTemplate1P': '1P', 'EmitterTemplate3P': '3P', 'ParticleTemplate': 'HUD', 'Template': 'component', 'EnemyTemplate': 'team-enemy', 'AllyTemplate': 'team-ally'}
HUD_FIELDS = {'1P': ('AttachPoint1P', 'EmitterOffset1P', 'EmitterRotation1P', 'EmitterScale1P'), '3P': ('AttachPoint3P', 'EmitterOffset3P', 'EmitterRotation3P', 'EmitterScale3P')}
hud_done = {}
def fxc_hud(pkg):
    if pkg in hud_done: return hud_done[pkg]
    hud_done[pkg] = []; own = []; raw = {}
    for name, f in exports(pkg).items():
        d = load(f); props = d.get('Properties', {}); raw[name] = props
        for key, perspective in PERSPECTIVE.items():
            if isinstance(props.get(key), dict) and 'ParticleSystem' in (props[key].get('ObjectName') or ''):
                ap, off, rot, sc = HUD_FIELDS.get(perspective, (None, None, None, None))
                own.append({'component': name, 'particle': particle(props[key]), 'offset': props.get('ParticleOffset'), 'socket': props.get('AttachSocket'), 'attach_camera': props.get('Attach1PEffectToCamera', key.startswith('HUD')),
                            'key': key, 'perspective': perspective, 'attach_point': props.get(ap) if ap else None, 'emitter_offset': props.get(off) if off else None,
                            'emitter_rotation': props.get(rot) if rot else None, 'emitter_scale': props.get(sc) if sc else None, 'duration': props.get('ParticleDuration'), 'type': d.get('Type'),
                            'start_active': props.get('StartActive', True), 'cosmetic_mesh': props.get('AttachToCosmeticMesh', False)})
    parent = (actors.get(pkg) or {}).get('parent')
    inherited = []
    if parent and parent in actors and parent.rsplit('/', 1)[1].startswith('FXC_'):
        mine = {(h['component'], h['key']) for h in own}
        for h in fxc_hud(parent):
            if (h['component'], h['key']) in mine: continue
            h = {**h, 'inherited_from': h.get('inherited_from') or parent}; props = raw.get(h['component']) or {}
            if 'ParticleDuration' in props: h['duration'] = props['ParticleDuration']
            if 'ParticleOffset' in props: h['offset'] = props['ParticleOffset']
            inherited.append(h)
    hud_done[pkg] = inherited + own; return hud_done[pkg]
for pkg in [p for p in actors if p.rsplit('/', 1)[1].startswith('FXC_')]:
    actors.setdefault(pkg, {}).setdefault('hud', fxc_hud(pkg))
# Class defaults of the FXC particle component classes (Comp_FXC_*), when their metadata was exported
component_classes = {}
for path in [p for p in EXPLICIT if p.startswith('/Game/Characters/Components/')]:
    d = next((load(f) for n, f in exports(path).items() if n.startswith('Default__')), None)
    if d is not None: component_classes[path] = d.get('Properties', {})

skeleton_sockets = {}
for path in SOCKET_SKELETONS:
    sockets = {}
    for name, f in exports(path).items():
        d = load(f)
        if d.get('Type') != 'SkeletalMeshSocket': continue
        pr = d.get('Properties', {})
        if pr.get('SocketName') and pr.get('BoneName'):
            sockets[pr['SocketName']] = {'bone': pr['BoneName'], 'location': pr.get('RelativeLocation'), 'rotation': pr.get('RelativeRotation'), 'scale': pr.get('RelativeScale')}
    if sockets: skeleton_sockets[path] = sockets
    else: need(path, 'metadata')

for path in SMOKE_METADATA:
    if not exports(path): need(path, 'metadata')
for a in actors.values():
    for c in a.get('components', []): c.pop('_keys', None)
# ---- world-actor effect containers. A recorded actor's class defaults (its parents' under its own) name effect-container classes in
# properties such as FXC_Landing, "Exposion FXC", FXCSlamEffect or "Destroyed FXC"; the blueprint plays them on the actor. Each such FXC
# (with its Super chain; a child's component export overrides the parent's by name, field by field) declares its spawners:
# Comp_FXC_SpawnParticle_Team (AllyTemplate/EnemyTemplate at Offset/Rotation/Scale, class defaults 0/0/1), EffectParticlesComponent
# (AllyTemplate3P/EnemyTemplate3P), ParticleSystemComponent (Template, relative transform) and mesh components. Character-attached
# spawners (EmitterTemplate1P/3P, HUD particles) do not apply to a world actor and are not listed. When each FXC plays is decided by the
# app from the property name (inferred there); this keeps the native data verbatim.
def class_export(pkg):
    stem = pkg.rsplit('/', 1)[1]; return export(pkg, stem + '_C') or {}
def defaults_of(pkg):
    return next((load(f).get('Properties', {}) for n, f in exports(pkg).items() if n.startswith('Default__')), {})
SPAWN_KEYS = {'Comp_FXC_SpawnParticle_Team': ('AllyTemplate', 'EnemyTemplate'), 'EffectParticlesComponent': ('AllyTemplate3P', 'EnemyTemplate3P')}
fxc_spawns = {}
def fxc_spawn(pkg, depth=0):
    if pkg in fxc_spawns: return fxc_spawns[pkg]
    fxc_spawns[pkg] = None
    ex = exports(pkg)
    if not ex: need(pkg, 'metadata'); return None
    sup = pkg_of((class_export(pkg).get('Super') or {}).get('ObjectPath'))
    base = fxc_spawn(sup, depth + 1) if sup and sup.startswith('/Game/') and sup != pkg and depth < 6 else None
    entries = {e['component']: dict(e) for e in (base or {}).get('spawners', [])}
    for name, f in ex.items():
        d = load(f); t = d.get('Type') or ''; p = d.get('Properties', {})
        kind = next((k for k in SPAWN_KEYS if t.startswith(k)), None)
        if kind is None and t not in ('ParticleSystemComponent', 'StaticMeshComponent', 'SkeletalMeshComponent'): continue
        e = entries.get(name) or {'component': name, 'type': kind or t}
        if kind:
            ally, enemy = SPAWN_KEYS[kind]
            for key, field in ((ally, 'ally'), (enemy, 'enemy')):
                if isinstance(p.get(key), dict) and 'ParticleSystem' in (p[key].get('ObjectName') or ''): e[field] = particle(p[key])
            for key, field in (('Offset', 'location'), ('Rotation', 'rotation'), ('Scale', 'scale'), ('StopEmitterOnEffectStop', 'stop_on_effect_stop'), ('bAutoStart', 'auto_start'), ('bShowIn1P', 'show_in_1p')):
                if key in p: e[field] = p[key]
        else:
            if t == 'ParticleSystemComponent' and isinstance(p.get('Template'), dict): e['ally'] = e['enemy'] = particle(p['Template'])
            sm = p.get('StaticMesh') or p.get('SkeletalMesh')
            if isinstance(sm, dict):
                e['mesh'] = pkg_of(sm.get('ObjectPath'))
                if e['mesh'] in glbs: mesh_material(e['mesh'])
                else: need(e['mesh'], 'static_mesh' if t == 'StaticMeshComponent' else 'skeletal_mesh')
            for key, field in (('RelativeLocation', 'location'), ('RelativeRotation', 'rotation'), ('RelativeScale3D', 'scale'), ('bAutoActivate', 'auto_start'), ('bVisible', 'visible')):
                if key in p: e[field] = p[key]
        e['from'] = pkg; entries[name] = e
    cdo = defaults_of(pkg)
    scalars = {**(base or {}).get('scalars', {}), **{k: v for k, v in cdo.items() if isinstance(v, (int, float)) and not isinstance(v, bool)}}
    # A plain ParticleSystemComponent <X> with a sibling <X>_Foe is one spawner with an enemy-coloured variant (Jett's smoke ball:
    # ParticleSystem / ParticleSystem_Foe, matching the CDO's AllyVFX_Template/EnemyVFX_Template); the pairing is inferred from the names.
    for name in [n for n in entries if entries[n].get('type') == 'ParticleSystemComponent']:
        stem = name.replace('_GEN_VARIABLE', '')
        if stem.lower().endswith('_foe'): continue
        foe = next((n for n in entries if n != name and entries[n].get('type') == 'ParticleSystemComponent' and n.replace('_GEN_VARIABLE', '').lower() == stem.lower() + '_foe'), None)
        if foe and entries[foe].get('ally'): entries[name]['enemy'] = entries[foe]['ally']; entries[name]['foe_component'] = foe; del entries[foe]
    fxc_spawns[pkg] = {'spawners': [e for e in entries.values() if e.get('ally') or e.get('enemy') or e.get('mesh')], 'scalars': scalars, 'super': sup}
    return fxc_spawns[pkg]
for pkg in list(actors):
    if actors[pkg].get('missing') or pkg.rsplit('/', 1)[1].startswith('FXC_'): continue
    chain = []; cur = pkg
    while cur and cur in actors and len(chain) < 8: chain.append(cur); cur = actors[cur].get('parent')
    fxc = {}
    for c in reversed(chain):  # parents first, the class's own last (wins)
        for k, v in defaults_of(c).items():
            name = (v or {}).get('ObjectName') if isinstance(v, dict) else None
            if name and name.startswith("BlueprintGeneratedClass'FXC_"): fxc[k] = pkg_of(v.get('ObjectPath'))
    # effect-container classes a blueprint component plays on the actor (Comp_Projectile_CosmeticPlayEffectUntilTrigger.EffectClass: Jett's
    # smoke-ball projectile FXC), keyed <component>.<property>
    for o in actors[pkg].get('other_components', []):
        for k, v in (o.get('fxc') or {}).items(): fxc[o['name'].replace('_GEN_VARIABLE', '') + '.' + k] = v
    if fxc:
        actors[pkg]['fxc'] = {**actors[pkg].get('fxc', {}), **fxc}
        for f in fxc.values(): fxc_spawn(f)
fxc_spawns = {k: v for k, v in fxc_spawns.items() if v}

# ---- enemy-coloured sibling systems of the audited agents' component templates: a particle system <stem>_FOE (or <stem minus _VFX>_FOE_VFX)
# next to the component's template, e.g. Hunter_4_TeslaTrail_VFX / Hunter_4_TeslaTrail_FOE_VFX. The blueprints pick between them by viewer
# relation in script (UseEnemyColoring), which is not exported: the pairing is inferred from the names and listed per component.
AUDIT_SCOPE = ('/Characters/AggroBot/', '/Characters/Thorne/', '/Characters/Iris/S0/Ability_4/', '/Characters/Smonk/S0/Ability_Q/', '/Characters/Hunter/S0/Ability_4/', '/Characters/Wushu/S0/Ability_4/Projectile_')
def foe_sibling(path):
    folder, stem = path.rsplit('/', 1)
    names = [stem + '_FOE', stem + '_Foe'] + ([stem[:-4] + '_FOE_VFX', stem[:-4] + '_FOE_Vfx'] if stem.lower().endswith('_vfx') else [])
    for name in names:
        if exports(folder + '/' + name): return particle(folder + '/' + name)
    return None
for pkg, a in actors.items():
    if a.get('missing') or not any(x in pkg for x in AUDIT_SCOPE): continue
    foe = {c['name']: f for c in a.get('components', []) if c.get('particle') for f in [foe_sibling(c['particle'])] if f and f in particles}
    if foe: a['foe_variants'] = foe

# ---- recorded ability-pawn root tracks (Gekko's Wingman/Thrash): the corrected parser export's remote_character_movement samples whose
# shooter character is a recorded ability pawn, inside its recorded lifetime. Position (UE cm, capsule centre as for players) and yaw per
# sample; recorded data, hash-pinned to the export file.
MOVEMENT = TASK / 'animation-gap-audit-20261015' / 'corrected-export' / 'movement.ndjson'
pawn_tracks = {}
pawns = {o['actor_guid']: o for o in data['objects'] if o.get('kind') == 'ability_pawn'}
if pawns and MOVEMENT.exists() and json.loads((MOVEMENT.parent / 'manifest.json').read_text(encoding='utf-8')).get('source_sha256') == data.get('source_replay_sha256'):
    with MOVEMENT.open('rb') as fh:
        for line in fh:
            if b'"remote_character_movement"' not in line[:48]: continue
            i = line.find(b'"shooter_character_net_guid":')
            if i < 0: continue
            j = i + 29; k = j
            while line[k:k + 1].isdigit(): k += 1
            g = int(line[j:k]) if k > j else -1
            if g not in pawns: continue
            r = json.loads(line); o = pawns[g]; t = r['time_ms']
            if t < o['start_ms'] or t > o['end_ms_exclusive'] + 250: continue
            p = r['position']; pawn_tracks.setdefault(str(g), []).append([t, p['x'], p['y'], p['z'], r.get('yaw') or 0.0])
    for v in pawn_tracks.values(): v.sort(key=lambda s: s[0])
    pawn_tracks = {'source': str(MOVEMENT), 'source_sha256': sha(MOVEMENT), 'units': '[time_ms, x, y, z (UE cm, capsule centre), yaw deg]', 'tracks': pawn_tracks}

# First-person ability viewmodels (tools/ability-pov/stage_ability_pov.py): their 1P particle components are bundled like any other
# particle system; the stage adds ability-pov/ (native 1P montages, equippable meshes, recorded owner FXC edges) after the bundle.
_pov = Path(__file__).resolve().parent.parent / 'ability-pov' / 'stage_ability_pov.py'; _mod = None
if _pov.exists():
    import importlib.util; _spec = importlib.util.spec_from_file_location('stage_ability_pov', _pov); _mod = importlib.util.module_from_spec(_spec); _spec.loader.exec_module(_mod)
    for _p in _mod.particle_roots(P): particle(_p)
# ---- write bundle (copy only referenced binary files; hash everything)
for a in actors.values():
    for c in a.get('components', []): c.pop('_keys', None)
OUT.mkdir(parents=True); (OUT / 'textures').mkdir(); (OUT / 'meshes').mkdir()
files = []
recorded_effects_sha = None
if RECORDED_EFFECTS.exists():
    shutil.copy2(RECORDED_EFFECTS, OUT / 'recorded-effects.json'); recorded_effects_sha = sha(OUT / 'recorded-effects.json'); files.append({'file': 'recorded-effects.json', 'sha256': recorded_effects_sha})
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
bundle = {'schema': 'mvm-native-vfx-1', 'tag': TAG, 'source_ability_data_sha256': sha(ABILITY), 'recorded_effects_sha256': recorded_effects_sha, 'component_classes': component_classes, 'skeleton_sockets': skeleton_sockets, 'recorded_classes': recorded, 'actors': actors,
          'fxc_spawns': fxc_spawns, 'recorded_pawn_tracks': pawn_tracks or None,
          'particles': particles, 'materials': materials, 'meshes': {k: {**v, 'file': mesh_files.get(k)} for k, v in meshes.items()} | {k: {'file': f, 'glb': True, 'slots': []} for k, f in mesh_files.items() if k not in meshes},
          'evidence': 'Native exported metadata, parameters, textures and meshes; Cascade execution and material graphs are evaluated by the app as a documented translation.',
          'export_roots': [r.name for r in ROOTS if '-deps-' in r.name]}
(OUT / 'native-vfx.json').write_text(json.dumps(bundle, indent=0), encoding='utf-8')
(OUT / 'missing.json').write_text(json.dumps(missing, indent=1), encoding='utf-8')
kinds = {'texture': 'texture', 'material': 'material_instance', 'static_mesh': 'static_mesh', 'skeletal_mesh': 'skeletal_mesh', 'particle': 'metadata', 'metadata': 'metadata'}
items = [{'kind': kinds[k], 'path': 'ShooterGame/Content/' + p[len('/Game/'):] + '.uasset', 'tag': 'dep:' + k} for p, k in sorted(missing.items()) if ' ' not in p]
for it in items:
    if it['kind'] in ('static_mesh', 'skeletal_mesh'): it.update(geometry=True, materials=True, materialProperties=True)
    if it['kind'] == 'material_instance': it.update(textures=True)
(OUT / 'deps-job.json').write_text(json.dumps({'schema': 'agent-asset-export-job/1', 'name': f'agent-vfx-deps-{TAG}', 'purpose': 'Shared dependencies referenced by recorded ability VFX (materials, textures, meshes, particle systems) outside agent folders. Private, read-only, offline.',
    'containers': ['global.utoc', 'pakchunk0-WindowsClient.utoc', 'pakchunk1-WindowsClient.utoc', 'pakchunk2-WindowsClient.utoc', 'pakchunk10-WindowsClient.utoc'], 'items': items}, indent=1), encoding='utf-8')
if _mod is not None: files += _mod.stage(OUT, P)
manifest = {'native-vfx.json': sha(OUT / 'native-vfx.json'), 'files': files}
(OUT / 'manifest.json').write_text(json.dumps(manifest, indent=0), encoding='utf-8')
print(json.dumps({'actors': len(actors), 'particles': len(particles), 'emitters': sum(len(p['emitters']) for p in particles.values()), 'materials': len(materials), 'meshes': len(mesh_files), 'textures': len({f['file'] for f in files if f['file'].startswith('textures')}), 'missing': len(missing), 'missing_kinds': {k: list(missing.values()).count(k) for k in set(missing.values())}}))
