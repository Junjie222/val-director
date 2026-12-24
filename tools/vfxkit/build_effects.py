"""One agent's effect bundle from its finished exports, in a process of its own so that its memory is given back.

  build_effects.py plan <code> <classes export> <listing.json> <new clips.job.json>
      the second export this agent needs: the animations of its abilities in first and third person and of the things they send out.
      Writes a job with no packages when there are none.
  build_effects.py stage <code> <classes export> <clips export or -> <listing.json> <new bundle folder> <game version> [<work folder> [<why>]]
      <bundle>/native-vfx.json (mvm-native-vfx-1), manifest.json, textures/, meshes/, and when the agent has them ability-pov/, ability-3p/
      and creatures/; <bundle>.report.json says how many classes the game holds, how many are in the bundle and what was left out. <why>: the reason
      the animations could not be exported; every ability and creature that needs one is then named as left out.
  build_effects.py common <export> <new bundle folder> <game version> [<work folder>]
      the same bundle for what belongs to no agent, with muzzle/, hits/ and impacts/ beside it (gun_effects.py).

A bundle is complete in itself: the program can be pointed at one agent's folder. Pictures and meshes that another finished bundle under
<work folder>/*/*/bundle already holds are the same file on disk."""
import json, sys, time
from pathlib import Path
HERE = Path(__file__).resolve().parent
for kit in ('vfxkit', 'mapkit'): sys.path.insert(0, str(HERE.parent / kit))
import ability_arms, ability_bodies, ability_creatures, gun_effects  # noqa: E402
from effect_bundle import Bundle, Files, finish  # noqa: E402
from effect_source import Source, leaf, package_file  # noqa: E402
from mk_common import log, long_path, read_json, sha256, write_json  # noqa: E402

JOB, SUPPLEMENT, NO_CLIPS = 'effect-export-job/1', 'ability-3p/supplement.json', 'its animations could not be exported'


def load(classes_export, listing):
    source = Source([classes_export]); classes = [c for c in source.classes if source.has(c)]
    return source, classes, read_json(listing)['Paths']


def plan(code, classes_export, listing, job):
    source, classes, paths = load(classes_export, listing); bundle = Bundle(source); bundle.build(classes)
    arms = ability_arms.find(source, classes); bodies = ability_bodies.find(source, classes, paths); wanted = ability_arms.clip_packages(arms) + ability_bodies.clip_packages(bodies) + ability_creatures.clip_packages(ability_creatures.find(source, bundle, classes, paths))
    wanted += [package_file(p) for side, needed in (('1P', ability_arms.needs_own(source, arms)), ('3P', ability_bodies.needs_own(source, bodies))) if needed and (p := ability_arms.own_model(code, side, paths))]
    write_json(job, {'schema': JOB, 'roots': sorted(set(wanted)), 'follow': False}); log(f'{code}: {len(set(wanted))} animations')


def held(work):
    """{hash: file} of the pictures and meshes other finished bundles already hold; every file is named by its hash."""
    return {path.stem: path for sub in ('textures', 'meshes', 'ability-pov', 'ability-3p') for path in Path(work).glob(f'*/*/bundle/{sub}/*.*') if len(path.stem) == 64} if work else {}


def reason(bundle, path):
    kind, why = bundle.missing[path]; return f'{kind}: {why}' if why else kind


