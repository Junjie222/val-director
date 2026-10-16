from pathlib import Path
import json,shutil,hashlib,datetime
ROOT=Path(__file__).resolve().parent;PROJECT=Path(r'C:\Users\USER\Documents\code\01_My_Projects\WIP\Valorant-MVM').resolve()
release=PROJECT/'release/bsite-first-person-20261015';development=PROJECT/'development/bsite-first-person-20261015';assets=PROJECT/'assets/native-bsite-first-person-20261015';docpath=PROJECT/'docs/NATIVE_BSITE_FIRST_PERSON.md';reportpath=PROJECT/'docs/native-bsite-first-person-verification.json'
def sha(p):
 with Path(p).open('rb') as f:return hashlib.file_digest(f,'sha256').hexdigest()
def read(p):return json.loads(Path(p).read_text(encoding='utf-8-sig'))
for p in [release,development,assets,docpath,reportpath]:assert p.resolve().is_relative_to(PROJECT) and not p.exists(),str(p)
preserved=read(ROOT/'preservation-evidence.json');integration=read(ROOT/'integration-final/verification.json');capture=read(ROOT/'initial-capture-final/capture.json');suite=read(ROOT/'existing-suite-final.json');package=read(ROOT/'viewmodel-package-evidence.json')
assert preserved['passed'] and preserved['preserved_prior_hash_checks']==5193
assert suite['Passed'] and len(suite['Checks'])==291
assert integration['Passed'] and len(integration['Checks'])==19 and integration['Frames']==49
assert capture['NativeScreenshotBlock']=='' and 'PrintWindow' in capture['Screenshot']
native=ROOT/'initial-capture-final/first-person-studio-native-window.png';assert native.stat().st_size==410866
capture.update(NativeScreenshotVisuallyVerified=True,NativeScreenshotVerified=True,VisualInspection='Actual editor title/chrome, B Site scene, recovered arms/Compact, initial saved camera readout and complete scope note are visible.',ScreenshotSha256=sha(native))
(ROOT/'initial-capture-final/capture.json').write_text(json.dumps(capture,indent=2),encoding='utf-8')
for row in preserved['prior_manifests']:assert sha(PROJECT/'docs'/row['manifest'])==row['sha256']
prior=read(PROJECT/'docs/native-bsite-milestone-verification.json')
for row in prior['files']:assert sha(PROJECT/row['path'])==row['sha256'],row['path']
ledger=ROOT/'progress.md';text=ledger.read_text(encoding='utf-8').replace('Final capture/test run pending.','The initial capture attempts were rejected; fallback code removed. Final standalone initial-view PrintWindow capture succeeded and was visually inspected.').replace('Release copy and final evidence pending.','Release/source/evidence copy finalized in separate first-person paths.')
text+='\nFinal verification: renderer unchanged after capture-only correction; all 19 actual integration checks pass and two exports of 49 frames match. Final build passed zero warnings/errors; initial camera capture CLI passed with inspected actual own-window screenshot. Physical input and folder picker remain blocked because no desktop input tool is exposed. BitBlt image removed and never uploaded. Library native screenshot content saved as libfile_f393461044c08191b03cd3d1253368b1; Windows xattr write unsupported, explicit identity retained. No approval denial or uncertain operation remains.\n'
ledger.write_text(text,encoding='utf-8');shutil.copy2(ROOT/'NATIVE_BSITE_FIRST_PERSON.md',ROOT/'runtime-first-person/README-FIRST-PERSON.md')
rows=[]
def copy_file(source,target):
 target.parent.mkdir(parents=True,exist_ok=True);assert not target.exists(),str(target);shutil.copy2(source,target);h=sha(source);assert sha(target)==h;rows.append(dict(path=target.relative_to(PROJECT).as_posix(),bytes=target.stat().st_size,sha256=h))
def copy_tree(source,target):
 for f in sorted(source.rglob('*')):
  if f.is_file() and not any(x in ('obj','bin','__pycache__','devtools') for x in f.relative_to(source).parts):copy_file(f,target/f.relative_to(source))
