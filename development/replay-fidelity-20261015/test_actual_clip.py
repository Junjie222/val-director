from pathlib import Path
import json,sys,unittest,struct,hashlib
ROOT=Path(__file__).resolve().parent
DATA=ROOT/'bundle/playback-data'
sys.path.insert(0,str(ROOT/'desktop/tools'))
from actor_tracks import normalize,seek
class ActualClipTests(unittest.TestCase):
 def test_motion_is_exact_source_normalization(self):
  clip=json.loads((DATA/'owned-replay-clip.json').read_text(encoding='utf-8'));raw=json.loads((DATA/'source-selected-movement.json').read_text(encoding='utf-8'));events=json.loads((DATA/'source-selected-events.json').read_text(encoding='utf-8'));samples=normalize(raw,events=events['lifecycle'])[1510]
  self.assertEqual(len(samples),768)
  for a,b in zip(samples,clip['Samples']):
   self.assertEqual((a.time_ms,a.server_tick,a.position_cm,a.view_yaw_deg,a.view_pitch_deg),(b['TimeMs'],b['ServerTick'],tuple(b['PositionCm']),b['Yaw'],b['Pitch']))
  self.assertTrue(all(s.active for s in samples));self.assertEqual(len({s.segment for s in samples}),1)
  self.assertEqual((clip['StartMs'],clip['EndMs']),(48005,53998));self.assertLessEqual(max(b.time_ms-a.time_ms for a,b in zip(samples,samples[1:])),8)
  self.assertIsNone(seek(samples,48004));self.assertIsNone(seek(samples,53999))
 def test_events_bind_real_components_and_lifecycle(self):
  c=json.loads((DATA/'owned-replay-clip.json').read_text(encoding='utf-8'));d=json.loads((DATA/'source-selected-events.json').read_text(encoding='utf-8'))
  self.assertEqual([(e['TimeMs'],e['Value']) for e in c['Events'] if e['Kind']=='magazine'],[(27787,8),(50841,7)])
  self.assertEqual([(e['TimeMs'],e['Value']) for e in c['Events'] if e['Kind']=='bolt'],[(50123,1),(50857,0)])
  self.assertEqual(d['equipment'][0]['payload']['NewCurrentEquippable'],3446)
  self.assertEqual(d['shot'][0]['shot']['firing_player_state'],146);self.assertEqual(d['shot'][0]['shot']['equippable']['net_guid'],3446)
  self.assertEqual(d['shot'][0]['time_ms'],50841);self.assertEqual(d['shot'][0]['shot']['start_movement_time'],50.83355)
 def test_original_scene_payload_is_preserved_and_stone_image_is_added(self):
  old=(ROOT/'bundle/sample-project/scenes/41a9bf82e5d1c829a86ed074174af119f983bf7746f45924c15cf964bb36c6f6.glb').read_bytes();new=(DATA/'B Site Replay Slice.glb').read_bytes();a=struct.unpack_from('<I',old,12)[0];b=struct.unpack_from('<I',new,12)[0]
  self.assertEqual(hashlib.sha256(old).hexdigest(),'41a9bf82e5d1c829a86ed074174af119f983bf7746f45924c15cf964bb36c6f6')
  self.assertEqual(hashlib.sha256(new).hexdigest(),'2534c8362b2683a43d1820b4e03f0ff433fda70d21ca7c596edbfbb19c3d3c15')
  self.assertEqual(old[28+a:],new[28+b:28+b+len(old[28+a:])]);doc=json.loads(new[20:20+b]);self.assertEqual(len(doc['images']),21);self.assertEqual(doc['asset']['extras']['mvmReplayBoltNode'],13)
  self.assertFalse(doc['asset']['extras']['CompleteReplayPlayback']);self.assertFalse(doc['asset']['extras']['StaticSnapshot'])
if __name__=='__main__':unittest.main()
