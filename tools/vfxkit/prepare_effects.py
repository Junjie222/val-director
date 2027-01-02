"""Ability effects of the installed game in one run: every ability class and effect container of the agents asked for.

  prepare_effects.py --out <work folder> --pack <new pack folder> --build-scan <build-scan.json> [--agents Smonk,Hunter | --wanted <list.json>]

One listing of the installed packages; then uncached class exports (shared _Common + agents) run in single-mount batches
(EffectAssetExport --batch, chunked to stay comfortably below the guard memory limit), clip plans run in parallel across CPU cores,
uncached clip exports run in single-mount batches, and bundle staging runs in parallel across CPU cores. Classes come from the installed
game's own package list, never from a replay, so no bundle holds recorded data. effects-manifest.json (mvm-effects-set-1) names the game
version, every bundle with its hash, every file, and what was left out and why.

The run goes on where it was stopped: a finished agent stays, an unfinished part is renamed to <name>.incomplete-<n> and made again.
What another version of this tool made is not reused: after new scripts the bundles are put together again from the exports that still
fit, after a new exporter the exports are made again too.
An agent whose animations could not be exported is made without them, says so in left_out and is tried once more at the end of the run;
it does not count as finished, so a later run tries it again too.
Exit 75: something outside the run was in the way (the game was started, too little memory), the same command goes on later. An agent
that cannot be read is left out and named; without any agent there is no pack. Without --agents every agent of the game is made.
--wanted names what one match still lacks (mvm-effects-wanted-1): its agents, and _Common only when no set here has it. The set then says what it was
asked for ("asked") and stands beside the sets of other matches; the app takes each agent from the newest set that holds it.

Reads the map kit's environment variables (MVM_PAKS, MVM_USMAP, MVM_BUNDLE, MVM_RUN_LOCKED, MVM_TASK5) and MVM_ANIMATION_EXPORT (for the
listing) and MVM_EFFECT_EXPORT (without it: the exporter beside these scripts in a copy of the map tools). It does not launch the game, use the network or write inside the installation. The pack is game-derived
data for this PC only."""
import argparse, hashlib, json, os, re, shutil, sys, time
from concurrent.futures import ThreadPoolExecutor, as_completed
from pathlib import Path

HERE = Path(__file__).resolve().parent
for kit in ('vfxkit', 'agentkit', 'mapkit'): sys.path.insert(0, str(HERE.parent / kit))
import gun_effects  # noqa: E402
import mk_common  # noqa: E402
from mk_common import PersistentNativeServer, Stopped, is_game_refusal, log, long_path, plain_path, progress, read_json, sha256, write_json  # noqa: E402
from prepare_characters import AGENT, MEMORY_TRIES, Run, game_version, last_words, link, move_aside, tool  # noqa: E402

SCHEMA, WANTED, JOB, BATCH_SCHEMA, CHARACTERS = 'mvm-effects-set-1', 'mvm-effects-wanted-1', 'effect-export-job/1', 'mvm-exporter-batch/1', 'ShooterGame/Content/Characters/'
KIT = 3  # the same number as EffectSets.Kit in the app; raise both when older sets have to be made again
CLASSES_BATCH_CHUNK = 5  # agents per single-mount EffectAssetExport --batch call (keeps RSS comfortably under 1.25 GiB)
CLIPS_BATCH_CHUNK = 6
STAGE_WORKERS = max(1, min(os.cpu_count() or 1, 10))
# Not part of an ability in a match: other platforms, menus, the agent's own body class and its body and arms (made with the characters).
# What an effect, a material or a mesh draws with is read all the same.
EXCLUDE = [r'/Console/', r'_Console\.uasset$', r'/CharSelect/', r'/(PS_)?AgentSelect/', r'/FXC_CharacterSelect_', r'/UI(Assets)?/', r'/LiveNarrative/', r'/NPE/', r'_(PC|PCharacter)\.uasset$', r'/Characters/\w+/S0/[13]P/Models/[^/]*_S0_(\w+_)?Skelmesh\.uasset$', r'/_Core/[13]P/Models/[^/]*_Skelmesh\.uasset$']
# The packages outside the agents' folders that gun_effects.py looks for.
LISTED = [CHARACTERS, gun_effects.GUNS, *(f'ShooterGame/Content/{folder}/' for folder in ('Environment/PhysicalMaterials', 'Equippables/Bomb', 'GameModes/Bomb', 'GameObjects/CollectibleOrbs', 'Blueprints/Environment', 'Gear'))]
FOE = re.compile(r'_FOE(?=(_VFX)?\.uasset$)', re.I)  # the enemy-coloured twin of an effect; scripts choose it, so no exported property names it
SKELETONS = [CHARACTERS + '_Core/1P/Models/FP_Core_Skeleton.uasset', CHARACTERS + '_Core/3P/Models/Core_Skeleton.uasset']
SUPPLEMENT = 'ability-3p/supplement.json'  # held poses, casts and held models as others see them; the app reads the list ability_supplements
COMMON = '_Common'  # what belongs to no agent; the app loads a bundle whose name starts with _ for every match
PARTS = {'muzzle': 'muzzle/native-muzzle-profiles.json', 'muzzle_materials': 'muzzle/materials-manifest.json', 'hits': 'hits/native-vfx.json', 'impacts': 'impacts/world-impacts.json'}


