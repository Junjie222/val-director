"""mapkit plan: classify a map census into scene placements and write resumable export jobs (stdlib only).

Input  <out>/census/census.json (MapCensus, schema mapkit-census/1).
Output <out>/plan/: levels.json (class + include per level), placements.json (every census placement with its class,
       include flag and reason, effective per-slot materials, variant id, lightmap keys), variants.json, summary.json and
       jobs/map-<code>-{mesh,mat}-NNN.json (AgentAssetExport job schema agent-asset-export-job/1).
Classification is rule-based and labelled: level classes come from the streaming class and the level name, and from what the
level holds when no name rule fits (maps do not all name their levels alike); component exclusions come from recorded flags (actor bHidden, bHiddenInGame, bVisible) first and name heuristics second. Nothing here
claims that an included placement is visible at any particular replay time."""
import hashlib
import json
import re
from collections import Counter, defaultdict
from pathlib import Path

from mk_common import log, map_identity, material_item, read_json, short_level, write_json

# Ordered level rules on the level name without the map prefix ('' = persistent level). First match wins.
LEVEL_RULES = [
    (r'^$', 'persistent', True),
    (r'(?i)^(art_)?vfx(?:_|$)', 'vfx', False),
    (r'(?i)^art_(characterscale|keyartcameras?|cameras?)$', 'reference', False),
    (r'^ArtDefPath[A-Z][A-Za-z0-9_]*$', 'art', True),
    (r'(?i)^(art|ground|env|environment|shell|shells|vista|geo|static)(_|$)', 'art', True),
    (r'(?i)^lighting(?:destruction)?$', 'lighting', True),
    (r'(?i)^lighting_', 'lighting-aux', False),
    (r'(?i)(gameplay|^mode_|^bv|kill_?volume|callout|navmesh|^lanes|activation|livestory|live_?update|truck|sequence|audio|design|blockout|greybox|grayblock|cameras?$|^aux|auxiliaryzones|spawn_?points?|esports)', 'non-art', False),
]
BARRIER_CLASS = re.compile(r'(?i)barrier')  # class only: concrete barriers and spawn walls are scenery whose actor name says barrier
NON_ART_OWNER = re.compile(r'(?i)(volume|blocking|killzone|callout|orbspawner|bombdestination|bomb_site|minimap|trigger|navmesh|referencecharacter)')
BLOCKER_NAME = re.compile(r'(?i)(light|shadow)_?blocker|blocker')
LIGHT_BLOCKER = re.compile(r'(?i)(light|shadow|vision|vis)_?blocker')
SCENERY_MESH = re.compile(r'(?i)^ShooterGame/Content/Environment/(?!.*/VFX/)')
SKY_NAME = re.compile(r'(?i)sky_?(dome|box|sphere)')
# A climbing rope stands by itself in a gameplay level; it moves, so it has no baked light of its own.
ROPE_MESH = re.compile(r'(?i)(ascender|rope|zip_?line)')
WATER = re.compile(r'(?i)(water|fountain|pond|shoreline|caustic)')
SPLINE = re.compile(r'(?i)^U?SplineMesh')
VFX_MESH = re.compile(r'(?i)/(SM_Glow_[^/]*|[^/]*LightShaft[^/]*|[^/]*GodRay[^/]*)\.uasset$')
BUY_PHASE_BARRIER_CLASS = 'SpawnBarrier_C'
BUY_PHASE_BARRIER_COMPONENTS = ('SM_Barrier', 'SM_Barrier_Back_VisionBlocker')
BASIC_SHAPES = ENGINE_SHAPES = 'Engine/Content/BasicShapes/'
ART_SHARE = .6          # a level no name rule knows is art when at least this share of its placements is static art and some of it has baked light
LEFT_OUT_SHARE = .15    # effects, gameplay and unknown levels that are always loaded hold 5% of the static triangles at most on the known maps
EXPORTABLE = 'ShooterGame/Content/'  # AgentAssetExport accepts game content paths only (engine packages are refused)


def classify_level(row, code):
    name = short_level(row['Package'], code)
    always = row.get('StreamingClass') in (None, 'LevelStreamingAlwaysLoaded')
    for pattern, cls, include in LEVEL_RULES:
        if re.search(pattern, name):
            if include and not always:
                return name, cls, False, 'level streams dynamically (not loaded by default)'
            return name, cls, include, ('included class ' + cls) if include else ('excluded class ' + cls)
    return name, 'unclassified', False, 'no level rule matched (excluded; add a rule after inspection)'


