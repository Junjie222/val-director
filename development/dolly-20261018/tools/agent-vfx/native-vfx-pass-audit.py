"""Post-acceptance audit: every copied app byte still matches BUILD-MANIFEST.json, the candidate DLL is the accepted one, the
acceptance ledger is complete and passing, and StudioPolish-r1 is untouched. Writes post-acceptance-audit.json (new file only)."""
from pathlib import Path
import hashlib, json, sys
ROOT=Path(__file__).resolve().parent
PACKAGE=ROOT.parent/'VALORANT-MVM-Cinematic-Handoff-20261019-NativeVfx-r1'
PRIOR=ROOT.parent/'VALORANT-MVM-Cinematic-Handoff-20261019-StudioPolish-r1';PRIOR_DLL='eb33bf1f3862adbb1690403b74ce68cfa22fd572e79ed6ab792505857a079711'
LEDGER=ROOT/'copied-acceptance-r1'/'acceptance.json';OUT=ROOT/'post-acceptance-audit.json'
def sha(p):
    with p.open('rb') as s: return hashlib.file_digest(s,'sha256').hexdigest()
if OUT.exists(): sys.exit('audit output exists')
manifest=json.loads((PACKAGE/'BUILD-MANIFEST.json').read_text(encoding='utf-8'));expected={f['Path']:f['Sha256'] for f in manifest['Files']}
actual={p.relative_to(PACKAGE/'app').as_posix():p for p in (PACKAGE/'app').rglob('*') if p.is_file()}
changed=[k for k,v in expected.items() if k not in actual or sha(actual[k])!=v];extra=[k for k in actual if k not in expected]
ledger=json.loads(LEDGER.read_text(encoding='utf-8-sig'))
result={'Complete':True,'Passed':not changed and not extra and ledger['Complete'] and ledger['Passed'] and ledger['DllSha256']==manifest['DllSha256'] and sha(PRIOR/'app/VALORANT-MVM-Dolly-Trial.dll')==PRIOR_DLL,
 'Package':str(PACKAGE),'DllSha256':manifest['DllSha256'],'AppFiles':len(expected),'ChangedFiles':changed,'ExtraFiles':len(extra),'PriorStudioPolishR1DllSha256':sha(PRIOR/'app/VALORANT-MVM-Dolly-Trial.dll'),
 'NativeVfxSha256':manifest.get('NativeVfxSha256'),'NativeVfxBundle':manifest.get('NativeVfxBundle'),
 'Acceptance':{'File':str(LEDGER),'Sha256':sha(LEDGER),'Suites':[[r['Name'],r['Passed']] for r in ledger['Results']]}}
OUT.write_text(json.dumps(result,indent=2)+'\n',encoding='utf-8');print(json.dumps({k:result[k] for k in ('Passed','AppFiles','ExtraFiles','DllSha256')}))
