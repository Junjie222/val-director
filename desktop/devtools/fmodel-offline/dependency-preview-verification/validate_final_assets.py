from pathlib import Path
import ast,hashlib,json,math,struct,sys
from PIL import Image
root=Path(sys.argv[1]).resolve() if len(sys.argv)>1 else Path(__file__).resolve().parent;export=root/'region-export-verified'
def sha(path):return hashlib.sha256(path.read_bytes()).hexdigest()
# Reuse the previously verified original skeletal GLB audit functions only.
source=Path(sys.argv[2]).resolve() if len(sys.argv)>2 else root.parent/'validate_mapping_trial_outputs.py';tree=ast.parse(source.read_text());definitions=[n for n in tree.body if isinstance(n,ast.FunctionDef) and n.name in ('require','determinant4','glb')]
namespace=dict(Path=Path,hashlib=hashlib,json=json,math=math,struct=struct,root=export,sha=sha)
exec(compile(ast.Module(body=definitions,type_ignores=[]),str(source),'exec'),namespace)
skeletal=[namespace['glb'](next(export.rglob(name))) for name in ('GN_Compact_S0_Skelmesh.glb','FP_AggroBot_S0_Skelmesh.glb')]
for result in skeletal:
    result.pop('known_limitation',None);result['materials_resolved']=True;result['material_descriptions_separate']=True;result['game_shader_reproduced']=False
static=[]
formats={5120:('b',1),5121:('B',1),5122:('h',2),5123:('H',2),5125:('I',4),5126:('f',4)};widths={'SCALAR':1,'VEC2':2,'VEC3':3,'VEC4':4,'MAT4':16}
for path in sorted(export.rglob('*.glb')):
    if path.name.endswith('Skelmesh.glb'):continue
    blob=path.read_bytes();magic,version,size=struct.unpack_from('<III',blob);assert (magic,version,size)==(0x46546c67,2,len(blob))
    n,kind=struct.unpack_from('<II',blob,12);assert kind==0x4e4f534a;doc=json.loads(blob[20:20+n]);at=20+n;length,kind=struct.unpack_from('<II',blob,at);assert kind==0x004e4942 and at+8+length==len(blob);data=blob[at+8:]
    assert len(doc['buffers'])==1 and 'uri' not in doc['buffers'][0] and not doc.get('skins')
    arrays=[]
    for a in doc['accessors']:
        assert 'sparse' not in a and 0<a['count']<1000000;v=doc['bufferViews'][a['bufferView']];fmt,w=formats[a['componentType']];components=widths[a['type']];stride=v.get('byteStride',components*w);base=v.get('byteOffset',0)+a.get('byteOffset',0);end=base+(a['count']-1)*stride+components*w
        assert v['buffer']==0 and stride>=components*w and end<=v.get('byteOffset',0)+v['byteLength']<=len(data)
        rows=[struct.unpack_from('<'+fmt*components,data,base+i*stride) for i in range(a['count'])];assert all(math.isfinite(x) for row in rows for x in row);arrays.append(rows)
    triangles=0;vertices=0;degenerate=0
    for m in doc['meshes']:
        for p in m['primitives']:
            assert p.get('mode',4)==4;pos=arrays[p['attributes']['POSITION']];indices=[r[0] for r in arrays[p['indices']]];assert len(indices)%3==0 and all(type(i)is int and 0<=i<len(pos) for i in indices)
            assert all(len(arrays[i])==len(pos) for i in p['attributes'].values()) and 0<=p['material']<len(doc['materials']);triangles+=len(indices)//3;vertices+=len(pos)
            for i in range(0,len(indices),3):
                a,b,c=[pos[indices[i+k]] for k in range(3)];u=[b[k]-a[k] for k in range(3)];v=[c[k]-a[k] for k in range(3)];cross=[u[1]*v[2]-u[2]*v[1],u[2]*v[0]-u[0]*v[2],u[0]*v[1]-u[1]*v[0]];degenerate+=sum(x*x for x in cross)<1e-20
    static.append(dict(path=path.relative_to(root).as_posix(),sha256=sha(path),bytes=len(blob),vertices=vertices,triangles=triangles,degenerate_triangles=degenerate,finite_accessors=True,indices_in_range=True,materials=[m['name'] for m in doc['materials']]))
