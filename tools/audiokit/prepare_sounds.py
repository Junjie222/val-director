"""The gun and footstep sounds of the installed game, made on this PC as one small set of clips for the app.

  prepare_sounds.py --out <work folder> --pack <new pack folder> --build-scan <build-scan.json> [--wanted <list.json>] [--archive-key-from-input]

The game's own effects name their sound events; the sound banks say which recorded sounds an event plays, how loud, when and in which
variants. Without a key it reads the sound banks that lie unencrypted in the installed .pak files, found by the events they hold. With
--archive-key-from-input the first line of standard input is an archive key the person typed: it opens what is missing by name. The key is
passed on through standard input only and is never written to a file, a log or the result.

The finished pack holds catalog.json (mvm-weapon-audio/1), clips/*.wav (float32, 48 kHz) and sounds-manifest.json (mvm-sounds-1), which
names every file with its size and SHA-256, the sound events that were used and every gun or sound that could not be made.

--wanted names what matches recorded (mvm-sounds-wanted-1): the effects that were played, and the gun skins that were held. Each effect then
gets the sounds it names itself: abilities, the spike, knives and the shots of skins. Each skin gets the sounds of its own reload and draw. Its
"lines" are the recorded voice lines of agents and announcers by the name of their sound event, in the language that is installed. With "scene" the
beat and the charge of the planted spike and the sound of a kill are looked up in the packages that play them, and one that names none, or several
that cannot be told apart, is said to be not found. The list is kept in the manifest, so the next list can hold it too. Its "first" names what the open match uses: that is made before the rest when the
set gets too large, and "full" of the manifest names what then had no room. An effect whose sound only some players hear is named and left out.

The run goes on where it was stopped, like prepare_characters.py: a finished part stays, an unfinished one is renamed and made again.
Exit 75: something outside the run was in the way; the same command goes on later.

Reads MVM_PAKS, MVM_USMAP, MVM_BUNDLE, MVM_RUN_LOCKED and MVM_SOUND_EXPORT. It does not launch the game, use the network or write inside
the installation. The clips are game-derived data for this PC only."""
import argparse, bisect, ctypes, hashlib, json, os, re, subprocess, sys
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from types import SimpleNamespace

HERE = Path(__file__).resolve().parent
for kit in ('audiokit', 'agentkit', 'mapkit'): sys.path.insert(0, str(HERE.parent / kit))
from mk_common import Stopped, log, long_path, plain_path, progress, read_json, sha256, write_json
import mk_common
import wwise_bank as wwise

SCHEMA, CATALOG, KIT = 'mvm-sounds-1', 'mvm-weapon-audio/1', 3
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
           r'.*/Deadeye/S0/Ability_[QX]/(?:.*/)?(?:FXC_[^/]*|[^/]*(?:Reload|Equip)[^/]*)|.*/Characters/([^/]+)/\1_PC|.*/Characters/_Core/BasePlayerCharacter)\.uasset$')
# What a player hears of their own hits: the class every agent is made from names both sounds.
HITS, HIT_CLASS = {'body': 'HitConfirmEvent', 'headshot': 'HitConfirmHeadshotEvent'}, '_Core/BasePlayerCharacter.uasset'
# The switch that tells the player's own sounds from everybody else's, and where a listener stands for a clip: close by and to one side.
# Distance and direction are added by the app.
VIEW, FIRST, THIRD = 3838734001, 1204257842, 1878706709
# Hit-confirm switch group (Shooter / Victim / Observer): HitConfirmHeadshotEvent leaves its switch default unset (0).
HIT_ROLE, SHOOTER, OBSERVER = 2626885295, 2586696975, 4103834955
NEARBY = {171483834: 1000.0, 1240670792: 1000.0, 3454140020: 90.0}
VARIANTS, STEP_VARIANTS, EMBEDDED, VORBIS, PCM = 6, 4, 0, 0x40001, 0x10001


# Several guns at once add up: the busiest ten seconds of seven matches reached 1.3 of full scale at the banks' own levels.
LEVEL = 0.6
# The sounds of recorded effects and of skins. A long list stays within these bounds; what does not fit is named like everything else.
WANTED, MAX_EFFECTS, MAX_SKINS, MAX_LINES, MAX_PARENTS, MAX_EXTRA_BYTES = 'mvm-sounds-wanted-1', 4000, 1000, 8000, 8, 2 << 30
SKIN_VARIANTS, EFFECT_VARIANTS, MAX_LOOPS, ENDLESS = 3, 2, 4, 0
GAME_PATH, EVENT_NAME = re.compile(r'/Game(?:/[A-Za-z0-9_\-]+)+'), re.compile(r'[A-Za-z0-9_\-]{1,128}')
# The planted spike's class plays its beat, and this effect the steps of its charge: all of them start with the plant, and each event says itself how long it waits.
SPIKE, CHARGE = ('/Game/GameModes/Bomb/TimedBomb', '/Game/GameModes/Bomb/PlantedBomb'), '/Game/GameModes/Bomb/FXC_Bomb_Ticking_Effects'
# A skin's class names the data of its kill banner. The plain one has a usual name, looked for below this folder.
KILLS = {None: 1, 'Double': 2, 'Triple': 3, 'Quadra': 4, 'Penta': 5, 'Over': 6}  # which kill of a round a banner's sound belongs to
BANNER_FOLDER, BANNER_NAME = 'ShooterGame/Content/UI/InGame/', r'/KillBanner/(?:[^/]*/)*KillBannerData(?:_?(?:Base|Default|Standard|Core|Generic|Classic))?\.uasset$'
SCENE_LINKS, SCENE_ROUNDS = r'SkinAttachment|Levels\[|KillBannerData', 12
# Audibility markers on an effect or component: kept and tagged ('self', 'allies', 'enemies', 'all') so the app routes them via NativeAudioAudibility.
SOME_HEAR = re.compile(r'Alliance|Context(?:Team|Local)Perspective|HitConfirm|HUD|2D|RTPC')
SOME_NAMES = re.compile(r'_(?:Ally|Allies|Enemy|Enemies)(?:_|$)|Enemy(?:Cosmetics|Only)|ForEnemy|AllyOnly')
ALLY_NAMES = re.compile(r'_(?:Ally|Allies)(?:_|$)|AllyOnly|HealAlly|Cast_Ally', re.I)
ENEMY_NAMES = re.compile(r'_(?:Enemy|Enemies)(?:_|$)|Enemy(?:Cosmetics|Only)|ForEnemy', re.I)
SELF_KINDS = re.compile(r'HitConfirm|HUD|2D|ContextLocalPerspective', re.I)
OWN_NAMES = re.compile(r'(?:1P|_FP|_2D|Self|Caster|Blinded|Victim)(?:_|$)|InstigatorOnly|HitConfirm|CantUse|Warning|^Play_UI_|^Play_Buff_Blind', re.I)
OTHER_NAMES = re.compile(r'(?:3P|_TP)(?:_|$)', re.I)
IGNORED_FIELDS = re.compile(r'AdditiveFootstep|SpeedBoostAdditive|AudioPitched', re.I)
NO_BASE = 'The effect it is made from could not be read.'
NO_RECORDING = 'The game plays no recorded sound for it.'
SOME, NO_ACTION, UNKNOWN_PART, FULL = 'Only some players hear it, and the replay does not say who.', "The skin's own animations name no sound.", 'It names its sound in a way this tool does not know.', 'The set is as large as it may get.'
NOT_FOUND, SEVERAL = 'Not found: the installed game names no such sound where this tool looks.', 'The game names several sounds and not which one plays: '
CLOTHES = 'The sound of the clothes is not readable without a key. The shoe plays alone.'


