"""Plan a source-pinned map census with explicit reviewed level classifications.

Offline only: this imports mk_plan and writes its ordinary jobs, never runs them.
Review entries are exact native packages/streaming classes, not visibility guesses.
"""
import argparse
import hashlib
import json
from pathlib import Path
import re
import sys


def sha(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument('--mapkit', required=True, type=Path)
    ap.add_argument('--out', required=True, type=Path)
    ap.add_argument('--review', required=True, type=Path)
    ap.add_argument('--mesh-batch', type=int, default=32)
    ap.add_argument('--material-batch', type=int, default=12)
    args = ap.parse_args()
    root = Path(__file__).resolve()
    while root.parent != root and not (root / 'AGENTS.md').is_file():
        root = root.parent
    for path in (args.mapkit, args.out, args.review):
        if not path.resolve().is_relative_to(root):
            raise ValueError('Plan input/output escaped the repository')
    if (args.out / 'plan').exists():
        raise FileExistsError('Plan must be new; preserve any prior plan before a reviewed replan')
    if not (1 <= args.mesh_batch <= 32 and 1 <= args.material_batch <= 12):
        raise ValueError('Reviewed batches must be at most 32 meshes / 12 materials')
    review = json.loads(args.review.read_text(encoding='utf-8-sig'))
    census_file = args.out / 'census/census.json'
    if review['schema'] != 'mapkit-level-review/1' or sha(census_file) != review['census_sha256']:
        raise ValueError('Reviewed census identity changed')
    census = json.loads(census_file.read_text(encoding='utf-8-sig'))
    if census['Map'] != review['map'] or census['Counts']['Errors'] or census['Errors']:
        raise ValueError('A matching census with zero source errors is required before planning')
    sys.path.insert(0, str(args.mapkit.resolve()))
    import mk_plan
    from mk_common import map_identity, short_level, write_json
    code, _ = map_identity(review['map'])
    extra = []
    for entry in review['levels']:
        matches = [row for row in census['Levels'] if row['Package'] == entry['package']]
        if len(matches) != 1:
            raise ValueError('Reviewed level must match exactly one native level')
        row = matches[0]
        if row.get('StreamingClass') != entry['streaming_class'] or row.get('MeshComponents') != entry['mesh_components']:
            raise ValueError('Native level classification evidence changed')
        if entry['include'] and row.get('StreamingClass') not in (None, 'LevelStreamingAlwaysLoaded'):
            raise ValueError('A dynamically streamed level cannot be promoted to default static art')
        name = short_level(row['Package'], code)
        if sum(short_level(other['Package'], code) == name for other in census['Levels']) != 1:
            raise ValueError('Short native level name is ambiguous')
        extra.append(('^' + re.escape(name) + '$', entry['cls'], entry['include']))
    mk_plan.LEVEL_RULES[:] = extra + mk_plan.LEVEL_RULES
    summary = mk_plan.plan(args.out, review['map'], args.mesh_batch, args.material_batch)
    if any(row['cls'] == 'unclassified' for row in json.loads((args.out / 'plan/levels.json').read_text())):
        raise ValueError('An unreviewed native level remains; exports are not ready')
    evidence = dict(schema='mapkit-reviewed-plan/1', map=review['map'], census_sha256=sha(census_file),
                    review_file=str(args.review.resolve()), review_sha256=sha(args.review),
                    planner_file=str(Path(mk_plan.__file__).resolve()), planner_sha256=sha(mk_plan.__file__),
                    helper_file=str(Path(__file__).resolve()), helper_sha256=sha(__file__),
                    mesh_batch=args.mesh_batch, material_batch=args.material_batch,
                    reviewed_levels=review['levels'], exports_executed=False,
                    summary_sha256=sha(args.out / 'plan/summary.json'))
    write_json(args.out / 'plan/reviewed-plan-evidence.json', evidence)
    print(json.dumps({'plan': str((args.out / 'plan').resolve()), 'jobs': len(summary['jobs']),
                      'zero_source_errors': True, 'unclassified_levels': 0, 'exports_executed': False}))


if __name__ == '__main__':
    main()
