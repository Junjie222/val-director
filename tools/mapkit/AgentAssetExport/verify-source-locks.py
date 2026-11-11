"""Compare restored package content hashes against the historical upstream reference.
This is integrity evidence, not a license audit or complete build verification.
"""
import argparse
import json
from pathlib import Path


def verify(source_root, reference_path):
    reference = json.loads(Path(reference_path).read_text(encoding='utf-8-sig'))
    known = {(p['id'].lower(), p['version']): p['sha512'].removeprefix('sha512-')
             for p in reference['nuget_reference']}
    matched, additional, mismatches = {}, {}, {}
    for project in ('CUE4Parse', 'CUE4Parse-Conversion'):
        lock = Path(source_root) / project / 'packages.lock.json'
        data = json.loads(lock.read_text(encoding='utf-8-sig'))
        for framework, packages in data['dependencies'].items():
            for name, info in packages.items():
                if info.get('type', '').lower() == 'project':
                    continue
                version, digest = info.get('resolved'), info.get('contentHash')
                if not version or not digest:
                    raise ValueError(f'Missing package integrity data: {name} in {project}/{framework}')
                key = (name.lower(), version)
                label = f'{name}/{version}'
                if key not in known:
                    additional[label] = digest
                elif known[key] != digest:
                    mismatches[label] = {'expected': known[key], 'actual': digest}
                else:
                    matched[label] = digest
    return dict(schema='mapkit-restore-hash-check/1', matched=matched,
                additional_requires_review=additional, mismatches=mismatches,
                hashes_match=not mismatches, license_review_complete=False)

if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source-root', required=True)
    parser.add_argument('--reference', default=str(Path(__file__).with_name('upstream-reference.json')))
    parser.add_argument('--out', required=True)
    args = parser.parse_args()
    result = verify(args.source_root, args.reference)
    Path(args.out).write_text(json.dumps(result, indent=2)+'\n', encoding='utf-8')
    print(json.dumps({key: len(result[key]) for key in ('matched','additional_requires_review','mismatches')}))
    raise SystemExit(0 if result['hashes_match'] else 1)