def events_job(): return {'schema': 'sound-events-job/1', 'prefixes': [GUNS_ROOT, AGENTS_ROOT], 'pattern': EFFECTS}


def gun_folder(gun): return (DEADEYE if gun in ABILITY_GUNS else GUNS_ROOT) + GUNS[gun][0] + '/'


def clip_folder(gun): return DEADEYE + GUNS[gun][0].split('/')[0] + '/' if gun in ABILITY_GUNS else gun_folder(gun)


def gun_class(gun):
    name = GUNS[gun][1]
    return '/Game/' + gun_folder(gun)[len('ShooterGame/Content/'):] + f'{name}.{name}_C'


class Effects:
    """What each effect and animation of the game names, by package path."""
    def __init__(self, packages):
        self.packages, self.failed = {row['Path']: row for row in packages if 'Error' not in row}, {row['Path'] for row in packages if 'Error' in row}
        self._sorted_paths, self._sorted_len = [], -1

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

    def parents(self):
        """The effects that others are made from and that were not read yet."""
        found = {f'ShooterGame/Content/{parent[1]}.uasset' for row in self.packages.values() if (parent := re.match(r'/Game/([A-Za-z0-9_/\-]+)\.', row.get('Parent') or ''))}
        return sorted(path for path in found if path not in self.packages and re.search(r'/FXC_[^/]*$', path))

    def heard(self, path):
        """What one effect plays: ({'start'/'end': {'first'/'third': [sound events], optional 'audience': 'self'|'allies'|'enemies'}}, the reasons for sounds that are left out).
        A part that an effect does not set itself is the one of the effect it is made from."""
        moments, reasons, taken, known, unknown, name = {}, [], set(), set(), set(), path.rsplit('/', 1)[-1].removesuffix('.uasset')
        audiences = {}
        for depth in range(MAX_PARENTS):
            row = self.packages.get(path)
            # What the effect itself is made from could hold its sound, so an effect whose base was not read is not a silent one.
            if not row: reasons += [NO_BASE] * (depth > 0 and '/FXC_' in path); break
            own, seq_picked = set(), set()
            for event in row['Events']:
                field = re.sub(r'\[\d+\]', '', event.get('Property') or ''); key = (event['Object'], field); said, kind = event['Event'], event['Type']
                if key in taken: continue
                own.add(key)
                if not said.lower().startswith('play') or said.lower() == 'play_silence' or 'Gun_Firing_Audio' in kind: continue
                # A sound the effect's own class names as the usual one; the "Fast" one beside it belongs to other game modes.
                own_word = re.search(r"\['(Default|Fast) [^']*Audio Event'\]", field)
                if own_word and own_word[1] == 'Fast': continue
                if IGNORED_FIELDS.search(field): continue
                if not own_word and not kind.startswith(('Comp_FXC_Audio', 'Comp_FXC_Gun_CycleMode_Audio', 'EffectAudioComponent', 'AresAudioComponent', 'Comp_FXC_HUD_WarningMessage')): unknown.add(said); continue
                known.add(said)
                # Sequence components list timed steps (e.g. SequencerEvents[0..7]); take only the first playable step so they are not layered at t=0.
                if 'Sequence' in kind:
                    if key in seq_picked: continue
                    seq_picked.add(key)
                # Which moment, view and audience a field, component or event stands for.
                last = field.split('.')[1] if field.count('.') else field; moment = 'end' if re.search('Stop|End|Finish|Exit', last) else 'start'
                is_ally = bool(ALLY_NAMES.search(name) or ALLY_NAMES.search(said) or (re.search(r'Ally|Allies|Friendly', last, re.I) and not re.search(r'Enemy|Enemies|Foe', last, re.I)))
                is_enemy = bool(ENEMY_NAMES.search(name) or ENEMY_NAMES.search(said) or (re.search(r'Enemy|Enemies|Foe', last, re.I) and not re.search(r'Ally|Allies|Friendly', last, re.I)))
                is_self_only = bool(SELF_KINDS.search(kind) or re.search('First|1P|Self|Owner|Local', last) or OWN_NAMES.search(name) or OWN_NAMES.search(said))
                is_third_only = bool(re.search('Third|3P|Other', last) or OTHER_NAMES.search(name) or OTHER_NAMES.search(said))
                if is_enemy and not is_ally:
                    ev_aud, first, third = 'enemies', False, True
                elif is_ally and not is_enemy:
                    ev_aud, first, third = 'allies', not is_third_only, True
                elif is_self_only and not is_third_only:
                    ev_aud, first, third = 'self', True, False
                else:
                    ev_aud, first, third = 'all', not (is_third_only and not is_self_only), True
                audiences.setdefault(moment, set()).add(ev_aud)
                for side, keep in (('first', first), ('third', third)):
                    if keep and said not in (events := moments.setdefault(moment, {'first': [], 'third': []})[side]): events.append(said)
            taken |= own; parent = re.match(r'/Game/([A-Za-z0-9_/\-]+)\.', row.get('Parent') or '')
            if not parent: break
            path = f'ShooterGame/Content/{parent[1]}.uasset'
        for moment, seen in audiences.items():
            if len(seen) == 1:
                only = next(iter(seen))
                if only != 'all': moments[moment]['audience'] = only
        # A class often names once more what one of its parts plays: nothing is missing then.
        return moments, sorted({*reasons, *([UNKNOWN_PART] if unknown - known else [])})

    def chain(self, game):
        """The rows of a package and of what it is made from."""
        for _ in range(MAX_PARENTS):
            row = self.packages.get(package(game))
            if not row: return
            yield row
            parent = re.match(r'(/Game/[A-Za-z0-9_/\-]+)\.', row.get('Parent') or '')
            if not parent: return
            game = parent[1]

    def link(self, game, field):
        """The package a property names, the nearest class of the chain first."""
        return next((link['Package'] for row in self.chain(game) for link in row.get('Links') or [] if re.search(rf"\b{field}\b", link['Property'])), None)

    def plays(self, games):
        """[(property, sound event)] of the first package that names any."""
        for row in (row for game in games for row in self.chain(game)):
            said = [(event.get('Property') or '', event['Event']) for event in row['Events']]; said += [('', event) for event in row.get('Imports') or [] if event not in {name for _, name in said}]
            if said := [(field, event) for field, event in said if event.lower().startswith('play') and event.lower() != 'play_silence']: return said
        return []

    def steps(self, kind):
        """{agent: the events of one kind of step}, from the list each agent's own class holds."""
        found = {}; mine = re.compile(rf'Properties\.{STEPS[kind]}Events\[\d+\]\.ObjectName')
        for path, row in sorted(self.packages.items()):
            agent = re.fullmatch(re.escape(AGENTS_ROOT) + r'([^/]+)/\1_PC\.uasset', path)
            if agent and (events := sorted({event['Event'] for event in row['Events'] if mine.fullmatch(event.get('Property') or '')})): found[agent[1]] = events
        return found

    def under(self, folder, pattern):
        if self._sorted_len != len(self.packages):
            self._sorted_paths = sorted(self.packages)
            self._sorted_len = len(self.packages)
        fits = re.compile(pattern, re.I)
        paths = self._sorted_paths
        i = bisect.bisect_left(paths, folder)
        n = len(folder)
        out = []
        while i < len(paths) and paths[i].startswith(folder):
            path = paths[i]
            if fits.search(path[n:]): out.append(path)
            i += 1
        return out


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
    fields = {re.sub(r'^Properties\.|\.ObjectName$', '', event.get('Property') or ''): event['Event'] for event in effects.packages.get(AGENTS_ROOT + HIT_CLASS, {'Events': []})['Events']}
    for kind, field in HITS.items():
        if field in fields: clips[f'hit-{kind}'] = {'place': ('hits', kind), 'first': [(fields[field], 0.0)], 'third': []}
        else: missing.append({'gun': None, 'part': f'hit {kind}', 'reason': 'The game names no sound for it.'})
    for kind in STEPS:
        agents = effects.steps(kind)
        for agent, events in agents.items():
            named = [(event, 0.0) for event in events]; label = f'{kind.replace("_", "-")}-{re.sub(r"[^a-z0-9]+", "-", agent.lower())}'
            clips[label] = {'place': ('movement', kind, 'agents', agent), 'first': named, 'third': named}
        if USUAL in agents: named = clips.pop(f'{kind.replace("_", "-")}-{USUAL.lower()}'); clips[kind.replace('_', '-')] = {**named, 'place': ('movement', kind)}
        else: missing.append({'gun': None, 'part': kind, 'reason': 'The game names no sound for it.'})
    return clips, missing


