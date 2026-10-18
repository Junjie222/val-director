"""Creates VALORANT-MVM-Cinematic-Handoff-20261018-Dolly from the Studio package (unchanged) + this pass's published build
(start screen + projects, studio editor over the whole match, Dolly controls, players/kills timeline, crosshair, faster startup).
Refuses to overwrite."""
import os,shutil,glob
H=os.path.dirname(os.path.abspath(__file__));T=os.path.dirname(H)
O=os.path.join(T,'VALORANT-MVM-Cinematic-Handoff-20261017-Studio');N=os.path.join(T,'VALORANT-MVM-Cinematic-Handoff-20261018-Dolly')
assert not os.path.exists(N)
keep_out=('app','final-verification','BUILD-MANIFEST.json','START HERE.md','Start VALORANT Movie Maker.cmd','Start VALORANT Movie Maker (path-traced export).cmd')
shutil.copytree(O,N,ignore=lambda d,names:[n for n in names if d==O and n in keep_out])
shutil.copytree(os.path.join(H,'build','published'),os.path.join(N,'app'))
for name in ('Start VALORANT Movie Maker.cmd','Start VALORANT Movie Maker (path-traced export).cmd'):
 s=open(os.path.join(O,name),encoding='utf-8',newline='').read()
 if name=='Start VALORANT Movie Maker.cmd':
  assert s.count('VALORANT-MVM-Studio-Trial.exe')==1;s=s.replace('VALORANT-MVM-Studio-Trial.exe','VALORANT-MVM-Dolly-Trial.exe')
  anchor='if "%~1"=="" ('
  assert s.count(anchor)==1
  s=s.replace(anchor,'if not exist "%MVM_APP%\\source-match\\match-data.json" (\r\n  echo The whole-match data is missing.\r\n  pause\r\n  exit /b 1\r\n)\r\n'+anchor)
  s=s.replace('if /I "%MVM_FILE_NAME:~-13%"==".mvmshot.json" (','if /I "%~x1"==".mvmcine" (\r\n  start "" /D "%MVM_APP%" "%MVM_EXE%" "%~f1"\r\n  exit /b 0\r\n)\r\nif /I "%MVM_FILE_NAME:~-13%"==".mvmshot.json" (')
  s=s.replace('echo Expected this build\'s validated .vrf replay or a saved .mvmshot.json camera take.','echo Expected this build\'s validated .vrf replay, a .mvmcine project or a saved .mvmshot.json camera take.')
 open(os.path.join(N,name),'x',encoding='utf-8',newline='').write(s)
ev=os.path.join(N,'evidence','dolly');os.makedirs(ev)
R=os.path.join(H,'regression-r3')
def cp(src,dst):
 if os.path.exists(src):shutil.copyfile(src,os.path.join(ev,dst))
for d,f in (('dolly','dolly-verification.json'),('studio-startup','studio-startup-verification.json')):cp(os.path.join(R,d,f),f)
for png in ('studio-shot-camera.png','studio-player-camera.png','studio-campath.png','studio-render-progress.png'):cp(os.path.join(R,'dolly',png),png)
for d in ('match-data','timeline','overlays','keybinds','shot-editor','shot-editor-gpu','cine-project','startup','cinematic-1','cinematic-2','cinematic-3','cinematic-pt','studio-old','ak','second-actor','wallpanel','volume-ab'):
 src=os.path.join(R,d)
 if not os.path.isdir(src):continue
 js=[f for f in os.listdir(src) if f.endswith('verification.json')]
 if js:shutil.copyfile(os.path.join(src,js[0]),os.path.join(N,'evidence',f'{d}-regression-dolly-build.json'))
if os.path.exists(os.path.join(R,'measure.json')):shutil.copyfile(os.path.join(R,'measure.json'),os.path.join(N,'evidence','measure-dolly-build.json'))
for p in glob.glob(os.path.join(R,'capture-loader','*.png'))[:6]:shutil.copyfile(p,os.path.join(ev,'loader-'+os.path.basename(p)))
for p in glob.glob(os.path.join(R,'pov-*.png')):shutil.copyfile(p,os.path.join(ev,os.path.basename(p)))
for k in ('keybinds','timeline','overlays'):
 for p in sorted(glob.glob(os.path.join(R,k,'**','*.png'),recursive=True))[:3]:shutil.copyfile(p,os.path.join(ev,k+'-'+os.path.basename(p)))
bp=os.path.join(T,'bodies-pass-20261018');bev=os.path.join(N,'evidence','bodies-export');os.makedirs(bev)
for p in glob.glob(os.path.join(bp,'validate-*','*preview*.png')):shutil.copyfile(p,os.path.join(bev,os.path.basename(os.path.dirname(p))+'-'+os.path.basename(p)))
shutil.copyfile(os.path.join(bp,'index-audit.json'),os.path.join(bev,'index-audit.json'))
print('package',N)
