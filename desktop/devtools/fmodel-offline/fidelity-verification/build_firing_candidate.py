"""Paired decoded asset frame candidate; baseline camera remains approximate."""
from pathlib import Path
import hashlib,json,sys
import numpy as np
work=Path(__file__).resolve().parents[1];data=work/'dependency-pass';root=work/'fidelity-pass'
sys.path.insert(0,str(data))
sys.path.insert(0,str(root))
from fidelity_pose_rig import posed,matrix
def globals_from_pose(path):
    data=json.loads(path.read_text());out={};world=[]
    for t in data['Tracks']:
        local=matrix(t['RotationUEQuat'],t['TranslationUECm'],t['Scale3D'])
        parent=t['ParentIndex'];assert parent<t['Index']
        m=local if parent<0 else world[parent]@local
        world.append(m);out[t['Name']]=m
    return out
arm=next((data/'region-export-verified').rglob('FP_AggroBot_S0_Skelmesh.glb'))
weapon=next((data/'region-export-verified').rglob('GN_Compact_S0_Skelmesh.glb'))
ap=root/'paired-fire-frame-6/FP_Core_Compact_S0_Fire-FP_Core_Compact_S0_Fire-pose.json'
gp=root/'paired-fire-frame-6/GN_Core_Compact_S0_Fire-GN_Core_Compact_S0_Fire-pose.json'
arms,ag,ab,ae=posed(arm,ap);gun,gg,gb,ge=posed(weapon,gp)
for evidence,path in ((ae,ap),(ge,gp)):
    p=json.loads(path.read_text());assert p['SampleFrame']==6
    evidence.update(sample_frame=6,pose_sha256=hashlib.sha256(path.read_bytes()).hexdigest())
assert ae['frames']==ge['frames']==22 and abs(json.loads(ap.read_text())['FPS']-json.loads(gp.read_text())['FPS'])<.0001
au,gu=globals_from_pose(ap),globals_from_pose(gp)
attachment_ue=au['R_WeaponPoint']@np.linalg.inv(gu['Root'])
target=attachment_ue@gu['Left_Hand_Target']
residual_cm=float(np.linalg.norm(target[:3,3]-au['L_Weapon_HandTarget'][:3,3]))
camera=ag['Camera'];attachment=ag['R_WeaponPoint']@np.linalg.inv(gg['Root']);inverse_camera=np.linalg.inv(camera)
for p in arms:p['positions']=(np.c_[p['positions'],np.ones(len(p['positions']))]@inverse_camera.T)[:,:3]
for p in gun:p['positions']=(np.c_[p['positions'],np.ones(len(p['positions']))]@(inverse_camera@attachment).T)[:,:3]
allparts=arms+gun;arrays={};records=[]
for i,p in enumerate(allparts):
    for k in ('positions','faces','uv'):arrays[f'{i}_{k}']=p[k]
    records.append(dict(index=i,material=p['material'],kind='arms' if i<len(arms) else 'weapon',vertices=len(p['positions']),triangles=len(p['faces'])))
output=root/'firing-rig';output.mkdir(exist_ok=False);np.savez_compressed(output/'camera-relative-rig.npz',**arrays)
evidence=dict(arms=ae,weapon=ge,arm_asset=str(arm),weapon_asset=str(weapon),camera_bone_asset_transform_gltf_m=camera.tolist(),weapon_anchor='R_WeaponPoint -> weapon Root',weapon_anchor_runtime_semantics_verified=False,left_hand_target_residual_cm=residual_cm,parts=records,actual_asset_pose=True,actual_replay_animation_phase=False,gun_fire_asset_sample_frame=6,arms_fire_asset_sample_frame=6,paired_sequence_fps=json.loads(ap.read_text())['FPS'])
evidence['render_quaternion_normalization']=[dict(asset=path.name,bone=t['Name'],raw_norm_squared=sum(q*q for q in t['RotationUEQuat'])) for path in (ap,gp) for t in json.loads(path.read_text())['Tracks'] if abs(sum(q*q for q in t['RotationUEQuat'])-1)>.001]
(output/'rig-pose-evidence.json').write_text(json.dumps(evidence,indent=2))
renderer=(data/'combined_preview.py').read_text(encoding='utf-8')
renderer=renderer.replace('from pose_rig import','from fidelity_pose_rig import')
renderer=renderer.replace("root=Path(__file__).resolve().parent;export=", "root=Path(__file__).resolve().parents[1]/'dependency-pass';rig_dir=Path(__file__).resolve().parent/'firing-rig';export=")
renderer=renderer.replace("root/'combined-rig/", "rig_dir/'")
renderer=renderer.replace("eye_ue=np.array([actor[0],actor[1],placement['nearest_copied_surface_below_actor_z_ue_cm']+camera_bone[1]*100]);", "baseline=json.loads((root/'combined-rig/combined-preview-evidence.json').read_text());eye_ue=np.array(baseline['preview_eye_ue_cm']);")
renderer=renderer.replace('APPROXIMATE FIRST-PERSON ASSET ASSEMBLY','PAIRED FIRING ASSET POSE - APPROXIMATE CAMERA')
renderer=renderer.replace('decoded idle pose','paired firing frame 6')
renderer=renderer.replace('Eye uses floor + asset Camera bone. Shading is simplified. This is not a verified replay frame.','Baseline eye/lens retained. Authored targets audited. Simplified shading; replay phase is unverified.')
renderer=renderer.replace('approximate-first-person-assembly.png','paired-firing-asset-pose.png')
renderer=renderer.replace('copied surface height + decoded asset Camera bone; standing/mesh-root placement approximation','unchanged baseline approximation; copied surface height + idle asset Camera bone')
renderer=renderer.replace('decoded Compact idle arms frame 0 and weapon fire frame 0; runtime state/phase and chosen R_WeaponPoint attachment unverified','decoded paired Compact firing arms/gun frame 6; geometric target audit supports R_WeaponPoint; runtime selection/phase unverified')
renderer=renderer.replace("game_camera_verified=False,", "paired_asset_sample_frame=6,baseline_eye_lens_retained=True,left_hand_target_residual_cm="+repr(residual_cm)+",game_camera_verified=False,")
(root/'render_firing_candidate.py').write_text(renderer,encoding='utf-8')
print(json.dumps(dict(paired_frames=22,sample=6,left_target_residual_cm=residual_cm,arm_bind_error=ae['bind_identity_max_error'],weapon_bind_error=ge['bind_identity_max_error'])))
