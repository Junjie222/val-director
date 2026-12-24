"""First-person kit: builds the shared first-person weapon library (default weapon rigs, their attachments, the arm and weapon
clips, and which clip each weapon plays in each state) from your own installation.

  povkit.py listing-job <new-file>                  write the job that lists the equipment folder
  povkit.py jobs <listing.json> <new-dir>           choose the export jobs' packages from a finished listing
  povkit.py run --out <new-dir>                     listing -> jobs -> guarded offline exports -> stage_pov.py
                                                    -> <new-dir>/library/pov-manifest.json

Weapons are found by folder, never by a hand-kept list: every folder under Equippables/Guns that holds a default first-person
mesh named after it, and the default melee. For each one the jobs take the packages beside its class (read as metadata, for the
clip each state plays), its first-person meshes (the weapon, its magazines and scope), and every package in its first-person
animation folder (exported once on the arms' skeleton and once on the weapons' skeleton; each export drops what is not an
animation on its skeleton). The choice therefore follows the installed build.

The zoom sight the game shows while aiming is one shared attachment with its own two jobs. A build that lacks any of its packages
gets no sight; the weapons are made all the same.

`run` reads these environment variables, as the other kits do: MVM_PAKS (the installed game's Paks folder), MVM_USMAP (mappings
for that exact build), MVM_BUNDLE (the native reader dependency folder). Optional: MVM_CHARACTER_EXPORT and MVM_ANIMATION_EXPORT
(the built exporters, default: the agent and animation kits' build outputs), MVM_RUN_LOCKED (the guard script, default:
../mapkit/run-locked.ps1).

It does not launch the game, use the network or write inside the installation. The game must be closed. The library is
game-derived data for local use only. Agents' arms are not part of it: the agent kit makes those."""
import argparse, json, os, re, subprocess, sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
CONTENT = 'ShooterGame/Content/'
LISTING_PREFIXES = [CONTENT + 'Equippables/']
ARMS_SKELETON = CONTENT + 'Characters/_Core/1P/Models/FP_Core_Skeleton.uasset'
GUN_SKELETON = CONTENT + 'Equippables/Guns/_Core/Models/GN_Core_Skeleton.uasset'
GUN_MESH = re.compile(r'(Equippables/Guns/(?!Attachments/|_)[^/]+/([^/]+))/S0/1P/Models/GN_([^/]+)_S0_Skelmesh\.uasset\Z')
MELEE = 'Equippables/Melee'
MELEE_MESH = MELEE + '/S0/1P/Models/EQ_Melee_S0_Skelmesh.uasset'
SHARED_CLASSES = ['Equippables/Guns/_Core/Gun.uasset', 'Equippables/Guns/_Core/Gun_Zoomable.uasset', 'Equippables/Guns/_Core/Gun_Sniper.uasset',
                  'Equippables/Melee/Ability_Melee_Base.uasset']
PART = re.compile(r'_(?:Magazine_S0_(?:Staticmesh|Skelmesh)|SniperScope_S0_Skelmesh)\.uasset\Z', re.I)
CARD = re.compile(r'_Scope_Overlay_Mesh\.uasset\Z', re.I)  # the flat picture of the scope a player looks through; the weapon itself is not drawn then
CARD_MATERIAL = re.compile(r'_S0_Scope_Overlay_MI?\.uasset\Z', re.I)  # its material: a card whose own mesh names none gets it from the scope's class
CLASS_CHUNK = 256  # the metadata exporter takes at most this many packages per job
# The default zoom sight, below Content/: its class, the class that one derives from, its lens effect and that effect's particles (read as
# metadata), then its mesh and the lens frame's mesh and material (exported), and its opening clips on its own skeleton.
SIGHT = 'Equippables/Guns/Attachments/RedDot/Attachment_Base_Reflex_RedDot.uasset'
SIGHT_CLASSES = [SIGHT, 'Equippables/Guns/Attachments/_Core/Reflex/Attachment_Base_Reflex.uasset', 'Equippables/Guns/Attachments/RedDot/FXC_RedDot_VFX.uasset',
                 'Equippables/Guns/Attachments/RedDot/S0/VFX/ADS_Base_ProjectionPannel_VFX.uasset']
