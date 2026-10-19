"""Copy a new local NativeVfx candidate only after validating the offline publish, its resources and the staged source.
Never writes into an existing package; preserves StudioPolish-r1 and every earlier package."""
from pathlib import Path
import argparse, hashlib, importlib.util, json, re, shutil

ROOT=Path(__file__).resolve().parent
REPO=Path(r'C:\Users\USER\Documents\code\01_My_Projects\WIP\Valorant-MVM')
SOURCE=REPO/'development/dolly-20261018/desktop'
PRIOR=ROOT.parent/'VALORANT-MVM-Cinematic-Handoff-20261019-StudioPolish-r1'
PRIOR_DLL='eb33bf1f3862adbb1690403b74ce68cfa22fd572e79ed6ab792505857a079711'

def sha(path):
    with path.open('rb') as stream: return hashlib.file_digest(stream,'sha256').hexdigest()
def files(directory):
    return [{'Path':p.relative_to(directory).as_posix(),'Bytes':p.stat().st_size,'Sha256':sha(p)} for p in sorted(directory.rglob('*')) if p.is_file()]

parser=argparse.ArgumentParser()
parser.add_argument('--name',required=True)
parser.add_argument('--published',type=Path,required=True)
parser.add_argument('--preflight-only',action='store_true')
parser.add_argument('--evidence',type=Path)
args=parser.parse_args()
if not re.fullmatch(r'VALORANT-MVM-Cinematic-Handoff-20261019-NativeVfx-r\d+',args.name): raise ValueError('Use a new scoped candidate name.')
target=ROOT.parent/args.name
if target.exists(): raise FileExistsError(target)
assert sha(PRIOR/'app/VALORANT-MVM-Dolly-Trial.dll')==PRIOR_DLL,'The preserved StudioPolish-r1 package changed.'
published=args.published.resolve()
spec=importlib.util.spec_from_file_location('production_package',REPO/'development/dolly-20261018/build_production_package.py')
module=importlib.util.module_from_spec(spec);spec.loader.exec_module(module)
pins,_=module.validate_production(published,SOURCE,ROOT/'media/runtime')
material_code=(SOURCE/'IsoNativeMaterials.cs').read_text(encoding='utf-8-sig')
expected=re.search(r'ManifestSha256="([a-f0-9]{64})"',material_code).group(1)
material_root=published/'source-abilities'
assert sha(material_root/'iso-materials-manifest.json')==expected
material=json.loads((material_root/'iso-materials-manifest.json').read_text(encoding='utf-8'))
for d in material['sources']+[material['wall'],material['floor']]:
    path=(material_root/d['file']).resolve();assert path.is_relative_to(material_root.resolve()) and sha(path)==d['sha256']
ability=re.search(r'DataSha256="([a-f0-9]{64})"',(SOURCE/'AbilityData.cs').read_text(encoding='utf-8-sig')).group(1)
assert sha(published/'source-abilities/ability-data.json')==ability,'Recorded ability data changed.'
app_files=files(published)
source_files=[p for p in files(SOURCE) if not {'bin','obj'}.intersection(Path(p['Path']).parts)]
staged=json.loads((ROOT/'build/source-input.json').read_text(encoding='utf-8'))
assert {p['Path']:p['Sha256'] for p in source_files}=={p['Path']:p['Sha256'] for p in staged},'Canonical source changed since build staging.'
vfx_root=published/'source-vfx';vfx_manifest=json.loads((vfx_root/'manifest.json').read_text(encoding='utf-8'))
assert sha(vfx_root/'native-vfx.json')==vfx_manifest['native-vfx.json'],'Native VFX bundle changed.'
for f in vfx_manifest['files']:
    path=(vfx_root/f['file']).resolve();assert path.is_relative_to(vfx_root.resolve()) and sha(path)==f['sha256'],f['file']
