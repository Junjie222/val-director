"""The gun and footstep sounds of the installed game, made on this PC as one small set of clips for the app.

  prepare_sounds.py --out <work folder> --pack <new pack folder> --build-scan <build-scan.json> [--archive-key-from-input]

The game's own effects name their sound events; the sound banks say which recorded sounds an event plays, how loud, when and in which
variants. Without a key it reads the sound banks that lie unencrypted in the installed .pak files, found by the events they hold. With
--archive-key-from-input the first line of standard input is an archive key the person typed: it opens what is missing by name. The key is
passed on through standard input only and is never written to a file, a log or the result.

The finished pack holds catalog.json (mvm-weapon-audio/1), clips/*.wav (float32, 48 kHz) and sounds-manifest.json (mvm-sounds-1), which
names every file with its size and SHA-256, the sound events that were used and every gun or sound that could not be made.

The run goes on where it was stopped, like prepare_characters.py: a finished part stays, an unfinished one is renamed and made again.
Exit 75: something outside the run was in the way; the same command goes on later.

Reads MVM_PAKS, MVM_USMAP, MVM_BUNDLE, MVM_RUN_LOCKED and MVM_SOUND_EXPORT. It does not launch the game, use the network or write inside
the installation. The clips are game-derived data for this PC only."""
import argparse, ctypes, json, os, re, subprocess, sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
for kit in ('audiokit', 'agentkit', 'mapkit'): sys.path.insert(0, str(HERE.parent / kit))
from mk_common import Stopped, log, long_path, plain_path, progress, read_json, sha256, write_json
import mk_common
import wwise_bank as wwise

SCHEMA, CATALOG = 'mvm-sounds-1', 'mvm-weapon-audio/1'
GUNS_ROOT, AGENTS_ROOT = 'ShooterGame/Content/Equippables/Guns/', 'ShooterGame/Content/Characters/'
DEADEYE = AGENTS_ROOT + 'Deadeye/S0/'
# The name a gun has in the prepared replay, its folder, its class, and the effect of a normal shot. `modes` are the effects of other shots.
GUNS = {
    'Vandal': ('Rifles/AK', 'AssaultRifle_AK', 'FXC_AK_Fire', {}),
    'Phantom': ('Rifles/Carbine', 'AssaultRifle_ACR', 'FXC_Carbine_Silenced_Fire', {}),
    'Bulldog': ('Rifles/Burst', 'AssaultRifle_Burst', 'FXC_Burst_Automatic_Fire', {}),
    'Warden': ('Rifles/BattleRifle', 'BattleRifle', 'FXC_BattleRifle_Fire', {}),
    'Spectre': ('SubMachineGuns/MP5', 'SubMachineGun_MP5', 'FXC_SubMachineGun_MP5_Silenced_Fire', {}),
    'Stinger': ('SubMachineGuns/Vector', 'Vector', 'FXC_Vector_Fire', {}),
    'Odin': ('HvyMachineGuns/HMG', 'HeavyMachineGun', 'FXC_HeavyMachineGun_Fire', {}),
    'Ares': ('HvyMachineGuns/LMG', 'LightMachineGun', 'FXC_LightMachineGun_Fire', {}),
    'Ghost': ('Sidearms/Luger', 'LugerPistol', 'FXC_LugerPistol_Fire_Silenced', {}),
    'Classic': ('Sidearms/BasePistol', 'BasePistol', 'FXC_BasePistol_Fire', {'alternate': 'FXC_BasePistol_AltFire'}),
    'Frenzy': ('Sidearms/AutoPistol', 'AutomaticPistol', 'FXC_AutoPistol_Fire', {}),
    'Sheriff': ('Sidearms/Revolver', 'RevolverPistol', 'FXC_RevolverPistol_Fire', {}),
    'Bandit': ('Sidearms/Compact', 'CompactPistol', 'FXC_Compact_Fire', {}),
    'Shorty': ('Sidearms/Slim', 'SawedOffShotgun', 'FXC_SawedOffShotgun_Fire', {}),
    'Bucky': ('Shotguns/PumpShotgun', 'PumpShotgun', 'FXC_PumpShotgun_Fire', {'alternate': 'FXC_PumpShotgun_Alternate_Fire'}),
    'Judge': ('Shotguns/AutoShotgun', 'AutomaticShotgun', 'FXC_AutoShotgun_Fire', {}),
    'Guardian': ('SniperRifles/DMR', 'DMR', 'FXC_DMR_Fire', {'alternate': 'FXC_DMR_AltFire'}),
    'Marshal': ('SniperRifles/Leversniper', 'LeverSniperRifle', 'FXC_LeverSniperRifle_Fire', {'alternate': 'FXC_LeverSniperRifle_ZoomedFire'}),
    'Outlaw': ('SniperRifles/Doublesniper', 'DS_Gun', 'FXC_DS_Gun_Fire', {}),
    'Operator': ('SniperRifles/Boltsniper', 'BoltSniper', 'FXC_BoltSniper_Fire', {'alternate': 'FXC_BoltSniper_FireZoomed'}),
    'Headhunter': ('Ability_Q/Gun', 'Gun_Deadeye_Q_Pistol', 'FXC_Deadeye_S0_SlowPistolFire', {}),
    'Tour de Force': ('Ability_X/Gun_Giantslayer', 'Gun_Deadeye_X_Giantslayer_Prototype_FIreRatePrototype', 'FXC_Deadeye_S0_Sniper_Fire', {}),
}
ABILITY_GUNS = ('Headhunter', 'Tour de Force')  # their animations lie beside the gun's folder, and they are never reloaded
# Each agent names a shoe and a sound of the clothes for every step. Agents without a list of their own get the usual ones.
STEPS, USUAL = {'footstep': 'RunFootstep', 'jump_launch': 'JumpTakeOff', 'jump_land': 'JumpLanding'}, 'TrainingBot'
EFFECTS = (r'^(?:.*/Equippables/Guns/[^/]+/[^/]+/(?:FXC_[^/]*|S0/[13]P/Anims/[^/]*_Core_[^/]*(?:Reload|Equip)[^/]*)|.*/Equippables/Guns/_Core/FXC/[^/]*|'
           r'.*/Deadeye/S0/Ability_[QX]/(?:.*/)?(?:FXC_[^/]*|[^/]*(?:Reload|Equip)[^/]*)|.*/Characters/([^/]+)/\1_PC)\.uasset$')
