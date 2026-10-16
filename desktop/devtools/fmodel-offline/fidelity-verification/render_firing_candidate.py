"""Perspective actual-asset assembly with every unknown camera choice explicit."""
from pathlib import Path
import hashlib,json,math
import numpy as np
from PIL import Image,ImageDraw,ImageFont
from fidelity_pose_rig import load_gltf,matrix
root=Path(__file__).resolve().parents[1]/'dependency-pass';rig_dir=Path(__file__).resolve().parent/'firing-rig';export=root/'region-export-verified';selection=json.loads((root/'region-selection.json').read_text());placement=json.loads((root/'scene-placement-and-preview.json').read_text());rig=json.loads((rig_dir/'rig-pose-evidence.json').read_text());arrays=np.load(rig_dir/'camera-relative-rig.npz',allow_pickle=False)
materials={p.stem:p for p in export.rglob('*.json') if p.name!='dependency-probe.json'}
def texture(name):
    p=materials[name];metadata=json.loads(p.read_text());ref=metadata['Textures'].get('PM_Diffuse') or metadata['Textures'].get('Albedo')
    if not ref:return None,None
    image=export/(ref.split('.')[0].replace('/Game/','ShooterGame/Content/').replace('/Engine/','Engine/Content/')+'.png');return np.asarray(Image.open(image).convert('RGB')),str(image)
actor=np.array(selection['actor_origin_ue_cm']);camera_bone=np.array(rig['camera_bone_asset_transform_gltf_m'])[:3,3]
baseline=json.loads((root/'combined-rig/combined-preview-evidence.json').read_text());eye_ue=np.array(baseline['preview_eye_ue_cm']);eye=eye_ue[[0,2,1]]*.01
yaw=21.9287109375;pitch=346.48681640625-360;yr,pr=map(math.radians,(yaw,pitch));forward_ue=np.array([math.cos(pr)*math.cos(yr),math.cos(pr)*math.sin(yr),math.sin(pr)]);forward=forward_ue[[0,2,1]];right=np.cross(forward,[0,1,0]);right/=np.linalg.norm(right);up=np.cross(right,forward);basis=np.array([right,up,forward])
width,height=1280,720;horizontal_fov=103.0 # Explicit diagnostic choice, not a recovered lens.
focal=(width/2)/math.tan(math.radians(horizontal_fov/2));pixels=np.zeros((height,width,3),dtype=np.uint8);pixels[:]=(30,42,56);depth=np.full((height,width),np.inf);records=[];light=np.array([-.5,.8,-.2]);light/=np.linalg.norm(light)
def clip(vertices,near=.025):
    out=[]
    for i,a in enumerate(vertices):
        b=vertices[(i+1)%len(vertices)];inside=a[2]>=near;other=b[2]>=near
        if inside:out.append(a)
        if inside!=other:out.append(a+(b-a)*((near-a[2])/(b[2]-a[2])))
    return out
def draw_part(points,faces,uv,tex,world_points=None):
    visible=0
    for face in faces:
        source=points[face];polygon=clip(np.c_[source,uv[face]])
        if len(polygon)<3:continue
        normal=np.cross((world_points if world_points is not None else points)[face[1]]-(world_points if world_points is not None else points)[face[0]],(world_points if world_points is not None else points)[face[2]]-(world_points if world_points is not None else points)[face[0]]);normal/=max(np.linalg.norm(normal),1e-15);shade=.6+.35*abs(normal@light)
        for i in range(1,len(polygon)-1):
            tri=np.array([polygon[0],polygon[i],polygon[i+1]]);screen=np.c_[width/2+focal*tri[:,0]/tri[:,2],height/2-focal*tri[:,1]/tri[:,2]];lo=np.floor(screen.min(axis=0)).astype(int);hi=np.ceil(screen.max(axis=0)).astype(int);x0,y0=max(0,lo[0]),max(0,lo[1]);x1,y1=min(width-1,hi[0]),min(height-1,hi[1])
            if x1<x0 or y1<y0:continue
            t=screen;den=(t[1,1]-t[2,1])*(t[0,0]-t[2,0])+(t[2,0]-t[1,0])*(t[0,1]-t[2,1])
            if abs(den)<1e-10:continue
            yy,xx=np.mgrid[y0:y1+1,x0:x1+1];w0=((t[1,1]-t[2,1])*(xx+.5-t[2,0])+(t[2,0]-t[1,0])*(yy+.5-t[2,1]))/den;w1=((t[2,1]-t[0,1])*(xx+.5-t[2,0])+(t[0,0]-t[2,0])*(yy+.5-t[2,1]))/den;w2=1-w0-w1;inverse=w0/tri[0,2]+w1/tri[1,2]+w2/tri[2,2]
            safe=np.maximum(inverse,1e-15);z=1/safe;mask=(w0>=0)&(w1>=0)&(w2>=0)&(z<depth[y0:y1+1,x0:x1+1]);
            if not mask.any():continue
            if tex is not None:
                coord=(w0[:,:,None]*tri[0,3:]/tri[0,2]+w1[:,:,None]*tri[1,3:]/tri[1,2]+w2[:,:,None]*tri[2,3:]/tri[2,2])/safe[:,:,None];u=((coord[:,:,0]%1)*tex.shape[1]).astype(int)%tex.shape[1];v=((coord[:,:,1]%1)*tex.shape[0]).astype(int)%tex.shape[0];color=(tex[v,u]*shade).astype(np.uint8)
            else:color=np.zeros((*mask.shape,3),dtype=np.uint8);color[:]=np.array([193,205,218])*shade
            depth[y0:y1+1,x0:x1+1][mask]=z[mask];pixels[y0:y1+1,x0:x1+1][mask]=color[mask];visible+=1
    return visible
