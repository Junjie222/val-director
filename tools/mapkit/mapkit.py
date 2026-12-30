"""mapkit: map-agnostic VALORANT map geometry and baked-lighting pipeline for VALORANT Movie Maker (private, offline, stdlib Python 3.12).

One command per map:
    python mapkit.py run --map /Game/Maps/Rook/Rook --out <output-root>\\map-rook-pass
Stages (each resumable; finished products are kept and skipped):
    census    MapCensus.exe under run-locked.ps1 -> <out>/census/census.json (levels, components, meshes, closure)
    plan      classify levels/components, variants, export jobs -> <out>/plan/
    export    AgentAssetExport (bin-plus) jobs under run-locked.ps1 -> <out>/export/<job>/
    assemble  scene GLB in the app's Pearl format + lightmap-UV sidecar + evidence -> <out>/scene/
    verify    independent re-read of the GLB against the census and the app's budgets -> <out>/scene/verification.json
    lighting  builtdata + lightmaps + volume + lighting-verify (mk_lighting.py): the baked lightmap atlas and light volume
              in the app's formats -> <out>/builtdata/, <out>/lighting/
    env       envdump + environment + env-verify (mk_env.py): sun, sky light, IBL cubemap, height fog, post-process and
              path-tracer lamps in the app's formats -> <out>/envdump/, <out>/env/; then backdrop (mk_backdrop.py): sky dome and
              VFX vista meshes the renderer cannot draw yet, with their native materials and the renderer change they need
              -> <out>/backdrop/backdrop-evidence.json
    look      materials + materials-verify (mk_materials.py): MRA, normal, alpha, hi-res/colour/alpha base colour and
              emissive bindings in the app's formats -> <out>/materials/
    objects   (mk_objects.py) walls that break and come back and doors that move, each as its own small GLB
              -> <out>/objects/; a map that cannot give them is packed without them
    surfaces  (mk_surfaces.py) light glows, water and mist with the shaders the game draws them with
              -> <out>/surfaces/; a map that cannot give them is packed without them
    particles (mk_particles.py) steam, sparks, dust and leaves the map places itself -> <out>/particles/; likewise
Validation against an existing scene (e.g. Pearl), without re-exporting the map:
    python mapkit.py census  --map /Game/Maps/Pitt/Pitt --out <output-root>\\map-pitt-pass
    python mapkit.py plan    --map /Game/Maps/Pitt/Pitt --out <output-root>\\map-pitt-pass
    python mapkit.py sample  --out <output-root>\\map-pitt-pass --reference "<Pearl GLB>"   (re-exports ~32 placements only)
    python mapkit.py engine-shapes --out <output-root>   (export native BasicShapes required by this map)
    python mapkit.py compare --out <output-root>\\map-pitt-pass --reference "<Pearl GLB>"
    python mapkit.py env-compare --out <output-root>\\map-pitt-pass --reference-app "<app bin>" [--reference-lamp-order <umaps-lights.json>]
    python mapkit.py materials-compare --out <output-root>\\map-pitt-pass --reference "<Pearl GLB>" --reference-app "<app bin>"
Read-only audit of an mra layer's blend-layer pairing (any map; optionally the app's built-in layer and a map-pack cross-check):
    python mapkit.py mra-pairing --out <output-root>\\map-rook-pass [--tag materials] [--reference-app "<app bin>"] [--pack <map pack folder>]
Reproducibility (rerun a stage into a new folder from the same dumps/exports, then compare it with the published one):
    python mapkit.py environment --out <output-root>\\map-rook-pass --tag env-r2 ; python mapkit.py env-verify --out ... --tag env-r2
    python mapkit.py look --out <output-root>\\map-rook-pass --tag materials-r2
    python mapkit.py same-products --out <output-root>\\map-rook-pass --tag env-r2 --against env
Never writes into the install, the repo, existing passes or packages; all outputs go under --out."""
import argparse
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mk_common import MAP_CENSUS, Stopped, log, long_path, map_identity, progress, read_json, run_native, write_json  # noqa: E402
UNREADABLE_SHARE = .02  # more unreadable parts than this leave holes in the map; the maps read so far have none