def wanted_list(path):
    """The effects and skins of a list, each once and in order. Everything in it becomes part of a game path, so anything else is refused."""
    if not path: return None
    row = read_json(Path(path)); fits = lambda value: isinstance(value, str) and len(value) <= 300 and GAME_PATH.fullmatch(value)
    if not isinstance(row, dict) or row.get('schema') != WANTED or not isinstance(row.get('effects'), list) or not isinstance(row.get('skins'), list): raise SystemExit('The list of wanted sounds has an unknown format.')
    lines = row.get('lines') or []; named = lambda value: isinstance(value, str) and EVENT_NAME.fullmatch(value) is not None
    if not isinstance(lines, list) or not all(map(named, lines)) or type(row.get('scene', False)) is not bool: raise SystemExit('The list of wanted sounds holds something that is not the name of a sound.')
    if not all(fits(value) for value in row['effects']) or not all(isinstance(skin, dict) and fits(skin.get('skin')) and fits(skin.get('level')) for skin in row['skins']): raise SystemExit('The list of wanted sounds holds something that is not a game path.')
    # `first` names the paths of the match that is open now. They come before everything else, also where a list or a set is too long.
    first = set(row.get('first') or []) if isinstance(row.get('first') or [], list) and all(fits(value) or named(value) for value in row.get('first') or []) else None
    if first is None: raise SystemExit('The list of wanted sounds holds something that is not a game path.')
    effects = sorted(sorted(set(row['effects']), key=lambda path: (path not in first, path))[:MAX_EFFECTS]); skins = sorted(sorted({(skin['skin'], skin['level']) for skin in row['skins']}, key=lambda skin: (skin[1] not in first, skin))[:MAX_SKINS])
    return {'schema': WANTED, 'effects': effects, 'skins': [{'skin': skin, 'level': level} for skin, level in skins], **({'lines': sorted(sorted(set(lines), key=lambda name: (name not in first, name))[:MAX_LINES])} if lines else {}), **({'scene': True} if row.get('scene') else {}), **({'first': sorted(first)} if first else {})}


def package(game): return 'ShooterGame/Content/' + game[len('/Game/'):] + '.uasset'
def game_path(path): return '/Game/' + path[len('ShooterGame/Content/'):].removesuffix('.uasset')
def gun_of(path): return next((gun for gun in GUNS if path.startswith(gun_folder(gun))), None)
def short(path): return 'fx-' + re.sub(r'[^a-z0-9]+', '-', path.rsplit('/', 1)[-1].lower())[:60].strip('-') + '-' + hashlib.sha256(path.encode()).hexdigest()[:8]


def skin_folder(skin):
    """The folder of a gun skin, or None for the plain gun, a knife or anything else."""
    folder = package(skin).rsplit('/', 1)[0] + '/'; gun = gun_of(folder)
    return folder if gun and folder != gun_folder(gun) and not skin.endswith('_Standard_PrimaryAsset') else None


def extra_jobs(wanted, effects, tried=()):
    """The next part of the effects to read: first those that were asked for with the animations of the skins, then what they are made from."""
    if effects is None:
        folders = sorted({folder for skin in wanted['skins'] if (folder := skin_folder(skin['skin']))})
        return None if not folders and not wanted['effects'] else {'schema': 'sound-events-job/1', 'paths': [package(path) for path in wanted['effects']], 'prefixes': folders, 'pattern': r'/[13]P/Anims/[^/]*(?:Reload|Equip)[^/]*\.uasset$'}
    paths = [path for path in effects.parents() if path not in tried]; return {'schema': 'sound-events-job/1', 'paths': paths[:MAX_EFFECTS]} if paths else None


def worn_class(effects, skin, level):
    """(the class of a skin at one of its levels, a package that has to be read first). A level without a class has the one of the level below it."""
    record = effects.packages.get(package(skin)); own = [link['Package'] for link in (record or {}).get('Links') or [] if re.search(r'\bLevels\[', link['Property'])]
    if record is None and package(skin) not in effects.failed: return None, skin
    place = next((n for n, name in enumerate(own) if name.lower() == level.lower()), 0)
    for name in (level, *reversed(own[:place])):
        if package(name) not in effects.packages and package(name) not in effects.failed: return None, name
        if found := effects.link(name, 'SkinAttachment'): return found, None
    return None, None


def dressed(wanted): return [skin for skin in wanted['skins'] if skin_folder(skin['skin'])]