for c in selection['components']:
    file=next(export.rglob(Path(c['MeshPackage']).stem+'.glb'));doc,read=load_gltf(file);transform=matrix(c['RotationUEQuat'],c['TranslationUECm'],c['Scale3D'])
    for mesh in doc['meshes']:
        for p in mesh['primitives']:
            local=read(p['attributes']['POSITION']);ue=local[:,[0,2,1]]*100;world_ue=(np.c_[ue,np.ones(len(ue))]@transform.T)[:,:3];world=world_ue[:,[0,2,1]]*.01;view=(world-eye)@basis.T;faces=read(p['indices']).astype(int).reshape(-1,3);uv=read(p['attributes']['TEXCOORD_0']);name=doc['materials'][p['material']]['name'];tex,path=texture(name);visible=draw_part(view,faces,uv,tex,world);records.append(dict(kind='map',material=name,source=file.name,albedo=path,triangles=len(faces),rasterized_triangles=visible))
for p in rig['parts']:
    i=p['index'];position=arrays[f'{i}_positions'];view=position[:,[2,1,0]];faces=arrays[f'{i}_faces'];uv=arrays[f'{i}_uv'];tex,path=texture(p['material']);visible=draw_part(view,faces,uv,tex);records.append(dict(kind=p['kind'],material=p['material'],albedo=path,triangles=len(faces),rasterized_triangles=visible))
assert any(r['kind']=='arms' and r['rasterized_triangles']>0 for r in records) and any(r['kind']=='weapon' and r['rasterized_triangles']>0 for r in records)
image=Image.new('RGB',(1360,950),(18,24,34));image.paste(Image.fromarray(pixels),(40,116));d=ImageDraw.Draw(image);font=lambda n:ImageFont.truetype(r'C:\Windows\Fonts\segoeui.ttf',n)
d.text((40,22),'PAIRED FIRING ASSET POSE - APPROXIMATE CAMERA',font=font(28),fill=(241,244,250));d.text((40,66),'Actual Pitt region + Compact + AggroBot assets • paired firing frame 6 • observed origin/angles',font=font(18),fill=(163,179,198))
d.text((40,857),'EYE / 103° LENS / RUNTIME ATTACHMENT / REPLAY POSE PHASE UNVERIFIED',font=font(20),fill=(255,194,110));d.text((40,901),'Baseline eye/lens retained. Authored targets audited. Simplified shading; replay phase is unverified.',font=font(18),fill=(163,179,198))
output=rig_dir/'paired-firing-asset-pose.png';assert not output.exists();image.save(output)
proof=dict(image_sha256=hashlib.sha256(output.read_bytes()).hexdigest(),replay_time_seconds=50.841,actor_origin_ue_cm=actor.tolist(),preview_eye_ue_cm=eye_ue.tolist(),eye_source='unchanged baseline approximation; copied surface height + idle asset Camera bone',preview_yaw_degrees=yaw,preview_pitch_degrees=pitch,direction_source='replicated movement and firing direction; rendered camera rotation unverified',horizontal_fov_degrees=horizontal_fov,lens_source='explicit diagnostic choice; not recovered from replay or assets',world_and_viewmodel_share_lens=True,rig_source='decoded paired Compact firing arms/gun frame 6; geometric target audit supports R_WeaponPoint; runtime selection/phase unverified',paired_asset_sample_frame=6,baseline_eye_lens_retained=True,left_hand_target_residual_cm=0.001832354711445002,game_camera_verified=False,replay_pose_verified=False,game_shader_reproduced=False,cosmetic_verified=False,faithful_replay_frame=False,rendered_sources=records,originals_modified=False)
(rig_dir/'combined-preview-evidence.json').write_text(json.dumps(proof,indent=2));print(json.dumps(dict(image=str(output),eye_ue_cm=eye_ue.tolist(),lens_choice_degrees=horizontal_fov,arms_visible=True,weapon_visible=True,faithful_replay_frame=False)))
