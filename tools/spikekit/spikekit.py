"""Spike kit: the spike, the defuser, the totems and what empty hands do, for the agents-and-guns set. Standard library only.

  spikekit.py run --listing <listing.json> --body <body library> --out <new-dir>     -> <new-dir>/library/spike-manifest.json

The export jobs are chosen in three steps, each from what the step before it found, so that the choice follows the installed build:
  classes   the equipment classes and the effects around them, read as metadata
  models    the meshes those classes name, with their materials
  clips     per skeleton, the poses and montages those classes and effects name

The totems and the creature that carries the spike (Gekko's Wingman) have jobs of their own: when one of those fails, the spike is made
without them. agentkit/prepare_characters.py runs the steps for the app; stage_spike.py makes the library. `run` reads the other kits' environment variables (MVM_PAKS, MVM_USMAP, MVM_BUNDLE,
MVM_RUN_LOCKED, MVM_CHARACTER_EXPORT, MVM_ANIMATION_EXPORT). It does not launch the game, use the network or write inside the installation.
The library is game-derived data for local use only."""
import argparse, json, os, re, subprocess, sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
for sibling in ('povkit', 'spikekit'):
    if str(HERE.parent / sibling) not in sys.path: sys.path.insert(0, str(HERE.parent / sibling))
import povkit
import stage_pov as kit

CONTENT = kit.CONTENT
LISTING_PREFIXES = [CONTENT + 'GameModes/Bomb/', CONTENT + 'GameObjects/CollectibleOrbs/']  # beside the folders the animation kit lists
CARRIED, DEFUSER, UNARMED = 'Equippables/Bomb/BombEquippable', 'Equippables/Bomb/Bomb_Defuser', 'Characters/_Core/Equippable_Unarmed'
TOTEM_BASE = 'Equippables/Totems/Equippable_Totem_base'
PLANTED = 'GameModes/Bomb/TimedBomb'
WINGMAN = 'Characters/AggroBot/S0/Ability_Q/'
CREATURE, CREATURE_RUN = WINGMAN + '1P/Models/AB_AggroBot_S0_Q_Spikebot_Skelmesh', WINGMAN + '3P/Anims/ABTP_AggroBot_S0_Q_Spikebot_Run_Bomb'  # its run while it holds the spike up
RESTING = 'Characters/_Core/1P/Anims/FP_Core_NullBase'  # the arms' own rest pose; empty hands name no pose of their own
CLASSES = re.compile('|'.join((
    r'Equippables/Bomb/[^/]+', r'Characters/_Core/Equippable_Unarmed', r'Equippables/Totems/(?:.*/)?(?:Equippable|FXC)_[^/]+',
    r'GameModes/Bomb/(?:FXC_[^/]+|TimedBomb|PlantedBomb)',
    r'GameObjects/CollectibleOrbs/FXC_[^/]+',
    # what a player does with empty hands: takes an orb or a creature, pulls out a trap or a dart. Each effect names its own clips.
    r'Characters/[^/]+/S0/.*/FXC_[^/]*(?:Reclaim_Use|CancelUse|ReclaimComplete|PullOut|DartRemove)[^/]*')) + r'\Z')
SHOWROOM = re.compile(r'_(?:Model?Viewer\d*|AtLocation)\Z', re.I)  # effects of the collection screen and of places, not of a player
EQUIP, PLANT, DEFUSE = 'Equippables/Bomb/FXC_Bomb_Equip', 'GameModes/Bomb/FXC_Bomb_Plant', 'Equippables/Bomb/FXC_DefuseBomb_Defuser'
OWN = {EQUIP: (CARRIED, 'equip'), PLANT: (CARRIED, 'plant'), DEFUSE: (DEFUSER, 'defuse')}  # what the match record itself times
MOVES = ('IdleBaseAnimSlot1P', 'IdleAdditiveAnimSlot1P', 'RunAnimSlot1P', 'WalkAnimSlot1P', 'CrouchWalkAnimSlot1P')
CHUNK = 256  # the metadata exporter takes at most this many packages per job


