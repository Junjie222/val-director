"""Shared configuration and helpers for mapkit (stdlib only).

Native stages require MVM_PAKS and a build-matched MVM_USMAP. Support files default inside the workspace and can be
overridden by the existing environment settings. MVM_TASK5 remains the artifact-root override. Native reads always run
under run-locked.ps1 (machine-wide mutex, refuses while VALORANT runs)."""
import hashlib
import json
import os
import re
import subprocess
import sys
from pathlib import Path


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


def valorant_running():
    """The two game executables only; Studio names do not count as the game."""
    out = subprocess.run(['tasklist', '/FO', 'CSV', '/NH'], capture_output=True, text=True, errors='replace').stdout.upper()
    return '"VALORANT.EXE"' in out or '"VALORANT-WIN64-SHIPPING.EXE"' in out


def valorant_named_processes():
    """Exact game executable names reported by tasklist."""
    rows = subprocess.run(['tasklist', '/FO', 'CSV', '/NH'], capture_output=True, text=True, errors='replace').stdout.splitlines()
    return sorted({r.split('","')[0].strip('"') for r in rows if r.split('","')[0].strip('"').upper() in ('VALORANT.EXE', 'VALORANT-WIN64-SHIPPING.EXE')})


class Stopped(SystemExit):
    """Something outside the run ended it: the game was started, the PC is full or busy. The same command goes on later."""


# What the guard says when it did not start a program or ended it, and what that means to the person waiting.
OUTSIDE = (('VALORANT game', 'VALORANT is running. Close the game first.'), ('physical RAM', 'The PC has too little free memory.'),
           ('offline/GPU mutex', 'Another map tool or a render is still working on this PC.'), ('free disk space', 'The drive has too little free space.'))


def run_locked(exe, arguments, timeout_minutes=60):
    """Runs exe under run-locked.ps1 (machine-wide mutex shared with the GPU checks). Returns (exit code, output lines);
    raises Stopped when the guard ended or refused it for a reason outside the run."""
    if not RUN_LOCKED.is_file():
        raise SystemExit(f'MVM_RUN_LOCKED must point to an existing run-locked.ps1 file: {RUN_LOCKED}')
    if not Path(exe).is_file():
        raise SystemExit(f'MapKit executable does not exist: {exe}')
    if valorant_running():
        raise Stopped(OUTSIDE[0][1])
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
