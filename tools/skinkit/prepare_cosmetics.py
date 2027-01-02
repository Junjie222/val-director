"""Weapon, knife and buddy skins of one or more replays, made from the installed game.

  prepare_cosmetics.py --out <work folder> --pack <cosmetics folder> --build-scan <build-scan.json> [--limit <n>] [--minutes <n>] <cosmetic-data.json>...
  prepare_cosmetics.py --out <work folder> --pack <new folder> --build-scan <build-scan.json> --tuples <list.json>

Reads which skins the replays recorded, looks up what each is made of (skinkit.py), exports only that from the installed game, and writes
one folder per skin: <pack>/<key>/ with skin.json (stage_skin.py). A skin that is already there for this game version is kept, so a second
replay only adds what it has more. A part the game does not give is named in skin.json; a skin that cannot be made is named in
<pack>/cosmetics-report.json, and never stops the others.

With --tuples (how the app calls it) the wanted skins come from a list of names, and the finished folder is closed with
<pack>/cosmetics-manifest.json: every file with its hash, the kit's number, what was made, and what was not with the reason.

The run goes on where it was stopped: finished exports and finished skins stay, an unfinished one is renamed to <name>.incomplete-<n> and
made again. Exit 75: something outside the run was in the way (the game was started, too little memory) or --minutes is over; the same
command goes on later. Exit 0 also when single skins were left out; 1 when none could be made (with --tuples the list says that).

Reads the map kit's environment variables (MVM_PAKS, MVM_USMAP, MVM_BUNDLE, MVM_RUN_LOCKED, MVM_TASK5) and MVM_CHARACTER_EXPORT,
MVM_ANIMATION_EXPORT. It does not launch the game, use the network or write inside the installation. The folders are game-derived data
for this PC only."""
import argparse, hashlib, json, os, shutil, sys, threading, time
from concurrent.futures import ThreadPoolExecutor, as_completed
from pathlib import Path

HERE = Path(__file__).resolve().parent
for kit in ('agentkit', 'skinkit'):
    if str(HERE.parent / kit) not in sys.path: sys.path.insert(0, str(HERE.parent / kit))
import prepare_characters as base
import skinkit, stage_skin
from mk_common import PersistentNativeServer, Stopped, log, long_path, plain_path, progress, read_json, run_native, sha256, side_by_side, write_json

SCHEMA = 'mvm-cosmetics-report-1'
CLASSES_PER_JOB, ASSETS_PER_JOB, CLIPS_PER_JOB = 256, 180, 1500  # larger asset batches amortize CUE4Parse mounts
_REAL_STAGE = stage_skin.stage


class _ThreadSafeStore(stage_skin.Store):
    """Thread-safe wrapper over stage_skin.Store for parallel skin staging without racing on Packer or pack/library."""
    def __init__(self, asset_roots, clip_roots, library, lost):
        super().__init__(asset_roots, clip_roots, library, lost)
        self._file_lock = threading.Lock()
        self._digest_lock = threading.Lock()
        self._taken_lock = threading.Lock()
        self._packer_lock = threading.Lock()
        self._skel_locks = {}
        self._lib_locks_guard = threading.Lock()
        self._lib_locks = {}

    def file(self, name, ending, folder='export'):
        key = (name.lower(), ending, folder)
        with self._file_lock:
            if key in self.found:
                return self.found[key]
        found = next((path for root in self.assets for path in [root / folder / (stage_skin.CONTENT + name + ending)] if path.is_file()), None)
        with self._file_lock:
            self.found.setdefault(key, found)
            return self.found[key]

    def digest_of(self, source):
        with self._digest_lock:
            known = self.digests.get(source)
        if known is not None:
            return known
        digest = stage_skin.kit.sha(source)
        with self._digest_lock:
            self.digests.setdefault(source, digest)
            return self.digests[source]

    def library_lock(self, name):
        with self._lib_locks_guard:
            lock = self._lib_locks.get(name)
            if lock is None:
                lock = self._lib_locks[name] = threading.Lock()
            return lock

    def sequence(self, skeleton, name):
        key = (skeleton.lower(), name.lower())
        with self._taken_lock:
            if key in self.taken:
                return self.taken[key]
        prefix = stage_skin.clip_prefix(skeleton)
        with self._packer_lock:
            skel_lock = self._skel_locks.get(prefix)
            if skel_lock is None:
                skel_lock = self._skel_locks[prefix] = threading.Lock()
            packer = self.packers.get(prefix)
            if packer is None:
                packer = self.packers[prefix] = stage_skin.Packer([root for root in self.clip_roots if root.name.startswith(prefix)])
        with skel_lock:
            with self._taken_lock:
                if key in self.taken:
                    return self.taken[key]
            result = packer.take(name)
            with self._taken_lock:
                self.taken[key] = result
            return result