def listing_job(prefixes): return {'schema': 'animation-listing-job/1', 'prefixes': [*prefixes, *LISTING_PREFIXES]}
def below(paths): return sorted({path[len(CONTENT):-len('.uasset')] for path in paths if isinstance(path, str) and path.startswith(CONTENT) and path.endswith('.uasset')})
def leaf(package): return package.rsplit('/', 1)[-1]


def class_jobs(paths):
    """The metadata jobs, by file name. Raises ValueError when the listing holds no spike."""
    chosen = [path for path in below(paths) if CLASSES.match(path)]
    if CARRIED not in chosen: raise ValueError('this game version has no ' + leaf(CARRIED))
    return {f'classes-{n // CHUNK + 1}.job.json': {'schema': 'agent-asset-export-job/1', 'name': 'Spike, totems and empty hands: classes and effects (metadata)',
                                                   'items': [{'path': f'{CONTENT}{path}.uasset', 'kind': 'metadata'} for path in chosen[n:n + CHUNK]]} for n in range(0, len(chosen), CHUNK)}


class Equipment:
    """What one equipment class says: its poses, its mesh in each view, where it is held and the effects that move hands, body and object."""
    def __init__(self, classes, package):
        self.package, self.code = package, leaf(package); chain = classes.chain(package); self.classes = classes
        self.slots = classes.slots(package, 'CharacterAnims1P'); self.body_slots = classes.slots(package, 'CharacterAnimsUpperBody3P')
        self.properties = {}
        for owner in reversed(chain): self.properties.update(classes.default_object(owner).get('Properties') or {})
        self.meshes = {view: self.mesh(f'WeaponMesh{view}') for view in ('1P', '3P')}
        named, folder = [], package.rsplit('/', 1)[0] + '/'
        for owner in chain:
            for row in classes.objects(owner):
                if row.get('Type') in ('Function', 'SCS_Node'): continue
                for found in re.findall(r'"/Game/([^".]+/FXC_[^".]+)\.\d+"', json.dumps(row.get('Properties') or {})):
                    if found not in named: named.append(found)
        self.effects = named

    def mesh(self, component, package=None):
        """{'mesh', 'materials', 'offset', 'pose'} of the nearest class that gives this component a mesh, or None."""
        layers = self.classes.named(package or self.package, component); value = lambda key: next((layer[key] for layer in layers if layer.get(key)), None)
        mesh = kit.package(value('SkeletalMesh') or value('SkinnedAsset'))
        if not mesh: return None
        return {'mesh': mesh, 'materials': [kit.package(material) for material in value('OverrideMaterials') or []], 'offset': (value('RelativeRotation') or {}, value('RelativeLocation') or {}, value('RelativeScale3D') or {}),
                'pose': kit.package((value('AnimationData') or {}).get('AnimToPlay'))}


def effect_montages(classes, effect):
    """{'character': {'1P', '3P'}, 'object': {'1P', '3P'}} -> montage package, from the effect's own components or those of the classes it derives from."""
    found = {'character': {}, 'object': {}}
    for owner in classes.chain(effect) or [effect]:
        for row in classes.objects(owner):
            target = {'Comp_FXC_PlayAnimation_ShooterCharacter_C': 'character', 'Comp_FXC_PlayAnimation_Equippable_C': 'object'}.get(row.get('Type'))
            if target:
                for view in ('1P', '3P'):
                    montage = kit.package((row.get('Properties') or {}).get(view + '_Animation'))
                    if montage: found[target].setdefault(view, montage)
    return found