def census(out, map_path):
    out = Path(out)
    target = out / 'census'

    def set_aside():
        n = 1
        while (out / f'census.incomplete-{n}').exists():
            n += 1
        target.rename(out / f'census.incomplete-{n}')
    if (target / 'census.json').exists():
        data = read_json(target / 'census.json')
        if data.get('Map') != map_path:
            raise SystemExit(f'{target} belongs to {data.get("Map")}, not {map_path}')
        if not census_problem(data):
            log('census exists:', data['Counts'])
            return data['Counts']
    if target.exists():
        set_aside()
    if not MAP_CENSUS.exists():
        raise SystemExit(f'MapCensus.exe missing: build it with {Path(__file__).parent / "MapCensus" / "build.ps1"}')
    out.mkdir(parents=True, exist_ok=True)
    code, lines = run_native(MAP_CENSUS, [map_path, target], 30)
    (out / 'census-run.log').write_text('\n'.join(lines), encoding='utf-8')
    if not (target / 'census.json').exists():
        raise SystemExit(f'census failed (exit {code}); see {out / "census-run.log"}')
    data = read_json(target / 'census.json')
    log(f'census exit {code}:', data['Counts'])
    if problem := census_problem(data):
        set_aside()  # the next run reads the map again instead of building one with holes
        raise SystemExit(problem)
    return data['Counts']


def census_problem(data):
    """Why a list of the map's parts has holes a player would see, or None. A run that ends early or lacks the memory for a level writes its
    list all the same, and a map made from it would pass every later check."""
    from mk_plan import classify_level
    archives = data.get('Archives') or {}
    if data.get('ExitCode') not in (None, 0, 1):
        return f'The parts of the map could not be listed: {archives.get("Fatal") or archives.get("Refused") or "exit " + str(data["ExitCode"])}'
    code, _ = map_identity(data['Map'])
    wanted = {}
    for level in data.get('Levels') or []:
        name, cls, include, _ = classify_level(level, code)
        wanted[level['Package']] = include
        always = level.get('StreamingClass') in (None, 'LevelStreamingAlwaysLoaded')
        if level.get('Error') and always and (include or cls == 'unclassified'):
            return f'The part {name or code} of the map could not be read: {level["Error"]}'
    meshes, total, lost = data.get('Meshes') or {}, 0, {}
    for c in data.get('Components') or []:
        if not wanted.get(c['Level']) or not (c.get('Mesh') or c.get('Error')):
            continue
        n = c['InstanceCount'] if c.get('InstanceCount') is not None else 1
        total += n
        error = c.get('Error') or (meshes.get(c['Mesh']) or {}).get('Error')
        if error:
            lost[error] = lost.get(error, 0) + n
    if sum(lost.values()) > UNREADABLE_SHARE * total:
        return f'{sum(lost.values())} of {total} parts of the map could not be read: {max(lost, key=lost.get)}'
    return None


def require_verified(report, stage):
    total = next((report[key] for key in ('total', 'of', 'checks') if type(report.get(key)) is int), None)
    passed = report.get('passed')
    if type(passed) is not int or total is None or total <= 0 or passed != total:
        raise SystemExit(f'{stage} validation failed: {passed}/{total}; preserved report has the details')


