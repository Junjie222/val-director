"""Make a new, complete hash-pinned offline preparation tools bundle.

This does not build, install, fetch, or run a decoder. Supply an already-built
BoundedReplayDecoder directory and an installed Python interpreter explicitly.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import sys
import time
import uuid


SCRIPTS = (
    'prepare_replay.py', 'prepare_match.py', 'build_stream_match.py', 'validate_stream_match.py',
    'build_stream_weapon_state.py', 'build_stream_recorded_effects.py', 'build_stream_movement_state.py', 'native_weapon_states.py', 'build_stream_abilities.py', 'build_stream_abilities_layer.py', 'build_stream_layers.py', 'stage_replay_pack.py',
    'build_flat_map.py', 'envelope_events.py', 'demo_inventory.py',
)
# Packed when the source folder has them.
OPTIONAL_SCRIPTS = ('build_stream_cosmetics.py',)
DECODER_REQUIRED = (
    'BoundedReplayDecoder.exe', 'BoundedReplayDecoder.dll',
    'BoundedReplayDecoder.deps.json', 'BoundedReplayDecoder.runtimeconfig.json',
    'Microsoft.Extensions.DependencyInjection.Abstractions.dll',
    'Microsoft.Extensions.Logging.Abstractions.dll', 'OozSharp.dll',
    'Replay.Encoding.dll', 'Replay.Models.dll', 'Replay.Unreal.dll',
    'Replay.Valorant.dll',
)


def sha256(path):
    digest = hashlib.sha256()
    with Path(path).open('rb') as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b''):
            digest.update(block)
    return digest.hexdigest()


def repository_root():
    for path in Path(__file__).resolve().parents:
        if (path / 'ValorantDirector.csproj').is_file():
            return path
    raise ValueError('tools must be inside the repository')


def within(root, path):
    path = Path(path).resolve()
    if path == root or not path.is_relative_to(root):
        raise ValueError('path must stay inside the repository: ' + str(path))
    return path


def package(out, decoder_dir, python, scripts_dir=None, *, python_dir=None, workspace_root=None):
    root = Path(workspace_root).resolve(strict=True) if workspace_root else repository_root()
    if not root.is_dir() or root == Path(root.anchor):
        raise ValueError('packaging root must be an existing non-volume directory')
    out = within(root, out)
    decoder_dir = within(root, decoder_dir)
    scripts_dir = within(root, scripts_dir or Path(__file__).parent)
    python = Path(python).resolve(strict=True) if python_dir is None else Path(python_dir).resolve(strict=True) / 'python.exe'
    if not python.is_file():
        raise ValueError('Python must be an installed interpreter file')
    if out.exists():
        raise ValueError('bundle output must be new: ' + str(out))
    sources = []
    portable = python_dir is not None
    if portable:
        runtime = Path(python_dir).resolve(strict=True)
        required = {'python.exe', 'python312.dll', 'python312.zip', 'python312._pth', 'LICENSE.txt'}
        if not required.issubset(file.name for file in runtime.iterdir() if file.is_file()):
            raise ValueError('embedded Python312 runtime or LICENSE.txt missing')
        for file in sorted(runtime.iterdir()):
            if file.is_symlink() or getattr(file.lstat(), 'st_file_attributes', 0) & 0x400:
                raise ValueError('embedded Python runtime contains reparse point')
            if not file.is_file() or file.suffix.lower() not in ('.exe', '.dll', '.pyd', '.zip', '._pth', '.txt', '.cat'):
                raise ValueError('embedded runtime must contain only reviewed top-level runtime files')
            sources.append((file, 'python/' + file.name))
        paths = (runtime / 'python312._pth').read_text(encoding='utf-8').splitlines()
        if any(line.strip() and not line.lstrip().startswith('#') and line.strip() not in ('python312.zip', '.') for line in paths):
            raise ValueError('embedded Python search path must be isolated; no site packages or external paths')

    for name in (*SCRIPTS, *(name for name in OPTIONAL_SCRIPTS if (scripts_dir / name).is_file())):
        path = within(root, scripts_dir / name)
        if not path.is_file():
            raise ValueError('missing preparation script: ' + name)
        sources.append((path, name))
    for name in DECODER_REQUIRED:
        path = within(root, decoder_dir / name)
        if not path.is_file():
            raise ValueError('missing decoder dependency: ' + name)
        sources.append((path, 'decoder/' + name))
    # Pin all runtime files, including additional native runtime dependencies.
    required = set(DECODER_REQUIRED)
    for path in sorted(decoder_dir.rglob('*')):
        if path.is_file() and path.relative_to(decoder_dir).as_posix() not in required and path.suffix.lower() != '.pdb':
            sources.append((within(root, path), 'decoder/' + path.relative_to(decoder_dir).as_posix()))
    if out.is_relative_to(decoder_dir) or out.is_relative_to(scripts_dir):
        raise ValueError('bundle output must be separate from input directories')
    out.parent.mkdir(parents=True, exist_ok=True)
    staging = out.with_name('.' + out.name + '.staging-' + uuid.uuid4().hex)
    staging.mkdir()
    try:
        files = []
        for source, rel in sorted(sources, key=lambda item: item[1]):
            before = sha256(source)
            target = staging / rel
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(source, target)
            if before != sha256(target) or before != sha256(source):
                raise ValueError('copy verification failed: ' + rel)
            files.append({'path': rel, 'sha256': before})
        pins = {row['path']: row for row in files}
        python_pin = {'path': 'python/python.exe' if portable else str(python), 'sha256': sha256(python)}
        # Path-independent version, including interpreter and every runtime dependency.
        identity = {'python_sha256': python_pin['sha256'], 'files': files}
        version = hashlib.sha256(json.dumps(identity, sort_keys=True, separators=(',', ':')).encode()).hexdigest()
        manifest = {
            'schema': 'mvm-replay-preparation-tools-1', 'version': version,
            'python': python_pin, 'worker': pins['prepare_replay.py'],
            'decoder': pins['decoder/BoundedReplayDecoder.exe'], 'files': files,
        }
        (staging / 'preparation-tools.json').write_text(json.dumps(manifest, indent=2) + '\n', encoding='utf-8')
        if out.exists():
            raise ValueError('bundle output appeared during packaging')
        # Windows executable scanners can briefly hold a new bundle directory.
        # Retry only this atomic rename, with no replacement of another owner.
        delays = iter((.05, .1, .2, .4))
        while True:
            try:
                os.rename(staging, out)
                break
            except PermissionError:
                delay = next(delays, None)
                if delay is None or out.exists() or not staging.exists():
                    raise
                time.sleep(delay)
                if out.exists() or not staging.exists():
                    raise
        return manifest
    finally:
        if staging.exists():
            shutil.rmtree(staging)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--out', required=True)
    parser.add_argument('--decoder-dir', required=True)
    parser.add_argument('--python', default=sys.executable)
    parser.add_argument('--scripts-dir')
    parser.add_argument('--python-dir', help='Reviewed extracted Python 3.12 embedded runtime including LICENSE.txt')
    parser.add_argument('--workspace-root', help='Explicit owned packaging root; output must stay beneath it')
    args = parser.parse_args()
    manifest = package(args.out, args.decoder_dir, args.python, args.scripts_dir, python_dir=args.python_dir, workspace_root=args.workspace_root)
    print(json.dumps({'bundle': str(Path(args.out).resolve()), 'version': manifest['version'], 'files': len(manifest['files'])}))


if __name__ == '__main__':
    main()