class Plan:
    """Everything the installed classes say about the spike, the defuser, empty hands and the totems, and the jobs that follow from it."""
    def __init__(self, classes, paths):
        self.classes, held = classes, below(paths); known = set(held)
        totems = [path for path in held if path.startswith('Equippables/Totems/') and leaf(path).startswith('Equippable_') and path != TOTEM_BASE]
        chosen = [package for package in (CARRIED, DEFUSER, UNARMED) if package in known] + [path for path in totems if TOTEM_BASE in classes.chain(path)]
        self.equipment = [Equipment(classes, package) for package in chosen if classes.default_object(package)]
        if not self.equipment or self.equipment[0].package != CARRIED or not self.equipment[0].meshes['1P']: raise ValueError('the spike\'s class names no mesh')
        self.effects = {package: effect_montages(classes, package) for package in held if CLASSES.match(package) and leaf(package).startswith('FXC_') and not SHOWROOM.search(package)}
        self.effects = {package: found for package, found in self.effects.items() if found['character'] or found['object']}
        self.planted = Equipment.mesh(self, 'Bomb_Spike_GEN_VARIABLE', PLANTED)
        folder = (self.planted or {}).get('pose'); folder = folder.rsplit('/', 1)[0] + '/' if folder else None
        # The game's own names for the spike opened by a first and a second half of a defuse; its classes play them from an animation graph.
        self.creature = CREATURE in known and CREATURE_RUN in known
        self.defusing = [next((path for path in held if folder and path.startswith(folder) and re.search(f'_Defuse0?{half}_Idle\\Z', path)), None) for half in (1, 2)]

    def totem(self, package): return package.startswith('Equippables/Totems/')

    def model_jobs(self):
        found = {}
        for row in self.equipment:
            for mesh in filter(None, row.meshes.values()): found.setdefault('totems' if self.totem(row.package) else 'spike', {}).update(dict.fromkeys(filter(None, [mesh['mesh'], *mesh['materials']])))
        if self.creature: found['creature'] = {CREATURE: None}
        return {f'models-{name}.job.json': {'schema': 'agent-asset-export-job/1', 'name': 'Meshes and materials: ' + name, 'items': [{'path': f'{CONTENT}{path}.uasset', 'kind': 'export'} for path in rows]} for name, rows in found.items()}

    def montages(self, view, target): return {(package, found[target][view]) for package, found in self.effects.items() if view in found[target]}

    def clip_jobs(self, skeletons):
        """The animation jobs. skeletons: {mesh package: its skeleton's package}, from the exported meshes' own records."""
        jobs = {}
        def add(name, skeleton, *packages):
            job = jobs.setdefault(name + '-clips.job.json', {'schema': 'animation-export-job/1', 'skeleton': f'{CONTENT}{skeleton}.uasset', 'items': []}); known = {item['path'] for item in job['items']}
            for package in dict.fromkeys(filter(None, packages)):
                if f'{CONTENT}{package}.uasset' not in known: job['items'].append({'path': f'{CONTENT}{package}.uasset', 'tag': 'spike'})
        arms = kit.ARMS_SKELETON; add('arms', arms, RESTING)
        for row in self.equipment: add('arms-totems' if self.totem(row.package) else 'arms', arms, *(row.slots.get(slot) for slot in MOVES))
        for package, montage in sorted(self.montages('1P', 'character')): add('arms-totems' if self.totem(package) else 'arms', arms, montage)
        spike = self.equipment[0].meshes['1P']['mesh']
        for row in self.equipment:
            for mesh in filter(None, row.meshes.values()):
                skeleton = skeletons.get(mesh['mesh'])
                if skeleton is None: continue
                name = 'object-' + leaf(skeleton); own = [montage for view in ('1P', '3P') for package, montage in sorted(self.montages(view, 'object')) if self.of(package, row)]
                add(name, skeleton, mesh['pose'], *own, *((self.planted or {}).get('pose'), *self.defusing) if mesh['mesh'] == spike else ())
        if self.creature and CREATURE in skeletons: add('creature', skeletons[CREATURE], CREATURE_RUN)
        return {name: job for name, job in jobs.items() if job['items']}

    def of(self, effect, row):
        """Whether an effect belongs to this equipment: the class names it, or it lies in the class's folder."""
        return effect in row.effects or OWN.get(effect, (None,))[0] == row.package or (self.totem(effect) and effect.startswith(row.package.rsplit('/', 1)[0] + '/'))


def skeletons_of(roots):
    """{mesh package: skeleton package} from finished model exports."""
    found = {}
    for root in roots:
        for path in sorted((root / 'info').rglob('*.mesh-info.json')):
            info = kit.load(path); package = kit.package(info.get('SourcePackage')); skeleton = kit.package(info.get('SkeletonPath'))
            if package and skeleton: found[package] = skeleton
    return found


