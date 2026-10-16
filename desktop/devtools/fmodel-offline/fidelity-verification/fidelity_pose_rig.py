"""Original numeric skinning of a real decoded asset pose; no replay-pose claim."""
from pathlib import Path
import hashlib,json,struct
import numpy as np
root=Path(__file__).resolve().parent
def matrix(q=(0,0,0,1),translation=(0,0,0),scale=(1,1,1)):
    norm=float(np.linalg.norm(q));assert np.isfinite(norm) and abs(norm*norm-1)<.005
    x,y,z,w=np.asarray(q)/norm
    r=np.array([[1-2*(y*y+z*z),2*(x*y-z*w),2*(x*z+y*w)],[2*(x*y+z*w),1-2*(x*x+z*z),2*(y*z-x*w)],[2*(x*z-y*w),2*(y*z+x*w),1-2*(x*x+y*y)]])
    m=np.eye(4);m[:3,:3]=r@np.diag(scale);m[:3,3]=translation;return m
def load_gltf(path):
    b=path.read_bytes();n=struct.unpack_from('<I',b,12)[0];d=json.loads(b[20:20+n]);at=20+n;length=struct.unpack_from('<I',b,at)[0];blob=b[at+8:at+8+length]
    types={5121:np.uint8,5123:np.uint16,5125:np.uint32,5126:np.float32};width={'SCALAR':1,'VEC2':2,'VEC3':3,'VEC4':4,'MAT4':16}
    def read(i):
        a=d['accessors'][i];v=d['bufferViews'][a['bufferView']];dtype=types[a['componentType']];components=width[a['type']];size=np.dtype(dtype).itemsize
        values=np.ndarray((a['count'],components),dtype=dtype,buffer=blob,offset=v.get('byteOffset',0)+a.get('byteOffset',0),strides=(v.get('byteStride',components*size),size)).astype(float)
        if a.get('normalized'):values/=255 if a['componentType']==5121 else 65535
        assert np.isfinite(values).all();return values
    return d,read
def posed(path,pose_path):
    d,read=load_gltf(path);pose=json.loads(pose_path.read_text());tracks={p['Name']:p for p in pose['Tracks']};assert pose['Frames']>0 and not pose['IsAdditive']
    nodes=d['nodes'];parents={c:i for i,n in enumerate(nodes) for c in n.get('children',[])};local=[];bind=[];matched=[]
    for n in nodes:
        base=matrix(n.get('rotation',[0,0,0,1]),n.get('translation',[0,0,0]),n.get('scale',[1,1,1]));bind.append(base)
        if n.get('name') in tracks:
            p=tracks[n['name']];x,y,z,w=p['RotationUEQuat'];t=p['TranslationUECm'];s=p['Scale3D'];local.append(matrix([x,z,y,-w],np.array(t)[[0,2,1]]*.01,np.array(s)[[0,2,1]]));matched.append(n['name'])
        else:local.append(base)
    def world(locals,i):
        m=locals[i];seen=set()
        while i in parents:assert i not in seen;seen.add(i);i=parents[i];m=locals[i]@m
        return m
    skin=d['skins'][0];joint_nodes=skin['joints'];ibm=read(skin['inverseBindMatrices']).reshape(-1,4,4).transpose(0,2,1)
    bind_world=np.array([world(bind,i) for i in joint_nodes]);pose_world=np.array([world(local,i) for i in joint_nodes]);error=float(np.max(np.abs(bind_world@ibm-np.eye(4))));assert error<.0001
    unmatched=[nodes[i]['name'] for i in joint_nodes if nodes[i].get('name') not in tracks];assert not unmatched,unmatched
    transforms=pose_world@ibm;parts=[]
    for mesh in d['meshes']:
        for p in mesh['primitives']:
            a=p['attributes'];x=read(a['POSITION']);j=read(a['JOINTS_0']).astype(int);w=read(a['WEIGHTS_0']);assert np.max(np.abs(w.sum(axis=1)-1))<.0002
            homogeneous=np.c_[x,np.ones(len(x))];out=np.zeros((len(x),4))
            for k in range(4):out+=np.einsum('nij,nj->ni',transforms[j[:,k]],homogeneous)*w[:,k,None]
            assert np.isfinite(out).all();parts.append(dict(positions=out[:,:3],faces=read(p['indices']).astype(int).reshape(-1,3),uv=read(a['TEXCOORD_0']),material=d['materials'][p['material']]['name']))
    globals_by_name={nodes[i]['name']:world(local,i) for i in joint_nodes};bind_by_name={nodes[i]['name']:world(bind,i) for i in joint_nodes}
    return parts,globals_by_name,bind_by_name,dict(pose=str(pose_path),sample_frame=0,frames=pose['Frames'],tracks=len(tracks),matched_skin_joints=len(joint_nodes),bind_identity_max_error=error,replay_pose_verified=False)
if __name__=='__main__':
    arm=next((root/'region-export-verified').rglob('FP_AggroBot_S0_Skelmesh.glb'));weapon=next((root/'region-export-verified').rglob('GN_Compact_S0_Skelmesh.glb'))
    arm_pose=root/'fp-metadata-3/FP_Core_Compact_S0_IdlePose-FP_Core_Compact_S0_IdlePose-pose.json';weapon_pose=root/'fp-metadata-3/GN_Core_Compact_S0_Fire-GN_Core_Compact_S0_Fire-pose.json'
    arms,ag,ab,ae=posed(arm,arm_pose);gun,gg,gb,ge=posed(weapon,weapon_pose)
    camera=ag['Camera'];attachment=ag['R_WeaponPoint']@np.linalg.inv(gg['Root']);inverse_camera=np.linalg.inv(camera)
    for p in arms:p['positions']=(np.c_[p['positions'],np.ones(len(p['positions']))]@inverse_camera.T)[:,:3]
    for p in gun:p['positions']=(np.c_[p['positions'],np.ones(len(p['positions']))]@(inverse_camera@attachment).T)[:,:3]
    allparts=arms+gun;arrays={};records=[]
    for i,p in enumerate(allparts):
        for k in ('positions','faces','uv'):arrays[f'{i}_{k}']=p[k]
        records.append(dict(index=i,material=p['material'],kind='arms' if i<len(arms) else 'weapon',vertices=len(p['positions']),triangles=len(p['faces']),bounds=dict(min=p['positions'].min(axis=0).tolist(),max=p['positions'].max(axis=0).tolist())))
    output=root/'combined-rig';output.mkdir(exist_ok=False);np.savez_compressed(output/'camera-relative-rig.npz',**arrays)
    evidence=dict(arms=ae,weapon=ge,arm_asset=str(arm),weapon_asset=str(weapon),camera_bone_asset_transform_gltf_m=camera.tolist(),weapon_anchor='R_WeaponPoint -> weapon Root',weapon_anchor_runtime_semantics_verified=False,parts=records,actual_asset_pose=True,actual_replay_animation_phase=False,gun_fire_asset_sample_frame=0,arms_idle_asset_sample_frame=0)
    (output/'rig-pose-evidence.json').write_text(json.dumps(evidence,indent=2));print(json.dumps(evidence))

