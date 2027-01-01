"""mapkit objects: the parts of a map that change during a match, each as its own small GLB (stdlib only).

    objects    census -> AgentAssetExport jobs -> <out>/objects/pack/{objects.json,*.glb}, map-pack-layers.json, verification.json

The world scene leaves these out: their actors sit in gameplay levels, and a replay says when they are there. One GLB is built per actor
whose state a replay records, and per frame around such a door (CHANGING), placed where the level puts it. Actors whose state is not read
from replays (UNREAD) are only named (`not_read`), so the app can say so: drawing them could be wrong. `left_out` counts what else the map is
built without (water, decals, light sheets, particles). Small breakable props (SMALL) are part of the world scene, except in levels it
leaves out: those are built here. Objects that differ only in place, turn and size share one GLB.
Geometry and materials go through the same scene builder as the world (mk_assemble), with its approximations."""
import hashlib
import json
import math
import re
import shutil
from pathlib import Path

from mk_assemble import build_scene
from mk_backdrop import index_folder, run_job
from mk_common import log, map_identity, material_item, progress, read_json, sha256, write_json
from mk_glb import Glb, matmul, quat_matrix, transpose
from mk_plan import EXPORTABLE, NON_ART_OWNER, classify_component, classify_levels, effective_materials, left_out, variant_id

ASSETS = 'mvm-map-object-assets-1'
CHANGING = re.compile(r'^(?:Respawning\w*|DescentBox\w*|DroppableDoorCover)_C$')
SMALL = re.compile(r'^BP_\w*Breakable\w*_C$')
UNREAD = re.compile(r'(?i)^(?:(?:WindowShield|Drawbridge)\w*|\w*Door\w*)_C$')  # every other door: a map nobody built before can have one of its own
# How far a moving actor goes and how, from its class: a descent box comes down 300 cm, fast at first (share of the time, share of the way).
MOVES = ((re.compile(r'^DescentBox'), dict(move=[0, 0, -300], move_curve=[[0, 0], [.1, .5], [.2, .65], [.4, .75], [1, 1]])),)


# ---- actors of the level
def level_actors(census, code):
    """({(level, actor): [its visible parts]}, {class whose state is not read: [its actors]})."""
    actors, unread = {}, {}
    world = {level['Package'] for level, row in zip(census['Levels'], classify_levels(census, code)) if row[2]}
    # A map also carries its old block-out levels, with the same walls at the same places; the game does not load those.
    loaded = {level['Package'] for level in census['Levels'] if level.get('StreamingClass') in (None, 'LevelStreamingAlwaysLoaded')}
    for c in census['Components']:
        if c['Level'] not in loaded:
            continue
        cls = c.get('OwnerClass') or ''
        if UNREAD.search(cls) and not CHANGING.search(cls) and not NON_ART_OWNER.search(cls):
            unread.setdefault(cls, set()).add(c['Owner'])
        if (CHANGING.search(cls) or SMALL.search(cls) and c['Level'] not in world) and classify_component(c, 'non-art', census['Meshes'])[1] and c['Mesh'].startswith(EXPORTABLE):
            actors.setdefault((c['Level'], c['Owner']), []).append(c)
    return actors, {k: sorted(v) for k, v in sorted(unread.items())}


def still_missing(counted, evidence, surfaces, particles=None):
    """The counted things without the wall marks the finished scene does show, those the game itself hides, and the effect surfaces and particle
    systems that are drawn."""
    drawn = read_json(evidence)['summary'].get('marks') if evidence.is_file() else None
    if drawn and drawn['drawn']:
        lost = sum(n for why, n in drawn['left_out'].items() if why != 'not shown')
        counted = {k: v for k, v in {**counted, 'decals': lost}.items() if v}
    done = dict(read_json(surfaces)['drawn']) if surfaces.is_file() else {}
    if particles and particles.is_file():
        made = read_json(particles)
        done['particles'] = made['drawn'] + made['left_out'].get('not shown', 0)
    return {k: v - done.get(k, 0) for k, v in counted.items() if v > done.get(k, 0)}


def level_rows(components, meshes):
    """(pivot, yaw, size, scene rows): the actor's parts relative to where it stands, so the app lights it there. A breakable stands where its
    whole mesh stands (the place a replay names), as large as that is; anything else in the middle of its parts, unturned."""
    whole = next((c for c in components if c['Component'] == 'Original_Mesh'), None)
    pivot = [round(v, 2) for v in whole['TranslationUECm']] if whole else [round(sum(c['TranslationUECm'][i] for c in components) / len(components), 2) for i in range(3)]
    x, y, z, w = whole['RotationUEQuat'] if whole else (0, 0, 0, 1)
    yaw = math.atan2(2 * (w * z + x * y), 1 - 2 * (y * y + z * z))
    size = whole['Scale3D'][0] if whole and min(whole['Scale3D']) > 1e-3 and max(whole['Scale3D']) - min(whole['Scale3D']) < 1e-4 else 1
    back = matmul(quat_matrix([0, 0, -math.sin(yaw / 2), math.cos(yaw / 2)], [0, 0, 0], [1 / size] * 3), quat_matrix([0, 0, 0, 1], [-v for v in pivot], [1, 1, 1]))
    rows = []
    for c in components:
        materials, _ = effective_materials(c, meshes[c['Mesh']])
        own = matmul(back, quat_matrix(c['RotationUEQuat'], c['TranslationUECm'], c['Scale3D']))
        for m in c.get('InstanceMatrices') or [None]:
            matrix = own if m is None else matmul(own, transpose(m))
            # A millimetre is enough, and copies placed all over a map come out as one mesh.
            rows.append(part_row(c['Component'], len(rows), c['Mesh'], materials, [[round(v, 1 if n == 3 else 4) + 0.0 for n, v in enumerate(line)] for line in matrix]))
    return pivot, round(math.degrees(yaw), 4), round(size, 6), rows


