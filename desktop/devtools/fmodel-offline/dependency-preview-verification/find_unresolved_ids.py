from pathlib import Path
import json,struct,sys
work=Path(__file__).resolve().parents[1];sys.path.insert(0,str(work/'asset-read-stage'))
from cooked_io import Toc
root=Path(__file__).resolve().parent;wanted={p.split(':')[1] for p in json.loads((root/'region-selection.json').read_text())['unresolved_dependencies']};matches=[];skipped=[]
for path in sorted(Path(r'E:\Riot Games\VALORANT\live\ShooterGame\Content\Paks').glob('*.utoc')):
    try:
        toc=Toc(path)
        with path.open('rb') as f:f.seek(toc.header);ids=[f.read(12) for _ in range(toc.entries)]
        for name,slot in toc.names.items():
            value=int.from_bytes(ids[slot][:8],'little');key=f'{value:016x}'
            if key in wanted:matches.append(dict(id=key,container=path.name,path=name.removeprefix('../../../'),source_toc_sha256=toc.sha256,chunk_type=ids[slot][11]))
        toc.unchanged()
    except Exception as e:skipped.append(dict(container=path.name,reason=str(e)))
(root/'unresolved-id-search.json').write_text(json.dumps(dict(matches=matches,not_found=sorted(wanted-{m['id'] for m in matches}),skipped=skipped),indent=2));print(json.dumps(dict(matches=matches,not_found=sorted(wanted-{m['id'] for m in matches}),skipped=skipped)))
