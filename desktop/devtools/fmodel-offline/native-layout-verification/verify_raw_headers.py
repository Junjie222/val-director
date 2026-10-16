"""Independent dependency-free audit of real copied Zen/default headers."""
from pathlib import Path
import hashlib,json,struct
root=Path(__file__).resolve().parent
inputs=root.parent/'fidelity-pass/copied-io'
manifest=json.loads((inputs/'manifest.json').read_text())
audit=json.loads((root/'unmodified/native-layout-audit.json').read_text())
def unpack_header(data):
    pos=0;fragments=[];mask_count=0
    while True:
        packed=struct.unpack_from('<H',data,pos)[0];pos+=2
        f=dict(skip=packed&127,zero=bool(packed&128),last=bool(packed&256),count=packed>>9)
        fragments.append(f)
        if f['zero']:mask_count+=f['count']
        if f['last']:break
        assert len(fragments)<1000
    mask_size=0 if mask_count==0 else 1 if mask_count<=8 else 2 if mask_count<=16 else ((mask_count+31)//32)*4
    mask=int.from_bytes(data[pos:pos+mask_size],'little');pos+=mask_size
    slots=[];slot=0;bit=0
    for f in fragments:
        slot+=f['skip']
        for _ in range(f['count']):
            zero=f['zero'] and bool(mask&(1<<bit))
            slots.append(dict(Slot=slot,Nonzero=not zero));slot+=1
            if f['zero']:bit+=1
    assert bit==mask_count
    return pos,slots
checks=[]
for r in audit['Records']:
    p=next(p for p in manifest['packages'] if p['path']==r['Path'])
    data=(inputs/p['folder']/'package.zen').read_bytes()
    assert hashlib.sha256(data).hexdigest()==p['sha256']==r['PackageSha256']
    header_size=struct.unpack_from('<I',data,4)[0];export_map=struct.unpack_from('<i',data,32)[0]
    offset,size=struct.unpack_from('<QQ',data,export_map+r['ExportIndex']*72)
    start=header_size+offset;assert start==r['HeaderStart'] and start+size==r['ExportEnd']
    length,slots=unpack_header(data[start:]);assert start+length==r['HeaderEnd']
    assert slots==r['ActiveSlots']
    checks.append(dict(package=r['Path'],header_start=start,header_bytes=length,serialized_slots=len(slots),slot_sequence_matches_cue_reader=True,package_hash_matches=True))
base=next(r for r in audit['Records'] if r['ExportName']=='Default__BasePlayerCharacter_C')
first=base['InvalidReferences'][0]
assert (first['Slot'],first['NativeSlot'],first['Start'],first['Index'],first['Prefix'])==(94,22,59688,1060320051,'3333333F')
assert abs(struct.unpack('<f',bytes.fromhex(first['Prefix']))[0]-.7)<1e-6
assert first['Index']>base['ExportCount']
anchors=[]
for r in audit['Records']:
    row=next(t for t in r['Trace'] if t['NativeSlot']==23)
    assert row['Name']=='AbilitiesAndBuffs' and row['Reference']['Target']=='Persistence' and row['Reference']['DeclaredClass']=='RoundPersistenceComponent'
    anchors.append(dict(package=r['Path'],native_slot=23,global_slot=row['Slot'],byte_start=row['Start'],mapped_name=row['Name'],actual_reference=row['Reference']))
failures=[dict(package=r['Path'],trace=r['Trace'][-1]) for r in audit['Records']]
result=dict(passed=True,independent_header_checks=checks,first_invalid_reference=first,early_component_anchor_mismatches=anchors,downstream_failures=failures,first_mismatch_type='/Script/ShooterGame.ShooterCharacter native prefix',missing_data='Matching native serialization slot table around slots 21–55, including property names/types and native PropertyCount; stored Blueprint declarations do not supply native fields.',mapping_mismatch_proven=True,reader_header_indexing_bug=False)
(root/'raw-header-verification.json').write_text(json.dumps(result,indent=2))
print(json.dumps(dict(passed=True,packages=len(checks),matched_header_slots=sum(c['serialized_slots'] for c in checks),first_invalid_slot=first['NativeSlot'],first_invalid_byte=first['Start'],component_anchor_mismatches=len(anchors))))
