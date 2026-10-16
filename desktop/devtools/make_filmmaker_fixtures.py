"""Original synthetic fixtures. No downloaded map or game content."""
import argparse,json,struct
from pathlib import Path
script=Path(__file__).resolve();default=script.parent.parent/'scene-fixtures' if script.parent.name=='devtools' else script.parent/'desktop-stage'/'scene-fixtures'
parser=argparse.ArgumentParser(description=__doc__);parser.add_argument('--output',type=Path,default=default)
root=parser.parse_args().output
def chunks(path):
    data=path.read_bytes();size=struct.unpack_from('<I',data,12)[0]
    return json.loads(data[20:20+size]),data[28+size:]
def write(name,doc,binary):
    binary+=b'\0'*(-len(binary)%4)
    payload=json.dumps(doc,separators=(',',':')).encode();payload+=b' '*(-len(payload)%4)
    (root/name).write_bytes(struct.pack('<III',0x46546c67,2,28+len(payload)+len(binary))+struct.pack('<II',len(payload),0x4e4f534a)+payload+struct.pack('<II',len(binary),0x004e4942)+binary)
doc,binary=chunks(root/'original-checker.glb')
doc['asset']['generator']='Original synthetic nonzero-origin camera fixture'
doc['nodes'][0]['translation']=[40,6,-25]
doc['nodes'][0]['scale']=[1.5,.75,2]
write('synthetic-offset-checker.glb',doc,binary)
unlit=json.loads(json.dumps(doc));unlit['extensionsUsed']=['KHR_materials_unlit'];unlit['extensionsRequired']=['KHR_materials_unlit'];unlit['materials'][0]['extensions']={'KHR_materials_unlit':{}}
write('synthetic-required-unlit.glb',unlit,binary)
count=82447;columns=288
positions=[((i%columns)*.1,0,(i//columns)*.1) for i in range(count)]
binary=struct.pack('<'+str(count*3)+'f',*(v for p in positions for v in p))
views=[dict(buffer=0,byteOffset=0,byteLength=len(binary))]
accessors=[dict(bufferView=0,componentType=5126,count=count,type='VEC3',min=[0,0,0],max=[28.7,0,28.6])]
indices=[]
for row in range(286):
    for column in range(287):
        a=row*columns+column;b=a+1;c=a+columns;d=c+1
        indices.extend([a,c,b,b,c,d])
indices=indices[:143300*3]
materials=[];primitives=[];cursor=0
for material in range(67):
    triangles=143300//67+(material<143300%67)
    values=indices[cursor:cursor+triangles*3];cursor+=triangles*3
    block=struct.pack('<'+str(len(values))+'I',*values)
    views.append(dict(buffer=0,byteOffset=len(binary),byteLength=len(block)));binary+=block
    accessors.append(dict(bufferView=len(views)-1,componentType=5125,count=len(values),type='SCALAR'))
    materials.append(dict(name=f'Original synthetic color {material}',doubleSided=True,pbrMetallicRoughness=dict(baseColorFactor=[.2+(material%5)*.12,.25+(material%7)*.08,.2+(material%3)*.18,1],metallicFactor=0,roughnessFactor=1)))
    primitives.append(dict(attributes=dict(POSITION=0),indices=len(accessors)-1,material=material,mode=4))
doc=dict(asset=dict(version='2.0',generator='Original synthetic size/material benchmark, not Haven or Valorant'),scene=0,scenes=[dict(nodes=[0])],nodes=[dict(mesh=0,translation=[400,15,-200])],buffers=[dict(byteLength=len(binary))],bufferViews=views,accessors=accessors,materials=materials,meshes=[dict(primitives=primitives)])
write('synthetic-size-143300-67.glb',doc,binary)
print('Original fixtures generated:',root)
