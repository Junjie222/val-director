"""mapkit resume: which parts of an earlier, unfinished pass may be kept after the tools changed (stdlib only).

A pass remembers in stage-code.json which programs made each part. At the next start a part made by the same programs stays; a part made by
other ones, and everything built from it, is moved to <name>.earlier-<n> and made again. A pass without that record keeps nothing."""
import hashlib
import re
from pathlib import Path

from mk_common import AGENT_EXPORT, BUNDLE, HERE, MAP_CENSUS, SCENECHECK, USMAP, log, read_json, sha256, write_json
from mk_env import MAP_ENV
from mk_lighting import ATLAS_CHECK, MAP_BUILTDATA
from mk_materials import TEXTOOL
from mk_particles import EFFECT_EXPORT, SCRIPTS

RECORD, SCHEMA = 'stage-code.json', 'mapkit-stage-code/1'
# stage: (own scripts, programs, stages it is built from, what it leaves in the pass). In the order they run.
STAGES = dict(
    census=((), (MAP_CENSUS,), (), ('census',)),
    plan=(('mk_plan',), (), ('census',), ('plan',)),
    export=((), (AGENT_EXPORT,), (), ('export',)),
    engine=(('mk_engine',), (), ('plan', 'export'), ('engine-shapes',)),
    marks=(('mk_decals',), (MAP_ENV, AGENT_EXPORT, TEXTOOL), ('census', 'plan'), ('marks',)),
    scene=(('mk_assemble', 'mk_verify'), (SCENECHECK, HERE / 'resize_png.ps1'), ('plan', 'export', 'engine', 'marks'), ('scene', 'assemble-cache')),
    builtdata=(('mk_lighting',), (MAP_BUILTDATA,), ('census',), ('builtdata', 'builtdata-levels.json')),
    lighting=(('mk_lighting',), (ATLAS_CHECK,), ('plan', 'builtdata', 'scene'), ('lighting',)),
    envdump=(('mk_env',), (MAP_ENV,), ('census',), ('envdump', 'env-levels.json')),
    env=(('mk_env',), (), ('plan', 'envdump'), ('env',)),
    backdrop=(('mk_backdrop',), (AGENT_EXPORT,), ('plan', 'export', 'scene'), ('backdrop',)),
    materials=(('mk_materials',), (TEXTOOL,), ('plan', 'export', 'scene'), ('materials',)),
    surfaces=(('mk_surfaces',), (MAP_ENV, AGENT_EXPORT), ('census', 'plan', 'scene'), ('surfaces',)),
    particles=(('mk_particles',), (MAP_ENV, EFFECT_EXPORT, *SCRIPTS), ('census', 'scene'), ('particles',)),
    objects=(('mk_objects',), (AGENT_EXPORT,), ('census', 'scene', 'surfaces', 'particles'), ('objects',)))
IMPORT = re.compile(r'^\s*(?:from|import)\s+(mk_\w+)', re.M)


def scripts(names, folder=HERE):
    """The named scripts and every mk_ script they use."""
    found, todo = set(), list(names)
    while todo:
        name = todo.pop()
        if name not in found:
            found.add(name)
            todo += IMPORT.findall((Path(folder) / f'{name}.py').read_text(encoding='utf-8'))
    return [Path(folder) / f'{name}.py' for name in sorted(found)]


def stage_code(stages=None):
    """{stage: hash of the scripts, programs, reader libraries and data layout it runs with}"""
    seen = {}

    def file_hash(path):
        if path not in seen:
            seen[path] = sha256(path) if path and path.is_file() else 'absent'
        return seen[path]
    result = {}
    for stage, (names, programs, _, _) in (stages or STAGES).items():
        files = [(p.name, file_hash(p)) for p in scripts(names)]
        for program in programs:
            library = program.with_suffix('.dll')  # the .exe beside it only starts it
            files.append((program.stem, file_hash(library if library.is_file() else program)))
        if any(program.suffix == '.exe' for program in programs):
            files += [(p.name, file_hash(p)) for p in sorted(BUNDLE.glob('CUE4Parse*.dll'))] + [('usmap', file_hash(USMAP))]
        result[stage] = hashlib.sha256(repr(files).encode()).hexdigest()
    return result


def stale_stages(before, now, stages=None):
    stale = set()
    for stage, (_, _, sources, _) in (stages or STAGES).items():
        if before.get(stage) != now[stage] or stale & set(sources):
            stale.add(stage)
    return stale


def keep_what_still_fits(out, now=None):
    """Called once when a run starts. Returns the stages whose earlier parts were moved aside."""
    out, now = Path(out), now or stage_code()
    record = out / RECORD
    before = {}
    if record.is_file():
        try:
            doc = read_json(record)
            before = doc['stages'] if doc.get('schema') == SCHEMA and isinstance(doc.get('stages'), dict) else {}
        except (OSError, ValueError, AttributeError, KeyError):
            pass  # an unreadable record vouches for nothing
    moved = []
    stale = stale_stages(before, now)
    for stage, (_, _, _, products) in STAGES.items():
        for product in products if stage in stale else ():
            path, n = out / product, 1
            if not path.exists():
                continue
            while (out / f'{product}.earlier-{n}').exists():
                n += 1
            path.rename(out / f'{product}.earlier-{n}')
            moved.append(stage)
    if moved:
        log('made by other tools, so made again:', ', '.join(dict.fromkeys(moved)))
    if before != now:
        write_json(record, dict(schema=SCHEMA, stages=now), overwrite=True)  # last: an interrupted move is finished at the next start
    return list(dict.fromkeys(moved))
