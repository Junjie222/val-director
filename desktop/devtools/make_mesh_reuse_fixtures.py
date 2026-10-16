"""Small original GLB regression fixtures; no game content."""
import argparse,json,struct
from pathlib import Path
script=Path(__file__).resolve();default=script.parent.parent/'scene-fixtures' if script.parent.name=='devtools' else script.parent/'desktop-stage'/'scene-fixtures'
parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--output',type=Path,default=default);root=parser.parse_args().output
data=(root/'original-checker.glb').read_bytes();length=struct.unpack_from('<I',data,12)[0]
doc=json.loads(data[20:20+length]);binary=data[28+length:]
def write(name,value,payload):
    payload+=b'\0'*(-len(payload)%4)
    encoded=json.dumps(value,separators=(',',':')).encode();encoded+=b' '*(-len(encoded)%4)
    (root/name).write_bytes(struct.pack('<III',0x46546c67,2,28+len(encoded)+len(payload))+struct.pack('<II',len(encoded),0x4e4f534a)+encoded+struct.pack('<II',len(payload),0x004e4942)+payload)
flat=json.loads(json.dumps(doc));del flat['meshes'][0]['primitives'][0]['attributes']['NORMAL'];flat['asset']['generator']='Original flat-face vertex-reuse regression'
write('synthetic-flat-reuse.glb',flat,binary)
mirror=json.loads(json.dumps(doc));mirror['nodes'][0]['scale']=[-2,3,.5];mirror['asset']['generator']='Original mirrored nonuniform vertex-reuse regression'
write('synthetic-mirror-reuse.glb',mirror,binary)
positions=[0,0,0,1,0,0,0,1,0,0,0,1];payload=struct.pack('<12f6H',*positions,0,1,2,0,3,1)
crease=dict(asset=dict(version='2.0',generator='Original two-face hard-edge regression'),scene=0,scenes=[dict(nodes=[0])],nodes=[dict(mesh=0)],buffers=[dict(byteLength=len(payload))],bufferViews=[dict(buffer=0,byteOffset=0,byteLength=48),dict(buffer=0,byteOffset=48,byteLength=12)],accessors=[dict(bufferView=0,componentType=5126,count=4,type='VEC3',min=[0,0,0],max=[1,1,1]),dict(bufferView=1,componentType=5123,count=6,type='SCALAR')],meshes=[dict(primitives=[dict(attributes=dict(POSITION=0),indices=1,mode=4)])])
write('synthetic-crease-reuse.glb',crease,payload)
data=(root/'synthetic-size-143300-67.glb').read_bytes();length=struct.unpack_from('<I',data,12)[0];large=json.loads(data[20:20+length]);binary=data[28+length:]
parts=large['meshes'][0]['primitives'];values=[]
for primitive in parts:
    accessor=large['accessors'][primitive['indices']];view=large['bufferViews'][accessor['bufferView']];offset=view['byteOffset']
    values.extend(struct.unpack_from('<'+str(accessor['count'])+'I',binary,offset))
offset=len(binary);block=struct.pack('<'+str(len(values))+'I',*values);binary+=block
large['bufferViews'].append(dict(buffer=0,byteOffset=offset,byteLength=len(block)));large['accessors'].append(dict(bufferView=len(large['bufferViews'])-1,componentType=5125,count=len(values),type='SCALAR'))
large['meshes'][0]['primitives']=[dict(attributes=dict(POSITION=0),indices=len(large['accessors'])-1,material=0,mode=4)];large['buffers'][0]['byteLength']=len(binary);large['asset']['generator']='Original single-material cache-saturation regression'
write('synthetic-cache-saturation.glb',large,binary)
print('Four original regression fixtures written.')