def effective_materials(component, mesh):
    slots = mesh.get('Slots') or []
    overrides = component.get('Overrides') or []
    eff, ignored = [], []
    for slot in slots:
        i = slot['Index']
        o = overrides[i] if i < len(overrides) else None
        eff.append(o if o and not o.startswith('unresolved:') else slot.get('Material'))
    for i in range(len(slots), len(overrides)):
        if overrides[i]:
            ignored.append(dict(slot=i, material=overrides[i], reason='override slot exceeds the mesh material table'))
    return eff, ignored


def classify_component(c, level_cls, meshes):
    """Returns (class, include, reason)."""
    if c.get('Error'):
        return 'census-error', False, c['Error']
    mesh_path = c.get('Mesh')
    mesh = meshes.get(mesh_path) if mesh_path else None
    if not mesh or 'Sections' not in mesh or not mesh['Sections']:
        return 'unresolved-mesh', False, 'mesh not resolved to a UStaticMesh with LOD0 sections (blueprint template or empty)'
    if any(SPLINE.search(c.get(k) or '') for k in ('ComponentType', 'ComponentClass')):
        return 'bent-mesh', False, 'mesh bent along a curve: its straight form would stand in the wrong place'
    flags, owner_flags = c.get('Flags') or {}, c.get('OwnerFlags') or {}
    owner, owner_class = c.get('Owner') or '', c.get('OwnerClass') or ''
    if owner_flags.get('bHidden') is True:
        return 'hidden-actor', False, 'owner actor bHidden (recorded flag)'
    if flags.get('bHiddenInGame') is True:
        return 'hidden-in-game', False, 'component bHiddenInGame (recorded flag)'
    if flags.get('bVisible') is False:
        return 'invisible', False, 'component bVisible false (recorded flag)'
    if SKY_NAME.search(mesh_path) or SKY_NAME.search(owner):
        return 'sky', False, 'sky dome/box mesh (separate sky product; inferred from name)'
    if VFX_MESH.search(mesh_path):
        return 'vfx-mesh', False, 'glow/light-shaft effect card (not static art; inferred from mesh name)'
    named = [n for n in (owner, mesh_path) if BLOCKER_NAME.search(n)]
    # "Shell_5_WallBlocker" is a wall that blocks a way, not light: the game baked light on it among the other walls.
    wall = level_cls == 'art' and has_baked_light(c) and SCENERY_MESH.search(mesh_path) and not any(LIGHT_BLOCKER.search(n) for n in named)
    if named and not wall:
        return 'light-blocker', False, 'blocker by name (inferred)'
    if level_cls == 'lighting' and (flags.get('bCastHiddenShadow') is True or mesh_path.startswith(BASIC_SHAPES)):
        return 'light-blocker', False, 'lighting-level basic shape or bCastHiddenShadow (inferred blocker)'
    # An actor is named freely ("Wall_BombVolumeEdge"); a plain wall with baked light in an art level is not a volume because of that.
    plain = level_cls == 'art' and owner_class == 'StaticMeshActor' and has_baked_light(c) and SCENERY_MESH.search(mesh_path) and not NON_ART_OWNER.search(mesh_path.rsplit('/', 1)[-1])
    if BARRIER_CLASS.search(owner_class) or NON_ART_OWNER.search(owner_class) or NON_ART_OWNER.search(owner) and not plain:
        return 'gameplay-actor', False, 'gameplay/volume actor class or name'
    if c.get('InstanceCount') == 0:
        return 'no-instances', False, 'instanced component with zero instances'
    if mesh_path.startswith(ENGINE_SHAPES):
        return 'art', True, 'static art placement on an engine BasicShapes mesh (geometry from the engine-shape library; the exporter reads game content only)'
    if not mesh_path.startswith(EXPORTABLE):
        return 'engine-mesh', False, 'engine package outside BasicShapes: the approved exporter accepts ShooterGame/Content only'
    return 'art', True, 'static art placement'


def has_baked_light(c):
    return any(set(i) - set('0-') for i in c.get('MapBuildDataIds') or [])


