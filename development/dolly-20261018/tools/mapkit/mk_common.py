"""Shared configuration and helpers for mapkit (stdlib only).

Paths default to this machine's task-5 layout and can be overridden with environment variables (MVM_TASK5, MVM_PAKS,
MVM_BUNDLE, MVM_USMAP, MVM_RUN_LOCKED, MVM_AGENT_EXPORT, MVM_MAP_CENSUS, MVM_SCENECHECK, MVM_ENGINE_SHAPES). Nothing here touches the game install except
through the two approved, read-only tools, and both always run under run-locked.ps1 (machine-wide mutex, refuses while
VALORANT runs)."""
import hashlib
import json
import os
import re
import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
TASK5 = Path(os.environ.get('MVM_TASK5', r'C:\Users\USER\Documents\Codex\2026-10-13\task-5'))
PAKS = Path(os.environ.get('MVM_PAKS', r'E:\Riot Games\VALORANT\live\ShooterGame\Content\Paks'))
BUNDLE = Path(os.environ.get('MVM_BUNDLE', str(TASK5 / 'approved-fmodel' / 'bundle')))
USMAP = Path(os.environ.get('MVM_USMAP', str(TASK5 / 'mapping-trial' / 'VALORANT_13.06_format4_no_version_metadata.usmap')))
RUN_LOCKED = Path(os.environ.get('MVM_RUN_LOCKED', str(TASK5 / 'bodies-pass-20261018' / 'run-locked.ps1')))
AGENT_EXPORT = Path(os.environ.get('MVM_AGENT_EXPORT', str(TASK5 / 'agent-vfx-pass-20261019' / 'AgentAssetExport' / 'bin-plus' / 'AgentAssetExport.exe')))
MAP_CENSUS = Path(os.environ.get('MVM_MAP_CENSUS', str(HERE / 'MapCensus' / 'bin' / 'Release' / 'net10.0' / 'MapCensus.exe')))
ENGINE_SHAPE_LIBRARY = Path(os.environ.get('MVM_ENGINE_SHAPES', str(TASK5 / 'map-pitt-pass' / 'engine-shapes' / 'engine-shapes.json')))
SCENECHECK = Path(os.environ.get('MVM_SCENECHECK', str(HERE / 'SceneCheck' / 'bin' / 'Release' / 'net10.0' / 'SceneCheck.exe')))


def log(*parts):
    print(*parts, flush=True)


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
    """The game itself (same names run-locked.ps1 waits on); the exporters additionally refuse any VALORANT* process."""
    out = subprocess.run(['tasklist', '/FO', 'CSV', '/NH'], capture_output=True, text=True).stdout.upper()
    return '"VALORANT.EXE"' in out or '"VALORANT-WIN64-SHIPPING.EXE"' in out


def valorant_named_processes():
    """Every process whose name contains VALORANT (what the approved exporters refuse on). Besides the game this includes
    the Studio app itself (VALORANT-MVM-*.exe) while another stream runs its checks."""
    rows = subprocess.run(['tasklist', '/FO', 'CSV', '/NH'], capture_output=True, text=True).stdout.splitlines()
    return sorted({r.split('","')[0].strip('"') for r in rows if 'VALORANT' in r.split('","')[0].upper()})


def run_locked(exe, arguments, timeout_minutes=60):
    """Runs exe under run-locked.ps1 (machine-wide mutex shared with the GPU checks). Returns (exit code, output lines)."""
    if valorant_running():
        raise SystemExit('VALORANT is running: refusing (run-locked.ps1 would wait/refuse too)')
    quote = lambda s: "'" + str(s).replace("'", "''") + "'"
    command = f"& {quote(RUN_LOCKED)} -Exe {quote(exe)} -Arguments @({','.join(quote(a) for a in arguments)}) -TimeoutMinutes {int(timeout_minutes)}"
    result = subprocess.run(['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-Command', command],
                            capture_output=True, text=True, timeout=timeout_minutes * 60 + 600)
    lines = (result.stdout or '').splitlines() + (result.stderr or '').splitlines()
    code = None
    for line in lines:
        m = re.match(r'^\ufeff?exit=(-?\d+)', line.strip())
        if m:
            code = int(m.group(1))
            break
    return code, lines  # None: run-locked.ps1 printed no exit code (read the tool's own provenance instead)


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
