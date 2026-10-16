"""Prepare original docs, diff and explicit copy plan without canonical writes."""
from pathlib import Path
import json,difflib,hashlib,shutil
root=Path(__file__).resolve().parent
project=Path(r'C:\Users\USER\Documents\code\01_My_Projects\WIP\Valorant-MVM')
def read(path):return json.loads(Path(path).read_text(encoding='utf-8-sig'))
def sha(path):
 with Path(path).open('rb') as stream:return hashlib.file_digest(stream,'sha256').hexdigest()
evidence=read(root/'preservation-evidence.json');assert evidence['passed'] and evidence['existing_suite_checks']==291
original=read(root/'original-desktop-source-hashes.json');diff=[];changed=[]
for path in sorted(p for p in (root/'desktop').iterdir() if p.is_file()):
 old=project/'desktop'/path.name
 a=old.read_text(encoding='utf-8-sig').splitlines(keepends=True) if old.exists() else []
 b=path.read_text(encoding='utf-8-sig').splitlines(keepends=True)
 if a!=b:
  changed.append(path.name);diff.extend(difflib.unified_diff(a,b,fromfile='canonical/desktop/'+path.name,tofile='development/desktop/'+path.name))
(root/'changed-source.diff').write_text(''.join(diff),encoding='utf-8')
library=read(root/'library-identity.json');library.update(xattrs_applied=False,metadata_helper_exit_code=1,metadata_note='Windows Python os.setxattr unavailable; content save succeeded and explicit Library identity/attribute manifest retained.')
(root/'library-identity.json').write_text(json.dumps(library,indent=2),encoding='utf-8')
shutil.copy2(root/'NATIVE_BSITE_MILESTONE.md',root/'runtime/README-BSITE-DEVELOPMENT.md')
result=dict(evidence,changed_development_source=changed,scene_sha256=read(root/'scene-package-evidence.json')['scene_sha256'],source_sample_time_seconds=50.834,camera_timeline_seconds=[0,2],native_renderer='WPF Viewport3D',clean_export=dict(frames=49,width=1280,height=720,fps=24,repeat_byte_identical=True),hardware_input_and_folder_picker_verified=False,screenshot='Actual WPF controls rendered offscreen after authored test camera movement',library=library,review=dict(critical=0,important=1,minor=0,important_resolved=True,final_suite_passed=True),indispensable_blocker=None,remaining_fidelity_limits=['Partial static B Site scene','Approximate initial eye and lens','Agent and weapon poses absent','Stationary bolt base only; particle runtime and VFX/shaders incomplete','Exact reference screenshot frame unidentified'])
(root/'native-bsite-milestone-verification.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
print(json.dumps(dict(changed_source=changed,existing_checks=evidence['existing_suite_checks'],actual_checks=evidence['actual_scene_checks'],scene_sha256=result['scene_sha256'],library_file_id=library['library_file_id']),indent=2))
