"""Original numeric calibration fixtures are synthetic; header checks use real public VRFs."""
import json,math,sys,tempfile,unittest
from pathlib import Path
sys.path.insert(0,str(Path(__file__).parent))
from frame_coordinates import ue_to_native_cm,packed_direction_native,validate_landmarks,first_person_gaps,read_map_header,project_landmark,validate_reference_pixels
PROJECT=Path(r'C:\Users\USER\Documents\code\01_My_Projects\WIP\Valorant-MVM')

class Coordinates(unittest.TestCase):
 def test_real_harbor_origin_is_not_eye(self):
  self.assertEqual(ue_to_native_cm((2416.1,-9461.97,400.3)),(-9461.97,2416.1,400.3))
 def test_cardinal_axes_and_pitch(self):
  for yaw,expected in [(0,(0,1,0)),(90,(1,0,0)),(180,(0,-1,0)),(270,(-1,0,0))]:
   for a,b in zip(packed_direction_native(yaw,0),expected):self.assertAlmostEqual(a,b)
  self.assertAlmostEqual(packed_direction_native(0,90)[2],1)
 def test_centimetre_distances_survive_handedness_conversion(self):
  a=(10,-5,8);b=(70,75,8);x=ue_to_native_cm(a);y=ue_to_native_cm(b)
  self.assertAlmostEqual(math.dist(x,y),100);self.assertAlmostEqual(math.dist(a,b),100)
 def test_nonfinite_and_wrong_dimension_refused(self):
  for value in [(1,2),(1,float('nan'),2),(1,2,float('inf'))]:
   with self.assertRaises(ValueError):ue_to_native_cm(value)

class Registration(unittest.TestCase):
 def setUp(self):
  self.world=[(0,0,0),(100,0,0),(0,100,0),(0,0,100),(100,100,100)]
  # Explicit synthetic transform after UE->native conversion: 90deg rotation,
  # scale 2, translation (1000,2000,3000). Not an actual map calibration.
  self.model=[(1000-2*x,2000+2*y,3000+2*z) for x,y,z in self.world]
 def test_known_registration_and_held_out_landmarks(self):
  r=validate_landmarks(self.world,self.model,'/Game/Maps/Test/Test','/Game/Maps/Test/Test',.001)
  self.assertTrue(r['passed']);self.assertEqual(r['fit_anchors'],3);self.assertEqual(r['held_out_landmarks'],2);self.assertAlmostEqual(r['scale'],2);self.assertLess(r['max_error_cm'],1e-9)
 def test_wrong_map_refused_before_fit(self):
  with self.assertRaisesRegex(ValueError,'Map identity'):validate_landmarks(self.world,self.model,'Pitt','Haven',.1)
 def test_held_out_landmark_detects_bad_registration(self):
  self.model[3]=(self.model[3][0]+40,*self.model[3][1:]);r=validate_landmarks(self.world,self.model,'test','test',1)
  self.assertFalse(r['passed']);self.assertAlmostEqual(r['max_error_cm'],40)
 def test_three_fit_points_cannot_claim_validation(self):
  with self.assertRaisesRegex(ValueError,'held-out'):validate_landmarks(self.world[:3],self.model[:3],'test','test',1)
 def test_planar_landmarks_cannot_validate_vertical_handedness(self):
  world=[(0,0,0),(100,0,0),(0,100,0),(100,100,0)];model=[(y,x,z) for x,y,z in world]
  with self.assertRaisesRegex(ValueError,'non-coplanar'):validate_landmarks(world,model,'test','test',1)
 def test_collinear_fit_refused(self):
  self.world[2]=(200,0,0)
  with self.assertRaisesRegex(ValueError,'collinear'):validate_landmarks(self.world,self.model,'test','test',1)
 def test_nonuniform_or_sheared_correspondences_fail(self):
  self.model[2]=(self.model[2][0]+20,*self.model[2][1:]);self.assertFalse(validate_landmarks(self.world,self.model,'test','test',1)['passed'])

