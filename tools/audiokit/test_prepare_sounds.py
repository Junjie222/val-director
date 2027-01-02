"""CPU checks for the sound preparation with a hand-built sound bank and a stand-in for the exporter. They read no game files."""
import io, json, struct, tempfile, unittest
from pathlib import Path
from unittest import mock

import prepare_sounds as kit
import wwise_bank as wwise

VERSION, KEY = '++Ares-Core+release-13.11', '0x' + 'Ab' * 32
pack = lambda layout, *values: struct.pack('<' + layout, *values)


def props(values): return pack('B', len(values)) + bytes(values) + b''.join(pack('f', v) if key != wwise.ACTION_DELAY else pack('i', v) for key, v in values.items())
def node(parent=0, curves=(), out=0, **values):
    """The settings every playing object has, without effects, position or states."""
    own = {getattr(wwise, key.upper()): value for key, value in values.items()}
    driven = pack('H', len(curves)) + b''.join(pack('IBB', parameter, 0, 0) + bytes([target]) + pack('IBH', 1, scaling, len(points)) + b''.join(pack('ffI', x, y, 4) for x, y in points) for parameter, target, scaling, points in curves)
    return bytes([0, 0, 0, 0, 0]) + pack('IIB', out, parent, 0) + props(own) + b'\0' + b'\0' + b'\0' + pack('I', 0) + bytes(6) + b'\0' + b'\0' + driven
def sound(media, stream=0, plugin=kit.VORBIS, size=4, **more): return wwise.SOUND, pack('IBIIB', plugin, stream, media, size, 0) + node(**more)
def random(children, sequence=False, **more): return wwise.RANDOM, node(**more) + pack('HHH', 1, 0, 0) + bytes(12) + pack('H', 0) + bytes([0, 0, 1 if sequence else 0, 0]) + pack('I', len(children)) + b''.join(pack('I', c) for c in children) + pack('H', len(children)) + b''.join(pack('Ii', c, 50) for c in children)
def switch(cases, default, group=kit.VIEW, **more):
    children = [c for row in cases.values() for c in row]
    return wwise.SWITCH, node(**more) + pack('BIIB', 0, group, default, 0) + pack('I', len(children)) + b''.join(pack('I', c) for c in children) + pack('I', len(cases)) + b''.join(pack('II', value, len(row)) + b''.join(pack('I', c) for c in row) for value, row in cases.items()) + pack('I', 0)
def action(target, delay=0): return wwise.ACTION, pack('HIB', 0x0403, target, 0) + props({wwise.ACTION_DELAY: delay} if delay else {}) + b'\0' + b'\0' + pack('I', 0)
def channel(parent=0, **levels): return wwise.BUS, pack('I', parent) + (b'' if parent else bytes(4)) + props({getattr(wwise, key.upper()): value for key, value in levels.items()}) + bytes(30)
def event(*actions): return wwise.EVENT, bytes([len(actions)]) + b''.join(pack('I', a) for a in actions)


def bank(items, media=(), version=145):
    """items: {id: (type, body)}; media: {id: bytes}."""
    media = dict(media); index, data = b'', b''
    for key, value in media.items(): index += pack('III', key, len(data), len(value)); data += value
    objects = pack('I', len(items)) + b''.join(pack('BII', kind, len(body) + 4, key) + body for key, (kind, body) in items.items())
    return b''.join(name + pack('I', len(body)) + body for name, body in ((b'BKHD', pack('II', version, 99) + bytes(8)), (b'DIDX', index), (b'DATA', data), (b'HIRC', objects)))


def shots():
    """One gun shot: a switch for the view, a random choice of three, and a second layer 20 ms later. Another event with a streamed sound."""
    one, two = wwise.name_id('Play_Shot'), wwise.name_id('Play_Streamed')
    return {1: sound(101), 2: sound(102, volume=-6.0), 3: sound(103), 4: random([1, 2, 3], volume=6.0), 5: sound(104), 6: switch({kit.FIRST: [4], kit.THIRD: [5]}, kit.THIRD, parent=7), 7: (wwise.MIXER, node(pitch=100.0) + pack('I', 0)),
            8: sound(105), 9: action(6), 10: action(8, 20), one: event(9, 10), 11: sound(201, stream=1), 12: action(11), two: event(12)}


def steps():
    """Shoes and clothes whose sounds are not in their bank: only their exact sizes are."""
    ids = {name: wwise.name_id(name) for name in ('Play_Shoe_Run', 'Play_Shoe_Jump', 'Play_Mvt_Cloth_Run')}
    return {81: sound(301, size=5001), 82: sound(302, size=5002), 83: random([81, 82]), 84: action(83), ids['Play_Shoe_Run']: event(84), 85: sound(303, size=5003), 86: action(85), ids['Play_Shoe_Jump']: event(86), 87: sound(304, size=5004), 88: action(87), ids['Play_Mvt_Cloth_Run']: event(88)}


class BankTests(unittest.TestCase):
    def test_views_choices_levels_and_delays(self):
        read = wwise.Bank(bank(shots(), {101: b'aaaa'})); reader = wwise.Event([read], {kit.VIEW: kit.FIRST}, kit.NEARBY); trees = reader.trees(wwise.name_id('play_SHOT'))
        self.assertEqual([wwise.variants(tree) for *_, tree in trees], [3, 1]); self.assertEqual([round(row[0], 3) for row in trees], [0, .02])
        rows = [[(layer['media'], round(layer['gain'], 3), layer['cents']) for _, gain, cents, tree in trees for layer in wwise.play(tree, n, gain, cents)] for n in range(3)]
        self.assertEqual(rows[0], [(101, 1.995, 100), (105, 1, 0)]); self.assertEqual(rows[1][0], (102, 1, 100)); self.assertEqual(rows[2][0][0], 103)
        other = wwise.Event([read], {kit.VIEW: kit.THIRD}).trees(wwise.name_id('Play_Shot')); self.assertEqual(wwise.play(other[0][3], 0)[0]['media'], 104)

    def test_a_curve_can_mute_a_layer_at_the_place_of_the_listener(self):
        far = {1: sound(101, curves=[(171483834, wwise.VOLUME, 2, [(0, -1), (2000, -1), (3000, 0)])]), 2: action(1), 3: event(2)}; read = wwise.Bank(bank(far))
        self.assertEqual(wwise.Event([read], {}, kit.NEARBY).trees(3), []); self.assertEqual(len(wwise.Event([read], {}, {171483834: 5000.0}).trees(3)), 1)

    def test_the_mixer_levels_of_the_nearest_channel_are_applied(self):
        guns = wwise.Bank(bank({1: sound(101), 2: sound(102, out=52), 3: random([1, 2]), 4: (wwise.MIXER, node(out=51) + pack('I', 0)), 5: random([3], parent=4), 6: action(5), 7: event(6)}))
        init = wwise.Bank(bank({50: channel(bus_volume=-6.0), 51: channel(50, volume=-6.0, bus_volume=-8.0), 52: channel(50, make_up=6.0), 53: (wwise.SIDE_BUS, channel(50)[1])}))
        gains = lambda banks: [round(wwise.play(tree, n, gain)[0]['gain'], 3) for _, gain, _, tree in wwise.Event(banks).trees(7) for n in ((0, 1))]
        self.assertEqual(gains([guns, init]), [.1, 1.0]); self.assertEqual(gains([guns]), [1, 1])

    def test_other_formats_and_damaged_banks_are_refused(self):
        whole = bank(shots())
        for data in (bank(shots(), version=150), b'', b'RIFF' + bytes(40), whole[:-3], bank({1: (wwise.SOUND, sound(1)[1] + b'\0')}), bank({1: (wwise.SOUND, sound(1)[1][:-4])})):
            with self.assertRaises(wwise.BankError): wwise.Bank(data)

    def test_a_loop_in_the_bank_ends(self):
        read = wwise.Bank(bank({1: random([2]), 2: random([1]), 3: action(1), 4: event(3)})); self.assertEqual(wwise.Event([read]).trees(4), [])


