"""Original textured static GLB fixtures, not game assets."""
import io,json,struct
from pathlib import Path
from PIL import Image
root=Path(__file__).resolve().parent/'scene-import-fixtures';root.mkdir(exist_ok=True)
image=Image.new('RGB',(16,16))
for y in range(16):
 for x in range(16):image.putpixel((x,y),(220,170,70) if ((x//4+y//4)%2) else (40,140,165))
png=io.BytesIO();image.save(png,format='PNG')
sections=[struct.pack('<12f',-2,0,0,2,0,0,2,4,0,-2,4,0),struct.pack('<12f',*( [0,0,1]*4)),struct.pack('<8f',0,1,1,1,1,0,0,0),struct.pack('<6H',0,1,2,0,2,3),png.getvalue()]
binary=b'';views=[]
for data in sections:
 binary+=b'\0'*((-len(binary))%4);views.append(dict(buffer=0,byteOffset=len(binary),byteLength=len(data)));binary+=data
binary+=b'\0'*((-len(binary))%4)
doc=dict(asset=dict(version='2.0',generator='Original Codex static import test fixture'),scene=0,scenes=[dict(nodes=[0])],nodes=[dict(mesh=0)],buffers=[dict(byteLength=len(binary))],bufferViews=views,accessors=[dict(bufferView=0,componentType=5126,count=4,type='VEC3',min=[-2,0,0],max=[2,4,0]),dict(bufferView=1,componentType=5126,count=4,type='VEC3'),dict(bufferView=2,componentType=5126,count=4,type='VEC2'),dict(bufferView=3,componentType=5123,count=6,type='SCALAR')],images=[dict(bufferView=4,mimeType='image/png')],textures=[dict(source=0)],materials=[dict(name='Original checker material',doubleSided=True,pbrMetallicRoughness=dict(baseColorFactor=[1,1,1,1],baseColorTexture=dict(index=0),metallicFactor=0,roughnessFactor=1))],meshes=[dict(primitives=[dict(attributes=dict(POSITION=0,NORMAL=1,TEXCOORD_0=2),indices=3,material=0,mode=4)])])
def write(name,value):
 payload=json.dumps(value,separators=(',',':')).encode();payload+=b' '*((-len(payload))%4)
 content=struct.pack('<III',0x46546c67,2,12+8+len(payload)+8+len(binary))+struct.pack('<II',len(payload),0x4e4f534a)+payload+struct.pack('<II',len(binary),0x004e4942)+binary
 (root/name).write_bytes(content)
write('original-checker.glb',doc)
bad=json.loads(json.dumps(doc));bad['images'][0]=dict(uri='../outside.png');write('traversal.glb',bad)
bad=json.loads(json.dumps(doc));bad['images'][0]=dict(uri='https://example.invalid/image.png');write('network.glb',bad)
bad=json.loads(json.dumps(doc));bad['extensionsRequired']=['KHR_draco_mesh_compression'];write('compressed.glb',bad)
(root/'truncated.glb').write_bytes((root/'original-checker.glb').read_bytes()[:-17])
print(root)