# The switch that tells the player's own sounds from everybody else's, and where a listener stands for a clip: close by and to one side.
# Distance and direction are added by the app.
VIEW, FIRST, THIRD = 3838734001, 1204257842, 1878706709
NEARBY = {171483834: 1000.0, 1240670792: 1000.0, 3454140020: 90.0}
VARIANTS, STEP_VARIANTS, EMBEDDED, VORBIS, PCM = 6, 4, 0, 0x40001, 0x10001


# Several guns at once add up: the busiest ten seconds of seven matches reached 1.3 of full scale at the banks' own levels.
LEVEL = 0.6
CLOTHES = 'The sound of the clothes is not readable without a key. The shoe plays alone.'


def events_job(): return {'schema': 'sound-events-job/1', 'prefixes': [GUNS_ROOT, AGENTS_ROOT], 'pattern': EFFECTS}


def gun_folder(gun): return (DEADEYE if gun in ABILITY_GUNS else GUNS_ROOT) + GUNS[gun][0] + '/'


def clip_folder(gun): return DEADEYE + GUNS[gun][0].split('/')[0] + '/' if gun in ABILITY_GUNS else gun_folder(gun)


def gun_class(gun):
    name = GUNS[gun][1]
    return '/Game/' + gun_folder(gun)[len('ShooterGame/Content/'):] + f'{name}.{name}_C'


