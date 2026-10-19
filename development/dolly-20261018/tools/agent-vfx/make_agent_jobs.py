"""Writes one agent-asset-export-job/1 per agent folder: every non-animation package under Characters/<Agent>/ classified as
skeletal_mesh, static_mesh, texture, material_instance (also base materials) or metadata (abilities, FXC, particle systems,
game objects, buffs, tuning). Animations are a separate wave (--anims). Read-only inputs: paths-characters.json from list_paths.py."""
import json,re,sys
from pathlib import Path
P=Path(__file__).resolve().parent
paths=json.loads((P/'paths-characters.json').read_text())['paths']
anims='--anims' in sys.argv
SKIP={'_Core','Global','Components','States','TrainingBot','Codenamed','_Prototypes','Aggrobot','AbilityDraftAgent','PrototypeFemale','PrototypeMale','VulcanBot'}
TEX=re.compile(r'(_(DF|D|NM|N|MRAE|MRA|ORM|M|E|AO|R|Mask|Masks|MaskSets|Noise|Nrm|Normal|Diffuse|Alpha|Gradient|Grad|Ramp|Flipbook|SubUV|HDR|LUT|Tile\w*)$|^(T|TX|Tex)_)',re.I)
def classify(rel):
    name=rel.rsplit('/',1)[1][:-7]
    if '/Anims/' in rel: return 'anim'
    if name.endswith('_Skelmesh') or name.endswith('_SkelMesh'): return 'skeletal_mesh'
    if name.endswith('_Staticmesh') or name.endswith('_StaticMesh') or name.startswith('SM_') or ('/Models/' in rel and not name.endswith('_Skeleton') and not name.endswith('_PhysicsAsset')): return 'static_mesh'
    if '/Texture/' in rel or '/Textures/' in rel or TEX.search(name): return 'texture'
    if re.search(r'(_MI|_Inst|_MAT|_Mat|_M_Inst)(_\w+)?$',name) or name.startswith('MI_') or name.startswith('M_') or '/Materials/' in rel: return 'material_instance'
    if name.endswith('_Skeleton') or name.endswith('_PhysicsAsset'): return 'skip'
    return 'metadata'
agents={}
for rel,containers in paths.items():
    if not rel.endswith('.uasset'): continue
    parts=rel.split('/')
    if len(parts)<5 or parts[3] in SKIP: continue
    kind=classify(rel)
    if kind=='skip' or (kind=='anim')!=anims: continue
    if anims:
        name=parts[-1][:-7];kind='montage' if name.endswith('_Montage') else 'blendspace' if re.search(r'blendspace|AimOffset|1DBlend',name,re.I) else 'animation'
    agents.setdefault(parts[3],[]).append((rel,kind,containers[0]))
out=P/'jobs';out.mkdir(exist_ok=True);summary={}
for agent,items in sorted(agents.items()):
    job_items=[]
    for rel,kind,_ in sorted(items):
        it={'kind':kind,'path':rel,'tag':f'{agent}:{kind}'}
        if kind=='skeletal_mesh':it.update(geometry=True,materials=True,materialProperties=True,skeleton=True,socketFormat='Bone')
        if kind=='static_mesh':it.update(geometry=True,materials=True,materialProperties=True)
        if kind=='material_instance':it.update(textures=True)
        if kind in('animation','montage','blendspace'):it.update(allFrames=True,includeRefPose=True,expand=True)
        if '+' in rel or ' ' in rel: continue
        job_items.append(it)
    containers=sorted({c for _,_,c in items}|{'global.utoc'})
    name=f'agent-{"anims" if anims else "assets"}-{agent}'
    (out/f'{name}.json').write_text(json.dumps({'schema':'agent-asset-export-job/1','name':name,'purpose':f'Every {"animation" if anims else "non-animation"} package of agent {agent} (abilities, VFX particle systems, FXC/game-object metadata, meshes, materials, textures) for native in-game ability presentation. Private, read-only, offline; user-requested 2026-10-19.','containers':containers,'labels':{'agent':agent,'pass':'agent-vfx-pass-20261019'},'items':job_items},indent=1),encoding='utf-8')
    from collections import Counter
    summary[agent]=dict(Counter(i['kind'] for i in job_items))
print(json.dumps(summary))
