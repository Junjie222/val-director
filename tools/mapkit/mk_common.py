"""Shared configuration and helpers for mapkit (stdlib only).

Native stages require MVM_PAKS and a build-matched MVM_USMAP. Support files default inside the workspace and can be
overridden by the existing environment settings. MVM_TASK5 remains the artifact-root override. Native reads always run
under run-locked.ps1 (machine-wide mutex, refuses while VALORANT runs)."""
import ctypes
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import threading
import time
from collections import deque
from concurrent.futures import FIRST_COMPLETED, ThreadPoolExecutor, wait
from datetime import datetime, timezone
from pathlib import Path

_REAL_SUBPROCESS_RUN = subprocess.run
_GAME_EXES = ('VALORANT.EXE', 'VALORANT-WIN64-SHIPPING.EXE')
_WIN32_LOCK = threading.Lock()
_WIN32_API = None


class _PROCESSENTRY32W(ctypes.Structure):
    _fields_ = [
        ('dwSize', ctypes.c_uint32),
        ('cntUsage', ctypes.c_uint32),
        ('th32ProcessID', ctypes.c_uint32),
        ('th32DefaultHeapID', ctypes.c_size_t),
        ('th32ModuleID', ctypes.c_uint32),
        ('cntThreads', ctypes.c_uint32),
        ('th32ParentProcessID', ctypes.c_uint32),
        ('pcPriClassBase', ctypes.c_long),
        ('dwFlags', ctypes.c_uint32),
        ('szExeFile', ctypes.c_wchar * 260),
    ]


class _PROCESS_MEMORY_COUNTERS(ctypes.Structure):
    _fields_ = [
        ('cb', ctypes.c_uint32),
        ('PageFaultCount', ctypes.c_uint32),
        ('PeakWorkingSetSize', ctypes.c_size_t),
        ('WorkingSetSize', ctypes.c_size_t),
        ('QuotaPeakPagedPoolUsage', ctypes.c_size_t),
        ('QuotaPagedPoolUsage', ctypes.c_size_t),
        ('QuotaPeakNonPagedPoolUsage', ctypes.c_size_t),
        ('QuotaNonPagedPoolUsage', ctypes.c_size_t),
        ('PagefileUsage', ctypes.c_size_t),
        ('PeakPagefileUsage', ctypes.c_size_t),
    ]


class _MEMORYSTATUSEX(ctypes.Structure):
    _fields_ = [('length', ctypes.c_uint32), ('load', ctypes.c_uint32)] + [
        (name, ctypes.c_uint64) for name in ('total', 'free', 'page', 'free_page', 'virtual', 'free_virtual', 'extended')
    ]


def _win32():
    global _WIN32_API
    if _WIN32_API is not None:
        return _WIN32_API
    with _WIN32_LOCK:
        if _WIN32_API is not None:
            return _WIN32_API
        k32 = ctypes.WinDLL('kernel32', use_last_error=True)
        k32.CreateToolhelp32Snapshot.argtypes = (ctypes.c_uint32, ctypes.c_uint32)
        k32.CreateToolhelp32Snapshot.restype = ctypes.c_void_p
        k32.Process32FirstW.argtypes = (ctypes.c_void_p, ctypes.POINTER(_PROCESSENTRY32W))
        k32.Process32FirstW.restype = ctypes.c_int
        k32.Process32NextW.argtypes = (ctypes.c_void_p, ctypes.POINTER(_PROCESSENTRY32W))
        k32.Process32NextW.restype = ctypes.c_int
        k32.CloseHandle.argtypes = (ctypes.c_void_p,)
        k32.CloseHandle.restype = ctypes.c_int
        k32.GlobalMemoryStatusEx.argtypes = (ctypes.POINTER(_MEMORYSTATUSEX),)
        k32.GlobalMemoryStatusEx.restype = ctypes.c_int
        k32.CreateMutexW.argtypes = (ctypes.c_void_p, ctypes.c_int, ctypes.c_wchar_p)
        k32.CreateMutexW.restype = ctypes.c_void_p
        k32.WaitForSingleObject.argtypes = (ctypes.c_void_p, ctypes.c_uint32)
        k32.WaitForSingleObject.restype = ctypes.c_uint32
        k32.ReleaseMutex.argtypes = (ctypes.c_void_p,)
        k32.ReleaseMutex.restype = ctypes.c_int
        get_mem = getattr(k32, 'K32GetProcessMemoryInfo', None)
        if get_mem is None:
            psapi = ctypes.WinDLL('psapi', use_last_error=True)
            get_mem = psapi.GetProcessMemoryInfo
        get_mem.argtypes = (ctypes.c_void_p, ctypes.POINTER(_PROCESS_MEMORY_COUNTERS), ctypes.c_uint32)
        get_mem.restype = ctypes.c_int
        _WIN32_API = (k32, get_mem)
        return _WIN32_API


