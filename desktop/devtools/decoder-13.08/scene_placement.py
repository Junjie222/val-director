"""Development preview packet from a hash-bound normalized actor clip.

No renderer, geometry substitute, default camera or posed rig. Numeric landmark
registration is explicitly an estimate; it never establishes a faithful frame.
"""
import json,math,sys
from pathlib import Path
from owned_frame_feed import normalize_report,track_json,require,seek
sys.path.insert(0,str(Path(__file__).resolve().parent.parent/'first_person'))
from frame_coordinates import ue_to_native_cm,packed_direction_native,validate_landmarks,read_map_header

MISSING=('authorized_matching_map_scene','verified_replay_to_scene_registration',
         'verified_camera_eye_and_lens','verified_rendered_camera_rotation',
         'authorized_posed_first_person_arms_and_weapon',
         'verified_camera_relative_rig_transform_and_projection',
         'same_time_same_pov_landmark_reference')


def bind_track(document,feed):
    """Recompute every sample and annotation from the verified bounded feed."""
    track=normalize_report(feed)
    expected=json.loads(json.dumps(track_json(feed,track),allow_nan=False))
    require(document==expected,'normalized track does not match source-bound feed')
    return track


def load_bound_track(track_path,feed_path,replay_path):
    def read(path):
        path=Path(path);require(path.stat().st_size<=4*1024*1024,'development input exceeds 4 MiB')
        return json.loads(path.read_text(encoding='utf-8'))
    document,feed=read(track_path),read(feed_path);track=bind_track(document,feed)
    header=read_map_header(replay_path)
    require(header['source_sha256']==document['source_sha256'],'source replay hash mismatch')
    require(Path(replay_path).stat().st_size==feed['SourceBytes'],'source replay size mismatch')
    require(header['branch']==document['replay_branch'],'source branch mismatch')
    require(len(header['levels'])==1 and header['levels'][0]['path']==document['raw_map'],'source map mismatch')
    return document,track


def preview_packet(document,track,time_ms,registration=None):
    require(type(time_ms) in (int,float) and math.isfinite(time_ms),'finite replay time required')
    pose=seek(track,time_ms);missing=list(MISSING);calibration=None;scene_position=None;scene_direction=None
    origin=pose.position_cm if pose else None
    native=ue_to_native_cm(origin) if origin else None
    direction=packed_direction_native(pose.view_yaw_deg,pose.view_pitch_deg) if pose else None
    if pose is None:missing.insert(0,'observed_actor_coverage_at_time')
    if registration is not None:
        require(registration.get('kind')=='numeric-development','only explicit development registration estimates supported')
        calibration=validate_landmarks(registration['world_landmarks_ue_cm'],registration['scene_landmarks_cm'],document['raw_map'],registration['map_id'],registration['tolerance_cm'])
        require(calibration['passed'],'landmark registration exceeds explicit tolerance')
        if native:
            rotation=calibration['rotation'];shift=calibration['translation_cm'];scale=calibration['scale']
            scene_position=tuple(scale*sum(row[j]*native[j] for j in range(3))+shift[i] for i,row in enumerate(rotation))
            scene_direction=tuple(sum(row[j]*direction[j] for j in range(3)) for row in rotation)
    return dict(schema_version=1,source_sha256=document['source_sha256'],raw_map=document['raw_map'],
        actor_guid=document['actor_guid'],requested_replay_time_ms=time_ms,
        movement_evidence=pose.evidence if pose else 'unknown',actor_origin_ue_cm=origin,
        actor_origin_native_basis_cm=native,packed_direction_native=direction,
        actor_scene_position_cm=scene_position,packed_direction_scene_estimate=scene_direction,
        numeric_registration=calibration,coordinate_note='Native basis is (UE.y, UE.x, UE.z) in centimetres. Scene coordinates require explicit landmark registration; packed direction is not body or rendered-camera rotation.',
        firing_weapon_at_candidate=document['weapon'],weapon_evidence_time_ms=document['firing_time_ms'],
        weapon_pose_or_continuous_selection_inferred=False,camera_pose=None,body_rotation=None,
        first_person_rig_pose=None,missing_inputs=missing,frame_renderable=False,
        first_person_frame_rendered=False,status='development placement estimate only' if calibration else 'awaiting matching scene and verified camera/rig inputs')


def main():
    if len(sys.argv) not in (6,7):raise SystemExit('usage: scene_placement.py track.json feed.json original.vrf time-ms new-preview.json [numeric-registration.json]')
    document,track=load_bound_track(*sys.argv[1:4])
    registration=None
    if len(sys.argv)==7:
        path=Path(sys.argv[6]);require(path.stat().st_size<=65536,'registration budget exceeded')
        registration=json.loads(path.read_text(encoding='utf-8'))
    packet=preview_packet(document,track,float(sys.argv[4]),registration)
    with Path(sys.argv[5]).open('x',encoding='utf-8') as output:json.dump(packet,output,indent=2,allow_nan=False)
    print(json.dumps(dict(source_sha256=packet['source_sha256'],time_ms=packet['requested_replay_time_ms'],actor_guid=packet['actor_guid'],movement_evidence=packet['movement_evidence'],missing_inputs=packet['missing_inputs'],frame_renderable=False)))


if __name__=='__main__':main()