def fx(path, *events, parent=None, marks=()): return {'Path': path, 'Parent': parent, 'Events': [{'Object': o, 'Type': t, 'Event': e} for o, t, e in events], 'Marks': [{'Object': o, 'Seconds': s} for o, s in marks]}


def agent(name, **lists): return {'Path': f'{kit.AGENTS_ROOT}{name}/{name}_PC.uasset', 'Parent': None, 'Marks': [], 'Events': [{'Object': 'Steps', 'Type': 'Footsteps_C', 'Property': f'Properties.{kind}Events[{n}].ObjectName', 'Event': event} for kind, events in lists.items() for n, event in enumerate(events)]}


HIT = {'Path': kit.AGENTS_ROOT + kit.HIT_CLASS, 'Parent': None, 'Marks': [], 'Events': [{'Object': 'Default', 'Type': 'C', 'Property': f'Properties.{field}.ObjectName', 'Event': event} for field, event in (('HitConfirmEvent', 'Play_Shot'), ('HitConfirmHeadshotEvent', 'Play_Shoe_Jump'), ('Other', 'Play_Wrong'))]}
AK, FIRING = kit.GUNS_ROOT + 'Rifles/AK/', 'Comp_FXC_Gun_Firing_Audio_C'
PACKAGES = [
    fx(AK + 'FXC_AK_Fire.uasset', ('Hit', 'Comp_Other_C', 'Play_Impact'), ('Audio', FIRING, 'Play_Shot')),
    fx(AK + 'S0/1P/Anims/FP_Core_AK_S0_Reload_Montage.uasset', ('Notify_1', 'AnimNotify_AkEvent', 'Play_Shot'), ('Notify_0', 'AnimNotify_AkEvent', 'Play_Shot'), marks=[('Notify_0', .25), ('Notify_1', 1.5), ('Other', 2)]),
    fx(AK + 'S0/1P/Anims/FP_Core_AK_S0_EquipFast_Montage.uasset', ('Notify_0', 'AnimNotify_AkEvent', 'Play_Wrong'), marks=[('Notify_0', .1)]),
    fx(kit.GUNS_ROOT + 'Rifles/BattleRifle/FXC_BattleRifle_Fire.uasset', ('Audio', FIRING, 'Play_Streamed')),
    fx(kit.GUNS_ROOT + 'SniperRifles/Boltsniper/FXC_BoltSniper_Fire.uasset', ('Audio', FIRING, 'Play_Shot')),
    fx(kit.GUNS_ROOT + 'SniperRifles/Boltsniper/FXC_BoltSniper_FireZoomed.uasset', parent='/Game/Equippables/Guns/SniperRifles/Boltsniper/FXC_BoltSniper_Fire.FXC_BoltSniper_Fire_C'),
    fx(kit.GUNS_ROOT + 'Rifles/Burst/FXC_Burst_Automatic_Fire.uasset', ('Audio', FIRING, 'Play_Nowhere')),
    agent('TrainingBot', RunFootstep=['Play_Shot'], JumpTakeOff=['Play_Shoe_Jump']), agent('Made', RunFootstep=['Play_Shoe_Run', 'Play_Mvt_Cloth_Run'], AltRunFootstep=['Play_Wrong']), agent('Second', RunFootstep=['Play_Shoe_Run', 'Play_Nowhere']),
    {'Path': kit.AGENTS_ROOT + 'Third/Third_PC.uasset', 'Error': 'damaged'}, fx(kit.AGENTS_ROOT + 'Made/Other_PC.uasset', ('Steps', 'C', 'Play_Shot')), HIT]


def part(path, *events, parent=None): return {'Path': path, 'Parent': parent, 'Marks': [], 'Events': [{'Object': o, 'Type': t, 'Property': p, 'Event': e} for o, t, p, e in events]}


CONTENT, SPELL, BASIC, LOOPED = 'ShooterGame/Content/', '/Game/Characters/Made/S0/Ability_Q/', 'Comp_FXC_AudioBasic_C', 'Comp_FXC_Audio_Loop_C'
START, STOP, SHINY = 'Properties.PlayEvent.ObjectName', 'Properties.StopEvent.ObjectName', '/Game/Equippables/Guns/Rifles/AK/Shiny/'
WISHES = {'schema': kit.WANTED, 'effects': [SPELL + name for name in ('FXC_Cast', 'FXC_Child', 'FXC_Field', 'FXC_Mark_Enemy', 'FXC_Quiet', 'FXC_Unknown')] + [SHINY + 'FXC_AK_Shiny_Fire', SHINY + 'FXC_AK_Shiny_Same'],
          'skins': [{'skin': SHINY + 'AK_Shiny_PrimaryAsset', 'level': f'{SHINY}Levels/AK_ShinyLv{n}_PrimaryAsset'} for n in (1, 3)] + [{'skin': '/Game/Equippables/Guns/Rifles/AK/Plain/AK_Plain_PrimaryAsset', 'level': '/Game/Equippables/Guns/Rifles/AK/Plain/AK_Plain_PrimaryAsset'}]}
EXTRA = [part(CONTENT + SPELL[6:] + 'FXC_Cast.uasset', ('Sound', BASIC, START, 'Play_Shot'), ('Finish', BASIC, 'Properties.PlayOnStop.ObjectName', 'Play_Shoe_Jump')),
         part(CONTENT + SPELL[6:] + 'FXC_Child.uasset', ('Sound', BASIC, START, 'Play_Shoe_Run'), parent=SPELL + 'FXC_Base.FXC_Base_C'),
         part(CONTENT + SPELL[6:] + 'FXC_Base.uasset', ('Sound', BASIC, START, 'Play_Shot'), ('More', BASIC, START, 'Play_Shoe_Jump')),
         part(CONTENT + SPELL[6:] + 'FXC_Field.uasset', ('Hum', LOOPED, 'Properties.StartEvent.ObjectName', 'Play_Hum'), ('Hum', LOOPED, STOP, 'Stop_Hum')),
         part(CONTENT + SPELL[6:] + 'FXC_Mark_Enemy.uasset', ('Sound', BASIC, START, 'Play_Shot')), part(CONTENT + SPELL[6:] + 'FXC_Quiet.uasset', ('Sound', BASIC, START, 'Play_Silence')),
         part(CONTENT + SHINY[6:] + 'FXC_AK_Shiny_Fire.uasset', ('Audio', FIRING, 'Properties.Shot.ObjectName', 'Play_Shiny')), part(CONTENT + SHINY[6:] + 'FXC_AK_Shiny_Same.uasset', parent='/Game/Equippables/Guns/Rifles/AK/FXC_AK_Fire.FXC_AK_Fire_C'),
         fx(CONTENT + SHINY[6:] + '1P/Anims/FP_Core_AK_ShinyLv2_Reload_Montage.uasset', ('Notify_0', 'Aud_AnimNotify_C', 'Play_Shiny'), marks=[('Notify_0', .5)])]
