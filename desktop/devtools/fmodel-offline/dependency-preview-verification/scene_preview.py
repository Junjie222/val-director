"""Original copied-asset scene diagnostic; source transforms, albedo-only shader."""
from pathlib import Path
import hashlib,json,math,struct,sys
import numpy as np
from PIL import Image,ImageDraw,ImageFont
root=Path(sys.argv[1]).resolve() if len(sys.argv)==2 else Path(__file__).resolve().parent;export=root/'region-export-verified';selection=json.loads((root/'region-selection.json').read_text());inspection=json.loads((root/'placement-inspection/dependency-probe.json').read_text())
def digest(p):return hashlib.sha256(p.read_bytes()).hexdigest()
def rotation(q):
    x,y,z,w=q
    assert abs(sum(v*v for v in q)-1)<.00001
    return np.array([[1-2*(y*y+z*z),2*(x*y-z*w),2*(x*z+y*w)],[2*(x*y+z*w),1-2*(x*x+z*z),2*(y*z-x*w)],[2*(x*z-y*w),2*(y*z+x*w),1-2*(x*x+y*y)]])
parts=[];records=[];material_bindings=[];basis_errors=[]
material_files={p.stem:p for p in export.rglob('*.json') if p.name!='dependency-probe.json'}
for selected in selection['components']:
    matched=[c for c in inspection['Components'] if c.get('MapPackage')==selected['MapPackage'] and c.get('Owner')==selected['Owner'] and c.get('MeshPackage')==selected['MeshPackage']];assert len(matched)==1;c=matched[0]
    r=rotation(c['RotationUEQuat']);scale=np.array(c['Scale3D']);translation=np.array(c['TranslationUECm'])
    basis=np.array([[0,0,0],[100,0,0],[0,100,0],[0,0,100]])*scale;basis=basis@r.T+translation;error=float(np.abs(basis-np.array(c['WorldBasisPointsUECm'])).max());assert error<.02;basis_errors.append(error)
    path=next(export.rglob(Path(c['MeshPackage']).stem+'.glb'));blob=path.read_bytes();n=struct.unpack_from('<I',blob,12)[0];doc=json.loads(blob[20:20+n]);at=20+n;size=struct.unpack_from('<I',blob,at)[0];data=blob[at+8:at+8+size]
    types={5121:np.uint8,5123:np.uint16,5125:np.uint32,5126:np.float32};widths={'SCALAR':1,'VEC2':2,'VEC3':3,'VEC4':4,'MAT4':16}
    def read(i):
        a=doc['accessors'][i];v=doc['bufferViews'][a['bufferView']];dtype=types[a['componentType']];components=widths[a['type']];size=np.dtype(dtype).itemsize
        return np.ndarray((a['count'],components),dtype=dtype,buffer=data,offset=v.get('byteOffset',0)+a.get('byteOffset',0),strides=(v.get('byteStride',components*size),size)).astype(float)
    points=[];triangle_count=0
    for mesh in doc['meshes']:
        for p in mesh['primitives']:
            local=read(p['attributes']['POSITION']);assert np.isfinite(local).all();ue=local[:,[0,2,1]]*100;world_ue=(ue*scale)@r.T+translation;world=world_ue[:,[0,2,1]]*.01
            faces=read(p['indices']).astype(int).reshape(-1,3);assert faces.min()>=0 and faces.max()<len(local);uv=read(p['attributes']['TEXCOORD_0']);assert np.isfinite(uv).all()
            name=doc['materials'][p['material']]['name'];assert name in material_files;material=material_files[name];metadata=json.loads(material.read_text());textures=metadata.get('Textures',{});ref=textures.get('PM_Diffuse') or textures.get('Albedo');texture=None;texpath=None
            if ref:
                texpath=export/(ref.split('.')[0].replace('/Game/','ShooterGame/Content/').replace('/Engine/','Engine/Content/')+'.png');assert texpath.exists();texture=np.asarray(Image.open(texpath).convert('RGB'))
            parts.append((world,faces,uv,texture));points.append(world_ue);triangle_count+=len(faces)
            material_bindings.append(dict(component=c['Owner'],material=name,material_json=material.relative_to(root).as_posix(),albedo_png=texpath.relative_to(root).as_posix() if texpath else None,triangles=len(faces)))
    allpoints=np.concatenate(points);records.append(dict(component=c['Owner'],mesh_package=c['MeshPackage'],glb=path.relative_to(root).as_posix(),glb_sha256=digest(path),triangles=triangle_count,world_bounds_ue_cm=dict(min=allpoints.min(axis=0).tolist(),max=allpoints.max(axis=0).tolist()),source_transform=c,source_basis_error_cm=error))