def scene_job(wanted, effects, tried):
    """The next packages to read for the spike and the sounds of kills, or None when every one was read or asked for."""
    job = {'schema': 'sound-events-job/1', 'links': SCENE_LINKS, 'imports': True}
    if not tried: return {**job, 'paths': sorted(map(package, {*SPIKE, CHARGE, *(skin[name] for skin in dressed(wanted) for name in ('skin', 'level'))})), 'prefixes': [BANNER_FOLDER], 'pattern': BANNER_NAME}
    need = set()
    for skin in dressed(wanted):
        worn, more = worn_class(effects, skin['skin'], skin['level']); need |= {name for name in (worn, more) if name}
        if worn and (banner := effects.link(worn, 'KillBannerData')): need.add(banner)
    # What a class is made from can hold what it does not set itself.
    for name in [*need, *SPIKE, CHARGE, *(game_path(path) for path in effects.packages if re.search(BANNER_NAME, path, re.I))]:
        for row in effects.chain(name):
            if parent := re.match(r'(/Game/[A-Za-z0-9_/\-]+)\.', row.get('Parent') or ''): need.add(parent[1])
    paths = sorted({package(name) for name in need} - tried - effects.packages.keys()); return {**job, 'paths': paths} if paths else None


def one_of(said):
    """{0: the event} when there is one, {number: event} when each has its own number, or the reason why none can be chosen."""
    events = sorted({event for _, event in said})
    if not events: return NOT_FOUND
    if len(events) == 1: return {0: events[0]}
    numbers = {}
    for event in events: numbers.setdefault(int(found[-1]) if (found := re.findall(r'(?<!\d)0?([1-9])(?=_|$)', event)) else 0, []).append(event)
    if 0 not in numbers and all(len(row) == 1 for row in numbers.values()): return {number: row[0] for number, row in numbers.items()}
    places = {}
    for field, event in said:
        if found := re.search(r'\[(\d+)\]', field): places.setdefault(int(found[1]) + 1, set()).add(event)
    if len(places) == len(events) and all(len(row) == 1 for row in places.values()): return {number: min(row) for number, row in places.items()}
    return SEVERAL + ', '.join(events[:8]) + ('' if len(events) <= 8 else f' and {len(events) - 8} more')


def beat_of(said):
    """The spike's beep. The game also names a longer form of it, `<name>_Long`, for the end of the count: the name both begin with is the beat."""
    events = sorted({event for _, event in said}, key=len)
    return {0: events[0]} if len(events) > 1 and all(event.startswith(events[0] + '_') for event in events[1:]) else one_of(said)


def kills_of(effects, banners):
    """{number of the kill in a round: event} of a kill banner, or the reason why none can be chosen. A banner names a sound for each kill, and what it
    does not set itself comes from the banner it is made from."""
    for banner in banners:
        named = {}
        for row in effects.chain(banner):
            for event in row['Events']:
                if (found := re.search(r'\.Sound_(Double|Triple|Quadra|Penta|Over)?Kill_', event.get('Property') or '')) and event['Event'].lower().startswith('play'): named.setdefault(KILLS[found[1]], event['Event'])
        if named: return named
    return one_of(effects.plays(banners))


def scene_clips(wanted, effects):
    """The clips of the spike's beat and charge and of kills, what has none with its reason, and the skins whose kill sounds like the plain gun's."""
    clips, unfound, plain = {}, {}, []
    beat = [(field, event) for field, event in effects.plays(SPIKE) if re.search('Beep|Tick', event, re.I)]; made = beat_of(beat)
    if isinstance(made, str) or 0 not in made: unfound['spike beep'] = made if isinstance(made, str) else SEVERAL + ', '.join(made.values())
    else: clips['spike-beep'] = {'place': ('spike', 'beep'), 'first': [(made[0], 0.0)], 'third': [(made[0], 0.0)], 'most': 1}
    charge = one_of([(field, event) for field, event in effects.plays([CHARGE]) if re.search('Stage', event, re.I)]); charge = {} if isinstance(charge, str) else charge
    for step, event in charge.items(): clips[f'spike-charge-{step}'] = {'place': ('spike', 'charge', str(step)), 'first': [(event, 0.0)], 'third': [(event, 0.0)], 'most': 1, 'late': True}
    if not charge: unfound['spike charge'] = NOT_FOUND
    usual = kills_of(effects, sorted((game_path(path) for path in effects.packages if re.search(BANNER_NAME, path, re.I)), key=lambda name: (len(name), name)))
    def kill(label, slug, made):
        for number, event in made.items(): clips[f'{slug}-{number}'] = {'place': ('kills', label, str(number)), 'first': [(event, 0.0)], 'third': [], 'most': 1}
    if isinstance(usual, str): unfound['kill sound'] = usual
    else: kill('plain', 'kill', usual)
    for skin in dressed(wanted):
        worn, _ = worn_class(effects, skin['skin'], skin['level']); banner = worn and effects.link(worn, 'KillBannerData'); made = kills_of(effects, [banner]) if banner else None
        if isinstance(made, dict) and made != usual: kill(skin['level'], short(skin['level']) + '-kill', made)
        elif isinstance(made, str): unfound['kill sound ' + skin['level'].rsplit('/', 1)[-1].removesuffix('_PrimaryAsset')] = made
        else: plain.append(skin['level'])
    return clips, unfound, plain


def line_clips(wanted):
    """The recorded voice lines, each by its own event. Who hears a line is recorded with it."""
    return {'vo-' + re.sub(r'[^a-z0-9]+', '-', event.lower())[:70].strip('-') + '-' + hashlib.sha256(event.encode()).hexdigest()[:8]: {'place': ('lines', event), 'first': [(event, 0.0)], 'third': [(event, 0.0)], 'most': 1} for event in wanted.get('lines') or []}


def skin_level(name): found = re.search(r'_?(?:Lv|Lvl|Level)_?(\d+)(?:_|$)', name, re.I); return int(found[1]) if found else 1


def skin_action(effects, folder, level, said, view):
    """The timed sounds of one animation of a skin, or None when the skin has no such animation and moves like the plain gun."""
    found = {}
    for path in effects.under(folder, rf'(^|/){view}/Anims/[^/]*(?<!Fast)(?<!Fast_)_{said}(_[^/]*)?\.uasset$'):
        name = path.rsplit('/', 1)[-1].removesuffix('.uasset')
        if re.search('Fast|Empty|Inspect|Zoom', name): continue
        found.setdefault(skin_level(name), []).append(path)
    fits = [number for number in found if number <= level]
    if not fits: return None
    return sorted({item for path in found[max(fits)] for item in effects.named(path)}, key=lambda item: (item[1], item[0]))


