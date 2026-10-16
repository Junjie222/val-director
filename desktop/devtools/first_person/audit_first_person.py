"""Read existing public schema-8 exports + header metadata; never parse game payloads."""
import collections,hashlib,json,math,sys
from pathlib import Path
from frame_coordinates import PROJECT,read_map_header,ue_to_native_cm,packed_direction_native,first_person_gaps
PARSER='68a248da82c5e33f887149f4684bfc1368c5af3c'
def sha(path):
 with Path(path).open('rb') as stream:return hashlib.file_digest(stream,'sha256').hexdigest()
def xyz(value):return tuple(value[axis] for axis in 'xyz')
def json_rows(path):
 with Path(path).open(encoding='utf-8-sig') as stream:
  for number,line in enumerate(stream,1):yield number,json.loads(line)
def audit(directory):
 manifest=json.loads((directory/'manifest.json').read_text(encoding='utf-8-sig'));replay=PROJECT/'test-data/public-vrf'/manifest['source_file'];header=read_map_header(replay)
 if manifest['schema_version']!=8 or PARSER not in manifest['parser_version'] or header['source_sha256']!=manifest['source_sha256']:raise ValueError('Unbound or unsupported existing export')
 counts=collections.Counter();field_names=collections.Counter();map_export_paths=set();spawns={};playerstate_character={};selection={};selection_character={};resolved_shots=[];first_candidate=None;inventory_updates=0
 for group in manifest['net_field_export_groups']:
  if '/Maps/' in group['path']:map_export_paths.add(group['path'])
 for line,row in json_rows(directory/'events.ndjson'):
  counts[row['type']]+=1
  if row['type']=='actor_spawned':spawns[row['actor_net_guid']]=dict(line=line,**{k:row.get(k) for k in ('time_ms','packet_id','actor_net_guid','replication_class_path','location','rotation')})
  elif row['type']=='actor_closed' and row.get('reason')=='Destroyed':
   selection.pop(row['actor_net_guid'],None)
  elif row['type']=='export_group_received' and row.get('was_decoded'):
   payload=row.get('payload',{});decoded={f['name'] for f in row.get('diagnostic_fields',[])};field_names.update(decoded)
   for name in ('PossessedCharacter','SpawnedCharacter'):
    if name in decoded:playerstate_character[row['actor_net_guid']]=dict(character=payload[name],line=line,time_ms=row['time_ms'],field=name);break
   if row.get('export_group_path')=='/Script/ShooterGame.AresInventory':
    inventory_updates+=1
    object_guid=row['object_net_guid']
    if 'Character' in decoded:selection_character[object_guid]=payload['Character']
    character=selection_character.get(object_guid)
    # Match the inspected enricher's CurrentEquippable-first priority. Do not
    # carry forward an absent field/default or infer a pawn from a component.
    for name in ('CurrentEquippable','NewCurrentEquippable'):
     if character and name in decoded:
      selection[character]=dict(guid=payload[name],line=line,time_ms=row['time_ms'],packet_id=row['packet_id'],field=name,character=character);break
  elif row['type']=='valorant_shot_received' and row['shot'].get('equippable'):
   shot=row['shot'];join=playerstate_character.get(shot.get('firing_player_state'));character=join['character'] if join else None
   resolved_shots.append(dict(time_ms=row['time_ms'],weapon=shot['equippable']['name'],character=character))
   if directory.name=='harbor' and row['time_ms']==34544:
    first_candidate=dict(event_line=line,event=row,playerstate_join=join,selected_equippable=selection.get(character),character_spawn=spawns.get(character),weapon_spawn=spawns.get(shot['equippable']['net_guid']))
 movement_count=0;movement=None
 for line,row in json_rows(directory/'movement.ndjson'):
  movement_count+=1
  if first_candidate and row['shooter_character_net_guid']==first_candidate['playerstate_join']['character'] and row['time_ms']==34544:
   key=(row['packet_id'],row['update_index'],row['move_index'])
   if movement is None or key>(movement['row']['packet_id'],movement['row']['update_index'],movement['row']['move_index']):movement=dict(line=line,row=row)
 if first_candidate:
  if movement is None:raise ValueError('Candidate has no exact-time actor-origin observation')
  first_candidate['movement']=movement;row=movement['row'];shot=first_candidate['event']['shot'];origin=xyz(row['position']);effect=xyz(shot['location'])
  first_candidate.update(header=header,map_id=header['levels'][0]['path'],source_sha256=manifest['source_sha256'],source_file=manifest['source_file'],parser_commit=PARSER)
  first_candidate['measured_checks']=dict(native_actor_origin_cm=ue_to_native_cm(origin),native_firing_effect_location_cm=ue_to_native_cm(effect),effect_minus_actor_origin_cm=tuple(b-a for a,b in zip(origin,effect)),raw_angles_scale_to_degrees=(row['yaw']==row['raw_yaw']*360/65536 and row['pitch']==row['raw_pitch']*360/65536),packed_angles_equal_firing_effect_rotation=(row['yaw']==shot['rotation']['yaw'] and row['pitch']==shot['rotation']['pitch']),selected_guid_equals_firing_equippable=(first_candidate['selected_equippable']['guid']==shot['equippable']['net_guid']),packed_angle_direction_native=packed_direction_native(row['yaw'],row['pitch']))
  first_candidate['missing_first_person_inputs']=first_person_gaps({})
  first_candidate['not_inferred']=dict(camera_eye_height_cm=None,camera_fov_degrees=None,camera_world_rotation=None,body_rotation_at_candidate_time=None,body_animation=None,viewmodel_bone_pose=None,viewmodel_relative_transform=None,viewmodel_projection=None,weapon_skin=None,stance_semantics=None,map_registration=None)
  first_candidate['fidelity_ready']=False
 camera_fields={name:count for name,count in field_names.items() if any(term in name.lower() for term in ('eyeheight','fov','fieldofview','cameralocation','camerarotation','controlrotation','viewrotation','viewmodel'))}
 record=dict(capture=directory.name,header=header,parse_status=manifest['parse_status'],diagnostic_codes=[d['code'] for d in manifest.get('diagnostics',[])],movement_rows=movement_count,event_counts=dict(counts),decoded_inventory_updates=inventory_updates,resolved_weapons_at_shots=dict(collections.Counter(s['weapon'] for s in resolved_shots)),bound_weapon_shots=sum(bool(s['character']) for s in resolved_shots),decoded_camera_field_matches=camera_fields,map_paths_in_export_definitions=sorted(map_export_paths),source_files=dict(manifest_sha256=sha(directory/'manifest.json'),events_sha256=sha(directory/'events.ndjson'),movement_sha256=sha(directory/'movement.ndjson')))
 diagnostic=json.loads((PROJECT/'desktop/diagnostic-fixtures'/(directory.name+'.json')).read_text(encoding='utf-8-sig'))
 if record['source_files']['manifest_sha256']!=diagnostic['export_manifest_sha256'] or record['source_files']['movement_sha256']!=diagnostic['movement_sha256']:raise ValueError('Existing export differs from frozen diagnostic evidence')
 record['manifest_and_movement_match_frozen_diagnostic_evidence']=True
 return record,first_candidate
