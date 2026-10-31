"""Small stager identity/dependency tests; no decoder, GPU or app is involved."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import struct
import sys
import tempfile
import unittest

ROOT = next(p for p in Path(__file__).resolve().parents if (p / 'AGENTS.md').is_file())
STAGER = Path(__file__).with_name('stage_replay_pack.py')

def digest(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()

def write(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value), encoding='utf-8')
    return path

class StageLayerTests(unittest.TestCase):
    def setUp(self):
        tmp = ROOT / '.local/tmp'; tmp.mkdir(parents=True, exist_ok=True)
        self.temp = tempfile.TemporaryDirectory(prefix='stage-layer-test-', dir=tmp)
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.replay = self.root / 'fixture.vrf'; self.replay.write_bytes(b'read-only fixture replay')
        self.sha = digest(self.replay)
        self.match = self.root / 'match'
        self.data = {'schema':'mvm-match-data-1','source_replay_sha256':self.sha,'duration_ms':1000,
            'replay_build':'fixture-build','events':[],'players':[],'rounds':[],'kills':[],
            'counts':{'track_samples':0},'supported_segments':[]}
        write(self.match / 'match-data.json', self.data)
        (self.match / 'player-tracks.bin').write_bytes(b'tracks')
        write(self.match / 'gunfire.json', {'count':0,'events':[]})
        write(self.match / 'manifest.json', {'outputs':{n:{'sha256':digest(self.match/n)} for n in ('match-data.json','player-tracks.bin','gunfire.json')}})

    def stage(self, *args):
        env = os.environ | {'TEMP':str(ROOT/'.local/tmp'),'TMP':str(ROOT/'.local/tmp')}
        run = subprocess.run([sys.executable,'-B',str(STAGER),str(self.root/'pack'),'--replay',str(self.replay),'--match',str(self.match),'--map-codename','Fixture','--map-name','Fixture',*map(str,args)],capture_output=True,text=True,env=env,timeout=10)
        return run

    def death(self):
        return write(self.root/'death.json', {'schema':'mvm-death-data-1','source_replay_sha256':self.sha,
          'match_data_sha256':digest(self.match/'match-data.json'),'count':0,'records':[]})

    def drop(self):
        return write(self.root/'drops.json', {'schema':'mvm-dropped-weapons-1','source_replay_sha256':self.sha,
          'source_match_sha256':digest(self.match/'match-data.json'),'duration_ms':1000,
          'extraction':{'complete':True,'coverage_end_ms':1000,'outcome':'traversal_completed'},
          'coordinates':{'spawn_location_scale_to_cm':1,'replicated_movement_location_scale_to_cm':100,'linear_velocity_scale_to_cm_s':1,'movement_location_scale_validated':True},
          'actors':[],'chains':[],'orphans':[],'counts':{'actors':0,'chains':0,'movement_samples':0}})

    def audio(self):
        folder = self.root/'audio'
        captured = write(folder/'captured-events.json', {'schema':'mvm-native-audio-events-1','source_replay_sha256':self.sha,'source_replay_build':'fixture-build','duration_ms':1000,'capture_complete':True,'reached_eof':True,'events':[]})
        encoded = folder/'bank/encoded.wem'; encoded.parent.mkdir(parents=True,exist_ok=True);encoded.write_bytes(b'encoded')
        pcm = folder/'bank/pcm.wav'
        samples = struct.pack('<ff', .25, -.25)
        fmt = struct.pack('<HHIIHH', 3, 2, 48000, 48000*8, 8, 32)
        pcm.write_bytes(b'RIFF'+struct.pack('<I',36+len(samples))+b'WAVEfmt '+struct.pack('<I',len(fmt))+fmt+b'data'+struct.pack('<I',len(samples))+samples)
        bank = write(folder/'bank/catalog.json', {'schema':'native-replay-audio-bank/1','source_replay_sha256':self.sha,'source_replay_build':'fixture-build','production_event_mapping_allowed':True,
            'clips':[{'clip_id':'fixture','encoded_path':'encoded.wem','encoded_sha256':digest(encoded),'pcm_path':'pcm.wav','pcm_file_sha256':digest(pcm),'sample_format':'Float32','wave_format_tag':3,'bits_per_sample':32,'sample_rate':48000,'channels':2,'frame_count':1,'sample_data_bytes':8,'pcm_data_sha256':hashlib.sha256(samples).hexdigest()}],'event_variant_memberships':[]})
        return write(folder/'session.json', {'schema':'native-replay-audio-session/1','source_replay_sha256':self.sha,'source_replay_build':'fixture-build','timeline_sample_rate':48000,'duration_frames':48000,'resolution_policy_id':'fixture','listener_policy_id':'fixture',
            'captured_events':{'file':'captured-events.json','sha256':digest(captured)},'bank_catalog':{'file':'bank/catalog.json','sha256':digest(bank)},'counts':{'captured':0,'playable':0,'unresolved':0},'events':[]})

    def test_stages_deaths_and_drops_with_derived_counts(self):
        result=self.stage('--deaths',self.death(),'--dropped-weapons',self.drop())
        self.assertEqual(0,result.returncode,result.stderr)
        manifest=json.loads((self.root/'pack/replay-manifest.json').read_text())
        self.assertEqual({'recorded':0},manifest['layers']['deaths']['counts'])
        self.assertEqual({'actors':0,'chains':0,'movement_samples':0},manifest['layers']['dropped_weapons']['counts'])
        self.assertIsNone(manifest['conventions'])

    def test_death_rejects_different_match_pin(self):
        death=self.death();value=json.loads(death.read_text());value['match_data_sha256']='f'*64;write(death,value)
        result=self.stage('--deaths',death)
        self.assertNotEqual(0,result.returncode)
        self.assertIn('deaths match identity mismatch',result.stderr)
        self.assertFalse((self.root/'pack/replay-manifest.json').exists())

    def test_drop_rejects_partial_traversal(self):
        drop=self.drop();value=json.loads(drop.read_text());value['extraction']['complete']=False;write(drop,value)
        result=self.stage('--dropped-weapons',drop)
        self.assertNotEqual(0,result.returncode)
        self.assertIn('coverage',result.stderr)

    def test_missing_layers_remain_explicitly_absent(self):
        result=self.stage()
        self.assertEqual(0,result.returncode,result.stderr)
        manifest=json.loads((self.root/'pack/replay-manifest.json').read_text())
        for layer in ('deaths','dropped_weapons','native_audio'):
            self.assertIn(layer,manifest['absent_layers'])
            self.assertNotIn(layer,manifest['layers'])

    def test_audio_copies_pinned_companions_and_preserves_bytes(self):
        audio=self.audio();result=self.stage('--audio',audio)
        self.assertEqual(0,result.returncode,result.stderr)
        manifest=json.loads((self.root/'pack/replay-manifest.json').read_text())
        layer=manifest['layers']['native_audio']
        self.assertEqual({'captured':0,'playable':0,'unresolved':0},layer['counts'])
        staged=self.root/'pack'/layer['file']
        self.assertEqual(digest(audio),digest(staged))
        self.assertEqual(b'encoded',(staged.parent/'bank/encoded.wem').read_bytes())
        self.assertEqual((audio.parent/'bank/pcm.wav').read_bytes(),(staged.parent/'bank/pcm.wav').read_bytes())
        self.assertEqual(4,len(layer['dependencies']))

    def test_audio_rejects_dependency_escape(self):
        audio=self.audio();value=json.loads(audio.read_text());value['captured_events']['file']='../fixture.vrf';value['captured_events']['sha256']=self.sha;write(audio,value)
        result=self.stage('--audio',audio)
        self.assertNotEqual(0,result.returncode)
        self.assertIn('escapes',result.stderr)

    def test_audio_rejects_corrupt_dependency(self):
        audio=self.audio();(audio.parent/'bank/pcm.wav').write_bytes(b'corrupt')
        result=self.stage('--audio',audio)
        self.assertNotEqual(0,result.returncode)
        self.assertIn('pin',result.stderr)

    def test_audio_rejects_pinned_non_pcm_file(self):
        audio=self.audio();pcm=audio.parent/'bank/pcm.wav';pcm.write_bytes(b'not a WAV')
        bank=audio.parent/'bank/catalog.json';catalog=json.loads(bank.read_text());catalog['clips'][0]['pcm_file_sha256']=digest(pcm);write(bank,catalog)
        value=json.loads(audio.read_text());value['bank_catalog']['sha256']=digest(bank);write(audio,value)
        result=self.stage('--audio',audio)
        self.assertNotEqual(0,result.returncode)
        self.assertIn('PCM',result.stderr)

if __name__=='__main__':unittest.main()