# A folder or another program can have letters that the PC's code page lacks. Such a letter in a line of text must not end a run.
for stream in (sys.stdout, sys.stderr):
    if stream is not None and hasattr(stream, 'reconfigure'):
        stream.reconfigure(errors='backslashreplace')


def configured_path(setting):
    value = os.environ.get(setting)
    return Path(value) if value and value.strip() else None


def long_path(path):
    """Exported assets keep their game folders and names, which can pass Windows' 259-character limit. This form has no limit."""
    text = os.path.abspath(path)
    return Path(text if os.name != 'nt' or text.startswith('\\\\') else '\\\\?\\' + text)


def plain_path(value):
    """The usual form of long_path, for programs that handle long names themselves."""
    return str(value).removeprefix('\\\\?\\')


HERE = Path(__file__).resolve().parent
WORKSPACE = HERE.parent.parent  # source checkout or extracted package root; no private marker required
TASK5 = long_path(os.environ.get('MVM_TASK5') or WORKSPACE / '.local' / 'mapkit')
PAKS = configured_path('MVM_PAKS')
USMAP = configured_path('MVM_USMAP')
BUNDLE = Path(os.environ.get('MVM_BUNDLE') or HERE / 'dependencies')
RUN_LOCKED = Path(os.environ.get('MVM_RUN_LOCKED') or HERE / 'run-locked.ps1')
AGENT_EXPORT = Path(os.environ.get('MVM_AGENT_EXPORT') or HERE / 'AgentAssetExport' / 'bin' / 'Release' / 'net10.0' / 'AgentAssetExport.exe')
MAP_CENSUS = Path(os.environ.get('MVM_MAP_CENSUS', str(HERE / 'MapCensus' / 'bin' / 'Release' / 'net10.0' / 'MapCensus.exe')))
ENGINE_SHAPE_LIBRARY = configured_path('MVM_ENGINE_SHAPES')
SCENECHECK = Path(os.environ.get('MVM_SCENECHECK', str(HERE / 'SceneCheck' / 'bin' / 'Release' / 'net10.0' / 'SceneCheck.exe')))


def log(*parts):
    print(*parts, flush=True)


def progress(text):
    """One line for the person waiting; the Studio shows what follows the word."""
    log('PROGRESS', text)


def sha256(path):
    h = hashlib.sha256()
    with open(path, 'rb') as f:
        for chunk in iter(lambda: f.read(1 << 20), b''):
            h.update(chunk)
    return h.hexdigest()


def read_json(path):
    with open(path, encoding='utf-8-sig') as f:  # PowerShell 5.1 Set-Content -Encoding utf8 writes a BOM
        return json.load(f)


def write_json(path, value, indent=1, overwrite=False):
    path = Path(path)
    if path.exists() and not overwrite:
        raise FileExistsError(f'refusing to overwrite {path}')
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_suffix(path.suffix + '.partial')
    with open(tmp, 'w', encoding='utf-8') as f:
        json.dump(value, f, indent=indent, ensure_ascii=False, allow_nan=False)
    os.replace(tmp, path)
    return path


def map_identity(map_path):
    """'/Game/Maps/Rook/Rook' -> ('Rook', 'ShooterGame/Content/Maps/Rook/Rook.umap')."""
    if not re.fullmatch(r'/Game/[A-Za-z0-9_/]+', map_path or ''):
        raise SystemExit('map must be a package path like /Game/Maps/Rook/Rook')
    code = map_path.rstrip('/').split('/')[-1]
    return code, 'ShooterGame/Content/' + map_path[len('/Game/'):] + '.umap'


def short_level(level_package, code):
    """'ShooterGame/Content/Maps/Rook/Rook_Art_Mid.umap' -> 'Art_Mid' ('' for the persistent level)."""
    stem = level_package.rsplit('/', 1)[-1].rsplit('.', 1)[0]
    if stem == code:
        return ''
    return stem[len(code) + 1:] if stem.startswith(code + '_') else stem


def _win32_process_names():
    """Fast Win32 Toolhelp32 process enumeration with no subprocess spawn."""
    k32, _ = _win32()
    snap = k32.CreateToolhelp32Snapshot(0x00000002, 0)  # TH32CS_SNAPPROCESS
    invalid = ctypes.c_void_p(-1).value
    if not snap or snap == invalid:
        return None
    names = []
    try:
        entry = _PROCESSENTRY32W()
        entry.dwSize = ctypes.sizeof(_PROCESSENTRY32W)
        if k32.Process32FirstW(snap, ctypes.byref(entry)):
            while True:
                names.append(entry.szExeFile)
                if not k32.Process32NextW(snap, ctypes.byref(entry)):
                    break
    finally:
        k32.CloseHandle(snap)
    return names


