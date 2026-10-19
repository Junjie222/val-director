"""Read-only: list package paths in the installed VALORANT IoStore directory indexes matching given substrings.
Reads only unencrypted .utoc directory indexes (asset-read-stage/cooked_io.Toc); no package decoding, keys, game process or writes
under the install. Usage: list_paths.py <out.json (new)> <substring> [substring...]"""
import json, sys
from pathlib import Path
TASK=Path(__file__).resolve().parent.parent
sys.path.insert(0,str(TASK/'asset-read-stage'))
from cooked_io import Toc
PAKS=Path(r'E:\Riot Games\VALORANT\live\ShooterGame\Content\Paks')
out=Path(sys.argv[1]);subs=sys.argv[2:]
if out.exists(): raise SystemExit('output exists')
hits={}
for path in sorted(PAKS.glob('*.utoc')):
    with open(path,'rb') as f: f.seek(80); flags=f.read(1)[0]
    if flags&2: continue
    try: toc=Toc(path)
    except ValueError: continue
    for name in toc.names:
        rel=name[9:] if name.startswith('../../../') else name
        if any(s.lower() in rel.lower() for s in subs): hits.setdefault(rel,[]).append(path.name)
    toc.unchanged()
out.write_text(json.dumps({'substrings':subs,'paths':{k:v for k,v in sorted(hits.items())}},indent=1),encoding='utf-8')
print(len(hits))
