import gzip
import json
from pathlib import Path
import tempfile
import unittest
import build_stream_movement_state as producer

ROOT=Path(__file__).resolve().parents[2]
class MovementTests(unittest.TestCase):
    def setUp(self):
        temp=ROOT/'.local/tmp'; temp.mkdir(parents=True,exist_ok=True)
        self.tmp=tempfile.TemporaryDirectory(dir=temp); self.addCleanup(self.tmp.cleanup)
        self.root=Path(self.tmp.name); self.export=self.root/'export'; self.export.mkdir()
        self.match={'schema':'mvm-match-data-1','source_replay_sha256':'b'*64,'duration_ms':1000,
            'players':[dict(index=i,character_guid=100+i) for i in range(10)]}
        self.events=[dict(type='export_group_received',is_actor=True,actor_net_guid=100+i,time_ms=i,
            packet_id=i,export_group_path='/Game/Characters/Test/Test_PC.Test_PC_C',payload={'ReplicatedMovementMode':1}) for i in range(10)]
    def run_case(self,schema=9,compressed=False):
        (self.root/'match.json').write_text(json.dumps(self.match))
        (self.export/'manifest.json').write_text(json.dumps(dict(schema_version=schema,source_sha256='b'*64,
            duration_ms=1000,parse_status='completed',total_diagnostic_count=0,counts={'events':len(self.events)})))
        raw=''.join(json.dumps(e)+'\n' for e in self.events).encode()
        path=self.export/('events.ndjson.gz' if compressed else 'events.ndjson')
        path.write_bytes(gzip.compress(raw) if compressed else raw)
        result=producer.build(self.export,self.root/'match.json',self.root/'out',self.root)
        self.evidence=json.loads((self.root/'out/movement-observations.json').read_text())
        return result
    def test_raw_bytes_exact_source_lines_and_packet_preserved(self):
        self.events[2]['payload']['ReplicatedMovementMode']=3
        result=self.run_case()
        self.assertEqual(result['status'],'ready')
        self.assertEqual(self.evidence['raw_fields'][2],dict(actor=102,time_ms=2,mode_raw=3,packet=2,line=3))
        self.assertFalse(self.evidence['mode_packing_validated'])
    def test_schema8_gzip(self):
        result=self.run_case(8,True)
        self.assertEqual(result['status'],'ready')
        self.assertTrue(result['source_events']['compressed'])
    def test_unknown_packed_byte_is_retained_not_masked(self):
        self.events[2]['payload']['ReplicatedMovementMode']=131
        result=self.run_case()
        self.assertEqual(result['status'],'ready'); self.assertIn('layer',result)
        self.assertEqual(self.evidence['raw_fields'][2]['mode_raw'],131)
    def test_absent_field_not_invented(self):
        self.events[2]['payload']={}
        result=self.run_case()
        self.assertEqual(result['observed_rows'],9); self.assertEqual(result['status'],'ready')
    def test_replacement_pawns_do_not_inherit_wrong_character_intervals(self):
        self.match['players'][0]['actor_generations']=[dict(character_guid=100,start_ms=0,end_ms=499),dict(character_guid=999,start_ms=600,end_ms=1000)]
        self.events[0]['actor_net_guid']=999
        self.events[0]['time_ms']=600
        result=self.run_case()
        self.assertEqual(result['status'],'ready')
        self.assertEqual(self.evidence['raw_fields'][0]['actor'],999)
    def test_non_player_actor_not_promoted(self):
        self.events.append(dict(self.events[0],actor_net_guid=9999))
        result=self.run_case()
        self.assertEqual(result['status'],'ready');self.assertEqual(result['non_roster_mode_observations'],1)
    def test_component_field_cannot_masquerade_as_actor(self):
        self.events[0]['is_actor']=False
        result=self.run_case()
        self.assertEqual((result['status'],result['observed_rows'],result['dropped_rows']['invalid']),('ready',9,1))
    def test_boolean_not_a_byte(self):
        self.events[0]['payload']['ReplicatedMovementMode']=True
        result=self.run_case()
        self.assertEqual((result['status'],result['observed_rows'],result['dropped_rows']['invalid']),('ready',9,1))
    def test_foreign_replay_rejected(self):
        self.match['source_replay_sha256']='c'*64
        with self.assertRaises(ValueError):self.run_case()
    def test_outside_owned_root_rejected(self):
        with self.assertRaises(ValueError):producer.build(self.export,self.root/'match.json',self.root.parent/'escape',self.root)
    def test_row_bound(self):
        from unittest.mock import patch
        with patch.object(producer,'MAX_ROWS',2):
            with self.assertRaises(ValueError):self.run_case()

    def test_ready_output_can_be_consumed_by_pinned_staging_bridge(self):
        import stage_replay_pack
        self.run_case()
        selected=stage_replay_pack.supplemental_layers(self.root/'out/supplemental-layers.json',
            self.match['source_replay_sha256'],producer.sha(self.root/'match.json'))
        self.assertEqual(selected,{'movement_state':self.root/'out/movement-state-data.json'})

    def test_unavailable_has_no_staging_receipt(self):
        self.events=[]
        self.run_case()
        self.assertFalse((self.root/'out/supplemental-layers.json').exists())
    def test_layer_validator_preserves_unknown_mode(self):
        self.run_case()
        path=self.root/'out/movement-state-data.json'
        data=json.loads(path.read_text());data['raw_fields'][0]['mode_raw']=131
        path.write_text(json.dumps(data))
        self.assertEqual(producer.validate_layer(path,self.match,producer.sha(self.root/'match.json')),{'rows':10})

    def test_layer_validator_rejects_duplicate_source_provenance(self):
        self.run_case()
        path=self.root/'out/movement-state-data.json'
        data=json.loads(path.read_text());data['raw_fields'][1]['line']=data['raw_fields'][0]['line']
        path.write_text(json.dumps(data))
        with self.assertRaises(ValueError):producer.validate_layer(path,self.match,producer.sha(self.root/'match.json'))

    def test_observation_in_generation_gap_is_dropped(self):
        self.match['players'][0]['actor_generations']=[dict(character_guid=100,start_ms=0,end_ms=499),dict(character_guid=999,start_ms=600,end_ms=1000)]
        self.events[0]['time_ms']=550
        result=self.run_case()
        self.assertEqual((result['status'],result['dropped_rows']['outside_pawn_lifetime']),('ready',1))
        self.assertNotIn(550,[r['time_ms'] for r in self.evidence['raw_fields'] if r['actor']==100])

    def test_duplicate_generation_owner_rejected(self):
        self.match['players'][0]['actor_generations']=[dict(character_guid=100,start_ms=0,end_ms=499),dict(character_guid=101,start_ms=600,end_ms=1000)]
        with self.assertRaises(ValueError):self.run_case()

    def test_overlapping_generations_rejected(self):
        self.match['players'][0]['actor_generations']=[dict(character_guid=100,start_ms=0,end_ms=600),dict(character_guid=999,start_ms=600,end_ms=1000)]
        with self.assertRaises(ValueError):self.run_case()

    def test_the_last_of_two_modes_in_one_millisecond_is_kept(self):
        event=dict(self.events[0]);event['payload']={'ReplicatedMovementMode':3}
        self.events.append(event)
        result=self.run_case()
        self.assertEqual((result['status'],result['dropped_rows']['repeated_time']),('ready',1))
        self.assertEqual([r['mode_raw'] for r in self.evidence['raw_fields'] if r['actor']==self.events[-1]['actor_net_guid'] and r['time_ms']==self.events[-1]['time_ms']],[self.events[-1]['payload']['ReplicatedMovementMode']])
    def test_null_optional_lifecycle_fields_preserve_default_span(self):
        self.match['players'][0]['actor_lifecycle']=None
        self.match['players'][0]['actor_generations']=None
        result=self.run_case()
        self.assertEqual(result['status'],'ready')
        self.assertEqual(self.evidence['players'][0]['actor_generations'],[dict(character_guid=100,start_ms=0,end_ms=1000)])

    def test_terminal_lifecycle_does_not_extend_to_match_end(self):
        self.match['players'][0]['actor_lifecycle']={'available_until_ms':99,'destroyed_ms':100}
        self.run_case()
        self.assertEqual(self.evidence['players'][0]['actor_generations'][0]['end_ms'],99)

    def test_legacy_v1_validation_remains_supported(self):
        self.run_case()
        path=self.root/'out/movement-state-data.json'
        data=json.loads(path.read_text());data['schema']='mvm-recorded-movement-modes-1';data.pop('players')
        path.write_text(json.dumps(data))
        self.assertEqual(producer.validate_layer(path,self.match,producer.sha(self.root/'match.json')),{'rows':10})
