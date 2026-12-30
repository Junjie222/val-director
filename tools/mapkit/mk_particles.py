"""mapkit particles: the particle systems a map places itself - steam, sparks, dust, falling leaves (stdlib only).

    particles   census -> MapEnv (placements) -> EffectAssetExport (the systems with their materials, pictures and meshes)
                -> <out>/particles/pack/{level-particles.json, native-vfx.json, textures/, meshes/}

The bundle has the same form as the one of the agents' abilities (vfxkit), so the app's own particle translation draws it. A placement that
does not run by itself waits for something in the game to start it, which is not known here: it is left out and counted."""
import hashlib
import json
import os
import re
import shutil
import sys
from collections import Counter
from pathlib import Path

from mk_common import HERE, log, map_identity, progress, read_json, run_native, sha256, write_json
from mk_decals import MAP_ENV
from mk_plan import classify_levels

VFXKIT = HERE.parent / 'vfxkit'
PACKED = HERE.parent.parent / 'tools' / 'EffectAssetExport' / 'EffectAssetExport.exe'
EFFECT_EXPORT = Path(os.environ.get('MVM_EFFECT_EXPORT') or (PACKED if PACKED.is_file() else VFXKIT / 'EffectAssetExport' / 'bin' / 'Release' / 'net10.0' / 'EffectAssetExport.exe'))
SCRIPTS = tuple(VFXKIT / name for name in ('effect_bundle.py', 'effect_source.py', 'png_pixels.py'))
SCHEMA, JOB = 'mvm-level-particles-1', 'effect-export-job/1'
SYSTEM = re.compile(r'ShooterGame/Content/[A-Za-z0-9_/.\-]+\.uasset$')
MOST = 4000


def levels_with_them(census, code):
    """The levels every match loads that the count of missing particles (mk_plan.left_out) is made from."""
    return [level['Package'] for level, row in zip(census['Levels'], classify_levels(census, code))
            if level.get('StreamingClass') in (None, 'LevelStreamingAlwaysLoaded') and not level.get('Error') and row[1] in ('art', 'persistent', 'lighting', 'vfx')
            and (level.get('ExportClasses') or {}).get('ParticleSystemComponent')]


def listing(out, map_path, levels):
    target = out / 'particles' / 'dump'
    if not (target / 'env.json').exists():
        if target.exists():
            n = 1
            while target.with_name(f'dump.incomplete-{n}').exists():
                n += 1
            target.rename(target.with_name(f'dump.incomplete-{n}'))
        request = out / 'particles' / 'levels.json'
        write_json(request, dict(schema='mapkit-env-levels/1', map=map_path, levels=levels, classes=['ParticleSystemComponent']), overwrite=True)
        code, lines = run_native(MAP_ENV, [request, target], 30)
        (out / 'particles' / 'run.log').write_text('\n'.join(lines), encoding='utf-8')
        if not (target / 'env.json').exists():
            raise SystemExit(f'the particles of the map could not be listed (exit {code})')
    document = read_json(target / 'env.json')
    if document.get('Map') != map_path:
        raise SystemExit('the list of particles belongs to another map')
    return document


def chosen(document):
    """([placement], {reason: how many are not shown})."""
    rows, left = [], Counter()
    for level in document['Levels']:
        for c in level['Components']:
            p, flags = c.get('Particles') or {}, c.get('OwnerFlags') or {}
            why = ('not shown' if flags.get('bHidden') is True or p.get('Visible') is False or p.get('HiddenInGame') is True else
                   'started by something in the game' if p.get('AutoActivate') is False else
                   'without a system of the game files' if not SYSTEM.match(p.get('Template') or '') else 'without a place' if not c.get('Transform') else None)
            if why:
                left[why] += 1
            else:
                rows.append((c, p))
    return rows, left


def export(out, code, roots):
    """The systems with everything they draw with; a finished run of the same list is used again."""
    job = dict(schema=JOB, roots=sorted(roots), follow=True)
    name = f'map-{code.lower()}-particles-{hashlib.sha256(json.dumps(job).encode()).hexdigest()[:8]}'
    folder, request = out / 'particles' / 'export' / name, out / 'particles' / f'{name}.job.json'
    if (folder / 'finished').is_file():
        return folder
    if folder.exists():
        n = 1
        while folder.with_name(f'{name}.incomplete-{n}').exists():
            n += 1
        folder.rename(folder.with_name(f'{name}.incomplete-{n}'))
    folder.parent.mkdir(parents=True, exist_ok=True)
    write_json(request, job, overwrite=True)
    code_, lines = run_native(EFFECT_EXPORT, [request, folder, folder.parent.resolve()], 60)
    (out / 'particles' / 'export.log').write_text('\n'.join(lines), encoding='utf-8')
    if code_ != 0 or not (folder / 'export-results.json').is_file():
        raise SystemExit(f'the particles of the map could not be exported (exit {code_})')
    (folder / 'finished').write_text('', encoding='ascii')
    return folder


