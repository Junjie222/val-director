"""Create a new editable native sample project from verified local inputs."""
from pathlib import Path
import json,hashlib,shutil,uuid,datetime,math
import numpy as np
root=Path(__file__).resolve().parent
project=Path(r'C:\Users\USER\Documents\code\01_My_Projects\WIP\Valorant-MVM')
target=root/'runtime/sample-project';assert not target.exists();target.mkdir()
def sha(p):
 with Path(p).open('rb') as f:return hashlib.file_digest(f,'sha256').hexdigest()
metadata=json.loads((project/'exports/owned-13.08-e86/manifest.json').read_text());replay=project/'replays/owned'/metadata['source_file'];scene=root/'package-input/B Site Partial Snapshot.glb';evidence=json.loads((root/'scene-package-evidence.json').read_text())
assert sha(replay)==metadata['source_sha256']=='a7d26c1ed2a01dcc16070b87085a10a76ff4de0b2a0c5be4368b7e1582ba143c';assert sha(scene)==evidence['scene_sha256']
for name,source,h,ext in [('media',replay,metadata['source_sha256'],'.vrf'),('scenes',scene,evidence['scene_sha256'],'.glb')]:
 folder=target/name;folder.mkdir();shutil.copy2(source,folder/(h+ext));assert sha(folder/(h+ext))==h
sample=json.loads((root.parent/'timing-bolt-followup-20261014/timing-and-bolt-evidence.json').read_text())['timing']['selected_observed_sample'];yaw=90+sample['yaw'];pitch=(sample['pitch']+180)%360-180
first=np.array([5952.99,4152.73,417.42850426007453]);y=math.radians(yaw);right=np.array([math.cos(y),-math.sin(y),0]);last=first+right*80+np.array([0,0,20]);delta=np.array([6530,3920.6,269])-last;lastyaw=math.degrees(math.atan2(delta[0],delta[1]));lastpitch=math.degrees(math.atan2(delta[2],math.hypot(delta[0],delta[1])))
uid=lambda:str(uuid.uuid4())
def key(t,xyz,y,p,fov):return dict(Id=uid(),TimeMs=t,X=float(xyz[0]),Y=float(xyz[1]),Z=float(xyz[2]),Yaw=y,Pitch=p,Roll=0,Fov=fov,Cut=False)
shot=dict(Id=uid(),Name='Two-second camera move over frozen B Site',DemoId=metadata['source_sha256'],Keys=[key(0,first,yaw,pitch,103),key(2000,last,lastyaw,lastpitch,90)])
note='Frozen B Site at 50.834 s. Camera timeline only. Approximate eye/lens; agent and weapon poses absent; stationary bolt base; VFX/shaders incomplete.'
doc=dict(SchemaVersion=2,ProjectId=uid(),Name='B Site camera study - frozen 50.834 s',CreatedUtc=datetime.datetime.now(datetime.timezone.utc).isoformat(),Demos=[dict(Id=metadata['source_sha256'],RelativePath='media/'+metadata['source_sha256']+'.vrf',Metadata=dict(file_name=metadata['source_file'],size_bytes=metadata['source_size_bytes'],source_sha256=metadata['source_sha256'],duration_ms=metadata['duration_ms'],branch=metadata['replay_build'],replay_version=metadata['replay_version'],metadata_status='readable',offline_parser_known_layout=False))],SelectedDemoId=metadata['source_sha256'],Camera=dict(Shots=[shot],SelectedShotId=shot['Id']),Scene=dict(Name='Partial B Site - source sample 50.834 s',Sha256=evidence['scene_sha256'],RelativePath='scenes/'+evidence['scene_sha256']+'.glb',UnitScale=100,Format='glTF 2 binary static scene',ScopeNote=note),SnapshotProvenance=dict(SourceReplayTimeSeconds=50.834,ObservedMovementPacket=sample['packet_id'],ExactScreenshotFrameIdentified=False,StaticSnapshot=True,CompleteReplayPlayback=False,CameraTimelineSeconds=[0,2]))
path=target/'B Site static snapshot.mvmproject';path.write_text(json.dumps(doc,indent=2),encoding='utf-8');(root/'seed-project-evidence.json').write_text(json.dumps(dict(project=str(path),project_sha256=sha(path),scene_sha256=evidence['scene_sha256'],replay_sha256=metadata['source_sha256'],source_sample_time_ms=sample['time_ms'],first_key=shot['Keys'][0],last_key=shot['Keys'][-1],camera_timeline_seconds=[0,2],static_scene=True,original_inputs_modified=False),indent=2));print(json.dumps(dict(project=str(path),scene_sha256=evidence['scene_sha256'],static_scene=True)))
