from pathlib import Path
import hashlib,json
import numpy as np
from PIL import Image
from pose_rig import load_gltf
root=Path(__file__).resolve().parent;folder=root/'combined-rig'
rig=json.loads((folder/'rig-pose-evidence.json').read_text());preview=json.loads((folder/'combined-preview-evidence.json').read_text());arrays=np.load(folder/'camera-relative-rig.npz',allow_pickle=False)
checks=[]
for part in rig['parts']:
    i=part['index'];x=arrays[f'{i}_positions'];f=arrays[f'{i}_faces'];uv=arrays[f'{i}_uv'];assert np.isfinite(x).all() and np.isfinite(uv).all() and np.issubdtype(f.dtype,np.integer) and f.min()>=0 and f.max()<len(x)
    checks.append(dict(part=i,vertices=len(x),triangles=len(f),finite=True,indices_in_range=True))
for asset,pose in ((rig['arm_asset'],rig['arms']['pose']),(rig['weapon_asset'],rig['weapon']['pose'])):
    doc,_=load_gltf(Path(asset));names={p['Name']:p for p in json.loads(Path(pose).read_text())['Tracks']};nodes=doc['nodes'];parents={c:i for i,n in enumerate(nodes) for c in n.get('children',[])};tracks=json.loads(Path(pose).read_text())['Tracks']
    for i in doc['skins'][0]['joints']:
        name=nodes[i]['name'];assert name in names;parent=names[name]['ParentIndex'];expected=tracks[parent]['Name'] if parent>=0 else None;actual=nodes[parents[i]].get('name') if i in parents else None
        # The glTF armature container is not an asset bone; top-level Skeleton
        # legitimately has that extra parent. Every other mapped parent matches.
        if expected is not None:assert actual==expected,(name,actual,expected)
image=folder/'approximate-first-person-assembly.png';assert hashlib.sha256(image.read_bytes()).hexdigest()==preview['image_sha256']
with Image.open(image) as pixels:assert pixels.size==(1360,950);pixels.verify()
assert preview['horizontal_fov_degrees']==103 and preview['game_camera_verified']==False and preview['replay_pose_verified']==False and preview['faithful_replay_frame']==False
assert any(r['kind']=='arms' and r['rasterized_triangles']>0 for r in preview['rendered_sources']) and any(r['kind']=='weapon' and r['rasterized_triangles']>0 for r in preview['rendered_sources']) and any(r['kind']=='map' and r['rasterized_triangles']>0 for r in preview['rendered_sources'])
result=dict(passed=True,part_geometry_checks=checks,arm_pose_joint_matches=rig['arms']['matched_skin_joints'],weapon_pose_joint_matches=rig['weapon']['matched_skin_joints'],parent_hierarchy_matches=True,arm_bind_identity_error=rig['arms']['bind_identity_max_error'],weapon_bind_identity_error=rig['weapon']['bind_identity_max_error'],image_sha256=preview['image_sha256'],actual_asset_pose=True,actual_replay_pose=False,eye_and_lens_approximate=True,attachment_semantics_approximate=True,faithful_replay_frame=False)
(folder/'combined-validation.json').write_text(json.dumps(result,indent=2));print(json.dumps(result))