def is_stray_scenery(c, level_cls, meshes):
    """A plain mesh with baked light, or a rope, in an always loaded gameplay, effects or unknown level, such as a painted wall kept with an
    event: it stands there in every match. Effect sheets, volumes and everything with a class of its own are not that. A mesh with one glowing
    part among ordinary ones, such as a cable with a lit core, is scenery."""
    if level_cls not in ('non-art', 'vfx', 'unclassified') or c.get('OwnerClass') not in ('StaticMeshActor', 'Actor'):
        return False
    if not classify_component(c, level_cls, meshes)[1] or not SCENERY_MESH.search(c['Mesh']):
        return False
    effects = ['/VFX/' in (m or '') for m in effective_materials(c, meshes[c['Mesh']])[0]]
    return not all(effects) if effects and has_baked_light(c) else not any(effects) and bool(ROPE_MESH.search(c['Mesh'].rsplit('/', 1)[-1]))


def is_effect_surface(c, cls, shown, level_cls, meshes):
    """A sheet of light, mist or water: a placed mesh whose look is worked out by its shader."""
    return cls == 'vfx-mesh' or level_cls == 'vfx' and shown and not is_stray_scenery(c, level_cls, meshes) and c.get('OwnerClass') in ('StaticMeshActor', 'Actor')


def effect_surfaces(census, code):
    """[(placement, how many, 'water' or 'glows')] of the levels every match loads."""
    found, meshes = [], census['Meshes']
    rows = {level['Package']: row for level, row in zip(census['Levels'], classify_levels(census, code))
            if level.get('StreamingClass') in (None, 'LevelStreamingAlwaysLoaded') and not level.get('Error')}
    for c in census['Components']:
        if c['Level'] not in rows:
            continue
        level_cls = rows[c['Level']][1]
        cls, shown, _ = classify_component(c, level_cls, meshes)
        if is_effect_surface(c, cls, shown, level_cls, meshes):
            names = [c['Mesh'].rsplit('/', 1)[-1], *((m or '').rsplit('/', 1)[-1] for m in effective_materials(c, meshes[c['Mesh']])[0])]
            found.append((c, c['InstanceCount'] if c.get('InstanceCount') is not None else 1, 'water' if any(WATER.search(x) for x in names) else 'glows'))
    return found


def buy_phase_barriers(census, code=None):
    """[(placement, how many, 'barriers')] for pre-round spawn barriers in always-loaded gameplay/barrier sublevels.
    Picks SM_Barrier and SM_Barrier_Back_VisionBlocker on SpawnBarrier_C only; dynamic sublevels (retake/event/copy),
    collision boxes (GameObjectMesh), SpawnBarrierProjectile_C, SoundBarrier_C and hidden barriers stay excluded.
    SpawnBarrier_C remains excluded from static scene.glb so barriers appear only during buy phase."""
    found, meshes = [], census['Meshes']
    loaded = {level['Package'] for level in census['Levels']
              if level.get('StreamingClass') == 'LevelStreamingAlwaysLoaded' and not level.get('Error')
              and not is_moved(level.get('Streaming') or {})}
    for c in census['Components']:
        if c.get('Error') or c['Level'] not in loaded:
            continue
        if c.get('OwnerClass') != BUY_PHASE_BARRIER_CLASS or c.get('Component') not in BUY_PHASE_BARRIER_COMPONENTS:
            continue
        flags, owner_flags = c.get('Flags') or {}, c.get('OwnerFlags') or {}
        if owner_flags.get('bHidden') is True or flags.get('bHiddenInGame') is True or flags.get('bVisible') is False:
            continue
        mesh_path = c.get('Mesh')
        mesh = meshes.get(mesh_path) if mesh_path else None
        if not mesh or not mesh.get('Sections') or not mesh_path.startswith(EXPORTABLE):
            continue
        if any(SPLINE.search(c.get(k) or '') for k in ('ComponentType', 'ComponentClass')):
            continue
        if c.get('InstanceCount') == 0:
            continue
        found.append((c, c['InstanceCount'] if c.get('InstanceCount') is not None else 1, 'barriers'))
    return found


