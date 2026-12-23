"""Animation kit: builds the shared third-person clip library (locomotion, deaths, weapon holds) from your own installation.

  animkit.py listing-job <new-file>                 write the job that lists the two folders the library draws from
                                                    (characters and equipment)
  animkit.py jobs <listing.json> <new-file>         choose the export job's packages from a finished listing
  animkit.py run --out <new-dir>                    listing -> job -> guarded offline export -> build_clip_library.py
                                                    -> <new-dir>/library/clips-library.{bin,json}

Packages are chosen by folder, never by a hand-kept list: the shared character animations, the shared deaths, each agent's own
ability deaths, and each default weapon's third-person folder. The export itself drops whatever is not an animation on the shared skeleton, so the choice follows
the installed build.

`run` reads these environment variables, as the other kits do: MVM_PAKS (the installed game's Paks folder), MVM_USMAP (mappings
for that exact build), MVM_BUNDLE (the native reader dependency folder). Optional: MVM_ANIMATION_EXPORT (built
AnimationAssetExport.exe, default: this kit's build output), MVM_RUN_LOCKED (the guard script, default: ../mapkit/run-locked.ps1).

It does not launch the game, use the network or write inside the installation. The game must be closed. The library is
game-derived data for local use only."""
import argparse, json, os, re, subprocess, sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
CONTENT = 'ShooterGame/Content/'
SKELETON = CONTENT + 'Characters/_Core/3P/Models/Core_Skeleton.uasset'
LISTING_PREFIXES = [CONTENT + 'Characters/', CONTENT + 'Equippables/']
RULES = [  # (pattern on the path below ShooterGame/Content/, tag; \1 is the weapon's or agent's folder name)
    (re.compile(r'Characters/_Core/3P/Anims/.+\Z'), 'core'),
    (re.compile(r'Characters/_Core/Death/3P/.+\Z'), 'death'),
    (re.compile(r'Characters/([A-Za-z0-9]+)/S0/.+/3P/Anims/[^/]*Death[^/]*\Z'), 'agent-death:\\1'),  # an agent's own ability deaths
    (re.compile(r'Equippables/(Melee)/S0/3P/.+\Z'), 'weapon:\\1'),
    (re.compile(r'Equippables/Guns/[^/]+/([^/]+)/S0/3P/.+\Z'), 'weapon:\\1'),
    (re.compile(r'Equippables/(Bomb)/S0/3P/Anims/TP_[^/]+\Z'), 'weapon:\\1'),  # how a body carries, plants and defuses the spike
    (re.compile(r'Equippables/(Totems)/[^/]+/3P/Anims/TP_[^/]+\Z'), 'weapon:\\1'),  # and what it holds in empty hands
]
LIMIT = 5000


def listing_job(): return {'schema': 'animation-listing-job/1', 'prefixes': LISTING_PREFIXES}


def export_job(paths):
    """The export job for a listing's package paths. Raises ValueError when the listing cannot carry a library."""
    by_lower = {}
    for path in paths:
        if isinstance(path, str) and path.startswith(CONTENT) and path.lower().endswith('.uasset'): by_lower.setdefault(path.lower(), path)
    if SKELETON.lower() not in by_lower: raise ValueError('The listing does not hold the shared skeleton; list ' + LISTING_PREFIXES[0] + ' first.')
    items = []
    for path in sorted(by_lower.values()):
        below = path[len(CONTENT):]
        for pattern, tag in RULES:
            match = pattern.match(below)
            if match: items.append({'path': path, 'tag': match.expand(tag)}); break
    if not items: raise ValueError('The listing holds none of the animation folders.')
    if len(items) > LIMIT: raise ValueError(f'{len(items)} packages matched; the export takes at most {LIMIT}.')
    return {'schema': 'animation-export-job/1', 'skeleton': by_lower[SKELETON.lower()], 'items': items}