def agent_codes(paths): return sorted({match.group(1) for match in map(AGENT.match, paths) if match})


def chosen(codes, wanted):
    """The agents to make, in the order asked for, and the names the installed game does not have."""
    if not wanted: return codes, []
    known = {code.lower(): code for code in codes}; names = list(dict.fromkeys(name.strip() for name in wanted.split(',') if name.strip()))
    return list(dict.fromkeys(known[n.lower()] for n in names if n.lower() in known)), [n for n in names if n.lower() not in known]


def read_wanted(path):
    """The agents of a list, each once; the names become part of a game path, so anything else is refused."""
    try: row = json.loads(Path(path).read_text(encoding='utf-8-sig'))
    except (OSError, ValueError) as error: raise SystemExit(f'The list of wanted abilities cannot be read: {plain_path(error)}')
    names = row.get('agents') if isinstance(row, dict) and row.get('schema') == WANTED else None
    if not isinstance(names, list) or not 0 < len(names) <= 100 or not all(isinstance(name, str) and re.fullmatch(r'[A-Za-z0-9_]{1,64}', name) for name in names): raise SystemExit('The list of wanted abilities has an unknown format.')
    return list(dict.fromkeys(names))


def listing_job(): return {'schema': 'animation-listing-job/1', 'prefixes': LISTED}


def enemy_coloured(code, paths):
    """The agent's packages that are the enemy's colour of another one."""
    known = {path.lower() for path in paths}; return [path for path in paths if path.startswith(f'{CHARACTERS}{code}/') and FOE.search(path) and FOE.sub('', path).lower() in known and not any(re.search(rule, path) for rule in EXCLUDE)]


def classes_job(code, paths=()): return {'schema': JOB, 'folders': [f'{CHARACTERS}{code}/'], 'exclude': EXCLUDE, 'roots': sorted({*SKELETONS, *enemy_coloured(code, paths)}), 'follow': True}


def common_job(paths): return {'schema': JOB, 'folders': gun_effects.FOLDERS, 'exclude': gun_effects.EXCLUDE, 'roots': sorted({*gun_effects.roots(paths), *SKELETONS}), 'follow': True}


def scripts():
    """The version of the scripts that put a bundle together."""
    return hashlib.sha256(b''.join(path.name.encode() + path.read_bytes() for path in sorted(HERE.glob('*.py')) if not path.name.startswith('test_'))).hexdigest()


def current(mark, stamp): return mark.is_file() and mark.read_text(encoding='ascii') == stamp


def exporter_stamp(effect):
    exe = Path(effect)
    program = next((p for p in (exe.with_suffix('.dll'), exe) if p.is_file()), None)
    return sha256(program) if program else ''


def prepare_slot(run, document, folder, stamp):
    """Invalidates stale export if job or exporter changed; returns job_path if export is needed, else None (already finished)."""
    job, mark = folder.with_name(folder.name + '.job.json'), folder.with_name(folder.name + '.exporter')
    if job.is_file() and (read_json(job) != document or not current(mark, stamp)):
        move_aside(folder)
        job.unlink()
    if not (folder / 'finished').is_file():
        (folder.parent / 'finished').unlink(missing_ok=True)
    mark.parent.mkdir(parents=True, exist_ok=True)
    mark.write_text(stamp, encoding='ascii')
    if (folder / 'finished').is_file():
        return None
    return run.job(job, document)