class Effects:
    """What each effect and animation of the game names, by package path."""
    def __init__(self, packages): self.packages = {row['Path']: row for row in packages if 'Error' not in row}

    def named(self, path):
        """[(sound event, seconds from the start)] of one package. A notify of an animation has its own time, anything else starts at once."""
        row = self.packages.get(path)
        if not row: return []
        marks = {}
        for mark in row.get('Marks') or []: marks.setdefault(mark['Object'], []).append(mark['Seconds'])
        found = {(event['Event'], seconds) for event in row['Events'] for seconds in marks.get(event['Object'], [0.0])}
        return sorted(found, key=lambda item: (item[1], item[0]))

    def shot(self, path):
        """The event of a shot. An effect without one of its own uses the one of the effect it is made from."""
        for _ in range(8):
            row = self.packages.get(path)
            if not row: return None
            own = [event['Event'] for event in row['Events'] if event['Type'].startswith('Comp_FXC_Gun_Firing_Audio')]
            if own: return own[0]
            parent = re.match(r'/Game/([A-Za-z0-9_/]+)\.', row.get('Parent') or '')
            if not parent: return None
            path = f'ShooterGame/Content/{parent[1]}.uasset'

    def steps(self, kind):
        """{agent: the events of one kind of step}, from the list each agent's own class holds."""
        found = {}; mine = re.compile(rf'Properties\.{STEPS[kind]}Events\[\d+\]\.ObjectName')
        for path, row in sorted(self.packages.items()):
            agent = re.fullmatch(re.escape(AGENTS_ROOT) + r'([^/]+)/\1_PC\.uasset', path)
            if agent and (events := sorted({event['Event'] for event in row['Events'] if mine.fullmatch(event.get('Property') or '')})): found[agent[1]] = events
        return found

    def under(self, folder, pattern):
        fits = re.compile(pattern, re.I)
        return [path for path in sorted(self.packages) if path.startswith(folder) and fits.search(path[len(folder):])]


def wanted_clips(effects):
    """Every sound the app can use: {name: {'place': where it stands in the catalog, 'first'/'third': [(event, seconds)]}}, and what has none."""
    clips, missing = {}, []
    for gun, (_, _, shot, modes) in GUNS.items():
        folder, slug = gun_folder(gun), re.sub(r'[^a-z0-9]+', '-', gun.lower())
        fire = {name: next(iter(effects.under(folder, rf'(^|/){effect}\.uasset$')), None) for name, effect in {'': shot, **modes}.items()}
        events = {name: effects.shot(path) if path else None for name, path in fire.items()}
        if not events['']: missing.append({'gun': gun, 'part': 'shots', 'reason': 'The game names no sound for its shot.'})
        for name, event in events.items():
            if event and (not name or event != events['']): clips[slug + (f'-{name}' if name else '')] = {'place': ('weapons', gun, *(('modes', name) if name else ())), 'first': [(event, 0.0)], 'third': [(event, 0.0)]}
        for action, said in (('reload', 'Reload'), ('equip', 'Equip')):
            if action == 'reload' and gun in ABILITY_GUNS: continue
            own = [item for path in effects.under(folder, rf'(^|/)FXC_[^/]*(?<!Skin)_{said}\.uasset$')[:1] for item in effects.named(path)]
            sides = {side: sorted({*own, *(item for path in effects.under(clip_folder(gun), rf'(^|/){view}/Anims/[^/]*(?<!Fast)(?<!Fast_)_{said}(_[LU]B)?(_Montage)?\.uasset$') for item in effects.named(path))}, key=lambda item: (item[1], item[0])) for side, view in (('first', '1P'), ('third', '3P'))}
            if any(sides.values()): clips[f'{slug}-{action}'] = {'place': ('weapons', gun, action), **sides}
            else: missing.append({'gun': gun, 'part': action, 'reason': 'The game names no sound for it.'})
    for kind in STEPS:
        agents = effects.steps(kind)
        for agent, events in agents.items():
            named = [(event, 0.0) for event in events]; label = f'{kind.replace("_", "-")}-{re.sub(r"[^a-z0-9]+", "-", agent.lower())}'
            clips[label] = {'place': ('movement', kind, 'agents', agent), 'first': named, 'third': named}
        if USUAL in agents: named = clips.pop(f'{kind.replace("_", "-")}-{USUAL.lower()}'); clips[kind.replace('_', '-')] = {**named, 'place': ('movement', kind)}
        else: missing.append({'gun': None, 'part': kind, 'reason': 'The game names no sound for it.'})
    return clips, missing


