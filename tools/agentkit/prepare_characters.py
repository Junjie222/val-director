"""Agents and guns in one run: the shared body animations, the first-person weapons and every agent of the installed game.

  prepare_characters.py --out <work folder> --pack <new pack folder> --build-scan <build-scan.json> [--effects <folder>]

One listing of the installed packages, then the animation kit (body/), the first-person kit (guns/) and the agent kit (agents/<Code>/),
each through the map kit's guard with its limits on memory and time. The guns and the agents are made several at once while there is memory for it. The finished pack holds the three parts and
characters-manifest.json (mvm-characters-1), which names every file with its size and SHA-256.

The run goes on where it was stopped: a finished part stays, an unfinished one is renamed to <name>.incomplete-<n> and made again. Exit 75:
something outside the run was in the way (the game was started, too little memory), the same command goes on later. An agent whose files
cannot be exported is left out and named in the manifest, and so are the weapon sight (guns/sights/) and the spike with the defuser and what
empty hands hold (spike/); without the body library, the weapons or any agent there is no pack.

--effects names the app's effects bundle (native-vfx.json). When it holds the meshes of Gekko's Wingman and Thrash, their animations go to
creatures/. Without them this part is skipped. The manifest says under "creatures" what was made and what was left out, and why.

Reads the map kit's environment variables (MVM_PAKS, MVM_USMAP, MVM_BUNDLE, MVM_RUN_LOCKED, MVM_TASK5) and MVM_CHARACTER_EXPORT,
MVM_ANIMATION_EXPORT, MVM_TEXTOOL. It does not launch the game, use the network or write inside the installation. The pack is game-derived
data for this PC only."""
import argparse, json, os, queue, re, shutil, subprocess, sys, threading, time
from pathlib import Path

HERE = Path(__file__).resolve().parent
for kit in ('agentkit', 'animkit', 'povkit', 'spikekit', 'mapkit'): sys.path.insert(0, str(HERE.parent / kit))
import agentkit, animkit, povkit, spikekit, stage_creatures
from mk_common import (AT_ONCE, PersistentNativeServer, Stopped, Turn, log, long_path, plain_path, progress, read_json,
                       run_native, sha256, side_by_side, write_json)

SCHEMA = 'mvm-characters-1'
AGENT = re.compile(r'ShooterGame/Content/Characters/([A-Za-z0-9]{1,32})/\1_UIData\.uasset\Z')
MEMORY_TRIES = 3


def agents(paths):
    """Every agent with models in the listing, by folder name, with the names of its default body and arms; None: they were not recognised."""
    own = {match.group(1): [] for match in map(AGENT.match, paths) if match}
    for path in paths:
        part = path.split('/')
        if len(part) > 7 and part[3] in own and part[4] == 'S0' and part[6] == 'Models': own[part[3]].append(path)
    return {code: agentkit.mesh_names(code, held) for code, held in sorted(own.items()) if held}


def move_aside(folder):
    if not folder.exists(): return
    n = 1
    while folder.with_name(f'{folder.name}.incomplete-{n}').exists(): n += 1
    folder.rename(folder.with_name(f'{folder.name}.incomplete-{n}'))


def last_words(lines, folder=None):
    """What a tool said last, for the person who reads the result: without the run's own folder, which would push the cause out of the line."""
    said = next((line.strip() for line in reversed(lines) if line.strip() and not line.startswith(('exit=', 'GUARD: '))), 'no message')
    for name in (str(folder), plain_path(folder)) if folder else ():
        for written in (name.replace('\\', '\\\\') + '\\\\', name + '\\'): said = said.replace(written, '')
    return said[:300]


