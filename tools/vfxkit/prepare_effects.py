"""Ability effects of the installed game in one run: every ability class and effect container of the agents asked for.

  prepare_effects.py --out <work folder> --pack <new pack folder> --build-scan <build-scan.json> [--agents Smonk,Hunter | --wanted <list.json>]

One listing of the installed packages; then for each agent (several at once while there is memory for it) two exports through the map kit's guard (its classes with everything they
draw, then the animations of its abilities and creatures) and its bundle <Code>/ (mvm-native-vfx-1); beside them _Common/, the
flashes, hits and wall impacts of the default guns, the effects of the spike and the ultimate orbs. Classes come from the installed game's own
package list, never from a replay, so no bundle holds recorded data. effects-manifest.json (mvm-effects-set-1) names the game version,
every bundle with its hash, every file, and what was left out and why.

The run goes on where it was stopped: a finished agent stays, an unfinished part is renamed to <name>.incomplete-<n> and made again.
What another version of this tool made is not reused: after new scripts the bundles are put together again from the exports that still
fit, after a new exporter the exports are made again too.
An agent whose animations could not be exported is made without them, says so in left_out and is tried once more at the end of the run;
it does not count as finished, so a later run tries it again too.
Exit 75: something outside the run was in the way (the game was started, too little memory), the same command goes on later. An agent
that cannot be read is left out and named; without any agent there is no pack. Without --agents every agent of the game is made.
--wanted names what one match still lacks (mvm-effects-wanted-1): its agents, and _Common only when no set here has it. The set then says what it was
asked for ("asked") and stands beside the sets of other matches; the app takes each agent from the newest set that holds it.

Reads the map kit's environment variables (MVM_PAKS, MVM_USMAP, MVM_BUNDLE, MVM_RUN_LOCKED, MVM_TASK5) and MVM_ANIMATION_EXPORT (for the
listing) and MVM_EFFECT_EXPORT (without it: the exporter beside these scripts in a copy of the map tools). It does not launch the game, use the network or write inside the installation. The pack is game-derived
data for this PC only."""
import argparse, hashlib, json, os, re, shutil, sys, time
from pathlib import Path

HERE = Path(__file__).resolve().parent
for kit in ('vfxkit', 'agentkit', 'mapkit'): sys.path.insert(0, str(HERE.parent / kit))
import gun_effects  # noqa: E402
from mk_common import Stopped, log, long_path, plain_path, progress, read_json, sha256, side_by_side, write_json  # noqa: E402
from prepare_characters import AGENT, Run, game_version, link, move_aside, tool  # noqa: E402

SCHEMA, WANTED, JOB, CHARACTERS = 'mvm-effects-set-1', 'mvm-effects-wanted-1', 'effect-export-job/1', 'ShooterGame/Content/Characters/'
KIT = 2  # the same number as EffectSets.Kit in the app; raise both when older sets have to be made again
# Not part of an ability in a match: other platforms, menus, the agent's own body class and its body and arms (made with the characters).
# What an effect, a material or a mesh draws with is read all the same.
EXCLUDE = [r'/Console/', r'_Console\.uasset$', r'/CharSelect/', r'/(PS_)?AgentSelect/', r'/FXC_CharacterSelect_', r'/UI(Assets)?/', r'/LiveNarrative/', r'/NPE/', r'_(PC|PCharacter)\.uasset$', r'/Characters/\w+/S0/[13]P/Models/[^/]*_S0_(\w+_)?Skelmesh\.uasset$', r'/_Core/[13]P/Models/[^/]*_Skelmesh\.uasset$']
# The packages outside the agents' folders that gun_effects.py looks for.
LISTED = [CHARACTERS, gun_effects.GUNS, *(f'ShooterGame/Content/{folder}/' for folder in ('Environment/PhysicalMaterials', 'Equippables/Bomb', 'GameModes/Bomb', 'GameObjects/CollectibleOrbs', 'Blueprints/Environment', 'Gear'))]
FOE = re.compile(r'_FOE(?=(_VFX)?\.uasset$)', re.I)  # the enemy-coloured twin of an effect; scripts choose it, so no exported property names it
SKELETONS = [CHARACTERS + '_Core/1P/Models/FP_Core_Skeleton.uasset', CHARACTERS + '_Core/3P/Models/Core_Skeleton.uasset']
SUPPLEMENT = 'ability-3p/supplement.json'  # held poses, casts and held models as others see them; the app reads the list ability_supplements
COMMON = '_Common'  # what belongs to no agent; the app loads a bundle whose name starts with _ for every match
PARTS = {'muzzle': 'muzzle/native-muzzle-profiles.json', 'muzzle_materials': 'muzzle/materials-manifest.json', 'hits': 'hits/native-vfx.json', 'impacts': 'impacts/world-impacts.json'}


