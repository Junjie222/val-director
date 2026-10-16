"""Original synthetic COLOR_0 rejection fixture, never game geometry."""
import argparse,json,struct
from pathlib import Path
script=Path(__file__).resolve();default=script.parent.parent/'scene-fixtures' if script.parent.name=='devtools' else script.parent/'desktop-stage'/'scene-fixtures'
parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--output',type=Path,default=default);root=parser.parse_args().output
p=root/'original-checker.glb';data=p.read_bytes();n=struct.unpack_from('<I',data,12)[0];doc=json.loads(data[20:20+n]);binary=data[28+n:];count=doc['accessors'][0]['count'];offset=len(binary);colors=[]
for i in range(count):colors.extend((1.,0.,0.,1.) if i%2==0 else (0.,1.,0.,1.))
binary+=struct.pack('<'+str(count*4)+'f',*colors)
doc['bufferViews'].append(dict(buffer=0,byteOffset=offset,byteLength=count*16))
doc['accessors'].append(dict(bufferView=len(doc['bufferViews'])-1,componentType=5126,count=count,type='VEC4'))
doc['meshes'][0]['primitives'][0]['attributes']['COLOR_0']=len(doc['accessors'])-1
doc['asset']['generator']='Original synthetic vertex-color refusal fixture'
doc['buffers'][0]['byteLength']=len(binary)
j=json.dumps(doc,separators=(',',':')).encode();j+=b' '*(-len(j)%4);binary+=b'\0'*(-len(binary)%4)
(root/'synthetic-vertex-colors.glb').write_bytes(struct.pack('<III',0x46546c67,2,28+len(j)+len(binary))+struct.pack('<II',len(j),0x4e4f534a)+j+struct.pack('<II',len(binary),0x004e4942)+binary)
print('Original synthetic COLOR_0 fixture written')