class Checks:
    """The verdicts of a whole run. A failed one does not end it: the stages after it are made too, so one run names everything that is wrong
    with a map. The run still fails at its end, and nothing is added."""

    def __init__(self, whole_run):
        self.whole_run, self.failed = whole_run, []

    def add(self, report, stage):
        try:
            require_verified(report, stage)
        except SystemExit as error:
            if not self.whole_run:
                raise
            self.failed.append(str(error))
            log(error, '- the other stages are still made')

    def __enter__(self):
        return self

    def __exit__(self, kind, error, _):
        if self.failed and (kind is None or issubclass(kind, (SystemExit, Exception)) and kind.__name__ != 'Stopped'):
            raise SystemExit('; '.join(self.failed + ([f'then: {error}'] if error else [])))


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('stage', choices=['run', 'census', 'plan', 'export', 'assemble', 'verify', 'sample', 'compare', 'engine-shapes', 'clean-cache',
                                       'lighting', 'builtdata', 'lightmaps', 'volume', 'lighting-verify', 'lighting-compare',
                                       'env', 'envdump', 'environment', 'env-verify', 'env-compare', 'backdrop', 'look', 'materials', 'materials-verify', 'materials-compare', 'mra-pairing', 'same-products', 'surfaces', 'particles', 'objects'])
    ap.add_argument('--map', help='map package path, e.g. /Game/Maps/Rook/Rook (Corrode) or /Game/Maps/Pitt/Pitt (Pearl)')
    ap.add_argument('--out', required=True, help='new or resumable output folder, e.g. <output-root>\\map-rook-pass')
    ap.add_argument('--only', nargs='*', help='export: only jobs whose name starts with one of these')
    ap.add_argument('--max-jobs', type=int, help='export: run at most N pending jobs this call')
    ap.add_argument('--texture-cap', type=int, default=384, help='assemble: largest embedded base-colour edge (px); lowered automatically to fit the app pixel budget')
    ap.add_argument('--probe-census', help='verify: an earlier independent census JSON to cross-check (e.g. replay-c3c0d9b3-pass/map-probe/rook-placement-census-r1.json)')
    ap.add_argument('--binding-census', help='verify: a later census run of the same map that records MeshBinding, when the plan census predates it (must match it otherwise)')
    ap.add_argument('--sample-count', type=int, default=32, help='sample: number of reference placements to re-export and compare')
    ap.add_argument('--reference', help='compare: reference scene GLB (e.g. the Pearl app scene)')
    ap.add_argument('--engine-shapes', help='assemble: engine-shape library JSON (default MVM_ENGINE_SHAPES or <out>/engine-shapes/engine-shapes.json)')
    ap.add_argument('--display-name', help='assemble: public map name for the scope note (e.g. Corrode)')
    ap.add_argument('--sky-dome-owner', help='assemble: native owner of the sky dome (default: the largest sky placement); every other sky placement becomes a separate sky-part product')
    ap.add_argument('--far-vistas', help='verify: hash-pinned authorization for exact far-vista world GLB nodes')
    ap.add_argument('--atlas-max', type=int, default=16384, help='lightmaps: largest atlas edge (the app loader accepts up to 16384)')
    ap.add_argument('--reference-lightmaps', help="lighting-compare: the app's existing source-lightmaps folder for the reference scene")
    ap.add_argument('--reference-volume', help="lighting-compare: the app's existing source-volume folder")
    ap.add_argument('--reference-builtdata', nargs='*', help='lighting-compare: folders of an earlier registry/mip dump to compare the new dump with')
    ap.add_argument('--reference-app', help="env-compare / materials-compare: the Studio build folder whose built-in source-* folders are the reference")
    ap.add_argument('--reference-lamp-order', help='env-compare: JSON list of level packages in the reference lamp file order (pathtrace-pass-20261017/umaps-lights.json)')
    ap.add_argument('--scene', help='materials: scene GLB to bind (default <out>/scene/<code>-world.glb)')
    ap.add_argument('--tag', help='environment / env-verify / env-compare / env, look / materials / materials-verify / materials-compare / mra-pairing: output folder name under --out '
                                  '(default env / materials / materials-compare); a new tag reruns the stage. same-products: the rerun folder')
    ap.add_argument('--against', help='same-products: the published folder under --out to compare the --tag folder with (e.g. env, materials)')
    ap.add_argument('--pack', help='mra-pairing: a map-pack folder whose derived_layers.mra must equal the mixed bindings found here')
    args = ap.parse_args(argv)
    out = long_path(args.out)
    if args.stage in ('verify', 'compare', 'sample', 'clean-cache', 'assemble', 'export', 'engine-shapes', 'lighting', 'builtdata', 'lightmaps',
                      'volume', 'lighting-verify', 'lighting-compare', 'env', 'envdump', 'environment', 'env-verify', 'env-compare', 'backdrop', 'look', 'materials',
                      'materials-verify', 'materials-compare', 'mra-pairing', 'same-products', 'surfaces', 'particles', 'objects') and not args.map:
        manifest = out / 'mapkit-map.json'
        if manifest.exists():
            args.map = read_json(manifest)['map']
    if not args.map:
        raise SystemExit('--map is required')
    code, _ = map_identity(args.map)
    out.mkdir(parents=True, exist_ok=True)
    manifest = out / 'mapkit-map.json'
    if manifest.exists():
        if read_json(manifest)['map'] != args.map:
            raise SystemExit(f'{out} belongs to {read_json(manifest)["map"]}')
    else:
        write_json(manifest, dict(schema='mapkit-map/1', map=args.map, code=code))
    with Checks(args.stage == 'run') as checks:
        stages(args, out, code, checks)


