"""Original offscreen preview of verified GLB geometry. No game camera/pose claim."""
from pathlib import Path
import hashlib,json,math,struct
import numpy as np
from PIL import Image,ImageDraw,ImageFont
work=Path(__file__).resolve().parents[1];root=work/'mapping-trial/copy-conversion-1'
def mesh(path):
    blob=path.read_bytes();n=struct.unpack_from('<I',blob,12)[0];doc=json.loads(blob[20:20+n]);at=20+n;length=struct.unpack_from('<I',blob,at)[0];data=blob[at+8:at+8+length]
    types={5121:np.uint8,5123:np.uint16,5125:np.uint32,5126:np.float32};width={'SCALAR':1,'VEC2':2,'VEC3':3,'VEC4':4,'MAT4':16}
    def read(i):
        a=doc['accessors'][i];v=doc['bufferViews'][a['bufferView']];dtype=types[a['componentType']];w=width[a['type']];size=np.dtype(dtype).itemsize
        return np.ndarray((a['count'],w),dtype=dtype,buffer=data,offset=v.get('byteOffset',0)+a.get('byteOffset',0),strides=(v.get('byteStride',w*size),size)).astype(float)
    positions=[];faces=[];offset=0
    for m in doc['meshes']:
        for p in m['primitives']:
            x=read(p['attributes']['POSITION']);positions.append(x);faces.append(read(p['indices']).astype(int).reshape(-1,3)+offset);offset+=len(x)
    return np.concatenate(positions),np.concatenate(faces)
def draw_model(image,path,box,yaw,pitch):
    x,f=mesh(path);x-=((x.min(axis=0)+x.max(axis=0))/2)
    a,b=map(math.radians,(yaw,pitch));ry=np.array([[math.cos(a),0,math.sin(a)],[0,1,0],[-math.sin(a),0,math.cos(a)]]);rx=np.array([[1,0,0],[0,math.cos(b),-math.sin(b)],[0,math.sin(b),math.cos(b)]])
    v=x@(rx@ry).T;minimum=v[:,:2].min(axis=0);maximum=v[:,:2].max(axis=0);scale=min((box[2]-box[0]-80)/(maximum[0]-minimum[0]),(box[3]-box[1]-80)/(maximum[1]-minimum[1]))
    screen=np.c_[((v[:,0]-(minimum[0]+maximum[0])/2)*scale+(box[0]+box[2])/2),(-(v[:,1]-(minimum[1]+maximum[1])/2)*scale+(box[1]+box[3])/2)]
    triangles=v[f];normal=np.cross(triangles[:,1]-triangles[:,0],triangles[:,2]-triangles[:,0]);normal/=np.maximum(np.linalg.norm(normal,axis=1)[:,None],1e-15)
    light=np.array([-.4,.6,1.]);light/=np.linalg.norm(light);shades=.24+.68*np.abs(normal@light);draw=ImageDraw.Draw(image)
    for i in np.argsort(triangles[:,:,2].mean(axis=1)):
        color=tuple(int(c*shades[i]) for c in (165,186,210));draw.polygon([tuple(p) for p in screen[f[i]]],fill=color)
image=Image.new('RGB',(1480,900),(18,24,34));d=ImageDraw.Draw(image)
font=lambda n:ImageFont.truetype(r'C:\Windows\Fonts\segoeui.ttf',n)
d.text((38,23),'ACTUAL ASSET GEOMETRY  /  OFFSCREEN DIAGNOSTIC',font=font(26),fill=(237,243,250))
d.text((38,64),'Owned installed 13.08 packages • 13.06 schema trial • reference mesh positions',font=font(18),fill=(159,174,192))
compact=next(root.glob('compact-first-person/**/*.glb'));arms=next(root.glob('aggrobot-first-person/**/*.glb'))
for path,box,label,angle in ((compact,(24,118,728,750),'Compact first-person base mesh  |  5,237 triangles / 12 bones',(35,-15)),(arms,(752,118,1456,750),'AggroBot first-person base mesh  |  12,156 triangles / 104 bones',(-48,15))):
    d.rounded_rectangle(box,radius=15,fill=(26,35,48),outline=(52,67,87));draw_model(image,path,box,*angle);d.text((box[0]+18,box[3]+15),label,font=font(18),fill=(221,232,244))
d.text((38,828),'NEUTRAL PLACEHOLDER SHADING • textures unavailable • camera, cosmetic and firing pose unverified',font=font(20),fill=(246,191,112))
d.text((38,862),'This is an actual-geometry preview, not a reconstructed replay frame. Frozen editor unchanged.',font=font(18),fill=(159,174,192))
target=work/'dependency-pass/actual-model-geometry-preview.png';assert not target.exists();image.save(target)
(target.with_suffix('.json')).write_text(json.dumps(dict(image=str(target),sha256=hashlib.sha256(target.read_bytes()).hexdigest(),source_meshes=[dict(path=str(p),sha256=hashlib.sha256(p.read_bytes()).hexdigest()) for p in (compact,arms)],actual_geometry=True,placeholder_shading=True,offscreen_orthographic=True,verified_game_camera=False,verified_firing_pose=False,first_person_replay_frame=False),indent=2))
print(str(target))