def export(run, effect, document, folder, minutes):
    """An export of this job by this exporter; one of another job or another exporter is set aside, and what was built from it
    is no longer finished. None, or what the tool said."""
    job_path = prepare_slot(run, document, folder, exporter_stamp(effect))
    if job_path is None: return None
    return run.export(effect, job_path, folder, minutes)


def _export_results_ok(folder):
    results_file = folder / 'export-results.json'
    if not results_file.is_file(): return False, None
    try:
        doc = read_json(results_file)
    except (OSError, ValueError):
        return False, None
    if isinstance(doc, dict) and not doc.get('Failed') and doc.get('ContainersUnchanged') is not False:
        return True, None
    return False, (doc.get('Fatal') if isinstance(doc, dict) else None)


def _harvest_chunk_results(chunk, batch_path):
    """Checks which jobs in chunk already finished on disk and collects per-job errors from <batch>.results.json if present."""
    by_out = {}
    results_path = Path(str(batch_path) + '.results.json')
    if results_path.is_file():
        try:
            doc = read_json(results_path)
            for row in doc.get('jobs', []):
                if isinstance(row, dict) and row.get('out'):
                    by_out[os.path.normcase(plain_path(row['out']))] = row
        except (OSError, ValueError):
            pass
    succeeded, failed_reasons, remaining = [], {}, []
    for item in chunk:
        key, job_path, folder = item
        ok, fatal = _export_results_ok(folder)
        if ok:
            (folder / 'finished').write_text('', encoding='ascii')
            succeeded.append(item)
            continue
        row = by_out.get(os.path.normcase(plain_path(folder)))
        if row is not None and row.get('error'):
            failed_reasons[key] = str(row['error'])
        elif fatal:
            failed_reasons[key] = str(fatal)
        remaining.append(item)
    return succeeded, failed_reasons, remaining


def _run_batch_chunk(run, effect, chunk, minutes, phase, seq, on_done):
    """Runs 1..N uncached jobs, using --batch when len(chunk) >= 2. Preserves partial progress on memory/RSS abort and splits down if needed."""
    errors = {}
    if not chunk: return errors
    if len(chunk) == 1:
        key, job_path, folder = chunk[0]
        problem = run.export(effect, job_path, folder, minutes)
        errors[key] = problem
        if on_done: on_done(key, problem)
        return errors

    pending = list(chunk)
    attempt = 0
    while pending:
        if len(pending) == 1:
            key, job_path, folder = pending[0]
            problem = run.export(effect, job_path, folder, minutes)
            errors[key] = problem
            if on_done: on_done(key, problem)
            return errors

        for _, _, folder in pending:
            move_aside(folder)
        batch_dir = run.out / 'batches'
        batch_dir.mkdir(parents=True, exist_ok=True)
        batch_path = batch_dir / f'{phase}-{seq}-{attempt}-{os.getpid()}.json'
        write_json(batch_path, {
            'schema': BATCH_SCHEMA,
            'jobs': [{'job': plain_path(job_path), 'out': plain_path(folder)} for _, job_path, folder in pending]
        }, overwrite=True)
        attempt += 1

        try:
            code, lines = run.native(effect, ['--batch', batch_path, run.out], minutes)
        except Stopped as stop:
            succeeded, _, remaining = _harvest_chunk_results(pending, batch_path)
            for key, _, _ in succeeded:
                errors[key] = None
                if on_done: on_done(key, None)
            if 'memory' not in str(stop) or attempt >= MEMORY_TRIES or not remaining:
                raise
            time.sleep(20)
            if len(remaining) > 1:
                mid = len(remaining) // 2
                errors.update(_run_batch_chunk(run, effect, remaining[:mid], minutes, phase, f'{seq}a', on_done))
                errors.update(_run_batch_chunk(run, effect, remaining[mid:], minutes, phase, f'{seq}b', on_done))
                return errors
            pending = remaining
            continue

        succeeded, failed_reasons, remaining = _harvest_chunk_results(pending, batch_path)
        for key, _, _ in succeeded:
            errors[key] = None
            if on_done: on_done(key, None)

        if is_game_refusal(code, lines):
            raise Stopped('VALORANT is running. Close the game first.')

        rss_killed = code == 97 and any('own process RSS limit' in line for line in lines)
        if rss_killed and remaining:
            if len(remaining) > 1:
                mid = len(remaining) // 2
                errors.update(_run_batch_chunk(run, effect, remaining[:mid], minutes, phase, f'{seq}r1', on_done))
                errors.update(_run_batch_chunk(run, effect, remaining[mid:], minutes, phase, f'{seq}r2', on_done))
                return errors
            # Single item hit RSS limit: report its failure cleanly instead of looping forever.
            key = remaining[0][0]
            msg = last_words(lines, run.out)
            errors[key] = msg
            if on_done: on_done(key, msg)
            return errors

        fallback = last_words(lines, run.out)
        for key, _, _ in remaining:
            err = failed_reasons.get(key) or fallback
            errors[key] = err
            if on_done: on_done(key, err)
        return errors
    return errors


