"""mapkit export: run the planned AgentAssetExport jobs one at a time under run-locked.ps1 (stdlib only).

Resumable: a job whose output folder holds provenance.json is finished and skipped. A folder without provenance.json is an
interrupted run of this tool; it is renamed to <name>.incomplete-<n> (kept, never deleted here) and the job runs again.
Exit 3 (a VALORANT* process was running): when the game itself runs, the stage stops so it can be resumed later; when only
another VALORANT*-named process runs (the Studio app under another stream's checks), it waits for it to exit and retries."""
import json
import time
from pathlib import Path

from mk_common import AGENT_EXPORT, BUNDLE, PAKS, USMAP, log, read_json, run_locked, valorant_named_processes, valorant_running, write_json


def export(out, only=None, max_jobs=None, timeout_minutes=90, refusal_retries=6):
    out = Path(out)
    jobs = sorted((out / 'plan' / 'jobs').glob('*.json'))
    if only:
        jobs = [j for j in jobs if any(j.stem.startswith(o) for o in only)]
    target = out / 'export'
    target.mkdir(exist_ok=True)
    ran, log_rows = 0, []
    status_path = out / 'export' / 'export-status.json'
    status = read_json(status_path) if status_path.exists() else {}
    prefix = '-'.join(jobs[0].stem.split('-')[:2]) + '-' if jobs else ''
    for job in jobs:
        folder = target / job.stem
        items = read_json(job)['items']
        if not folder.exists() and all(i['path'] in index_exports(out, prefix)['passed'] for i in items):
            status[job.stem] = dict(skipped='every item already exported by an earlier finished job')
            continue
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
        for attempt in range(refusal_retries + 1):
            started = time.time()
            code, lines = run_locked(AGENT_EXPORT, [BUNDLE, PAKS, USMAP, job, folder], timeout_minutes)
            tail = [l for l in lines if l.startswith('items ') or l.startswith('FAIL') or 'REFUSED' in l or 'TIMEOUT' in l][-12:]
            log(f'{job.stem}: exit {code} in {time.time() - started:.0f} s', *tail[-3:])
            refused = any('REFUSED' in l for l in lines)
            if not refused or valorant_running() or attempt == refusal_retries:
                break
            # The exporter refuses any process named *VALORANT*, which includes the Studio app (VALORANT-MVM-*.exe) while
            # another stream runs checks. The game itself is not running: wait for those processes to exit and retry.
            if folder.exists() and not (folder / 'provenance.json').exists() and not any(folder.iterdir()):
                folder.rmdir()  # the refused run's own empty output folder
            waited = 0
            while valorant_named_processes() and waited < 1800:
                time.sleep(30)
                waited += 30
            log(f'retrying {job.stem} after a non-game VALORANT* process ({waited} s wait)')
        ran += 1
        if refused:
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
        if code not in (None, 0) and not (folder / 'provenance.json').exists():
            log('export process did not finish; stopping before the next job (resume later)')
            break
    write_json(status_path, status, overwrite=True)
    passed = index_exports(out, prefix)['passed']
    pending = [j.stem for j in jobs if not (target / j.stem / 'provenance.json').exists()
               and not all(i['path'] in passed for i in read_json(j)['items'])]
    log(f'export: {len(jobs) - len(pending)}/{len(jobs)} jobs finished or covered')
    return not pending


def index_exports(out, prefix=''):
    """Maps lower-cased logical package stems ('shootergame/content/.../x') to exported files, first job (sorted) wins:
    glb/json/png from export/, props from materials/*.properties.json (material parent chains). Reads every finished job
    folder whose name starts with `prefix` (e.g. 'map-rook-'). Returns dict(glb, json, png, props, passed={item path},
    failed={path: error}, jobs)."""
    out = Path(out)
    index = dict(glb={}, json={}, png={}, props={}, passed=set(), failed={}, jobs=[])
    for prov_path in sorted((out / 'export').glob('*/provenance.json')):
        folder = prov_path.parent
        if '.incomplete-' in folder.name or not folder.name.startswith(prefix):
            continue
        prov = read_json(prov_path)
        index['jobs'].append(folder.name)
        for item in prov.get('Items', []):
            if item.get('Passed'):
                index['passed'].add(item['Path'])
                index['failed'].pop(item['Path'], None)
            elif item['Path'] not in index['passed']:
                index['failed'][item['Path']] = item.get('Error')
        for row in prov.get('Outputs', []):
            rel = row['Path']
            if rel.startswith('materials/') and rel.endswith('.properties.json'):
                index['props'].setdefault(rel[len('materials/'):-len('.properties.json')].lower(), dict(path=str(folder / rel), sha256=row['Sha256']))
                continue
            if not rel.startswith('export/'):
                continue
            stem, _, ext = rel[len('export/'):].rpartition('.')
            if ext in ('glb', 'json', 'png'):
                index[ext].setdefault(stem.lower(), dict(path=str(folder / rel), sha256=row['Sha256'], bytes=row['Bytes']))
    return index
