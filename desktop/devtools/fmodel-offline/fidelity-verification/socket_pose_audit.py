"""Original numeric audit of stored sockets against decoded pose targets."""
from pathlib import Path
import json,sys,math
import numpy as np
work=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(work/'dependency-pass'))
from pose_rig import matrix
root=work/'fidelity-pass'
def globals_from_pose(path):
    data=json.loads(path.read_text());out={};world=[]
    assert data['Frames']>0 and not data['IsAdditive']
    for t in data['Tracks']:
        local=matrix(t['RotationUEQuat'],t['TranslationUECm'],t['Scale3D'])
        parent=t['ParentIndex'];assert parent<t['Index']
        m=local if parent<0 else world[parent]@local
        world.append(m);out[t['Name']]=m
    return out
arms=globals_from_pose(work/'dependency-pass/fp-metadata-3/FP_Core_Compact_S0_IdlePose-FP_Core_Compact_S0_IdlePose-pose.json')
gun=globals_from_pose(work/'dependency-pass/fp-metadata-3/GN_Core_Compact_S0_Fire-GN_Core_Compact_S0_Fire-pose.json')
def socket_transform(p):
    # UE FRotator: yaw around Z, pitch around -Y, roll around -X.
    # Explicit axes follow the pinned FRotator::Quaternion formula.
    r=p.get('RelativeRotation',{});pitch,yaw,roll=[math.radians(r.get(k,0))*.5 for k in ('Pitch','Yaw','Roll')]
    sp,cp,sy,cy,sr,cr=math.sin(pitch),math.cos(pitch),math.sin(yaw),math.cos(yaw),math.sin(roll),math.cos(roll)
    q=[cr*sp*sy-sr*cp*cy,-cr*sp*cy-sr*cp*sy,cr*cp*sy-sr*sp*cy,cr*cp*cy+sr*sp*sy]
    t=p.get('RelativeLocation',{});s=p.get('RelativeScale',{})
    return matrix(q,[t.get(k,0) for k in ('X','Y','Z')],[s.get(k,1) for k in ('X','Y','Z')])
candidates=[('baseline R_WeaponPoint bone',arms['R_WeaponPoint'])]
for file in sorted((root/'sockets-current').glob('FP_Core_Skeleton-*Socket*.json')):
    p=json.loads(file.read_text())['Properties']
    if p['SocketName'] in ('R_WeaponPointSocket','WeaponPoint'):
        candidates.append((p['SocketName'],arms[p['BoneName']]@socket_transform(p)))
left_socket=json.loads((root/'sockets-current/GN_Core_Skeleton-SkeletalMeshSocket_4.json').read_text())['Properties']
rows=[]
for name,target in candidates:
    attachment=target@np.linalg.inv(gun['Root'])
    left=attachment@gun['Left_Hand_Target']@socket_transform(left_socket)
    measurements={n:float(np.linalg.norm(left[:3,3]-arms[n][:3,3])) for n in ('L_Hand','L_WeaponPoint','L_Weapon_HandTarget')}
    rows.append(dict(candidate=name,attachment_ue_cm=attachment.tolist(),left_target_distances_cm=measurements))
record=dict(real_stored_sockets=True,decoded_asset_frames=[0,0],replay_phase_verified=False,runtime_attachment_selection_verified=False,
    camera_socket=dict(name='CameraSocket',bone='Camera',stored_local_transform='identity; no serialized offset'),
    weapon_socket_rotation=dict(pitch=90,yaw=0,roll=-90),candidates=rows,
    note='Residuals are geometric consistency checks; they do not establish which socket the game selects or whether left-hand IK/blending is active.')
(root/'socket-pose-audit.json').write_text(json.dumps(record,indent=2))
print(json.dumps(rows))