def needed(name): return 'totems' not in name and 'creature' not in name and (name.startswith(('classes-', 'models-', 'arms-')) or 'Bomb' in name)


def prepare(folder, paths, export):
    """Runs the three steps in `folder`. export(kind, job document, job file name) makes one export ('model' or 'clip') into folder/<name>
    and returns None or why it failed. Returns why the spike cannot be made, or None."""
    failed = {}
    def step(jobs, kind):
        for name, document in jobs.items():
            problem = export('clip' if kind == 'clip' else 'model', document, name)
            if problem:
                if needed(name): return problem
                failed[name[:-len('.job.json')]] = problem
        return None
    jobs = class_jobs(paths)
    if problem := step(jobs, 'model'): return problem
    plan = Plan(kit.Classes([folder / name[:-len('.job.json')] for name in jobs]), paths)
    if problem := step(plan.model_jobs(), 'model'): return problem
    models = [folder / name[:-len('.job.json')] for name in plan.model_jobs() if name[:-len('.job.json')] not in failed]
    if problem := step(plan.clip_jobs(skeletons_of(models)), 'clip'): return problem
    (folder / 'plan.json').write_text(json.dumps({'schema': 'mvm-spike-plan-1', 'paths': [f'{CONTENT}{path}.uasset' for path in below(paths) if CLASSES.match(path) or '/Bomb/S0/3P/Anims/' in path or path in (CREATURE, CREATURE_RUN)], 'left_out': failed}, indent=1) + '\n', encoding='utf-8')
    return None


def run(listing, body, out):
    need = {name: os.environ.get(name) for name in ('MVM_PAKS', 'MVM_USMAP', 'MVM_BUNDLE')}
    missing = [name for name, value in need.items() if not value or not Path(value).exists()]
    if missing: raise SystemExit('Set these to existing paths: ' + ', '.join(missing))
    kits = HERE.parent; guard = Path(os.environ.get('MVM_RUN_LOCKED') or kits / 'mapkit' / 'run-locked.ps1')
    tools = {'model': Path(os.environ.get('MVM_CHARACTER_EXPORT') or kits / 'agentkit' / 'CharacterAssetExport' / 'bin' / 'Release' / 'net10.0' / 'CharacterAssetExport.exe'),
             'clip': Path(os.environ.get('MVM_ANIMATION_EXPORT') or kits / 'animkit' / 'AnimationAssetExport' / 'bin' / 'Release' / 'net10.0' / 'AnimationAssetExport.exe')}
    for path in (*tools.values(), guard):
        if not path.is_file(): raise SystemExit(f'Missing {path.name}: {path}')
    if povkit.game_running(): raise SystemExit('VALORANT is running. Close the game first; nothing was read.')
    out = Path(out).resolve()
    if out.exists(): raise FileExistsError(f'{out} already exists; choose a new folder')
    (out / 'jobs').mkdir(parents=True)

    def export(kind, document, name):
        job, target = out / 'jobs' / name, out / name[:-len('.job.json')]; job.write_text(json.dumps(document, indent=1) + '\n', encoding='utf-8')
        status = povkit.guarded(tools[kind], [need['MVM_BUNDLE'], need['MVM_PAKS'], need['MVM_USMAP'], job, target, out], guard, out)
        return None if status == 0 and (target / 'export-results.json').is_file() else f'its files could not be exported (exit {status})'
    if problem := prepare(out, json.loads(Path(listing).read_text(encoding='utf-8-sig'))['Paths'], export): raise SystemExit(f'The spike was not made: {problem}. The exports are kept in {out}.')
    stage = subprocess.run([sys.executable, '-B', str(HERE / 'stage_spike.py'), str(out), str(body), str(out / 'library')])
    if stage.returncode != 0: raise SystemExit(f'The library did not pass its checks; the exports are kept in {out}.')


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    command = parser.add_subparsers(dest='command', required=True).add_parser('run')
    for name in ('listing', 'body', 'out'): command.add_argument('--' + name, required=True)
    args = parser.parse_args(argv)
    try: run(args.listing, args.body, args.out)
    except (ValueError, FileExistsError) as error: raise SystemExit(str(error))


if __name__ == '__main__':
    main()