def _process_names():
    if os.name == 'nt' and subprocess.run is _REAL_SUBPROCESS_RUN:
        names = _win32_process_names()
        if names is not None:
            return names
    rows = subprocess.run(['tasklist', '/FO', 'CSV', '/NH'], capture_output=True, text=True, errors='replace').stdout.splitlines()
    return [r.split('","')[0].strip('"') for r in rows if r]


def valorant_running():
    """The two game executables only; Studio names do not count as the game."""
    return any(name.upper() in _GAME_EXES for name in _process_names())


def valorant_named_processes():
    """Exact game executable names currently running."""
    return sorted({name for name in _process_names() if name.upper() in _GAME_EXES})


class Stopped(SystemExit):
    """Something outside the run ended it: the game was started, the PC is full or busy. The same command goes on later."""


def move_aside(path):
    """Rename an incomplete file or folder aside as <name>.incomplete-<n> so a stage can resume cleanly."""
    path = Path(path)
    if not path.exists():
        return None
    n = 1
    while path.with_name(f'{path.name}.incomplete-{n}').exists():
        n += 1
    aside = path.with_name(f'{path.name}.incomplete-{n}')
    path.rename(aside)
    return aside


def refusal_lines(lines):
    return [line.strip() for line in lines if 'REFUSED' in line]


def non_retryable_refusal(code, lines):
    """Return the exact refusal message for immediate non-retryable exits (4: path/reparse, 6: container/encryption), else None."""
    if code not in (4, 6):
        return None
    found = refusal_lines(lines)
    if found:
        return found[-1]
    tail = [line.strip() for line in lines if line.strip() and not line.strip().startswith(('exit=', 'GUARD: '))]
    return tail[-1] if tail else f'refused (exit {code})'


def is_game_refusal(code, lines):
    """True only when a tool refused because VALORANT was running (exit 3, or explicit running-game text)."""
    if code in (4, 6):
        return False
    if code == 3:
        return True
    return any(('VALORANT process' in line or 'VALORANT game' in line or 'the game is running' in line)
               for line in refusal_lines(lines))


# What the guard says when it did not start a program or ended it, and what that means to the person waiting.
OUTSIDE = (('VALORANT game', 'VALORANT is running. Close the game first.'), ('physical RAM', 'The PC has too little free memory.'),
           ('offline/GPU mutex', 'Another map tool or a render is still working on this PC.'), ('free disk space', 'The drive has too little free space.'))


def _process_memory_bytes(handle):
    """Returns (WorkingSetSize, PeakWorkingSetSize) in bytes for a Win32 process handle."""
    if not handle or os.name != 'nt':
        return 0, 0
    _, get_mem = _win32()
    counters = _PROCESS_MEMORY_COUNTERS(cb=ctypes.sizeof(_PROCESS_MEMORY_COUNTERS))
    if get_mem(int(handle), ctypes.byref(counters), counters.cb):
        return int(counters.WorkingSetSize), int(counters.PeakWorkingSetSize)
    return 0, 0


def _terminate_tree(proc):
    """Terminates proc and any child processes cleanly."""
    if proc is None or proc.poll() is not None:
        return
    try:
        _REAL_SUBPROCESS_RUN(
            ['taskkill', '/PID', str(proc.pid), '/T', '/F'],
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0),
            timeout=15,
        )
    except (OSError, subprocess.SubprocessError):
        pass
    if proc.poll() is None:
        try:
            proc.kill()
        except OSError:
            pass
    try:
        proc.wait(timeout=15)
    except subprocess.SubprocessError:
        pass


def _run_locked_ps(exe, arguments, timeout_minutes):
    quote = lambda s: "'" + plain_path(s).replace("'", "''") + "'"
    command = f"& {quote(RUN_LOCKED)} -Exe {quote(exe)} -Arguments @({','.join(quote(a) for a in arguments)}) -TimeoutMinutes {int(timeout_minutes)}"
    result = subprocess.run(['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-Command', command],
                            capture_output=True, text=True, errors='replace', timeout=timeout_minutes * 60 + 2400)  # the guard may first wait for memory and for its turn
    lines = (result.stdout or '').splitlines() + (result.stderr or '').splitlines()
    code = None
    for line in lines:
        m = re.match(r'^\ufeff?exit=(-?\d+)', line.strip())
        if m:
            code = int(m.group(1))
            break
    said = next((line for line in lines if line.startswith('GUARD: ')), '') if code in (97, 98) else ''
    for text, reason in OUTSIDE:
        if text in said:
            raise Stopped(reason)
    return code, lines  # None: run-locked.ps1 printed no exit code (read the tool's own provenance instead)