def agent_codes(paths): return sorted({match.group(1) for match in map(AGENT.match, paths) if match})


def chosen(codes, wanted):
    """The agents to make, in the order asked for, and the names the installed game does not have."""
    if not wanted: return codes, []
    known = {code.lower(): code for code in codes}; names = list(dict.fromkeys(name.strip() for name in wanted.split(',') if name.strip()))
    return list(dict.fromkeys(known[n.lower()] for n in names if n.lower() in known)), [n for n in names if n.lower() not in known]


def read_wanted(path):
    """The agents of a list, each once; the names become part of a game path, so anything else is refused."""
    try: row = json.loads(Path(path).read_text(encoding='utf-8-sig'))
    except (OSError, ValueError) as error: raise SystemExit(f'The list of wanted abilities cannot be read: {plain_path(error)}')
    names = row.get('agents') if isinstance(row, dict) and row.get('schema') == WANTED else None
    if not isinstance(names, list) or not 0 < len(names) <= 100 or not all(isinstance(name, str) and re.fullmatch(r'[A-Za-z0-9_]{1,64}', name) for name in names): raise SystemExit('The list of wanted abilities has an unknown format.')
    return list(dict.fromkeys(names))


def listing_job(): return {'schema': 'animation-listing-job/1', 'prefixes': LISTED}


def enemy_coloured(code, paths):
    """The agent's packages that are the enemy's colour of another one."""
    known = {path.lower() for path in paths}; return [path for path in paths if path.startswith(f'{CHARACTERS}{code}/') and FOE.search(path) and FOE.sub('', path).lower() in known and not any(re.search(rule, path) for rule in EXCLUDE)]


def classes_job(code, paths=()): return {'schema': JOB, 'folders': [f'{CHARACTERS}{code}/'], 'exclude': EXCLUDE, 'roots': sorted({*SKELETONS, *enemy_coloured(code, paths)}), 'follow': True}


def common_job(paths): return {'schema': JOB, 'folders': gun_effects.FOLDERS, 'exclude': gun_effects.EXCLUDE, 'roots': sorted({*gun_effects.roots(paths), *SKELETONS}), 'follow': True}


def scripts():
    """The version of the scripts that put a bundle together."""
    return hashlib.sha256(b''.join(path.name.encode() + path.read_bytes() for path in sorted(HERE.glob('*.py')) if not path.name.startswith('test_'))).hexdigest()


def current(mark, stamp): return mark.is_file() and mark.read_text(encoding='ascii') == stamp


def export(run, effect, document, folder, minutes):
    """An export of this job by this exporter; one of another job or another exporter is set aside, and what was built from it
    is no longer finished. None, or what the tool said."""
    job, mark, exe = folder.with_name(folder.name + '.job.json'), folder.with_name(folder.name + '.exporter'), Path(effect); program = next((p for p in (exe.with_suffix('.dll'), exe) if p.is_file()), None); stamp = sha256(program) if program else ''
    if job.is_file() and (read_json(job) != document or not current(mark, stamp)): move_aside(folder); job.unlink()
    if not (folder / 'finished').is_file(): (folder.parent / 'finished').unlink(missing_ok=True)
    mark.parent.mkdir(parents=True, exist_ok=True); mark.write_text(stamp, encoding='ascii'); return run.export(effect, run.job(job, document), folder, minutes)


