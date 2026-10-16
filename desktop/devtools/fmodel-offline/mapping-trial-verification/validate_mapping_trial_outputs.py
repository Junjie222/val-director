from pathlib import Path
import hashlib,json,math,re,struct,sys
root=Path(sys.argv[1]).resolve() if len(sys.argv)==2 else Path(__file__).resolve().parent/'mapping-trial';output=root/'copy-conversion-1'
def require(value,message):
    if not value:raise ValueError(message)
def sha(path):return hashlib.sha256(path.read_bytes()).hexdigest()
def determinant4(v):
    a=[[v[c*4+r] for c in range(4)] for r in range(4)];det=1.0
    for i in range(4):
        k=max(range(i,4),key=lambda k:abs(a[k][i]))
        if abs(a[k][i])<1e-12:return 0.0
        if k!=i:a[i],a[k]=a[k],a[i];det=-det
        pivot=a[i][i];det*=pivot
        for k in range(i+1,4):
            scale=a[k][i]/pivot
            for c in range(i+1,4):a[k][c]-=scale*a[i][c]
    return det
def glb(path):
    blob=path.read_bytes();magic,version,size=struct.unpack_from('<III',blob)
    require((magic,version,size)==(0x46546c67,2,len(blob)),'GLB header')
    at=12;chunks=[]
    while at<len(blob):
        n,kind=struct.unpack_from('<II',blob,at);at+=8;require(n%4==0 and at+n<=len(blob),'chunk bounds');chunks.append((kind,blob[at:at+n]));at+=n
    require(len(chunks)==2 and chunks[0][0]==0x4e4f534a and chunks[1][0]==0x004e4942,'self-contained JSON+BIN')
    doc=json.loads(chunks[0][1]);data=chunks[1][1]
    require(len(doc['buffers'])==1 and 'uri' not in doc['buffers'][0] and doc['buffers'][0]['byteLength']<=len(data),'embedded buffer')
    formats={5120:('b',1),5121:('B',1),5122:('h',2),5123:('H',2),5125:('I',4),5126:('f',4)};widths={'SCALAR':1,'VEC2':2,'VEC3':3,'VEC4':4,'MAT4':16}
    values=[]
    for a in doc['accessors']:
        require('sparse' not in a,'sparse unsupported in bounded audit');v=doc['bufferViews'][a['bufferView']];require(v['buffer']==0,'buffer index')
        fmt,w=formats[a['componentType']];components=widths[a['type']];count=a['count'];require(0<count<1000000,'accessor budget')
        stride=v.get('byteStride',components*w);base=v.get('byteOffset',0)+a.get('byteOffset',0);end=base+(count-1)*stride+components*w
        require(stride>=components*w and base>=v.get('byteOffset',0) and end<=v.get('byteOffset',0)+v['byteLength']<=len(data),'accessor span')
        rows=[struct.unpack_from('<'+fmt*components,data,base+i*stride) for i in range(count)]
        require(all(math.isfinite(x) for r in rows for x in r),'finite accessor values')
        if a.get('normalized'):
            require(a['componentType'] in (5120,5121,5122,5123),'normalized type');maximum={5120:127,5121:255,5122:32767,5123:65535}[a['componentType']]
            rows=[tuple(max(-1,x/maximum) for x in r) for r in rows]
        values.append(rows)
    nodes=doc['nodes'];parents={}
    for i,n in enumerate(nodes):
        for c in n.get('children',[]):require(0<=c<len(nodes) and c not in parents,'unique in-range parent');parents[c]=i
        for key in ('translation','rotation','scale','matrix'):require(all(math.isfinite(x) for x in n.get(key,[])),'finite node transform')
    for start in range(len(nodes)):
        seen=set();i=start
        while i in parents:require(i not in seen,'acyclic nodes');seen.add(i);i=parents[i]
    require(len(doc['skins'])==1,'one expected skin');skin=doc['skins'][0];joints=skin['joints'];require(len(set(joints))==len(joints) and all(0<=j<len(nodes) for j in joints),'bone node indices')
    ibm=values[skin['inverseBindMatrices']];require(len(ibm)==len(joints) and all(abs(determinant4(m))>1e-9 for m in ibm),'finite invertible bind matrices')
    allpos=[];primitives=[]
    for mesh in doc['meshes']:
        for p in mesh['primitives']:
            require(p.get('mode',4)==4,'triangles');attr=p['attributes'];pos=values[attr['POSITION']];indices=[r[0] for r in values[p['indices']]]
            require(len(indices)%3==0 and all(type(i)is int and 0<=i<len(pos) for i in indices),'triangle indices')
            require(all(len(values[a])==len(pos) for a in attr.values()),'attribute counts')
            weights=values[attr['WEIGHTS_0']];bones=values[attr['JOINTS_0']]
            require(all(all(0<=w<=1 for w in row) and abs(sum(row)-1)<0.0002 for row in weights),'normalized nonnegative skin weights')
            require(all(all(type(j)is int and 0<=j<len(joints) for j in row) for row in bones),'bone indices')
            if 'NORMAL' in attr:
                lengths=[sum(x*x for x in n) for n in values[attr['NORMAL']]];require(all(0.9<v<1.1 for v in lengths),'near-unit normals')
            degenerate=0
            for i in range(0,len(indices),3):
                a,b,c=(pos[indices[i+k]] for k in range(3));u=[b[k]-a[k] for k in range(3)];v=[c[k]-a[k] for k in range(3)];cross=[u[1]*v[2]-u[2]*v[1],u[2]*v[0]-u[0]*v[2],u[0]*v[1]-u[1]*v[0]]
                degenerate+=sum(x*x for x in cross)<1e-20
            primitives.append(dict(vertices=len(pos),triangles=len(indices)//3,degenerate_triangles=degenerate,bone_indices_in_range=True,weights_normalized=True));allpos+=pos
    minimum=[min(p[c] for p in allpos) for c in range(3)];maximum=[max(p[c] for p in allpos) for c in range(3)];require(all(maximum[c]>minimum[c] for c in range(3)),'nonempty 3D bounds')
    return dict(path=path.relative_to(root).as_posix(),bytes=len(blob),sha256=sha(path),structural_geometry_checks_passed=True,vertices=sum(p['vertices'] for p in primitives),triangles=sum(p['triangles'] for p in primitives),bones=len(joints),primitives=primitives,bounds=dict(min=minimum,max=maximum),finite_invertible_bind_matrices=True,images=len(doc.get('images',[])),textures=len(doc.get('textures',[])),material_names=[m.get('name') for m in doc.get('materials',[])],materials_resolved=False,animations=len(doc.get('animations',[])),known_limitation='Actual referenced materials absent; exported None material is a placeholder. No firing pose/animation or camera validated.')
meshes=[glb(p) for p in sorted(output.rglob('*.glb'))];require(len(meshes)==2,'two actual meshes expected')
worlds=[]
for p in sorted(output.rglob('*.usda')):
    text=p.read_text();require(text.startswith('#usda 1.0'),'USD text header')
    transforms=re.findall(r'(?:float3|quatf|quath)\s+xformOp:\w+\s*=\s*\(([^)]+)\)',text)
    require(all(all(math.isfinite(float(n.strip())) for n in row.split(',')) for row in transforms),'finite USD transforms')
    worlds.append(dict(path=p.relative_to(root).as_posix(),bytes=p.stat().st_size,sha256=sha(p),xform_prims=len(re.findall(r'\bdef Xform\b',text)),mesh_prims=len(re.findall(r'\bdef Mesh\b',text)),point_arrays=len(re.findall(r'\bpoint3f\[\]\s+points',text)),triangle_index_arrays=len(re.findall(r'\bint\[\]\s+faceVertexIndices',text)),empty_asset_references=text.count('@@'),finite_transform_properties=len(transforms),complete_world_geometry=False))
require(len(worlds)==2,'two world metadata files expected')
trial=json.loads((output/'mapping-copy-trial.json').read_text());logs=trial['Logs']
model_logs=[r for r in logs if r['Target'] in ('compact-first-person','aggrobot-first-person')]
require(not any(r['Level']=='Error' or 'Unknown property' in r['Message'] or 'Missing prop mappings' in r['Message'] for r in model_logs),'model schema failure')
world_errors=[r for r in logs if r['Target'] in ('pitt-root','pitt-art-patch') and r['Level']=='Error']
result=dict(passed=True,meshes=meshes,worlds=worlds,mapping_schemas_loaded=trial['Schemas'],enum_schemas_loaded=trial['EnumSchemas'],decoded_export_counts={r['Target']:r.get('DecodedExports') for r in trial['Results']},model_schema_errors=0,missing_import_warnings=sum(r['Level']=='Warning' and 'Missing "package" import' in r['Message'] for r in logs),world_serialization_errors=world_errors,limited_compatibility='Observed native skeletal-mesh schemas deserialize and produce structurally valid geometry on these two owned installed 13.08 package copies; no blanket patch compatibility claim',material_exports_succeeded=False,map_geometry_complete=False,first_person_rendered=False)
(root/'output-validation.json').write_text(json.dumps(result,indent=2),encoding='utf-8');print(json.dumps(result))