class Readiness(unittest.TestCase):
 def test_raw_position_and_weapon_prop_are_insufficient(self):
  gaps=first_person_gaps({'actor_origin_cm':(0,0,0),'weapon_mesh':True})
  self.assertIn('posed_first_person_arms_and_weapon_rig',gaps);self.assertIn('camera_eye_world_cm',gaps);self.assertIn('world_horizontal_fov_degrees',gaps)
 def test_unknown_view_rotation_cannot_be_silently_substituted(self):
  gaps=first_person_gaps({'packed_movement_angles':(0,0),'actor_spawn_rotation':(0,0,0)})
  self.assertIn('validated_camera_world_rotation',gaps)
 def test_invalid_lens_eye_and_synthetic_numeric_fit_stay_missing(self):
  gaps=first_person_gaps({'world_horizontal_fov_degrees':0,'camera_eye_world_cm':(0,0,float('nan')),'real_reference_landmark_validation':{'passed':True,'real_frame_validated':False}})
  for name in ('world_horizontal_fov_degrees','camera_eye_world_cm','real_reference_landmark_validation'):self.assertIn(name,gaps)

class HeaderEvidence(unittest.TestCase):
 def test_four_real_headers_match_upstream_snapshots(self):
  pairs={'13_00':'12974d2b-848f-490d-80ba-5f03a033c2d5.13_00','12_11':'5c673443-5bdc-4576-b416-aab3f62471a5.12_11','12_10':'9f8b32c5-c243-41ec-bbbb-832582edf652.12_10','12_08':'c96127a8-f003-48db-a2cd-9c71de5aba15.12_08'}
  for version,name in pairs.items():
   actual=read_map_header(PROJECT/'test-data/public-vrf'/(name+'.vrf'))
   expected=json.loads((PROJECT/'test-data/public-vrf/metadata-snapshots'/('ReplayReaderIntegrationTests.ReadReplayHeader_'+version+'_MatchesSnapshot.snap')).read_text(encoding='utf-8-sig'))['Header']['LevelNamesAndTimes']
   self.assertEqual(actual['levels'],[{'path':v['LevelName'],'time_ms':v['TimeInMs']} for v in expected])
 def test_malformed_magic_refused_without_payload_access(self):
  with tempfile.TemporaryDirectory(dir=Path(__file__).parent) as root:
   Path(root).resolve().relative_to(Path(__file__).parent.resolve())
   path=Path(root)/'bad.vrf';path.write_bytes(b'wrong header')
   with self.assertRaises(ValueError):read_map_header(path)

class Projection(unittest.TestCase):
 def test_explicit_horizontal_lens_and_z_up_pixels(self):
  p=project_landmark((50,100,0),(0,0,0),(0,0,0),90,400,200);self.assertAlmostEqual(p['x'],300);self.assertAlmostEqual(p['y'],100)
  p=project_landmark((0,100,50),(0,0,0),(0,0,0),90,400,200);self.assertAlmostEqual(p['y'],0)
 def test_roll_and_eye_translation_are_not_discarded(self):
  p=project_landmark((50,100,0),(0,0,0),(0,0,90),90,400,200);self.assertAlmostEqual(p['x'],200);self.assertAlmostEqual(p['y'],0)
  p=project_landmark((50,100,0),(50,0,0),(0,0,0),90,400,200);self.assertAlmostEqual(p['x'],200)
 def test_bad_reference_pixel_catches_wrong_pose(self):
  landmarks=[(-50,100,0),(50,100,0),(0,100,25),(0,100,-25)];pixels=[(100,100),(300,100),(200,50),(200,150)]
  result=validate_reference_pixels(landmarks,pixels,(0,0,0),(0,0,0),90,400,200,.01);self.assertTrue(result['passed']);self.assertFalse(result['real_frame_validated'])
  self.assertFalse(validate_reference_pixels(landmarks,pixels,(20,0,0),(0,0,0),90,400,200,1)['passed'])
 def test_missing_lens_eye_or_behind_camera_refused(self):
  for point,eye,fov in [((0,100,0),(0,0,0),None),((0,100,0),None,90),((0,-100,0),(0,0,0),90)]:
   with self.assertRaises(ValueError):project_landmark(point,eye,(0,0,0),fov,400,200)

if __name__=='__main__':unittest.main(verbosity=2)