def common(run, version, effect):
    """Exports and builds what belongs to no agent; returns None, or why it could not be made."""
    folder = run.out / 'shared' / COMMON; stamp = scripts()
    if problem := export(run, effect, common_job(read_json(run.out / 'listing' / 'listing.json')['Paths']), folder / 'classes', 90): return problem
    if current(folder / 'finished', stamp): return None
    move_aside(folder / 'bundle')
    code, said = run.script(HERE / 'build_effects.py', ['common', folder / 'classes', folder / 'bundle', version, run.out])
    if code != 0: return said
    log(said); (folder / 'finished').write_text(stamp, encoding='ascii'); return None


def agent(run, code, version, effect):
    """Exports and builds one agent; returns (None, or why it could not be made; None, or why it was made without its animations)."""
    folder = run.out / 'agents' / code; listing = run.out / 'listing' / 'listing.json'; stamp = scripts()
    if problem := export(run, effect, classes_job(code, read_json(listing)['Paths']), folder / 'classes', 90): return problem, None
    if current(folder / 'finished', stamp): return None, None
    plan = folder / 'clips.plan.json'; plan.unlink(missing_ok=True)
    code_, said = run.script(HERE / 'build_effects.py', ['plan', code, folder / 'classes', listing, plan])
    if code_ != 0: return said, None
    clips, still = '-', None
    if read_json(plan)['roots']:
        still = export(run, effect, read_json(plan), folder / 'clips', 60)
        if still: log(f'agent {code}: its animations are left out: {still}')
        else: clips = folder / 'clips'
    move_aside(folder / 'bundle')
    code_, said = run.script(HERE / 'build_effects.py', ['stage', code, folder / 'classes', clips, listing, folder / 'bundle', version, run.out, *([still[:300]] if still else [])])
    if code_ != 0: return said, None
    log(said)
    if not still: (folder / 'finished').write_text(stamp, encoding='ascii')
    return None, still