EXTRA += [part(CONTENT + SPELL[6:] + 'FXC_Empty.uasset', ('Sound', BASIC, START, 'Play_Empty'))]
def hum(): return {wwise.name_id('Play_Empty'): event(), 91: sound(401, loop=0), 92: action(91), wwise.name_id('Play_Hum'): event(92), 93: sound(402), 94: action(93), wwise.name_id('Play_Shiny'): event(94)}


def linked(game, links=(), imports=(), parent=None, events=()): return {**part(CONTENT + game[6:] + '.uasset', *events, parent=parent), 'Links': [{'Object': 'Default', 'Property': p, 'Package': target} for p, target in links], 'Imports': list(imports)}


BANNERS, LEVELS, WORN = '/Game/UI/InGame/KillBanner/', SHINY + 'Levels/AK_ShinyLv', '/Game/Equippables/Guns/Rifles/AK/Shiny/AK_Shiny_Skin'
SCENE = [linked(kit.SPIKE[0], parent=kit.SPIKE[1] + '.PlantedBomb_C'), linked(kit.SPIKE[1], imports=['Play_Beep_Made', 'Stop_Beep_Made', 'Play_Defuse_Made']),
         linked(kit.CHARGE, events=[(f'Sound{n}', BASIC, 'Properties.PlayOnStart.ObjectName', f'Play_Made_Stage_{n}') for n in (1, 5)]),
         linked(BANNERS + 'KillBannerData', events=[('Default', 'C', 'Properties.Sound.ObjectName', 'Play_Kill_Made')]),
         linked(SHINY + 'AK_Shiny_PrimaryAsset', [(f'Properties.Levels[{n}].ObjectPath', f'{LEVELS}{n + 1}_PrimaryAsset') for n in range(3)]),
         linked(LEVELS + '1_PrimaryAsset'), linked(LEVELS + '2_PrimaryAsset', [('Properties.SkinAttachment.ObjectPath', WORN)]), linked(LEVELS + '3_PrimaryAsset'),
         linked(WORN, parent=WORN + '_Base.AK_Shiny_Skin_Base_C'), linked(WORN + '_Base', [("Properties.KillBannerData.ObjectPath", BANNERS + 'Shiny/KillBannerData_Shiny')], parent='/Script/Made.Skin'),
         linked(BANNERS + 'Shiny/KillBannerData_Shiny', events=[('Default', 'C', f'Properties.Sounds[{n}].ObjectName', f'Play_Kill_Shiny_{n + 1}') for n in range(2)])]
def said():
    """One bank with an event for everything the scene and two voice lines name. Each plays a sound of its own."""
    names = ['Play_Beep_Made', 'Play_Made_Stage_1', 'Play_Made_Stage_5', 'Play_Kill_Made', 'Play_Kill_Shiny_1', 'Play_Kill_Shiny_2', 'Play_VO_Made_Hello', 'Play_VO_Made_AbilityQ']; items = {}
    for n, name in enumerate(names): items |= {500 + n: sound(600 + n), 520 + n: action(500 + n, {'Play_Made_Stage_1': 500, 'Play_Made_Stage_5': 42200}.get(name, 0)), wwise.name_id(name): event(520 + n)}
    return bank(items, {600 + n: b'said' for n in range(len(names))})


class PrepareTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(); self.addCleanup(folder.cleanup); self.root = Path(folder.name); self.calls = []; self.stop_at = self.fails = None; self.rest = True; self.broken = self.unfound = (); self.scene = SCENE
        import prepare_characters; self.characters = prepare_characters; self.said = []
        for target, name in ((kit, 'progress'), (kit, 'log')): patch = mock.patch.object(target, name, lambda *text: self.said.append(text)); patch.start(); self.addCleanup(patch.stop)
        self.banks = {'7.bnk': bank(shots(), {101: b'1111', 102: b'2222', 103: b'3333', 104: b'4444', 105: b'5555', 201: b'part'}), '8.bnk': bank(steps())}

    def native(self, tool, arguments, minutes):
        job, folder, out = map(Path, arguments); work = json.loads(job.read_text(encoding='utf-8')); self.calls.append(folder.name)
        if self.stop_at == folder.name: raise kit.Stopped('VALORANT was started.')
        folder.mkdir(parents=True); items = []
        if folder.name == self.fails: return 1, ['The mapping could not be read.', 'exit=1']
        if folder.name.startswith(('effects-', 'scene-')):
            every = {row['Path']: row for row in PACKAGES + EXTRA + self.scene}; paths = work['paths'] + [path for path in every if path.startswith(tuple(work.get('prefixes') or ['none'])) and kit.re.search(work['pattern'], path)]
            (folder / 'events.json').write_text(json.dumps({'Packages': [every.get(path, {'Path': path, 'Error': 'not found'}) for path in paths]}), encoding='utf-8')
            if not any(path in every for path in paths): return 1, ['exit=1']
        elif work['schema'] == 'sound-events-job/1': (folder / 'events.json').write_text(json.dumps({'Packages': PACKAGES}), encoding='utf-8')
        elif 'events' in work:
            (folder / 'banks').mkdir()
            for name, data in self.banks.items(): (folder / 'banks' / name).write_bytes(data)
        elif 'starts' in work:
            self.sizes = work['sizes']; place = work['starts']['201']; data = (out / place['file']).read_bytes()[place['offset']:place['offset'] + place['size']]; assert data == b'part'
            if not self.rest: return 1, ['made 0 of 1', 'exit=1']
            (folder / 'sounds').mkdir(); (folder / 'sounds' / '201.wem').write_bytes(b'partwhole')
            for sound_id in {'301', '302', '303', '304'} - set(self.unfound): (folder / 'sounds' / f'{sound_id}.wem').write_bytes(b'loose')
        else:
            (folder / 'clips').mkdir(); self.job = work
            for clip in work['clips']:
                for layer in clip['layers']: place = work['sounds'][layer['sound']]; assert len((out / place['file']).read_bytes()) >= place['offset'] + place['size']
                if clip['name'] in self.broken: items.append({'Clip': clip['name'], 'Error': 'The sound is damaged.'}); continue
                (folder / 'clips' / (clip['name'] + '.wav')).write_bytes(clip['name'].encode()); items.append({'Clip': clip['name'], 'Peak': .5, 'Channels': 2, 'Frames': 1000})
        (folder / 'export-results.json').write_text(json.dumps({'Items': items}), encoding='utf-8'); return 0, ['exit=0']

    def make(self, key=None, opener=None, wanted=None):
        run = self.characters.Run(self.root / 'work', self.native); manifest = kit.make(run, run.out, self.root / 'pack', 'tool', VERSION, key, opener or (lambda *_: self.fail('no key was given')), wanted=wanted)
        return manifest, json.loads((self.root / 'pack' / 'catalog.json').read_text(encoding='utf-8'))

    def test_a_whole_run(self):
        manifest, listed = self.make(); vandal = listed['weapons']['Vandal']
        self.assertEqual((listed['schema'], manifest['schema'], manifest['game_version'], manifest['made']), ('mvm-weapon-audio/1', 'mvm-sounds-1', VERSION, ['Operator', 'Vandal', 'Warden']))
        self.assertEqual((vandal['weapon_class'], vandal['first'], vandal['third']), ('/Game/Equippables/Guns/Rifles/AK/AssaultRifle_AK.AssaultRifle_AK_C', [f'clips/vandal-first-{n}.wav' for n in range(3)], ['clips/vandal-third-0.wav']))
        self.assertEqual(listed['movement']['footstep']['first'], vandal['first'])  # the usual steps are the same sound here, which is made once
        self.assertNotIn('jump_land', listed['movement'])
        self.assertNotIn('modes', listed['weapons']['Operator'])  # its zoomed shot has the same sound
        for row in manifest['files']: self.assertEqual((row['bytes'], row['sha256']), ((self.root / 'pack' / row['path']).stat().st_size, kit.sha256(self.root / 'pack' / row['path'])))
        self.assertEqual({row['path'] for row in manifest['files']}, {'catalog.json', *(clip for gun in listed['weapons'].values() for part in (gun, gun.get('reload', {})) for side in ('first', 'third') for clip in part.get(side, [])), *(clip for kind in listed['hits'].values() for clip in kind['first']), *(clip for kind in listed['movement'].values() for part in (kind, *kind.get('agents', {}).values()) for side in ('first', 'third') for clip in part[side])})

    def test_each_agent_has_its_own_steps_and_the_same_sound_is_made_once(self):
        manifest, listed = self.make(); own = listed['movement']['footstep']['agents']['Made']; clips = {clip['name']: [layer['sound'] for layer in clip['layers']] for clip in self.job['clips']}
        self.assertEqual(own['events'], ['Play_Mvt_Cloth_Run', 'Play_Shoe_Run']); self.assertEqual((own['first'], own['third']), (['clips/footstep-made-first-0.wav', 'clips/footstep-made-first-1.wav'],) * 2)
        self.assertEqual(clips['footstep-made-first-1'], ['304', '302']); self.assertNotIn('footstep-made-third-1', clips); self.assertNotIn('Wrong', str(self.job))
        self.assertEqual({row['part']: row['reason'] for row in manifest['left_out'] if row['gun'] is None}, {'footstep Second': kit.CLOTHES, 'jump_land': 'The game names no sound for it.'})
        self.assertEqual(clips['footstep-second-first-1'], ['302'])  # the shoe without the clothes

    def test_hits_are_heard_by_the_shooter_only(self):
        _, listed = self.make(); hits = listed['hits']; self.assertEqual({kind: (row['events'], row['third']) for kind, row in hits.items()}, {'body': (['Play_Shot'], []), 'headshot': (['Play_Shoe_Jump'], [])}); self.assertTrue(all(row['first'] for row in hits.values()))
        with mock.patch.dict(HIT, Error='damaged'): _, missing = kit.wanted_clips(kit.Effects(PACKAGES))
        self.assertEqual([row['part'] for row in missing if row['part'].startswith('hit')], ['hit body', 'hit headshot']); self.assertTrue(kit.re.search(kit.EFFECTS, HIT['Path']))

    def test_a_name_can_say_who_hears_it(self):
        heard = lambda event, name='FXC_X', kind=BASIC: kit.Effects([part(name + '.uasset', ('Sound', kind, START, event))]).heard(name + '.uasset'); both = lambda *sides: ({'start': dict(zip(('first', 'third'), sides))}, [])
        self.assertEqual(heard('Play_X_Cast'), both(['Play_X_Cast'], ['Play_X_Cast']))
        self.assertEqual(heard('Play_X_StartCaster'), ({'start': {'first': ['Play_X_StartCaster'], 'third': [], 'audience': 'self'}}, []))
        self.assertEqual(heard('Play_X', 'FXC_X_Audio_3P'), both([], ['Play_X']))
        self.assertEqual(heard('Play_X_Enemy'), ({'start': {'first': [], 'third': ['Play_X_Enemy'], 'audience': 'enemies'}}, []))
        self.assertEqual(heard('Play_X_Ally', 'FXC_HealAlly'), ({'start': {'first': ['Play_X_Ally'], 'third': ['Play_X_Ally'], 'audience': 'allies'}}, []))
        self.assertEqual(heard('Play_X', kind='Comp_FXC_AudioBasic_Alliance_C'), both(['Play_X'], ['Play_X']))
        self.assertEqual(heard('Play_Buff_Blind_Base', 'FXC_Guide_E_HawkFlash_Blinded', kind='Comp_FXC_Audio_RTPC_C'), ({'start': {'first': ['Play_Buff_Blind_Base'], 'third': [], 'audience': 'self'}}, []))
        self.assertEqual(heard('Play_Warn', 'FXC_Trap_EnemyDetected', kind='Comp_FXC_HUD_WarningMessage_C'), ({'start': {'first': ['Play_Warn'], 'third': [], 'audience': 'self'}}, []))
        self.assertEqual(heard('Play_X', kind='Comp_New_C'), ({}, [kit.UNKNOWN_PART]))
        # The effect's own class names the same sound once more: heard already, so nothing is missing. Another sound there still is.
        twice = lambda other: kit.Effects([part('FXC_X.uasset', ('Default', 'FXC_X_C', 'Properties.Grab.ObjectName', other), ('Sound', BASIC, START, 'Play_X'))]).heard('FXC_X.uasset')
        self.assertEqual(twice('Play_X'), both(['Play_X'], ['Play_X'])); self.assertEqual(twice('Play_X_B')[1], [kit.UNKNOWN_PART])

    def test_cause_b_sequence_switch_surfacetype_and_ares_audio(self):
        seq = kit.Effects([part('FXC_Seq.uasset',
            ('Seq', 'Comp_FXC_AudioBasic_Sequence_C', 'Properties.SequencerEvents[0].ObjectName', 'Play_Step_1'),
            ('Seq', 'Comp_FXC_AudioBasic_Sequence_C', 'Properties.SequencerEvents[1].ObjectName', 'Play_Step_2'),
            ('Seq', 'Comp_FXC_AudioBasic_Sequence_C', 'Properties.SequencerEvents[2].ObjectName', 'Play_Silence'))]).heard('FXC_Seq.uasset')
        self.assertEqual(seq, ({'start': {'first': ['Play_Step_1'], 'third': ['Play_Step_1']}}, []))
        surf = kit.Effects([part('FXC_Surf.uasset', ('S', 'Comp_FXC_AudioBasic_SurfaceType_Floor_C', 'Properties.PlayOnStart.ObjectName', 'Play_Slide'))]).heard('FXC_Surf.uasset')
        self.assertEqual(surf, ({'start': {'first': ['Play_Slide'], 'third': ['Play_Slide']}}, []))
        sw = kit.Effects([part('FXC_Sw.uasset', ('S', 'Comp_FXC_Audio_Switch_C', 'Properties.PlayOnStart.ObjectName', 'Play_Damage'))]).heard('FXC_Sw.uasset')
        self.assertEqual(sw, ({'start': {'first': ['Play_Damage'], 'third': ['Play_Damage']}}, []))
        ares = kit.Effects([part('FXC_Inspect.uasset', ('A', 'AresAudioComponent', 'Properties.AkAudioEvent.ObjectName', 'Play_Inspect_Music'))]).heard('FXC_Inspect.uasset')
        self.assertEqual(ares, ({'start': {'first': ['Play_Inspect_Music'], 'third': ['Play_Inspect_Music']}}, []))
        extra_field = kit.Effects([part('FXC_Foot.uasset',
            ('Default', 'FXC_Foot_C', 'Properties.AdditiveFootstepSounds[0].ObjectName', 'Play_Foot_Extra'),
            ('Sound', BASIC, START, 'Play_Cast'))]).heard('FXC_Foot.uasset')
        self.assertEqual(extra_field, ({'start': {'first': ['Play_Cast'], 'third': ['Play_Cast']}}, []))

    def test_sounds_of_the_native_part_and_of_the_effect_itself(self):
        def heard(*rows): return kit.Effects([part('FXC_X.uasset', *rows)]).heard('FXC_X.uasset')
        native = lambda field, event: ('Sound', 'EffectAudioComponent', f'Properties.{field}[0].AudioEvent.ObjectName', event); own = lambda which, event: ('Default__FXC_X_C', 'FXC_X_C', f"Properties['{which} Made Audio Event'].ObjectName", event)
        self.assertEqual(heard(native('AudioEvents', 'Play_X'), native('StopAudioEvents', 'Stop_X')), ({'start': {'first': ['Play_X'], 'third': ['Play_X']}}, []))
        self.assertEqual(heard(native('StopAudioEvents', 'Play_X_Tail')), ({'end': {'first': ['Play_X_Tail'], 'third': ['Play_X_Tail']}}, []))
        self.assertEqual(heard(own('Default', 'Play_Y'), own('Fast', 'Play_Y_F')), ({'start': {'first': ['Play_Y'], 'third': ['Play_Y']}}, []))

    def test_loose_sounds_are_asked_for_by_their_group_and_exact_size(self):
        self.make(); self.assertEqual(self.sizes.pop('hits')['take'], ['301', '302', '303', '304']); self.assertEqual(self.sizes, {'Play-Mvt-Cloth': {'all': {'301': 5001, '302': 5002, '303': 5003, '304': 5004}, 'take': ['301', '302', '303', '304']}, 'Play-Shoe': {'all': {'301': 5001, '302': 5002, '303': 5003, '304': 5004}, 'take': ['301', '302', '303', '304']}})

    def test_a_variant_that_lacks_a_sound_is_passed_over(self):
        self.unfound = ('301',); manifest, _ = self.make(); clips = {clip['name']: [layer['sound'] for layer in clip['layers']] for clip in self.job['clips']}
        self.assertEqual(clips['footstep-made-first-0'], ['304', '302']); self.assertNotIn('footstep-made-first-1', clips); self.assertNotIn('footstep Made', [row['part'] for row in manifest['left_out']])

    def test_clothes_without_their_shoe_are_not_a_step(self):
        self.unfound = ('301', '302', '303'); manifest, listed = self.make()
        self.assertNotIn('agents', listed['movement']['footstep']); self.assertNotIn('jump_launch', listed['movement']); self.assertIn('footstep Made', [row['part'] for row in manifest['left_out']])

    def test_sounds_of_an_animation_keep_their_times(self):
        self.make(); reload = next(clip for clip in self.job['clips'] if clip['name'] == 'vandal-reload-first-1')['layers']
        self.assertEqual([(layer['sound'], round(layer['delay'], 3)) for layer in reload], [('102', .25), ('105', .27), ('102', 1.5), ('105', 1.52)])

    def test_what_is_missing_is_named_with_its_reason(self):
        manifest, _ = self.make(); missing = {(row['gun'], row['part']): row['reason'] for row in manifest['left_out']}
        self.assertEqual(missing[('Bulldog', 'shots')], 'Play_Nowhere is in no readable sound bank.'); self.assertIn(('Vandal', 'equip'), missing); self.assertIn((None, 'jump_land'), missing); self.assertIn(('Ghost', 'shots'), missing); self.assertNotIn(('Vandal', 'reload'), missing)

    def test_a_streamed_sound_is_used_only_when_all_of_it_was_found(self):
        self.rest = False; manifest, listed = self.make()
        self.assertNotIn('Warden', listed['weapons']); self.assertIn({'gun': 'Warden', 'part': 'shots', 'reason': 'The rest of its recorded sound is not readable without a key.'}, manifest['left_out'])

    def test_a_clip_that_cannot_be_decoded_costs_only_itself(self):
        self.broken = ('vandal-first-1', 'warden-first-0', 'warden-third-0'); manifest, listed = self.make()
        self.assertEqual(listed['weapons']['Vandal']['first'], ['clips/vandal-first-0.wav', 'clips/vandal-first-2.wav']); self.assertNotIn('Warden', listed['weapons']); self.assertIn({'gun': 'Warden', 'part': 'shots', 'reason': 'The sound is damaged.'}, manifest['left_out'])

    def test_a_stopped_run_goes_on(self):
        self.stop_at = 'render'
        with self.assertRaises(kit.Stopped): self.make()
        self.assertFalse((self.root / 'pack').exists()); self.stop_at = None; before = list(self.calls); self.make(); self.assertEqual(self.calls[len(before):], ['render'])

    def test_a_bank_of_another_format_ends_in_one_sentence(self):
        self.banks = {'7.bnk': bank(shots(), version=150)}
        with self.assertRaises(SystemExit) as end: self.make()
        self.assertTrue(str(end.exception).startswith('No gun sound could be read from the installed game: '))

    def test_a_key_opens_what_is_missing_and_is_written_nowhere(self):
        self.rest = False; asked = []
        def opener(tool, arguments, key):
            job, folder, out = map(Path, arguments); files = json.loads(job.read_text(encoding='utf-8'))['files']; asked.append((files, key)); (folder / 'files').mkdir(parents=True)
            for name in files: (folder / 'files' / name).write_bytes(b'partwhole' if name.endswith('.wem') else bank({31: sound(311), 32: action(31), wwise.name_id('Play_Nowhere'): event(32)}, {311: b"mine"}))
            return 0, ['made']
        manifest, listed = self.make(KEY, opener)
        self.assertEqual([files for files, _ in asked], [['Play_Nowhere.bnk'], [f"{n}.wem" for n in (201, 301, 302, 303, 304)]]); self.assertEqual({key for _, key in asked}, {KEY})
        self.assertIn('Bulldog', listed['weapons']); self.assertIn('Warden', listed['weapons']); self.assertTrue(listed['provenance']['with_key'])
        for path in self.root.rglob('*'):
            if path.is_file(): self.assertNotIn(b'ababab', path.read_bytes().lower())
        self.assertNotIn('ababab', str(self.said).lower())

    def wish(self, **more):
        self.banks['9.bnk'] = bank(hum(), {401: b'hum', 402: b'shiny'}); return self.make(wanted={**WISHES, **more})

    def test_recorded_effects_get_the_sounds_they_name(self):
        manifest, listed = self.wish(); clips = {clip['name']: [layer['sound'] for layer in clip['layers']] for clip in self.job['clips']}; heard = lambda row, side='third': [clips[Path(name).stem] for name in row[side]]
        cast, child, field = (listed['effects'][SPELL + name] for name in ('FXC_Cast', 'FXC_Child', 'FXC_Field'))
        self.assertEqual((cast['events'], heard(cast), heard(cast['end'])), (['Play_Shot'], [['104', '105']], [['303']])); self.assertNotIn('loop', cast)
        self.assertEqual(child['events'], ['Play_Shoe_Jump', 'Play_Shoe_Run'])  # its own sound in the part it sets, and the other part of what it is made from
        self.assertEqual({clip['name'].split('-')[-3] for clip in self.job['clips'] if any(layer.get('loop') for layer in clip['layers'])}, {'loop'})  # only what repeats keeps its silent end
        self.assertEqual(heard(field['loop']), [['401']]); self.assertNotIn('third', field); self.assertNotIn('end', field)
        self.assertEqual((listed['silent'], sorted(listed['lacking'].values())), ([SPELL + 'FXC_Quiet'], ['The installed game has no readable effect of this name.']))
        self.assertEqual(listed['effects'][SPELL + 'FXC_Mark_Enemy']['audience'], 'enemies')
        self.assertEqual(listed['effects'][SPELL + 'FXC_Mark_Enemy']['first'], [])
        self.assertTrue(listed['effects'][SPELL + 'FXC_Mark_Enemy']['third'])
        self.assertEqual({row['part'] for row in manifest['left_out'] if row['part'].startswith('FXC_')}, {'FXC_Unknown'})
        self.assertEqual((manifest['wanted'], manifest['kit'], manifest['effects']), (WISHES, kit.KIT, sorted(SPELL + name for name in ('FXC_Cast', 'FXC_Child', 'FXC_Field', 'FXC_Mark_Enemy'))))

    def test_a_skin_has_its_own_shot_and_reload_and_says_what_is_the_plain_gun(self):
        _, listed = self.wish(); vandal = listed['weapons']['Vandal']; first, third = WISHES['skins'][0]['level'], WISHES['skins'][1]['level']
        self.assertEqual(vandal['modes'][SHINY + 'FXC_AK_Shiny_Fire']['events'], ['Play_Shiny']); self.assertEqual(vandal['modes'][SHINY + 'FXC_AK_Shiny_Same']['events'], ['Play_Shot']); self.assertEqual(vandal['events'], ['Play_Shot'])
        self.assertEqual(vandal['skins'][first], {'plain': ['reload', 'equip']}); self.assertEqual(vandal['skins'][third]['plain'], ['equip']); self.assertEqual(vandal['skins'][third]['reload']['events'], ['Play_Shiny'])
        self.assertEqual(vandal['skins'][WISHES['skins'][2]['level']], {'plain': ['reload', 'equip']})

    def test_a_set_that_is_too_large_leaves_out_and_names_the_rest(self):
        clips = {name: {'place': place, 'most': 1} for name, place in (('b', ('effects', '/Game/B')), ('a', ('effects', '/Game/A')), ('gun', ('weapons', 'Vandal', 'modes', '/Game/C')))}; clips['plain'] = {'place': ('weapons', 'Vandal')}
        ready = {f'{name}-first': [[{'sound': name}]] for name in clips}; rows = [{'Clip': f'{name}-0', 'Channels': 1, 'Frames': 25} for name in ready]
        self.assertEqual(kit.over_budget(clips, ready, rows, 200), {'a'}); self.assertEqual(kit.over_budget(clips, ready, rows, 300), set())
        self.assertEqual(kit.over_budget(clips, ready, rows, 200, {'/Game/A'}), {'b'}); self.assertEqual(kit.over_budget(clips, ready, rows, 100, {'/Game/A'}), {'b', 'gun'})  # the open match comes first
        with mock.patch.object(kit, 'over_budget', lambda clips, *_, **more: {name for name in clips if name.startswith('fx-fxc-field')}): manifest, listed = self.wish()
        self.assertEqual((listed['lacking'][SPELL + 'FXC_Field'], manifest['full']), (kit.FULL, [SPELL + 'FXC_Field'])); self.assertNotIn(SPELL + 'FXC_Field', listed['effects']); self.assertFalse(any('fx-fxc-field' in row['path'] for row in manifest['files']))

    def test_effects_that_could_not_be_read_end_the_run_and_it_can_be_repeated(self):
        for failing in ('effects-1', 'effects-2'):
            self.fails = failing
            with self.subTest(failing), self.assertRaises(SystemExit) as end: self.wish()
            self.assertTrue(str(end.exception).startswith('The recorded effects could not be read: ')); self.assertFalse((self.root / 'pack').exists())
        self.fails = None; _, listed = self.wish(); self.assertIn(SPELL + 'FXC_Cast', listed['effects'])

    def test_effects_the_game_does_not_have_are_an_answer(self):
        manifest, listed = self.wish(effects=[SPELL + 'FXC_Unknown'], skins=[]); self.assertEqual((list(listed['lacking']), listed['silent'], len(manifest['notes'])), ([SPELL + 'FXC_Unknown'], [], 1))

    def test_an_effect_whose_base_was_not_read_is_not_called_silent(self):
        quiet = part('A/FXC_X.uasset', parent='/Game/B/FXC_Base.FXC_Base_C'); self.assertEqual(kit.Effects([quiet]).heard('A/FXC_X.uasset'), ({}, [kit.NO_BASE]))
        self.assertEqual(kit.Effects([part('A/FXC_X.uasset', parent='/Script/Game.Effect')]).heard('A/FXC_X.uasset'), ({}, []))
        self.assertEqual(kit.Effects([quiet, part(CONTENT + 'B/FXC_Base.uasset')]).heard('A/FXC_X.uasset'), ({}, []))

    def test_an_event_without_a_recorded_sound_is_answered(self):
        manifest, listed = self.wish(effects=[SPELL + 'FXC_Empty', SPELL + 'FXC_Cast'], skins=[]); self.assertEqual((listed['lacking'], list(listed['effects']), listed['silent']), ({SPELL + 'FXC_Empty': kit.NO_RECORDING}, [SPELL + 'FXC_Cast'], []))
        self.assertIn({'gun': None, 'part': 'FXC_Empty', 'reason': kit.NO_RECORDING}, manifest['left_out'])

    def test_an_empty_list_makes_the_plain_set(self):
        manifest, listed = self.wish(effects=[], skins=[]); self.assertEqual((self.calls[:2], manifest['notes'], manifest['effects'], listed['silent']), (['events', 'banks'], [], [], [])); self.assertIn('Vandal', listed['weapons'])

    def test_a_list_of_wanted_sounds_holds_only_game_paths(self):
        path = self.root / 'list.json'; path.write_text(json.dumps({**WISHES, 'effects': WISHES['effects'] * 2}), encoding='utf-8'); read = kit.wanted_list(path)
        self.assertEqual(read['effects'], sorted(WISHES['effects'])); self.assertEqual(len(read['skins']), 3); self.assertIsNone(kit.wanted_list(None)); self.assertNotIn('first', read)
        with mock.patch.object(kit, 'MAX_EFFECTS', 2): path.write_text(json.dumps({**WISHES, 'first': WISHES['effects'][-1:]}), encoding='utf-8'); self.assertEqual(kit.wanted_list(path)['effects'], sorted((sorted(WISHES['effects'])[0], WISHES['effects'][-1])))
        for bad in ({'schema': 'other'}, {'effects': ['/Game/../x']}, {'effects': ['C:/x']}, {'effects': [5]}, {'skins': [{'skin': '/Game/A'}]}, {'skins': ['/Game/A']}, {'effects': None}, {'first': ['C:/x']}, {'first': 'x'}):
            path.write_text(json.dumps({**WISHES, **bad}), encoding='utf-8')
            with self.assertRaises(SystemExit): kit.wanted_list(path)

    def scenic(self, **more): self.banks['10.bnk'] = said(); return self.wish(scene=True, lines=['Play_VO_Made_Hello', 'Play_VO_Made_AbilityQ', 'Play_VO_Made_Gone'], **more)

    def test_voice_lines_are_followed_by_the_name_of_their_event(self):
        manifest, listed = self.scenic(); self.assertEqual(sorted(listed['lines']), ['Play_VO_Made_AbilityQ', 'Play_VO_Made_Hello']); hello = listed['lines']['Play_VO_Made_Hello']; self.assertEqual((len(hello['third']), hello['first']), (1, hello['third']))
        self.assertIn('no readable sound bank', listed['lacking']['Play_VO_Made_Gone']); self.assertTrue(next(row['reason'] for row in manifest['left_out'] if row['part'] == 'voice lines').startswith('1 of 3. ')); self.assertNotIn('Play_VO_Made_Gone', [row['part'] for row in manifest['left_out']])

    def test_the_spike_beats_and_charges_with_what_its_own_packages_name(self):
        _, listed = self.scenic(); self.assertEqual(listed['spike']['beep']['events'], ['Play_Beep_Made']); self.assertEqual({step: (row['events'], row['after_ms']) for step, row in listed['spike']['charge'].items()}, {'1': (['Play_Made_Stage_1'], 500), '5': (['Play_Made_Stage_5'], 42_200)}); self.assertNotIn('unfound', listed)

    def test_a_long_wait_is_a_time_and_not_silence(self):
        layer = lambda delay: {'sound': '1', 'gain': 1.0, 'delay': delay, 'cents': 0.0}
        media = mock.Mock(); media.layers.return_value = ([[layer(32.2), layer(34.7)]], set()); clips = {'step': {'place': ('spike', 'charge', '3'), 'first': [('Play_X', 0.0)], 'third': [], 'most': 1, 'late': True}}
        ready, problems, _ = kit.plan(clips, media)
        self.assertEqual((clips['step']['after_ms'], [row['delay'] for row in ready['step-first'][0]], problems), (32_200, [0.0, 2.5], {}))

    def test_a_kill_sounds_like_the_skin_at_its_level_and_its_number_in_the_round(self):
        _, listed = self.scenic(); kills = listed['kills']; low, high = (WISHES['skins'][n]['level'] for n in (0, 1))
        self.assertEqual({label: {n: row['events'][0] for n, row in numbers.items()} for label, numbers in kills.items()}, {'plain': {'0': 'Play_Kill_Made'}, high: {'1': 'Play_Kill_Shiny_1', '2': 'Play_Kill_Shiny_2'}})
        self.assertNotIn('third', [side for row in kills['plain'].values() for side in row if side == 'third' and row[side]]); self.assertIn('kill', listed['weapons']['Vandal']['skins'][low]['plain']); self.assertNotIn('kill', listed['weapons']['Vandal']['skins'][high]['plain'])

    def test_a_banner_names_the_kill_of_the_round_and_takes_the_rest_from_the_one_it_is_made_from(self):
        field = 'Properties.KillBannerData.Sound_{}_47_9B1F.ObjectName'.format
        rows = [linked(BANNERS + 'Base/KillBannerData_Base', events=[('D', 'C', field('OverKill'), 'Play_Sixth'), ('D', 'C', field('PentaKill'), 'Play_Fifth')], parent=BANNERS + 'Made_Parent.Made_Parent_C'),
                linked(BANNERS + 'Made_Parent', events=[('D', 'C', field('Appear'), 'Play_Appear'), ('D', 'C', field('Kill'), 'Play_First'), ('D', 'C', field('DoubleKill'), 'Play_Second'), ('D', 'C', field('PentaKill'), 'Play_Music')])]
        effects = kit.Effects(rows)
        self.assertEqual(kit.kills_of(effects, [BANNERS + 'Base/KillBannerData_Base']), {1: 'Play_First', 2: 'Play_Second', 5: 'Play_Fifth', 6: 'Play_Sixth'})

    def test_the_beat_is_the_beep_whose_longer_form_ends_the_count(self):
        self.assertEqual(kit.beat_of([('', 'Play_Made_Beep_Long'), ('', 'Play_Made_Beep')]), {0: 'Play_Made_Beep'}); self.assertEqual(kit.beat_of([('', 'Play_Beep_One')]), {0: 'Play_Beep_One'}); self.assertIn('Play_Beep_Other', kit.beat_of([('', 'Play_Beep_One'), ('', 'Play_Beep_Other')]))

    def test_what_the_packages_do_not_name_is_said_to_be_not_found(self):
        self.scene = [linked(kit.SPIKE[1], imports=['Play_Beep_One', 'Play_Beep_Other'])]; manifest, listed = self.scenic()
        self.assertEqual(listed['unfound'], {'spike beep': kit.SEVERAL + 'Play_Beep_One, Play_Beep_Other', 'spike charge': kit.NOT_FOUND, 'kill sound': kit.NOT_FOUND}); self.assertNotIn('spike', listed); self.assertNotIn('kills', listed)
        self.assertIn({'gun': None, 'part': 'kill sound', 'reason': kit.NOT_FOUND}, manifest['left_out']); self.scene = []; self.assertEqual(self.scenic(first=[])[1]['unfound']['spike beep'], kit.SEVERAL + 'Play_Beep_One, Play_Beep_Other')  # a finished part stays

    def test_a_scene_that_could_not_be_looked_up_ends_the_run(self):
        self.fails = 'scene-1'
        with self.assertRaises(SystemExit) as end: self.scenic()
        self.assertIn('could not be looked up', str(end.exception)); self.fails = None; self.assertIn('spike', self.scenic()[1])

    def test_one_event_is_chosen_only_when_the_game_says_which(self):
        self.assertEqual(kit.one_of([('', 'Play_A'), ('x', 'Play_A')]), {0: 'Play_A'}); self.assertEqual(kit.one_of([('', 'Play_S0_Kill_1'), ('', 'Play_S0_Kill_2')]), {1: 'Play_S0_Kill_1', 2: 'Play_S0_Kill_2'})
        self.assertEqual(kit.one_of([('P.S[0].O', 'Play_A'), ('P.S[1].O', 'Play_B')]), {1: 'Play_A', 2: 'Play_B'}); self.assertEqual(kit.one_of([]), kit.NOT_FOUND); self.assertEqual(kit.one_of([('', 'Play_A'), ('', 'Play_B')]), kit.SEVERAL + 'Play_A, Play_B')

    def test_voice_lines_come_after_everything_else_in_a_set_that_is_too_large(self):
        clips = {name: {'place': place, 'most': 1} for name, place in (('line', ('lines', 'Play_VO_A')), ('fx', ('effects', '/Game/A')), ('beep', ('spike', 'beep')), ('kill', ('kills', 'plain', '0')))}
        ready = {f'{name}-first': [[{'sound': name}]] for name in clips}; rows = [{'Clip': f'{name}-0', 'Channels': 1, 'Frames': 25} for name in ready]
        self.assertEqual(kit.over_budget(clips, ready, rows, 300), {'line'}); self.assertEqual(kit.over_budget(clips, ready, rows, 300, {'Play_VO_A'}), {'fx'})

    def test_the_names_of_voice_lines_are_checked(self):
        path = self.root / 'list.json'; path.write_text(json.dumps({**WISHES, 'lines': ['Play_B', 'Play_A', 'Play_A'], 'scene': True, 'first': ['Play_B']}), encoding='utf-8'); read = kit.wanted_list(path); self.assertEqual((read['lines'], read['scene'], read['first']), (['Play_A', 'Play_B'], True, ['Play_B']))
        with mock.patch.object(kit, 'MAX_LINES', 1): self.assertEqual(kit.wanted_list(path)['lines'], ['Play_B'])
        for bad in ({'lines': ['../x']}, {'lines': 'Play_A'}, {'lines': [5]}, {'scene': 'yes'}):
            path.write_text(json.dumps({**WISHES, **bad}), encoding='utf-8')
            with self.assertRaises(SystemExit): kit.wanted_list(path)

    def test_a_wrong_key_leaves_the_rest_and_says_so(self):
        manifest, listed = self.make(KEY, lambda *_: (2, ["REFUSED: This archive key does not open the installed game's sound archives."]))
        self.assertIn('Vandal', listed['weapons']); self.assertIn("does not open", manifest['notes'][-1]); self.assertFalse(listed['provenance']['with_key'])

    def test_what_is_not_a_key_is_refused_without_repeating_it(self):
        with mock.patch('sys.stdin', io.StringIO('my-secret\n')), self.assertRaises(SystemExit) as end: kit.main(['--out', str(self.root / 'x'), '--pack', str(self.root / 'y'), '--build-scan', 'z', '--archive-key-from-input'])
        self.assertNotIn('my-secret', str(end.exception)); self.assertFalse((self.root / 'x').exists())

    def test_the_key_goes_through_standard_input_only(self):
        tool = self.root / 'tool.py'; tool.write_text('import sys; key = sys.stdin.readline().strip(); print("got", key); print(*sys.argv[1:])', encoding='utf-8'); seen = []
        real = kit.subprocess.run
        def spy(command, **more): seen.append(command); return real([kit.sys.executable, *command], **more)
        with mock.patch.object(kit.mk_common, 'valorant_running', lambda: False), mock.patch.object(kit.subprocess, 'run', spy): code, lines = kit.with_key(tool, ['a', 'b'], KEY)
        self.assertEqual((code, lines[0]), (0, 'got (key)')); self.assertNotIn(KEY, ' '.join(seen[0]))

    def test_media_add_folder_matches_full_reload_and_effects_under_tracks_updates(self):
        b1, b2 = self.root / 'f1', self.root / 'f2'
        (b1 / 'banks').mkdir(parents=True); (b2 / 'sounds').mkdir(parents=True)
        (b1 / 'banks' / '7.bnk').write_bytes(self.banks['7.bnk'])
        (b1 / 'banks' / '8.bnk').write_bytes(self.banks['8.bnk'])
        (b2 / 'sounds' / '201.wem').write_bytes(b'partwhole')
        inc = kit.Media(self.root, [b1]); inc.add_folder(b2)
        full = kit.Media(self.root, [b1, b2])
        self.assertEqual((inc.places, inc.starts, inc.homes), (full.places, full.starts, full.homes))
        self.assertEqual(inc.layers([('Play_Shot', 0.0)], kit.FIRST), full.layers([('Play_Shot', 0.0)], kit.FIRST))
        self.assertEqual(inc.layers([('Play_Streamed', 0.0)], kit.FIRST), full.layers([('Play_Streamed', 0.0)], kit.FIRST))
        eff = kit.Effects(PACKAGES[:2])
        self.assertEqual(eff.under(AK, r'FXC_'), [AK + 'FXC_AK_Fire.uasset'])
        eff.packages |= {EXTRA[6]['Path']: EXTRA[6]}
        self.assertEqual(eff.under(AK, r'FXC_'), sorted([AK + 'FXC_AK_Fire.uasset', EXTRA[6]['Path']]))

    def test_hit_confirm_headshot_and_zero_default_switches(self):
        head_id, other_id = wwise.name_id('Play_Hit_Confirm_Head'), wwise.name_id('Play_Zero_Default')
        items = {
            1: sound(701), 2: sound(702),
            3: switch({kit.SHOOTER: [1], kit.OBSERVER: [2]}, 0, group=kit.HIT_ROLE),
            4: action(3), head_id: event(4),
            5: sound(703), 6: sound(704),
            7: switch({20: [6], 10: [5]}, 0, group=144088151),
            8: action(7), other_id: event(8),
        }
        folder = self.root / 'sw'; (folder / 'banks').mkdir(parents=True)
        (folder / 'banks' / '11.bnk').write_bytes(bank(items, {701: b'head', 702: b'obs', 703: b'ten', 704: b'twen'}))
        media = kit.Media(self.root, [folder])
        first_layers, _ = media.layers([('Play_Hit_Confirm_Head', 0.0)], kit.FIRST)
        third_layers, _ = media.layers([('Play_Hit_Confirm_Head', 0.0)], kit.THIRD)
        zero_layers, _ = media.layers([('Play_Zero_Default', 0.0)], kit.FIRST)
        self.assertEqual(first_layers[0][0]['sound'], '701')
        self.assertEqual(third_layers[0][0]['sound'], '702')
        self.assertEqual(zero_layers[0][0]['sound'], '703')

    def test_sequence_does_not_fallback_to_shared_step_when_head_is_unreadable(self):
        eid = wwise.name_id('Play_VO_Agent_DeathEffort')
        items = {
            1: sound(710, stream=2, size=8000),  # unreadable localized vocal (step 0)
            2: sound(711, stream=0, size=4),     # embedded shared collapse foley (step 1)
            3: random([1, 2], sequence=True),
            4: action(3), eid: event(4),
        }
        folder = self.root / 'seq'; (folder / 'banks').mkdir(parents=True)
        (folder / 'banks' / '12.bnk').write_bytes(bank(items, {711: b'fall'}))
        media = kit.Media(self.root, [folder])
        result, lost = media.layers([('Play_VO_Agent_DeathEffort', 0.0)], kit.FIRST, most=1)
        self.assertIsInstance(result, str)
        self.assertEqual(lost, {710})
        # Once step 0's own vocal clip is readable, it plays step 0 cleanly.
        (folder / 'sounds').mkdir(); (folder / 'sounds' / '710.wem').write_bytes(b'voice')
        media.add_folder(folder / 'sounds')
        ready, lost2 = media.layers([('Play_VO_Agent_DeathEffort', 0.0)], kit.FIRST, most=1)
        self.assertEqual((ready[0][0]['sound'], lost2), ('710', set()))

    def test_group_of_separates_kills_and_groups_skin_fxcs(self):
        self.assertEqual(kit.group_of({'place': ('kills', 'plain', '1')}), 'kills-plain')
        self.assertEqual(kit.group_of({'place': ('kills', SHINY + 'Levels/AK_ShinyLv4_PrimaryAsset', '1')}), 'Vandal-Shiny')
        self.assertEqual(kit.group_of({'place': ('effects', '/Game/Equippables/Guns/Sidearms/Luger/Yokai/FXC_Luger_Yokai_Inspect_Lv3')}), 'Ghost-Yokai')


if __name__ == '__main__': unittest.main()