def _run_locked_native(exe, arguments, timeout_minutes):
    """Pure-Python Windows guard matching run-locked.ps1 without spawning powershell.exe or csc.exe."""
    timeout_minutes = int(timeout_minutes)
    if timeout_minutes < 1 or timeout_minutes > 1440:
        raise ValueError('TimeoutMinutes must be 1..1440')
    exe_path = plain_path(Path(exe).resolve())
    arg_list = [plain_path(a) for a in arguments]
    record_root = Path(os.environ.get('MVM_TASK5') or plain_path(TASK5))
    records = record_root / 'run-records'
    records.mkdir(parents=True, exist_ok=True)
    utc_now = datetime.now(timezone.utc)
    run_id = f'{Path(exe_path).name}-{utc_now.strftime("%Y%m%dT%H%M%S")}{utc_now.microsecond // 1000:03d}-{os.getpid()}-{threading.get_ident()}'
    stdout_path = records / f'{run_id}.stdout.log'
    stderr_path = records / f'{run_id}.stderr.log'
    timeout = int(os.environ.get('MVM_TIMEOUT_SECONDS') or timeout_minutes * 60)
    limit = int(os.environ.get('MVM_MEMORY_LIMIT_BYTES') or 1342177280)
    floor = int(os.environ.get('MVM_AVAILABLE_RAM_FLOOR') or 419430400)
    disk_floor = int(os.environ.get('MVM_FREE_DISK_FLOOR') or 16106127360)
    wait_seconds = int(os.environ.get('MVM_WAIT_SECONDS') or 900)
    start_ram_floor = 1073741824  # 1.0 GiB

    k32, _ = _win32()
    mutex = None
    held = False
    proc = None
    reason = None
    peak = 0
    min_available = (1 << 63) - 1
    code = 98
    started_utc = utc_now
    started_mono = time.monotonic()

    try:
        # Wait for at least 1.0 GiB free physical RAM before starting.
        wait_deadline = time.monotonic() + wait_seconds
        available = free_memory()
        while available < start_ram_floor and time.monotonic() < wait_deadline and not valorant_running():
            time.sleep(min(5.0, max(0.05, wait_deadline - time.monotonic())))
            available = free_memory()
        min_available = min(min_available, available)
        if valorant_running():
            reason = 'REFUSED: VALORANT game running'
        elif available < start_ram_floor:
            reason = 'available physical RAM below 1.0GiB start threshold'
        elif shutil.disk_usage(record_root).free < disk_floor:
            reason = f'REFUSED: free disk space below {disk_floor / (1024 ** 3):.1f} GiB'
        elif valorant_running():
            reason = 'REFUSED: VALORANT game running'
        else:
            turn_held = os.environ.get('MVM_GUARD_TURN') == 'held'
            if not turn_held:
                mutex = k32.CreateMutexW(None, 0, TURN)
                if not mutex:
                    raise OSError(ctypes.get_last_error(), 'CreateMutexW failed')
                wait_deadline = time.monotonic() + wait_seconds
                while True:
                    rem_ms = 0 if wait_seconds <= 0 else max(50, min(5000, int((wait_deadline - time.monotonic()) * 1000)))
                    state = k32.WaitForSingleObject(mutex, rem_ms)
                    if state in (0, 0x80):  # WAIT_OBJECT_0, WAIT_ABANDONED
                        held = True
                        break
                    if time.monotonic() >= wait_deadline or valorant_running():
                        break
            if valorant_running():
                reason = 'REFUSED: VALORANT game started while waiting'
            elif not held and not turn_held:
                reason = 'TIMEOUT waiting for offline/GPU mutex'
            else:
                started_utc = datetime.now(timezone.utc)
                started_mono = time.monotonic()
                with open(stdout_path, 'wb') as out_f, open(stderr_path, 'wb') as err_f:
                    proc = subprocess.Popen(
                        [exe_path, *arg_list],
                        stdout=out_f,
                        stderr=err_f,
                        creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0),
                    )
                low_since = None
                scarce_since = None
                while proc.poll() is None:
                    try:
                        proc.wait(timeout=0.15)
                        break
                    except subprocess.TimeoutExpired:
                        pass
                    if proc.poll() is not None:
                        break
                    ws, pws = _process_memory_bytes(getattr(proc, '_handle', None))
                    peak = max(peak, ws, pws)
                    available = free_memory()
                    min_available = min(min_available, available)
                    now = time.monotonic()
                    if available >= floor:
                        low_since = None
                    elif low_since is None:
                        low_since = now
                    if available >= floor // 2:
                        scarce_since = None
                    elif scarce_since is None:
                        scarce_since = now
                    if valorant_running():
                        reason = 'VALORANT game started'
                    elif now - started_mono > timeout:
                        reason = 'hard deadline'
                    elif ws > limit:
                        reason = 'own process RSS limit'
                    elif (low_since is not None and now - low_since > 60) or (scarce_since is not None and now - scarce_since > 20):
                        reason = 'available physical RAM floor'
                    elif shutil.disk_usage(record_root).free < disk_floor:
                        reason = f'free disk space below {disk_floor / (1024 ** 3):.1f} GiB'
                    if reason:
                        _terminate_tree(proc)
                        break
                ws, pws = _process_memory_bytes(getattr(proc, '_handle', None))
                peak = max(peak, ws, pws)
                if proc.poll() is None:
                    proc.wait()
                code = 97 if reason else int(proc.returncode)
    except Exception as error:
        reason = str(error)
        code = 98
    finally:
        if proc is not None and proc.poll() is None:
            _terminate_tree(proc)
        if held and mutex:
            k32.ReleaseMutex(mutex)
        if mutex:
            k32.CloseHandle(mutex)
        try:
            record = {
                'Exe': exe_path,
                'Arguments': arg_list,
                'StartedUtc': started_utc.isoformat().replace('+00:00', 'Z'),
                'Seconds': round(time.monotonic() - started_mono, 2),
                'PeakWorkingSetBytes': peak,
                'MinimumAvailablePhysicalBytes': min_available,
                'ProcessLimitBytes': limit,
                'AvailableFloorBytes': floor,
                'TimeoutSeconds': timeout,
                'ExitCode': code,
                'AbortReason': reason,
                'Stdout': str(stdout_path),
                'Stderr': str(stderr_path),
            }
            write_json(records / f'{run_id}.json', record, overwrite=True)
        except OSError:
            pass

    lines = []
    for path in (stdout_path, stderr_path):
        if path.is_file():
            try:
                lines.extend(path.read_text(encoding='utf-8', errors='replace').splitlines())
            except OSError:
                pass
    if reason:
        lines.append(f'GUARD: {reason}')
    lines.append(f'exit={code}')
    if reason and code in (97, 98):
        for text, outside_reason in OUTSIDE:
            if text in reason:
                raise Stopped(outside_reason)
    return code, lines


