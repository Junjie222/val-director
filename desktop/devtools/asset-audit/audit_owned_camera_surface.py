"""Stream only existing decoded event surface; do not guess unknown field codecs."""
from pathlib import Path
from collections import Counter
import json,re,sys
project=Path(r'C:\Users\USER\Documents\code\01_My_Projects\WIP\Valorant-MVM')
path=project/'exports/owned-13.08-e86/events.ndjson'
pattern=re.compile(r'ZoomMultiplierComponent|PossessableActorComponent|SourceFov|TargetFov|CameraEye|CameraLocation|CameraRotation|ViewRotation|InControlRotation')
groups=Counter();fields=Counter();examples=[];lines=matched=0
with path.open(encoding='utf-8') as stream:
    for line in stream:
        lines+=1
        if not pattern.search(line):continue
        matched+=1;record=json.loads(line)
        key=record.get('export_group_path',record.get('class_path',''))
        groups[(record.get('type'),key,record.get('was_decoded'))]+=1
        for field in record.get('diagnostic_fields',[]):
            if any(term in str(field.get('name','')).lower() for term in ('fov','camera','eyeheight','viewrotation','controlrotation','zoom')):fields[field['name']]+=1
        if len(examples)<5:examples.append(dict(type=record.get('type'),path=key,time_ms=record.get('time_ms'),was_decoded=record.get('was_decoded'),payload_bits=record.get('payload_bits'),parsed_bits=record.get('parsed_bits'),decoded_field_count=record.get('decoded_field_count')))
result=dict(source_events_bytes=path.stat().st_size,event_lines_scanned=lines,matched_lines=matched,surfaces=[dict(type=kind,path=key,was_decoded=decoded,count=count) for (kind,key,decoded),count in groups.items()],decoded_camera_named_fields=dict(fields),examples=examples,interpretation='Existing viewer profile/export only. Declared but unregistered fields remain unknown, and lack of decoded fields does not prove absence from the replay. No eye/FOV/rig values inferred or unsupported codec installed.')
work=Path(sys.argv[1]).resolve() if len(sys.argv)>1 else Path(__file__).resolve().parent
output=work/'owned-camera-surface.private.json';output.write_text(json.dumps(result,indent=2),encoding='utf-8');print(json.dumps(dict(lines=lines,matched=matched,decoded_camera_fields=dict(fields))))