class Media:
    """Where each recorded sound lies in the work folder: whole inside a bank, or as a file of its own."""
    def __init__(self, out, folders):
        self.out, self.banks, self.places, self.starts, self.homes = out, [], {}, {}, {}
        for folder in folders:
            for path in sorted(folder.rglob('*.bnk')):
                try: bank = wwise.Bank(path.read_bytes())
                except wwise.BankError as problem: log(f'{path.name} left out: {problem}'); continue
                self.banks.append(bank); played = [item for kind, item in bank.items.values() if kind == wwise.SOUND]
                loose = {item['media']: item['size'] for item in played if item['stream'] == EMBEDDED and item['size'] > 0 and item['media'] not in bank.media}
                for key in (key for key, (kind, _) in bank.items.items() if kind == wwise.EVENT): self.homes.setdefault(key, {}).update(loose)
                streamed = {item['media'] for item in played if item['stream'] != EMBEDDED}
                for media, (offset, size) in bank.media.items(): (self.starts if media in streamed else self.places).setdefault(media, {'file': self.name(path), 'offset': offset, 'size': size})
                bank.data = b''
        for folder in folders:
            for path in sorted(folder.rglob('*.wem')): self.places[int(path.stem)] = {'file': self.name(path), 'offset': 0, 'size': path.stat().st_size}

    def name(self, path): return path.relative_to(self.out).as_posix()

    def sizes(self, clips, lost):
        """The sounds that lie loose in the archives, by gun or shoe, with the exact size their bank states. The archives keep each group together."""
        groups = {}
        for clip in clips.values():
            for event in {event for side in ('first', 'third') for event, _ in clip[side]}:
                group = clip['place'][1] if clip['place'][0] == 'weapons' else re.sub(r'_[^_]+$', '', event.replace('_Normal', ''))
                groups.setdefault(re.sub(r'[^A-Za-z0-9]+', '-', group), {}).update(self.homes.get(wwise.name_id(event), {}))
        return {name: {'all': {str(sound): size for sound, size in sorted(row.items())}, 'take': [str(sound) for sound in sorted(row) if sound in lost]} for name, row in sorted(groups.items()) if lost & row.keys()}

    def layers(self, parts, state, most=VARIANTS):
        """[one list of layers for each variant], or the reason there is none. A variant that lacks a recorded sound is passed over."""
        reader, trees = wwise.Event(self.banks, {VIEW: state}, NEARBY), []
        for event, seconds in parts:
            if reader.find(wwise.name_id(event))[0] != wwise.EVENT: return f'{event} is in no readable sound bank.', set()
            trees += [(seconds + delay, gain, cents, tree) for delay, gain, cents, tree in reader.trees(wwise.name_id(event))]
        if not trees: return None, set()
        made, lost = [], set()
        for choice in range(max(wwise.variants(tree) for *_, tree in trees)):
            row = [layer for delay, gain, cents, tree in trees for layer in wwise.play(tree, choice, gain, cents, delay) if layer['plugin'] in (VORBIS, PCM)]
            gone = {layer['media'] for layer in row if layer['media'] not in self.places}; lost |= gone
            if row and not gone and len(made) < most: made.append([{'sound': str(layer['media']), 'gain': layer['gain'], 'delay': max(0.0, layer['delay']), 'cents': layer['cents']} for layer in row])
        return ('The rest of its recorded sound is not readable without a key.' if lost and not made else made or None), lost


def plan(clips, media):
    """The clips that can be made: {name: [layers of each variant]}, the reasons for the others and the recorded sounds they lack."""
    ready, problems, lost = {}, {}, set()
    for name, clip in clips.items():
        for side, state in (('first', FIRST), ('third', THIRD)):
            made, gone = media.layers(clip[side], state, STEP_VARIANTS if clip['place'][0] == 'movement' else VARIANTS) if clip[side] else (None, set()); lost |= gone
            if isinstance(made, str) and clip['place'][0] == 'movement':
                # A step is a shoe and the clothes. The shoe alone is still that agent's step; clothes alone are not.
                kept = [part for part in clip[side] if isinstance(media.layers([part], state)[0], list)]
                if any('_Mvt_' not in event for event, _ in kept): made = media.layers(kept, state, STEP_VARIANTS)[0]; problems.setdefault(name, CLOTHES)
            if isinstance(made, str): problems.setdefault(name, made)
            elif made: ready[f'{name}-{side}'] = made
    return ready, problems, lost


def shared(ready):
    """{clip: the first clip with the same layers}: sounds that are the same for the player and for others are made once."""
    first = {}; return {f'{name}-{n}': first.setdefault(json.dumps(layers, sort_keys=True), f'{name}-{n}') for name, made in ready.items() for n, layers in enumerate(made)}


def render_job(ready, media):
    same = shared(ready); rows = [{'name': f'{name}-{n}', 'layers': layers} for name, made in ready.items() for n, layers in enumerate(made) if same[f'{name}-{n}'] == f'{name}-{n}']
    used = {layer['sound'] for row in rows for layer in row['layers']}
    return {'schema': 'sound-render-job/1', 'sounds': {sound: media.places[int(sound)] for sound in sorted(used, key=int)}, 'clips': rows}