def left_out(census, code):
    """{what: how many} of the things a player sees in the game that the map is built without. Counted from the levels every match loads,
    so that the app can name them instead of showing a map that only looks complete."""
    found, meshes, rows = Counter(), census['Meshes'], {}
    for level, row in zip(census['Levels'], classify_levels(census, code)):
        if level.get('StreamingClass') not in (None, 'LevelStreamingAlwaysLoaded') or level.get('Error'):
            continue
        rows[level['Package']] = row
        classes = level.get('ExportClasses') or {}
        if row[1] in ('art', 'persistent', 'lighting', 'vfx'):
            for what, name in (('decals', 'DecalComponent'), ('particles', 'ParticleSystemComponent'), ('terrain', 'LandscapeComponent')):
                found[what] += classes.get(name, 0)
    for c in census['Components']:
        if c['Level'] not in rows:
            continue
        _, level_cls, include, _ = rows[c['Level']]
        cls = classify_component(c, level_cls, meshes)[0]
        n = c['InstanceCount'] if c.get('InstanceCount') is not None else 1
        if include and (cls in ('bent-mesh', 'census-error') or cls == 'unresolved-mesh' and c.get('Mesh')):
            found['unreadable'] += n
    for _, n, kind in effect_surfaces(census, code):
        found[kind] += n
    return {k: v for k, v in sorted(found.items()) if v}


def level_content(components, meshes, level_cls):
    """(placements, static art placements, static art triangles, components of these with baked light) of one level."""
    total = art = triangles = baked = 0
    for c in components:
        n = c['InstanceCount'] if c.get('InstanceCount') is not None else 1
        total += n
        if classify_component(c, level_cls, meshes)[1]:
            art += n
            triangles += n * meshes[c['Mesh']].get('Triangles', 0)
            baked += has_baked_light(c)
    return total, art, triangles, baked


def has_sun(row):
    return (row.get('ExportClasses') or {}).get('DirectionalLightComponent', 0) > 0


def classify_levels(census, code):
    """[(name, class, include, reason)] in census order: the name rules, then what an always-loaded level without a rule holds, then
    the lighting level. Refuses a map of which the rules would leave out a noticeable part."""
    rows, meshes, by_level = census['Levels'], census['Meshes'], defaultdict(list)
    for c in census['Components']:
        by_level[c['Level']].append(c)
    always = [r.get('StreamingClass') in (None, 'LevelStreamingAlwaysLoaded') for r in rows]
    result = [classify_level(r, code) for r in rows]
    for i, row in enumerate(rows):
        name, cls, _, _ = result[i]
        if row.get('Error') or cls != 'unclassified' or not always[i]:
            continue
        if has_sun(row):
            result[i] = (name, 'lighting', True, 'included class lighting (no name rule; always loaded and holds the sun)')
            continue
        total, art, _, baked = level_content(by_level[row['Package']], meshes, 'art')
        if baked and art >= ART_SHARE * total:
            result[i] = (name, 'art', True, f'included class art (no name rule; always loaded, {art} of {total} placements are static art, {baked} with baked light)')
    # Maps with more than one light setup load the right one while the match starts, so none of them is marked as always loaded.
    if not any(include and cls == 'lighting' for _, cls, include, _ in result):
        waiting = [i for i, (_, cls, _, _) in enumerate(result) if cls == 'lighting' and not rows[i].get('Error') and has_sun(rows[i])]
        if len(waiting) == 1:
            result[waiting[0]] = (result[waiting[0]][0], 'lighting', True, 'included class lighting (no lighting level is always loaded and this is the only standard one; inferred)')
    for i, row in enumerate(rows):
        if result[i][2] and is_moved(row.get('Streaming') or {}):
            result[i] = (*result[i][:2], False, 'the game puts this level at another place, which the map tools cannot do')
    kept = left = 0
    missing = []
    for i, row in enumerate(rows):
        name, cls, include, _ = result[i]
        if row.get('Error') or not (include or always[i]):
            continue
        triangles = level_content(by_level[row['Package']], meshes, cls)[2]
        if include:
            kept += triangles
        else:
            left += triangles
            if triangles:
                missing.append((triangles, name))
    if not kept or left > LEFT_OUT_SHARE * (kept + left):
        names = ', '.join(n for _, n in sorted(missing, reverse=True)[:8]) or 'none'
        raise SystemExit(f'This map is built in a way the map tools do not know: {left} of {kept + left} static triangles are in levels they would leave out ({names})')
    return result


def is_moved(streaming):
    at, turn, size = (streaming.get(k) or v for k, v in (('TranslationUECm', [0, 0, 0]), ('RotationUEQuat', [0, 0, 0, 1]), ('Scale3D', [1, 1, 1])))
    return max(map(abs, at)) > .01 or max(map(abs, turn[:3])) > 1e-5 or max(abs(s - 1) for s in size) > 1e-5