class _LockedFolder(stage_skin.Folder):
    """Per-file locked shared-library writer with thread-unique partial filenames so parallel staging never collides."""
    def put(self, source, ending):
        data = source if isinstance(source, (bytes, bytearray)) else None
        digest = hashlib.sha256(data).hexdigest() if data is not None else self.store.digest_of(source)
        name = f'library/{digest}.{ending}'
        if name in self.files:
            return {'file': name, 'sha256': digest}
        shared, target = self.store.library / f'{digest}.{ending}', self.path / name

        def write(path):
            path.parent.mkdir(parents=True, exist_ok=True)
            partial = path.with_name(f'{path.name}.{os.getpid()}.{threading.get_ident()}.partial')
            try:
                if data is not None:
                    partial.write_bytes(data)
                else:
                    shutil.copyfile(source, partial)
                os.replace(partial, path)
            finally:
                if partial.exists():
                    try:
                        partial.unlink()
                    except OSError:
                        pass

        with self.store.library_lock(name):
            try:
                if not shared.is_file():
                    write(shared)
                os.link(shared, target)
            except OSError:
                write(target)
        self.files[name] = {'path': name, 'bytes': target.stat().st_size, 'sha256': digest}
        return {'file': name, 'sha256': digest}


class _LockedSkin(stage_skin.Skin):
    def __init__(self, plan, store, path):
        self.plan, self.store, self.folder, self.left_out, self.definitions = (
            plan, store, _LockedFolder(store, path), list(plan['left_out']), {})


def _stage_one(plan, store, folder, version):
    if stage_skin.stage is not _REAL_STAGE:
        return stage_skin.stage(plan, store, folder, version)
    skin = _LockedSkin(plan, store, folder)
    return skin.build_buddy(version) if plan['status'] == 'buddy' else skin.build(version)
ROUNDS, BASES = 24, 8  # the steps of looking up classes, and of materials made from other materials
CONTENT = skinkit.kit.CONTENT
# Read in the first round of every run: the classes all skins derive from, so that fewer rounds are needed.
SHARED = ('Personalization/PersonalizationComponents/Weapon_Skin_Base', 'Personalization/PersonalizationComponents/Melee_Skin_Base', 'Equippables/Guns/_Core/Gun', 'Equippables/Guns/_Core/Gun_Zoomable',
          'Equippables/Guns/_Core/Gun_Sniper', skinkit.MELEE_CLASS, 'Equippables/Guns/Attachments/RedDot/Attachment_Base_Reflex_RedDot', 'Equippables/Guns/Attachments/_Core/Reflex/Attachment_Base_Reflex')


def said(error):
    """The reader's message as a reason for the person who reads the report."""
    text = str(error or '').strip()
    return 'the installed game does not contain it' if 'no game file' in text.lower() or 'not found' in text.lower() else text[:200] or 'it could not be read'