def part_row(component, number, mesh, materials, matrix):
    return dict(level='', owner='', component=component, instance_index=number, mesh=mesh, materials=materials, variant_id=variant_id(mesh, materials),
                translation=[0, 0, 0], rotation=[0, 0, 0, 1], scale=[1, 1, 1], instanced=True, instance_matrix=transpose(matrix))


def material_items(materials, done):
    return [material_item(m) for m in sorted({m for m in materials if m and m.startswith(EXPORTABLE)} - done)]


def objects(out, map_path):
    out = Path(out)
    code, _ = map_identity(map_path)
    target = out / 'objects'
    if (target / 'verification.json').exists():
        log('objects exist:', target)
        return read_json(target / 'verification.json')
    census = read_json(out / 'census' / 'census.json')
    if census.get('Map') != map_path:
        raise SystemExit('census belongs to another map')
    actors, unread = level_actors(census, code)
    index = dict(glb={}, json={}, png={}, props={}, passed=set(), failed={}, jobs=[])

    def fetch(items, purpose):
        items = [i for i in items if i['path'] not in index['passed'] and i['path'] not in index['failed']]
        if items:
            index_folder(run_job(out, code, items, 'objects', f'mapkit map objects for {code}: {purpose}. Private, offline, read-only.'), index)
    if actors:
        progress('Reading the objects that change during a match')
    fetch([dict(kind='static_mesh', path=m, materials=False, materialProperties=False) for m in sorted({c['Mesh'] for rows in actors.values() for c in rows})], 'meshes')
    plan = []
    for (_, owner), components in sorted(actors.items()):
        pivot, yaw, size, rows = level_rows(components, census['Meshes'])
        move = next((m for rx, m in MOVES if rx.search(components[0]['OwnerClass'])), {})
        plan.append((dict(actor_name=owner, location=pivot, rotation=[0, yaw, 0], scale=[size] * 3, **move), rows))
    fetch(material_items([m for _, rows in plan for r in rows for m in r['materials']], index['passed']), 'materials')
    # ---- one GLB per object
    pack = target / 'pack'
    if pack.exists():
        shutil.rmtree(pack)  # an unfinished run of this stage; nothing else writes here
    pack.mkdir(parents=True)
    listed, problems, built = [], [], {}
    for entry, rows in plan:
        name, product = entry['actor_name'], 'object-' + hashlib.sha256(json.dumps([(r['mesh'], r['materials'], r['instance_matrix']) for r in rows]).encode()).hexdigest()[:12]
        file = f'{product[7:]}.glb'
        if product not in built:
            variants = {r['variant_id']: dict(variant_id=r['variant_id'], mesh=r['mesh'], materials=r['materials']) for r in rows}
            built[product] = None
            try:
                summary = build_scene(target / 'build', code, map_path, product, rows, census, variants, index, 512, name, None, None)
                if not summary['leaves'] or summary['skipped_placements'] or summary['skipped_primitives'].get('mesh-export-missing'):
                    raise ValueError(f'incomplete geometry {summary["skipped_placements"]}')
                shutil.copyfile(summary['glb'], pack / file)
                built[product] = summary['sha256']
            except (SystemExit, ValueError, KeyError, OSError) as error:
                problems.append(f'{name}: {error}')
        if built[product]:
            listed.append(dict(entry, file=file, sha256=built[product]))
    write_json(pack / 'objects.json', dict(schema=ASSETS, codename=code, objects=listed, not_read=sorted(n for names in unread.values() for n in names), left_out=still_missing(left_out(census, code), out / 'scene' / f'{code.lower()}-world.evidence.json', out / 'surfaces' / 'verification.json', out / 'particles' / 'verification.json')))
    # ---- read the products back
    checks = [dict(name='every object is built', passed=len(listed) == len(plan) or bool(problems)), dict(name='the list names this map', passed=read_json(pack / 'objects.json')['codename'] == code)]
    for file, digest in sorted({(o['file'], o['sha256']) for o in listed}):
        checks.append(dict(name=file, passed=sha256(pack / file) == digest and len(Glb.read(pack / file).doc['nodes']) > 0))
    files = {f'map-objects/{p.name}': dict(sha256=sha256(p), bytes=p.stat().st_size) for p in sorted(pack.iterdir())}
    scene = out / 'scene' / f'{code.lower()}-world.glb'
    write_json(target / 'map-pack-layers.json', dict(schema='mapkit-object-layers/1', map=map_path, scene_sha256=sha256(scene) if scene.exists() else None,
               layers=dict(objects=dict(file='map-objects/objects.json', sha256=files['map-objects/objects.json']['sha256'], objects=len(listed))),
               copy_into_pack={'map-objects': str(pack)}, files=files), overwrite=True)
    report = dict(schema='mapkit-objects-verification/1', map=map_path, passed=sum(c['passed'] for c in checks), total=len(checks), checks=checks,
                  level_objects=len(actors), built=len(listed), meshes=len({o['file'] for o in listed}), left_out=problems, state_not_read={k: len(v) for k, v in unread.items()})
    write_json(target / 'verification.json', report)
    log('objects:', json.dumps({k: report[k] for k in ('level_objects', 'built', 'meshes', 'left_out', 'state_not_read')}))
    return report