SIGHT_MESHES = ['Equippables/Guns/Attachments/RedDot/S0/Rigs/Export/GN_RedDot_S0_Skelmesh.uasset', 'Equippables/Guns/Attachments/RedDot/S0/VFX/ADS_Base_Lines_SM.uasset',
                'Equippables/Guns/Attachments/RedDot/S0/VFX/ADS_Base_Lines_MI.uasset']
SIGHT_CLIPS = ['Equippables/Guns/Attachments/RedDot/S0/Anims/Export/GN_RedDot_S0_Open.uasset', 'Equippables/Guns/Attachments/RedDot/S0/Anims/Export/GN_RedDot_S0_Open_Idle.uasset']
SIGHT_SKELETON = 'Equippables/Guns/Attachments/RedDot/GN_Core_RedDot_Skeleton.uasset'
SIGHT_RECORD = re.compile(r'(?:Primary|Data)Asset\.uasset\Z')  # a weapon's own record of an attachment, in its Attachments folder
SIGHT_JOBS = ('sight.job.json', 'sight-clips.job.json')
SIGHT_WEAPONS = ('AK', 'Burst', 'Carbine', 'DMR', 'HMG', 'LMG', 'MP5', 'Vector')  # only used when no weapon's record names the sight


def listing_job(): return {'schema': 'animation-listing-job/1', 'prefixes': LISTING_PREFIXES}


def weapons(paths):
    """{folder name: {'folder', 'mesh', 'parts', 'scope_pictures', 'scope_materials', 'classes', 'clips', 'gun_clips_3p'}} for every default weapon the listing holds
    (paths below Content/). gun_clips_3p are the weapon's own third-person clips: the packages named GN... in its 3P folder."""
    below = sorted({path[len(CONTENT):] for path in paths if isinstance(path, str) and path.startswith(CONTENT) and path.lower().endswith('.uasset')})
    found = {}
    for path in below:
        match = GUN_MESH.match(path)
        if match and match.group(2).lower() == match.group(3).lower():
            found[match.group(2)] = {'folder': match.group(1), 'mesh': path}
        elif path == MELEE_MESH: found['Melee'] = {'folder': MELEE, 'mesh': path}
    for row in found.values():
        folder = row['folder'] + '/'
        inside = [path for path in below if path.startswith(folder)]
        row['classes'] = [path for path in inside if '/' not in path[len(folder):]]
        row['parts'] = [path for path in inside if path.startswith(folder + 'S0/1P/Models/') and PART.search(path)]
        row['scope_pictures'] = [path for path in inside if path.startswith(folder + 'S0/1P/Models/') and CARD.search(path)][:1]
        row['scope_materials'] = [path for path in inside if path.startswith(folder + 'S0/1P/Materials/') and CARD_MATERIAL.search(path)][:1] if row['scope_pictures'] else []
        row['clips'] = [path for path in inside if path.startswith(folder + 'S0/1P/Anims/')]
        row['gun_clips_3p'] = [path for path in inside if path.startswith(folder + 'S0/3P/Anims/GN')]
    return found