def catalog(clips, ready, results, source):
    """The app's list. A clip that could not be rendered is left out; a sound without any clip is not in the list at all."""
    good = {row['Clip'] for row in results if 'Error' not in row}; same = shared(ready); found = {'schema': CATALOG, 'sample_rate': 48000, 'weapons': {}, 'movement': {}, 'provenance': source}
    for name, clip in clips.items():
        sides = {side: [f'clips/{same[clip_]}.wav' for clip_ in (f'{name}-{side}-{n}' for n in range(len(ready.get(f'{name}-{side}', [])))) if same[clip_] in good] for side in ('first', 'third')}
        if not any(sides.values()): continue
        at = found
        for step in clip['place']: at = at.setdefault(step, {})
        at |= {**sides, 'gain': LEVEL, 'events': sorted({event for side in ('first', 'third') for event, _ in clip[side]})}
    for gun, row in found['weapons'].items(): row['weapon_class'] = gun_class(gun)
    return found


def with_key(tool, arguments, key, minutes=30):
    """The exporter with the person's key on its standard input. One archive job at a time on this PC, like the guard of the map kit."""
    if mk_common.valorant_running(): raise Stopped('VALORANT is running. Close the game first.')
    lock = None
    if os.name == 'nt':
        api = ctypes.WinDLL('kernel32', use_last_error=True); api.CreateMutexW.restype = ctypes.c_void_p; api.CreateMutexW.argtypes = (ctypes.c_void_p, ctypes.c_int, ctypes.c_wchar_p)
        api.WaitForSingleObject.argtypes = (ctypes.c_void_p, ctypes.c_uint32); api.ReleaseMutex.argtypes = api.CloseHandle.argtypes = (ctypes.c_void_p,)
        lock = api.CreateMutexW(None, 0, 'Global\\MVM-Dolly-Pass-GPU')
        if api.WaitForSingleObject(lock, 900_000) not in (0, 0x80): api.CloseHandle(lock); raise Stopped('Another map tool or a render is still working on this PC.')
    try:
        said = subprocess.run([str(tool), *(plain_path(value) for value in (mk_common.BUNDLE, mk_common.PAKS, mk_common.USMAP, *arguments))], input=key + '\n', capture_output=True, text=True, errors='replace', timeout=minutes * 60)
    finally:
        if lock: api.ReleaseMutex(lock); api.CloseHandle(lock)
    return said.returncode, [line.replace(key, '(key)') for line in (said.stdout + '\n' + said.stderr).splitlines()]


