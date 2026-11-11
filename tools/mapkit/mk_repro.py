"""mapkit same-products: are two product folders of one map the same? (stdlib only)

    python mapkit.py same-products --out <output-root>\\map-rook-pass --tag env-r2 --against env

Compares <out>/<tag> with <out>/<against> file by file (relative path, size, SHA-256) and writes
<out>/same-products-<tag>-vs-<against>.json. Use it after rerunning a stage into a new folder (environment / env-verify /
env-compare / look / materials-compare / mra-pairing all take --tag) to show that the current code reproduces the published
products from the same dumps and exports.

  * A file is "regenerated" when the two paths are different files on disk, and "linked" when they are the same file (a hard
    link: the material layers link their PNG and MI files into export/, so their equality shows the same selection, not a new
    computation). Both kinds must be byte-identical.
  * A JSON file that differs is compared again after replacing the folder name <tag> with <against> in every string, as a
    whole path segment (also inside <tag>-work and <tag>-compare) and, when both names end in the same '-suffix'
    (env-r2-compare / env-compare), their stems too (env-r2 / env). An evidence path that names only the rerun's own folders
    is then not a difference; whatever remains is listed with its JSON paths.
  * Files only in one folder are listed. Nothing is changed in either folder."""
import json
import os
import re
from pathlib import Path

from mk_common import log, read_json, sha256, write_json


def json_diff(a, b, path=''):
    if isinstance(a, dict) and isinstance(b, dict):
        out = []
        for k in list(a) + [k for k in b if k not in a]:
            if k not in a or k not in b:
                out.append(f'{path}/{k}: only in {"new" if k in b else "published"}')
            else:
                out += json_diff(a[k], b[k], f'{path}/{k}')
        return out
    if isinstance(a, list) and isinstance(b, list) and len(a) == len(b):
        return [d for i, (x, y) in enumerate(zip(a, b)) for d in json_diff(x, y, f'{path}[{i}]')]
    return [] if a == b else [f'{path}: published {json.dumps(a)[:160]} new {json.dumps(b)[:160]}']


def folder_pairs(tag, against):
    """(rerun, published) folder names to rename: the pair itself and, when both end in the same '-suffix' (env-r2-compare and
    env-compare), the stems too, because a compare folder's report names the products folder it compared (env-r2)."""
    pairs = [(tag, against)]
    for i in range(1, min(len(tag), len(against))):
        if tag[-i:] != against[-i:]:
            break
        if tag[-i] == '-' and tag[:-i] != against[:-i]:
            pairs.append((tag[:-i], against[:-i]))
    return pairs


def renamer(tag, against):
    patterns = [(re.compile(r'(?<![A-Za-z0-9_.-])' + re.escape(a) + r'(?=$|[\\/-])'), b) for a, b in folder_pairs(tag, against)]

    def fix(v):
        if isinstance(v, str):
            for pattern, b in patterns:
                v = pattern.sub(b, v)
            return v
        if isinstance(v, list):
            return [fix(x) for x in v]
        if isinstance(v, dict):
            return {fix(k): fix(x) for k, x in v.items()}
        return v
    return fix


def same_products(out, tag, against):
    out = Path(out)
    new, old = out / tag, out / against
    if not new.is_dir() or not old.is_dir():
        raise SystemExit(f'both folders must exist: {new} {old}')
    if tag == against:
        raise SystemExit('--tag and --against name the same folder')
    files = lambda root: {p.relative_to(root).as_posix(): p for p in sorted(root.rglob('*')) if p.is_file()}
    a, b = files(old), files(new)
    fix = renamer(tag, against)
    rows, counts = [], dict(regenerated_identical=0, linked_identical=0, json_equal_after_folder_rename=0, different=0)
    for rel in sorted(set(a) & set(b)):
        pa, pb = a[rel], b[rel]
        sa, sb = os.stat(pa), os.stat(pb)
        linked = (sa.st_dev, sa.st_ino) == (sb.st_dev, sb.st_ino) and sa.st_ino != 0
        ha, hb = sha256(pa), sha256(pb)
        row = dict(file=rel, bytes=sb.st_size, sha256=hb, kind='linked' if linked else 'regenerated')
        if ha == hb:
            row['result'] = 'identical'
            counts['linked_identical' if linked else 'regenerated_identical'] += 1
        elif rel.endswith('.json'):
            diff = json_diff(read_json(pa), fix(read_json(pb)))
            row['published_sha256'] = ha
            if diff:
                row.update(result='different', json_differences=diff[:40], json_difference_count=len(diff))
                counts['different'] += 1
            else:
                row['result'] = 'equal after folder rename'
                counts['json_equal_after_folder_rename'] += 1
        else:
            row.update(result='different', published_sha256=ha)
            counts['different'] += 1
        rows.append(row)
    only_old, only_new = sorted(set(a) - set(b)), sorted(set(b) - set(a))
    doc = dict(schema='mapkit-same-products/1', out=str(out), published=against, rerun=tag, folder_renames=folder_pairs(tag, against), rules=__doc__[__doc__.index('  * A file'):].strip(),
               files_compared=len(rows), counts=counts, only_in_published=only_old, only_in_rerun=only_new,
               same=counts['different'] == 0, rows=rows)
    path = out / f'same-products-{tag}-vs-{against}.json'
    write_json(path, doc)
    log(f'same-products {tag} vs {against}: {len(rows)} files,', counts, f'only published {len(only_old)}, only rerun {len(only_new)}')
    for r in rows:
        if r['result'] == 'different':
            log('  DIFFERENT', r['file'], (r.get('json_differences') or [''])[:3])
    return doc
