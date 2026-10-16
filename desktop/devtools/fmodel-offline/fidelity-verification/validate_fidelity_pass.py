from pathlib import Path
import hashlib,json
import numpy as np
from PIL import Image
from fidelity_pose_rig import load_gltf
root=Path(__file__).resolve().parent;data=root.parent/'dependency-pass';folder=root/'firing-rig'
baseline=json.loads((root/'layout-baseline/layout-evidence.json').read_text())
parents=json.loads((root/'layout-parent/layout-evidence.json').read_text())
resolved=json.loads((root/'layout-enum-resolved/layout-evidence.json').read_text())
assert baseline['Rows'][0]['Layout']['Total']==37 and baseline['Rows'][0]['Layout']['SuperName'] is None
assert parents['Rows'][0]['Layout']['SuperName']=='BasePawn_C'
assert any(c['Name']=='ShooterCharacter' for c in parents['Rows'][0]['Layout']['Chain'])
comm=json.loads((root/'layout-enum-resolved/Default__BasePlayerCharacter_C.json').read_text())['Properties']['CommStringtoFXCTagInteger']
assert len(comm)==43 and all(e['Key'].startswith('NonVerbalCommTypesEnum::') and 0<e['Value']<=255 for e in comm)
assert dict((e['Key'],e['Value']) for e in comm)['NonVerbalCommTypesEnum::NewEnumerator68']==19
assert resolved['Counts']['Error']==2 # Remaining native failures must stay visible.
sockets=json.loads((root/'sockets-current/dependency-probe.json').read_text())
assert sockets['Counts'].get('Error',0)==sockets['Counts'].get('Warning',0)==0
camera=json.loads((root/'sockets-current/FP_Core_Skeleton-SkeletalMeshSocket_2.json').read_text())['Properties']
assert camera==dict(SocketName='CameraSocket',BoneName='Camera')
rig=json.loads((folder/'rig-pose-evidence.json').read_text());preview=json.loads((folder/'combined-preview-evidence.json').read_text())
arrays=np.load(folder/'camera-relative-rig.npz',allow_pickle=False);oldarrays=np.load(data/'combined-rig/camera-relative-rig.npz',allow_pickle=False)
checks=[]
for part in rig['parts']:
    i=part['index'];x=arrays[f'{i}_positions'];f=arrays[f'{i}_faces'];uv=arrays[f'{i}_uv']
    assert np.isfinite(x).all() and np.isfinite(uv).all() and np.issubdtype(f.dtype,np.integer) and f.min()>=0 and f.max()<len(x)
    moved=np.linalg.norm(x-oldarrays[f'{i}_positions'],axis=1)*100
    checks.append(dict(part=i,vertices=len(x),triangles=len(f),max_baseline_displacement_cm=float(moved.max())))
for asset,pose in ((rig['arm_asset'],rig['arms']['pose']),(rig['weapon_asset'],rig['weapon']['pose'])):
    doc,_=load_gltf(Path(asset));p=json.loads(Path(pose).read_text());assert p['SampleFrame']==6 and p['Frames']==22 and not p['IsAdditive']
    names={t['Name']:t for t in p['Tracks']};nodes=doc['nodes'];parents_by_node={c:i for i,n in enumerate(nodes) for c in n.get('children',[])}
    for i in doc['skins'][0]['joints']:
        n=nodes[i]['name'];assert n in names;parent=names[n]['ParentIndex']
        if parent>=0:assert nodes[parents_by_node[i]].get('name')==p['Tracks'][parent]['Name']
assert rig['left_hand_target_residual_cm']<.01
assert rig['arms']['bind_identity_max_error']<3e-7 and rig['weapon']['bind_identity_max_error']<1e-7
assert [r['bone'] for r in rig['render_quaternion_normalization']]==['Bullet']
old=json.loads((data/'combined-rig/combined-preview-evidence.json').read_text())
assert preview['preview_eye_ue_cm']==old['preview_eye_ue_cm'] and preview['horizontal_fov_degrees']==old['horizontal_fov_degrees']==103
assert not any(preview[k] for k in ('game_camera_verified','replay_pose_verified','faithful_replay_frame'))
image=folder/'paired-firing-asset-pose.png';assert hashlib.sha256(image.read_bytes()).hexdigest()==preview['image_sha256']
with Image.open(image) as p:assert p.size==(1360,950);new=np.asarray(p.convert('RGB'))[116:836,40:1320]
with Image.open(data/'combined-rig/approximate-first-person-assembly.png') as p:old=np.asarray(p.convert('RGB'))[116:836,40:1320]
changed=int(np.any(new!=old,axis=2).sum());assert changed>1000
for kind in ('map','arms','weapon'):assert any(p['kind']==kind and p['rasterized_triangles']>0 for p in preview['rendered_sources'])
result=dict(passed=True,missing_parent_regression_resolved=True,missing_enum_regression_resolved=True,comm_entries=len(comm),native_layout_errors_still_reported=2,socket_metadata_errors=0,geometry=checks,matched_arm_joints=rig['arms']['matched_skin_joints'],matched_weapon_joints=rig['weapon']['matched_skin_joints'],hierarchy_matches=True,left_target_residual_cm=rig['left_hand_target_residual_cm'],changed_preview_pixels=changed,total_frame_pixels=1280*720,baseline_eye_lens_preserved=True,raw_quaternion_preserved=True,explicit_render_normalization=rig['render_quaternion_normalization'],faithful_replay_frame=False,image_sha256=preview['image_sha256'])
(folder/'fidelity-validation.json').write_text(json.dumps(result,indent=2));print(json.dumps(result))