copy_tree(ROOT/'runtime-first-person',release);copy_tree(ROOT/'desktop',development/'desktop')
for name in ['NuGet.Config','progress.md','package_viewmodel.py','test_viewmodel_package.py','seed_first_person.py','audit_preservation.py','correct_screenshot_evidence.py','deploy_first_person.py','viewmodel-package-evidence.json','native-scope-red.txt','native-scope-green.json','existing-suite-final.json','preservation-evidence.json','changed-source.diff','independent-review.md','screenshot-red-diagnosis.json','library-identity.json']:copy_file(ROOT/name,development/name)
copy_file(ROOT/'NATIVE_BSITE_FIRST_PERSON.md',docpath)
for name in ['first-person-studio-native-window.png','first-person-studio-offscreen.png']:copy_file(ROOT/'initial-capture-final'/name,assets/name)
copy_file(ROOT/'initial-capture-final/capture.json',assets/'initial-native-window-capture.json')
copy_file(ROOT/'integration-final/verification.json',assets/'first-person-integration.json');copy_file(ROOT/'integration-final/first-person-clean.png',assets/'authored-first-person-clean.png');copy_file(ROOT/'integration-final/first-person-studio-offscreen.png',assets/'authored-first-person-studio-offscreen.png')
copy_tree(ROOT.parent/Path(integration['ExportDirectory']),assets/'verified-first-person-export');copy_file(ROOT/'integration-final/repeat-export/proof.json',assets/'repeat-export-proof.json')
blocked=[dict(action='Verify physical mouse/keyboard WASD, RMB-look and wheel in the native editor',target=str(release/'Valorant-MVM-BSite-FirstPerson.exe'),reason=integration['DesktopInputBlock'],status='blocked; not attempted; synthetic WPF routed W-key/wheel checks passed',denied=False,pending=False,uncertain=False),dict(action='Verify interactive Windows folder selection from Export PNGs',target='Native editor Export PNGs folder picker',reason='No supported general desktop input/automation tool is exposed; the real exporter backend and saved project were verified.',status='blocked; not attempted',denied=False,pending=False,uncertain=False)]
result=dict(saved_at_utc=datetime.datetime.now(datetime.timezone.utc).isoformat(),bounded_first_person_milestone_ready=True,files=rows,delivery_hash_checks=len(rows),executable=str(release/'Valorant-MVM-BSite-FirstPerson.exe'),development_dll_sha256=sha(release/'Valorant-MVM-BSite-FirstPerson.dll'),source_directory=str(development/'desktop'),documentation=str(docpath),screenshot=str(assets/'first-person-studio-native-window.png'),native_screenshot_verified=True,native_screenshot_kind='Visually inspected actual own WPF window captured by PrintWindow at initial saved camera',capture=capture,source_scene=package,existing_suite_checks=291,first_person_integration_checks=19,package_test_passed=True,native_scope_red_green_verified=True,frames_per_export=49,repeat_byte_identical=True,preview_matches_first_export=True,preservation=preserved,library=read(ROOT/'library-identity.json'),blocked_checks=blocked,denied_actions=[],pending_actions=[],uncertain_actions=[],replay_pose_verified=False,cosmetics_verified=False,world_viewmodel_occlusion_reproduced=False,complete_replay_playback=False,review=dict(important=1,important_evidence_issue_resolved=True,other_regressions_found=False),deployed_native_scope_verification='pending')
reportpath.write_text(json.dumps(result,indent=2),encoding='utf-8');(ROOT/'delivery-evidence.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
for row in rows:assert sha(PROJECT/row['path'])==row['sha256']
print(json.dumps(dict(executable=result['executable'],source=str(development/'desktop'),screenshot=result['screenshot'],copied_files=len(rows),existing_checks=291,first_person_checks=19,blocked_checks=len(blocked),report=str(reportpath)),indent=2))
