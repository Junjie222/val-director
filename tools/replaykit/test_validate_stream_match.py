"""Source-backed EOF/lifecycle validation with small synthetic replay products."""
import contextlib
import io
import json
from pathlib import Path
import struct
import sys
import unittest
from unittest.mock import patch

import test_build_stream_match as fixtures
import validate_stream_match as validator


class SourceLifecycleValidationTests(unittest.TestCase):
    def setUp(self):
        self.fixture=fixtures.PhaseControllerTests()
        self.fixture.setUp()
        self.addCleanup(self.fixture.doCleanups)
        self.fixture.build()
        self.root=self.fixture.base/'match'

    def read(self,name):return json.loads((self.root/name).read_text())
    def write(self,name,value):(self.root/name).write_text(json.dumps(value))

    def repin(self):
        manifest=self.read('manifest.json')
        for name in ('match-data.json','player-tracks.bin','gunfire.json'):
            path=self.root/name
            manifest['outputs'][name]=dict(sha256=validator.sha(path),bytes=path.stat().st_size)
        for key in ('events','movement','manifest','envelope_events'):
            pin=manifest['inputs'][key];path=Path(pin['path'])
            pin['sha256']=validator.sha(path)
            pin['bytes']=path.stat().st_size
            if key in ('events','movement','envelope_events'):
                pin['lines']=len(path.read_text().splitlines())
        self.write('manifest.json',manifest)

    def source_events(self):return [json.loads(line) for line in (self.fixture.export/'events.ndjson').read_text().splitlines()]
    def save_source(self,events):
        path=self.fixture.export/'events.ndjson'
        path.write_text(''.join(json.dumps(event)+'\n' for event in events))
        manifest=json.loads((self.fixture.export/'manifest.json').read_text())
        manifest['counts']['events']=len(events)
        (self.fixture.export/'manifest.json').write_text(json.dumps(manifest))

    def run_validator(self):
        with patch.object(sys,'argv',['validate_stream_match.py',str(self.root)]),contextlib.redirect_stdout(io.StringIO()) as output:
            validator.main()
        return json.loads(output.getvalue())

    def partial(self,keep_combat=False):
        data=self.read('match-data.json');round=data['rounds'][-1]
        round.update(combat_start_ms=50 if keep_combat else None,end_phase_ms=None,
            phase_completeness='right_censored_at_source_eof',end_basis='Source duration; final round phases are incomplete at EOF.')
        events=self.source_events()
        events=[e for e in events if e.get('function_name')!='ClientGamePhaseBegin' or (e['payload']['NewPhase'] in (3,4) if keep_combat else e['payload']['NewPhase']==3)]
        self.save_source(events);self.write('match-data.json',data);self.repin()

    def terminal(self,who=0):
        events=self.source_events()
        close=dict(type='actor_closed',time_ms=200,actor_net_guid=1000+who,channel=77,reason='destroyed')
        events.append(close);close_line=len(events)
        events.append(dict(type='export_group_received',time_ms=250,actor_net_guid=2000+who,object_net_guid=2000+who,
            export_group_path='/Script/ShooterGame.AresPlayerState',payload=dict(SpawnedCharacter=0,PossessedCharacter=0)))
        clear_line=len(events);self.save_source(events)
        data=self.read('match-data.json');player=data['players'][who]
        player['actor_lifecycle']=dict(destroyed_ms=200,close=dict(time_ms=200,reason='destroyed',channel=77,event_line=close_line),
            spawned_clear=dict(time_ms=250,value=0,event_line=clear_line),possessed_clear=dict(time_ms=250,value=0,event_line=clear_line),
            available_until_ms=199,basis='Recorded terminal Destroyed plus direct state zero clears; no death event inferred.')
        player['pov_bands']=[[0,1000,0]];player['alive']=[[1,199]]
        binary=self.root/'player-tracks.bin';raw=bytearray(binary.read_bytes());guid,n,offset=struct.unpack_from('<iiq',raw,16+16*who)
        raw[offset+24*n+n-1]|=2;binary.write_bytes(raw)
        self.write('match-data.json',data);self.repin()

    def test_complete_existing_fixture_still_validates(self):
        self.assertEqual(self.run_validator()['status'],'passed')

    def test_smaller_rosters_validate_and_a_wrong_player_count_does_not(self):
        for options in (dict(players=1),dict(players=3),dict(players=9,death_case='rpc'),dict(idle=(3,),death_case='rpc')):
            with self.subTest(**options):
                self.fixture=fixtures.PhaseControllerTests();self.fixture.setUp();self.addCleanup(self.fixture.doCleanups)
                self.fixture.build(**options);self.root=self.fixture.base/'match'
                self.assertEqual(self.run_validator()['status'],'passed')
        data=self.read('match-data.json');data['counts']['players']=10
        self.write('match-data.json',data);self.repin()
        with self.assertRaisesRegex(ValueError,'indexed roster'):self.run_validator()
        data['counts']['players']=8;data['players'].pop()
        self.write('match-data.json',data);self.repin()
        with self.assertRaisesRegex(ValueError,'binary header'):self.run_validator()

    def test_actual_builder_terminal_partial_product_independently_validates(self):
        fixture=fixtures.PhaseControllerTests();fixture.setUp();self.addCleanup(fixture.doCleanups)
        fixture.build(phase_case='final_buy',lifecycle_case='terminal')
        self.root=fixture.base/'match'
        report=self.run_validator()
        self.assertEqual(report['status'],'passed')
        self.assertEqual(report['counts']['track_samples'],20)

    def test_actual_builder_native_fatal_bridge_independently_validates(self):
        fixture=fixtures.PhaseControllerTests();fixture.setUp();self.addCleanup(fixture.doCleanups)
        fixture.build(death_case='fallback');self.root=fixture.base/'match'
        self.assertEqual(self.run_validator()['status'],'passed')

    def test_actual_builder_rpc_fatal_join_independently_validates(self):
        fixture=fixtures.PhaseControllerTests();fixture.setUp();self.addCleanup(fixture.doCleanups)
        fixture.build(death_case='rpc');self.root=fixture.base/'match'
        self.assertEqual(self.run_validator()['status'],'passed')

    def test_final_buy_phase_is_right_censored_without_fabricated_phases(self):
        self.partial()
        self.assertEqual(self.run_validator()['status'],'passed')

    def test_final_combat_phase_is_right_censored_without_end_phase(self):
        self.partial(keep_combat=True)
        self.assertEqual(self.run_validator()['status'],'passed')

    def test_partial_claim_rejects_source_that_records_end_phase(self):
        self.partial()
        events=self.source_events();events.append(dict(type='rpc_received',time_ms=900,actor_net_guid=99,function_name='ClientGamePhaseBegin',payload=dict(NewPhase=5)))
        self.save_source(events);self.repin()
        with self.assertRaisesRegex(ValueError,'source.*phase|phase.*source'):
            self.run_validator()

    def test_terminal_destroyed_with_direct_zero_clears_preserves_sample_count(self):
        self.terminal()
        report=self.run_validator()
        self.assertEqual(report['status'],'passed')
        self.assertEqual(report['counts']['track_samples'],20)
        self.assertEqual(report['counts']['kills'],0)

    def test_terminal_clear_cannot_come_from_a_component(self):
        self.terminal();events=self.source_events();events[-1]['object_net_guid']=2500
        self.save_source(events);self.repin()
        with self.assertRaisesRegex(ValueError,'direct.*clear|clear.*direct'):
            self.run_validator()

    def test_terminal_claim_rejects_dormancy(self):
        self.terminal();events=self.source_events();events[-2]['reason']='dormancy'
        self.save_source(events);self.repin()
        with self.assertRaisesRegex(ValueError,'Destroyed|destroyed'):
            self.run_validator()

    def test_terminal_source_actor_cannot_reopen(self):
        self.terminal();events=self.source_events()
        events.append(dict(type='actor_spawned',time_ms=300,actor_net_guid=1000,channel=78))
        self.save_source(events);self.repin()
        with self.assertRaisesRegex(ValueError,'opening|reopen'):
            self.run_validator()

    def test_source_movement_after_close_cannot_be_hidden_by_dropping_binary_sample(self):
        self.terminal();path=self.fixture.export/'movement.ndjson'
        rows=[json.loads(line) for line in path.read_text().splitlines()]
        rows.append(dict(rows[0],time_ms=300,timestamp=3))
        path.write_text(''.join(json.dumps(row)+'\n' for row in rows))
        manifest=json.loads((self.fixture.export/'manifest.json').read_text())
        manifest['counts']['movement']=len(rows)
        (self.fixture.export/'manifest.json').write_text(json.dumps(manifest));self.repin()
        with self.assertRaisesRegex(ValueError,'source movement after destroyed'):
            self.run_validator()

    def test_partial_source_closure_cannot_omit_lifecycle_record(self):
        self.terminal();self.partial();data=self.read('match-data.json')
        data['players'][0]['actor_lifecycle']=None;self.write('match-data.json',data);self.repin()
        with self.assertRaisesRegex(ValueError,'source primary closures'):
            self.run_validator()

    def test_source_zero_clears_cannot_follow_repossession(self):
        self.terminal();events=self.source_events()
        events.append(dict(type='export_group_received',time_ms=300,actor_net_guid=2000,object_net_guid=2000,
            export_group_path='/Script/ShooterGame.AresPlayerState',payload=dict(PossessedCharacter=1000)))
        self.save_source(events);self.repin()
        with self.assertRaisesRegex(ValueError,'direct state zero clear'):
            self.run_validator()

    def test_terminal_actor_cannot_have_camera_availability_at_close(self):
        self.terminal();data=self.read('match-data.json');data['players'][0]['pov_bands']=[[0,99,0],[100,200,1],[201,1000,0]]
        self.write('match-data.json',data);self.repin()
        with self.assertRaisesRegex(ValueError,'camera.*destroy|camera.*close'):
            self.run_validator()

    def replacement(self,schema=9):
        fixture=fixtures.PhaseControllerTests();fixture.setUp();self.addCleanup(fixture.doCleanups)
        fixture.build(lifecycle_case='replacement',schema=schema);self.fixture=fixture;self.root=fixture.base/'match'

    def test_replacement_validation_audits_both_native_pawns(self):
        self.replacement()
        report=self.run_validator()
        self.assertEqual((report['status'],report['counts']['track_samples']),('passed',23))

    def test_replacement_validation_rejects_camera_during_actor_gap(self):
        self.replacement();data=self.read('match-data.json')
        data['players'][0]['pov_bands']=[[0,99,0],[100,350,1],[351,1000,0]]
        self.write('match-data.json',data);self.repin()
        with self.assertRaisesRegex(ValueError,'camera.*generation|camera.*availability'):
            self.run_validator()

    def test_a_death_without_its_fatal_hit_is_checked_against_the_recorded_death(self):
        self.fixture.setUp();self.fixture.build(death_case='two_deaths_revived',odd_death=True);self.root=self.fixture.base/'match'
        self.run_validator()
        data=self.read('match-data.json');data['deaths_without_kill'][0]['time_ms']+=1;self.write('match-data.json',data);self.repin()
        with self.assertRaisesRegex(ValueError,'unmatched death differs'):self.run_validator()
        data['deaths_without_kill']=[];self.write('match-data.json',data);self.repin()
        with self.assertRaisesRegex(ValueError,'envelope death count'):self.run_validator()

    def built(self,**options):
        self.fixture=fixtures.PhaseControllerTests();self.fixture.setUp();self.addCleanup(self.fixture.doCleanups)
        self.fixture.build(**options);self.root=self.fixture.base/'match';report=self.run_validator()
        self.assertEqual(report['status'],'passed');return self.read('match-data.json')

    def test_a_player_who_leaves_for_good_is_alive_only_until_then(self):
        data=self.built(lifecycle_case='terminal',phase_case='two_rounds')
        self.assertEqual(([len(p['alive']) for p in data['players']],data['players'][0]['alive']),([1]+[2]*9,[[1,199]]))
        data['players'][0]['alive']=[[1,199],[500,1000]];self.write('match-data.json',data);self.repin()
        with self.assertRaisesRegex(ValueError,'alive at/after destroyed close'):self.run_validator()

    def test_a_player_who_joins_late_is_not_alive_before(self):
        data=self.built(late_ms=60);self.assertEqual([p['alive'] for p in data['players'][:2]],[[[60,1000]],[[1,1000]]])
        data['players'][0]['alive']=[[1,1000]];self.write('match-data.json',data);self.repin()
        with self.assertRaisesRegex(ValueError,'alive before the actor opens'):self.run_validator()

    def test_spike_deaths_go_through_builder_and_validator(self):
        exploded=[(600,'spikeExploded',[])]
        data=self.built(world_deaths=[(603,1003),(603,1004)],envelope_rows=exploded,death_case='rpc')
        self.assertEqual(([k['victim'] for k in data['kills']],[(k['time_ms'],k['victim']) for k in data['deaths_without_kill']]),([1],[(603,3),(603,4)]))
        self.assertEqual([data['players'][i]['alive'] for i in (1,3,4)],[[[1,100]],[[1,602]],[[1,602]]])
        data=self.built(players=1,world_deaths=[(603,1000)],envelope_rows=exploded)
        self.assertEqual((data['kills'],data['players'][0]['alive'],[e['kind'] for e in data['events']]),([],[[1,602]],['RoundStart','SpikeExplode']))
        data['deaths_without_kill']=[];self.write('match-data.json',data);self.repin()
        with self.assertRaisesRegex(ValueError,'envelope death count'):self.run_validator()

    def test_a_shot_that_cannot_be_used_is_left_out_and_counted(self):
        unusable=[dict(num_projectiles=2),dict(num_projectiles=None),dict(attack_vectors=[]),dict(attack_vectors=[dict(x=0,y=0,z=0)]),dict(location=None),dict(rotation=None),dict(effect_id=None)]
        for faults,counter in (([dict(equippable=None),dict(equippable=dict(net_guid=0))],'shot_from_an_unknown_gun'),(unusable,'shot_without_usable_values')):
            for options in (dict(schema=8),dict(schema=9),dict(schema=9,lifecycle_case='replacement')):
                with self.subTest(counter=counter,**options):
                    data=self.built(shots=[({},None),*((fault,None) for fault in faults)],**options);kept=self.read('gunfire.json')['events']
                    self.assertEqual(([s['effect_id'] for s in kept if s['effect_id']>=50],data['counts']['gunfire']),([50],len(kept)))
                    self.assertEqual(self.read('manifest.json')['left_out'],{counter:len(faults)})

    def test_a_second_shot_with_the_number_of_another_is_left_out_and_counted(self):
        for options in (dict(schema=8),dict(schema=9),dict(schema=9,lifecycle_case='replacement')):
            with self.subTest(**options):
                data=self.built(shots=[({},None),(dict(effect_id=50),None),({},None)],**options);kept=[s for s in self.read('gunfire.json')['events'] if s['effect_id']>=50]
                self.assertEqual(([(s['t_ms'],s['effect_id']) for s in kept],self.read('manifest.json')['left_out']),([(350,50),(352,52)],{'shot_with_a_used_number':1}))

    def test_a_kill_counts_for_a_player_whose_body_is_gone_already(self):
        for case in ('terminal','replacement'):
            with self.subTest(case=case):
                data=self.built(lifecycle_case=case,death_case='fallback',fatal_ms=200);kill=data['kills'][0]
                self.assertEqual((kill['time_ms'],kill['killer'],kill['victim'],data['players'][1]['alive'][0]),(300,0,1,[1,299]))

    def test_a_hit_that_cannot_be_used_is_left_out_and_its_shot_stays(self):
        faults=[dict(DamageDealt=None),dict(DamageDealt=-1),dict(DamageImpactLocation=None),dict(DamageOrigin=None),dict(DamageImpactNormal=dict(x=0,y=0,z=0)),dict(DamageImpactLocation=dict(x=-100,y=0,z=0))]
        data=self.built(schema=9,shots=[({},{}),*(({},fault) for fault in faults)])
        self.assertEqual([len(s['impacts']) for s in self.read('gunfire.json')['events']],[1]+[0]*len(faults))
        self.assertEqual((data['counts']['impacts'],self.read('manifest.json')['left_out']),(1,{'hit_without_usable_values':len(faults)}))

    def test_every_number_of_players_goes_through_builder_and_validator(self):
        for players in range(1,11):
            with self.subTest(players=players):
                data=self.built(players=players,schema=9,world_deaths=[(603,1000)],envelope_rows=[(600,'spikeExploded',[])],shots=[({},None),(dict(equippable=None),None)])
                self.assertEqual((data['counts']['players'],data['counts']['gunfire'],len(data['deaths_without_kill'])),(players,1,1))
                data=self.built(players=players,lifecycle_case='terminal',phase_case='two_rounds')
                self.assertEqual([len(p['alive']) for p in data['players']],[1]+[2]*(players-1))

    def test_a_recorded_death_that_names_no_player_of_the_match_is_left_out_and_counted(self):
        for rows in ([(300,'characterDeath',[1000,1700])],[(300,'characterDeath',[])],[(300,'characterDeath',[1700])]):
            for options in (dict(),dict(death_case='rpc')):
                with self.subTest(rows=rows,**options):
                    data=self.built(envelope_rows=rows,**options)
                    self.assertNotIn('deaths_without_kill',data);self.assertEqual(len(data['kills']),len(options))
                    self.assertEqual(self.read('manifest.json')['left_out'],{'death_of_an_unknown_player':1,'deaths_without_a_matching_fatal_hit':1})

    def test_a_death_recorded_twice_is_one_death(self):
        for time_ms in (92,100,101,102):
            with self.subTest(time_ms=time_ms):
                data=self.built(death_case='rpc',envelope_rows=[(time_ms,'characterDeath',[1800,1001]),(400,'characterDeath',[1800,1002]),(400,'characterDeath',[1801,1002])])
                self.assertEqual(([k['time_ms'] for k in data['kills']],[k['time_ms'] for k in data['deaths_without_kill']]),([101],[400]))
                self.assertEqual([data['players'][i]['alive'] for i in (1,2)],[[[1,100]],[[1,399]]])

    def test_replacement_validation_rejects_wrong_native_shooter(self):
        self.replacement();data=self.read('gunfire.json')
        data['events'][0]['native_shooter_guid']=1000
        self.write('gunfire.json',data);self.repin()
        with self.assertRaisesRegex(ValueError,'shot.*(generation|native|identity)'):
            self.run_validator()

    def test_replacement_validation_rejects_conflicting_native_shot_context(self):
        self.replacement(schema=8)
        events=self.source_events()
        context=next(event for event in events if event.get('function_name')=='ReplayPlayContinuousEffectAtLocation')
        context['payload']['ObjectValues'][0]['Object']=1000
        self.save_source(events);self.repin()
        with self.assertRaisesRegex(ValueError,'shot.*source.*(context|evidence)'):
            self.run_validator()

    def test_replacement_validation_rejects_substituted_equipment_guid(self):
        self.replacement(schema=8);data=self.read('match-data.json')
        data['players'][0]['equipment'][1][1]=4001
        self.write('match-data.json',data);self.repin()
        with self.assertRaisesRegex(ValueError,'equipment.*source'):
            self.run_validator()

    def bridge(self):
        events=self.source_events()
        # Omit the killer PC group exactly as a supported source can do. Its
        # direct PlayerState still explicitly spawns and initially possesses it.
        events=[e for e in events if not (e.get('actor_net_guid')==1000 and e['type']=='export_group_received')]
        events.append(dict(type='rpc_received',time_ms=150,packet_id=57,actor_net_guid=1001,
            function_name='MulticastNotifyDamage_Point',payload=dict(DamageKilledTarget=True,
                KillCreditPlayerState=2000,DamagerPlayerState=2000,RegionalDamage='regional_damage__headshot',DamagedBone='head',IsWallPenetration=False)))
        line=len(events);self.save_source(events)
        envelope=self.fixture.envelope
        envelope.write_text(envelope.read_text()+json.dumps(dict(group='characterDeath',time_ms=149,observed_uint32_words=[1000,1001],source_chunk_offset=64))+'\n')
        data=self.read('match-data.json')
        evidence=dict(basis='envelope_fatal_damage',envelope=dict(index=0,time_ms=149,killer_guid=1000,victim_guid=1001,source_chunk_offset=64),rpc=None,
            fatal_damage=dict(time_ms=150,victim_guid=1001,event_line=line,packet_id=57,kind='point',
                kill_credit_player_state=2000,damager_player_state=2000,regional_damage='regional_damage__headshot',bone='head'))
        data['kills']=[dict(time_ms=150,killer=0,victim=1,killer_guid=1000,victim_guid=1001,weapon='Fixture',weapon_guid=123,
            headshot=True,regional='headshot',bone='head',wallbang=False,evidence=evidence)]
        data['events'] += [dict(time_ms=150,kind='Kill',player=0,other_player=1,label='Fixture kill'),dict(time_ms=150,kind='Death',player=1,other_player=0,label='Fixture death')]
        data['counts'].update(kills=1,events=3)
        data['players'][0]['kills']=1;data['players'][0]['controller_guid']=None
        data['players'][1]['deaths']=1;data['players'][1]['alive']=[[1,149]]
        data['players'][1]['pov_bands']=[[0,99,0],[100,149,1],[150,1000,0]]
        self.write('match-data.json',data)
        manifest=self.read('manifest.json');manifest['counts'].update(kills=1,events=3);self.write('manifest.json',manifest);self.repin()

    def test_missing_kill_rpc_is_bridged_only_by_exact_envelope_and_native_fatal(self):
        self.bridge()
        self.assertEqual(self.run_validator()['status'],'passed')

    def test_fatal_bridge_rejects_tampered_credit(self):
        self.bridge();data=self.read('match-data.json');data['kills'][0]['evidence']['fatal_damage']['kill_credit_player_state']=2001
        self.write('match-data.json',data);self.repin()
        with self.assertRaisesRegex(ValueError,'fatal.*evidence|credit'):
            self.run_validator()

    def test_fatal_bridge_rejects_tampered_headshot_and_canonical_time(self):
        self.bridge();data=self.read('match-data.json');data['kills'][0]['headshot']=False
        self.write('match-data.json',data);self.repin()
        with self.assertRaisesRegex(ValueError,'headshot|regional'):
            self.run_validator()

    def test_fatal_bridge_rejects_synthetic_canonical_time(self):
        self.bridge();data=self.read('match-data.json');data['kills'][0]['time_ms']=151
        self.write('match-data.json',data);self.repin()
        with self.assertRaisesRegex(ValueError,'canonical|timestamp'):
            self.run_validator()

    def test_fatal_bridge_cannot_drop_envelope_death(self):
        self.bridge();envelope=self.fixture.envelope
        envelope.write_text(envelope.read_text()+json.dumps(dict(group='characterDeath',time_ms=180,observed_uint32_words=[1000,1002],source_chunk_offset=96))+'\n');self.repin()
        with self.assertRaisesRegex(ValueError,'envelope.*count|envelope.*consum'):
            self.run_validator()

    def test_fatal_bridge_cannot_fabricate_a_kill_rpc(self):
        self.bridge();data=self.read('match-data.json');evidence=data['kills'][0]['evidence']
        evidence['basis']='rpc_envelope_fatal_damage';evidence['rpc']=dict(time_ms=150,actor_guid=1000,event_line=999,packet_id=59)
        self.write('match-data.json',data);self.repin()
        with self.assertRaisesRegex(ValueError,'RPC|rpc'):
            self.run_validator()

    def test_duplicate_native_point_fatal_rows_are_ambiguous_even_at_same_time(self):
        self.bridge();events=self.source_events();events.append(dict(events[-1]))
        self.save_source(events);self.repin()
        with self.assertRaisesRegex(ValueError,'unique native fatal'):
            self.run_validator()

    def test_native_damage_without_killed_target_cannot_bridge_death(self):
        self.bridge();events=self.source_events();events[-1]['payload']['DamageKilledTarget']=False
        self.save_source(events);self.repin()
        with self.assertRaisesRegex(ValueError,'unique native fatal'):
            self.run_validator()

    def test_different_damager_state_cannot_bridge_matching_credit(self):
        self.bridge();events=self.source_events();events[-1]['payload']['DamagerPlayerState']=2001
        self.save_source(events);self.repin()
        with self.assertRaisesRegex(ValueError,'unique native fatal'):
            self.run_validator()

    def test_unconsumed_native_kill_rpc_is_rejected(self):
        self.bridge();events=self.source_events();events.append(dict(type='rpc_received',time_ms=500,actor_net_guid=1002,
            function_name='MulticastNotifyKilledEnemy',payload=dict(KillerCharacter=1002,KilledCharacter=1003)))
        self.save_source(events);self.repin()
        with self.assertRaisesRegex(ValueError,'all native kill RPCs consumed'):
            self.run_validator()

    def test_fallback_death_cannot_bypass_terminal_lifecycle_without_kill_rpc(self):
        self.bridge();self.terminal(1);events=self.source_events()
        for event in events:
            if event.get('function_name')=='MulticastNotifyDamage_Point':event['time_ms']=250
        self.save_source(events)
        envelope=[json.loads(line) for line in self.fixture.envelope.read_text().splitlines()]
        envelope[-1]['time_ms']=249;self.fixture.envelope.write_text(''.join(json.dumps(row)+'\n' for row in envelope))
        data=self.read('match-data.json');kill=data['kills'][0]
        kill['time_ms']=250;kill['evidence']['fatal_damage']['time_ms']=250;kill['evidence']['envelope']['time_ms']=249
        for event in data['events']:
            if event['kind'] in ('Kill','Death'):event['time_ms']=250
        data['players'][1]['alive']=[[1,249]]
        self.write('match-data.json',data);self.repin()
        with self.assertRaisesRegex(ValueError,'correlated.*terminal|death.*terminal'):
            self.run_validator()

    def test_prefiltered_irrelevant_events_still_enforce_time_bounds_and_count(self):
        self.fixture.setUp();self.fixture.build(death_case='rpc');self.root=self.fixture.base/'match'
        for bad_time in (-1, 100.5, 1002):
            with self.subTest(bad_time=bad_time):
                events=self.source_events()
                events.append(dict(type='export_group_received',time_ms=bad_time,actor_net_guid=9999,object_net_guid=9999,
                    export_group_path='/Script/Fixture.UnrelatedComponent',payload=dict(UnrelatedValue=1)))
                self.save_source(events);self.repin()
                with self.assertRaisesRegex(ValueError,'source event time bounds'):
                    self.run_validator()
                events.pop();self.save_source(events);self.repin()


if __name__=='__main__':unittest.main()
