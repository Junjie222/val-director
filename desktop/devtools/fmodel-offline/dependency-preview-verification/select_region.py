from pathlib import Path
import json
root=Path(__file__).resolve().parent
r=json.loads((root/'inspection-2/dependency-probe.json').read_text());g={n['Path']:n for n in r['Graph']}
keys=['Board_0_WantedBoard.uasset','Shell_0_BSiteGeneratorA.uasset','Shell_0_BSiteBldA2_Addition_DU_2025.uasset','Shell_0_BSiteBldA2_DU_2025.uasset','Shell_0_BSiteBldARoof2_DU_2025.uasset','Shell_0_BSiteGroundADU_2025.uasset','Shell_0_BSiteGroundADUB.uasset','Shell_0_AtkPathBCourtyardLowWallLongA.uasset']
components=[]
for key in keys:
    options=[c for c in r['Components'] if (c.get('MeshPackage') or '').endswith(key) and c['Component']=='StaticMeshComponent0' and c['MapPackage'].endswith('Pitt_Art_BSite.umap')]
    assert options,key
    components.append(min(options,key=lambda c:c['HorizontalDistanceCm']))
targets=[p for p in g if p.endswith(('GN_Compact_S0_Skelmesh.uasset','FP_AggroBot_S0_Skelmesh.uasset'))]+[c['MeshPackage'] for c in components]
seen=set();todo=targets[:]
while todo:
    p=todo.pop()
    if p in seen:continue
    seen.add(p)
    if p in g:todo+=g[p]['Dependencies']
missing=[p for p in seen if p not in g]
(root/'region-targets.json').write_text(json.dumps(targets,indent=2));(root/'region-dependency-requests.json').write_text(json.dumps(sorted(p for p in seen if p in g),indent=2))
(root/'region-selection.json').write_text(json.dumps(dict(replay_sha256='a7d26c1ed2a01dcc16070b87085a10a76ff4de0b2a0c5be4368b7e1582ba143c',actor_guid=1510,time_seconds=50.841,actor_origin_ue_cm=[5952.99,-4152.73,350.3],selection_basis='Nearest native static component origins plus two nearby actual ground meshes; no instanced components included',map_package='ShooterGame/Content/Maps/Pitt/Pitt_Art_BSite.umap',components=components,dependency_paths=sorted(seen),unresolved_dependencies=missing,game_camera=None,firing_pose=None),indent=2))
print(json.dumps(dict(selected_components=len(components),mesh_targets=len(targets),closure_paths=len(seen),decoded_package_bytes=sum(g[p]['Bytes'] for p in seen if p in g),missing=missing)))
