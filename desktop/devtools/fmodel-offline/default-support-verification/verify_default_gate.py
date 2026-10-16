from pathlib import Path
import hashlib,json,subprocess,sys
root=Path(__file__).resolve().parent;work=root.parent
p=json.loads((root/'validated-publication/layout-evidence.json').read_text())
defaults=[r for r in p['Rows'] if r['IsDefault']]
bad=[r for r in defaults if not r['DefaultSupported']];good=[r for r in defaults if r['DefaultSupported']]
assert len(bad)==3 and len(good)==1 and good[0]['Name']=='Default__BaseShooterCamera_C'
assert p['UnmodifiedMappingOnly'] and p['PartialDefaultsWithheld'] and p['Counts']['Error']==3
for row in bad:
    assert not row['PublishedForUse'] and len(row['ExportErrors'])==1
    assert Path(row['MetadataFile']).parent.name=='unsupported-diagnostics'
    assert Path(row['MetadataFile']).is_file()
declared=[f for row in p['Rows'] if row['Layout'] for f in row['Layout']['ChildFieldDimensions']]
assert len(declared)==87 and all(f['ArrayDim']==1 for f in declared)
test=subprocess.run([sys.executable,str(root/'test_default_publication.py'),str(root/'validated-publication')],capture_output=True,text=True)
assert test.returncode==0,test.stderr
mapping=work/'mapping-trial/VALORANT_13.06_format4_no_version_metadata.usmap'
mapping_sha=hashlib.sha256(mapping.read_bytes()).hexdigest()
assert mapping_sha=='2c30a0582e7e014745c56064f30d9e8a1929d7c56a0b7802198bae3e7289f5e1'
endpoint=json.loads((root/'current-mapping-endpoint.json').read_text())
assert endpoint['version']=='VALORANT_13.06'
failures=[]
for row in bad:
    failures.append(dict(name=row['Name'],path=row['Path'],trace_failure=row['Trace'][-1],decoder_error=row['ExportErrors'][0]))
record=dict(passed=True,integration_tests=2,integration_test_output=test.stderr.strip(),observed_red_failures=3,
    supported_default=good[0]['Name'],withheld_defaults=[r['Name'] for r in bad],
    stored_blueprint_fields=87,all_array_dimensions_one=True,original_mapping_sha256=mapping_sha,
    mapping_endpoint_version=endpoint['version'],native_character_layout_supported=False,
    camera_eye_lens_or_attachment_gain=False,new_preview_rendered=False,new_owned_asset_inputs=0,
    failures=failures,remaining='Matching authoritative native ShooterCharacter schema and inherited type layouts for installed 13.08, or independently validated matching native defaults; a POV image cannot repair serialized property widths.')
(root/'default-gate-validation.json').write_text(json.dumps(record,indent=2),encoding='utf-8')
print(json.dumps(dict(passed=True,integration_tests=2,withheld_defaults=3,accepted_camera_defaults=1,stored_fields=87,player_camera_gain=False)))