def bundled(folder, pack, code, roots):
    """The app's particle bundle of these systems; ({package: its path in the bundle}, counts, {what could not be read: why})."""
    sys.path.insert(0, str(VFXKIT))
    from effect_bundle import Bundle, Files, finish
    from effect_source import Source
    source = Source([folder])
    bundle, paths = Bundle(source), {}
    for package in sorted(roots):
        game = '/Game/' + package[len('ShooterGame/Content/'):-len('.uasset')]
        path = bundle.particle(game + '.' + game.rsplit('/', 1)[-1])
        if path in bundle.particles:
            paths[package] = path
    files = Files(pack)
    counts = finish(bundle, files, f'map particles {code}')
    write_json(pack / 'manifest.json', {'schema': 'mvm-native-vfx-manifest-1', 'agent': None, 'native-vfx.json': files.rows['native-vfx.json'], 'files': {k: v for k, v in files.rows.items() if k != 'native-vfx.json'}})
    return paths, counts, {k: v[1] or v[0] for k, v in bundle.missing.items()}


def particles(out, map_path):
    out = Path(out)
    code, _ = map_identity(map_path)
    target = out / 'particles'
    if (target / 'verification.json').exists():
        log('particles exist:', target)
        return read_json(target / 'verification.json')
    census = read_json(out / 'census' / 'census.json')
    if census.get('Map') != map_path:
        raise SystemExit('census belongs to another map')
    target.mkdir(parents=True, exist_ok=True)
    levels, rows, left, listed = levels_with_them(census, code), [], Counter(), 0
    if levels:
        progress('Reading steam, sparks and dust')
        document = listing(out, map_path, levels)
        rows, left = chosen(document)
        listed = sum(len(level['Components']) for level in document['Levels'])
    pack = target / 'pack'
    if pack.exists():
        shutil.rmtree(pack)  # an unfinished run of this stage; nothing else writes here
    pack.mkdir(parents=True)
    placed, counts, missing, paths = [], {}, {}, {}
    if rows:
        roots = {p['Template'] for _, p in rows}
        paths, counts, missing = bundled(export(out, code, roots), pack, code, roots)
    for c, p in rows:
        if p['Template'] not in paths:
            left['system that could not be read'] += 1
            continue
        t = c['Transform']
        placed.append(dict(name=f'{c["Owner"]} / {c["Export"]}', system=paths[p['Template']], location=t['TranslationUECm'], rotation=t['RotationUEQuat'], scale=t['Scale3D'], farthest=float(p.get('Farthest') or 0),
                           parameters=[{k.lower(): v for k, v in row.items() if v is not None} for row in p.get('Parameters') or []], materials=p.get('Materials') or []))
    if len(placed) > MOST:
        raise SystemExit('too many particle systems in this map')
    write_json(pack / 'level-particles.json', dict(schema=SCHEMA, codename=code, placed=placed))
    checks = [dict(name='every placement is drawn or counted', passed=len(placed) + sum(left.values()) == listed),
              dict(name='the list names this map', passed=read_json(pack / 'level-particles.json')['codename'] == code)]
    files = {f'map-particles/{p.relative_to(pack).as_posix()}': dict(sha256=sha256(p), bytes=p.stat().st_size) for p in sorted(pack.rglob('*')) if p.is_file()}
    checks += [dict(name=name, passed=files[name]['sha256'] == Path(name).stem) for name in files if len(Path(name).stem) == 64]
    scene = out / 'scene' / f'{code.lower()}-world.glb'
    layer = dict(file='map-particles/level-particles.json', sha256=files['map-particles/level-particles.json']['sha256'], placed=len(placed))
    write_json(target / 'map-pack-layers.json', dict(schema='mapkit-particle-layers/1', map=map_path, scene_sha256=sha256(scene) if scene.exists() else None,
               layers=dict(particles=layer) if placed else {}, copy_into_pack={'map-particles': str(pack)}, files=files), overwrite=True)
    report = dict(schema='mapkit-particles-verification/1', map=map_path, passed=sum(c['passed'] for c in checks), total=len(checks), checks=checks, drawn=len(placed), systems=len(paths),
                  left_out=dict(left.most_common()), counts=counts, unreadable=missing)
    write_json(target / 'verification.json', report)
    log('particles:', json.dumps({k: report[k] for k in ('drawn', 'systems', 'left_out', 'counts')}))
    return report
