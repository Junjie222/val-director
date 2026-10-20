"""mapkit export: run the planned AgentAssetExport jobs one at a time under run-locked.ps1 (stdlib only).

Resumable: a job whose output folder holds provenance.json is finished and skipped. A folder without provenance.json is an
interrupted run of this tool; it is renamed to <name>.incomplete-<n> (kept, never deleted here) and the job runs again.
Exit 3 (a VALORANT* process was running) stops the stage so it can be resumed later."""
import json
import time
from pathlib import Path

from mk_common import AGENT_EXPORT, BUNDLE, PAKS, USMAP, log, read_json, run_locked, write_json


def export(out, only=None, max_jobs=None, timeout_minutes=90):
    out = Path(out)
    jobs = sorted((out / 'plan' / 'jobs').glob('*.json'))
    if only:
        jobs = [j for j in jobs if any(j.stem.startswith(o) for o in only)]
    target = out / 'export'
    target.mkdir(exist_ok=True)
    ran, log_rows = 0, []
    status_path = out / 'export' / 'export-status.json'
    status = read_json(status_path) if status_path.exists() else {}
    for job in jobs:
        folder = target / job.stem
        if (folder / 'provenance.json').exists():
            prov = read_json(folder / 'provenance.json')
            status[job.stem] = dict(exit=prov.get('ExitCode'), passed=prov.get('ItemsPassed'), items=prov.get('ItemCount'),
                                    seconds=prov.get('Seconds'), bytes=prov.get('OutputBytes'))
            continue
        if folder.exists():
            n = 1
            while (target / f'{job.stem}.incomplete-{n}').exists():
                n += 1
            folder.rename(target / f'{job.stem}.incomplete-{n}')
            log('moved interrupted output to', f'{job.stem}.incomplete-{n}')
        if max_jobs is not None and ran >= max_jobs:
            break
        started = time.time()
        code, lines = run_locked(AGENT_EXPORT, [BUNDLE, PAKS, USMAP, job, folder], timeout_minutes)
        ran += 1
        tail = [l for l in lines if l.startswith('items ') or l.startswith('FAIL') or 'REFUSED' in l or 'TIMEOUT' in l][-12:]
        log(f'{job.stem}: exit {code} in {time.time() - started:.0f} s', *tail[-3:])
        if code == 3 or any('REFUSED' in l for l in lines):
            log('a VALORANT process is running; stopping the export stage (resume later)')
            break
        if (folder / 'provenance.json').exists():
            prov = read_json(folder / 'provenance.json')
            status[job.stem] = dict(exit=prov.get('ExitCode'), passed=prov.get('ItemsPassed'), items=prov.get('ItemCount'),
                                    seconds=prov.get('Seconds'), bytes=prov.get('OutputBytes'),
                                    failed=[dict(path=i['Path'], error=i.get('Error')) for i in prov.get('Items', []) if not i.get('Passed')])
        else:
            status[job.stem] = dict(exit=code, error='no provenance written', tail=lines[-20:])
        write_json(status_path, status, overwrite=True)
    write_json(status_path, status, overwrite=True)
    done = sum(1 for j in jobs if (target / j.stem / 'provenance.json').exists())
    log(f'export: {done}/{len(jobs)} jobs finished')
    return done == len(jobs)


def index_exports(out):
    """Maps logical package stems ('ShooterGame/Content/.../X') to exported files by extension, first job wins.
    Returns dict(glb=..., json=..., png=..., failed=set(paths))."""
    out = Path(out)
    index = dict(glb={}, json={}, png={}, failed={}, jobs=[])
    for prov_path in sorted((out / 'export').glob('*/provenance.json')):
        folder = prov_path.parent
        if '.incomplete-' in folder.name:
            continue
        prov = read_json(prov_path)
        index['jobs'].append(folder.name)
        for item in prov.get('Items', []):
            if not item.get('Passed'):
                index['failed'][item['Path']] = item.get('Error')
        for row in prov.get('Outputs', []):
            rel = row['Path']
            if not rel.startswith('export/'):
                continue
            stem, _, ext = rel[len('export/'):].rpartition('.')
            if ext in ('glb', 'json', 'png'):
                index[ext].setdefault(stem, dict(path=str(folder / rel), sha256=row['Sha256'], bytes=row['Bytes']))
    return index
