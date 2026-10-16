"""Original bounded GLB assembly of validated private static assets for the native editor."""
from pathlib import Path
import sys,json,hashlib,struct,io
import numpy as np
from PIL import Image
ROOT=Path(__file__).resolve().parent
WORK=ROOT.parent
sys.path.insert(0,str(WORK/'fidelity-pass'))
from fidelity_pose_rig import load_gltf,matrix

def sha(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()

def assemble():
    old=WORK/'dependency-pass/region-export-verified'
    current=WORK/'matched-reference-20261014/scene-export-current'
    dart=WORK/'timing-bolt-followup-20261014/dart-model-export'
    selection=json.loads((WORK/'matched-reference-20261014/scene-selection-current.json').read_text())
    bolt=json.loads((WORK/'timing-bolt-followup-20261014/timing-and-bolt-evidence.json').read_text())
    components=[(c['Owner'],c['MeshPackage'],matrix(c['RotationUEQuat'],c['TranslationUECm'],c['Scale3D'])) for c in selection['components']]
    components.append(('PlantedBolt3800StationaryBase','ShooterGame/Content/Characters/Hunter/S0/VFX/Models/Hunter_Q_FX_Base_S0_Enemy_Staticmesh_v2.uasset',np.array(bolt['binding']['composed_ue_matrix'])))
    assert len(components)==14
    binaries=bytearray()
    doc=dict(asset=dict(version='2.0',generator='Original Valorant-MVM bounded scene assembler',extras=dict(StaticSnapshot=True,SourceReplayTimeSeconds=50.834,PartialScene=True,mvmScopeNote='Frozen B Site at 50.834 s. Camera timeline only. Approximate eye/lens; agent and weapon poses absent; stationary bolt base; VFX/shaders incomplete.',CompleteReplayPlayback=False,AgentWeaponPosesPresent=False,ParticleRuntimeReproduced=False)),scene=0,scenes=[dict(nodes=[])],nodes=[],meshes=[],materials=[],accessors=[],bufferViews=[],buffers=[],images=[],textures=[],samplers=[dict(wrapS=10497,wrapT=10497,magFilter=9729,minFilter=9729)])
    material_cache={};image_cache={};source_rows=[];texture_rows=[];records=[];decoded_pixels=0;triangles=0
    material_files={p.stem:p for folder in (old,current,dart) for p in folder.rglob('*.json') if p.name!='dependency-probe.json'}
    def view(data,target=None):
        while len(binaries)%4:binaries.append(0)
        offset=len(binaries);binaries.extend(data);row=dict(buffer=0,byteOffset=offset,byteLength=len(data))
        if target is not None:row['target']=target
        index=len(doc['bufferViews']);doc['bufferViews'].append(row);return index
    def accessor(values,kind,component_type=5126,bounds=False):
        values=np.asarray(values,dtype='<f4' if component_type==5126 else '<u4')
        if component_type==5126 and not np.isfinite(values).all():raise ValueError('Nonfinite source geometry')
        row=dict(bufferView=view(values.tobytes(),34963 if kind=='SCALAR' else 34962),componentType=component_type,count=len(values),type=kind)
        if bounds:row.update(min=values.min(axis=0).tolist(),max=values.max(axis=0).tolist())
        index=len(doc['accessors']);doc['accessors'].append(row);return index
    def material(name):
        nonlocal decoded_pixels
        source=material_files[name];metadata=json.loads(source.read_text());folder=dart if source.is_relative_to(dart) else current if source.is_relative_to(current) else old
        texture_ref=(metadata['Textures'].get('Diffuse_Base') if name=='Hunter_Q_Arrow_MI' else None) or metadata['Textures'].get('PM_Diffuse') or metadata['Textures'].get('Albedo')
        if not texture_ref:raise ValueError('No bound diffuse texture: '+name)
        path=folder/(texture_ref.split('.')[0].replace('/Game/','ShooterGame/Content/').replace('/Engine/','Engine/Content/')+'.png')
        png=path.read_bytes();fingerprint=hashlib.sha256(png).hexdigest()
        color=metadata.get('Parameters',{}).get('Colors',{}).get('DiffuseColor',{})
        factor=[max(0,min(1,color.get(k,1))) for k in ('R','G','B')]+[1]
        unlit=name=='Hunter_Q_Emissive_Enemy_MI_v2'
        if unlit:
            color=metadata['Parameters']['Colors']['Emissive_ColorMult'];values=[color[k] for k in ('R','G','B')];factor=[v/max(values) for v in values]+[1]
        key=(fingerprint,tuple(factor),unlit)
        if key in material_cache:return material_cache[key]
        if fingerprint not in image_cache:
            im=Image.open(io.BytesIO(png));w,h=im.size;predicted_w=min(2048,w);predicted_h=max(1,h*predicted_w//max(1,w));decoded_pixels+=predicted_w*predicted_h
            if predicted_h>8192 or decoded_pixels>32_000_000:raise ValueError('Native decoded texture budget exceeded')
            i=len(doc['images']);doc['images'].append(dict(name=path.stem,bufferView=view(png),mimeType='image/png'));doc['textures'].append(dict(source=i,sampler=0));image_cache[fingerprint]=i
            texture_rows.append(dict(path=str(path),sha256=fingerprint,bytes=len(png),width=w,height=h,predicted_native_pixels=predicted_w*predicted_h))
        index=len(doc['materials']);row=dict(name=name,pbrMetallicRoughness=dict(baseColorFactor=factor,baseColorTexture=dict(index=image_cache[fingerprint],texCoord=0),metallicFactor=0,roughnessFactor=1),doubleSided=True)
        if unlit:row['extensions']={'KHR_materials_unlit':{}}
        doc['materials'].append(row);material_cache[key]=index;return index
    swap=np.eye(3)[[0,2,1]]
    for owner,package,transform in components:
        file=next((p for folder in (current,old,dart) for p in folder.rglob(Path(package).stem+'.glb')),None)
        if file is None:raise ValueError('Mesh export missing: '+package)
        source,read=load_gltf(file);source_rows.append(dict(owner=owner,package=package,path=str(file),sha256=sha(file),transform_ue_cm=transform.tolist()))
        linear=swap@transform[:3,:3]@swap;normal_matrix=np.linalg.inv(linear).T;primitives=[];bounds=[]
        for mesh in source['meshes']:
            for primitive in mesh['primitives']:
                local=read(primitive['attributes']['POSITION']);world_ue=(np.c_[local[:,[0,2,1]]*100,np.ones(len(local))]@transform.T)[:,:3];points=world_ue[:,[0,2,1]]*.01;bounds.extend(world_ue.tolist())
                indices=read(primitive['indices']).astype(np.uint32).reshape(-1,3)
                if np.linalg.det(linear)<0:indices=indices[:,[0,2,1]]
                triangles+=len(indices)
                attrs=dict(POSITION=accessor(points,'VEC3',bounds=True),TEXCOORD_0=accessor(read(primitive['attributes']['TEXCOORD_0']),'VEC2'))
                if 'NORMAL' in primitive['attributes']:
                    normals=read(primitive['attributes']['NORMAL'])@normal_matrix.T;length=np.linalg.norm(normals,axis=1)
                    if np.any(length<1e-12):raise ValueError('Zero source normal: '+owner)
                    attrs['NORMAL']=accessor(normals/length[:,None],'VEC3')
                name=source['materials'][primitive['material']]['name'];primitives.append(dict(attributes=attrs,indices=accessor(indices.reshape(-1),'SCALAR',5125),material=material(name),mode=4))
        mesh_index=len(doc['meshes']);doc['meshes'].append(dict(name=owner,primitives=primitives));doc['scenes'][0]['nodes'].append(len(doc['nodes']));doc['nodes'].append(dict(name=owner,mesh=mesh_index))
        records.append(dict(owner=owner,world_bounds_ue_cm=[np.min(bounds,axis=0).tolist(),np.max(bounds,axis=0).tolist()],primitives=len(primitives)))
    if triangles>1_000_000:raise ValueError('Native triangle budget exceeded')
    while len(binaries)%4:binaries.append(0)
    doc['buffers']=[dict(byteLength=len(binaries))]
    if any('extensions' in m for m in doc['materials']):doc['extensionsUsed']=['KHR_materials_unlit']
    encoded=json.dumps(doc,separators=(',',':')).encode()
    while len(encoded)%4:encoded+=b' '
    output=ROOT/'package-input/B Site Partial Snapshot.glb';output.parent.mkdir(exist_ok=True)
    payload=struct.pack('<III',0x46546c67,2,12+8+len(encoded)+8+len(binaries))+struct.pack('<II',len(encoded),0x4e4f534a)+encoded+struct.pack('<II',len(binaries),0x004e4942)+binaries
    if len(payload)>256*1024*1024:raise ValueError('Native GLB size budget exceeded')
    with output.open('xb') as f:f.write(payload)
    proof=dict(scene_sha256=sha(output),bytes=len(payload),source_meshes=source_rows,source_textures=texture_rows,components=records,triangle_count=triangles,material_count=len(doc['materials']),embedded_images=len(doc['images']),predicted_native_decoded_pixels=decoded_pixels,source_replay_time_seconds=50.834,static_snapshot=True,complete_replay_playback=False,originals_modified=False,presentation_choices=['World transforms baked into static geometry','Only bound diffuse textures and color tints; no native shader reconstruction','Two-sided presentation of the partial scene','Normalized authored emissive-color proxy on the bolt; full VFX absent','No camera-relative arm/weapon meshes in the movable world scene'])
    (ROOT/'scene-package-evidence.json').write_text(json.dumps(proof,indent=2));print(json.dumps(dict(scene=str(output),sha256=proof['scene_sha256'],triangles=triangles,images=len(doc['images']),decoded_pixels=decoded_pixels,bytes=len(payload))))
if __name__=='__main__':assemble()
