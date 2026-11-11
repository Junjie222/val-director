"""Synthetic, offline tests for the read-only pre-alpha prerequisite report."""
import argparse
import hashlib
import json
import subprocess
from pathlib import Path


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('root')
    args = ap.parse_args()
    root = Path(args.root).resolve()
    root.mkdir(parents=True, exist_ok=False)
    app = root / 'app'
    app.mkdir()
    game = root / 'game' / 'ShooterGame' / 'Content' / 'Paks'
    game.mkdir(parents=True)
    (game / 'sample.utoc').write_bytes(b'not parsed')
    (game / 'sample.ucas').write_bytes(b'not parsed')
    script = Path(__file__).with_name('Test-PrealphaPrerequisites.ps1')
    cases = []

    def snapshot():
        return {str(p.relative_to(root)): (p.stat().st_size, p.stat().st_mtime_ns)
                for p in root.rglob('*') if p.is_file()}

    def check(name):
        before = snapshot()
        result = subprocess.run(['pwsh', '-NoProfile', '-File', str(script), '-AppRoot', str(app),
                                 '-GameRoot', str(root / 'game'), '-ReplayBuild', '13.09'],
                                text=True, capture_output=True, timeout=30)
        assert result.returncode == 0, result.stderr
        report = json.loads(result.stdout)
        assert before == snapshot(), 'preflight mutated files'
        assert report['read_only'] is True and report['release_ready'] is False
        assert report['replay_parser']['support'] == 'not_tested'
        assert report['game_installation']['archive_contents'] == 'not_read'
        assert report['game_installation']['archive_pairs'] == 1
        cases.append(name)
        return report

    assert check('missing-bundle')['preparation_bundle']['status'] == 'missing'
    bundle = app / 'replay-tools'
    bundle.mkdir()
    pins = []
    for name in ('python/python.exe', 'prepare_replay.py', 'decoder/BoundedReplayDecoder.exe'):
        p = bundle / name
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_bytes(b'inert synthetic fixture')
        pins.append({'path': name, 'sha256': hashlib.sha256(p.read_bytes()).hexdigest()})
    manifest = {'schema': 'mvm-replay-preparation-tools-1', 'version': 'a' * 64,
                'python': pins[0], 'worker': pins[1], 'decoder': pins[2], 'files': pins.copy()}
    manifest_path = bundle / 'preparation-tools.json'

    def save():
        manifest_path.write_text(json.dumps(manifest))

    save()
    assert check('pins-are-not-parser-proof')['preparation_bundle']['status'] == 'pins_verified'
    manifest['files'].append(pins[0])
    save()
    assert check('duplicate-pin-rejected')['preparation_bundle']['status'] != 'pins_verified'
    manifest['files'] = pins.copy()
    manifest['python'] = {'path': '../outside.exe', 'sha256': '0' * 64}
    save()
    assert check('escape-rejected')['preparation_bundle']['status'] != 'pins_verified'
    manifest['python'] = pins[0]
    save()
    (bundle / pins[1]['path']).write_bytes(b'tampered')
    assert check('hash-mismatch-rejected')['preparation_bundle']['status'] != 'pins_verified'
    (bundle / pins[1]['path']).write_bytes(b'inert synthetic fixture')
    maps = app / 'packs' / 'maps' / 'Example'
    maps.mkdir(parents=True)
    (maps / 'map-manifest.json').write_text(json.dumps({'schema': 'mvm-map-pack-1', 'codename': 'Example',
        'scene': {'file': 'scene.glb', 'sha256': 'a' * 64}, 'placeholder': False}))
    report = check('missing-map-payload')
    assert report['asset_candidates'][0]['status'] == 'incomplete'
    (maps / 'scene.glb').write_bytes(b'not parsed')
    report = check('map-presence-is-not-compatibility')
    assert report['asset_candidates'][0]['status'] == 'candidate_present'
    assert report['asset_candidates'][0]['replay_builds'] == []
    (maps / 'map-manifest.json').write_text(json.dumps({'schema': 'mvm-map-pack-1', 'codename': 'Example',
        'scene': {'file': '../../../../outside.glb', 'sha256': 'a' * 64}}))
    report = check('asset-path-escape-rejected')
    assert report['asset_candidates'][0]['invalid_references'] == 1
    print(json.dumps({'checks': len(cases), 'failed': 0, 'cases': cases}))


if __name__ == '__main__':
    main()