def sight_documents(paths, found):
    """sight.json (what the stager needs to know, and which packages this build lacks) and, when it lacks none, the sight's two jobs."""
    held = {path.lower(): path for path in paths if isinstance(path, str)}
    listed = lambda names: [held[(CONTENT + name).lower()] for name in names if (CONTENT + name).lower() in held]
    missing = [CONTENT + name for name in [*SIGHT_CLASSES, *SIGHT_MESHES, *SIGHT_CLIPS, SIGHT_SKELETON] if (CONTENT + name).lower() not in held]
    folders = tuple((CONTENT + row['folder'] + '/Attachments/').lower() for row in found.values())
    records = sorted(path for lower, path in held.items() if lower.startswith(folders) and SIGHT_RECORD.search(path))[:CLASS_CHUNK - len(SIGHT_CLASSES) - len(SIGHT_MESHES)]
    documents = {'sight.json': {'schema': 'mvm-pov-sight-1', 'attachment': CONTENT + SIGHT, 'clips': listed(SIGHT_CLIPS), 'records': records, 'missing': missing}}
    if not missing:
        documents['sight.job.json'] = {'schema': 'agent-asset-export-job/1', 'name': 'Default zoom sight and which weapons have it',
                                       'items': [{'path': path, 'kind': 'metadata'} for path in listed(SIGHT_CLASSES) + records] + [{'path': path, 'kind': 'export'} for path in listed(SIGHT_MESHES)]}
        documents['sight-clips.job.json'] = {'schema': 'animation-export-job/1', 'skeleton': listed([SIGHT_SKELETON])[0], 'items': [{'path': path, 'tag': 'sight'} for path in listed(SIGHT_CLIPS)]}
    return documents


def job_documents(paths):
    """The export jobs for a listing's package paths, by file name. Raises ValueError when the listing cannot carry a library."""
    held = {path.lower() for path in paths if isinstance(path, str)}
    found = weapons(paths)
    if not found: raise ValueError('The listing holds no default first-person weapon; list ' + LISTING_PREFIXES[0] + ' first.')
    if GUN_SKELETON.lower() not in held: raise ValueError('The listing does not hold the weapons\' shared skeleton.')
    full = lambda path: CONTENT + path
    classes = [full(path) for path in SHARED_CLASSES if full(path).lower() in held]
    classes += [full(path) for name in sorted(found) for path in found[name]['classes'] if full(path) not in classes]
    clips = [{'path': full(path), 'tag': 'weapon:' + name} for name in sorted(found) for path in found[name]['clips']]
    if not clips: raise ValueError('The listing holds no first-person weapon animation folder.')
    if len(clips) > 5000: raise ValueError(f'{len(clips)} animation packages matched; the export takes at most 5000.')
    documents = {'weapons.json': {'schema': 'mvm-pov-weapons-1', 'weapons': {name: found[name] for name in sorted(found)}}}
    for index in range(0, len(classes), CLASS_CHUNK):
        documents[f'classes-{index // CLASS_CHUNK + 1}.job.json'] = {'schema': 'agent-asset-export-job/1', 'name': 'Weapon classes and effect components (metadata)',
                                                                      'items': [{'path': path, 'kind': 'metadata'} for path in classes[index:index + CLASS_CHUNK]]}
    for name in sorted(found):  # one short export per weapon: mesh and texture conversion is the step that needs the most memory
        documents[f'meshes-{name}.job.json'] = {'schema': 'agent-asset-export-job/1', 'name': f'{name}: default first-person mesh, magazines and scope',
                                                 'items': [{'path': full(path), 'kind': 'export'} for path in [found[name]['mesh'], *found[name]['parts'], *found[name]['scope_pictures'], *found[name]['scope_materials']]]}
    # The arms' skeleton lives outside the listed folder; its path is fixed by the game's layout.
    documents['arms-clips.job.json'] = {'schema': 'animation-export-job/1', 'skeleton': ARMS_SKELETON, 'items': clips}
    third = [{'path': full(path), 'tag': 'weapon:' + name} for name in sorted(found) for path in found[name]['gun_clips_3p']]
    documents['gun-clips.job.json'] = {'schema': 'animation-export-job/1', 'skeleton': GUN_SKELETON, 'items': clips + third}
    documents.update(sight_documents(paths, found))
    return documents