def prepare(run, pack, version, animation, effect, wanted=None, asked=None):
    out = run.out; shared = asked is None or COMMON in asked
    if asked is not None: wanted = ','.join(name for name in asked if name != COMMON)
    progress('Listing the abilities of the installed game')
    run.need(animation, run.job(out / 'listing.job.json', listing_job()), out / 'listing', 'The game files could not be listed')
    codes, unknown = chosen(agent_codes(read_json(out / 'listing' / 'listing.json')['Paths']), wanted) if wanted or asked is None else ([], []); left = [{'agent': name, 'class': None, 'reason': 'The installed game has no agent of this name'} for name in unknown]
    if not codes and not (asked and shared): raise SystemExit('The installed game holds no agent this tool knows how to read.')
    done = []

    def make(code): started = time.monotonic(); made = (common(run, version, effect), None) if code == COMMON else agent(run, code, version, effect); return (*made, time.monotonic() - started)
    def pass_over(codes, what):
        """Several agents at once while there is memory for it, the shared effects beside them."""
        ended = 0; again = []
        def show(): progress(f'{what}, part {min(ended + 1, len(codes))} of {len(codes)}')
        def take(code, result):
            nonlocal ended
            problem, still, seconds = result
            if problem: left.append({'agent': code, 'class': None, 'reason': problem}); log(f'{code} left out: {problem}')
            else: done.append(code); log(f'{code}: {seconds:.0f} s')
            if still: again.append(code)
            ended += 1; show()
        show(); side_by_side(codes, make, take); return again
    if again := pass_over([*([COMMON] if shared else []), *codes], 'Preparing the abilities'):
        for code in again: done.remove(code)
        pass_over(again, 'Trying the ability animations again')
    order = [*codes, COMMON]; done.sort(key=order.index); left.sort(key=lambda row: order.index(row['agent']) if row['agent'] in order else -1)
    if not done or codes and done == [COMMON]: raise SystemExit('No agent could be made: ' + next(row['reason'] for row in left if row['agent'] in codes or not codes))

    progress('Putting the ability effects together')
    move_aside(pack); pack.mkdir(parents=True); rows = []
    for code, folder in ((code, out / ('shared' if code == COMMON else 'agents') / code) for code in done):
        shutil.copytree(folder / 'bundle', pack / code, copy_function=link); report = read_json(folder / 'bundle.report.json')
        row = {'code': code, 'manifest': f'{code}/native-vfx.json', **report['native-vfx.json'], 'files_manifest_sha256': sha256(pack / code / 'manifest.json'), 'classes_in_game': report['classes_in_game'], 'classes_exported': report['classes_exported'], 'total_bytes': report['bytes']}
        rows.append({**row, 'guns': report['counts']['guns'], **{name: f'{code}/{path}' for name, path in PARTS.items() if (pack / code / path).is_file()}} if code == COMMON else {**row, 'first_person': len(report['first_person']), 'third_person': report['third_person'], 'creatures': len(report['creatures'])})
        left += [{'agent': code, 'class': row['class'], 'reason': row['reason'] + (f" ({row['particle'].rsplit('/', 1)[-1]})" if row.get('particle') else '')} for row in report['left_out']]
    files = [{'path': path.relative_to(pack).as_posix(), 'bytes': path.stat().st_size, 'sha256': path.stem if len(path.stem) == 64 else sha256(path)} for path in sorted(pack.rglob('*')) if path.is_file()]
    write_json(pack / 'effects-manifest.json', {'schema': SCHEMA, 'kit': KIT, **({} if asked is None else {'asked': sorted(asked)}), 'game_version': version, 'replay_builds': [version], 'made': [row['code'] for row in rows], 'agents': rows, 'ability_supplements': [{'agent': row['code'], 'file': f"{row['code']}/{SUPPLEMENT}", 'sha256': sha256(pack / row['code'] / SUPPLEMENT)} for row in rows if (pack / row['code'] / SUPPLEMENT).is_file()], 'left_out': [{**row, 'part': f"{row['agent']} {row['class'] or ''}".strip()} for row in left], 'files': files,
               'scope': 'Ability classes and effect containers of the default agents: particle systems, material parameters, pictures, meshes, ability animations and held models in first and third person, creatures; flashes, hits and wall impacts of the default guns and the effects of the spike and the orbs, with the ultimate orbs themselves. No skins, sounds or recorded data. Script choices (which variant plays when) are not in these files.'})
    log(json.dumps({'agents': len([code for code in done if code != COMMON]), 'left_out': len(left), 'bytes': sum(row['total_bytes'] for row in rows)}))


def effect_export():
    """The exporter an environment names, or the one of the map tools this script was packed with (scripts/vfxkit beside tools/)."""
    packed = HERE.parent.parent / 'tools' / 'EffectAssetExport' / 'EffectAssetExport.exe'
    return packed if not os.environ.get('MVM_EFFECT_EXPORT') and packed.is_file() else tool('MVM_EFFECT_EXPORT')


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--out', required=True); parser.add_argument('--pack', required=True); parser.add_argument('--build-scan', required=True); parser.add_argument('--agents'); parser.add_argument('--wanted')
    args = parser.parse_args(argv)
    if args.agents and not re.fullmatch(r'[A-Za-z0-9_, ]{1,1000}', args.agents): raise SystemExit('--agents takes agent folder names with commas between them.')
    if args.agents and args.wanted: raise SystemExit('Name the agents with --agents or with --wanted, not both.')
    asked = read_wanted(args.wanted) if args.wanted else None
    try: prepare(Run(args.out), long_path(args.pack), game_version(args.build_scan), tool('MVM_ANIMATION_EXPORT'), effect_export(), args.agents, asked)
    except Stopped as stop: print(stop, file=sys.stderr, flush=True); return 75
    except (ValueError, OSError) as error: raise SystemExit(plain_path(error))
    return 0


if __name__ == '__main__': sys.exit(main())
