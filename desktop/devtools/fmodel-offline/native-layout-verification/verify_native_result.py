from pathlib import Path
import hashlib,json,subprocess,sys
root=Path(__file__).resolve().parent;inputs=root.parent/'fidelity-pass/copied-io'
audit=json.loads((root/'observed-overlay-guarded/native-layout-audit.json').read_text())
baseline=json.loads((root/'unmodified/native-layout-audit.json').read_text())
assert audit['ObservedPartialOverlay'] and not audit['NativeSchemaComplete'] and not audit['DefaultsPublished']
result=subprocess.run([sys.executable,str(root/'test_native_candidate.py'),str(root/'observed-overlay-guarded/native-layout-audit.json')],capture_output=True,text=True)
assert result.returncode==0,result.stderr
manifest=json.loads((inputs/'manifest.json').read_text());records=[]
for r,old in zip(audit['Records'],baseline['Records']):
    assert r['ActiveSlots']==old['ActiveSlots'] and r['HeaderHex']==old['HeaderHex']
    assert r['NativePropertyCount']==232 and old['NativePropertyCount']==230
    assert not any(t.get('Error') for t in r['Trace']) and not r['InvalidReferences']
    assert r['ExportEnd']-r['Trace'][-1]['End']==4
    assert not any(r['NativeOffset']<=s['Slot']<r['NativeOffset']+22 for s in r['ActiveSlots'])
    source=next(p for p in manifest['packages'] if p['path']==r['Path']);data=(inputs/source['folder']/'package.zen').read_bytes()
    assert hashlib.sha256(data).hexdigest()==r['PackageSha256']
    assert data[r['ExportEnd']-4:r['ExportEnd']]==b'\0'*4
    unknown=next(t for t in r['Trace'] if t['NativeSlot']==55)
    assert unknown['Name']=='UNRESOLVED_NATIVE_55_ComponentReference'
    assert unknown['Reference']['DeclaredClass']==unknown['Reference']['Target']=='EquippableRestrictionsComponent'
    camera_values=[dict(name=t['Name'],native_slot=t['NativeSlot'],byte=t['Start'],value=t['Scalar']) for t in r['Trace'] if t['Name'] in ('BaseEyeHeight','StandingEyeOffset','CrouchingEyeOffset','CrouchedEyeHeight','TargetEyeHeightProportion')]
    records.append(dict(package=r['Path'],sha256=r['PackageSha256'],parsed_properties=len(r['Trace']),remaining_bytes=4,null_sparse_class_trailer=True,component_at_native_slot_55=unknown['Reference'],diagnostic_eye_values=camera_values))
guard=(root/'guard-green.log').read_text();assert 'Copied package hash does not match' in guard and not(root/'guard-green/native-layout-audit.json').exists()
red=(root/'candidate-red-tests-corrected-oracle.log').read_text();assert 'FAILED' in red
fields=json.loads((root/'field-paths/field-path-inspection.json').read_text())
assert len(fields['Rows'])==64 and not any('Failed to serialize script bytecode' in x['Message'] for x in fields['Logs'])
source=(root/'field-paths/BasePlayerCharacter-47-ast.json').read_text();assert '"DamageHandler"' in source and "Class'ShooterCharacter'" in source
record=dict(passed=True,native_regression_tests=2,native_regression_output=result.stderr.strip(),synthetic_input_guard_passed=True,original_reader_regressions_observed=True,independent_header_verification=json.loads((root/'raw-header-verification.json').read_text()),owned_package_records=records,parsed_properties=sum(r['parsed_properties'] for r in records),scope='Three exact owned package hashes and exact adapted mapping; diagnostic-only partial native overlay',mapping_sha256=hashlib.sha256((root.parent/'mapping-trial/VALORANT_13.06_format4_no_version_metadata.usmap').read_bytes()).hexdigest(),native_field_count_for_scoped_overlay=232,full_native_schema_verified=False,unknown_native_members=['one added slot somewhere before native slot 22; precise identity/type unresolved, no serialized values allowed from that prefix','native slot 55 references EquippableRestrictionsComponent; exact native FProperty name unresolved'],stored_blueprint_functions_inspected=64,bytecode_executed=False,blueprint_bytecode_parse_failures=0,missing_import_warnings_in_ast=131,overlay_missing_import_warnings=15,defaults_published_as_rendering_inputs=False,eye_values_used_for_rendering=False,existing_preview_replaced=False,remaining=['authoritative native member identities/slot table for general support','runtime camera eye formula, active lens and attachment selection'])
(root/'native-layout-verification.json').write_text(json.dumps(record,indent=2));print(json.dumps(dict(passed=True,tests=3,packages=3,parsed_properties=record['parsed_properties'],trailer_bytes=4,native_schema_complete=False)))
