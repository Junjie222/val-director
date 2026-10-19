"""Stage the native-VFX pass build mirror from the repo's canonical source, the studio-polish pass's resource inputs and the newest
native VFX bundle built by agent-vfx-pass-20261019. Never writes into any earlier pass or package."""
from pathlib import Path
import hashlib, json, shutil
ROOT=Path(__file__).resolve().parent
REPO=Path(r'C:\Users\USER\Documents\code\01_My_Projects\WIP\Valorant-MVM')
PRIOR=ROOT.parent/'studio-polish-pass-20261019'
VFX=ROOT.parent/'agent-vfx-pass-20261019'
SOURCE=REPO/'development/dolly-20261018/desktop'
TARGET=ROOT/'build/desktop'
def sha(p): return hashlib.file_digest(p.open('rb'),'sha256').hexdigest()
def copy_tree(src,dst,*,overwrite=False):
    for p in src.rglob('*'):
        rel=p.relative_to(src)
        if {'bin','obj'}.intersection(rel.parts): continue
        out=dst/rel
        if p.is_dir(): out.mkdir(parents=True,exist_ok=True)
        elif p.is_file() and (overwrite or not out.exists()):
            out.parent.mkdir(parents=True,exist_ok=True); shutil.copy2(p,out)
copy_tree(SOURCE,TARGET,overwrite=True)
for p in list(TARGET.rglob('*.cs')):
    rel=p.relative_to(TARGET)
    if {'bin','obj'}.intersection(rel.parts): continue
    if not (SOURCE/rel).exists(): p.unlink()
if not (TARGET/'obj/project.assets.json').exists():
    shutil.copytree(PRIOR/'build/desktop/obj',TARGET/'obj',dirs_exist_ok=True)
for name in ('source-abilities','source-colour','source-cosmetics','source-effects','source-match','source-movement-state','source-players','source-pov','source-weapon-state','materials/source-alpha','materials/source-alpha-textures','media/runtime','research/players-kills'):
    if not (ROOT/name).exists(): copy_tree(PRIOR/name,ROOT/name)
bundle=max((d for d in VFX.glob('source-vfx-*') if (d/'manifest.json').exists()),key=lambda d:(d/'manifest.json').stat().st_mtime)  # newest complete bundle
marker=ROOT/'source-vfx'/'BUNDLE-SOURCE.txt'
if not marker.exists() or marker.read_text(encoding='utf-8').strip()!=bundle.name:
    if (ROOT/'source-vfx').exists(): shutil.rmtree(ROOT/'source-vfx')
    shutil.copytree(bundle,ROOT/'source-vfx',ignore=shutil.ignore_patterns('missing.json','deps-job.json')); marker.write_text(bundle.name+'\n',encoding='utf-8')
records=[{'Path':p.relative_to(SOURCE).as_posix(),'Sha256':sha(p)} for p in sorted(SOURCE.rglob('*')) if p.is_file() and not {'bin','obj'}.intersection(p.relative_to(SOURCE).parts)]
(ROOT/'build/source-input.json').write_text(json.dumps(records,indent=2)+'\n',encoding='utf-8')
print(json.dumps({'Prepared':str(TARGET),'SourceFiles':len(records),'Vfx':bundle.name}))