def write_new(path, document):
    path = Path(path).resolve()
    if path.exists(): raise FileExistsError(f'{path} already exists; choose a new file')
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(document, indent=1) + '\n', encoding='utf-8')
    return path


def game_running():
    rows = subprocess.run(['tasklist', '/FO', 'CSV', '/NH'], capture_output=True, text=True).stdout.upper()
    return '"VALORANT.EXE"' in rows or '"VALORANT-WIN64-SHIPPING.EXE"' in rows


def guarded(exe, arguments, guard, records):
    """One export under the guard script (machine-wide mutex, memory and time budgets). Returns the process exit code."""
    quote = lambda value: "'" + str(value).replace("'", "''") + "'"
    command = "$ErrorActionPreference='Stop'; & " + quote(guard) + ' -Exe ' + quote(exe) + ' -Arguments @(' + ','.join(quote(a) for a in arguments) + '); exit $LASTEXITCODE'
    environment = dict(os.environ, MVM_TASK5=str(records))
    return subprocess.run(['powershell', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-Command', command], env=environment).returncode


def run(out):
    need = {name: os.environ.get(name) for name in ('MVM_PAKS', 'MVM_USMAP', 'MVM_BUNDLE')}
    missing = [name for name, value in need.items() if not value or not Path(value).exists()]
    if missing: raise SystemExit('Set these to existing paths: ' + ', '.join(missing))
    exe = Path(os.environ.get('MVM_ANIMATION_EXPORT') or HERE / 'AnimationAssetExport' / 'bin' / 'Release' / 'net10.0' / 'AnimationAssetExport.exe')
    guard = Path(os.environ.get('MVM_RUN_LOCKED') or HERE.parent / 'mapkit' / 'run-locked.ps1')
    for label, path in (('AnimationAssetExport.exe (build it with AnimationAssetExport/build.ps1)', exe), ('run-locked.ps1', guard)):
        if not path.is_file(): raise SystemExit(f'Missing {label}: {path}')
    if game_running(): raise SystemExit('VALORANT is running. Close the game first; nothing was read.')
    out = Path(out).resolve()
    if out.exists(): raise FileExistsError(f'{out} already exists; choose a new folder')
    out.mkdir(parents=True)

    def step(name, job):
        status = guarded(exe, [need['MVM_BUNDLE'], need['MVM_PAKS'], need['MVM_USMAP'], job, out / name, out], guard, out)
        if status != 0 or not (out / name / 'export-results.json').is_file():
            raise SystemExit(f'The {name} step did not finish (exit {status}). Its folder and run records are kept in {out}.')
    step('listing', write_new(out / 'listing.job.json', listing_job()))
    paths = json.loads((out / 'listing' / 'listing.json').read_text(encoding='utf-8-sig'))['Paths']
    step('export', write_new(out / 'export.job.json', export_job(paths)))
    build = subprocess.run([sys.executable, '-B', str(HERE / 'build_clip_library.py'), str(out / 'export'), str(out / 'library')])
    if build.returncode != 0: raise SystemExit(f'The library did not pass its checks; the export is kept in {out}.')
    print(json.dumps({'library': str(out / 'library'), 'validation': str(out / 'library' / 'clips-validation.json')}))


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest='command', required=True)
    commands.add_parser('listing-job').add_argument('file')
    jobs = commands.add_parser('jobs'); jobs.add_argument('listing'); jobs.add_argument('file')
    commands.add_parser('run').add_argument('--out', required=True)
    args = parser.parse_args(argv)
    try:
        if args.command == 'listing-job': print(write_new(args.file, listing_job()))
        elif args.command == 'jobs':
            job = export_job(json.loads(Path(args.listing).read_text(encoding='utf-8-sig'))['Paths'])
            print(json.dumps({'file': str(write_new(args.file, job)), 'items': len(job['items'])}))
        else: run(args.out)
    except (ValueError, FileExistsError) as error:
        raise SystemExit(str(error))


if __name__ == '__main__':
    main()
