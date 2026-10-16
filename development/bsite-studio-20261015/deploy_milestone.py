"""Copy only new bounded milestone paths and verify every copied byte."""
from pathlib import Path
import json,shutil,hashlib,datetime
root=Path(__file__).resolve().parent
project=Path(r'C:\Users\USER\Documents\code\01_My_Projects\WIP\Valorant-MVM').resolve()
release=project/'release/bsite-development-20261015'
development=project/'development/bsite-studio-20261015'
assets=project/'assets/native-bsite-milestone-20261015'
doc=project/'docs/NATIVE_BSITE_MILESTONE.md'
report=project/'docs/native-bsite-milestone-verification.json'
def sha(path):
 with Path(path).open('rb') as stream:return hashlib.file_digest(stream,'sha256').hexdigest()
def read(path):return json.loads(Path(path).read_text(encoding='utf-8-sig'))
for target in [release,development,assets,doc,report]:
 assert target.resolve().is_relative_to(project),str(target)
 assert not target.exists(),'New milestone target already exists: '+str(target)
evidence=read(root/'native-bsite-milestone-verification.json')
assert evidence['passed'] and evidence['existing_suite_checks']==291 and evidence['actual_scene_checks']==24
for item in read(root/'original-desktop-source-hashes.json'):assert sha(project/'desktop'/item['path'])==item['sha256']
rows=[]
def copy_file(source,target):
 target.parent.mkdir(parents=True,exist_ok=True)
 assert not target.exists(),str(target)
 shutil.copy2(source,target);h=sha(source);assert sha(target)==h
 rows.append(dict(path=target.relative_to(project).as_posix(),bytes=target.stat().st_size,sha256=h))
def copy_tree(source,target):
 for source_file in sorted(source.rglob('*')):
  if source_file.is_file() and not any(part in ('obj','bin','__pycache__','devtools') for part in source_file.relative_to(source).parts):copy_file(source_file,target/source_file.relative_to(source))
copy_tree(root/'runtime',release)
copy_tree(root/'desktop',development/'desktop')
for name in ['NuGet.Config','IMPLEMENTATION_PLAN.md','progress.md','REPRODUCE.md','assemble_scene.py','seed_project.py','test_packed_scene.py','audit_preservation.py','prepare_delivery.py','deploy_milestone.py','original-desktop-source-hashes.json','scene-package-evidence.json','seed-project-evidence.json','changed-source.diff','scope-green-2.json','existing-suite-final.json','preservation-evidence.json','library-identity.json','independent-review.md']:
 copy_file(root/name,development/name)
copy_file(root/'integration-green/verification.json',assets/'actual-scene-verification.json')
for name in ['native-camera-studio-offscreen.png','native-initial-clean.png']:copy_file(root/'integration-green'/name,assets/name)
integration=read(root/'integration-green/verification.json')
copy_tree(root.parent/Path(integration['ExportDirectory']),assets/'verified-camera-export')
copy_file(root/'integration-green/repeat-export/proof.json',assets/'repeat-export-proof.json')
copy_file(root/'NATIVE_BSITE_MILESTONE.md',doc)
evidence.update(saved_at_utc=datetime.datetime.now(datetime.timezone.utc).isoformat(),files=rows,executable=str(release/'Valorant-MVM-BSite-Dev.exe'),development_dll_sha256=sha(release/'Valorant-MVM-BSite-Dev.dll'),sample_project=str(release/'sample-project/B Site static snapshot.mvmproject'),screenshot=str(assets/'native-camera-studio-offscreen.png'),documentation=str(doc),source_directory=str(development/'desktop'),delivery_hash_checks=len(rows),new_existing_targets_overwritten=False,deployed_native_verification='pending')
report.write_text(json.dumps(evidence,indent=2),encoding='utf-8')
(root/'delivery-evidence.json').write_text(json.dumps(evidence,indent=2),encoding='utf-8')
print(json.dumps(dict(executable=evidence['executable'],copied_files=len(rows),development_dll_sha256=evidence['development_dll_sha256'],doc=str(doc),manifest=str(report)),indent=2))
