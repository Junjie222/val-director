from pathlib import Path
import json,hashlib,datetime,difflib
ROOT=Path(__file__).resolve().parent
PROJECT=Path(r'C:\Users\USER\Documents\code\01_My_Projects\WIP\Valorant-MVM')
cache={}
def sha(p):
 p=Path(p)
 if p not in cache:
  with p.open('rb') as f:cache[p]=hashlib.file_digest(f,'sha256').hexdigest()
 return cache[p]
def read(p):return json.loads(Path(p).read_text(encoding='utf-8-sig'))
def check(p,h):assert sha(p)==h,str(p)
names=[('pitt-local-asset-preview-verification.json','copied_files'),('combined-first-person-preview-verification.json','files'),('first-person-fidelity-pass-verification.json','files'),('character-defaults-support-verification.json','files'),('native-character-layout-repair-verification.json','files'),('schema-search-and-framing-verification.json','files'),('matched-reference-comparison-verification.json','files'),('timing-bolt-followup-verification.json','files'),('native-bsite-milestone-verification.json','files')]
counts=[]
for name,key in names:
 manifest=PROJECT/'docs'/name;rows=read(manifest)[key]
 for row in rows:check(PROJECT/row['path'],row['sha256'])
 counts.append(dict(manifest=name,sha256=sha(manifest),checks=len(rows)))
original=read(ROOT.parent/'native-bsite-milestone-20261015/original-desktop-source-hashes.json')
for row in original:check(PROJECT/'desktop'/row['path'],row['sha256'])
for row in read(ROOT/'viewmodel-package-evidence.json')['source_files']:check(row['path'],row['sha256'])
check(PROJECT/'replays/owned/565d5704-dcd8-4011-98a9-a49436d8dd25.vrf','a7d26c1ed2a01dcc16070b87085a10a76ff4de0b2a0c5be4368b7e1582ba143c')
check(PROJECT/'release/desktop-preview/Valorant-MVM.dll','5dbe920680d8dd7bf752e59f276f7f03f1803ff1eefa2fa233432b69a6272faf')
diff=[];changed=[]
for file in sorted((ROOT/'desktop').glob('*')):
 if not file.is_file():continue
 old=ROOT.parent/'native-bsite-milestone-20261015/desktop'/file.name
 a=old.read_text(encoding='utf-8-sig').splitlines(keepends=True) if old.exists() else [];b=file.read_text(encoding='utf-8-sig').splitlines(keepends=True)
 if a!=b:changed.append(file.name);diff.extend(difflib.unified_diff(a,b,fromfile='bsite-milestone/'+file.name,tofile='bsite-first-person/'+file.name))
(ROOT/'changed-source.diff').write_text(''.join(diff),encoding='utf-8')
result=dict(saved_at_utc=datetime.datetime.now(datetime.timezone.utc).isoformat(),passed=True,preserved_prior_hash_checks=sum(x['checks'] for x in counts),prior_manifests=counts,canonical_source_checks=len(original),previous_native_milestone_checks=counts[-1]['checks'],source_pose_checks=5,changed_source=changed,owned_replay_unchanged=True,frozen_executable_unchanged=True,previous_native_milestone_unchanged=True)
(ROOT/'preservation-evidence.json').write_text(json.dumps(result,indent=2),encoding='utf-8');print(json.dumps(result,indent=2))
