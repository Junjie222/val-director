"""CPU-only decoder ownership tests; pass the source-built executable and a fresh test root."""
import argparse
import json
import os
from pathlib import Path
import subprocess


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('decoder')
    parser.add_argument('root')
    args = parser.parse_args()
    decoder = Path(args.decoder).resolve(strict=True)
    root = Path(args.root).resolve()
    root.mkdir(parents=True, exist_ok=False)
    app = root / 'owned'
    app.mkdir()
    source = root / 'not-a-replay.vrf'
    source.write_bytes(b'not a replay')
    results = []

    def run(name, output, owned, expected, message):
        env = dict(os.environ)
        env.pop('MVM_PREPARATION_APP_ROOT', None)
        if owned is not None:
            env['MVM_PREPARATION_APP_ROOT'] = str(owned)
        result = subprocess.run([str(decoder), 'metadata', str(source), str(output)],
                                env=env, capture_output=True, text=True, timeout=15)
        passed = result.returncode == expected and message in result.stderr
        results.append({'name': name, 'passed': passed, 'exit': result.returncode})
        if not passed:
            raise AssertionError(name + ': ' + result.stdout + result.stderr)

    run('explicit-root-required', app / 'missing-root', None, 2, 'MVM_PREPARATION_APP_ROOT')
    run('outside-root-rejected', root / 'outside', app, 2, 'explicit preparation root')
    run('root-itself-rejected', app, app, 2, 'explicit preparation root')
    run('volume-root-rejected', app / 'volume', Path(root.anchor), 2, 'explicit preparation root')
    existing = app / 'existing'
    existing.mkdir()
    sentinel = existing / 'sentinel'
    sentinel.write_text('unchanged')
    run('existing-output-rejected', existing, app, 2, 'must be new')
    assert sentinel.read_text() == 'unchanged'
    assert not (root / 'outside').exists()
    assert not (app / 'missing-root').exists()
    assert not (app / 'volume').exists()
    print(json.dumps({'checks': len(results), 'failed': 0, 'results': results}))


if __name__ == '__main__':
    main()