def write_jobs(paths, directory):
    directory = Path(directory).resolve()
    if directory.exists(): raise FileExistsError(f'{directory} already exists; choose a new folder')
    documents = job_documents(paths)
    directory.mkdir(parents=True)
    for name, document in documents.items(): (directory / name).write_text(json.dumps(document, indent=1) + '\n', encoding='utf-8')
    return directory, documents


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
    kits = HERE.parent
    character = Path(os.environ.get('MVM_CHARACTER_EXPORT') or kits / 'agentkit' / 'CharacterAssetExport' / 'bin' / 'Release' / 'net10.0' / 'CharacterAssetExport.exe')
    animation = Path(os.environ.get('MVM_ANIMATION_EXPORT') or kits / 'animkit' / 'AnimationAssetExport' / 'bin' / 'Release' / 'net10.0' / 'AnimationAssetExport.exe')
    guard = Path(os.environ.get('MVM_RUN_LOCKED') or kits / 'mapkit' / 'run-locked.ps1')
    for label, path in (('CharacterAssetExport.exe (build it with agentkit/CharacterAssetExport/build.ps1)', character),
                        ('AnimationAssetExport.exe (build it with animkit/AnimationAssetExport/build.ps1)', animation), ('run-locked.ps1', guard)):
        if not path.is_file(): raise SystemExit(f'Missing {label}: {path}')
    if game_running(): raise SystemExit('VALORANT is running. Close the game first; nothing was read.')
    out = Path(out).resolve()
    if out.exists(): raise FileExistsError(f'{out} already exists; choose a new folder')
    out.mkdir(parents=True)

    def step(exe, name, job, optional=False):
        status = guarded(exe, [need['MVM_BUNDLE'], need['MVM_PAKS'], need['MVM_USMAP'], job, out / name, out], guard, out)
        if optional and status == 1: return  # the exporter itself refused a package; the stager says what is left out
        if status != 0 or not (out / name / 'export-results.json').is_file():
            raise SystemExit(f'The {name} step did not finish (exit {status}). Its folder and run records are kept in {out}.')
    listing = out / 'listing.job.json'
    listing.write_text(json.dumps(listing_job(), indent=1) + '\n', encoding='utf-8')
    step(animation, 'listing', listing)
    paths = json.loads((out / 'listing' / 'listing.json').read_text(encoding='utf-8-sig'))['Paths']
    jobs, documents = write_jobs(paths, out / 'jobs')
    for name in documents:
        if name.endswith('.job.json'): step(animation if name.endswith('-clips.job.json') else character, name[:-len('.job.json')], jobs / name, name in SIGHT_JOBS)
    stage = subprocess.run([sys.executable, '-B', str(HERE / 'stage_pov.py'), str(out), str(out / 'library')])
    if stage.returncode != 0: raise SystemExit(f'The library did not pass its checks; the exports are kept in {out}.')
    left_out = json.loads((out / 'library' / 'pov-validation.json').read_text(encoding='utf-8'))['sight']['left_out']
    if left_out: print('The weapon sight was left out: ' + left_out)
    print(json.dumps({'library': str(out / 'library'), 'manifest': str(out / 'library' / 'pov-manifest.json')}))


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest='command', required=True)
    commands.add_parser('listing-job').add_argument('file')
    jobs = commands.add_parser('jobs'); jobs.add_argument('listing'); jobs.add_argument('directory')
    commands.add_parser('run').add_argument('--out', required=True)
    args = parser.parse_args(argv)
    try:
        if args.command == 'listing-job':
            path = Path(args.file).resolve()
            if path.exists(): raise FileExistsError(f'{path} already exists; choose a new file')
            path.parent.mkdir(parents=True, exist_ok=True); path.write_text(json.dumps(listing_job(), indent=1) + '\n', encoding='utf-8'); print(path)
        elif args.command == 'jobs':
            directory, documents = write_jobs(json.loads(Path(args.listing).read_text(encoding='utf-8-sig'))['Paths'], args.directory)
            print(json.dumps({'directory': str(directory), 'weapons': sorted(documents['weapons.json']['weapons']),
                              'items': {name: len(document['items']) for name, document in documents.items() if 'items' in document}}))
        else: run(args.out)
    except (ValueError, FileExistsError) as error:
        raise SystemExit(str(error))


if __name__ == '__main__':
    main()
