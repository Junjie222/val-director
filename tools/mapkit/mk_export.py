"""mapkit export: run the planned AgentAssetExport jobs under the process guard, several at once while there is memory for it (stdlib only).

Resumable: successful provenance is skipped. A failed or interrupted attempt is kept as <name>.incomplete-<n> and retried.
Exit 3 (a game process was running): when the game itself runs, the stage stops so it can be resumed later; when the game has just exited and another guarded operation runs (the Studio app under another stream's checks), it waits for it to exit and retries."""
import hashlib
import json
import os
import shutil
import threading
import time
from pathlib import Path

import mk_common
from mk_common import (AGENT_EXPORT, Stopped, game_ref_to_logical, is_game_refusal, log, logical, long_path,
                       non_retryable_refusal, plain_path, progress, read_json, run_native, sha256, side_by_side,
                       valorant_named_processes, valorant_running, write_json)

SHARED_CACHE_SCHEMA = 'mvm-shared-export-item/1'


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


def _shared_cache_build_key():
    """Derives a cache partition key from the active USMAP, exporter binary, and CUE4Parse libraries."""
    usmap_env = os.environ.get('MVM_USMAP')
    usmap_path = Path(usmap_env) if usmap_env and usmap_env.strip() else mk_common.USMAP
    if usmap_path and usmap_path.is_file():
        usmap_sig = ['file', sha256(usmap_path)]
    elif usmap_path:
        usmap_sig = ['name', usmap_path.name]
    else:
        usmap_sig = ['none', '']
    exporter = Path(os.environ['MVM_AGENT_EXPORT']) if os.environ.get('MVM_AGENT_EXPORT') else mk_common.AGENT_EXPORT
    dll = exporter.with_suffix('.dll')
    exp_target = dll if dll.is_file() else exporter
    exp_sig = sha256(exp_target) if exp_target.is_file() else 'absent'
    bundle = Path(os.environ['MVM_BUNDLE']) if os.environ.get('MVM_BUNDLE') else mk_common.BUNDLE
    cue_sigs = [[p.name, sha256(p)] for p in sorted(bundle.glob('CUE4Parse*.dll'))] if bundle and bundle.is_dir() else []
    payload = json.dumps(['mvm-shared-export-cache/1', usmap_sig, exp_sig, cue_sigs], separators=(',', ':')).encode('utf-8')
    return hashlib.sha256(payload).hexdigest()[:24]


def _shared_cache_dir():
    """Returns (cache_root, build_key) for the cross-map shared export cache, or (None, None) if disabled/unavailable."""
    if os.environ.get('MVM_SHARED_CACHE_OFF') == '1':
        return None, None
    explicit = os.environ.get('MVM_SHARED_EXPORT_CACHE')
    if explicit and explicit.strip():
        base = Path(explicit.strip())
    else:
        task5 = os.environ.get('MVM_TASK5')
        if not task5 or not task5.strip():
            return None, None
        task5_path = Path(task5.strip())
        if task5_path.parent.name != '.map-preparation':
            return None, None
        base = task5_path.parent / 'shared-cache'
    try:
        build_key = _shared_cache_build_key()
        root = base / build_key
        (root / 'blobs').mkdir(parents=True, exist_ok=True)
        (root / 'items').mkdir(parents=True, exist_ok=True)
        return root, build_key
    except OSError:
        return None, None


def _item_cache_key(item):
    normalized = {k: (v.lower() if k == 'path' and isinstance(v, str) else v) for k, v in item.items()}
    return hashlib.sha256(json.dumps(normalized, sort_keys=True, separators=(',', ':')).encode('utf-8')).hexdigest()[:32]


def _safe_rel_output(rel):
    if not isinstance(rel, str) or not rel or rel.startswith(('/', '\\')) or ':' in rel:
        return False
    parts = rel.replace('\\', '/').split('/')
    return parts[0] in ('export', 'materials', 'metadata') and all(p not in ('', '.', '..') for p in parts)


def _link_or_copy(src, dst):
    """Hardlinks src to dst (copy fallback on cross-volume or unsupported FS)."""
    src_l, dst_l = long_path(src), long_path(dst)
    dst_l.parent.mkdir(parents=True, exist_ok=True)
    if dst_l.exists():
        return
    try:
        os.link(src_l, dst_l)
    except OSError:
        tmp = dst_l.with_name(f'{dst_l.name}.{os.getpid()}.{threading.get_ident()}.partial')
        try:
            shutil.copyfile(src_l, tmp)
            os.replace(tmp, dst_l)
        finally:
            if tmp.exists():
                try:
                    tmp.unlink()
                except OSError:
                    pass


