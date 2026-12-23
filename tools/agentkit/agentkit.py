"""Agent kit: builds one agent pack (default third-person body and first-person arms) from your own installation.

  agentkit.py jobs <Code> <new-dir> [--sibling-skeleton]     write the two explicit export jobs
  agentkit.py run  <Code> --out <new-dir> [--sibling-skeleton]
        jobs -> two guarded offline exports -> stage_agent.py -> <new-dir>/pack/agents-manifest.json

<Code> is the agent's native folder name under ShooterGame/Content/Characters (for example Wraith, Phoenix, Killjoy).
`run` reads these environment variables, as the map kit does: MVM_PAKS (the installed game's Paks folder), MVM_USMAP (mappings for
that exact build), MVM_BUNDLE (the native reader dependency folder). Optional: MVM_CHARACTER_EXPORT (built CharacterAssetExport.exe,
default: this kit's build output), MVM_RUN_LOCKED (the guard script, default: ../mapkit/run-locked.ps1).

It does not launch the game, use the network or write inside the installation. The game must be closed. Packs are game-derived data
for local use only. This does not make animation clips, weapons, abilities or audio: the pack holds the two meshes, their skeletons
and source base-colour textures."""
import argparse, json, os, re, subprocess, sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
CODE = re.compile(r'\A[A-Za-z0-9]{1,32}\Z')


def mesh_names(code, paths):
    """The default body and arms of an agent in a listing of the game's packages: {'3P': name, '1P': name}, or None. Some agents were
    remodelled and carry a mark in the name (TP_Hunter_New_S0_Skelmesh1); such a mesh is taken when it is the only one."""
    names = {}
    for view, prefix in (('3P', 'TP'), ('1P', 'FP')):
        folder = f'ShooterGame/Content/Characters/{code}/S0/{view}/Models/'
        held = {path[len(folder):-len('.uasset')] for path in paths if path.startswith(folder) and path.endswith('.uasset')}
        plain = f'{prefix}_{code}_S0_Skelmesh'
        others = [name for name in held if re.fullmatch(rf'{prefix}_{code}(_New)?_S0_Skelmesh\d?', name)]
        if plain not in held and len(others) != 1: return None
        names[view] = plain if plain in held else others[0]
    return names


def job_documents(code, sibling_skeleton=False, meshes=None):
    """The two explicit jobs for an agent's default meshes. Paths follow the game's own layout, or the names mesh_names found."""
    if not CODE.match(code): raise ValueError('The agent code must be 1 to 32 letters or digits.')
    def mesh(view, prefix):
        item = {'path': f'ShooterGame/Content/Characters/{code}/S0/{view}/Models/{(meshes or {}).get(view) or f"{prefix}_{code}_S0_Skelmesh"}.uasset', 'kind': 'export'}
        if sibling_skeleton: item['use_sibling_skeleton'] = True
        return item
    body = {'schema': 'agent-asset-export-job/1', 'name': f'{code} S0 third-person mesh and display metadata',
            'items': [mesh('3P', 'TP'), {'path': f'ShooterGame/Content/Characters/{code}/{code}_UIData.uasset', 'kind': 'metadata'}]}
    arms = {'schema': 'agent-asset-export-job/1', 'name': f'{code} S0 first-person mesh', 'items': [mesh('1P', 'FP')]}
    return {'body.job.json': body, 'arms.job.json': arms}


def write_jobs(code, directory, sibling_skeleton=False):
    directory = Path(directory).resolve()
    if directory.exists(): raise FileExistsError(f'{directory} already exists; choose a new folder')
    documents = job_documents(code, sibling_skeleton)
    directory.mkdir(parents=True)
    for name, document in documents.items():
        (directory / name).write_text(json.dumps(document, indent=2) + '\n', encoding='utf-8')
    return directory


def game_running():
    rows = subprocess.run(['tasklist', '/FO', 'CSV', '/NH'], capture_output=True, text=True).stdout.upper()
    return '"VALORANT.EXE"' in rows or '"VALORANT-WIN64-SHIPPING.EXE"' in rows


def guarded(exe, arguments, guard, records):
    """One export under the guard script (machine-wide mutex, memory and time budgets). Returns the process exit code."""
    quote = lambda value: "'" + str(value).replace("'", "''") + "'"
    command = "$ErrorActionPreference='Stop'; & " + quote(guard) + ' -Exe ' + quote(exe) + ' -Arguments @(' + ','.join(quote(a) for a in arguments) + '); exit $LASTEXITCODE'
    environment = dict(os.environ, MVM_TASK5=str(records))
    return subprocess.run(['powershell', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-Command', command], env=environment).returncode


def run(code, out, sibling_skeleton=False):
    need = {name: os.environ.get(name) for name in ('MVM_PAKS', 'MVM_USMAP', 'MVM_BUNDLE')}
    missing = [name for name, value in need.items() if not value or not Path(value).exists()]
    if missing: raise SystemExit('Set these to existing paths: ' + ', '.join(missing))
    exe = Path(os.environ.get('MVM_CHARACTER_EXPORT') or HERE / 'CharacterAssetExport' / 'bin' / 'Release' / 'net10.0' / 'CharacterAssetExport.exe')
    guard = Path(os.environ.get('MVM_RUN_LOCKED') or HERE.parent / 'mapkit' / 'run-locked.ps1')
    for label, path in (('CharacterAssetExport.exe (build it with CharacterAssetExport/build.ps1)', exe), ('run-locked.ps1', guard)):
        if not path.is_file(): raise SystemExit(f'Missing {label}: {path}')
    if game_running(): raise SystemExit('VALORANT is running. Close the game first; nothing was read.')
    out = write_jobs(code, out, sibling_skeleton)
    for view in ('body', 'arms'):
        export = out / f'export-{view}'
        status = guarded(exe, [need['MVM_BUNDLE'], need['MVM_PAKS'], need['MVM_USMAP'], out / f'{view}.job.json', export, out], guard, out)
        if status != 0 or not (export / 'export-results.json').is_file():
            raise SystemExit(f'The {view} export did not finish (exit {status}). Its folder and run records are kept in {out}.')
    stage = subprocess.run([sys.executable, '-B', str(HERE / 'stage_agent.py'), code, str(out / 'export-body'), str(out / 'export-arms'), str(out / 'pack')])
    if stage.returncode != 0: raise SystemExit(f'Staging failed; the exports are kept in {out}.')
    print(json.dumps({'code': code, 'pack': str(out / 'pack'), 'manifest': str(out / 'pack' / 'agents-manifest.json')}))


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest='command', required=True)
    jobs = commands.add_parser('jobs'); jobs.add_argument('code'); jobs.add_argument('directory')
    whole = commands.add_parser('run'); whole.add_argument('code'); whole.add_argument('--out', required=True)
    for sub in (jobs, whole): sub.add_argument('--sibling-skeleton', action='store_true', help="read each mesh's skeleton from its sibling _Skeleton package (for meshes that do not reference one)")
    args = parser.parse_args(argv)
    try:
        if args.command == 'jobs': print(write_jobs(args.code, args.directory, args.sibling_skeleton))
        else: run(args.code, args.out, args.sibling_skeleton)
    except (ValueError, FileExistsError) as error:
        raise SystemExit(str(error))


if __name__ == '__main__':
    main()
