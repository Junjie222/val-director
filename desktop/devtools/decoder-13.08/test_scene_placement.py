"""Synthetic placement/calibration cases; real owned integration is separate."""
import copy,json,unittest
from owned_frame_feed import normalize_report,track_json
from test_owned_frame_feed import report
from scene_placement import bind_track,preview_packet

class PlacementTests(unittest.TestCase):
    def fixture(self):
        feed=report();track=normalize_report(feed)
        return json.loads(json.dumps(track_json(feed,track))),feed,track
    def test_exact_sample_reports_basis_without_camera_guess(self):
        doc,feed,track=self.fixture();p=preview_packet(doc,track,100)
        self.assertEqual(p['actor_origin_ue_cm'],(2,3,4))
        self.assertEqual(p['actor_origin_native_basis_cm'],(3,2,4))
        self.assertEqual(p['movement_evidence'],'observed')
        self.assertIsNone(p['actor_scene_position_cm'])
        self.assertIsNone(p['camera_pose']);self.assertIsNone(p['body_rotation'])
        self.assertIsNone(p['first_person_rig_pose'])
        self.assertFalse(p['frame_renderable']);self.assertFalse(p['first_person_frame_rendered'])
        self.assertIn('authorized_matching_map_scene',p['missing_inputs'])
        self.assertIn('verified_camera_eye_and_lens',p['missing_inputs'])
    def test_midpoint_and_backwards_preview_are_repeatable(self):
        doc,feed,track=self.fixture();first=preview_packet(doc,track,105)
        self.assertEqual(first['actor_origin_ue_cm'],(7,3,4))
        self.assertEqual(first['movement_evidence'],'interpolated')
        for time in (110,100,99,105):preview_packet(doc,track,time)
        self.assertEqual(first,preview_packet(doc,track,105))
    def test_missing_track_coverage_is_explicit(self):
        doc,feed,track=self.fixture();p=preview_packet(doc,track,111)
        self.assertIsNone(p['actor_origin_ue_cm']);self.assertIn('observed_actor_coverage_at_time',p['missing_inputs'])
    def test_numeric_registration_is_estimate_with_same_map(self):
        doc,feed,track=self.fixture()
        registration=dict(kind='numeric-development',map_id=doc['raw_map'],world_landmarks_ue_cm=[[0,0,0],[10,0,0],[0,10,0],[0,0,10]],scene_landmarks_cm=[[1,2,3],[1,12,3],[11,2,3],[1,2,13]],tolerance_cm=.01)
        p=preview_packet(doc,track,100,registration)
        self.assertEqual(p['actor_scene_position_cm'],(4,4,7))
        self.assertTrue(p['numeric_registration']['passed'])
        self.assertFalse(p['numeric_registration']['real_frame_validated'])
        self.assertFalse(p['frame_renderable'])
    def test_mismatch_and_bad_landmark_fit_refused(self):
        doc,feed,track=self.fixture()
        registration=dict(kind='numeric-development',map_id='/Game/Maps/Other/Other',world_landmarks_ue_cm=[[0,0,0],[10,0,0],[0,10,0],[0,0,10]],scene_landmarks_cm=[[0,0,0],[0,10,0],[10,0,0],[0,0,10]],tolerance_cm=.01)
        with self.assertRaises(ValueError):preview_packet(doc,track,100,registration)
        registration['map_id']=doc['raw_map'];registration['scene_landmarks_cm'][-1]=[0,0,30]
        with self.assertRaises(ValueError):preview_packet(doc,track,100,registration)
    def test_document_is_recomputed_from_bound_feed(self):
        doc,feed,track=self.fixture();self.assertEqual(bind_track(doc,feed),track)
        for key,value in [('source_sha256','b'*64),('raw_map','other'),('actor_guid',9)]:
            altered=copy.deepcopy(doc);altered[key]=value
            with self.subTest(key=key),self.assertRaises(ValueError):bind_track(altered,feed)
        altered=copy.deepcopy(doc);altered['samples'][0]['position_cm'][0]=99
        with self.assertRaises(ValueError):bind_track(altered,feed)
    def test_timestamp_nonfinite_refused(self):
        doc,feed,track=self.fixture()
        for value in (float('nan'),float('inf'),True):
            with self.subTest(value=value),self.assertRaises(ValueError):preview_packet(doc,track,value)
    def test_tick_reset_preview_does_not_bridge(self):
        feed=report();feed['FollowingCandidateSamples'][0]['Timestamp']=3
        track=normalize_report(feed);doc=track_json(feed,track)
        self.assertIsNone(preview_packet(doc,track,105)['actor_origin_ue_cm'])
if __name__=='__main__':unittest.main()