def _store_blob_atomic(src, blob, expected_bytes):
    """Populates a content-addressed cache blob atomically (hardlink preferred, copy fallback)."""
    blob_l = long_path(blob)
    try:
        if blob_l.is_file() and blob_l.stat().st_size == expected_bytes:
            return True
    except OSError:
        pass
    src_l = long_path(src)
    if not src_l.is_file():
        return False
    blob_l.parent.mkdir(parents=True, exist_ok=True)
    tmp = blob_l.with_name(f'{blob_l.name}.{os.getpid()}.{threading.get_ident()}.partial')
    try:
        try:
            os.link(src_l, tmp)
        except OSError:
            shutil.copyfile(src_l, tmp)
        os.replace(tmp, blob_l)
        return True
    except OSError:
        return blob_l.is_file()
    finally:
        if tmp.exists():
            try:
                tmp.unlink()
            except OSError:
                pass


def _write_json_atomic_unique(path, value):
    path_l = long_path(path)
    path_l.parent.mkdir(parents=True, exist_ok=True)
    tmp = path_l.with_name(f'{path_l.name}.{os.getpid()}.{threading.get_ident()}.partial')
    try:
        with open(tmp, 'w', encoding='utf-8') as f:
            json.dump(value, f, indent=1, ensure_ascii=False, allow_nan=False)
        os.replace(tmp, path_l)
    finally:
        if tmp.exists():
            try:
                tmp.unlink()
            except OSError:
                pass


def _extract_item_outputs(job_items, folder, prov):
    """Maps each passed job item in a completed job folder to its output rows from prov['Outputs']."""
    outputs = [row for row in prov.get('Outputs', [])
               if isinstance(row, dict) and _safe_rel_output(row.get('Path'))
               and isinstance(row.get('Sha256'), str) and isinstance(row.get('Bytes'), int)]
    by_lower = {row['Path'].lower(): row for row in outputs}
    rows_by_lower = {row['Path'].lower(): row for row in prov.get('Items', [])
                     if isinstance(row, dict) and isinstance(row.get('Path'), str)}
    extracted = []
    for item in job_items:
        path = item.get('path')
        if not isinstance(path, str):
            continue
        item_row = rows_by_lower.get(path.lower())
        if not item_row or item_row.get('Passed') is not True:
            continue
        kind = item.get('kind')
        stem = logical(path)
        found = {}
        if len(job_items) == 1:
            for row in outputs:
                found[row['Path'].lower()] = row
        elif kind == 'static_mesh' and not item.get('materials') and not item.get('materialProperties') and not item.get('metadata'):
            row = by_lower.get(f'export/{stem}.glb'.lower())
            if row:
                found[row['Path'].lower()] = row
        elif kind in ('material_instance', 'material') and not item.get('metadata'):
            mat_row = by_lower.get(f'export/{stem}.json'.lower())
            if not mat_row:
                continue
            found[mat_row['Path'].lower()] = mat_row
            prop_row = by_lower.get(f'materials/{stem}.properties.json'.lower())
            if prop_row:
                found[prop_row['Path'].lower()] = prop_row
            for chain_pkg in item_row.get('MaterialChains') or ():
                if isinstance(chain_pkg, str):
                    crow = by_lower.get(f'materials/{logical(chain_pkg)}.properties.json'.lower())
                    if crow:
                        found[crow['Path'].lower()] = crow
            try:
                mat_doc = read_json(long_path(folder / mat_row['Path']))
            except (OSError, ValueError):
                continue
            for ref in (mat_doc.get('Textures') or {}).values():
                if isinstance(ref, str):
                    trow = by_lower.get(f'export/{game_ref_to_logical(ref)}.png'.lower())
                    if trow:
                        found[trow['Path'].lower()] = trow
        elif kind == 'texture' and not item.get('metadata'):
            trow = by_lower.get(f'export/{stem}.png'.lower())
            if trow:
                found[trow['Path'].lower()] = trow
        else:
            continue
        if found:
            extracted.append((item, item_row, sorted(found.values(), key=lambda r: r['Path'])))
    return extracted