def main(output):
 path=Path(output)
 if path.exists():raise FileExistsError('Evidence output must be new')
 records=[];candidate=None
 for directory in sorted((PROJECT/'exports/public-vrf-pinned').iterdir()):
  if directory.is_dir():record,selected=audit(directory);records.append(record);candidate=selected or candidate
 if candidate is None or not all(v for k,v in candidate['measured_checks'].items() if isinstance(v,bool)):raise ValueError('Source candidate cross-check failed')
 owned=read_map_header(PROJECT/'replays/owned/565d5704-dcd8-4011-98a9-a49436d8dd25.vrf')
 frozen=json.loads((PROJECT/'docs/render-performance-final-evidence.json').read_text(encoding='utf-8-sig'))
 if sha(PROJECT/'release/desktop-preview/Valorant-MVM.dll')!=frozen['BuiltDllSha256']:raise ValueError('Frozen app changed')
 evidence=dict(schema_version=1,generated_utc=__import__('datetime').datetime.now(__import__('datetime').timezone.utc).isoformat(),parser_commit=PARSER,public_fixture_audit=records,first_public_candidate=candidate,owned_replay_header=owned,owned_motion_and_weapon_available=False,owned_payload_gate='13.08 transform/reference vectors and descriptor validation still missing',map_assets_found=False,first_person_rig_found=False,actual_matching_pov_reference_found=False,asset_check='No assets directory in this project; original synthetic GLBs only. Existing local mesh inventory contains unrelated original props/other-game assets, no authorized matching map/Classic first-person arms-and-gun rig. Targeted Downloads filename scan found no candidate.',frozen_dll_sha256=frozen['BuiltDllSha256'],ui_or_frozen_product_changed=False,rendered_first_person_frame=False,coordinate_validation='Development-only centimetre/basis and explicit four-plus-landmark similarity validation. Numeric synthetic tests are not real-map calibration.',scope='No payload decoder execution, game launch/memory/injection/security change, asset extraction, public upload or new dependency.')
 path.write_text(json.dumps(evidence,indent=2)+'\n',encoding='utf-8');print(json.dumps(dict(output=str(path),captures=len(records),candidate_time_ms=34544,candidate_map=candidate['map_id'],candidate_weapon=candidate['event']['shot']['equippable']['name'],owned_map=owned['levels'][0]['path'],first_person_frame_ready=False)))
if __name__=='__main__':main(sys.argv[1])