class Run:
    def __init__(self, out, native=run_native):
        self.out = long_path(out); self.native = native; self.out.mkdir(parents=True, exist_ok=True)
        self._pool_lock = threading.Lock()
        self._pools = {}
        self._pool_counts = {}
        self._server_disabled = set()
        self._max_servers = max(1, min(3, AT_ONCE))

    @property
    def uses_server(self):
        return self.native is run_native and os.name == 'nt' and os.environ.get('MVM_USE_PS_GUARD') != '1'

    def _acquire_server(self, tool):
        key = plain_path(Path(tool).resolve()).lower()
        with self._pool_lock:
            if key in self._server_disabled:
                return None, key
            pool = self._pools.setdefault(key, queue.LifoQueue())
            try:
                srv = pool.get_nowait()
                if srv.alive:
                    return srv, key
                self._pool_counts[key] = max(0, self._pool_counts.get(key, 1) - 1)
            except queue.Empty:
                pass
            if self._pool_counts.get(key, 0) < self._max_servers:
                # Close idle servers for other tools to keep total RAM low.
                for other_key, other_pool in list(self._pools.items()):
                    if other_key == key:
                        continue
                    while True:
                        try:
                            idle = other_pool.get_nowait()
                        except queue.Empty:
                            break
                        self._pool_counts[other_key] = max(0, self._pool_counts.get(other_key, 1) - 1)
                        try:
                            idle.close()
                        except Exception:
                            pass
                self._pool_counts[key] = self._pool_counts.get(key, 0) + 1
                return PersistentNativeServer(tool, self.out), key
        # All pooled servers for this tool are busy; wait for one to be returned.
        srv = pool.get()
        if srv.alive:
            return srv, key
        return PersistentNativeServer(tool, self.out), key

    def _release_server(self, key, srv, failed=False, disable=False):
        if failed or not srv.alive:
            try:
                srv.close()
            except Exception:
                pass
            with self._pool_lock:
                self._pool_counts[key] = max(0, self._pool_counts.get(key, 1) - 1)
                if disable:
                    self._server_disabled.add(key)
            return
        with self._pool_lock:
            pool = self._pools.get(key)
        if pool is not None:
            pool.put(srv)
        else:
            try:
                srv.close()
            except Exception:
                pass

    def close(self):
        with self._pool_lock:
            pools = list(self._pools.values())
            self._pools.clear()
            self._pool_counts.clear()
        for pool in pools:
            while True:
                try:
                    srv = pool.get_nowait()
                except queue.Empty:
                    break
                try:
                    srv.close()
                except Exception:
                    pass

    def export(self, tool, job, folder, minutes=60):
        """One guarded export into a new folder; None when it finished, else what the tool said. A finished one is not made again."""
        if (folder / 'finished').is_file(): return None
        for attempt in range(MEMORY_TRIES):
            move_aside(folder)
            srv, key = self._acquire_server(tool) if self.uses_server else (None, None)
            try:
                if srv is not None:
                    try:
                        code, lines = srv.request({'job': plain_path(job), 'out': plain_path(folder)}, timeout_minutes=minutes)
                        self._release_server(key, srv)
                    except RuntimeError:
                        self._release_server(key, srv, failed=True, disable=True)
                        move_aside(folder)
                        code, lines = self.native(tool, [job, folder, self.out], minutes)
                else:
                    code, lines = self.native(tool, [job, folder, self.out], minutes)
            except Stopped as stop:
                if srv is not None:
                    self._release_server(key, srv, failed=True)
                if 'memory' not in str(stop) or attempt == MEMORY_TRIES - 1: raise
                time.sleep(20); continue
            except BaseException:
                if srv is not None:
                    self._release_server(key, srv, failed=True)
                raise
            if code == 0 and (folder / 'export-results.json').is_file():
                (folder / 'finished').write_text('', encoding='ascii'); return None
            return last_words(lines, self.out)

    def need(self, tool, job, folder, what, minutes=60):
        if problem := self.export(tool, job, folder, minutes): raise SystemExit(f'{what}: {problem}')

    def script(self, path, arguments):
        """A stager of one of the kits, in its own process so that its memory is given back. Returns (exit code, its last line)."""
        result = subprocess.run([sys.executable, '-B', *(['-E', '-s'] if sys.flags.ignore_environment else []), str(path), *map(str, arguments)], capture_output=True, text=True)
        return result.returncode, last_words((result.stdout + '\n' + result.stderr).splitlines(), self.out)

    def build(self, script, arguments, folder, what):
        if (folder.parent / (folder.name + '.finished')).is_file(): return
        move_aside(folder)
        code, said = self.script(script, arguments)
        if code != 0: raise SystemExit(f'{what}: {said}')
        (folder.parent / (folder.name + '.finished')).write_text('', encoding='ascii')

    def job(self, path, document):
        if not path.exists(): write_json(path, document)
        elif read_json(path) != document: raise SystemExit(f'The job {path.name} differs from the one this run was started with.')
        return path


def tool(name):
    path = Path(os.environ.get(name) or '')
    if not path.is_file(): raise SystemExit(f'{name} must point to a built exporter.')
    return path


def game_version(scan):
    """The one version the scan of the installed program found (installed_native_build_scan.py)."""
    found = sorted({match['value'] for match in read_json(Path(scan))['matches']})
    if len(found) != 1: raise SystemExit('The installed game version is not known.')
    return found[0]