vfx_tag=(ROOT/'source-vfx'/'BUNDLE-SOURCE.txt').read_text(encoding='utf-8').strip()
manifest={'Schema':'mvm-private-native-vfx-package-1','PriorPackage':str(PRIOR),'PriorDllSha256':PRIOR_DLL,
 'DllSha256':sha(published/'VALORANT-MVM-Dolly-Trial.dll'),'SourceDirectory':str(SOURCE),'SourcePass':str(ROOT),'SourceCodeFiles':source_files,
 'Files':app_files,'AssetManifestSha256':pins,'IsoMaterialManifestSha256':expected,'AbilityDataSha256':ability,'NativeVfxSha256':vfx_manifest['native-vfx.json'],'NativeVfxBundle':vfx_tag,'NativeVfxFiles':len(vfx_manifest['files']),
 'PackagingSourceSha256':sha(Path(__file__)),'CopiedAcceptance':'pending',
 'FidelityLimits':'Native exported ability components, Cascade modules, material parameters, textures and meshes; particle random state, blueprint script, material graphs (parameter-level translations), projectile flight between recorded launch and impact, and sonar radius mapping are reconstructed or inferred. Native-game pixel parity unverified.'}
if args.preflight_only:
    print(json.dumps({'Preflight':True,'Target':str(target),'AppFiles':len(app_files),'DllSha256':manifest['DllSha256']}));raise SystemExit
target.mkdir()
shutil.copytree(published,target/'app')
for name in ('Start VALORANT Movie Maker.cmd','Start VALORANT Movie Maker (path-traced export).cmd'):
    launch=(PRIOR/name).read_text(encoding='utf-8-sig')
    # StudioPolish-r1 launchers already reset its switches; add the native VFX switch the same way
    launch=launch.replace('setlocal\n','setlocal\nset "MVM_NATIVE_VFX_OFF="\n',1) if 'setlocal\n' in launch else launch.replace('setlocal\r\n','setlocal\r\nset "MVM_NATIVE_VFX_OFF="\r\n',1)
    assert 'MVM_RELIGHT_OFF' in launch and 'MVM_NATIVE_VFX_OFF' in launch,'Launcher reset lines were not inserted.'
    (target/name).write_text(launch.replace('\r\n','\n'),encoding='utf-8',newline='\r\n')
assert files(target/'app')==app_files,'Copied app bytes changed.'
(target/'BUILD-MANIFEST.json').write_text(json.dumps(manifest,indent=2)+'\n',encoding='utf-8')
if args.evidence:
    (target/'evidence').mkdir()
    for f in sorted(args.evidence.glob('*.png'))+sorted(args.evidence.glob('*.json')): shutil.copy2(f,target/'evidence'/f.name)
(target/'START HERE.md').write_text('''# VALORANT Movie Maker — native ability effects (Oct 19)

Start `Start VALORANT Movie Maker.cmd`.

Everything from StudioPolish-r1, plus native ability effects for every agent recorded in this replay:

- **Assets come from your local install** (exported offline with the approved tool, game closed): each ability actor's blueprint
  components, its Cascade particle systems (emitters, modules, curves), material-instance parameters and textures, and meshes.
- **Placed on the recorded actors**: spawn/destroy times, positions and rotations from the replay. Projectiles fly an inferred arc
  from their recorded launch (position, yaw, pitch) to their recorded impact actor; trails follow it.
- **Sova**: recon bolt shell meshes + helix trail ribbon + rings in flight; the stuck bolt (arrow, rotators, glows) from its native
  impact system; the sonar dome grid in the ally or enemy colour by viewer team, visible through walls.
- **Reyna**: Dismiss body from the native 3P_Vampire_E_FX parameters (violet glass with magenta fresnel rim); her own POV shows the
  native Dismiss screen particles (wraith smoke and veins at the edges); the 3P smoke puff at its start; soul orbs and Leer eyes
  from their native particle systems.
- `MVM_NATIVE_VFX_OFF=1` switches the native effects off (the earlier reconstructed looks return).

Limits and evidence: see HANDOFF-20261019-NATIVE-VFX.md in the repository and `evidence/` here.
''',encoding='utf-8')
print(json.dumps({'Package':str(target),'AppFiles':len(app_files),'DllSha256':manifest['DllSha256']}))