def _populate_shared_cache(cache_root, build_key, job_items, folder, prov):
    if not cache_root or not completed(prov):
        return
    try:
        for item, item_row, item_outputs in _extract_item_outputs(job_items, folder, prov):
            ok = True
            for out_row in item_outputs:
                if not _store_blob_atomic(folder / out_row['Path'], cache_root / 'blobs' / out_row['Sha256'], out_row['Bytes']):
                    ok = False
                    break
            if not ok:
                continue
            entry = dict(schema=SHARED_CACHE_SCHEMA, build_key=build_key, item=item, item_row=item_row, outputs=item_outputs)
            _write_json_atomic_unique(cache_root / 'items' / f'{_item_cache_key(item)}.json', entry)
    except OSError:
        pass


def _lookup_cached_item(cache_root, build_key, item, verified_blobs):
    """Returns verified cache entry for item (SHA-256 verified against blobs and build_key), or None."""
    try:
        meta_path = cache_root / 'items' / f'{_item_cache_key(item)}.json'
        if not meta_path.is_file():
            return None
        entry = read_json(meta_path)
        if not isinstance(entry, dict) or entry.get('schema') != SHARED_CACHE_SCHEMA or entry.get('build_key') != build_key:
            return None
        item_row = entry.get('item_row')
        outputs = entry.get('outputs')
        if not isinstance(item_row, dict) or item_row.get('Passed') is not True or not isinstance(outputs, list) or not outputs:
            return None
        for row in outputs:
            if not isinstance(row, dict) or not _safe_rel_output(row.get('Path')):
                return None
            digest, size = row.get('Sha256'), row.get('Bytes')
            if not isinstance(digest, str) or len(digest) != 64 or not isinstance(size, int):
                return None
            blob = long_path(cache_root / 'blobs' / digest)
            if not blob.is_file() or blob.stat().st_size != size:
                return None
            if digest not in verified_blobs:
                if sha256(blob) != digest:
                    return None
                verified_blobs.add(digest)
        return entry
    except (OSError, ValueError):
        return None


def _materialize_cached_job(cache_root, build_key, job, folder, entries):
    """Materializes a full-job cache hit into folder via hardlinks and writes a valid provenance.json."""
    if folder.exists():
        set_aside(folder.parent, folder)
    folder.mkdir(parents=True, exist_ok=True)
    outputs_by_path = {}
    item_rows = []
    for entry in entries:
        item_rows.append(entry['item_row'])
        for row in entry['outputs']:
            _link_or_copy(cache_root / 'blobs' / row['Sha256'], folder / row['Path'])
            outputs_by_path.setdefault(row['Path'], row)
    outputs = [outputs_by_path[k] for k in sorted(outputs_by_path)]
    prov = dict(
        Schema='agent-asset-export-provenance/1',
        Adapter='mapkit-shared-cache/1',
        Seconds=0.0,
        ExitCode=0,
        FatalError=None,
        ItemCount=len(item_rows),
        ItemsPassed=len(item_rows),
        OutputBytes=sum(r['Bytes'] for r in outputs),
        OutputCount=len(outputs),
        Job=plain_path(job),
        JobSha256=sha256(job),
        ContainersUnchanged=True,
        Items=item_rows,
        Outputs=outputs,
        CachedFromShared=True,
        BuildKey=build_key,
    )
    write_json(folder / 'provenance.json', prov, overwrite=True)
    return prov


def _merge_cached_into_job(cache_root, folder, prov, cached_entries):
    """Hardlinks cached items' outputs into a completed partial-miss job folder and updates provenance.json."""
    outputs_by_path = {row['Path']: row for row in prov.get('Outputs', []) if isinstance(row, dict) and isinstance(row.get('Path'), str)}
    items_by_lower = {row['Path'].lower(): row for row in prov.get('Items', []) if isinstance(row, dict) and isinstance(row.get('Path'), str)}
    for entry in cached_entries:
        row_item = entry['item_row']
        items_by_lower.setdefault(row_item['Path'].lower(), row_item)
        for out_row in entry['outputs']:
            _link_or_copy(cache_root / 'blobs' / out_row['Sha256'], folder / out_row['Path'])
            outputs_by_path.setdefault(out_row['Path'], out_row)
    items = list(items_by_lower.values())
    outputs = [outputs_by_path[k] for k in sorted(outputs_by_path)]
    merged = dict(prov, Items=items, ItemCount=len(items), ItemsPassed=sum(1 for i in items if i.get('Passed') is True),
                  Outputs=outputs, OutputCount=len(outputs), OutputBytes=sum(r['Bytes'] for r in outputs))
    write_json(folder / 'provenance.json', merged, overwrite=True)
    return merged


class Refused(Exception):
    """The game was started: the stage stops and goes on later."""


def set_aside(target, folder):
    n = 1
    while (target / f'{folder.name}.incomplete-{n}').exists():
        n += 1
    aside = target / f'{folder.name}.incomplete-{n}'
    folder.rename(aside)
    return aside.name


