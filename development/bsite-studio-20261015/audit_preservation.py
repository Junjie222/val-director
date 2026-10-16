"""Read-only preservation audit of the canonical project and scene inputs."""
from pathlib import Path
import hashlib,json,datetime
root=Path(__file__).resolve().parent
project=Path(r'C:\Users\USER\Documents\code\01_My_Projects\WIP\Valorant-MVM')
cache={}
def sha(path):
 path=Path(path).resolve()
 if path not in cache:
  with path.open('rb') as stream:cache[path]=hashlib.file_digest(stream,'sha256').hexdigest()
 return cache[path]
def read(path):return json.loads(Path(path).read_text(encoding='utf-8-sig'))
def verify(path,expected):
 actual=sha(path)
 if actual!=expected:raise AssertionError(str(path)+' changed: '+actual)
manifests=[('pitt-local-asset-preview-verification.json','copied_files'),('combined-first-person-preview-verification.json','files'),('first-person-fidelity-pass-verification.json','files'),('character-defaults-support-verification.json','files'),('native-character-layout-repair-verification.json','files'),('schema-search-and-framing-verification.json','files'),('matched-reference-comparison-verification.json','files'),('timing-bolt-followup-verification.json','files')]
counts=[]
for name,key in manifests:
 file=project/'docs'/name;doc=read(file);rows=doc[key]
 for row in rows:verify(project/row['path'],row['sha256'])
 counts.append(dict(manifest=name,manifest_sha256=sha(file),checks=len(rows)))
original=read(root/'original-desktop-source-hashes.json')
for row in original:verify(project/'desktop'/row['path'],row['sha256'])
scene=read(root/'scene-package-evidence.json');meshrows=scene['source_meshes'];textures=scene['source_textures'] if 'source_textures' in scene else scene.get('textures',[])
for row in meshrows+textures:verify(row['path'],row['sha256'])
replay=project/'replays/owned/565d5704-dcd8-4011-98a9-a49436d8dd25.vrf';frozen=project/'release/desktop-preview/Valorant-MVM.dll'
verify(replay,'a7d26c1ed2a01dcc16070b87085a10a76ff4de0b2a0c5be4368b7e1582ba143c')
verify(frozen,'5dbe920680d8dd7bf752e59f276f7f03f1803ff1eefa2fa233432b69a6272faf')
suite=read(root/'existing-suite-final.json');integration=read(root/'integration-green/verification.json')
assert suite['Passed'] and integration['Passed']
result=dict(saved_at_utc=datetime.datetime.now(datetime.timezone.utc).isoformat(),passed=True,prior_manifests=counts,preserved_prior_hash_checks=sum(x['checks'] for x in counts),unique_hashed_files=len(cache),canonical_desktop_source_checks=len(original),scene_source_mesh_checks=len(meshrows),scene_source_texture_checks=len(textures),frozen_editor_sha256=sha(frozen),owned_replay_sha256=sha(replay),existing_suite_checks=len(suite['Checks']),actual_scene_checks=len(integration['Checks']),complete_replay_playback=False,denied_actions=[],pending_actions=[],uncertain_actions=[])
(root/'preservation-evidence.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
print(json.dumps(result,indent=2))