def make(run, folder, library, tool, version, key=None, opener=with_key):
    """Everything from the game to the finished folder of clips. Returns the manifest, or raises SystemExit with the reason."""
    from prepare_characters import move_aside
    progress('Reading which sounds the guns use')
    run.need(tool, run.job(folder / 'events.job.json', events_job()), folder / 'events', "The game's effects could not be read")
    clips, missing = wanted_clips(Effects(read_json(folder / 'events' / 'events.json')['Packages']))
    events = sorted({event for clip in clips.values() for side in ('first', 'third') for event, _ in clip[side]})
    if not events: raise SystemExit("The installed game's effects name no gun sounds this tool knows how to read.")

    progress('Reading the sound banks of the installed game')
    notes = []
    if problem := run.export(tool, run.job(folder / 'banks.job.json', {'schema': 'sound-source-job/1', 'events': events, 'banks': ['Init']}), folder / 'banks'): notes.append(problem)
    folders = [folder / 'banks']; media = Media(run.out, folders); ready, problems, lost = plan(clips, media)
    starts = {str(sound): media.starts[sound] for sound in sorted(lost) if sound in media.starts}
    sizes = media.sizes(clips, lost - media.starts.keys())
    if starts or sizes:
        if problem := run.export(tool, run.job(folder / 'rest.job.json', {'schema': 'sound-source-job/1', 'starts': starts, 'sizes': sizes}), folder / 'rest'): notes.append(problem)
        folders.append(folder / 'rest'); media = Media(run.out, folders); ready, problems, lost = plan(clips, media)
    if key and (problems or lost):
        progress('Opening the missing sounds with your archive key')
        # First the banks of the events that were not found, then the recorded sounds those banks name.
        for step in ('key-banks', 'key-sounds'):
            files = sorted({f'{event}.bnk' for clip in clips.values() for side in ('first', 'third') for event, _ in clip[side] if wwise.Event(media.banks).find(wwise.name_id(event))[0] is None}) if step == 'key-banks' else [f'{sound}.wem' for sound in sorted(lost)]
            if not files: continue
            if not (folder / step / 'finished').is_file():
                move_aside(folder / step); code, said = opener(tool, [run.job(folder / f'{step}.job.json', {'schema': 'sound-source-job/1', 'files': files}), folder / step, run.out], key)
                if code == 0: (folder / step / 'finished').write_text('', encoding='ascii')
                else: notes.append(next((line.strip() for line in reversed(said) if line.strip()), 'The archive key opened nothing.')[:300]); break
            folders.append(folder / step); media = Media(run.out, folders); ready, problems, lost = plan(clips, media)
    if not ready: raise SystemExit('No gun sound could be read from the installed game: ' + (notes or [*problems.values(), 'nothing was found'])[0])

    progress('Making the gun sounds')
    run.need(tool, run.job(folder / 'render.job.json', render_job(ready, media)), folder / 'render', 'The gun sounds could not be made')
    rows = read_json(folder / 'render' / 'export-results.json')['Items']; failed = {row['Clip']: row['Error'] for row in rows if 'Error' in row}; failed |= {label: failed[made] for label, made in shared(ready).items() if made in failed}
    source = {'game_version': version, 'method': 'bank levels, delays and variants; listener close by; distance, direction and the choice of variant are added by the app', 'with_key': bool(key) and any(name.name.startswith('key-') for name in folders)}
    listed = catalog(clips, ready, rows, source)
    for name, clip in clips.items():
        kind, what = clip['place'][0], clip['place'][1]; part = clip['place'][-1] if kind == 'weapons' and len(clip['place']) > 2 else 'shots' if kind == 'weapons' else ' '.join((what, *clip['place'][3:]))
        reason = problems.get(name) or next((error for label, error in failed.items() if label.startswith(f'{name}-first-') or label.startswith(f'{name}-third-')), None)
        if reason: missing.append({'gun': what if kind == 'weapons' else None, 'part': part, 'reason': reason})
    if not listed['weapons']: raise SystemExit('No gun sound could be made: ' + next(iter(failed.values()), 'nothing was found'))
    move_aside(library); library.mkdir(parents=True); (library / 'clips').mkdir()
    from prepare_characters import link
    for path in sorted((folder / 'render' / 'clips').glob('*.wav')): link(path, library / 'clips' / path.name)
    write_json(library / 'catalog.json', listed)
    files = [{'path': path.relative_to(library).as_posix(), 'bytes': path.stat().st_size, 'sha256': sha256(path)} for path in sorted(library.rglob('*')) if path.is_file()]
    manifest = {'schema': SCHEMA, 'game_version': version, 'made': sorted(gun for gun, row in listed['weapons'].items() if row.get('first') or row.get('third')), 'left_out': missing, 'events': events, 'notes': notes, 'files': files,
                'scope': 'Shots, reloads, drawn guns and footsteps of the default guns. No skins, abilities or music.'}
    write_json(library / 'sounds-manifest.json', manifest)
    log(json.dumps({'guns': len(manifest['made']), 'clips': len(files) - 1, 'left_out': len(missing), 'bytes': sum(row['bytes'] for row in files)}))
    return manifest


def main(argv=None):
    from prepare_characters import Run, game_version, tool
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--out', required=True); parser.add_argument('--pack', required=True); parser.add_argument('--build-scan', required=True); parser.add_argument('--archive-key-from-input', action='store_true')
    args = parser.parse_args(argv); key = None
    if args.archive_key_from_input:
        key = sys.stdin.readline().strip()
        if not re.fullmatch(r'(0[xX])?[0-9A-Fa-f]{64}', key): raise SystemExit('The archive key must be 64 hexadecimal digits.')
    try: run = Run(args.out); make(run, run.out, long_path(args.pack), tool('MVM_SOUND_EXPORT'), game_version(args.build_scan), key)
    except Stopped as stop: print(stop, file=sys.stderr, flush=True); return 75
    except (ValueError, OSError) as error: raise SystemExit(plain_path(error))
    return 0


if __name__ == '__main__':
    sys.exit(main())