def run_job(target, job, timeout_minutes, refusal_retries, run_job_path=None):
    """One planned job in its own folder. Several of these run at once (side_by_side). Returns (exit code, output lines, refused)."""
    folder = target / job.stem
    if folder.exists():
        log('preserved failed or interrupted output in', set_aside(target, folder))
    actual_job = run_job_path or job
    for attempt in range(refusal_retries + 1):
        started = time.time()
        try:
            code, lines = run_native(AGENT_EXPORT, [actual_job, folder, folder.parent.resolve()], timeout_minutes)
        except Stopped as stop:
            if 'memory' not in str(stop) or attempt >= min(refusal_retries, 3):
                raise
            if folder.exists():
                set_aside(target, folder)
            log(f'{job.stem}: {stop} Trying again.')  # the guard waits for free memory before it starts
            continue
        tail = [l for l in lines if l.startswith('items ') or l.startswith('FAIL') or 'REFUSED' in l or 'TIMEOUT' in l][-12:]
        log(f'{job.stem}: exit {code} in {time.time() - started:.0f} s', *tail[-3:])
        if non_retryable_refusal(code, lines) is not None:
            return code, lines, False
        refused = is_game_refusal(code, lines)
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
    return code, lines, refused


def export(out, only=None, max_jobs=None, timeout_minutes=90, refusal_retries=6):
    out = Path(out)
    jobs = sorted((out / 'plan' / 'jobs').glob('*.json'))
    if only:
        jobs = [j for j in jobs if any(j.stem.startswith(o) for o in only)]
    target = out / 'export'
    target.mkdir(exist_ok=True)
    if target.resolve().parent != out.resolve():
        raise ValueError(f'export attempts are outside their output folder: {target}')
    status_path = target / 'export-status.json'
    status = read_json(status_path) if status_path.exists() else {}
    prefix = '-'.join(jobs[0].stem.split('-')[:2]) + '-' if jobs else ''
    passed = index_exports(out, prefix)['passed']
    cache_root, build_key = _shared_cache_dir()
    verified_blobs = set()
    partial_cache = {}
    job_docs = {}
    todo = []
    cache_hits = 0
    for job in jobs:
        prov = read_provenance(target / job.stem)
        if completed(prov):
            status[job.stem] = dict(exit=prov.get('ExitCode'), passed=prov.get('ItemsPassed'), items=prov.get('ItemCount'),
                                    seconds=prov.get('Seconds'), bytes=prov.get('OutputBytes'))
            continue
        job_doc = read_json(job)
        job_items = job_doc.get('items') or []
        job_docs[job.stem] = (job_doc, job_items)
        if all(i['path'] in passed for i in job_items):
            status[job.stem] = dict(skipped='every item already exported by successful jobs')
            continue
        if cache_root and job_items:
            cached_entries, miss_items = [], []
            for item in job_items:
                hit = _lookup_cached_item(cache_root, build_key, item, verified_blobs)
                if hit is not None:
                    cached_entries.append(hit)
                else:
                    miss_items.append(item)
            if not miss_items and len(cached_entries) == len(job_items):
                try:
                    cprov = _materialize_cached_job(cache_root, build_key, job, target / job.stem, cached_entries)
                    if completed(cprov):
                        status[job.stem] = dict(exit=0, passed=cprov['ItemsPassed'], items=cprov['ItemCount'],
                                                seconds=0.0, bytes=cprov['OutputBytes'], cached=True)
                        cache_hits += 1
                        log(f'{job.stem}: shared cache hit ({len(job_items)} items)')
                        continue
                except OSError:
                    pass
            elif cached_entries:
                partial_cache[job.stem] = (cached_entries, miss_items)
        todo.append(job)
    if cache_hits:
        log(f'export: materialized {cache_hits} job(s) from shared cache')
    finished = len(jobs) - len(todo)
    if max_jobs is not None:
        todo = todo[:max_jobs]

    def show():
        progress(f'Exporting part {min(finished + 1, len(jobs))} of {len(jobs)}')

    temp_jobs = {}

    def work(job):
        run_path = None
        if job.stem in partial_cache:
            _, miss_items = partial_cache[job.stem]
            job_doc, _ = job_docs[job.stem]
            subset_path = target / f'.cache-miss-{job.stem}.json'
            _write_json_atomic_unique(subset_path, dict(job_doc, items=miss_items))
            temp_jobs[job.stem] = subset_path
            run_path = subset_path
        return run_job(target, job, timeout_minutes, refusal_retries, run_job_path=run_path)

    def ended(job, result):
        nonlocal finished
        subset_path = temp_jobs.pop(job.stem, None)
        if subset_path is not None:
            try:
                subset_path.unlink(missing_ok=True)
            except OSError:
                pass
        code, lines, refused = result
        fatal_refusal = non_retryable_refusal(code, lines)
        if fatal_refusal is not None:
            status[job.stem] = dict(exit=code, error=fatal_refusal, tail=lines[-20:])
            write_json(status_path, status, overwrite=True)
            raise SystemExit(f'export failed at {job.stem} (exit {code}): {fatal_refusal}')
        if refused:
            raise Refused
        folder = target / job.stem
        prov = read_provenance(folder)
        if code == 0 and completed(prov) and cache_root:
            _, all_items = job_docs.get(job.stem, (None, read_json(job).get('items') or []))
            if job.stem in partial_cache:
                cached_entries, miss_items = partial_cache[job.stem]
                _populate_shared_cache(cache_root, build_key, miss_items, folder, prov)
                try:
                    prov = _merge_cached_into_job(cache_root, folder, prov, cached_entries)
                except OSError as err:
                    raise SystemExit(f'export failed merging cached items for {job.stem}: {err}')
            else:
                _populate_shared_cache(cache_root, build_key, all_items, folder, prov)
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
        finished += 1
        show()

    def work_batch(batch_idx_and_jobs):
        batch_idx, batch_jobs = batch_idx_and_jobs
        entries = []
        for job in batch_jobs:
            folder = target / job.stem
            if folder.exists():
                log('preserved failed or interrupted output in', set_aside(target, folder))
            run_path = None
            if job.stem in partial_cache:
                _, miss_items = partial_cache[job.stem]
                job_doc, _ = job_docs[job.stem]
                subset_path = target / f'.cache-miss-{job.stem}.json'
                _write_json_atomic_unique(subset_path, dict(job_doc, items=miss_items))
                temp_jobs[job.stem] = subset_path
                run_path = subset_path
            entries.append(dict(job=plain_path(run_path or job), out=plain_path(folder)))
        batch_path = target / f'.batch-{batch_idx}-{os.getpid()}.json'
        _write_json_atomic_unique(batch_path, dict(schema='mvm-exporter-batch/1', jobs=entries))
        started = time.time()
        try:
            code, lines = run_native(AGENT_EXPORT, ['--batch', batch_path, target.resolve()], timeout_minutes)
        finally:
            try:
                batch_path.unlink(missing_ok=True)
            except OSError:
                pass
        log(f'batch-{batch_idx} ({len(batch_jobs)} jobs): exit {code} in {time.time() - started:.0f} s')
        refused = is_game_refusal(code, lines) and valorant_running()
        return code, lines, refused

    def ended_batch(batch_idx_and_jobs, result):
        _, batch_jobs = batch_idx_and_jobs
        code, lines, refused = result
        for job in batch_jobs:
            folder = target / job.stem
            prov = read_provenance(folder)
            job_code = prov.get('ExitCode', code) if prov else code
            ended(job, (job_code, lines, refused and not completed(prov)))

    refused = False
    if todo:
        show()
        use_batch = (len(todo) >= 4 and run_native is mk_common.run_native and os.name == 'nt'
                     and os.environ.get('MVM_MAP_BATCH_OFF') != '1' and os.environ.get('MVM_USE_PS_GUARD') != '1')
        try:
            if use_batch:
                n_batches = min(mk_common.AT_ONCE, max(1, (len(todo) + 3) // 4))
                buckets = [[] for _ in range(n_batches)]
                for idx, job in enumerate(todo):
                    buckets[idx % n_batches].append(job)
                batches = [(i + 1, b) for i, b in enumerate(buckets) if b]
                side_by_side(batches, work_batch, ended_batch)
            else:
                side_by_side(todo, work, ended)
        except Refused:
            log('a VALORANT process is running; stopping the export stage (resume later)')
            refused = True
        finally:
            for subset_path in temp_jobs.values():
                try:
                    subset_path.unlink(missing_ok=True)
                except OSError:
                    pass
    write_json(status_path, status, overwrite=True)
    index = index_exports(out, prefix)
    pending = [j.stem for j in jobs if j.stem not in index['jobs']
               and not all(i['path'] in index['passed'] for i in read_json(j)['items'])]
    log(f'export: {len(jobs) - len(pending)}/{len(jobs)} jobs succeeded or are covered')
    return not pending and not refused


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
