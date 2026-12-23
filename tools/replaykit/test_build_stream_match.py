"""Portable schema-8 fixtures; no decoder, app or real match export."""
import contextlib
import hashlib
import io
import json
from pathlib import Path
import re
import struct
import sys
import tempfile
import unittest
from unittest.mock import patch

import build_stream_match


ROOT = Path(__file__).resolve().parents[2]


class PhaseControllerTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(dir=ROOT / '.local' / 'tmp')
        self.addCleanup(self.temp.cleanup)
        self.base = Path(self.temp.name)
        self.export = self.base / 'export'
        self.export.mkdir()
        self.vrf = self.base / 'source.vrf'
        self.vrf.write_bytes(b'independent fixture source')
        self.envelope = self.base / 'envelope.ndjson'
        self.envelope.write_text(json.dumps({'time_ms': 0, 'group': 'roundStarted', 'observed_uint32_words': [0]}) + '\n')

    def build(self, controllers=(99,), omit_phase=None, identity_case=None, phase_case=None, lifecycle_case=None, death_case=None, schema=8, players=10, idle=(), idle_acts=False, bomb=None, odd_death=False, world_deaths=(), envelope_rows=(), late_ms=0, shots=(), fatal_ms=0):
        events, movement = [], []
        for i in range(players):
            guid, state = 1000 + i, 2000 + i
            path = '/Game/Characters/Agent{0}/Agent{0}_PC.Agent{0}_PC_C'.format(i)
            pawn_payload = {'PlayerState': state, 'Controller': 3000 + i}
            state_payload = {'SpawnedCharacter': guid, 'PossessedCharacter': guid}
            if i == 0 and identity_case in ('missing_forward', 'possessed_only', 'component_possession_only'):
                pawn_payload.pop('PlayerState')
            if identity_case == 'conflicting_forward_reverse' and i in (0, 1):
                state_payload['SpawnedCharacter'] = 1001 - i
            if identity_case == 'two_states_one_pawn' and i == 1:
                state_payload['SpawnedCharacter'] = 1000
            if identity_case == 'possessed_only' and i == 0:
                state_payload.pop('SpawnedCharacter')
            if identity_case == 'component_possession_only' and i == 0:
                state_payload.pop('PossessedCharacter')
            events.extend([
                {'type': 'actor_spawned', 'time_ms': 0 if i else late_ms, 'actor_net_guid': guid,
                 'replication_class_path': path, 'location': {'x': 0, 'y': 0, 'z': 100}},
                {'type': 'export_group_received', 'time_ms': 0, 'actor_net_guid': guid,
                 'object_net_guid': guid, 'export_group_path': path,
                 'payload': pawn_payload},
                {'type': 'export_group_received', 'time_ms': 0, 'actor_net_guid': state,
                 'object_net_guid': state, 'export_group_path': '/Script/ShooterGame.AresPlayerState',
                 'payload': state_payload},
            ])
            if i == 0 and identity_case == 'missing_pc_export':
                events.pop(-2)  # Source spawn/state remain; no decoded PC group exists.
            if i == 0 and identity_case == 'component_possession_only':
                events.append({'type':'export_group_received','time_ms':0,'actor_net_guid':state,
                    'object_net_guid':state+500,'export_group_path':'/Script/ShooterGame.ProxyComponent',
                    'payload':{'PossessedCharacter':guid}})
            for tick, time_ms in ((1, 100), (2, 200)) if i not in idle else ():
                movement.append({'shooter_character_net_guid': guid, 'time_ms': time_ms,
                                 'position': {'x': i, 'y': tick, 'z': 100}, 'timestamp': tick,
                                 'yaw': 0, 'pitch': 0, 'raw_yaw': 0, 'raw_pitch': 0})
        if idle_acts:
            with self.envelope.open('a') as stream:
                stream.write(json.dumps(dict(time_ms=95,group='characterUltimateUsed',observed_uint32_words=[1000+idle[0]]))+'\n')
        if identity_case == 'agent_change':
            path = '/Game/Characters/Other/Other_PC.Other_PC_C'
            events.extend([
                dict(type='actor_closed',time_ms=300,actor_net_guid=1000,channel=77,reason='destroyed'),
                dict(type='actor_spawned',time_ms=300,actor_net_guid=1500,replication_class_path=path,location=dict(x=0,y=0,z=100)),
                dict(type='export_group_received',time_ms=300,actor_net_guid=1500,object_net_guid=1500,export_group_path=path,payload=dict(PlayerState=2000)),
                dict(type='export_group_received',time_ms=300,actor_net_guid=2000,object_net_guid=2000,
                    export_group_path='/Script/ShooterGame.AresPlayerState',payload=dict(SpawnedCharacter=1500,PossessedCharacter=1500))])
        if lifecycle_case:
            events.append({'type':'actor_closed','time_ms':200,'actor_net_guid':1000,'channel':77,
                'reason':'dormancy' if lifecycle_case=='dormancy' else 'destroyed'})
            if lifecycle_case not in ('uncorroborated','replacement_without_clear'):
                events.append({'type':'export_group_received','time_ms':250,'actor_net_guid':2000,'object_net_guid':2000,
                    'export_group_path':'/Script/ShooterGame.AresPlayerState','payload':{'SpawnedCharacter':0,'PossessedCharacter':0}})
            if lifecycle_case=='reopened':
                events.append({'type':'actor_spawned','time_ms':300,'actor_net_guid':1000,
                    'replication_class_path':'/Game/Characters/Agent0/Agent0_PC.Agent0_PC_C','location':{'x':0,'y':0,'z':100}})
            if lifecycle_case=='movement_after_close':
                movement.append({'shooter_character_net_guid':1000,'time_ms':300,'position':{'x':0,'y':3,'z':100},
                    'timestamp':3,'yaw':0,'pitch':0,'raw_yaw':0,'raw_pitch':0})
            if lifecycle_case.startswith('replacement'):
                path='/Game/Characters/Agent0/Agent0_PC.Agent0_PC_C'
                spawn_ms=199 if lifecycle_case=='replacement_overlap' else 300
                events.extend([
                    dict(type='actor_spawned',time_ms=spawn_ms,actor_net_guid=1010,channel=78,
                        replication_class_path=path,location=dict(x=0,y=0,z=100)),
                    dict(type='export_group_received',time_ms=spawn_ms,actor_net_guid=2000,object_net_guid=2000,
                        export_group_path='/Script/ShooterGame.AresPlayerState',payload=dict(SpawnedCharacter=1010,PossessedCharacter=1010)),
                    dict(type='actor_spawned',time_ms=100,actor_net_guid=4000,replication_class_path='/Game/Equippables/Guns/Test/Test'),
                    *[dict(type='export_group_received',time_ms=t,actor_net_guid=g,export_group_path='/Script/ShooterGame.AresInventory',
                        payload=dict(CurrentEquippable=4000)) for t,g in ((110,1000),(350,1010))],
                    dict(type='rpc_received',time_ms=351,packet_id=9,actor_net_guid=1010,
                        function_name='ReplayPlayContinuousEffectAtLocation',payload=dict(EffectId=1,
                            ObjectValues=[dict(Name=dict(TagName='FXC.EffectContext'),Object=1010)])),
                    dict(type='valorant_shot_received',time_ms=351,packet_id=9,shot=dict(effect_id=1,num_projectiles=1,
                        firing_player_state=2000,equippable=dict(net_guid=4000),location=dict(x=0,y=0,z=0),
                        rotation=dict(pitch=0,yaw=0),attack_vectors=[dict(x=1,y=0,z=0)])),
                    dict(type='rpc_received',time_ms=365,packet_id=11,actor_net_guid=1001,function_name='MulticastNotifyDamage_Point',
                        payload=dict(DamageKilledTarget=True,KillCreditPlayerState=2000,DamagerPlayerState=2000,
                            RegionalDamage='regional_damage__headshot',DamagedBone='Head',EquippableUsed={'NetGuid':4000})),
                ])
                if lifecycle_case=='replacement_same_time_equipment':
                    events.extend(dict(type='export_group_received',time_ms=350,actor_net_guid=1010,
                        export_group_path='/Script/ShooterGame.AresInventory',payload=dict(CurrentEquippable=guid)) for guid in (5000,4000))
                if schema==9:
                    events.append(dict(type='rpc_received',time_ms=351,packet_id=9,actor_net_guid=1001,
                        function_name='MulticastNotifyDamage_Point',payload=dict(DamagerPlayerState=2000,DamageDealt=45,
                            DamageImpactLocation=dict(x=100,y=0,z=0),DamageOrigin=dict(x=0,y=0,z=0),
                            DamageImpactNormal=dict(x=-1,y=0,z=0))))
                with self.envelope.open('a') as stream:
                    stream.write(json.dumps(dict(time_ms=360,group='characterDeath',observed_uint32_words=[1010,1001]))+'\n')
                movement.insert(1,dict(movement[0],time_ms=150,timestamp=2))
                movement[2]['timestamp']=3
                movement.extend(dict(movement[0],shooter_character_net_guid=1010,time_ms=t,timestamp=i) for i,t in enumerate((300,350),4))
        sequence=((1,3),) if phase_case=='final_buy' else ((1,3),(50,4)) if phase_case=='final_combat' else ((1,3),(50,4),(500,3),(550,4),(900,5)) if phase_case=='missing_mid_end' else ((1,3),(50,4),(400,5),(500,3),(550,4),(900,5)) if phase_case=='two_rounds' else ((1,3),(50,4),(900,5))
        if phase_case in ('missing_mid_end','two_rounds'):
            self.envelope.write_text(''.join(json.dumps({'time_ms':t,'group':'roundStarted','observed_uint32_words':[i]})+'\n' for i,t in enumerate((0,500))))
        for controller in controllers:
            for time_ms, phase in sequence:
                if phase != omit_phase:
                    events.append({'type': 'rpc_received', 'time_ms': time_ms,
                                   'actor_net_guid': controller, 'function_name': 'ClientGamePhaseBegin',
                                   'payload': {'NewPhase': phase}})
        if death_case:
            with self.envelope.open('a') as stream:
                stream.write(json.dumps(dict(time_ms=92+fatal_ms,group='characterDeath',observed_uint32_words=[1000,1001],source_chunk_offset=999))+'\n')
            events.append(dict(type='rpc_received',time_ms=100+fatal_ms,packet_id=55,actor_net_guid=1001,function_name='MulticastNotifyDamage_Point',
                payload=dict(DamageKilledTarget=True,KillCreditPlayerState=2000,DamagerPlayerState=2000,
                    RegionalDamage='regional_damage__headshot',DamagedBone='Head',EquippableUsed={'NetGuid':0})))
            if death_case=='rpc':
                events.append(dict(type='rpc_received',time_ms=101+fatal_ms,packet_id=56,actor_net_guid=1000,function_name='MulticastNotifyKilledEnemy',
                    payload=dict(KillerCharacter=1000,KilledCharacter=1001,MultikillLevel=1)))
            if death_case.startswith('two_deaths'):
                # Another player brings pawn 1001 back: no possession change, only the pawn's own life change.
                with self.envelope.open('a') as stream:
                    stream.write(json.dumps(dict(time_ms=700,group='characterDeath',observed_uint32_words=[1000,1001],source_chunk_offset=1000))+'\n')
                events.append(dict(events[-1],payload=dict(events[-1]['payload']),time_ms=700,packet_id=58))
                if death_case!='two_deaths_unexplained':
                    events.append(dict(type='rpc_received',time_ms=400,packet_id=57,actor_net_guid=1002 if death_case=='two_deaths_other_pawn' else 1001,
                        function_name='MulticastSectionLifeChange',payload=dict(AliveOnServer=death_case!='two_deaths_still_dead',
                            LifeChanges=[dict(AliveAfterChange=True,ChangedComponent={'net_guid':950,'path':'HealthDamageSection'},DeltaLife=-100,LifeResult=100)])))
        if odd_death:events[-1 if death_case=='one' else max(i for i,e in enumerate(events) if e.get('function_name')=='MulticastNotifyDamage_Point')]['payload']['KillCreditPlayerState']=2005
        # Nobody killed these players: the spike (actor 1800) or a fall did, so no hit credits a killer.
        for time_ms,victim in world_deaths:
            with self.envelope.open('a') as stream:
                stream.write(json.dumps(dict(time_ms=time_ms,group='characterDeath',observed_uint32_words=[1800,victim],source_chunk_offset=time_ms))+'\n')
            events.append(dict(type='rpc_received',time_ms=time_ms+3,packet_id=time_ms,actor_net_guid=victim,function_name='MulticastNotifyDamage_Base',
                payload=dict(DamageKilledTarget=True,KillCreditPlayerState=0,DamagerPlayerState=0,RegionalDamage='',DamageDealt=2000)))
        for number,(shot,hit) in enumerate(shots,50):
            # Player 0 fires along x at player 1; None as a value takes the field away.
            made=dict(effect_id=number,num_projectiles=1,firing_player_state=2000,equippable=dict(net_guid=4000,name='Made',class_path='/Game/Equippables/Guns/Made/Made.Made_C'),fire_mode='primary',
                location=dict(x=0,y=0,z=0),rotation=dict(pitch=0,yaw=0),attack_vectors=[dict(x=1,y=0,z=0)])
            events.append(dict(type='valorant_shot_received',time_ms=300+number,packet_id=number,shot={k:v for k,v in (made|shot).items() if v is not None}))
            if hit is not None:
                made=dict(DamagerPlayerState=2000,DamageDealt=45,DamageImpactLocation=dict(x=100,y=0,z=0),DamageOrigin=dict(x=0,y=0,z=0),DamageImpactNormal=dict(x=-1,y=0,z=0))
                events.append(dict(type='rpc_received',time_ms=300+number,packet_id=number,actor_net_guid=1001,function_name='MulticastNotifyDamage_Point',payload={k:v for k,v in (made|hit).items() if v is not None}))
        if envelope_rows:
            with self.envelope.open('a') as stream:
                for time_ms,group,words in envelope_rows:stream.write(json.dumps(dict(time_ms=time_ms,group=group,observed_uint32_words=words))+'\n')
        if bomb:
            # A creature the player sent out (pawn 1700) plants or defuses in place of the player.
            events.append(dict(type='actor_spawned',time_ms=60,actor_net_guid=1700,replication_class_path='/Game/Characters/Agent2/S0/Ability_Q/Pawn_Creature.Pawn_Creature_C',location=dict(x=0,y=0,z=0)))
            if bomb!='no_instigator':
                events.append(dict(type='export_group_received',time_ms=60,actor_net_guid=1700,object_net_guid=1700,is_actor=True,
                    export_group_path='/Game/Characters/Agent2/S0/Ability_Q/Pawn_Creature.Pawn_Creature_C',payload=dict(Instigator=1002)))
            events.append(dict(type='rpc_received',time_ms=120,actor_net_guid=90,function_name='BombPlantedRPC',payload=dict(BombPlanter=1003,PlantLocation=dict(x=1,y=2,z=3),PlantSite=1)))
            events.append(dict(type='rpc_received',time_ms=300,actor_net_guid=90,function_name='BombDefusedRPC',payload=dict(DefusingCharacter=1700)))
            with self.envelope.open('a') as stream:
                for time_ms,group in ((120,'spikePlanted'),(300,'spikeDefused')):stream.write(json.dumps(dict(time_ms=time_ms,group=group,observed_uint32_words=[]))+'\n')
        if schema==9:
            for event in events:
                for key in ('PlayerState','SpawnedCharacter','PossessedCharacter','CurrentEquippable','KillCreditPlayerState','DamagerPlayerState'):
                    if key in event.get('payload',{}):
                        event['payload'][key]={'net_guid':event['payload'][key],'path':None}
                if event['type']=='valorant_shot_received':
                    event['shot']['firing_player_state']={'net_guid':event['shot']['firing_player_state'],'path':None}
        for name, rows in (('events.ndjson', events), ('movement.ndjson', movement)):
            (self.export / name).write_text(''.join(json.dumps(row) + '\n' for row in rows))
        manifest = {'schema_version': schema, 'parse_status': 'completed', 'total_diagnostic_count': 0,
                    'source_sha256': hashlib.sha256(self.vrf.read_bytes()).hexdigest(),
                    'duration_ms': 1000, 'replay_build': 'fixture', 'parser_version': 'fixture',
                    'counts': {'events': len(events), 'movement': len(movement)}}
        (self.export / 'manifest.json').write_text(json.dumps(manifest))
        out = self.base / 'match'
        args = ['build_stream_match.py', '--export', str(self.export), '--vrf', str(self.vrf),
                '--envelope-events', str(self.envelope), '--out', str(out)]
        with patch.object(sys, 'argv', args), contextlib.redirect_stdout(io.StringIO()):
            build_stream_match.main()
        return json.loads((out / 'match-data.json').read_text())

    def tracks_header(self):
        raw = (self.base / 'match' / 'player-tracks.bin').read_bytes()
        magic, version, players = struct.unpack_from('<8sII', raw)
        return magic, version, players, [struct.unpack_from('<iiq', raw, 16 + 16*i) for i in range(players)]

    def test_one_to_ten_players_and_odd_counts_build_a_match(self):
        for players in (1, 2, 3, 7, 9, 10):
            with self.subTest(players=players):
                self.setUp()
                match = self.build(players=players)
                self.assertEqual([p['index'] for p in match['players']], list(range(players)))
                self.assertEqual(match['counts']['players'], players)
                self.assertNotIn('players_left_out', match)
                magic, version, count, directory = self.tracks_header()
                self.assertEqual((magic, version, count), (b'MVMTRK1\0', 1, players))
                self.assertEqual([row[0] for row in directory], [p['character_guid'] for p in match['players']])
                self.assertEqual(directory[0][2], 16 + 16*players)

    def test_more_than_ten_players_get_one_clear_sentence(self):
        with self.assertRaisesRegex(build_stream_match.ReplayRefused, '^This replay has 12 players, and Valorant Director opens matches with up to 10.$'):
            self.build(players=12)
        self.assertFalse((self.base / 'match' / 'manifest.json').exists())

    def test_a_replay_without_rounds_or_players_is_refused_in_one_sentence(self):
        self.envelope.write_text('')
        with self.assertRaisesRegex(build_stream_match.ReplayRefused, '^No rounds were recorded in this replay. Deathmatch is not supported yet.$'):
            self.build(players=12)
        self.setUp()
        with self.assertRaisesRegex(build_stream_match.ReplayRefused, 'no player with recorded movement'):
            self.build(players=0)

    def test_agent_change_during_the_match_is_refused_in_one_sentence(self):
        with self.assertRaisesRegex(build_stream_match.ReplayRefused, 'changes agent during this match'):
            self.build(identity_case='agent_change')

    def test_player_who_never_moved_is_left_out_and_named(self):
        match = self.build(idle=(3,), death_case='rpc')
        self.assertEqual([p['character_guid'] for p in match['players']], [1000, 1001, 1002, *range(1004, 1010)])
        self.assertEqual([p['index'] for p in match['players']], list(range(9)))
        self.assertEqual(match['players_left_out'], [dict(character_guid=1003, player_state_guid=2003, agent_codename='Agent3', reason='no recorded movement')])
        self.assertEqual((match['kills'][0]['killer'], match['kills'][0]['victim']), (0, 1))
        self.assertEqual(self.tracks_header()[2], 9)

    def test_the_app_reads_the_counters_under_the_names_they_are_written(self):
        root = Path(__file__).resolve().parents[2]
        reader = (root / 'Replay/MatchData.cs').read_text(encoding='utf-8').split('internal static MatchLeftOut Read(')[1].split('Agents=agents')[0]
        names = re.findall(r'"([a-z_]+)"', reader)
        written = Path(build_stream_match.__file__).read_text(encoding='utf-8')
        self.assertEqual(len(names), 11)
        self.assertEqual([name for name in names if f"'{name}'" not in written], [])

    def test_player_without_movement_but_with_recorded_actions_is_never_dropped(self):
        with self.assertRaisesRegex(ValueError, 'recorded actions but no movement'):
            self.build(idle=(3,), idle_acts=True)
        self.assertFalse((self.base / 'match' / 'manifest.json').exists())

    def test_schema9_object_references_are_reduced_to_guids(self):
        self.assertEqual(build_stream_match.payload_guids({
            'PlayerState': {'net_guid': 2000, 'path': '/Game/PlayerState'},
            'ObjectValues': [{'Object': {'net_guid': 17, 'path': None}}],
            'Location': {'x': 1, 'y': 2, 'z': 3},
        }), {'PlayerState': 2000, 'ObjectValues': [{'Object': 17}],
             'Location': {'x': 1, 'y': 2, 'z': 3}})

    def test_source_identifies_phase_controller_without_fixed_actor_guid(self):
        try:
            match = self.build(controllers=(99,))
        except ValueError as error:
            self.fail('source-derived controller 99 must build: ' + str(error))
        self.assertEqual(match['phase_controller_actor_guid'], 99)
        self.assertEqual(match['counts']['players'], 10)
        self.assertEqual(match['counts']['track_samples'], 20)
        self.assertEqual(match['rounds'][0]['start_ms'], 1)
        self.assertEqual(match['rounds'][0]['combat_start_ms'], 50)
        self.assertEqual(match['rounds'][0]['end_phase_ms'], 900)

    def test_two_complete_controllers_are_unsupported_instead_of_guessing(self):
        with self.assertRaisesRegex(ValueError, 'unsupported replay layout: ambiguous phase controller'):
            self.build(controllers=(99, 100))
        self.assertFalse((self.base / 'match' / 'manifest.json').exists())

    def test_missing_phase_stream_is_explicitly_unsupported(self):
        with self.assertRaisesRegex(ValueError, 'unsupported replay layout: no complete phase controller'):
            self.build(controllers=())

    def test_incomplete_round_is_explicitly_unsupported(self):
        with self.assertRaisesRegex(ValueError, 'unsupported replay layout: no complete phase controller'):
            self.build(controllers=(99,), omit_phase=4)

    def test_primary_without_forward_player_state_uses_unique_explicit_spawned_character(self):
        try:
            match = self.build(identity_case='missing_forward')
        except ValueError as error:
            self.fail('unique source SpawnedCharacter must join the primary pawn: ' + str(error))
        self.assertEqual(len(match['players']), 10)
        self.assertEqual(match['players'][0]['character_guid'], 1000)
        self.assertEqual(match['players'][0]['player_state_guid'], 2000)
        self.assertEqual(match['counts']['track_samples'], 20)

    def test_forward_and_reverse_primary_identity_conflict_is_rejected(self):
        with self.assertRaises(ValueError):
            self.build(identity_case='conflicting_forward_reverse')
        self.assertFalse((self.base / 'match' / 'manifest.json').exists())

    def test_primary_without_pc_export_uses_spawn_class_and_unique_explicit_state(self):
        try:
            match = self.build(identity_case='missing_pc_export')
        except ValueError as error:
            self.fail('spawn class plus unique source SpawnedCharacter must join without PC export: ' + str(error))
        self.assertEqual(len(match['players']), 10)
        self.assertEqual(match['players'][0]['character_guid'], 1000)
        self.assertEqual(match['players'][0]['player_state_guid'], 2000)
        self.assertIsNone(match['players'][0]['controller_guid'])

    def test_two_player_states_cannot_claim_the_same_spawned_primary(self):
        with self.assertRaises(ValueError):
            self.build(identity_case='two_states_one_pawn')
        self.assertFalse((self.base / 'match' / 'manifest.json').exists())

    def test_possession_without_spawned_character_cannot_create_primary_identity(self):
        with self.assertRaises(ValueError):
            self.build(identity_case='possessed_only')
        self.assertFalse((self.base / 'match' / 'manifest.json').exists())

    def test_component_possession_cannot_corrobate_a_direct_state_join(self):
        with self.assertRaises(ValueError):
            self.build(identity_case='component_possession_only')

    def test_final_buy_round_is_right_censored_without_fabricated_phases(self):
        match=self.build(phase_case='final_buy')
        self.assertIsNone(match['rounds'][0]['combat_start_ms'])
        self.assertIsNone(match['rounds'][0]['end_phase_ms'])
        self.assertEqual(match['rounds'][0]['phase_completeness'],'right_censored_at_source_eof')
        self.assertEqual(match['rounds'][0]['end_ms'],1000)
        self.assertEqual(match['kills'],[])

    def test_final_combat_round_is_right_censored_without_invented_end(self):
        match=self.build(phase_case='final_combat')
        self.assertEqual(match['rounds'][0]['combat_start_ms'],50)
        self.assertIsNone(match['rounds'][0]['end_phase_ms'])

    def test_missing_phase_before_later_round_remains_unsupported(self):
        with self.assertRaises(ValueError):self.build(phase_case='missing_mid_end')

    def test_terminal_destroyed_caps_availability_without_adding_death(self):
        match=self.build(lifecycle_case='terminal')
        player=match['players'][0]
        self.assertEqual(player['actor_lifecycle']['destroyed_ms'],200)
        self.assertEqual(player['actor_lifecycle']['available_until_ms'],199)
        self.assertTrue(all(kind==0 or end<200 for start,end,kind in player['pov_bands']))
        self.assertEqual(player['track_samples'],2)
        self.assertEqual((player['deaths'],player['alive']),(0,[[1,199]]))
        self.assertEqual(match['kills'],[])

    def test_primary_close_without_direct_clear_is_unsupported(self):
        with self.assertRaises(ValueError):self.build(lifecycle_case='uncorroborated')

    def test_dormant_primary_close_is_not_treated_as_destroyed(self):
        with self.assertRaises(ValueError):self.build(lifecycle_case='dormancy')

    def test_primary_reopen_remains_unsupported(self):
        with self.assertRaises(ValueError):self.build(lifecycle_case='reopened')

    def test_recorded_movement_after_destroyed_close_is_unsupported(self):
        with self.assertRaises(ValueError):self.build(lifecycle_case='movement_after_close')

    def test_replacement_preserves_roster_gap_samples_and_native_attribution(self):
        match=self.build(lifecycle_case='replacement')
        player=match['players'][0]
        self.assertEqual((len(match['players']),player['character_guid'],player['player_state_guid']),(10,1000,2000))
        self.assertEqual([(g['character_guid'],g['start_ms'],g['end_ms']) for g in player['actor_generations']],
            [(1000,0,199),(1010,300,1000)])
        self.assertEqual(player['alive'],[[1,199],[300,1000]])
        self.assertEqual(player['pov_bands'],[[0,99,0],[100,150,1],[151,299,0],[300,350,1],[351,1000,0]])
        self.assertEqual(player['track_samples'],5)
        with (self.base/'match'/'player-tracks.bin').open('rb') as track:
            track.seek(16)
            guid,count,offset=struct.unpack('<iiq',track.read(16))
            track.seek(offset)
            self.assertEqual((guid,count,struct.unpack('<5i',track.read(20))),(1000,5,(100,150,200,300,350)))
            track.seek(offset+24*count)
            self.assertEqual(track.read(count),bytes([2,0,2,2,0]))
        self.assertEqual([(row[0],row[1],row[6]) for row in player['equipment']],[(110,4000,1000),(350,4000,1010)])
        kill=match['kills'][0]
        self.assertEqual((player['kills'],kill['killer'],kill['killer_guid'],kill['weapon_guid']),(1,0,1010,4000))
        shot=json.loads((self.base/'match'/'gunfire.json').read_text())['events'][0]
        self.assertEqual((shot['shooter'],shot['shooter_guid'],shot['native_shooter_guid']),(0,1000,1010))

    def test_replacement_requires_disjoint_lifetimes_and_direct_clears(self):
        for case in ('replacement_overlap','replacement_without_clear'):
            with self.subTest(case=case), self.assertRaises(ValueError):
                self.build(lifecycle_case=case)
            (self.base/'match').rmdir()

    def test_schema9_shot_player_state_joins_the_native_replacement(self):
        self.build(lifecycle_case='replacement',schema=9)
        shot=json.loads((self.base/'match'/'gunfire.json').read_text())['events'][0]
        self.assertEqual((shot['shooter_player_state'],shot['native_shooter_guid']),(2000,1010))
        self.assertEqual([(p['point_cm'],p['normal'],p['victim_player']) for p in shot['impacts']],
                         [([100,0,0],[-1,0,0],1)])

    def test_replacement_equipment_uses_last_source_observation_at_same_time(self):
        match=self.build(lifecycle_case='replacement_same_time_equipment')
        self.assertEqual([(e[0],e[1],e[6]) for e in match['players'][0]['equipment']],
                         [(110,4000,1000),(350,4000,1010)])

    def test_missing_kill_rpc_uses_unique_source_fatal_time_and_native_headshot(self):
        match=self.build(death_case='fallback')
        self.assertEqual(len(match['kills']),1)
        kill=match['kills'][0]
        self.assertEqual(kill['time_ms'],100)
        self.assertEqual(kill['vrf_character_death_ms'],92)
        self.assertTrue(kill['headshot'])
        self.assertEqual(kill['bone'],'Head')
        self.assertIsNone(kill['multikill_level'])
        self.assertIsNone(kill['evidence']['rpc'])
        self.assertEqual(kill['evidence']['fatal_damage']['packet_id'],55)

    def test_player_revived_by_another_player_is_alive_again_from_the_recorded_life_change(self):
        for schema in (8,9):
            with self.subTest(schema=schema):
                if schema==9:self.setUp()
                match=self.build(death_case='two_deaths_revived',schema=schema)
                self.assertEqual([k['time_ms'] for k in match['kills']],[100,700])
                victim=match['players'][1]
                self.assertEqual(victim['resurrections_ms'],[400])
                self.assertEqual(victim['alive'],[[1,99],[400,699]])

    def left_out(self):
        return json.loads((self.base/'match'/'manifest.json').read_text())['left_out']

    def test_second_death_without_a_recorded_revive_of_that_very_pawn_is_alive_only_at_that_moment(self):
        for case in ('two_deaths_unexplained','two_deaths_still_dead','two_deaths_other_pawn'):
            with self.subTest(case=case):
                self.setUp();victim=self.build(death_case=case)['players'][1]
                self.assertEqual((victim['resurrections_ms'],victim['alive']),([],[[1,99],[699,699]]))
                self.assertEqual(self.left_out()['second_death_without_recorded_revival'],1)

    def test_a_death_without_its_fatal_hit_ends_the_life_and_claims_no_killer(self):
        match=self.build(death_case='two_deaths_revived',odd_death=True)
        self.assertEqual([k['time_ms'] for k in match['kills']],[100])
        self.assertEqual(match['players'][1]['alive'],[[1,99],[400,699]])
        death,=match['deaths_without_kill']
        self.assertEqual((death['time_ms'],death['victim'],death['envelope_index']),(700,1,1))
        self.assertEqual(self.left_out()['deaths_without_a_matching_fatal_hit'],1)

    def test_a_match_whose_deaths_mostly_do_not_join_is_refused(self):
        with self.assertRaisesRegex(ValueError,'most deaths have no matching fatal hit'):self.build(world_deaths=[(300+i,1000+i) for i in range(10)])

    def test_a_few_deaths_without_a_killer_never_refuse_a_short_match(self):
        for players,deaths in ((1,[(300,1000)]),(3,[(300,1001),(400,1002)]),(10,[(300+i,1000+i) for i in range(9)])):
            with self.subTest(players=players):
                self.setUp();match=self.build(players=players,world_deaths=deaths)
                self.assertEqual((match['kills'],[(d['time_ms'],d['victim_guid']) for d in match['deaths_without_kill']]),([],deaths))
                self.assertEqual([match['players'][d['victim']]['alive'] for d in match['deaths_without_kill']],[[[1,time-1]] for time,_ in deaths])
                self.assertEqual(self.left_out(),{'deaths_without_a_matching_fatal_hit':len(deaths)})

    def test_defuse_by_a_creature_counts_for_the_player_who_sent_it(self):
        match=self.build(bomb='creature')
        defuse=[e for e in match['events'] if e['kind']=='SpikeDefuse']
        self.assertEqual([(e['time_ms'],e['player']) for e in defuse],[(300,2)])
        self.assertEqual(match['spike_defuses'][0]['defuser_guid'],1700)

    def test_defuse_by_an_unowned_pawn_is_left_out_instead_of_guessed(self):
        match=self.build(bomb='no_instigator')
        self.assertEqual([e['kind'] for e in match['events'] if e['kind'].startswith('Spike')],['SpikePlant'])
        self.assertEqual((self.left_out()['defuse_without_known_player'],self.left_out()['defuses_differ_from_event_list']),(1,1))


if __name__ == '__main__':
    unittest.main()