actor_ue=np.array(selection['actor_origin_ue_cm']);actor=actor_ue[[0,2,1]]*.01
# Independent diagnostic orbit camera. These values are not replay POV data.
target=actor+np.array([0,2,0]);eye=target+np.array([-18,17,-23]);forward=target-eye;forward/=np.linalg.norm(forward);right=np.cross(forward,[0,1,0]);right/=np.linalg.norm(right);up=np.cross(right,forward);basis=np.array([right,up,-forward])
width,height=1600,820;pixels=np.zeros((height,width,3),dtype=np.uint8);pixels[:]=(31,42,56);depth=np.full((height,width),-np.inf);scale_px=width/44;light=np.array([-.5,.8,-.2]);light/=np.linalg.norm(light)
for x,faces,uv,texture in parts:
    v=(x-target)@basis.T;screen=np.c_[v[:,0]*scale_px+width/2,-v[:,1]*scale_px+height/2]
    for f in faces:
        t=screen[f];lo=np.floor(t.min(axis=0)).astype(int);hi=np.ceil(t.max(axis=0)).astype(int);x0,y0=max(0,lo[0]),max(0,lo[1]);x1,y1=min(width-1,hi[0]),min(height-1,hi[1])
        if x1<x0 or y1<y0:continue
        den=(t[1,1]-t[2,1])*(t[0,0]-t[2,0])+(t[2,0]-t[1,0])*(t[0,1]-t[2,1])
        if abs(den)<1e-10:continue
        yy,xx=np.mgrid[y0:y1+1,x0:x1+1];w0=((t[1,1]-t[2,1])*(xx+.5-t[2,0])+(t[2,0]-t[1,0])*(yy+.5-t[2,1]))/den;w1=((t[2,1]-t[0,1])*(xx+.5-t[2,0])+(t[0,0]-t[2,0])*(yy+.5-t[2,1]))/den;w2=1-w0-w1
        z=w0*v[f[0],2]+w1*v[f[1],2]+w2*v[f[2],2];mask=(w0>=0)&(w1>=0)&(w2>=0)&(z>depth[y0:y1+1,x0:x1+1])
        if not mask.any():continue
        normal=np.cross(x[f[1]]-x[f[0]],x[f[2]]-x[f[0]]);normal/=max(np.linalg.norm(normal),1e-15);shade=.55+.40*abs(normal@light)
        if texture is not None:
            coord=w0[:,:,None]*uv[f[0]]+w1[:,:,None]*uv[f[1]]+w2[:,:,None]*uv[f[2]];u=((coord[:,:,0]%1)*texture.shape[1]).astype(int)%texture.shape[1];q=((coord[:,:,1]%1)*texture.shape[0]).astype(int)%texture.shape[0];color=(texture[q,u]*shade).astype(np.uint8)
        else:color=np.zeros((*mask.shape,3),dtype=np.uint8);color[:]=np.array([190,201,211])*shade
        depth[y0:y1+1,x0:x1+1][mask]=z[mask];pixels[y0:y1+1,x0:x1+1][mask]=color[mask]