def wanted_extra(wanted, effects):
    """The clips of recorded effects and skins, like wanted_clips, and what the app needs to know about the rest: the effects without any sound."""
    clips, missing, silent, lacking = {}, [], [], {}
    for game in wanted['effects']:
        path, slug = package(game), short(game); gun = gun_of(path); name = game.rsplit('/', 1)[-1]
        if path not in effects.packages: lacking[game] = 'The installed game has no readable effect of this name.'; missing.append({'gun': gun, 'part': name, 'reason': lacking[game]}); continue
        if gun and (event := effects.shot(path)):
            clips[slug] = {'place': ('weapons', gun, 'modes', game), 'first': [(event, 0.0)], 'third': [(event, 0.0)], 'most': SKIN_VARIANTS}; continue
        # The sound of a plain gun's own reload or draw is already part of that gun.
        if gun and '/' not in path[len(gun_folder(gun)):] and re.search(r'(?<!Skin)_(Reload|Equip)\.uasset$', path): silent.append(game); continue
        moments, reasons = effects.heard(path)
        for moment, sides in moments.items():
            parts = {side: [(event, 0.0) for event in sides[side]] for side in ('first', 'third')}
            aud = {'audience': sides['audience']} if 'audience' in sides else {}
            place = ('effects', game, *(() if moment == 'start' else (moment,)))
            clips[f'{slug}-{moment}'] = {'place': place, **parts, **aud, 'most': EFFECT_VARIANTS, 'looped': False}
            if moment == 'start': clips[f'{slug}-loop'] = {'place': (*place, 'loop'), **parts, **aud, 'most': 1, 'looped': True}
        if reasons: missing.append({'gun': gun, 'part': name, 'reason': reasons[0]})
        if not moments: (lacking.__setitem__(game, reasons[0]) if reasons else silent.append(game))
    plain = {}
    for skin in wanted['skins']:
        folder = skin_folder(skin['skin'])
        if not folder: continue
        gun, title = gun_of(folder), folder.split('/')[-2]
        for action, said in (('reload', 'Reload'), ('equip', 'Equip')):
            if action == 'reload' and gun in ABILITY_GUNS: continue
            sides = {side: skin_action(effects, folder, skin_level(skin['level'].rsplit('/', 1)[-1].removesuffix('_PrimaryAsset')), said, view) for side, view in (('first', '1P'), ('third', '3P'))}
            if sides['first'] is None and sides['third'] is None: plain.setdefault((gun, skin['level']), []).append(action); continue
            if any(sides.values()): clips[f"{short(skin['level'])}-{action}"] = {'place': ('weapons', gun, 'skins', skin['level'], action), **{side: row or [] for side, row in sides.items()}, 'most': SKIN_VARIANTS}
            else: missing.append({'gun': gun, 'part': f'{action} {title}', 'reason': NO_ACTION})
    return clips, missing, {'silent': silent, 'lacking': lacking, 'plain': plain}


def group_of(clip):
    """The sounds that lie side by side in the archives: one gun, one skin, one agent, one knife, one shoe."""
    place = clip['place']
    if place[0] == 'weapons' and len(place) > 3 and place[3].startswith('/'): folder = package(place[3])[len(gun_folder(place[1])):]; return f"{place[1]}-{folder.split('/')[0]}" if '/' in folder else place[1]
    if place[0] == 'weapons': return place[1]
    if place[0] == 'kills':
        if place[1] == 'plain': return 'kills-plain'
        if place[1].startswith('/') and (gun := gun_of(package(place[1]))):
            folder = package(place[1])[len(gun_folder(gun)):]
            if '/' in folder: return f"{gun}-{folder.split('/')[0]}"
        return f"kills-{place[1].rsplit('/', 1)[-1]}"
    if place[0] in ('hits', 'spike'): return place[0]
    if place[0] == 'lines': return '_'.join(place[1].split('_')[:3])  # Play_VO_<who speaks>
    if place[0] == 'effects' and place[1].startswith('/Game/Equippables/Guns/') and (gun := gun_of(package(place[1]))):
        folder = package(place[1])[len(gun_folder(gun)):]
        return f"{gun}-{folder.split('/')[0]}" if '/' in folder else gun
    parts = place[1].split('/')[2:]; return '-'.join(parts[:3] if parts[:2] in (['Equippables', 'Melee'], ['Equippables', 'Totems']) else parts[:2])


def _io_workers(count): return min(8, max(1, os.cpu_count() or 4), count)


