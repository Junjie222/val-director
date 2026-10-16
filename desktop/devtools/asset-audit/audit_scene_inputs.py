"""Read ordinary filenames, small public-format header flags, and replay metadata.

No container index, payload, encryption GUID/key, installed binary or process read.
"""
from collections import Counter
from pathlib import Path
import hashlib,json,re,struct,sys

work=Path(sys.argv[1]).resolve() if len(sys.argv)>1 else Path(__file__).resolve().parent
project=Path(r'C:\Users\USER\Documents\code\01_My_Projects\WIP\Valorant-MVM')
installation=Path(r'E:\Riot Games\VALORANT\live')
names=[Path(line) for line in (work/'installed-valorant-file-inventory.txt').read_text(encoding='utf-8-sig').splitlines() if line.strip()]
containers=[]
for path in sorted(p for p in names if p.suffix.lower()=='.utoc'):
    assert path.resolve().is_relative_to(installation.resolve())
    stat=path.stat()
    with path.open('rb') as stream:
        magic=stream.read(16);version=stream.read(1)[0]
        stream.seek(20);size=struct.unpack('<I',stream.read(4))[0]
        # The header flags follow the container ID and 16-byte key GUID.
        # Skip those identifiers completely; do not read or retain them.
        stream.seek(80);flags=stream.read(1)[0]
    containers.append(dict(file=path.name,bytes=stat.st_size,header_magic_valid=magic==b'-==--==--==--==-',toc_version=version,toc_header_size=size,container_flags=flags,compressed=bool(flags&1),encrypted=bool(flags&2),signed=bool(flags&4),indexed=bool(flags&8),key_guid_read=False,payload_or_index_read=False))
saved=json.loads((work/'local-mesh-inventory.private.json').read_text(encoding='utf-8'))
download_names=(work/'downloads-model-filename-inventory.txt').read_text(encoding='utf-8-sig').splitlines()
pattern=re.compile(r'(valorant|pitt|shorty|compactpistol|first.person|viewmodel)',re.I)
manifest_path=project/'exports/owned-13.08-e86/manifest.json'
manifest=json.loads(manifest_path.read_text(encoding='utf-8-sig'))
camera_groups=[]
for group in manifest['net_field_export_groups']:
    fields=[field for field in group.get('fields',[]) if any(term in str(field.get('name','')).lower() for term in ('fov','camera','eyeheight','viewrotation','controlrotation','zoom'))]
    if fields:camera_groups.append(dict(path=group['path'],fields=fields))
feed=json.loads((project/'exports/owned-13.08-frame/feed.json').read_text(encoding='utf-8'));candidate=feed['Candidate']
result=dict(checked_installation=str(installation),installed_file_count=len(names),installed_extensions=dict(Counter(p.suffix.lower() for p in names)),loose_model_or_unreal_asset_count=sum(p.suffix.lower() in ('.glb','.gltf','.fbx','.obj','.usd','.usdz','.blend','.uasset','.umap') for p in names),utoc_headers=containers,encrypted_utoc_count=sum(c['encrypted'] for c in containers),saved_inventory_entries=len(saved),saved_inventory_matching_names=[Path(p).name for p in saved if pattern.search(p)],downloads_model_count=len(download_names),downloads_matching_model_names=[Path(p).name for p in download_names if pattern.search(p)],project_assets='Original synthetic fixtures only; no matching map/first-person rig found in scoped project and inventories',camera_field_declarations=camera_groups,manifest_sha256=hashlib.sha256(manifest_path.read_bytes()).hexdigest(),owned_source_sha256=feed['SourceSha256'],raw_map=feed['Map'][0]['LevelName'],candidate=dict(time_ms=candidate['TimeMs'],actor_guid=candidate['CharacterGuid'],weapon=candidate['Weapon'],replicated_yaw=candidate['Movement']['ReplicatedYaw'],replicated_pitch=candidate['Movement']['ReplicatedPitch'],raw_yaw=candidate['Movement']['RawYaw'],raw_pitch=candidate['Movement']['RawPitch'],firing_effect_rotation=candidate['FiringEffectRotation'],camera_eye=candidate['CameraEyeWorldCm'],world_fov=candidate['WorldFov'],viewmodel_pose=candidate['ViewmodelPose']),camera_semantics='Declared component fields do not establish actual decoded values, effective camera POV, current FOV or first-person pose. Packed actor angles and firing-effect rotation are separately observed.',frame_ready=False,scope='Read-only ordinary filesystem filenames and selected header fields, existing replay manifest/feed. No asset extraction, keys/GUID, bulk contents, game launch/process memory, installed tools or public upload.',primary_sources=['https://dev.epicgames.com/documentation/unreal-engine/zen-loader-in-unreal-engine','https://raw.githubusercontent.com/FabianFG/CUE4Parse/master/CUE4Parse/UE4/IO/Objects/FIoStoreTocHeader.cs'])
(work/'scene-input-availability.private.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
print(json.dumps(dict(installed_files=len(names),loose_models=result['loose_model_or_unreal_asset_count'],utoc_headers=len(containers),encrypted_utoc=result['encrypted_utoc_count'],camera_declared_groups=len(camera_groups),frame_ready=False)))
