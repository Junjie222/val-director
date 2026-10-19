"""Stage existing private body exports for the player-visibility pass. Reads local exports only."""
import hashlib,json,shutil,sys
from pathlib import Path

task=Path(sys.argv[1]); out=Path(sys.argv[2]); body=task/'bodies-pass-20261018'
out.mkdir(parents=True,exist_ok=True); (out/'agents').mkdir(exist_ok=True)
present={
 'AggroBot':'validate-AggroBot/AggroBot-TP_Core_IdlePose-frame0-static.glb',
 'Hunter':'validate-Hunter/face-bind-variant/hunter-idle-frame0-headbind.glb',
 'Iris':'validate-Iris/iris-idle-frame0-bindface-static.glb',
 'Sequoia':'validate-Sequoia/sequoia-idle-frame0-static-keepbind-head.glb',
 'Thorne':'validate-Thorne/thorne-idle-frame0-presentation.glb',
 'Vampire':'validate-Vampire/vampire-idle-frame0-static.glb',
 'Wushu':'validate-Wushu/bake-C-animation-relative/wushu-idle-frame0-static.glb',
 'Smonk':'validate-Thorne/smonk-control-idle-frame0-static.glb'}
def copy(src,name):
 dst=out/name; data=src.read_bytes(); sha=hashlib.sha256(data).hexdigest()
 if dst.exists():
  if hashlib.sha256(dst.read_bytes()).hexdigest()!=sha:raise SystemExit('refusing changed destination '+str(dst))
 else:shutil.copyfile(src,dst)
 return {'file':name,'sha256':sha,'source':str(src)}
manifest={'schema':'mvm-player-assets-1','scope':'Recorded roots and equipment; inferred Core animation selection, phase, body facing and default cosmetics. Private local assets.','agents':[]}
for code,static in present.items():
 root=(task/'other-player-source-pass-20261016/smonk-export-4') if code=='Smonk' else body/('export-'+code)
 meshes=list((root/'export/ShooterGame/Content/Characters'/code/'S0/3P/Models').glob('*.glb')); assert len(meshes)==1,meshes
 skroot=body/'smoke-smonk-skeleton-2' if code=='Smonk' else root
 skeletons=list((skroot/'info/ShooterGame/Content/Characters'/code/'S0/3P/Models').glob('*.skeleton.json')); assert len(skeletons)==1,skeletons
 manifest['agents'].append({'code':code,'rig':copy(meshes[0],f'agents/{code}.glb'),'appearance':copy(body/static,f'agents/{code}-materials.glb'),'skeleton':copy(skeletons[0],f'agents/{code}-skeleton.json')})
for suffix in ('json','bin'):manifest['clips_'+suffix]=copy(body/f'export-core-3p-clips/clips-library.{suffix}',f'clips-library.{suffix}')
target=out/'players-manifest.json'; data=(json.dumps(manifest,indent=2)+'\n').encode()
if target.exists() and target.read_bytes()!=data:raise SystemExit('refusing changed manifest')
if not target.exists():target.write_bytes(data)
print(json.dumps({'agents':len(manifest['agents']),'output':str(out),'files':len(list(out.rglob('*')))}))