class SkinRun(base.Run):
    def __init__(self, out, native=run_native, minutes=None):
        super().__init__(out, native)
        self.until = time.monotonic() + minutes * 60 if minutes else None
        self.seconds = {}
        self._servers = {}
        self._server_failed = set()

    @property
    def uses_server(self):
        return self.native is run_native and os.name == 'nt' and os.environ.get('MVM_USE_PS_GUARD') != '1'

    def _server_key(self, tool):
        return plain_path(Path(tool).resolve()).lower()

    def _server_for(self, tool):
        key = self._server_key(tool)
        if key in self._server_failed:
            return None
        server = self._servers.get(key)
        if server is None:
            # Close any other tool's persistent server first so only one CUE4Parse provider holds RAM and the guard mutex at a time.
            for other_key in [k for k in self._servers if k != key]:
                other = self._servers.pop(other_key, None)
                if other is not None:
                    try:
                        other.close()
                    except Exception:
                        pass
            server = PersistentNativeServer(tool, self.out)
            self._servers[key] = server
        return server

    def _reset_server(self, tool, disable=False):
        key = self._server_key(tool)
        server = self._servers.pop(key, None)
        if server is not None:
            try:
                server.close()
            except Exception:
                pass
        if disable:
            self._server_failed.add(key)

    def close(self):
        for key in list(self._servers):
            server = self._servers.pop(key, None)
            if server is not None:
                try:
                    server.close()
                except Exception:
                    pass

    def attempt(self, tool, job, folder, minutes=30):
        """One guarded export whose items may fail one by one: None when its results are there, else what the tool said."""
        if (folder / 'finished').is_file(): return None
        if self.until and time.monotonic() > self.until: raise Stopped('The time for this run is over; the same command goes on.')
        for attempt in range(base.MEMORY_TRIES):
            base.move_aside(folder); began = time.monotonic()
            server = self._server_for(tool) if self.uses_server else None
            try:
                if server is not None:
                    try:
                        code, lines = server.request({'job': plain_path(job), 'out': plain_path(folder)}, timeout_minutes=minutes)
                    except RuntimeError:
                        # Server failed to mount or start; fall back cleanly to one-shot run_native.
                        self._reset_server(tool, disable=True)
                        base.move_aside(folder); began = time.monotonic()
                        code, lines = self.native(tool, [job, folder, self.out], minutes)
                else:
                    code, lines = self.native(tool, [job, folder, self.out], minutes)
            except Stopped as stop:
                if 'memory' not in str(stop) or attempt == base.MEMORY_TRIES - 1: raise
                if server is not None:
                    self._reset_server(tool)
                time.sleep(20); continue
            if code in (0, 1) and (folder / 'export-results.json').is_file():
                self.seconds[folder.name] = round(time.monotonic() - began, 1); write_json(folder / 'seconds.json', self.seconds[folder.name], overwrite=True)
                (folder / 'finished').write_text('', encoding='ascii'); return None
            if server is not None and not server.alive:
                self._reset_server(tool)
            return base.last_words(lines, self.out)

    def split(self, tool, job, folder, document, minutes=30):
        """`attempt`; a job the exporter does not live through is halved until the package at fault is alone. Returns {package: reason}."""
        problem = self.attempt(tool, self.job(job, document), folder, minutes)
        if problem is None: return {}
        items = document['items']
        if len(items) == 1: return {items[0]['path']: said(problem)}
        failed = {}
        for name, half in (('a', items[:len(items) // 2]), ('b', items[len(items) // 2:])):
            stem = job.name[:-len('.job.json')] + name
            failed.update(self.split(tool, job.with_name(stem + '.job.json'), folder.with_name(folder.name + name), dict(document, items=half), minutes))
        return failed


def package_file(name): return f'{CONTENT}{name}.uasset'
def package_name(path): return path[len(CONTENT):-len('.uasset')]
def finished(folder, prefix): return sorted(path for path in folder.glob(prefix + '*') if path.is_dir() and (path / 'finished').is_file())


def resolve(run, skins, buddies, character):
    """Reads classes round by round until every skin's plan names all it needs. Returns {key: plan} and the packages the game did not give."""
    folder = run.out / 'classes'; folder.mkdir(exist_ok=True); lost = folder / 'not-read.json'; failed = read_json(lost) if lost.is_file() else {}
    # Reuse one Packages instance across rounds so earlier round-*.json files are never re-read from disk (eliminates O(R^2) JSON parsing).
    packages = skinkit.Packages(finished(folder, 'round-'), failed)
    seen_roots = {p.name for p in packages.roots}
    for number in range(1, ROUNDS + 1):
        packages.missing.clear()
        packages.failed = {name.lower(): reason for name, reason in failed.items()}
        resolver = skinkit.Resolver(packages)
        for name in SHARED: packages.objects(name)
        plans = {row['key']: resolver.plan(row) for row in skins}; plans.update((row['key'], resolver.buddy(row)) for row in buddies)
        names = sorted(packages.missing.values(), key=str.lower)
        if not names: return plans, failed
        for part in range(0, len(names), CLASSES_PER_JOB):
            progress(f'Looking up the skins, step {number}'); items = [{'path': package_file(name), 'kind': 'metadata'} for name in names[part:part + CLASSES_PER_JOB]]
            at = len(list(folder.glob('round-*.job.json'))) + 1
            while (folder / f'round-{at:03}').exists(): at += 1
            document = {'schema': 'agent-asset-export-job/1', 'name': 'Skin classes (metadata)', 'items': items}
            for known in sorted(folder.glob('round-*.job.json')):  # the job this run was stopped in
                if read_json(known) == document: at = int(known.name.split('-')[1].split('.')[0][:3]); break
            job, target = folder / f'round-{at:03}.job.json', folder / f'round-{at:03}'
            failed.update((package_name(path), reason) for path, reason in run.split(character, job, target, document, 20).items())
            for results in finished(folder, target.name):
                failed.update((package_name(row['Path']), said(row['Error'])) for row in read_json(results / 'export-results.json')['Results'] if row.get('Error'))
                if results.name not in seen_roots:
                    packages.roots.append(results)
                    seen_roots.add(results.name)
            for name in names[part:part + CLASSES_PER_JOB]:
                packages.cache.pop(name.lower(), None)
            write_json(lost, failed, overwrite=True)
    raise SystemExit(f'The skins refer to more classes than {ROUNDS} steps read.')


def export_assets(run, plans, character):
    """Meshes and materials of the plans, each once. Returns {package: reason} for those the game did not give."""
    folder = run.out / 'assets'; folder.mkdir(exist_ok=True); lost = folder / 'not-read.json'; failed = read_json(lost) if lost.is_file() else {}
    done = {package_name(row['Path']).lower() for root in finished(folder, 'batch-') for row in read_json(root / 'export-results.json')['Results'] if not row.get('Error') and row.get('Kind') != 'metadata'} | {name.lower() for name in failed}
    names = {}
    for plan in plans:
        meshes, materials = skinkit.assets(plan)
        for name in [*meshes, *materials]: names.setdefault(name.lower(), name)
    batch(run, folder, 'batch-', [name for key, name in names.items() if key not in done], ASSETS_PER_JOB, failed, lost, character, 'meshes and materials',
          lambda part: {'schema': 'agent-asset-export-job/1', 'name': 'Skin meshes and materials', 'items': [{'path': package_file(name), 'kind': 'export'} for name in part]}, 'Results')
    asked = set()
    store = stage_skin.Store(finished(folder, 'batch-'), [], folder, {})
    seen_batches = {p.name for p in store.assets}
    for _ in range(BASES):  # a material's export holds only its own settings; the rest is in the instances it is made from, one step further each time
        records, wanted = {}, {}
        for name in shown(store, plans):
            for known in (name, *store.bases(name)):
                base_mat = store.base(known)
                if base_mat is None: records.setdefault(known.lower(), known)
                elif base_mat and store.file(base_mat, '.json') is None: wanted.setdefault(base_mat.lower(), base_mat)
        records, wanted = ([name for key, name in rows.items() if key not in asked and name not in failed] for rows in (records, wanted))
        if not records and not wanted: break
        asked.update(name.lower() for name in (*records, *wanted))
        for rows, size, kind in ((records, CLASSES_PER_JOB, 'metadata'), (wanted, ASSETS_PER_JOB, 'export')):
            batch(run, folder, 'batch-', rows, size, failed, lost, character, 'shared materials',
                  lambda part: {'schema': 'agent-asset-export-job/1', 'name': 'Skin materials others are made from', 'items': [{'path': package_file(name), 'kind': kind} for name in part]}, 'Results')
        # Incrementally register only newly finished batch folders and invalidate only newly exported keys.
        for root in finished(folder, 'batch-'):
            if root.name not in seen_batches:
                store.assets.append(root)
                seen_batches.add(root.name)
        for name in (*records, *wanted):
            k = name.lower()
            store.found.pop((k, '.json', 'export'), None)
            store.found.pop((k, '.properties.json', 'materials'), None)
    return failed


def shown(store, plans):
    """Every material the plans show: those they name, and those their meshes come with."""
    names = {}
    for plan in plans:
        meshes, materials = skinkit.assets(plan)
        for mesh in meshes:
            try: materials = [*materials, *(name for name in store.slots(mesh)[0] if name)]
            except (ValueError, KeyError, IndexError, TypeError): pass  # a mesh that cannot be read is named when the skin is put together
        for name in materials:
            if store.file(name, '.json'): names.setdefault(name.lower(), name)
    return list(names.values())


def export_clips(run, plans, animation):
    """The animations of the plans, one export per skeleton. Returns {package: reason} for those the game did not give."""
    folder = run.out / 'clips'; folder.mkdir(exist_ok=True); lost = folder / 'not-read.json'; failed = read_json(lost) if lost.is_file() else {}; wanted = {}
    for plan in plans:
        for skeleton, sequences in skinkit.animations(plan).items():
            for name in sequences: wanted.setdefault(skeleton.lower(), (skeleton, {}))[1].setdefault(name.lower(), name)
    for skeleton, names in wanted.values():
        prefix = stage_skin.clip_prefix(skeleton)
        done = {package_name(row['Path']).lower() for root in finished(folder, prefix) for row in read_json(root / 'export-results.json')['Items']} | {name.lower() for name in failed}
        batch(run, folder, prefix, [name for key, name in sorted(names.items()) if key not in done], CLIPS_PER_JOB, failed, lost, animation, 'animations',
              lambda part: {'schema': 'animation-export-job/1', 'skeleton': package_file(skeleton), 'items': [{'path': package_file(name), 'tag': 'skin'} for name in part]}, 'Items')
    return failed


def batch(run, folder, prefix, names, size, failed, lost, tool, what, document, results):
    """Exports the names in parts, several at once while there is memory for it. A part this run was stopped in goes on under its own number."""
    known = {path: read_json(path) for path in sorted(folder.glob(prefix + '???.job.json'))}; at, parts = len(known), []
    for start in range(0, len(names), size):
        wanted = document(names[start:start + size]); job = next((path for path, held in known.items() if held == wanted), None)
        if job is None: at += 1; job = folder / f'{prefix}{at:03}.job.json'
        parts.append((job, folder / job.name[:-len('.job.json')], wanted))
    done = 0
    def show(): progress(f'Exporting the skins\' {what}, part {min(done + 1, len(parts))} of {len(parts)}')
    def ended(part, problems):
        nonlocal done
        failed.update((package_name(path), reason) for path, reason in problems.items())
        for root in finished(folder, part[1].name):
            failed.update((package_name(row['Path']), said(row['Error'])) for row in read_json(root / 'export-results.json')[results] if row.get('Error'))
        write_json(lost, failed, overwrite=True); done += 1; show()
    if parts:
        show()
        if getattr(run, 'uses_server', False):
            for part in parts:
                ended(part, run.split(tool, *part))
        else:
            side_by_side(parts, lambda part: run.split(tool, *part), ended)


def prepare(run, pack, version, skins, buddies, character, animation):
    """Makes every wanted skin and buddy that is not in the pack yet. Returns the report."""
    began = time.monotonic(); kept, open_skins, open_buddies = [], [], []
    for rows, still in ((skins, open_skins), (buddies, open_buddies)):
        for row in rows: (kept if stage_skin.ready(pack / row['key'], version) else still).append(row)
    log(f'{len(open_skins)} skins and {len(open_buddies)} buddies to make, {len(kept)} already here')
    report = {'schema': SCHEMA, 'game_version': version, 'kept': [row['key'] for row in kept], 'made': [], 'default': [], 'left_out': []}
    if open_skins or open_buddies:
        try:
            plans, _ = resolve(run, open_skins, open_buddies, character)
            write_json(run.out / 'plans.json', plans, overwrite=True)
            useful = [plan for plan in plans.values() if plan['status'] in ('skin', 'buddy')]
            for plan in plans.values():
                if plan['status'] == 'default':
                    target = pack / plan['key']; before = set_aside(target); stage_skin.stage_default(plan, target, version); report['default'].append(plan['key'])
                    if before: shutil.rmtree(long_path(before))
                elif plan['status'] == 'unreadable': report['left_out'].append({'key': plan['key'], 'asset': skinkit.leaf((plan.get('source_tuple') or plan.get('source') or {}).get('skin') or (plan.get('source') or {}).get('charm')), 'reason': plan['reason']})
            lost = {**export_assets(run, useful, character), **export_clips(run, useful, animation)}
        finally:
            run.close()
        store = _ThreadSafeStore(finished(run.out / 'assets', 'batch-'), finished(run.out / 'clips', 'clips-'), pack / 'library', lost)
        workers = max(1, min(12, (os.cpu_count() or 2)))

        def stage_worker(plan):
            target = pack / plan['key']
            at = time.monotonic()
            before = set_aside(target)
            try:
                record = _stage_one(plan, store, target, version)
            except (ValueError, KeyError, IndexError, TypeError, OSError) as error:
                base.move_aside(target)
                before and before.rename(target)
                reason = str(error) if isinstance(error, ValueError) else f'its files have an unknown form ({type(error).__name__}: {error})'
                return ('left_out', {'key': plan['key'], 'asset': skinkit.leaf((plan.get('source_tuple') or {}).get('skin') or (plan.get('source') or {}).get('charm')), 'reason': plain_path(reason)[:300]}, f'{plan["key"]} left out: {reason}')
            if before:
                shutil.rmtree(long_path(before))
            return ('made', {'key': plan['key'], 'name': record['name'], 'megabytes': round(sum(row['bytes'] for row in record['files']) / 1e6, 1), 'seconds': round(time.monotonic() - at, 1), 'left_out': record['left_out']}, None)

        outcomes = [None] * len(useful)
        if len(useful) <= 1 or workers == 1:
            for number, plan in enumerate(useful, 1):
                progress(f'Putting the skins together, {number} of {len(useful)}')
                outcomes[number - 1] = stage_worker(plan)
        else:
            progress(f'Putting the skins together, 1 of {len(useful)}')
            done_count = 0
            with ThreadPoolExecutor(max_workers=workers) as pool:
                future_map = {pool.submit(stage_worker, plan): idx for idx, plan in enumerate(useful)}
                for future in as_completed(future_map):
                    idx = future_map[future]
                    outcomes[idx] = future.result()
                    done_count += 1
                    progress(f'Putting the skins together, {done_count} of {len(useful)}')
        for kind, entry, msg in outcomes:
            if msg:
                log(msg)
            report[kind].append(entry)
        # Only this run writes the library, so what no finished skin holds is left over from an older one or from a skin that failed.
        if made_links(pack): stage_skin.sweep(pack / 'library')
    report['seconds'] = round(time.monotonic() - began, 1); write_json(pack / 'cosmetics-report.json', report, overwrite=True)
    log(json.dumps({'made': len(report['made']), 'kept': len(report['kept']), 'default': len(report['default']), 'left_out': len(report['left_out']), 'seconds': report['seconds']}))
    return report


def close(pack, version, wanted, report):
    """Ends a folder made for one list: only the finished skins stay in it, and cosmetics-manifest.json names all their files. The app checks it and moves them."""
    left = {row['key']: row for row in report['left_out']}; made = sorted({row['key'] for row in wanted if stage_skin.ready(pack / row['key'], version)})
    for entry in list(pack.iterdir()):
        if entry.name in made or entry.name == 'cosmetics-manifest.json': continue
        shutil.rmtree(long_path(entry)) if entry.is_dir() else entry.unlink()
    files = [{'path': f'{key}/{row["path"]}', 'bytes': row['bytes'], 'sha256': row['sha256']} for key in made for row in read_json(pack / key / 'skin.json')['files']]
    files += [{'path': f'{key}/skin.json', 'bytes': (pack / key / 'skin.json').stat().st_size, 'sha256': sha256(pack / key / 'skin.json')} for key in made]
    write_json(pack / 'cosmetics-manifest.json', {'schema': 'mvm-cosmetics-1', 'game_version': version, 'kit': stage_skin.KIT, 'made': made, 'files': sorted(files, key=lambda row: row['path']),
                                                  'left_out': [{'part': row['key'], 'asset': (left.get(row['key']) or {}).get('asset'), 'reason': (left.get(row['key']) or {}).get('reason', 'it could not be made')} for row in wanted if row['key'] not in made]}, overwrite=True)


def set_aside(target):
    """Makes room for a new folder. A finished one (of another game version) waits as <key>.before and is returned; an unfinished one is only renamed."""
    before = target.with_name(target.name + '.before')
    if (target / 'skin.json').is_file():
        if before.exists(): shutil.rmtree(long_path(before))
        target.rename(before)
    else: base.move_aside(target)
    return before if before.exists() else None


def made_links(pack):
    """True when this drive links the skins' files to the library, so that a file with one name is one nobody uses."""
    record = next((path for path in pack.glob('*/library/*') if path.is_file() and len(path.parent.parent.name) == 20), None)
    return record is not None and record.stat().st_nlink > 1


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--out', required=True); parser.add_argument('--pack', required=True); parser.add_argument('--build-scan', required=True)
    parser.add_argument('--limit', type=int, help='only the first n skins and buddies (most used first)'); parser.add_argument('--minutes', type=float, help='start no further export after this time')
    parser.add_argument('--tuples', help='a list of skins (mvm-cosmetic-tuples-1) in place of replays'); parser.add_argument('replays', nargs='*', help='the cosmetic-data.json of each replay')
    args = parser.parse_args(argv)
    if bool(args.tuples) == bool(args.replays): parser.error('name either the replays or a list')
    try:
        skins, buddies = skinkit.wanted(read_json(path) for path in ([args.tuples] if args.tuples else args.replays))
        if args.limit is not None: skins, buddies = skins[:args.limit], buddies[:args.limit]
        report = prepare(SkinRun(args.out, minutes=args.minutes), long_path(args.pack), base.game_version(args.build_scan), skins, buddies, base.tool('MVM_CHARACTER_EXPORT'), base.tool('MVM_ANIMATION_EXPORT'))
        if args.tuples: close(long_path(args.pack), base.game_version(args.build_scan), skins + buddies, report)
    except Stopped as stop: print(stop, file=sys.stderr, flush=True); return 75
    except (ValueError, OSError) as error: raise SystemExit(plain_path(error))
    # The app reads from its list what was made and why the rest was not.
    return 1 if not args.tuples and report['left_out'] and not (report['made'] or report['kept'] or report['default']) else 0


if __name__ == '__main__':
    sys.exit(main())