def variant_id(mesh_path, materials):
    return hashlib.sha256(json.dumps([mesh_path, materials], separators=(',', ':')).encode()).hexdigest()[:16]


def plan(out, map_path, mesh_batch=192, material_batch=72):  # larger batches amortize CUE4Parse mount overhead while staying <= 256 items/job
    code, map_package = map_identity(map_path)
    out = Path(out)
    census = read_json(out / 'census' / 'census.json')
    if census.get('Schema') != 'mapkit-census/1' or census.get('MapPackage') != map_package:
        raise SystemExit('census does not belong to ' + map_path)
    meshes = census['Meshes']
    plan_dir = out / 'plan'
    if (plan_dir / 'summary.json').exists():
        log('plan exists:', plan_dir)
        return read_json(plan_dir / 'summary.json')
    levels, level_cls = [], {}
    always = {r['Package'] for r in census['Levels'] if r.get('StreamingClass') in (None, 'LevelStreamingAlwaysLoaded') and not r.get('Error')}
    for order, (row, (name, cls, include, reason)) in enumerate(zip(census['Levels'], classify_levels(census, code))):
        if row.get('Error'):
            include, reason = False, 'census error: ' + row['Error']
        level_cls[row['Package']] = (cls, include, order)
        levels.append(dict(order=order, package=row['Package'], name=name, streaming_class=row.get('StreamingClass'),
                           parent=row.get('Parent'), cls=cls, include=include, reason=reason, lighting_scenario=bool(row.get('LightingScenario')),
                           mesh_components=row.get('MeshComponents', 0), placements=row.get('Placements', 0)))
    placements, variants = [], {}
    for c in census['Components']:
        cls_level, include_level, order = level_cls.get(c['Level'], ('unknown', False, 9999))
        cls, include, reason = classify_component(c, cls_level, meshes)
        if not include_level and c['Level'] in always and is_stray_scenery(c, cls_level, meshes):
            reason = f'scenery with baked light in the always loaded level class {cls_level}'
        elif not include_level:
            cls, include, reason = 'level-excluded', False, f'level class {cls_level} (component class {cls})'
        mesh = meshes.get(c.get('Mesh') or '', {})
        eff, ignored = effective_materials(c, mesh) if 'Slots' in mesh else ([], [])
        vid = variant_id(c['Mesh'], eff) if cls in ('art', 'sky') else None
        if vid:
            v = variants.setdefault(vid, dict(variant_id=vid, mesh=c['Mesh'], materials=eff, cls=cls, placements=0,
                                              triangles=mesh.get('Triangles', 0), sections=len(mesh.get('Sections', []))))
            v['placements'] += c['InstanceCount'] if c.get('InstanceCount') is not None else 1
        matrices = c.get('InstanceMatrices')
        count = len(matrices) if matrices is not None else 1
        base = dict(level=c['Level'], level_order=order, level_cls=cls_level, owner=c.get('Owner'), owner_class=c.get('OwnerClass'),
                    component=c.get('Component'), component_type=c.get('ComponentType'), mesh=c.get('Mesh'),
                    overrides=c.get('Overrides'), materials=eff, ignored_overrides=ignored, variant_id=vid, cls=cls,
                    include=include, reason=reason, map_build_data_ids=c.get('MapBuildDataIds'), painted=c.get('PaintedColours'),
                    lightmap_coordinate_index=mesh.get('LightMapCoordinateIndex'), detail_mode=(c.get('Flags') or {}).get('DetailMode'),
                    translation=c.get('TranslationUECm'), rotation=c.get('RotationUEQuat'), scale=c.get('Scale3D'),
                    basis=c.get('WorldBasisPointsUECm'), instanced=matrices is not None,
                    geometry_source=('engine-shape-library' if (c.get('Mesh') or '').startswith(ENGINE_SHAPES) else 'export') if include else None)
        for i in range(count):
            row = dict(base, instance_index=i)
            if matrices is not None:
                row['instance_matrix'] = matrices[i]
            placements.append(row)
    placements.sort(key=lambda r: (r['level_order'], r['owner'] or '', r['component'] or '', r['instance_index']))
    # Exported meshes and their materials form the main batches; materials used only on engine-shape placements go to their own
    # job, so adding the engine-shape library never recomposes (renames) the main batches of a map that already exported them.
    wanted = [v for v in variants.values() if v['mesh'].startswith(EXPORTABLE)]
    shape_variants = [v for v in variants.values() if v['mesh'].startswith(ENGINE_SHAPES)]
    mesh_list = sorted({v['mesh'] for v in wanted})
    material_list = sorted({m for v in wanted for m in v['materials'] if m and m.startswith(EXPORTABLE)})
    shape_materials = sorted({m for v in shape_variants for m in v['materials'] if m and m.startswith(EXPORTABLE)} - set(material_list))
    unexportable_materials = sorted({m for v in wanted + shape_variants for m in v['materials'] if m and not m.startswith(EXPORTABLE)})
    jobs = []
    for kind, items, size in (('mesh', mesh_list, mesh_batch), ('mat', material_list, material_batch), ('mat-engine', shape_materials, material_batch)):
        for start in range(0, len(items), size):
            rows = [dict(kind='static_mesh', path=p, materials=False, materialProperties=False) if kind == 'mesh'
                    else material_item(p) for p in items[start:start + size]]
            # the name carries a content hash: a recomposed batch gets a new name; finished outputs stay valid exports
            digest = hashlib.sha256(json.dumps(rows, sort_keys=True).encode()).hexdigest()[:8]
            name = f'map-{code.lower()}-{kind}-{start // size:03d}-{digest}'
            job = dict(schema='agent-asset-export-job/1', name=name,
                       purpose=f'mapkit map geometry export for {map_path} ({kind} batch {start // size}): static meshes are geometry only; '
                               'materials export their parameter JSON and textures. Private, offline, read-only.',
                       labels=dict(map=code, tool='mapkit', kind=kind), items=rows)
            write_json(plan_dir / 'jobs' / f'{name}.json', job)
            jobs.append(dict(name=name, kind=kind, items=len(rows)))
    inc = [p for p in placements if p['include'] and p['cls'] == 'art']
    sky = [p for p in placements if p['include'] is False and p['cls'] == 'sky']
    tri = sum(variants[p['variant_id']]['triangles'] for p in inc)
    by_level = Counter((p['level'].rsplit('/', 1)[-1], p['cls']) for p in placements)
    summary = dict(schema='mapkit-plan/1', map=map_path, code=code, levels=len(levels),
                   included_levels=[l['name'] or '(persistent)' for l in levels if l['include']],
                   excluded_levels={(l['name'] or '(persistent)'): l['reason'] for l in levels if not l['include']},
                   placements_total=len(placements), placements_included=len(inc), sky_placements=len(sky),
                   placements_by_class=dict(Counter(p['cls'] for p in placements)),
                   placements_by_level_and_class={f'{k[0]}|{k[1]}': v for k, v in sorted(by_level.items())},
                   variants=len(variants), art_variants=sum(1 for v in variants.values() if v['cls'] == 'art'),
                   unique_meshes=len(mesh_list), unique_materials=len(material_list) + len(shape_materials), unexportable_materials=unexportable_materials,
                   engine_shape_placements=sum(1 for p in inc if p.get('geometry_source') == 'engine-shape-library'),
                   engine_shape_meshes=sorted({v['mesh'] for v in shape_variants}),
                   included_triangles=tri, app_triangle_budget=3_200_000,
                   left_out=left_out(census, code),
                   ignored_override_slots=sum(len(p['ignored_overrides']) for p in inc), jobs=jobs,
                   rules=dict(levels=[dict(pattern=p, cls=c, include=i) for p, c, i in LEVEL_RULES],
                              level_art_share=ART_SHARE, level_left_out_share=LEFT_OUT_SHARE,
                              non_art_owner=NON_ART_OWNER.pattern, barrier_class=BARRIER_CLASS.pattern, blocker=BLOCKER_NAME.pattern, light_blocker=LIGHT_BLOCKER.pattern, scenery_mesh=SCENERY_MESH.pattern, sky=SKY_NAME.pattern, vfx_mesh=VFX_MESH.pattern))
    write_json(plan_dir / 'levels.json', levels)
    write_json(plan_dir / 'placements.json', placements, indent=None)
    write_json(plan_dir / 'variants.json', sorted(variants.values(), key=lambda v: v['variant_id']))
    write_json(plan_dir / 'summary.json', summary)
    log(json.dumps({k: summary[k] for k in ('levels', 'placements_total', 'placements_included', 'sky_placements', 'variants',
                                             'unique_meshes', 'unique_materials', 'included_triangles')}))
    return summary
