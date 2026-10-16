"""Actual exported albedo+UV diagnostic. Simplified shading, no game POV/pose."""
from pathlib import Path
import hashlib,io,json,math,struct,sys
import numpy as np
from PIL import Image,ImageDraw,ImageFont
root=Path(sys.argv[1]).resolve() if len(sys.argv)==2 else Path(__file__).resolve().parent;export=root/'model-material-export'
def load(path):
    b=path.read_bytes();n=struct.unpack_from('<I',b,12)[0];d=json.loads(b[20:20+n]);at=20+n;size=struct.unpack_from('<I',b,at)[0];blob=b[at+8:at+8+size]
    formats={5121:np.uint8,5123:np.uint16,5125:np.uint32,5126:np.float32};width={'SCALAR':1,'VEC2':2,'VEC3':3,'VEC4':4,'MAT4':16}
    def accessor(i):
        a=d['accessors'][i];v=d['bufferViews'][a['bufferView']];dtype=formats[a['componentType']];w=width[a['type']];byte=np.dtype(dtype).itemsize
        return np.ndarray((a['count'],w),dtype=dtype,buffer=blob,offset=v.get('byteOffset',0)+a.get('byteOffset',0),strides=(v.get('byteStride',w*byte),byte)).astype(float)
    material_files={p.stem:p for p in export.rglob('*.json') if p.name!='dependency-probe.json'};parts=[];binding=[]
    for mesh in d['meshes']:
        for p in mesh['primitives']:
            name=d['materials'][p['material']]['name'];texture=None;texture_path=None
            if name in material_files:
                m=json.loads(material_files[name].read_text());ref=m.get('Textures',{}).get('PM_Diffuse') or m.get('Textures',{}).get('Albedo')
                if ref:
                    target=ref.split('.')[0].replace('/Game/','ShooterGame/Content/').replace('/Engine/','Engine/Content/')+'.png';texture_path=export/target
                    assert texture_path.exists(),str(texture_path);texture=np.asarray(Image.open(texture_path).convert('RGB'))
            x=accessor(p['attributes']['POSITION']);faces=accessor(p['indices']).astype(int).reshape(-1,3);uv=accessor(p['attributes']['TEXCOORD_0'])
            parts.append((x,faces,uv,texture));binding.append(dict(material=name,texture=str(texture_path) if texture_path else None,triangles=len(faces)))
    return parts,binding
def render(path,yaw,pitch,width=700,height=630):
    parts,binding=load(path);allx=np.concatenate([p[0] for p in parts]);center=(allx.min(axis=0)+allx.max(axis=0))/2
    a,b=map(math.radians,(yaw,pitch));ry=np.array([[math.cos(a),0,math.sin(a)],[0,1,0],[-math.sin(a),0,math.cos(a)]]);rx=np.array([[1,0,0],[0,math.cos(b),-math.sin(b)],[0,math.sin(b),math.cos(b)]]);rotation=rx@ry
    allv=(allx-center)@rotation.T;bounds=(allv[:,:2].min(axis=0),allv[:,:2].max(axis=0));scale=min((width-70)/(bounds[1][0]-bounds[0][0]),(height-70)/(bounds[1][1]-bounds[0][1]));mid=(bounds[0]+bounds[1])/2
    pixels=np.zeros((height,width,3),dtype=np.uint8);pixels[:]=(26,35,48);depth=np.full((height,width),-np.inf);light=np.array([-.4,.6,1.]);light/=np.linalg.norm(light)
    for x,faces,uv,texture in parts:
        v=(x-center)@rotation.T;screen=np.c_[(v[:,0]-mid[0])*scale+width/2,-(v[:,1]-mid[1])*scale+height/2]
        for f in faces:
            t=screen[f];lo=np.floor(t.min(axis=0)).astype(int);hi=np.ceil(t.max(axis=0)).astype(int);x0,y0=max(0,lo[0]),max(0,lo[1]);x1,y1=min(width-1,hi[0]),min(height-1,hi[1])
            if x1<x0 or y1<y0:continue
            denominator=(t[1,1]-t[2,1])*(t[0,0]-t[2,0])+(t[2,0]-t[1,0])*(t[0,1]-t[2,1])
            if abs(denominator)<1e-10:continue
            yy,xx=np.mgrid[y0:y1+1,x0:x1+1];w0=((t[1,1]-t[2,1])*(xx+.5-t[2,0])+(t[2,0]-t[1,0])*(yy+.5-t[2,1]))/denominator;w1=((t[2,1]-t[0,1])*(xx+.5-t[2,0])+(t[0,0]-t[2,0])*(yy+.5-t[2,1]))/denominator;w2=1-w0-w1
            z=w0*v[f[0],2]+w1*v[f[1],2]+w2*v[f[2],2];mask=(w0>=0)&(w1>=0)&(w2>=0)&(z>depth[y0:y1+1,x0:x1+1]);
            if not mask.any():continue
            normal=np.cross(v[f[1]]-v[f[0]],v[f[2]]-v[f[0]]);normal/=max(np.linalg.norm(normal),1e-15);shade=.40+.56*abs(normal@light)
            if texture is not None:
                coord=w0[:,:,None]*uv[f[0]]+w1[:,:,None]*uv[f[1]]+w2[:,:,None]*uv[f[2]];u=((coord[:,:,0]%1)*texture.shape[1]).astype(int)%texture.shape[1];q=((coord[:,:,1]%1)*texture.shape[0]).astype(int)%texture.shape[0];color=(texture[q,u]*shade).astype(np.uint8)
            else:color=np.zeros((*mask.shape,3),dtype=np.uint8);color[:]=np.array([195,210,226])*shade
            depth[y0:y1+1,x0:x1+1][mask]=z[mask];pixels[y0:y1+1,x0:x1+1][mask]=color[mask]
    return Image.fromarray(pixels),binding
image=Image.new('RGB',(1480,900),(18,24,34));d=ImageDraw.Draw(image);font=lambda n:ImageFont.truetype(r'C:\Windows\Fonts\segoeui.ttf',n)
d.text((38,23),'ACTUAL BASE ASSETS  /  EXPORTED ALBEDO + UV PREVIEW',font=font(26),fill=(237,243,250));d.text((38,64),'Real copied geometry and textures • simplified offscreen shading • reference mesh positions',font=font(18),fill=(159,174,192))
compact=next(export.rglob('GN_Compact_S0_Skelmesh.glb'));arms=next(export.rglob('FP_AggroBot_S0_Skelmesh.glb'));bindings=[]
for path,at,label,angle in ((compact,(28,120),'Compact base model  |  source material + albedo',(35,-15)),(arms,(752,120),'AggroBot base arms  |  source material + albedo',(-48,15))):
    panel,binding=render(path,*angle);image.paste(panel,at);d.text((at[0]+12,772),label,font=font(19),fill=(221,232,244));bindings.append(dict(mesh=str(path),materials=binding))
d.text((38,828),'GAME SHADER, COSMETIC SELECTION, CAMERA AND FIRING POSE UNVERIFIED',font=font(20),fill=(246,191,112));d.text((38,862),'Actual albedo diagnostic; no reconstructed replay frame. Untextured slots use neutral shading.',font=font(18),fill=(159,174,192))
target=root/'actual-textured-model-preview.png';assert not target.exists();image.save(target);target.with_suffix('.json').write_text(json.dumps(dict(image=str(target),sha256=hashlib.sha256(target.read_bytes()).hexdigest(),bindings=bindings,actual_geometry=True,actual_albedo=True,simplified_shader=True,game_camera=None,firing_pose=None,faithful_replay_frame=False),indent=2));print(str(target))