def prepare(run, pack, version, character, animation, effects=None):
    turn = Turn() if getattr(run, 'uses_server', False) and os.environ.get('MVM_GUARD_TURN') != 'held' else None
    if turn is not None:
        turn.__enter__()
    try:
        return _prepare_body(run, pack, version, character, animation, effects)
    finally:
        if hasattr(run, 'close'):
            run.close()
        if turn is not None:
            turn.__exit__(None, None, None)


def _prepare_body(run, pack, version, character, animation, effects=None):
    out = run.out
    progress('Listing the agents and guns of the installed game')
    run.need(animation, run.job(out / 'listing.job.json', spikekit.listing_job(animkit.LISTING_PREFIXES)), out / 'listing', 'The game files could not be listed')
    paths = read_json(out / 'listing' / 'listing.json')['Paths']
    codes = agents(paths)
    if not any(codes.values()): raise SystemExit('The installed game holds no agent this tool knows how to read.')

    progress('Exporting the body animations')
    body = out / 'body'
    run.need(animation, run.job(body / 'export.job.json', animkit.export_job(paths)), body / 'export', 'The body animations could not be exported')
    run.build(HERE.parent / 'animkit' / 'build_clip_library.py', [body / 'export', body / 'library'], body / 'library', 'The body animations did not pass their checks')

    guns, documents = out / 'guns', povkit.job_documents([path for path in paths if path.startswith(tuple(povkit.LISTING_PREFIXES))])
    jobs = [name for name in documents if name.endswith('.job.json')]
    for name, document in documents.items(): run.job(guns / 'jobs' / name, document)
    sight, finished = None, 0
    def gun(name): return run.export(animation if name.endswith('-clips.job.json') else character, guns / 'jobs' / name, guns / name[:-len('.job.json')])
    def sights(names): return None if (guns / 'library.finished').is_file() else next((problem for name in names if (problem := gun(name))), None)
    def gun_ended(names, problem):
        nonlocal sight, finished
        if names[0] in povkit.SIGHT_JOBS: sight = problem  # the guns are made without it
        elif problem: raise SystemExit(f'The guns could not be exported ({names[0][:-len(".job.json")]}): {problem}')
        finished += len(names); progress(f'Exporting the guns, part {min(finished + 1, len(jobs))} of {len(jobs)}')
    progress(f'Exporting the guns, part 1 of {len(jobs)}')
    ordered = tuple(name for name in jobs if name in povkit.SIGHT_JOBS)  # the sight's own exports follow each other: after a failed one the rest is of no use
    side_by_side([*((name,) for name in jobs if name not in povkit.SIGHT_JOBS), *([ordered] if ordered else [])], lambda names: sights(names) if names == ordered else gun(names[0]), gun_ended)
    run.build(HERE.parent / 'povkit' / 'stage_pov.py', [guns, guns / 'library'], guns / 'library', 'The guns did not pass their checks')
    left = read_json(guns / 'library' / 'pov-validation.json')['sight']['left_out']; sight = left and (sight or left)
    if sight: log(f'weapon sight left out: {sight}')

    made, creatures_left = creatures(run, paths, animation, effects)
    parts_left = [{'part': 'weapon sight', 'reason': sight}] if sight else []

    problems = {}
    def ended(code, problem):
        if code is None:  # the spike, made beside the agents
            if problem: parts_left.append({'part': 'spike', 'reason': problem}); log(f'spike left out: {problem}')
            return
        problems[code] = problem
        if problem: log(f'agent {code} left out: {problem}')
        if len(problems) < len(codes): progress(f'Exporting agent {len(problems) + 1} of {len(codes)}')
    def make(code):
        if code is None: return spike(run, paths, body / 'library', character, animation)
        return agent(run, code, codes[code], character) if codes[code] else 'Its default body and arms were not found under a known name'
    progress(f'Exporting agent 1 of {len(codes)}')
    side_by_side([None, *codes], make, ended)
    left_out = [{'code': code, 'reason': problems[code]} for code in codes if problems[code]]
    done = [code for code in codes if code not in {row['code'] for row in left_out}]
    if not done: raise SystemExit('No agent could be exported: ' + left_out[0]['reason'])

    progress('Putting the agents and guns together')
    move_aside(pack); pack.mkdir(parents=True)
    for source, name in ((body / 'library', 'body'), (guns / 'library', 'guns'), *([(out / 'creatures' / 'library', 'creatures')] if made else []), *([] if any(row['part'] == 'spike' for row in parts_left) else [(out / 'spike' / 'library', 'spike')]), *((out / 'agents' / code / 'pack', 'agents/' + code) for code in done)):
        shutil.copytree(source, pack / name, copy_function=link)
    files = [{'path': path.relative_to(pack).as_posix(), 'bytes': path.stat().st_size, 'sha256': sha256(path)} for path in sorted(pack.rglob('*')) if path.is_file()]
    write_json(pack / 'characters-manifest.json', {'schema': SCHEMA, 'game_version': version, 'agents': done, 'left_out': left_out, 'guns_left_out': parts_left, 'creatures': {'made': made, 'left_out': creatures_left}, 'files': files,
               'scope': "Default bodies, first-person arms, guns and the spike with their animations. No skins, abilities or audio. Which clip plays when is inferred by the app."})
    log(json.dumps({'agents': len(done), 'left_out': [row['code'] for row in left_out], 'files': len(files), 'bytes': sum(row['bytes'] for row in files)}))