def stages(args, out, code, checks):
    from mk_plan import plan
    from mk_export import export
    if args.stage == 'run':
        from mk_resume import keep_what_still_fits
        keep_what_still_fits(out)
    if args.stage in ('census', 'run'):
        progress('Listing what the map is made of')
        census(out, args.map)
    if args.stage in ('plan', 'run'):
        plan(out, args.map)
    if args.stage == 'run' and not args.engine_shapes:
        from mk_engine import engine_shapes
        engine_shapes(out)
    if args.stage in ('export', 'run'):
        if not export(out, args.only, args.max_jobs) and args.stage == 'run':
            raise SystemExit('export incomplete; rerun the same command to resume')
    if args.stage in ('marks', 'run'):
        from mk_decals import marks
        progress('Preparing wall marks and signs')
        try:
            marks(out, args.map)
        except Stopped:
            raise
        except (SystemExit, OSError, ValueError, KeyError, TypeError) as error:
            if args.stage == 'marks':
                raise
            log('The map is made without its wall marks:', error)
    if args.stage in ('assemble', 'run'):
        progress('Putting the map together')
        from mk_assemble import assemble
        assemble(out, args.map, args.texture_cap, args.display_name, args.engine_shapes, args.sky_dome_owner)
    if args.stage in ('verify', 'run'):
        progress('Checking the geometry')
        from mk_verify import verify
        checks.add(verify(out, args.map, read_json(args.probe_census) if args.probe_census else None, args.binding_census,
                          far_vistas=args.far_vistas), 'geometry')
    if args.stage in ('builtdata', 'lightmaps', 'volume', 'lighting-verify', 'lighting', 'run'):
        import mk_lighting
        progress('Building the baked light')
        if args.stage in ('builtdata', 'lighting', 'run'):
            mk_lighting.builtdata(out, args.map)
        if args.stage in ('lightmaps', 'lighting', 'run'):
            mk_lighting.lightmaps(out, args.map, args.atlas_max)
        if args.stage in ('volume', 'lighting', 'run'):
            mk_lighting.volume(out, args.map)
        if args.stage in ('lighting-verify', 'lighting', 'run'):
            progress('Checking the baked light')
            checks.add(mk_lighting.verify(out, args.map), 'lighting')
    env_tag = args.tag if args.tag and args.stage in ('env', 'environment', 'env-verify', 'env-compare') else 'env'
    if args.stage in ('env', 'envdump', 'environment', 'env-verify', 'run'):
        import mk_env
        progress('Building sun, sky and fog')
        if args.stage in ('env', 'envdump', 'run'):
            mk_env.envdump(out, args.map)
        if args.stage in ('env', 'environment', 'run'):
            mk_env.environment(out, args.map, tag=env_tag)
        if args.stage in ('env', 'env-verify', 'run'):
            checks.add(mk_env.env_verify(out, args.map, tag=env_tag), 'environment')
    if args.stage in ('env', 'backdrop', 'run'):
        from mk_backdrop import backdrop
        backdrop(out, args.map)
    if args.stage == 'env-compare':
        import mk_env
        if not args.reference_app:
            raise SystemExit('--reference-app (the Studio build folder with the built-in source-* folders) is required')
        app = Path(args.reference_app)
        mk_env.envdump(out, args.map)
        mk_env.environment(out, args.map, tag=env_tag)
        mk_env.env_verify(out, args.map, tag=env_tag)
        mk_env.env_compare(out, args.map, app / 'source-lighting', app / 'source-fog', app / 'source-ibl', app / 'source-lights', args.reference_lamp_order, tag=env_tag)
    if args.stage in ('look', 'materials', 'materials-verify', 'run'):
        import mk_materials
        tag = args.tag or 'materials'
        progress('Building the materials')
        if args.stage in ('look', 'materials', 'run'):
            mk_materials.materials(out, args.map, args.scene, tag=tag)
        if args.stage in ('look', 'materials-verify', 'run'):
            checks.add(mk_materials.materials_verify(out, args.map, tag=tag), 'materials')
    if args.stage in ('surfaces', 'run'):
        from mk_surfaces import surfaces
        try:
            require_verified(surfaces(out, args.map), 'surfaces')
        except Stopped:
            raise
        except (SystemExit, OSError, ValueError, KeyError, TypeError) as error:
            if args.stage == 'surfaces':
                raise
            log('The map is made without its light sheets, mist and water:', error)
    if args.stage in ('particles', 'run'):
        from mk_particles import particles
        try:
            require_verified(particles(out, args.map), 'particles')
        except Stopped:
            raise
        except (SystemExit, OSError, ValueError, KeyError, TypeError) as error:
            if args.stage == 'particles':
                raise
            log('The map is made without its steam, sparks and dust:', error)
    if args.stage in ('objects', 'run'):
        from mk_objects import objects
        try:
            require_verified(objects(out, args.map), 'objects')
        except Stopped:
            raise
        except (SystemExit, OSError, ValueError, KeyError, TypeError) as error:
            if args.stage == 'objects':
                raise
            log('The objects that change during a match are left out:', error)  # the map itself is complete
    if args.stage == 'materials-compare':
        import mk_materials
        if not (args.reference and args.reference_app):
            raise SystemExit('--reference (the reference scene GLB) and --reference-app (the Studio build folder) are required')
        tag = args.tag or 'materials-compare'
        mk_materials.materials(out, args.map, args.reference, tag=tag)
        mk_materials.materials_verify(out, args.map, tag=tag)
        mk_materials.materials_compare(out, args.map, args.reference_app, tag=tag)
    if args.stage == 'mra-pairing':
        import mk_materials
        mk_materials.mra_pairing(out, args.map, args.tag or 'materials', args.reference_app, args.pack)
    if args.stage == 'same-products':
        from mk_repro import same_products
        if not (args.tag and args.against):
            raise SystemExit('--tag (the rerun folder) and --against (the published folder) are required')
        same_products(out, args.tag, args.against)
    if args.stage == 'lighting-compare':
        import mk_lighting
        if not (args.reference and args.reference_lightmaps and args.reference_volume):
            raise SystemExit('--reference, --reference-lightmaps and --reference-volume are required')
        mk_lighting.builtdata(out, args.map)
        mk_lighting.compare(out, args.map, args.reference, args.reference_lightmaps, args.reference_volume, args.reference_builtdata or [], args.atlas_max)
    if args.stage == 'sample':
        from mk_verify import make_sample
        from mk_assemble import assemble_sample
        if not args.reference:
            raise SystemExit('--reference is required for sample')
        selected, jobs = make_sample(out, args.map, args.reference, args.sample_count)
        if not export(out, jobs):
            raise SystemExit('sample export incomplete; rerun to resume')
        assemble_sample(out, args.map, [[p['level'], p['owner'], p['component'], p['instance_index']] for p in selected], args.texture_cap)
    if args.stage == 'compare':
        from mk_verify import compare
        compare(out, args.map, args.reference)
    if args.stage == 'engine-shapes':
        from mk_engine import engine_shapes
        engine_shapes(out, args.reference)
    if args.stage == 'clean-cache':
        from mk_assemble import clean_cache
        clean_cache(out)


if __name__ == '__main__':
    try:
        main()
    except Stopped as stop:
        print(stop, file=sys.stderr, flush=True)
        sys.exit(75)  # not a failure: the same command goes on later
