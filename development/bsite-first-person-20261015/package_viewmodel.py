"""Append the already verified static camera-relative asset pose, preserving world bytes."""
from pathlib import Path
import json,struct,hashlib,sys,io
import numpy as np
from PIL import Image
ROOT=Path(__file__).resolve().parent;WORK=ROOT.parent
sys.path.insert(0,str(WORK/'fidelity-pass'))
from fidelity_pose_rig import load_gltf
def sha(p):return hashlib.sha256(Path(p).read_bytes()).hexdigest()
source=WORK/'native-bsite-milestone-20261015/package-input/B Site Partial Snapshot.glb';payload=source.read_bytes();n=struct.unpack_from('<I',payload,12)[0];doc=json.loads(payload[20:20+n]);blob=bytearray(payload[28+n:]);assert len(blob)==doc['buffers'][0]['byteLength']
rigfile=WORK/'fidelity-pass/firing-rig/camera-relative-rig.npz';rigmeta=WORK/'fidelity-pass/firing-rig/rig-pose-evidence.json';rig=json.loads(rigmeta.read_text(encoding='utf-8'));arrays=np.load(rigfile,allow_pickle=False);assert rig['actual_asset_pose'] and not rig['actual_replay_animation_phase']
render=json.loads((WORK/'matched-reference-20261014/rendered/preview-evidence.json').read_text(encoding='utf-8'))
textures={p['material']:p['albedo'] for p in render['rendered_sources'] if p['kind'] in ('arms','weapon')}
rows=[dict(path=str(p),sha256=sha(p)) for p in [source,rigfile,rigmeta]]
def view(data,target=None):
 while len(blob)%4:blob.append(0)
 row=dict(buffer=0,byteOffset=len(blob),byteLength=len(data));blob.extend(data)
 if target:row['target']=target
 i=len(doc['bufferViews']);doc['bufferViews'].append(row);return i
def accessor(value,kind):
 value=np.asarray(value,dtype='<u4' if kind=='SCALAR' else '<f4');assert np.isfinite(value).all()
 row=dict(bufferView=view(value.tobytes(),34963 if kind=='SCALAR' else 34962),componentType=5125 if kind=='SCALAR' else 5126,count=len(value),type=kind)
 if kind=='VEC3':row.update(min=value.min(axis=0).tolist(),max=value.max(axis=0).tolist())
 i=len(doc['accessors']);doc['accessors'].append(row);return i
nodes=[];triangles=0;pixels=9830400
for part in rig['parts']:
 i=part['index'];points=arrays[f'{i}_positions'];faces=arrays[f'{i}_faces'].astype(np.uint32);uv=arrays[f'{i}_uv'];triangles+=len(faces)
 material=dict(name=part['material'],doubleSided=True,pbrMetallicRoughness=dict(baseColorFactor=[1,1,1,1],metallicFactor=0,roughnessFactor=1))
 if textures[part['material']]:
  path=Path(textures[part['material']]);png=path.read_bytes();image=Image.open(io.BytesIO(png));w,h=image.size;pixels+=min(w,2048)*max(1,h*min(w,2048)//w)
  im=len(doc['images']);doc['images'].append(dict(name=path.stem,bufferView=view(png),mimeType='image/png'));tx=len(doc['textures']);doc['textures'].append(dict(source=im,sampler=0));material['pbrMetallicRoughness']['baseColorTexture']=dict(index=tx,texCoord=0);rows.append(dict(path=str(path),sha256=sha(path)))
 else:material['pbrMetallicRoughness']['baseColorFactor']=[.76,.8,.86,1]
 m=len(doc['materials']);doc['materials'].append(material)
 # No fabricated bone normals: native importer computes face normals from the recovered posed geometry.
 primitive=dict(attributes=dict(POSITION=accessor(points,'VEC3'),TEXCOORD_0=accessor(uv,'VEC2')),indices=accessor(faces.reshape(-1),'SCALAR'),material=m,mode=4)
 mesh=len(doc['meshes']);doc['meshes'].append(dict(name=part['kind']+' recovered pose',primitives=[primitive]));node=len(doc['nodes']);doc['nodes'].append(dict(name=part['kind']+' camera-relative '+str(i),mesh=mesh));doc['scenes'][0]['nodes'].append(node);nodes.append(node)
assert triangles==17393 and pixels<32000000
note='Frozen B Site at 50.834 s. Camera timeline only. Approximate static arms/Compact pose (asset fire frame 6), eye/lens; cosmetics missing. Body/replay animation and VFX/shaders incomplete.'
doc['asset']['extras'].update(mvmScopeNote=note,mvmCameraRelativeNodes=nodes,ViewmodelPose='Recovered paired firing asset frame 6; replay phase unverified',ViewmodelProjection='Camera-relative overlay; shares authored horizontal lens; world occlusion not reproduced',AgentWeaponPosesPresent=True,ReplayPoseVerified=False,CosmeticsVerified=False)
while len(blob)%4:blob.append(0)
doc['buffers'][0]['byteLength']=len(blob);encoded=json.dumps(doc,separators=(',',':')).encode('utf-8')
while len(encoded)%4:encoded+=b' '
output=ROOT/'package-input/B Site First Person.glb';output.parent.mkdir(exist_ok=True);assert not output.exists()
output.write_bytes(struct.pack('<III',0x46546c67,2,28+len(encoded)+len(blob))+struct.pack('<II',len(encoded),0x4e4f534a)+encoded+struct.pack('<II',len(blob),0x004e4942)+blob)
proof=dict(scene_sha256=sha(output),bytes=output.stat().st_size,source_files=rows,world_triangles=19075,viewmodel_triangles=triangles,total_triangles=19075+triangles,camera_relative_nodes=nodes,texture_pixels=pixels,scope_note=note,actual_asset_pose=True,replay_pose_verified=False,cosmetics_verified=False,source_replay_time_seconds=50.834,original_world_geometry_unchanged=True)
(ROOT/'viewmodel-package-evidence.json').write_text(json.dumps(proof,indent=2),encoding='utf-8');print(json.dumps(proof))
