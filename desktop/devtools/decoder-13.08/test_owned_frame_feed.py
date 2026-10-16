"""Original synthetic adapter tests; these are not actual replay fixtures."""
import copy
import unittest
from owned_frame_feed import normalize_report, seek, track_json


def sample(time=100, packet=10, x=2, tick=4):
    return dict(TimeMs=time, PacketId=packet, UpdateIndex=0, MoveIndex=0,
                ActorGuid=7, PositionCm=dict(X=x, Y=3, Z=4),
                ReplicatedYaw=359.9945068359375, ReplicatedPitch=0,
                RawYaw=65535, RawPitch=0, Timestamp=tick,
                MovementState=0, MoveType=0, Velocity=None, ErrorSentinel=False,
                ActualCameraPoseVerified=False)


def report():
    return dict(SchemaVersion=1, Passed=True,
                ParserCommit='e86ec408f2b89ea7ddca88ffae03113781d7c482',
                SourceSha256='a'*64, SourceBytes=123, Status='Completed',
                Branch='++Ares-Core+release-13.08',
                Map=[dict(LevelName='/Game/Maps/Pitt/Pitt', TimeInMs=0)],
                TotalDiagnosticCount=0, SuppressedDiagnosticCount=0,
                PacketStats=dict(MalformedPacketCount=0, PartialErrorCount=0),
                FirstPersonFrameRendered=False,
                Candidate=dict(TimeMs=100, CharacterGuid=7,
                    SelectedEquippable=dict(Guid=8, TimeMs=90),
                    Weapon=dict(NetGuid=8, Name='Synthetic test weapon'),
                    Movement=sample(), CameraEyeWorldCm=None,
                    WorldFov=None, ViewmodelPose=None),
                FollowingCandidateSamples=[sample(110, 11, 12, 5)],
                CandidateBoundaryEvents=[])


class SyntheticFeedTests(unittest.TestCase):
    def test_observed_pose_and_interpolated_estimate(self):
        track=normalize_report(report())
        self.assertEqual(seek(track,100).position_cm,(2,3,4))
        self.assertEqual(seek(track,100).evidence,'observed')
        self.assertEqual(seek(track,105).position_cm,(7,3,4))
        self.assertEqual(seek(track,105).evidence,'interpolated')
        self.assertIsNone(seek(track,99))
        self.assertIsNone(seek(track,111))

    def test_seek_order_and_duplicate_wire_rows(self):
        r=report(); r['FollowingCandidateSamples']*=2
        first=normalize_report(r)
        r['FollowingCandidateSamples'].reverse()
        self.assertEqual(first,normalize_report(r))
        expected={t:seek(first,t) for t in (100,105,110,99)}
        self.assertEqual(expected,{t:seek(first,t) for t in (99,110,105,100)})

    def test_conflicting_wire_key_refused(self):
        r=report(); extra=copy.deepcopy(r['FollowingCandidateSamples'][0]);extra['PositionCm']['X']=99
        r['FollowingCandidateSamples'].append(extra)
        with self.assertRaises(ValueError):normalize_report(r)

    def test_destruction_cuts_seek(self):
        r=report();r['CandidateBoundaryEvents']=[dict(type='actor_closed',actor_net_guid=7,time_ms=106,packet_id=11,reason='destroyed')]
        track=normalize_report(r)
        self.assertIsNone(seek(track,105));self.assertIsNone(seek(track,110))

    def test_tick_reset_and_large_gap_not_smoothed(self):
        for value in (sample(110,11,12,3),sample(500,11,12,5)):
            r=report();r['FollowingCandidateSamples']=[value]
            self.assertIsNone(seek(normalize_report(r),105))

    def test_scope_transport_and_camera_gates(self):
        mutations=[('SchemaVersion',2),('Passed',False),('ParserCommit','new'),
                   ('Branch','++Ares-Core+release-13.09'),('Status','CompletedWithWarnings'),
                   ('TotalDiagnosticCount',1),('FirstPersonFrameRendered',True)]
        for key,value in mutations:
            r=report();r[key]=value
            with self.subTest(key=key),self.assertRaises(ValueError):normalize_report(r)
        r=report();r['PacketStats']['PartialErrorCount']=1
        with self.assertRaises(ValueError):normalize_report(r)
        for key in ('CameraEyeWorldCm','WorldFov','ViewmodelPose'):
            r=report();r['Candidate'][key]=1
            with self.subTest(key=key),self.assertRaises(ValueError):normalize_report(r)

    def test_wrong_actor_weapon_angle_and_error_refused(self):
        for key,value in [('ActorGuid',9),('ReplicatedYaw',180),('ErrorSentinel',True),('PositionCm',dict(X=float('nan'),Y=0,Z=0))]:
            r=report();r['FollowingCandidateSamples'][0][key]=value
            with self.subTest(key=key),self.assertRaises(ValueError):normalize_report(r)
        r=report();r['Candidate']['Weapon']['NetGuid']=9
        with self.assertRaises(ValueError):normalize_report(r)

    def test_bounded_time_and_count(self):
        for rows in ([sample(1101,12,13,6)],[sample(110,11,12,5)]*513):
            r=report();r['FollowingCandidateSamples']=rows
            with self.assertRaises(ValueError):normalize_report(r)

    def test_output_keeps_coordinate_and_unknown_camera_scope(self):
        result=track_json(report(),normalize_report(report()))
        self.assertEqual(result['coordinate_basis'],'UE left-handed Z-up centimetres')
        self.assertEqual(result['camera'],dict(eye_world_cm=None,world_fov=None,viewmodel_pose=None,verified=False))
        self.assertFalse(result['first_person_frame_rendered'])
        self.assertEqual(result['source_sha256'],'a'*64)


if __name__=='__main__':unittest.main()