image=Image.new('RGB',(1680,1060),(18,24,34));image.paste(Image.fromarray(pixels),(40,116));draw=ImageDraw.Draw(image);font=lambda n:ImageFont.truetype(r'C:\Windows\Fonts\segoeui.ttf',n)
draw.text((40,22),'ACTUAL PITT ASSETS  /  LOCAL SCENE DIAGNOSTIC',font=font(28),fill=(237,243,250));draw.text((40,65),'8 copied static components • original material overrides + albedo • source world transforms',font=font(19),fill=(159,174,192))
projected=(actor-target)@basis.T;marker=(40+projected[0]*scale_px+width/2,116-projected[1]*scale_px+height/2);mx,my=marker
draw.ellipse((mx-7,my-7,mx+7,my+7),fill=(255,168,70),outline=(255,228,186),width=2);draw.line((mx+9,my-6,mx+80,my-55),fill=(255,191,109),width=2);draw.text((mx+86,my-73),'Actor 1510 origin',font=font(18),fill=(255,211,151));draw.text((mx+86,my-48),'50.841 s • observation marker',font=font(16),fill=(255,211,151))
draw.text((40,954),'DIAGNOSTIC ORBIT CAMERA • albedo-only shading • partial region • firing pose and game POV unverified',font=font(20),fill=(246,191,112));draw.text((40,1002),'Marker uses the owned replay position. The frozen editor is unchanged. No faithful replay frame is claimed.',font=font(18),fill=(159,174,192))
target_image=root/'actual-pitt-region-preview.png';assert not target_image.exists();image.save(target_image)
ground=[]
for x,faces,uv,texture in parts:
    ue=x[:,[0,2,1]]*100
    for f in faces:
        t=ue[f];a,b,c=t[:,:2];den=(b[1]-c[1])*(a[0]-c[0])+(c[0]-b[0])*(a[1]-c[1])
        if abs(den)<1e-7:continue
        w0=((b[1]-c[1])*(actor_ue[0]-c[0])+(c[0]-b[0])*(actor_ue[1]-c[1]))/den;w1=((c[1]-a[1])*(actor_ue[0]-c[0])+(a[0]-c[0])*(actor_ue[1]-c[1]))/den;w2=1-w0-w1
        if min(w0,w1,w2)>=-1e-7:
            z=w0*t[0,2]+w1*t[1,2]+w2*t[2,2]
            if z<actor_ue[2]:ground.append(float(z))
nearest=max(ground) if ground else None
proof=dict(image_sha256=digest(target_image),actual_static_components=len(records),actual_triangles=sum(r['triangles'] for r in records),components=records,material_bindings=material_bindings,actor_source_sha256=selection['replay_sha256'],actor_guid=1510,observed_time_seconds=50.841,actor_origin_ue_cm=actor_ue.tolist(),actor_origin_gltf_m=actor.tolist(),export_basis='glTF_m=(UE.x, UE.z, UE.y)*0.01; local vertices inverse-converted, then copied UE component transforms applied',basis_check_points=32,max_source_basis_error_cm=max(basis_errors),source_streaming_levels=inspection['StreamingLevels'],nearest_copied_surface_below_actor_z_ue_cm=nearest,origin_clearance_above_copied_surface_cm=float(actor_ue[2]-nearest) if nearest is not None else None,camera=dict(kind='diagnostic orthographic orbit',eye_gltf_m=eye.tolist(),target_gltf_m=target.tolist(),horizontal_width_m=44,verified_game_camera=False),untextured_material_sections=sum(r['albedo_png'] is None for r in material_bindings),game_shader_reproduced=False,cosmetic_selection_verified=False,firing_pose_verified=False,faithful_replay_frame=False)
(root/'scene-placement-and-preview.json').write_text(json.dumps(proof,indent=2));print(json.dumps(dict(image=str(target_image),components=len(records),triangles=proof['actual_triangles'],max_basis_error_cm=proof['max_source_basis_error_cm'],surface_z_cm=nearest,clearance_cm=proof['origin_clearance_above_copied_surface_cm'])))