class Media:
    """Where each recorded sound lies in the work folder: whole inside a bank, or as a file of its own."""
    def __init__(self, out, folders):
        self.out, self.banks, self.places, self.starts, self.homes = out, [], {}, {}, {}
        self._merged, self._readers, self._zero_switches = SimpleNamespace(items={}), {}, set()
        for folder in folders: self.add_folder(folder)

    def add_folder(self, folder):
        bnk_paths = sorted(folder.rglob('*.bnk'))
        if len(bnk_paths) >= 16:
            with ThreadPoolExecutor(max_workers=_io_workers(len(bnk_paths))) as pool: raw_banks = list(pool.map(Path.read_bytes, bnk_paths))
        else: raw_banks = [path.read_bytes() for path in bnk_paths]
        merged = self._merged.items
        for path, raw in zip(bnk_paths, raw_banks):
            try: bank = wwise.Bank(raw)
            except wwise.BankError as problem: log(f'{path.name} left out: {problem}'); continue
            self.banks.append(bank)
            for k, v in bank.items.items():
                if k not in merged:
                    merged[k] = v
                    if v[0] == wwise.SWITCH and v[1]['cases'] and v[1]['default'] not in v[1]['cases']:
                        self._zero_switches.add(k)
            played = [item for kind, item in bank.items.values() if kind == wwise.SOUND]
            loose = {item['media']: item['size'] for item in played if item['stream'] == EMBEDDED and item['size'] > 0 and item['media'] not in bank.media}
            for key in (key for key, (kind, _) in bank.items.items() if kind == wwise.EVENT): self.homes.setdefault(key, {}).update(loose)
            streamed = {item['media'] for item in played if item['stream'] != EMBEDDED}
            for media, (offset, size) in bank.media.items(): (self.starts if media in streamed else self.places).setdefault(media, {'file': self.name(path), 'offset': offset, 'size': size})
            bank.data = b''
        if self._zero_switches:
            group_defaults = {}
            for k, (kind, item) in merged.items():
                if kind == wwise.SWITCH and k not in self._zero_switches and item['default'] in item['cases']:
                    group_defaults.setdefault(item['group'], {})[item['default']] = group_defaults.get(item['group'], {}).get(item['default'], 0) + 1
            for k in self._zero_switches:
                kind, item = merged[k]
                counts = group_defaults.get(item['group'], {})
                matching = {val: cnt for val, cnt in counts.items() if val in item['cases']}
                fallback = max(matching.items(), key=lambda pair: (pair[1], -pair[0]))[0] if matching else min(item['cases'])
                merged[k] = (kind, {**item, 'default': fallback})
        for path in sorted(folder.rglob('*.wem')): self.places[int(path.stem)] = {'file': self.name(path), 'offset': 0, 'size': path.stat().st_size}
        self._readers.clear()

    def name(self, path): return path.relative_to(self.out).as_posix()

    def sizes(self, clips, lost):
        """The sounds that lie loose in the archives, by gun or shoe, with the exact size their bank states. The archives keep each group together."""
        groups = {}
        for clip in clips.values():
            for event in {event for side in ('first', 'third') for event, _ in clip[side]}:
                group = re.sub(r'_[^_]+$', '', event.replace('_Normal', '')) if clip['place'][0] == 'movement' else group_of(clip)
                groups.setdefault(re.sub(r'[^A-Za-z0-9]+', '-', group), {}).update(self.homes.get(wwise.name_id(event), {}))
        return {name: {'all': {str(sound): size for sound, size in sorted(row.items())}, 'take': [str(sound) for sound in sorted(row) if sound in lost]} for name, row in sorted(groups.items()) if lost & row.keys()}

    def _keep_row_head(self, tree, looped):
        """Prevents a Wwise sequence container ('row') from silently falling back to step 1+ (e.g. shared body-collapse foley)
        when step 0 (e.g. an agent's localized spoken death effort) has unreadable media."""
        kind, item = tree
        if kind == 'sound': return tree
        parts = [self._keep_row_head(part, looped) for part in item['parts']]
        if kind == 'row' and len(parts) > 1:
            head = parts[0]
            head_ready, head_lost = False, False
            for choice in range(wwise.variants(head)):
                row = [layer for layer in wwise.play(head, choice) if layer['plugin'] in (VORBIS, PCM) and (looped is None or (layer['loop'] == ENDLESS) == looped)]
                if not row: continue
                if any(layer['media'] not in self.places for layer in row): head_lost = True
                else: head_ready = True; break
            if head_lost and not head_ready: parts = [head]
        return (kind, {**item, 'parts': parts})

    def layers(self, parts, state, most=VARIANTS, looped=None):
        """[one list of layers for each variant], or the reason there is none. A variant that lacks a recorded sound is passed over. looped: only the
        sounds that go on until they are stopped (True), or only the others (False)."""
        reader = self._readers.get(state)
        if reader is None: reader = self._readers[state] = wwise.Event([self._merged], {VIEW: state, HIT_ROLE: SHOOTER if state == FIRST else OBSERVER}, NEARBY)
        trees = []
        for event, seconds in parts:
            eid = wwise.name_id(event)
            if reader.find(eid)[0] != wwise.EVENT: return f'{event} is in no readable sound bank.', set()
            trees += [(seconds + delay, gain, cents, self._keep_row_head(tree, looped)) for delay, gain, cents, tree in reader.trees(eid)]
        if not trees: return None, set()
        made, lost = [], set()
        for choice in range(max(wwise.variants(tree) for *_, tree in trees)):
            row = [layer for delay, gain, cents, tree in trees for layer in wwise.play(tree, choice, gain, cents, delay) if layer['plugin'] in (VORBIS, PCM) and (looped is None or (layer['loop'] == ENDLESS) == looped)]
            gone = {layer['media'] for layer in row if layer['media'] not in self.places}; lost |= gone
            if row and not gone and len(made) < most: made.append([{'sound': str(layer['media']), 'gain': layer['gain'], 'delay': max(0.0, layer['delay']), 'cents': layer['cents']} for layer in row])
        return ('The rest of its recorded sound is not readable without a key.' if lost and not made else made or None), lost


def plan(clips, media):
    """The clips that can be made: {name: [layers of each variant]}, the reasons for the others and the recorded sounds they lack."""
    ready, problems, lost = {}, {}, set()
    for name, clip in clips.items():
        for side, state in (('first', FIRST), ('third', THIRD)):
            made, gone = media.layers(clip[side], state, clip.get('most') or (STEP_VARIANTS if clip['place'][0] == 'movement' else VARIANTS), clip.get('looped')) if clip[side] else (None, set()); lost |= gone
            # Sounds that go on are not one clip: each has its own length, so each repeats by itself.
            # Its silent end is part of its length: without it every round would begin too early.
            if clip.get('looped') and isinstance(made, list): made = [[{**layer, 'delay': 0.0, 'loop': True}] for layer in made[0][:MAX_LOOPS]]
            # What waits long before it plays is a short clip and the time it begins at, not a clip that is silent for most of a minute.
            if clip.get('late') and isinstance(made, list):
                wait = min(layer['delay'] for row in made for layer in row); clip['after_ms'] = round(wait * 1000)
                made = [[{**layer, 'delay': round(layer['delay'] - wait, 6)} for layer in row] for row in made]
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


def render_job(ready, media, same=None):
    same = shared(ready) if same is None else same
    rows = [{'name': f'{name}-{n}', 'layers': layers} for name, made in ready.items() for n, layers in enumerate(made) if same[f'{name}-{n}'] == f'{name}-{n}']
    used = {layer['sound'] for row in rows for layer in row['layers']}
    return {'schema': 'sound-render-job/1', 'sounds': {sound: media.places[int(sound)] for sound in sorted(used, key=int)}, 'clips': rows}


def asked_for(clip):
    """What a clip was asked for by: the path of an effect, the level of a skin, or the event of a voice line."""
    return clip['place'][3] if clip['place'][0] == 'weapons' else clip['place'][1]


def over_budget(clips, ready, results, most=MAX_EXTRA_BYTES, first=(), same=None):
    """The names of the clips of effects and skins beyond the size a set may have. The spike and kills are few and always in it. What the open match uses comes
    next, then shots, effects and voice lines in the order of the list."""
    order = {'weapons': 0, 'effects': 1, 'lines': 2}
    size = {row['Clip']: row.get('Channels', 0) * row.get('Frames', 0) * 4 for row in results if 'Error' not in row}; same = shared(ready) if same is None else same; used, counted, out = 0, set(), set()
    for name in sorted((name for name, clip in clips.items() if 'most' in clip), key=lambda name: (-1,) if clips[name]['place'][0] in ('spike', 'kills') else (asked_for(clips[name]) not in first, order[clips[name]['place'][0]])):
        own = {same[f'{name}-{side}-{n}'] for side in ('first', 'third') for n in range(len(ready.get(f'{name}-{side}', [])))} - counted; more = sum(size.get(label, 0) for label in own)
        if used + more > most: out.add(name)
        else: used += more; counted |= own
    return out