def run_locked(exe, arguments, timeout_minutes=60):
    """Runs exe under the process guard (machine-wide mutex shared with the GPU checks). Returns (exit code, output lines);
    raises Stopped when the guard ended or refused it for a reason outside the run."""
    if not RUN_LOCKED.is_file():
        raise SystemExit(f'MVM_RUN_LOCKED must point to an existing run-locked.ps1 file: {RUN_LOCKED}')
    if not Path(exe).is_file():
        raise SystemExit(f'MapKit executable does not exist: {exe}')
    if valorant_running():
        raise Stopped(OUTSIDE[0][1])
    if os.name == 'nt' and os.environ.get('MVM_USE_PS_GUARD') != '1' and subprocess.run is _REAL_SUBPROCESS_RUN:
        return _run_locked_native(exe, arguments, timeout_minutes)
    return _run_locked_ps(exe, arguments, timeout_minutes)


# One export needs about half a gigabyte and one or two cores. The next one is started only while this much memory is free, so a PC
# that is used for something else meanwhile falls back to one at a time.
AT_ONCE = max(1, min(6, (os.cpu_count() or 2) // 2))
FREE_FOR_ANOTHER = 1_600_000_000
SECONDS_BETWEEN_STARTS = 0.05
TURN = 'Global\\MVM-Dolly-Pass-GPU'  # the mutex of run-locked.ps1


def free_memory():
    if os.name != 'nt':
        return 0
    k32, _ = _win32()
    status = _MEMORYSTATUSEX(length=ctypes.sizeof(_MEMORYSTATUSEX))
    return status.free if k32.GlobalMemoryStatusEx(ctypes.byref(status)) else 0


_turn_local = threading.local()


class Turn:
    """Holds the guard's machine-wide mutex for a group of programs of this run. Each still runs under the guard, with its own limits."""
    def __init__(self, seconds=900):
        self.seconds, self.api, self.lock, self._owned = seconds, None, None, False

    def __enter__(self):
        depth = getattr(_turn_local, 'depth', 0)
        if depth > 0:
            _turn_local.depth = depth + 1
            return self
        if os.name == 'nt':
            api = ctypes.WinDLL('kernel32', use_last_error=True)
            api.CreateMutexW.restype = ctypes.c_void_p
            api.CreateMutexW.argtypes = (ctypes.c_void_p, ctypes.c_int, ctypes.c_wchar_p)
            api.WaitForSingleObject.argtypes = (ctypes.c_void_p, ctypes.c_uint32)
            api.ReleaseMutex.argtypes = api.CloseHandle.argtypes = (ctypes.c_void_p,)
            lock, until = api.CreateMutexW(None, 0, TURN), time.monotonic() + self.seconds
            while api.WaitForSingleObject(lock, 2000) not in (0, 0x80):  # 0x80: the program that held it was ended
                if valorant_running() or time.monotonic() > until:
                    api.CloseHandle(lock)
                    raise Stopped(OUTSIDE[0][1] if valorant_running() else OUTSIDE[2][1])
            self.api, self.lock = api, lock
        os.environ['MVM_GUARD_TURN'] = 'held'
        _turn_local.depth = 1
        self._owned = True
        return self

    def __exit__(self, *_):
        depth = getattr(_turn_local, 'depth', 0)
        if not self._owned:
            if depth > 1:
                _turn_local.depth = depth - 1
            return
        self._owned = False
        _turn_local.depth = 0
        os.environ.pop('MVM_GUARD_TURN', None)
        if self.lock:
            self.api.ReleaseMutex(self.lock)
            self.api.CloseHandle(self.lock)


def side_by_side(items, work, done):
    """work(item) for every item, several at once while the PC has room; done(item, result) here in the calling thread, as each one ends.
    After the first exception nothing new is started; it is raised once those under way have ended."""
    waiting, running, problem, last = deque(items), {}, None, 0.0
    if AT_ONCE == 1 or len(waiting) < 2:
        for item in waiting:
            done(item, work(item))
        return
    with Turn(), ThreadPoolExecutor(AT_ONCE) as pool:
        while running or (waiting and not problem):
            while waiting and not problem and (not running or len(running) < AT_ONCE and time.monotonic() - last >= SECONDS_BETWEEN_STARTS
                                               and free_memory() >= FREE_FOR_ANOTHER):
                item, last = waiting.popleft(), time.monotonic()
                running[pool.submit(work, item)] = item
            remaining = SECONDS_BETWEEN_STARTS - (time.monotonic() - last)
            poll = max(0.01, remaining) if (waiting and not problem and len(running) < AT_ONCE and remaining > 0) else 0.5
            for future in wait(running, timeout=poll, return_when=FIRST_COMPLETED).done:
                item = running.pop(future)
                try:
                    done(item, future.result())
                except BaseException as error:  # SystemExit is how the stages say that something failed
                    problem = problem or error
    if problem:
        raise problem


def run_native(exe, arguments, timeout_minutes=60):
    """Check the native input paths before passing them to the existing process guard."""
    problems = []
    for setting, path, kind, description in (
            ('MVM_PAKS', PAKS, 'directory', 'the installed Paks directory'),
            ('MVM_USMAP', USMAP, 'file', 'the mapping file for the installed game build'),
            ('MVM_BUNDLE', BUNDLE, 'directory', 'the native tool bundle directory')):
        if path is None:
            problems.append(f'Set {setting} to {description}')
        elif not (path.is_dir() if kind == 'directory' else path.is_file()):
            problems.append(f'{setting} must point to an existing {kind}: {path}')
    if problems:
        raise SystemExit('MapKit native inputs are unavailable.\n' + '\n'.join(problems))
    return run_locked(exe, [BUNDLE, PAKS, USMAP, *arguments], timeout_minutes)


class PersistentNativeServer:
    """Keeps a single native exporter process alive in --server JSONL mode under the same machine mutex,
    VALORANT check, RSS limit and disk/RAM guard as run_locked, amortizing CUE4Parse mount cost across
    many sequential rounds/jobs. Falls back cleanly on close or error."""

    def __init__(self, exe, output_root, startup_timeout=180):
        self.exe = plain_path(Path(exe).resolve())
        self.output_root = plain_path(Path(output_root))
        self.startup_timeout = startup_timeout
        self.proc = None
        self._turn = None
        self._watchdog_stop = threading.Event()
        self._watchdog_thread = None
        self._stderr_lines = []
        self._stderr_thread = None
        self._abort_reason = None
        self._peak_ws = 0
        self._min_avail = (1 << 63) - 1
        self._lock = threading.Lock()
        self._limit = int(os.environ.get('MVM_MEMORY_LIMIT_BYTES') or 1342177280)
        self._floor = int(os.environ.get('MVM_AVAILABLE_RAM_FLOOR') or 419430400)
        self._disk_floor = int(os.environ.get('MVM_FREE_DISK_FLOOR') or 16106127360)
        self._record_root = Path(os.environ.get('MVM_TASK5') or plain_path(TASK5))
        self._records = self._record_root / 'run-records'
        self._records.mkdir(parents=True, exist_ok=True)
        self._started_utc = None
        self._started_mono = 0.0
        self._jobs_run = 0

    def __enter__(self):
        self.start()
        return self

    def __exit__(self, *_):
        self.close()

    @property
    def alive(self):
        return self.proc is not None and self.proc.poll() is None and self._abort_reason is None

    def start(self):
        if self.alive:
            return
        if not Path(self.exe).is_file():
            raise SystemExit(f'MapKit executable does not exist: {self.exe}')
        for setting, path, kind, description in (
                ('MVM_PAKS', PAKS, 'directory', 'the installed Paks directory'),
                ('MVM_USMAP', USMAP, 'file', 'the mapping file for the installed game build'),
                ('MVM_BUNDLE', BUNDLE, 'directory', 'the native tool bundle directory')):
            if path is None or not (path.is_dir() if kind == 'directory' else path.is_file()):
                raise SystemExit(f'MapKit native inputs are unavailable: {setting} ({description})')
        if valorant_running():
            raise Stopped(OUTSIDE[0][1])
        wait_seconds = int(os.environ.get('MVM_WAIT_SECONDS') or 900)
        wait_deadline = time.monotonic() + wait_seconds
        available = free_memory()
        while os.name == 'nt' and available < 1073741824 and time.monotonic() < wait_deadline and not valorant_running():
            time.sleep(min(5.0, max(0.05, wait_deadline - time.monotonic())))
            available = free_memory()
        if valorant_running():
            raise Stopped(OUTSIDE[0][1])
        if os.name == 'nt' and available < 1073741824:
            raise Stopped(OUTSIDE[1][1])
        if shutil.disk_usage(self._record_root).free < self._disk_floor:
            raise Stopped(OUTSIDE[3][1])

        if os.environ.get('MVM_GUARD_TURN') != 'held':
            self._turn = Turn(seconds=wait_seconds)
            self._turn.__enter__()

        self._abort_reason = None
        self._peak_ws = 0
        self._min_avail = available
        self._stderr_lines = []
        self._watchdog_stop.clear()
        self._started_utc = datetime.now(timezone.utc)
        self._started_mono = time.monotonic()
        self._jobs_run = 0

        cmd = [self.exe, plain_path(BUNDLE), plain_path(PAKS), plain_path(USMAP), '--server', self.output_root]
        self.proc = subprocess.Popen(
            cmd,
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            encoding='utf-8',
            errors='replace',
            bufsize=1,
            creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0),
        )
        self._stderr_thread = threading.Thread(target=self._drain_stderr, daemon=True)
        self._stderr_thread.start()
        self._watchdog_thread = threading.Thread(target=self._watchdog, daemon=True)
        self._watchdog_thread.start()

        # Wait for SERVER_READY
        deadline = time.monotonic() + self.startup_timeout
        startup_lines = []
        while True:
            if time.monotonic() > deadline:
                self._abort_reason = 'hard deadline'
                self._kill()
                raise RuntimeError(f'{Path(self.exe).name} --server timed out during mount')
            line = self.proc.stdout.readline()
            if not line:
                rc = self.proc.wait()
                self._check_abort_stopped()
                raise RuntimeError(f'{Path(self.exe).name} --server exited before ready (exit {rc}): ' + ' | '.join((startup_lines + self._stderr_lines)[-6:]))
            text = line.rstrip('\r\n')
            if text.startswith('SERVER_READY'):
                return
            startup_lines.append(text)

    def _drain_stderr(self):
        proc = self.proc
        if proc is None or proc.stderr is None:
            return
        try:
            for line in proc.stderr:
                self._stderr_lines.append(line.rstrip('\r\n'))
        except OSError:
            pass

    def _watchdog(self):
        low_since = None
        scarce_since = None
        while not self._watchdog_stop.wait(0.2):
            proc = self.proc
            if proc is None or proc.poll() is not None:
                break
            if os.name == 'nt':
                ws, pws = _process_memory_bytes(getattr(proc, '_handle', None))
                self._peak_ws = max(self._peak_ws, ws, pws)
                available = free_memory()
                self._min_avail = min(self._min_avail, available)
                now = time.monotonic()
                if available >= self._floor:
                    low_since = None
                elif low_since is None:
                    low_since = now
                if available >= self._floor // 2:
                    scarce_since = None
                elif scarce_since is None:
                    scarce_since = now
                reason = None
                if valorant_running():
                    reason = 'VALORANT game started'
                elif ws > self._limit:
                    reason = 'own process RSS limit'
                elif (low_since is not None and now - low_since > 60) or (scarce_since is not None and now - scarce_since > 20):
                    reason = 'available physical RAM floor'
                elif shutil.disk_usage(self._record_root).free < self._disk_floor:
                    reason = f'free disk space below {self._disk_floor / (1024 ** 3):.1f} GiB'
                if reason:
                    self._abort_reason = reason
                    _terminate_tree(proc)
                    break

    def _check_abort_stopped(self):
        reason = self._abort_reason
        if not reason:
            return
        for text, outside_reason in OUTSIDE:
            if text in reason:
                raise Stopped(outside_reason)

    def _kill(self):
        self._watchdog_stop.set()
        if self.proc is not None:
            _terminate_tree(self.proc)

    def request(self, payload, timeout_minutes=30, on_line=None):
        """Send one JSONL job request and return (exit_code, output_lines)."""
        with self._lock:
            if valorant_running():
                raise Stopped(OUTSIDE[0][1])
            if not self.alive:
                self.start()
            job_start = time.monotonic()
            lines = []
            try:
                self.proc.stdin.write(json.dumps(payload, ensure_ascii=False) + '\n')
                self.proc.stdin.flush()
            except OSError as exc:
                self._kill()
                self._check_abort_stopped()
                return 98, [str(exc), *self._stderr_lines[-8:]]

            deadline = job_start + max(1, int(timeout_minutes)) * 60
            while True:
                if time.monotonic() > deadline:
                    self._abort_reason = 'hard deadline'
                    self._kill()
                    return 97, [*lines, 'GUARD: hard deadline', 'exit=97']
                line = self.proc.stdout.readline()
                if not line:
                    rc = self.proc.wait()
                    self._watchdog_stop.set()
                    self._check_abort_stopped()
                    out_lines = [*lines, *self._stderr_lines[-10:]]
                    if self._abort_reason:
                        out_lines.append(f'GUARD: {self._abort_reason}')
                        return 97, [*out_lines, 'exit=97']
                    return (rc if rc is not None else 1), [*out_lines, f'exit={rc}']
                text = line.rstrip('\r\n')
                if text.startswith('JOB_DONE '):
                    self._jobs_run += 1
                    try:
                        meta = json.loads(text[len('JOB_DONE '):])
                        code = int(meta.get('exit', 0))
                        if meta.get('error'):
                            lines.append(str(meta['error']))
                    except (ValueError, TypeError):
                        code = 1
                    if code == 3:
                        raise Stopped(OUTSIDE[0][1])
                    lines.append(f'exit={code}')
                    return code, lines
                lines.append(text)
                if on_line is not None:
                    on_line(text)

    def close(self):
        proc = self.proc
        self.proc = None
        exit_code = 0
        if proc is not None:
            try:
                if proc.poll() is None and proc.stdin is not None:
                    try:
                        proc.stdin.write('{"cmd":"quit"}\n')
                        proc.stdin.flush()
                        proc.stdin.close()
                    except OSError:
                        pass
                    try:
                        proc.wait(timeout=30)
                    except subprocess.TimeoutExpired:
                        _terminate_tree(proc)
                exit_code = int(proc.returncode or 0)
            finally:
                self._watchdog_stop.set()
                if self._watchdog_thread is not None:
                    self._watchdog_thread.join(timeout=2)
                if self._stderr_thread is not None:
                    self._stderr_thread.join(timeout=2)
                try:
                    if self._started_utc is not None:
                        utc_now = self._started_utc
                        run_id = f'{Path(self.exe).name}-server-{utc_now.strftime("%Y%m%dT%H%M%S")}{utc_now.microsecond // 1000:03d}-{os.getpid()}'
                        record = {
                            'Exe': self.exe,
                            'Arguments': [plain_path(BUNDLE), plain_path(PAKS), plain_path(USMAP), '--server', self.output_root, f'jobs={self._jobs_run}'],
                            'StartedUtc': utc_now.isoformat().replace('+00:00', 'Z'),
                            'Seconds': round(time.monotonic() - self._started_mono, 2),
                            'PeakWorkingSetBytes': self._peak_ws,
                            'MinimumAvailablePhysicalBytes': self._min_avail,
                            'ProcessLimitBytes': self._limit,
                            'AvailableFloorBytes': self._floor,
                            'TimeoutSeconds': 0,
                            'ExitCode': 97 if self._abort_reason else exit_code,
                            'AbortReason': self._abort_reason,
                        }
                        write_json(self._records / f'{run_id}.json', record, overwrite=True)
                except OSError:
                    pass
        if self._turn is not None:
            turn, self._turn = self._turn, None
            turn.__exit__(None, None, None)


def material_item(path):
    """One material for the exporter: its parameters with what it takes from the instances it is made from, and their pictures."""
    return dict(kind='material_instance', path=path, textures=True, inherited=True)


def object_name(package_path):
    """'ShooterGame/Content/A/B/Foo.uasset' -> 'Foo'."""
    return package_path.rsplit('/', 1)[-1].rsplit('.', 1)[0]


def logical(package_path):
    """'ShooterGame/Content/A/Foo.uasset' -> 'ShooterGame/Content/A/Foo' (export tree stem)."""
    return package_path[:-7] if package_path.endswith('.uasset') else package_path


def game_ref_to_logical(ref):
    """'/Game/A/B/Foo.Foo' -> 'ShooterGame/Content/A/B/Foo'; '/Engine/X.X' -> 'Engine/Content/X'."""
    p = ref.split('.')[0]
    if p.startswith('/Game/'):
        return 'ShooterGame/Content/' + p[6:]
    if p.startswith('/Engine/'):
        return 'Engine/Content/' + p[8:]
    return p.lstrip('/')


def python_exe():
    return sys.executable