def export_batch(run, effect, items, minutes, chunk_size, phase, on_done=None):
    """Exports a list of (key, job_path, folder) in single-mount chunks of up to chunk_size."""
    errors = {}
    for idx in range(0, len(items), chunk_size):
        chunk = items[idx:idx + chunk_size]
        errors.update(_run_batch_chunk(run, effect, chunk, minutes, phase, idx // chunk_size, on_done))
    return errors


def _server_listing(server, run, prefixes, folder):
    """Produces out/listing/listing.json through the already-mounted EffectAssetExport --server process."""
    if (folder / 'finished').is_file():
        return
    last_lines = []
    for attempt in range(MEMORY_TRIES):
        move_aside(folder)
        try:
            code, lines = server.request({'cmd': 'listing', 'prefixes': list(prefixes), 'out': plain_path(folder)}, timeout_minutes=15)
        except Stopped as stop:
            if 'memory' not in str(stop) or attempt >= MEMORY_TRIES - 1:
                raise
            server.close()
            time.sleep(20)
            continue
        last_lines = lines
        if is_game_refusal(code, lines):
            raise Stopped('VALORANT is running. Close the game first.')
        if code == 0 and (folder / 'listing.json').is_file():
            (folder / 'finished').write_text('', encoding='ascii')
            return
        if code in (97, 98) and attempt < MEMORY_TRIES - 1:
            server.close()
            continue
        break
    raise SystemExit(f'The game files could not be listed: {last_words(last_lines, run.out)}')


def _export_via_server(server, run, items, minutes, on_done=None):
    """Exports each uncached (key, job_path, folder) sequentially through one live EffectAssetExport --server,
    firing on_done(key, problem) right after each single agent finishes so live progress advances smoothly.
    Restarts the server cleanly if RSS limit (exit 97) or pipe loss (exit 98) occurs."""
    errors = {}
    for key, job_path, folder in items:
        problem = None
        for attempt in range(MEMORY_TRIES):
            move_aside(folder)
            try:
                code, lines = server.request({'job': plain_path(job_path), 'out': plain_path(folder)}, timeout_minutes=minutes)
            except Stopped as stop:
                ok, _ = _export_results_ok(folder)
                if ok:
                    (folder / 'finished').write_text('', encoding='ascii')
                    problem = None
                    break
                if 'memory' not in str(stop) or attempt >= MEMORY_TRIES - 1:
                    raise
                server.close()
                time.sleep(20)
                continue

            if is_game_refusal(code, lines):
                raise Stopped('VALORANT is running. Close the game first.')

            ok, fatal = _export_results_ok(folder)
            if code == 0 and ok:
                (folder / 'finished').write_text('', encoding='ascii')
                problem = None
                break

            if code in (97, 98):
                server.close()
                rss_killed = code == 97 and any('own process RSS limit' in line for line in lines)
                # Restart once cleanly on a fresh server when accumulated RSS hit the guard limit or pipe closed.
                if attempt == 0:
                    continue
                if not rss_killed and attempt < MEMORY_TRIES - 1:
                    time.sleep(20)
                    continue

            problem = fatal or last_words(lines, run.out)
            break

        errors[key] = problem
        if on_done:
            on_done(key, problem)
    return errors


def common(run, version, effect):
    """Exports and builds what belongs to no agent; returns None, or why it could not be made."""
    folder = run.out / 'shared' / COMMON; stamp = scripts()
    if problem := export(run, effect, common_job(read_json(run.out / 'listing' / 'listing.json')['Paths']), folder / 'classes', 90): return problem
    if current(folder / 'finished', stamp): return None
    move_aside(folder / 'bundle')
    code, said = run.script(HERE / 'build_effects.py', ['common', folder / 'classes', folder / 'bundle', version, run.out])
    if code != 0: return said
    log(said); (folder / 'finished').write_text(stamp, encoding='ascii'); return None


def agent(run, code, version, effect):
    """Exports and builds one agent; returns (None, or why it could not be made; None, or why it was made without its animations)."""
    folder = run.out / 'agents' / code; listing = run.out / 'listing' / 'listing.json'; stamp = scripts()
    if problem := export(run, effect, classes_job(code, read_json(listing)['Paths']), folder / 'classes', 90): return problem, None
    if current(folder / 'finished', stamp): return None, None
    plan = folder / 'clips.plan.json'; plan.unlink(missing_ok=True)
    code_, said = run.script(HERE / 'build_effects.py', ['plan', code, folder / 'classes', listing, plan])
    if code_ != 0: return said, None
    clips, still = '-', None
    if read_json(plan)['roots']:
        still = export(run, effect, read_json(plan), folder / 'clips', 60)
        if still: log(f'agent {code}: its animations are left out: {still}')
        else: clips = folder / 'clips'
    move_aside(folder / 'bundle')
    code_, said = run.script(HERE / 'build_effects.py', ['stage', code, folder / 'classes', clips, listing, folder / 'bundle', version, run.out, *([still[:300]] if still else [])])
    if code_ != 0: return said, None
    log(said)
    if not still: (folder / 'finished').write_text(stamp, encoding='ascii')
    return None, still


def _parallel_map(items, worker, on_done=None, max_workers=STAGE_WORKERS):
    """Runs worker(item) in parallel across CPU cores when len(items) > 1; calls on_done(item, result) on the calling thread."""
    results = {}
    if not items: return results
    if len(items) == 1 or max_workers <= 1:
        for item in items:
            res = worker(item)
            results[item] = res
            if on_done: on_done(item, res)
        return results
    with ThreadPoolExecutor(max_workers=min(max_workers, len(items))) as pool:
        futures = {pool.submit(worker, item): item for item in items}
        for future in as_completed(futures):
            item = futures[future]
            res = future.result()
            results[item] = res
            if on_done: on_done(item, res)
    return results


def prepare(run, pack, version, animation, effect, wanted=None, asked=None):
    out = run.out; shared = asked is None or COMMON in asked
    if asked is not None: wanted = ','.join(name for name in asked if name != COMMON)
    use_server = run.native is mk_common.run_native and os.name == 'nt' and os.environ.get('MVM_USE_PS_GUARD') != '1'
    server = PersistentNativeServer(effect, run.out) if use_server else None
    try:
        progress('Listing the abilities of the installed game')
        listing_job_path = run.job(out / 'listing.job.json', listing_job())
        if server is not None:
            _server_listing(server, run, LISTED, out / 'listing')
        else:
            run.need(animation, listing_job_path, out / 'listing', 'The game files could not be listed')
        listing = out / 'listing' / 'listing.json'
        paths = read_json(listing)['Paths']
        codes, unknown = chosen(agent_codes(paths), wanted) if wanted or asked is None else ([], []); left = [{'agent': name, 'class': None, 'reason': 'The installed game has no agent of this name'} for name in unknown]
        if not codes and not (asked and shared): raise SystemExit('The installed game holds no agent this tool knows how to read.')
        done = []
        stamp = scripts()
        exp_stamp = exporter_stamp(effect)

        def folder_of(code): return out / ('shared' if code == COMMON else 'agents') / code

        def pass_over(batch_codes, what, tag):
            """Single-mount pipelined export/plan/clips/stage in server mode; batched fallback when server is disabled."""
            started = time.monotonic()
            total = len(batch_codes)
            if not total: return []
            again = []
            progress(f'{what}, part 1 of {total}')

            def plan_one(code):
                folder = folder_of(code)
                plan = folder / 'clips.plan.json'; plan.unlink(missing_ok=True)
                code_, said = run.script(HERE / 'build_effects.py', ['plan', code, folder / 'classes', listing, plan])
                if code_ != 0: return said, None
                return None, read_json(plan)

            def stage_one(code, clips, still):
                t0 = time.monotonic()
                folder = folder_of(code)
                if code == COMMON:
                    code_, said = run.script(HERE / 'build_effects.py', ['common', folder / 'classes', folder / 'bundle', version, run.out])
                    if code_ != 0: return said, None, time.monotonic() - t0
                    log(said); (folder / 'finished').write_text(stamp, encoding='ascii')
                    return None, None, time.monotonic() - t0
                code_, said = run.script(HERE / 'build_effects.py', ['stage', code, folder / 'classes', clips, listing, folder / 'bundle', version, run.out, *([still[:300]] if still else [])])
                if code_ != 0: return said, None, time.monotonic() - t0
                log(said)
                if not still: (folder / 'finished').write_text(stamp, encoding='ascii')
                return None, still, time.monotonic() - t0

            if server is not None:
                # Pipelined server mode: overlap Python clip-planning and bundle-staging with EffectAssetExport --server!
                plan_futures = {}
                stage_futures = {}
                done_progress = 0

                def finish_planned(code, plan_err, plan_doc, pool):
                    if plan_err:
                        left.append({'agent': code, 'class': None, 'reason': plan_err}); log(f'{code} left out: {plan_err}')
                        return
                    clips_folder = '-'
                    still = None
                    if plan_doc['roots']:
                        folder = folder_of(code) / 'clips'
                        job_path = prepare_slot(run, plan_doc, folder, exp_stamp)
                        if job_path is not None:
                            clip_errs = _export_via_server(server, run, [(code, job_path, folder)], 60)
                            still = clip_errs.get(code)
                            if still:
                                log(f'agent {code}: its animations are left out: {still}')
                            else:
                                clips_folder = folder
                        else:
                            clips_folder = folder
                    move_aside(folder_of(code) / 'bundle')
                    stage_futures[pool.submit(stage_one, code, clips_folder, still)] = code

                with ThreadPoolExecutor(max_workers=2) as pool:
                    for code in batch_codes:
                        doc = common_job(paths) if code == COMMON else classes_job(code, paths)
                        job_path = prepare_slot(run, doc, folder_of(code) / 'classes', exp_stamp)
                        problem = None
                        if job_path is not None:
                            problem = _export_via_server(server, run, [(code, job_path, folder_of(code) / 'classes')], 90).get(code)
                        done_progress += 1
                        progress(f'{what}, part {min(done_progress + 1, total)} of {total}')
                        if problem:
                            left.append({'agent': code, 'class': None, 'reason': problem}); log(f'{code} left out: {problem}')
                        elif current(folder_of(code) / 'finished', stamp):
                            done.append(code); log(f'{code}: cached')
                        elif code == COMMON:
                            move_aside(folder_of(code) / 'bundle')
                            stage_futures[pool.submit(stage_one, COMMON, '-', None)] = COMMON
                        else:
                            plan_futures[pool.submit(plan_one, code)] = code

                        # Opportunistically drain any finished plans immediately so staging runs while remaining classes export!
                        for pf in [f for f in list(plan_futures) if f.done()]:
                            p_code = plan_futures.pop(pf)
                            p_err, p_doc = pf.result()
                            finish_planned(p_code, p_err, p_doc, pool)

                    for pf in as_completed(list(plan_futures)):
                        p_code = plan_futures.pop(pf)
                        p_err, p_doc = pf.result()
                        finish_planned(p_code, p_err, p_doc, pool)

                    for sf in as_completed(list(stage_futures)):
                        s_code = stage_futures[sf]
                        problem, still, seconds = sf.result()
                        if problem: left.append({'agent': s_code, 'class': None, 'reason': problem}); log(f'{s_code} left out: {problem}')
                        else: done.append(s_code); log(f'{s_code}: {seconds:.0f} s')
                        if still: again.append(s_code)

                log(f'{what}: {len(batch_codes)} part(s) in {time.monotonic() - started:.1f} s')
                return again

            # 1) Prepare & export all uncached classes (_Common + agents).
            classes_todo = []
            for code in batch_codes:
                doc = common_job(paths) if code == COMMON else classes_job(code, paths)
                job_path = prepare_slot(run, doc, folder_of(code) / 'classes', exp_stamp)
                if job_path is not None:
                    classes_todo.append((code, job_path, folder_of(code) / 'classes'))

            classes_done = total - len(classes_todo)
            def on_classes_done(code, problem):
                nonlocal classes_done
                classes_done += 1
                progress(f'{what}, part {min(classes_done + 1, total)} of {total}')
            classes_errors = export_batch(run, effect, classes_todo, 90, CLASSES_BATCH_CHUNK, f'{tag}-classes', on_classes_done)

            # Separate failed vs ready vs already-completely-finished targets.
            to_build = []
            for code in batch_codes:
                if problem := classes_errors.get(code):
                    left.append({'agent': code, 'class': None, 'reason': problem}); log(f'{code} left out: {problem}')
                elif current(folder_of(code) / 'finished', stamp):
                    done.append(code); log(f'{code}: cached')
                else:
                    to_build.append(code)

            if not to_build:
                return again

            # 2) Plan clips in parallel for all agents that need building.
            agent_to_plan = [code for code in to_build if code != COMMON]
            plan_results = _parallel_map(agent_to_plan, plan_one)

            # 3) Prepare & export all uncached clips for agents whose plans have roots.
            clips_todo = []
            clips_folder_for = {}  # code -> folder or '-'
            plan_errors = {}
            for code in agent_to_plan:
                plan_err, plan_doc = plan_results[code]
                if plan_err:
                    plan_errors[code] = plan_err
                    continue
                if plan_doc['roots']:
                    folder = folder_of(code) / 'clips'
                    job_path = prepare_slot(run, plan_doc, folder, exp_stamp)
                    if job_path is not None:
                        clips_todo.append((code, job_path, folder))
                    else:
                        clips_folder_for[code] = folder
                else:
                    clips_folder_for[code] = '-'

            clips_done = 0
            def on_clips_done(code, problem):
                nonlocal clips_done
                clips_done += 1
                if clips_todo:
                    progress(f'{what}, animations {min(clips_done, len(clips_todo))} of {len(clips_todo)}')
            clips_errors = export_batch(run, effect, clips_todo, 60, CLIPS_BATCH_CHUNK, f'{tag}-clips', on_clips_done)

            # 4) Stage bundles in parallel across CPU cores. Move old bundle dirs aside first so held(work) never sees a moving dir.
            stage_items = []
            still_by_code = {}
            for code in to_build:
                if code in plan_errors:
                    left.append({'agent': code, 'class': None, 'reason': plan_errors[code]}); log(f'{code} left out: {plan_errors[code]}')
                    continue
                if code != COMMON:
                    still = clips_errors.get(code)
                    if still:
                        log(f'agent {code}: its animations are left out: {still}')
                        clips_folder_for[code] = '-'
                        still_by_code[code] = still
                    elif code not in clips_folder_for:
                        clips_folder_for[code] = folder_of(code) / 'clips'
                move_aside(folder_of(code) / 'bundle')
                stage_items.append(code)

            staged_count = total - len(stage_items)
            def on_staged(code, result):
                nonlocal staged_count
                problem, still, seconds = result
                if problem: left.append({'agent': code, 'class': None, 'reason': problem}); log(f'{code} left out: {problem}')
                else: done.append(code); log(f'{code}: {seconds:.0f} s')
                if still: again.append(code)
                staged_count += 1
                progress(f'{what}, part {min(staged_count + 1, total)} of {total}')
            _parallel_map(stage_items, lambda code: stage_one(code, clips_folder_for.get(code, '-'), still_by_code.get(code)), on_staged)
            log(f'{what}: {len(batch_codes)} part(s) in {time.monotonic() - started:.1f} s')
            return again

        if again := pass_over([*([COMMON] if shared else []), *codes], 'Preparing the abilities', 'pass1'):
            for code in again: done.remove(code)
            pass_over(again, 'Trying the ability animations again', 'retry')
    finally:
        if server is not None:
            server.close()
    order = [*codes, COMMON]; done.sort(key=order.index); left.sort(key=lambda row: order.index(row['agent']) if row['agent'] in order else -1)
    if not done or codes and done == [COMMON]: raise SystemExit('No agent could be made: ' + next(row['reason'] for row in left if row['agent'] in codes or not codes))

    progress('Putting the ability effects together')
    move_aside(pack); pack.mkdir(parents=True); rows = []
    pairs = [(code, out / ('shared' if code == COMMON else 'agents') / code) for code in done]
    if len(pairs) > 1:
        with ThreadPoolExecutor(max_workers=min(STAGE_WORKERS, len(pairs))) as pool:
            list(pool.map(lambda pair: shutil.copytree(pair[1] / 'bundle', pack / pair[0], copy_function=link), pairs))
    else:
        for code, folder in pairs:
            shutil.copytree(folder / 'bundle', pack / code, copy_function=link)
    for code, folder in pairs:
        report = read_json(folder / 'bundle.report.json')
        row = {'code': code, 'manifest': f'{code}/native-vfx.json', **report['native-vfx.json'], 'files_manifest_sha256': sha256(pack / code / 'manifest.json'), 'classes_in_game': report['classes_in_game'], 'classes_exported': report['classes_exported'], 'total_bytes': report['bytes']}
        rows.append({**row, 'guns': report['counts']['guns'], **{name: f'{code}/{path}' for name, path in PARTS.items() if (pack / code / path).is_file()}} if code == COMMON else {**row, 'first_person': len(report['first_person']), 'third_person': report['third_person'], 'creatures': len(report['creatures'])})
        left += [{'agent': code, 'class': row['class'], 'reason': row['reason'] + (f" ({row['particle'].rsplit('/', 1)[-1]})" if row.get('particle') else '')} for row in report['left_out']]
    pack_paths = [path for path in sorted(pack.rglob('*')) if path.is_file()]
    def _pack_entry(path): return {'path': path.relative_to(pack).as_posix(), 'bytes': path.stat().st_size, 'sha256': path.stem if len(path.stem) == 64 else sha256(path)}
    if len(pack_paths) >= 16:
        with ThreadPoolExecutor(max_workers=STAGE_WORKERS) as pool:
            files = list(pool.map(_pack_entry, pack_paths))
    else:
        files = [_pack_entry(path) for path in pack_paths]
    write_json(pack / 'effects-manifest.json', {'schema': SCHEMA, 'kit': KIT, **({} if asked is None else {'asked': sorted(asked)}), 'game_version': version, 'replay_builds': [version], 'made': [row['code'] for row in rows], 'agents': rows, 'ability_supplements': [{'agent': row['code'], 'file': f"{row['code']}/{SUPPLEMENT}", 'sha256': sha256(pack / row['code'] / SUPPLEMENT)} for row in rows if (pack / row['code'] / SUPPLEMENT).is_file()], 'left_out': [{**row, 'part': f"{row['agent']} {row['class'] or ''}".strip()} for row in left], 'files': files,
               'scope': 'Ability classes and effect containers of the default agents: particle systems, material parameters, pictures, meshes, ability animations and held models in first and third person, creatures; flashes, hits and wall impacts of the default guns and the effects of the spike and the orbs, with the ultimate orbs themselves. No skins, sounds or recorded data. Script choices (which variant plays when) are not in these files.'})
    log(json.dumps({'agents': len([code for code in done if code != COMMON]), 'left_out': len(left), 'bytes': sum(row['total_bytes'] for row in rows)}))


def effect_export():
    """The exporter an environment names, or the one of the map tools this script was packed with (scripts/vfxkit beside tools/)."""
    packed = HERE.parent.parent / 'tools' / 'EffectAssetExport' / 'EffectAssetExport.exe'
    return packed if not os.environ.get('MVM_EFFECT_EXPORT') and packed.is_file() else tool('MVM_EFFECT_EXPORT')


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--out', required=True); parser.add_argument('--pack', required=True); parser.add_argument('--build-scan', required=True); parser.add_argument('--agents'); parser.add_argument('--wanted')
    args = parser.parse_args(argv)
    if args.agents and not re.fullmatch(r'[A-Za-z0-9_, ]{1,1000}', args.agents): raise SystemExit('--agents takes agent folder names with commas between them.')
    if args.agents and args.wanted: raise SystemExit('Name the agents with --agents or with --wanted, not both.')
    asked = read_wanted(args.wanted) if args.wanted else None
    try: prepare(Run(args.out), long_path(args.pack), game_version(args.build_scan), tool('MVM_ANIMATION_EXPORT'), effect_export(), args.agents, asked)
    except Stopped as stop: print(stop, file=sys.stderr, flush=True); return 75
    except (ValueError, OSError) as error: raise SystemExit(plain_path(error))
    return 0


if __name__ == '__main__': sys.exit(main())