def creatures(run, paths, animation, effects):
    """The animations of ability creatures: (the ones made, what was left out and why). Nothing else depends on them."""
    folder = run.out / 'creatures'
    try: found = stage_creatures.bundled_meshes(effects) if effects else {}
    except (ValueError, OSError, AttributeError) as error: return [], [{'part': 'creatures', 'reason': f'The effects bundle could not be read: {error}'[:300]}]
    left = [{'part': rig['id'], 'reason': 'The effects bundle of this copy does not hold its mesh'} for rig in stage_creatures.RIGS if rig['id'] not in found]
    jobs, missing = stage_creatures.export_jobs(paths, found); left += missing; exports = {}
    for name, job in jobs.items():
        progress('Exporting the animations of ability creatures')
        if problem := run.export(animation, run.job(folder / f'{name}.job.json', job), folder / name, 30): left.append({'part': name, 'reason': problem})
        else: exports[name] = folder / name
    move_aside(folder / 'library')
    if exports: left += stage_creatures.stage(exports, effects, found, folder / 'library')
    for row in left: log(f'{row["part"]} left out: {row["reason"]}')
    lost = {row['part'] for row in left}
    return [name for name in exports if name not in lost], left


def spike(run, paths, body, character, animation):
    """The spike, the defuser and what empty hands hold: None when they were made, else why not. The agents and guns do without them."""
    folder = run.out / 'spike'
    if (folder / 'library.finished').is_file(): return None
    def export(kind, document, name): return run.export(animation if kind == 'clip' else character, run.job(folder / 'jobs' / name, document), folder / name[:-len('.job.json')])
    try: problem = spikekit.prepare(folder, paths, export)
    except (ValueError, KeyError, IndexError, TypeError, AttributeError) as error: return f'Its classes could not be read: {error}'[:300]
    if problem: return problem
    move_aside(folder / 'library')
    status, said = run.script(HERE.parent / 'spikekit' / 'stage_spike.py', [folder, body, folder / 'library'])
    if status != 0: return said
    (folder / 'library.finished').write_text('', encoding='ascii')
    return None


def link(source, target):
    """The work folder and the pack are on one drive: no second copy of the bytes. The work folder is deleted afterwards."""
    try: os.link(source, target)
    except OSError: shutil.copyfile(source, target)


def agent(run, code, meshes, character):
    """Exports and stages one agent; returns None, or why it could not be made."""
    folder = run.out / 'agents' / code
    if (folder / 'finished').is_file(): return None
    for sibling in (False, True):  # some meshes do not name their skeleton; it is then the package beside them
        jobs, problem = agentkit.job_documents(code, sibling, meshes), None
        for view in ('body', 'arms'):
            name = view + ('-sibling' if sibling else '')
            problem = run.export(character, run.job(folder / f'{name}.job.json', jobs[f'{view}.job.json']), folder / f'export-{name}', 30)
            if problem: break
        if not problem: break
    if problem: return problem
    end = '-sibling' if sibling else ''
    move_aside(folder / 'pack')
    status, said = run.script(HERE / 'stage_agent.py', [code, folder / f'export-body{end}', folder / f'export-arms{end}', folder / 'pack'])
    if status != 0: return said
    (folder / 'finished').write_text('', encoding='ascii')
    return None


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--out', required=True); parser.add_argument('--pack', required=True); parser.add_argument('--build-scan', required=True); parser.add_argument('--effects')
    args = parser.parse_args(argv)
    try: prepare(Run(args.out), long_path(args.pack), game_version(args.build_scan), tool('MVM_CHARACTER_EXPORT'), tool('MVM_ANIMATION_EXPORT'), args.effects)
    except Stopped as stop: print(stop, file=sys.stderr, flush=True); return 75
    except (ValueError, OSError) as error: raise SystemExit(plain_path(error))
    return 0


if __name__ == '__main__':
    sys.exit(main())