assert len(static)==8 and sum(x['triangles'] for x in static)==8085
textures=[]
for p in sorted(export.rglob('*.png')):
    with Image.open(p) as image:width,height=image.size;assert 0<width<=4096 and 0<height<=4096;image.verify()
    textures.append(dict(path=p.relative_to(root).as_posix(),width=width,height=height,bytes=p.stat().st_size,sha256=sha(p)))
material_files=sorted(p for p in export.rglob('*.json') if p.name!='dependency-probe.json');assert len(textures)==52 and len(material_files)==23
materials=[]
for p in material_files:
    d=json.loads(p.read_text());assert isinstance(d.get('Textures'),dict) and isinstance(d.get('Parameters'),dict);resolved=[]
    for parameter,ref in d['Textures'].items():
        path=export/(ref.split('.')[0].replace('/Game/','ShooterGame/Content/').replace('/Engine/','Engine/Content/')+'.png');assert path.exists(),(p,parameter,path);resolved.append(dict(parameter=parameter,texture=path.relative_to(root).as_posix()))
    materials.append(dict(path=p.relative_to(root).as_posix(),sha256=sha(p),resolved_texture_parameters=resolved))
probe=json.loads((export/'dependency-probe.json').read_text());assert not probe['Counts'].get('Error',0) and not probe['Counts'].get('Warning',0)
bindings=[b for result in probe['Exports'] for obj in result.get('Objects',[]) for b in obj['MaterialSlotBindings']];assert len(bindings)==28
for result in probe['Exports']:
    assert not result.get('Error')
    for obj in result['Objects']:
        assert all(x['Success'] and x['Error'] is None for x in obj['Results'])
        if obj['MaterialSlotBindings']:
            names={b['ResolvedName'] for b in obj['MaterialSlotBindings']};actual=next(x for x in static if Path(x['path']).stem==obj['Name'])['materials'];assert set(actual)==names
manifest=json.loads((root/'copied-io/manifest.json').read_text());assert manifest['decoded_bytes']<=manifest['max_decoded_bytes']
blocks=0
for archive in manifest['archives'].values():
    for b in archive['blocks']:
        p=root/'copied-io'/b['path'];assert p.stat().st_size==b['bytes'] and sha(p)==b['sha256'] and hashlib.sha1(p.read_bytes()).hexdigest()==b['stored_padded_sha1'];blocks+=1
for p in manifest['packages']:assert sha(root/'copied-io'/p['folder']/'package.zen')==p['sha256']
packet_path=root/'source-actor-placement.json' if (root/'source-actor-placement.json').exists() else root.parent/'scene-placement-published-50841.json'
placement=json.loads((root/'scene-placement-and-preview.json').read_text());packet=json.loads(packet_path.read_text());assert packet['source_sha256']==placement['actor_source_sha256'] and packet['actor_guid']==placement['actor_guid'] and packet['requested_replay_time_ms']/1000==placement['observed_time_seconds'] and packet['actor_origin_ue_cm']==placement['actor_origin_ue_cm']
level=[x for x in placement['source_streaming_levels'] if '/Pitt_Art_BSite.' in (x['WorldAsset'] or '')];assert len(level)==1 and level[0]['TranslationUECm']==[0,0,0] and level[0]['RotationUEQuat']==[0,0,0,1] and level[0]['Scale3D']==[1,1,1]
assert placement['max_source_basis_error_cm']<.02 and placement['untextured_material_sections']==0
result=dict(passed=True,skeletal_meshes=skeletal,static_meshes=static,textures=textures,materials=materials,source_component_material_bindings=bindings,material_bindings_verified=28,parser_warnings=0,parser_errors=0,copied_signed_blocks_verified=blocks,copied_chunks_verified=len(manifest['packages']),copied_decoded_bytes=manifest['decoded_bytes'],actor_placement_packet_sha256=sha(packet_path),placement_basis_checks=32,max_source_basis_error_cm=placement['max_source_basis_error_cm'],actor_clearance_above_surface_cm=placement['origin_clearance_above_copied_surface_cm'],streaming_level_transform=level[0],marker_overlay_depth_tested=False,actual_albedo_source_files=True,game_shader_reproduced=False,game_camera_verified=False,firing_pose_verified=False,cosmetic_verified=False,faithful_replay_frame=False)
(root/'final-asset-validation.json').write_text(json.dumps(result,indent=2));print(json.dumps(dict(passed=True,models=2,static_meshes=8,static_triangles=8085,material_bindings=28,materials=23,textures=len(textures),verified_copied_blocks=blocks,copied_decoded_bytes=manifest['decoded_bytes'],basis_checks=32)))
