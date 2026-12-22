"""mapkit export: run the planned AgentAssetExport jobs one at a time under run-locked.ps1 (stdlib only).

Resumable: successful provenance is skipped. A failed or interrupted attempt is kept as <name>.incomplete-<n> and retried.
Exit 3 (a game process was running): when the game itself runs, the stage stops so it can be resumed later; when the game has just exited and another guarded operation runs (the Studio app under another stream's checks), it waits for it to exit and retries."""
import json
import time
from pathlib import Path

from mk_common import AGENT_EXPORT, Stopped, log, progress, read_json, run_native, valorant_named_processes, valorant_running, write_json


def read_provenance(folder):
    try:
        value = read_json(folder / 'provenance.json')
        return value if isinstance(value, dict) else {}
    except (OSError, ValueError):
        return {}


def completed(prov):
    items = prov.get('Items')
    return (type(prov.get('ExitCode')) is int and prov['ExitCode'] == 0 and not prov.get('FatalError')
            and prov.get('ContainersUnchanged') is not False and isinstance(items, list) and bool(items)
            and len(items) == prov.get('ItemCount') == prov.get('ItemsPassed')
            and all(isinstance(item, dict) and isinstance(item.get('Path'), str)
                    and item.get('Passed') is True for item in items))


def export(out, only=None, max_jobs=None, timeout_minutes=90, refusal_retries=6):
    out = Path(out)
    jobs = sorted((out / 'plan' / 'jobs').glob('*.json'))
    if only:
        jobs = [j for j in jobs if any(j.stem.startswith(o) for o in only)]
    target = out / 'export'
    target.mkdir(exist_ok=True)
    ran = 0
    failed_attempt = False
    status_path = out / 'export' / 'export-status.json'
    status = read_json(status_path) if status_path.exists() else {}
    prefix = '-'.join(jobs[0].stem.split('-')[:2]) + '-' if jobs else ''
    for number, job in enumerate(jobs, 1):
        folder = target / job.stem
        items = read_json(job)['items']
        prov = read_provenance(folder)
        if completed(prov):
            status[job.stem] = dict(exit=prov.get('ExitCode'), passed=prov.get('ItemsPassed'), items=prov.get('ItemCount'),
                                    seconds=prov.get('Seconds'), bytes=prov.get('OutputBytes'))
            continue
        passed = index_exports(out, prefix)['passed']
        if all(i['path'] in passed for i in items):
            status[job.stem] = dict(skipped='every item already exported by successful jobs')
            continue
        if max_jobs is not None and ran >= max_jobs:
            break
        if folder.exists():
            if target.resolve().parent != out.resolve() or folder.resolve().parent != target.resolve():
                raise ValueError(f'export attempt is outside its output folder: {folder}')
            n = 1
            while (target / f'{job.stem}.incomplete-{n}').exists():
                n += 1
            folder.rename(target / f'{job.stem}.incomplete-{n}')
            log('preserved failed or interrupted output in', f'{job.stem}.incomplete-{n}')
        progress(f'Exporting part {number} of {len(jobs)}')
        for attempt in range(refusal_retries + 1):
            started = time.time()
            try:
                code, lines = run_native(AGENT_EXPORT, [job, folder, folder.parent.resolve()], timeout_minutes)
            except Stopped as stop:
                if 'memory' not in str(stop) or attempt >= min(refusal_retries, 3):
                    raise
                if folder.exists():
                    n = 1
                    while (target / f'{job.stem}.incomplete-{n}').exists():
                        n += 1
                    folder.rename(target / f'{job.stem}.incomplete-{n}')
                log(f'{job.stem}: {stop} Trying again.')  # the guard waits for free memory before it starts
                continue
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
            failed_attempt = True
            break
        prov = read_provenance(folder)
        if prov:
            items = prov.get('Items')
            status[job.stem] = dict(exit=prov.get('ExitCode'), passed=prov.get('ItemsPassed'), items=prov.get('ItemCount'),
                                    seconds=prov.get('Seconds'), bytes=prov.get('OutputBytes'),
                                    fatal_error=prov.get('FatalError'),
                                    failed=[dict(path=i.get('Path'), error=i.get('Error')) for i in (items if isinstance(items, list) else [])
                                            if isinstance(i, dict) and not i.get('Passed')])
        else:
            status[job.stem] = dict(exit=code, error='no readable provenance written', tail=lines[-20:])
        write_json(status_path, status, overwrite=True)
        if code != 0 or not completed(prov):
            raise SystemExit(f'export failed at {job.stem}; output preserved at {folder} for diagnosis and retry')
    write_json(status_path, status, overwrite=True)
    index = index_exports(out, prefix)
    pending = [j.stem for j in jobs if j.stem not in index['jobs']
               and not all(i['path'] in index['passed'] for i in read_json(j)['items'])]
    log(f'export: {len(jobs) - len(pending)}/{len(jobs)} jobs succeeded or are covered')
    return not pending and not failed_attempt


def index_exports(out, prefix=''):
    """Maps lower-cased logical package stems ('shootergame/content/.../x') to exported files, first job (sorted) wins:
    glb/json/png from export/, props from materials/*.properties.json (material parent chains). Reads successful job
    folder whose name starts with `prefix` (e.g. 'map-rook-'). Returns dict(glb, json, png, props, passed={item path},
    failed={path: error}, jobs)."""
    out = Path(out)
    index = dict(glb={}, json={}, png={}, props={}, passed=set(), failed={}, jobs=[])
    for prov_path in sorted((out / 'export').glob('*/provenance.json')):
        folder = prov_path.parent
        if '.incomplete-' in folder.name or not folder.name.startswith(prefix):
            continue
        prov = read_provenance(folder)
        if not completed(prov):
            items = prov.get('Items')
            if isinstance(items, list):
                for item in items:
                    if (isinstance(item, dict) and isinstance(item.get('Path'), str)
                            and not item.get('Passed') and item['Path'] not in index['passed']):
                        index['failed'][item['Path']] = item.get('Error')
            continue
        index['jobs'].append(folder.name)
        for item in prov['Items']:
            index['passed'].add(item['Path'])
            index['failed'].pop(item['Path'], None)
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