def finished(source, bundle, files, code, version, classes, counts, left, started, **more):
    """Writes the bundle's manifest and its report."""
    out = files.folder; left = left + [{'class': leaf(c), 'reason': source.error(c)} for c in sorted(classes) if not source.has(c)] + [{'class': leaf(c), 'reason': 'unreadable package'} for c in source.unreadable]
    left += [{'class': path, 'reason': reason(bundle, path)} for path in sorted(bundle.missing)]
    document = files.rows.pop('native-vfx.json')
    write_json(out / 'manifest.json', {'schema': 'mvm-native-vfx-manifest-1', 'agent': code, 'replay_builds': [version], 'native-vfx.json': document, **({'ability_supplements': [{'agent': code, 'file': SUPPLEMENT, 'sha256': files.rows[SUPPLEMENT]}]} if SUPPLEMENT in files.rows else {}), 'files': [{'file': name, 'sha256': digest} for name, digest in sorted(files.rows.items())]})
    report = {'agent': code, 'classes_in_game': len(classes) + len(source.unreadable), 'classes_exported': sum(1 for c in classes if source.has(c)), 'counts': counts, **more, 'left_out': left, 'bytes': sum((out / name).stat().st_size for name in files.rows) + (out / 'native-vfx.json').stat().st_size,
              'native-vfx.json': {'sha256': document, 'bytes': (out / 'native-vfx.json').stat().st_size}, 'seconds': round(time.monotonic() - started, 1)}
    write_json(out.with_name(out.name + '.report.json'), report, overwrite=True); log(json.dumps({k: report[k] for k in ('agent', 'classes_in_game', 'classes_exported', 'bytes', 'seconds')} | counts | {'left_out': len(left)}))


def common(export, out, version, work=None):
    started = time.monotonic(); source = Source([export]); classes = [p for p in source.rows if source.kind(p) == 'class']; out = long_path(out); out.mkdir(parents=True)
    bundle, files, counts, left = gun_effects.stage(source, [c for c in classes if source.has(c)], out, version, held(work)); counts = finish(bundle, files, 'generated common') | counts
    for path in sorted(p for sub in ('muzzle', 'hits', 'impacts') for p in (out / sub).rglob('*') if p.is_file()): files.rows[path.relative_to(out).as_posix()] = sha256(path)
    finished(source, bundle, files, '_Common', version, classes, counts, left, started)


def stage(code, classes_export, clips_export, listing, out, version, work=None, why=None):
    started = time.monotonic(); source, classes, paths = load(classes_export, listing); clips = Source([clips_export]) if clips_export != '-' else None; out = long_path(out); out.mkdir(parents=True)
    abilities = ability_arms.find(source, classes) if clips else []; bundle = Bundle(source); bundle.build(classes, sorted({p['particle'] for a in abilities for p in a['particles']}))
    files = Files(out, held(work)); left = []; arms = []; creatures = []; bodies = {'routes': 0, 'held': 0, 'models': 0}
    if clips and abilities:
        try: arms, missing = ability_arms.stage(source, clips, abilities, files); left += missing
        except ValueError as error: left += [{'class': name, 'reason': str(error)} for name in ('first-person abilities', *(a['class'] for a in abilities))]
    if clips:
        try: bodies, missing = ability_bodies.stage(source, clips, ability_bodies.find(source, classes, paths), files); left += missing
        except ValueError as error: left.append({'class': 'third-person abilities', 'reason': str(error)})
    if clips: creatures, missing = ability_creatures.stage(source, clips, ability_creatures.find(source, bundle, classes, paths), files); left += missing
    if why: left += [{'class': 'animations', 'reason': f'{NO_CLIPS}: {why}'}, *({'class': name, 'reason': NO_CLIPS} for name in [*(a['class'] for a in ability_arms.find(source, classes)), *(leaf(c['mesh']) for c in ability_creatures.find(source, bundle, classes, paths))])]
    counts = finish(bundle, files, f'generated {code}')
    finished(source, bundle, files, code, version, source.classes, counts, left, started, first_person=arms, third_person=bodies, creatures=creatures)


def main(argv=None):
    argv = sys.argv[1:] if argv is None else argv
    if len(argv) == 5 and argv[0] == 'plan': plan(*argv[1:])
    elif len(argv) in (7, 8, 9) and argv[0] == 'stage': stage(*argv[1:])
    elif len(argv) in (4, 5) and argv[0] == 'common': common(*argv[1:])
    else: raise SystemExit(__doc__)


if __name__ == '__main__': main()
