"""Which replay versions decode, which are tried and which are refused. Uses copies of one small replay of a known version whose
version text is edited; needs the built decoder, that replay and a fresh test root."""
import argparse
import concurrent.futures
import gzip
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess

PREFIX = '++Ares-Core+release-'


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('decoder')
    parser.add_argument('replay', help='a small 13.01 replay')
    parser.add_argument('root')
    args = parser.parse_args()
    decoder, root = Path(args.decoder).resolve(strict=True), Path(args.root).resolve()
    root.mkdir(parents=True, exist_ok=False)
    raw = Path(args.replay).read_bytes()
    found = re.findall(rb'\+\+Ares-Core\+release-\d\d\.\d\d', raw)
    assert found == [(PREFIX + '13.01').encode()], 'the replay must name version 13.01 exactly once'
    env = dict(os.environ, MVM_PREPARATION_APP_ROOT=str(root))
    results = []

    def check(name, passed, detail=''):
        results.append(name)
        if not passed:
            raise AssertionError(name + ': ' + str(detail))

    def run(mode, version, name, *more):
        source = root / ('replay-' + version + '.vrf')
        if not source.exists():
            source.write_bytes(raw.replace(found[0], (PREFIX + version).encode()))
        done = subprocess.run([str(decoder), mode, str(source), str(root/name), *more], env=env, capture_output=True, text=True, timeout=100)
        return done.returncode, root/name

    def outcome(folder): return json.loads((folder/'run-result.json').read_text(encoding='utf-8'))
    def rows(folder): return [hashlib.sha256(gzip.decompress((folder/(name+'.ndjson.gz')).read_bytes())).hexdigest() for name in ('events', 'movement')]

    for version, wanted in {'13.01': [], '13.03': ['13.02', '13.04'], '13.07': ['13.06', '13.08'], '99.00': None, '10.08': []}.items():
        code, folder = run('metadata', version, 'metadata-' + version)
        data = json.loads((folder/'metadata.json').read_text(encoding='utf-8'))
        wanted = [data['newest_version']] if wanted is None else [PREFIX + v for v in wanted]
        check('candidates for ' + version, code == 0 and data['untested_candidates'] == wanted and
              (data['full_parse_support_status'] == 'Supported') == (version == '13.01'), data)
    newest = json.loads((root/'metadata-99.00/metadata.json').read_text(encoding='utf-8'))['newest_version']
    jobs = {'own': ('13.01',), 'known-version-ignores-as': ('13.01', 'default', 'as=' + newest), 'same-format': ('13.03', 'default', 'as=' + PREFIX + '13.01'),
            'wrong-transform': ('13.03', 'default', 'as=' + PREFIX + '13.02'), 'newer-patch': ('99.00', 'default', 'as=' + newest),
            'no-stand-in': ('13.03',), 'unregistered-as': ('13.03', 'default', 'as=' + PREFIX + '98.00')}
    with concurrent.futures.ThreadPoolExecutor(2) as pool:
        done = dict(zip(jobs, pool.map(lambda job: run('export', job[1][0], job[0], *job[1][1:]), jobs.items())))
    own = rows(done['own'][1])
    check('own version', done['own'][0] == 0 and outcome(done['own'][1])['detail']['stand_in_version'] is None)
    check('a known version never uses a stand-in', done['known-version-ignores-as'][0] == 0 and rows(done['known-version-ignores-as'][1]) == own and
          outcome(done['known-version-ignores-as'][1])['detail']['stand_in_version'] is None)
    check('an unknown version in a known format decodes to the same rows', done['same-format'][0] == 0 and rows(done['same-format'][1]) == own and
          outcome(done['same-format'][1])['detail']['stand_in_version'] == PREFIX + '13.01')
    for name in ('wrong-transform', 'newer-patch', 'no-stand-in'):
        check(name + ' fails without a manifest', done[name][0] == 1 and not (done[name][1]/'manifest.json').exists() and
              outcome(done[name][1])['status'] == 'failed')
    check('an unregistered stand-in is refused', done['unregistered-as'][0] == 2 and not done['unregistered-as'][1].exists())
    print(json.dumps({'checks': len(results), 'failed': 0, 'results': results}))


if __name__ == '__main__':
    main()