def catalog(clips, ready, results, source, same=None):
    """The app's list. A clip that could not be rendered is left out; a sound without any clip is not in the list at all."""
    good = {row['Clip'] for row in results if 'Error' not in row}; same = shared(ready) if same is None else same; found = {'schema': CATALOG, 'sample_rate': 48000, 'weapons': {}, 'movement': {}, 'provenance': source}
    for name, clip in clips.items():
        sides = {side: [f'clips/{same[clip_]}.wav' for clip_ in (f'{name}-{side}-{n}' for n in range(len(ready.get(f'{name}-{side}', [])))) if same[clip_] in good] for side in ('first', 'third')}
        if not any(sides.values()): continue
        at = found
        for step in clip['place']: at = at.setdefault(step, {})
        at |= {**sides, 'gain': LEVEL, 'events': sorted({event for side in ('first', 'third') for event, _ in clip[side]}), **({'after_ms': clip['after_ms']} if 'after_ms' in clip else {}), **({'audience': clip['audience']} if 'audience' in clip else {})}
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


def make(run, folder, library, tool, version, key=None, opener=with_key, wanted=None):
    """Everything from the game to the finished folder of clips. Returns the manifest, or raises SystemExit with the reason."""
    from prepare_characters import move_aside
    server = None
    prev_native = run.native
    if run.native is mk_common.run_native and os.name == 'nt' and os.environ.get('MVM_USE_PS_GUARD') != '1':
        server = mk_common.PersistentNativeServer(tool, run.out)
        def _server_native(exe, arguments, minutes=60):
            nonlocal server
            if server is None:
                return prev_native(exe, arguments, minutes)
            job_path, out_dir = arguments[0], arguments[1]
            try:
                return server.request({'job': plain_path(job_path), 'out': plain_path(out_dir)}, timeout_minutes=minutes)
            except RuntimeError as exc:
                log(f'persistent SoundAssetExport server unavailable ({exc}); falling back to one-shot mode')
                server.close()
                server = None
                return prev_native(exe, arguments, minutes)
        run.native = _server_native
    try:
        return _make_inner(run, folder, library, tool, version, key=key, opener=opener, wanted=wanted, server_ref=lambda: server)
    finally:
        run.native = prev_native
        if server is not None:
            server.close()


