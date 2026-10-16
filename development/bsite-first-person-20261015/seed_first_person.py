from pathlib import Path
import json,shutil,uuid
ROOT=Path(__file__).resolve().parent
old=ROOT.parent/'native-bsite-milestone-20261015/runtime/sample-project';target=ROOT/'runtime-first-person/sample-project';assert not target.exists();target.mkdir(parents=True)
doc=json.loads((old/'B Site static snapshot.mvmproject').read_text(encoding='utf-8'));proof=json.loads((ROOT/'viewmodel-package-evidence.json').read_text(encoding='utf-8'))
shutil.copytree(old/'media',target/'media');(target/'scenes').mkdir();shutil.copy2(ROOT/'package-input/B Site First Person.glb',target/'scenes'/(proof['scene_sha256']+'.glb'))
doc.update(ProjectId=str(uuid.uuid4()),Name='B Site first-person camera study - approximate static asset pose')
doc['Scene'].update(Name='B Site plus approximate recovered arms/Compact pose',Sha256=proof['scene_sha256'],RelativePath='scenes/'+proof['scene_sha256']+'.glb',ScopeNote=proof['scope_note'])
doc['Camera']['Shots'][0]['Name']='First-person camera path - frozen asset pose'
doc['SnapshotProvenance'].update(FirstPersonAssetPose=True,ReplayPoseVerified=False,CosmeticsVerified=False,AssetFireFrame=6)
(target/'B Site static snapshot.mvmproject').write_text(json.dumps(doc,indent=2),encoding='utf-8')
print(str(target/'B Site static snapshot.mvmproject'))
