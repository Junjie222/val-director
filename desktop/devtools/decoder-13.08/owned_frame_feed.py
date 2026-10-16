"""Dependency-free bounded feed adapter; it never decodes or executes a VRF.

Input is OwnedFrameProbe schema 1 from the reviewed e86 parser plus the local
Swiftplay join. Replicated actor origin/angles remain distinct from camera pose.
"""
from dataclasses import asdict
import hashlib
import json
from pathlib import Path
import sys

sys.path.insert(0,str(Path(__file__).resolve().parents[3]))
from actor_tracks import normalize, seek

COMMIT='e86ec408f2b89ea7ddca88ffae03113781d7c482'


def require(condition,message):
    if not condition:raise ValueError(message)


def integer(value,minimum=0,maximum=0xffffffff):
    require(type(value) is int and minimum<=value<=maximum,'invalid integer')
    return value


def normalize_report(report):
    require(report.get('SchemaVersion')==1 and report.get('Passed') is True,'unverified feed schema')
    require(report.get('ParserCommit')==COMMIT,'unaudited parser')
    require(report.get('Branch') in ('++Ares-Core+release-13.08','++Ares-Core+release-13.01'),'unaudited branch')
    require(report.get('Status')=='Completed','incomplete/warning parse')
    for name in ('TotalDiagnosticCount','SuppressedDiagnosticCount'):
        require(integer(report.get(name))==0,'nonzero diagnostics')
    for name in ('MalformedPacketCount','PartialErrorCount'):
        require(integer(report.get('PacketStats',{}).get(name))==0,'transport error')
    require(report.get('FirstPersonFrameRendered') is False,'camera scope changed')
    digest=report.get('SourceSha256','')
    require(isinstance(digest,str) and len(digest)==64 and all(c in '0123456789abcdef' for c in digest),'invalid source hash')
    integer(report.get('SourceBytes'),1,0x7fffffffffffffff)
    maps=report.get('Map')
    require(isinstance(maps,list) and len(maps)==1 and isinstance(maps[0].get('LevelName'),str) and maps[0]['LevelName'].startswith('/Game/Maps/') and maps[0].get('TimeInMs')==0,'ambiguous map identity')
    candidate=report['Candidate'];guid=integer(candidate['CharacterGuid'],1)
    time=integer(candidate['TimeMs'],0,0x7fffffffffffffff)
    require(candidate['SelectedEquippable']['Guid']==candidate['Weapon']['NetGuid'] and integer(candidate['Weapon']['NetGuid'],1)>0,'weapon binding mismatch')
    require(integer(candidate['SelectedEquippable']['TimeMs'])<=time,'selection occurs after shot')
    for name in ('CameraEyeWorldCm','WorldFov','ViewmodelPose'):
        require(name in candidate and candidate[name] is None,'unverified camera/rig value')
    following=report.get('FollowingCandidateSamples')
    require(isinstance(following,list) and len(following)<=512,'sample budget exceeded')
    samples=[candidate['Movement']]+following
    rows=[]
    for index,sample in enumerate(samples):
        at=integer(sample['TimeMs'],0,0x7fffffffffffffff)
        require(abs(at-time)<=40 if index==0 else time<=at<=time+1000,'outside candidate clip')
        require(sample['ActorGuid']==guid,'wrong actor')
        require(sample.get('ActualCameraPoseVerified') is False,'actor/camera semantics changed')
        require(sample.get('ErrorSentinel') is False,'invalid movement')
        for raw,angle in (('RawYaw','ReplicatedYaw'),('RawPitch','ReplicatedPitch')):
            expected=integer(sample[raw],0,65535)*360/65536
            require(type(sample[angle]) in (int,float) and abs(sample[angle]-expected)<1e-8,'packed angle mismatch')
        vector=lambda value:None if value is None else {axis.lower():value[axis] for axis in 'XYZ'}
        rows.append(dict(type='remote_character_movement',error_sentinel=False,
            shooter_character_net_guid=guid,time_ms=at,packet_id=sample['PacketId'],
            update_index=sample['UpdateIndex'],move_index=sample['MoveIndex'],
            timestamp=sample['Timestamp'],position=vector(sample['PositionCm']),
            yaw=sample['ReplicatedYaw'],pitch=sample['ReplicatedPitch'],
            velocity=vector(sample['Velocity']),movement_state=sample['MovementState'],move_type=sample['MoveType']))
    events=report.get('CandidateBoundaryEvents')
    require(isinstance(events,list) and len(events)<=512,'boundary budget exceeded')
    for event in events:
        require(time<=integer(event['time_ms'])<=time+1000,'boundary outside clip')
        require(event.get('type') in ('actor_spawned','actor_closed','rpc_received'),'unknown boundary')
        if event['type']!='rpc_received':require(event.get('actor_net_guid')==guid,'wrong boundary actor')
        else:require(event.get('was_decoded') is True and event.get('class_path')=='/Game/GameModes/Bomb/BombGameState.BombGameState_C' and event.get('function_name') in ('ClientResetRound','ClientRoundStart'),'unaudited round boundary')
    return normalize(rows,events=events)[guid]


def track_json(report,track):
    return dict(schema_version=1,source_sha256=report['SourceSha256'],
        parser_commit=COMMIT,replay_branch=report['Branch'],raw_map=report['Map'][0]['LevelName'],
        actor_guid=report['Candidate']['CharacterGuid'],actor_class=report['Candidate'].get('ActorClass'),
        firing_time_ms=report['Candidate']['TimeMs'],weapon=report['Candidate']['Weapon'],
        coordinate_basis='UE left-handed Z-up centimetres',angle_semantics='replicated movement angles',
        camera=dict(eye_world_cm=None,world_fov=None,viewmodel_pose=None,verified=False),
        first_person_frame_rendered=False,scope='one bounded actor clip; interpolation is a display estimate',
        samples=[asdict(sample) for sample in track])


def main():
    if len(sys.argv)!=4:raise SystemExit('usage: owned_frame_feed.py report.json original.vrf new-track.json')
    report=json.loads(Path(sys.argv[1]).read_text(encoding='utf-8'))
    replay=Path(sys.argv[2]);digest=hashlib.sha256()
    with replay.open('rb') as stream:
        for block in iter(lambda:stream.read(1024*1024),b''):digest.update(block)
    require(digest.hexdigest()==report.get('SourceSha256') and replay.stat().st_size==report.get('SourceBytes'),'original replay hash/size mismatch')
    track=normalize_report(report)
    # Reverse input and arbitrary seek order must yield identical results.
    reversed_report=dict(report,FollowingCandidateSamples=list(reversed(report['FollowingCandidateSamples'])))
    require(track==normalize_report(reversed_report),'wire ordering changed output')
    times=[float(sample.time_ms) for sample in track]
    times += [(left.time_ms+right.time_ms)/2 for left,right in zip(track,track[1:])]
    expected={time:seek(track,time) for time in times}
    require(expected=={time:seek(track,time) for time in reversed(times)},'seek depends on playback order')
    with Path(sys.argv[3]).open('x',encoding='utf-8') as output:
        json.dump(track_json(report,track),output,indent=2,allow_nan=False)
    print(json.dumps(dict(passed=True,source_sha256=digest.hexdigest(),samples=len(track),seek_checks=len(expected),first_person_frame_rendered=False)))


if __name__=='__main__':main()