def _make_inner(run, folder, library, tool, version, key=None, opener=with_key, wanted=None, server_ref=None):
    from prepare_characters import move_aside
    progress('Reading which sounds the guns use')
    run.need(tool, run.job(folder / 'events.job.json', events_job()), folder / 'events', "The game's effects could not be read")
    effects = Effects(read_json(folder / 'events' / 'events.json')['Packages']); clips, missing = wanted_clips(effects); notes, rest = [], None
    if wanted:
        progress('Reading which sounds the recorded effects use'); more, tried = None, set()
        # Only the packages that were asked for count here, so that every one that cannot be read has its reason. What they are made from follows.
        for number in range(1, MAX_PARENTS + 1):
            job = extra_jobs(wanted, more, tried)
            if not job: break
            tried |= set(job['paths'])
            name = f'effects-{number}'
            if problem := run.export(tool, run.job(folder / f'{name}.job.json', job), folder / name):
                # That none of the packages exists is an answer. A read that failed is not: the effects would look silent for good, so the run ends and can be repeated.
                answer = folder / name / 'events.json'; rows = read_json(answer).get('Packages') if answer.is_file() else None
                if not rows or not all('Error' in row for row in rows): raise SystemExit(f'The recorded effects could not be read: {problem}')
                notes.append(problem); break
            read = Effects(read_json(folder / name / 'events.json')['Packages']).packages
            effects.packages |= read; more = effects
        extra, gone, rest = wanted_extra(wanted, effects); clips |= extra; missing += gone; rest['unfound'] = {}
        if wanted.get('scene'):
            progress('Looking up the sounds of the spike and of kills'); scene, tried = Effects([]), set()
            for number in range(1, SCENE_ROUNDS + 1):
                job = scene_job(wanted, scene, tried)
                if not job: break
                tried |= set(job['paths']); name = f'scene-{number}'; problem = run.export(tool, run.job(folder / f'{name}.job.json', job), folder / name); answer = folder / name / 'events.json'; rows = read_json(answer).get('Packages') if answer.is_file() else None
                if problem and (not rows or not all('Error' in row for row in rows)): raise SystemExit(f'The sounds of the spike and of kills could not be looked up: {problem}')
                read = Effects(rows or []); scene.packages |= read.packages; scene.failed |= read.failed
            extra, rest['unfound'], same = scene_clips(wanted, scene); clips |= extra
            for level in same: rest['plain'].setdefault((gun_of(package(level)), level), []).append('kill')
        clips |= line_clips(wanted)
    events = sorted({event for clip in clips.values() for side in ('first', 'third') for event, _ in clip[side]})
    if not events: raise SystemExit("The installed game's effects name no gun sounds this tool knows how to read.")

    progress('Reading the sound banks of the installed game')
    if problem := run.export(tool, run.job(folder / 'banks.job.json', {'schema': 'sound-source-job/1', 'events': events, 'banks': ['Init']}), folder / 'banks'): notes.append(problem)
    folders = [folder / 'banks']; media = Media(run.out, folders); ready, problems, lost = plan(clips, media)
    starts = {str(sound): media.starts[sound] for sound in sorted(lost) if sound in media.starts}
    sizes = media.sizes(clips, lost - media.starts.keys())
    if starts or sizes:
        if problem := run.export(tool, run.job(folder / 'rest.job.json', {'schema': 'sound-source-job/1', 'starts': starts, 'sizes': sizes, **({'entries': media.name(places)} if (places := folder / 'banks' / 'entries.json').is_file() else {})}), folder / 'rest'): notes.append(problem)
        folders.append(folder / 'rest'); media.add_folder(folder / 'rest'); ready, problems, lost = plan(clips, media)
    if key and (problems or lost):
        progress('Opening the missing sounds with your archive key')
        # First the banks of the events that were not found, then the recorded sounds those banks name.
        for step in ('key-banks', 'key-sounds'):
            files = sorted({f'{event}.bnk' for clip in clips.values() for side in ('first', 'third') for event, _ in clip[side] if media._merged.items.get(wwise.name_id(event), (None, None))[0] is None}) if step == 'key-banks' else [f'{sound}.wem' for sound in sorted(lost)]
            if not files: continue
            if not (folder / step / 'finished').is_file():
                active_server = server_ref() if server_ref is not None else None
                if active_server is not None and active_server.alive: active_server.close()
                move_aside(folder / step); code, said = opener(tool, [run.job(folder / f'{step}.job.json', {'schema': 'sound-source-job/1', 'files': files}), folder / step, run.out], key)
                if code == 0: (folder / step / 'finished').write_text('', encoding='ascii')
                else: notes.append(next((line.strip() for line in reversed(said) if line.strip()), 'The archive key opened nothing.')[:300]); break
            folders.append(folder / step); media.add_folder(folder / step); ready, problems, lost = plan(clips, media)
    if not ready: raise SystemExit('No gun sound could be read from the installed game: ' + (notes or [*problems.values(), 'nothing was found'])[0])

    progress('Making the gun sounds')
    same_clips = shared(ready)
    run.need(tool, run.job(folder / 'render.job.json', render_job(ready, media, same=same_clips)), folder / 'render', 'The gun sounds could not be made')
    rows = read_json(folder / 'render' / 'export-results.json')['Items']; failed = {row['Clip']: row['Error'] for row in rows if 'Error' in row}; failed |= {label: failed[made] for label, made in same_clips.items() if made in failed}
    failed_by_clip = {}
    for label, error in failed.items():
        base, sep, _ = label.rpartition('-')
        if sep and (base.endswith('-first') or base.endswith('-third')): failed_by_clip.setdefault(base.rpartition('-')[0], error)
    source = {'game_version': version, 'method': 'bank levels, delays and variants; listener close by; distance, direction and the choice of variant are added by the app', 'with_key': bool(key) and any(name.name.startswith('key-') for name in folders)}
    full = over_budget(clips, ready, rows, first=frozenset((wanted or {}).get('first') or ())); problems |= {name: FULL for name in full}; listed = catalog({name: clip for name, clip in clips.items() if name not in full}, ready, rows, source, same=same_clips)
    said = set()
    for name, clip in clips.items():
        kind, what = clip['place'][0], clip['place'][1]
        if 'most' in clip:
            reason = problems.get(name) or failed_by_clip.get(name)
            if kind in ('lines', 'spike', 'kills'):
                if kind == 'lines' and what not in listed.get('lines', {}): rest['lacking'][what] = reason or NO_RECORDING
                elif kind != 'lines' and not any(what in listed.get(kind, {}) and step in listed[kind][what] for step in clip['place'][2:] or ('first',)): rest['unfound'][' '.join((kind.removesuffix('s') + ('' if kind == 'spike' else ' sound'), *clip['place'][1:]))] = reason or NO_RECORDING
                continue
            game = clip['place'][3] if kind == 'weapons' else what
            title = f"{clip['place'][4]} {package(game)[len(gun_folder(what)):].split('/')[0]}" if len(clip['place']) > 4 and kind == 'weapons' else game.rsplit('/', 1)[-1]
            if reason and (what, title) not in said: said.add((what, title)); missing.append({'gun': what if kind == 'weapons' else None, 'part': title, 'reason': reason})
            if reason and kind == 'effects' and what not in listed.get('effects', {}): rest['lacking'][what] = reason
            continue
        part = clip['place'][-1] if kind == 'weapons' and len(clip['place']) > 2 else 'shots' if kind == 'weapons' else f'hit {what}' if kind == 'hits' else ' '.join((what, *clip['place'][3:]))
        reason = problems.get(name) or failed_by_clip.get(name)
        if reason: missing.append({'gun': what if kind == 'weapons' else None, 'part': part, 'reason': reason})
    if rest:
        # An effect can name an event that plays no recorded sound at all. Everything that was asked for is answered.
        known = {*listed.get('effects', {}), *rest['silent'], *rest['lacking'], *(mode for gun in listed['weapons'].values() for mode in gun.get('modes', {}))}
        for game in wanted['effects']:
            if game not in known: rest['lacking'][game] = NO_RECORDING; missing.append({'gun': gun_of(package(game)), 'part': game.rsplit('/', 1)[-1], 'reason': NO_RECORDING})
        listed['silent'], listed['lacking'] = rest['silent'], dict(sorted(rest['lacking'].items()))
        if rest['unfound']: listed['unfound'] = rest['unfound']; missing += [{'gun': None, 'part': part, 'reason': reason} for part, reason in rest['unfound'].items()]
        lost_lines = [listed['lacking'][event] for event in wanted.get('lines') or [] if event in listed['lacking']]
        if lost_lines: missing.append({'gun': None, 'part': 'voice lines', 'reason': f"{len(lost_lines)} of {len(wanted['lines'])}. {max(set(lost_lines), key=lost_lines.count)}"})
        for (gun, level), actions in rest['plain'].items(): listed['weapons'].setdefault(gun, {}).setdefault('skins', {}).setdefault(level, {})['plain'] = actions
    if not listed['weapons']: raise SystemExit('No gun sound could be made: ' + next(iter(failed.values()), 'nothing was found'))
    move_aside(library); library.mkdir(parents=True); (library / 'clips').mkdir()
    write_json(library / 'catalog.json', listed)
    used = {clip for clip in re.findall(r'clips/[A-Za-z0-9_\-]+\.wav', json.dumps(listed))}
    from prepare_characters import link
    for path in sorted((folder / 'render' / 'clips').glob('*.wav')):
        if f'clips/{path.name}' in used: link(path, library / 'clips' / path.name)
    file_paths = [path for path in sorted(library.rglob('*')) if path.is_file()]
    def _file_entry(path): return {'path': path.relative_to(library).as_posix(), 'bytes': path.stat().st_size, 'sha256': sha256(path)}
    if len(file_paths) >= 8:
        with ThreadPoolExecutor(max_workers=_io_workers(len(file_paths))) as pool: files = list(pool.map(_file_entry, file_paths))
    else: files = [_file_entry(path) for path in file_paths]
    manifest = {'schema': SCHEMA, 'game_version': version, 'made': sorted(gun for gun, row in listed['weapons'].items() if row.get('first') or row.get('third')), 'left_out': missing, 'events': events, 'notes': notes, 'files': files, 'kit': KIT, 'wanted': wanted, 'full': sorted({asked_for(clips[name]) for name in full}), 'effects': sorted(listed.get('effects', {})),
                'scope': 'Shots, reloads, drawn guns, footsteps and hits' + (', and the sounds of the recorded effects and skins that were asked for: abilities, the spike, kills and voice lines. No music.' if wanted else ' of the default guns. No skins, abilities or music.')}
    write_json(library / 'sounds-manifest.json', manifest)
    log(json.dumps({'guns': len(manifest['made']), 'clips': len(files) - 1, 'left_out': len(missing), 'bytes': sum(row['bytes'] for row in files)}))
    return manifest


def main(argv=None):
    from prepare_characters import Run, game_version, tool
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--out', required=True); parser.add_argument('--pack', required=True); parser.add_argument('--build-scan', required=True); parser.add_argument('--wanted'); parser.add_argument('--archive-key-from-input', action='store_true')
    args = parser.parse_args(argv); key = None
    if args.archive_key_from_input:
        key = sys.stdin.readline().strip()
        if not re.fullmatch(r'(0[xX])?[0-9A-Fa-f]{64}', key): raise SystemExit('The archive key must be 64 hexadecimal digits.')
    try: wanted = wanted_list(args.wanted); run = Run(args.out); make(run, run.out, long_path(args.pack), tool('MVM_SOUND_EXPORT'), game_version(args.build_scan), key, wanted=wanted)
    except Stopped as stop: print(stop, file=sys.stderr, flush=True); return 75
    except (ValueError, OSError) as error: raise SystemExit(plain_path(error))
    return 0


if __name__ == '__main__':
    sys.exit(main())
