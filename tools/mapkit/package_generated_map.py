"""Package a completed mapkit pass without re-exporting assets or touching an install.

  python -B package_generated_map.py --pass-dir <completed-pass> --name Corrode \
      --output-root <existing-owned-directory> --out <new-pack-directory>

All three verified layer handoffs and every generated sky product are required.
Use --env-tag / --materials-tag for an explicitly selected rerun. Missing, stale,
ambiguous or unsupported products refuse packaging, never become a flat fallback.
Optional --compatibility-evidence is passed through to make_map_pack.py; map names
and successful packaging alone do not establish replay compatibility. Reports and
known limitations are preserved, not converted into a rendering-parity claim.
The command only reads generated files, invokes the stdlib pack wrapper, and writes
below the explicit output root. It never launches native tools or the application.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path, PurePosixPath, PureWindowsPath
import re
import shutil
import stat
import subprocess
import sys
import tempfile


WRAPPER = Path(__file__).resolve().parents[1] / 'replaykit' / 'make_map_pack.py'


def need(condition, message):
    if not condition:
        raise ValueError(message)


def safe_path(value):
    """Reject symlinks and Windows junctions before resolving their targets."""
    text = os.path.abspath(value)
    # Exported assets keep their game folders and names; without this prefix Windows refuses paths over 259 characters.
    path = Path(text if os.name != 'nt' or text.startswith('\\\\') else '\\\\?\\' + text)
    for part in [path, *path.parents]:
        if os.path.lexists(part):
            info = part.lstat()
            need(not stat.S_ISLNK(info.st_mode) and not
                 (getattr(info, 'st_file_attributes', 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT),
                 f'reparse-point path refused: {part}')
    return path.resolve()


def child(root, value):
    need(isinstance(value, str) and value and '\\' not in value and ':' not in value,
         f'invalid pack-relative path: {value}')
    posix, windows = PurePosixPath(value), PureWindowsPath(value)
    need(not posix.is_absolute() and not windows.drive and '..' not in posix.parts,
         f'path escapes its root: {value}')
    path = safe_path(root / value)
    need(path != root and path.is_relative_to(root), f'path escapes its root: {value}')
    return path


def sha(path):
    h = hashlib.sha256()
    with path.open('rb') as stream:
        for block in iter(lambda: stream.read(1 << 20), b''):
            h.update(block)
    return h.hexdigest()


def pin(path):
    return {'sha256': sha(path), 'bytes': path.stat().st_size}


class PassInputs:
    """Keep a bounded, hash-pinned audit of inputs used for the packaging decision."""
    def __init__(self, root):
        self.root = root
        self.files = {}
        self.evidence = {}

    def file(self, path, expected=None):
        path = safe_path(path)
        need(path.is_file() and path.is_relative_to(self.root), f'input must be a file inside the pass: {path}')
        actual = pin(path)
        if expected is not None:
            need(isinstance(expected, dict) and actual == {key: expected.get(key) for key in actual},
                 f'file pin does not match: {path}')
        self.files[path] = actual
        return path

    def json(self, relative, schema=None, map_path=None):
        path = child(self.root, relative)
        need(path.is_file() and path.stat().st_size <= 128 * 1024 * 1024, f'missing or oversized evidence: {path}')
        self.file(path)
        data = json.loads(path.read_text(encoding='utf-8-sig'))
        need(isinstance(data, dict), f'evidence must be an object: {path}')
        if schema:
            need(data.get('schema') == schema, f'unsupported evidence schema: {path}')
        if map_path:
            need(data.get('map') == map_path, f'evidence belongs to a different map: {path}')
        self.evidence[relative] = self.files[path]
        return data

    def unchanged(self):
        for path, expected in self.files.items():
            self.file(path, expected)


def verified(doc, stage):
    rows = doc.get('results') if stage == 'geometry' else doc.get('checks')
    totals = [doc[key] for key in ('total', 'of', 'checks') if type(doc.get(key)) is int]
    need(totals and all(total == totals[0] for total in totals) and type(doc.get('passed')) is int and
         doc['passed'] == totals[0] > 0 and isinstance(rows, list) and len(rows) == totals[0] and
         all(isinstance(row, dict) and row.get('passed') is True for row in rows) and not doc.get('failed'),
         f'{stage} verification is incomplete, failed or inconsistent')


def validate_handoff(inputs, tag, schema, report_schema, map_path, scene_sha, destination_files):
    need(re.fullmatch(r'[A-Za-z0-9_-]+', tag) is not None, f'invalid stage tag: {tag}')
    report = inputs.json(f'{tag}/verification.json', report_schema, map_path)
    verified(report, tag)
    handoff = inputs.json(f'{tag}/map-pack-layers.json', schema, map_path)
    if schema != 'mapkit-env-layers/1':
        need(handoff.get('scene_sha256') == scene_sha, f'{tag} layers have a stale or missing scene pin')
    if schema == 'mapkit-material-layers/1':
        need(report.get('scene_sha256') == scene_sha, f'{tag} report has a stale or missing scene pin')
    for doc in (report, handoff):
        if 'scene_sha256' in doc:
            need(doc['scene_sha256'] == scene_sha, f'{tag} scene pin differs from the world')
    layers, copies, files = (handoff.get(key) for key in ('layers', 'copy_into_pack', 'files'))
    need(all(isinstance(value, dict) for value in (layers, copies, files)), f'malformed {tag} layer receipt')
    actual = {}
    for destination, source in copies.items():
        dest = child(inputs.root, destination).relative_to(inputs.root).as_posix()
        need(dest.split('/')[0] not in {'mapkit-evidence', 'sky', 'scene.glb', 'map-manifest.json', 'native-compatibility.json'},
             f'reserved destination in {tag}: {destination}')
        folder = safe_path(source)
        need(folder.is_dir() and folder.is_relative_to(inputs.root / tag), f'{tag} copy source must stay inside its stage: {folder}')
        for path in sorted(folder.rglob('*')):
            safe_path(path)
            if path.is_file():
                rel = f'{dest}/{path.relative_to(folder).as_posix()}'
                need(rel not in actual and rel.casefold() not in destination_files, f'duplicate copied file: {rel}')
                actual[rel] = inputs.file(path)
                destination_files.add(rel.casefold())
    need(set(actual) == set(files), f'{tag} copied files and pinned files differ')
    for rel, expected in files.items():
        inputs.file(actual[rel], expected)

    def check_refs(value):
        if isinstance(value, list):
            for item in value:
                check_refs(item)
        if isinstance(value, dict):
            if 'file' in value:
                rel = value['file']
                need(rel in files and value.get('sha256') == files[rel]['sha256'], f'{tag} has an unpinned layer reference: {rel}')
            for item in value.values():
                if isinstance(item, (dict, list)):
                    check_refs(item)
    check_refs(layers)
    return layers


def pairing_inputs(inputs, handoff):
    """Check every native source the wrapper may use for blend-MRA correction."""
    if 'mra' not in handoff['layers']:
        return
    relative = PurePosixPath(handoff['layers']['mra']['file'])
    sources = [child(safe_path(source), relative.relative_to(PurePosixPath(dest)).as_posix())
               for dest, source in handoff['copy_into_pack'].items() if relative.is_relative_to(PurePosixPath(dest))]
    need(len(sources) == 1, 'MRA manifest must have one source folder')
    document = json.loads(sources[0].read_text(encoding='utf-8-sig'))
    for binding in document['Bindings']:
        material = child(sources[0].parent, binding['MaterialFile'])
        need(material in inputs.files, 'MRA material file is outside the pinned handoff')
        textures = json.loads(material.read_text(encoding='utf-8-sig'))['Textures']
        top, diffuse = textures.get('MRA') or textures.get('PM_SpecularMasks'), textures.get('PM_Diffuse')
        matched = [key for key in 'ABCD' if textures.get(f'Diffuse {key}') is not None and
                   textures.get(f'Diffuse {key}') == diffuse and textures.get(f'MRA {key}') is not None]
        if len(matched) != 1 or top == textures[f'MRA {matched[0]}'] or not any(textures.get(f'MRA {key}') == top for key in 'ABCD'):
            continue
        wanted = textures[f'MRA {matched[0]}']
        need(isinstance(wanted, str) and wanted.startswith('/Game/') and not any(c in wanted for c in '*?[]'),
             'MRA correction needs an unambiguous native package path')
        relative = wanted.split('.')[0].replace('/Game/', 'ShooterGame/Content/', 1) + '.png'
        child(inputs.root / 'export', relative)
        found = sorted((inputs.root / 'export').glob('*/export/' + relative))
        need(found, 'MRA pairing would drop a generated binding; export the missing native MRA first')
        pins = {inputs.files[inputs.file(path)]['sha256'] for path in found}
        need(len(pins) == 1, 'native MRA exports disagree; refusing to choose one')


def package(args):
    source, boundary, out = (safe_path(value) for value in (args.pass_dir, args.output_root, args.out))
    need(source.is_dir() and boundary.is_dir(), 'pass directory and owned output root must already exist')
    need(out != boundary and out.is_relative_to(boundary), 'pack must stay inside the owned output root')
    need(not out.exists(), f'pack directory must be new: {out}')
    need(not out.is_relative_to(source) and not source.is_relative_to(out), 'pack destination must be separate from the source pass')
    need(isinstance(args.name, str) and args.name.strip(), 'a display name is required')
    inputs = PassInputs(source)
    identity = inputs.json('mapkit-map.json', 'mapkit-map/1')
    code, map_path = identity.get('code'), identity.get('map')
    need(isinstance(code, str) and re.fullmatch(r'[A-Za-z0-9_]{1,64}', code) and
         map_path == f'/Game/Maps/{code}/{code}', 'map identity is missing or ambiguous')
    manifest = inputs.json('scene/scene-manifest.json', 'mapkit-scene-manifest/1', map_path)
    need(manifest.get('code') == code, 'scene codename differs from the pass')
    products = manifest.get('products')
    need(isinstance(products, dict) and 'world' in products and
         all(name in ('world', 'sky') or re.fullmatch(r'sky-part-[0-9]{3}', name) for name in products),
         'missing world or unsupported generated scene product')
    extras = sorted(name for name in products if name.startswith('sky-part-'))
    need(not extras or ('sky' in products and extras == [f'sky-part-{i:03d}' for i in range(1, len(extras) + 1)] and len(extras) <= 16),
         'sky parts require a primary dome and contiguous numbering (maximum 16)')
    scenes = {}
    for name, summary in products.items():
        need(isinstance(summary, dict), f'malformed {name} summary')
        path = inputs.file(source / 'scene' / f'{code.lower()}-{name}.glb', summary)
        need(summary.get('product') == name and safe_path(summary.get('glb', '')) == path, f'{name} path/product does not match the manifest')
        ev = inputs.json(f'scene/{path.stem}.evidence.json', 'mapkit-scene-evidence/1')
        need(ev.get('summary') == summary, f'{name} evidence and manifest disagree')
        for image in ev.get('images', []):
            if name != 'world':
                image_path = inputs.file(Path(image['source']))
                need(sha(image_path) == image.get('source_sha256'), 'sky source texture pin differs')
        if name != 'world':
            for material in ev.get('materials', []):
                package_name = material['package'].rsplit('.', 1)[0]
                need(not any(c in package_name for c in '*?[]'), 'ambiguous sky material package path')
                child(source / 'export', package_name)
                for subfolder, suffix in (('materials', '.properties.json'), ('export', '.json')):
                    for exported in (source / 'export').glob(f'*/{subfolder}/{package_name}{suffix}'):
                        inputs.file(exported)
        scenes[name] = path
    sky_files = set((source / 'scene').glob(f'{code.lower()}-sky*.glb'))
    need(sky_files == {path for name, path in scenes.items() if name != 'world'}, 'orphan or missing generated sky product')
    geometry = inputs.json('scene/verification.json', 'mapkit-verification/1', map_path)
    verified(geometry, 'geometry')
    scene_sha = inputs.files[scenes['world']]['sha256']
    need(geometry.get('sha256') == scene_sha and geometry.get('bytes') == scenes['world'].stat().st_size,
         'geometry verification does not pin the current world')
    need(type(geometry.get('leaves')) is int and geometry['leaves'] > 0 and
         geometry['leaves'] == products['world'].get('leaves'), 'geometry leaf count differs from the world evidence')
    recorded = source / 'scene' / 'far-vistas.json'
    if geometry.get('far_vistas') and not args.far_vistas and recorded.is_file():
        args.far_vistas = str(recorded)  # named by the assembler of this very pass
    need(not geometry.get('far_vistas') or args.far_vistas, 'verified far vistas require --far-vistas evidence')
    layers, copied = {}, set()
    stages = [('lighting', 'mapkit-lighting-layers/1', 'mapkit-lighting-verification/1'),
              (args.env_tag, 'mapkit-env-layers/1', 'mapkit-env-verification/1'),
              (args.materials_tag, 'mapkit-material-layers/1', 'mapkit-materials-verification/1')]
    # Made by newer map tools; a pass without them still gives a complete map.
    if (source / 'objects' / 'verification.json').exists():
        stages.append(('objects', 'mapkit-object-layers/1', 'mapkit-objects-verification/1'))
    if (source / 'surfaces' / 'verification.json').exists():
        stages.append(('surfaces', 'mapkit-surface-layers/1', 'mapkit-surfaces-verification/1'))
    if (source / 'particles' / 'verification.json').exists():
        stages.append(('particles', 'mapkit-particle-layers/1', 'mapkit-particles-verification/1'))
    for tag, schema, report_schema in stages:
        additions = validate_handoff(inputs, tag, schema, report_schema, map_path, scene_sha, copied)
        need(not set(layers).intersection(additions), f'{tag} duplicates another stage layer')
        layers.update(additions)
    need({'lightmaps', 'volume', 'sun'} <= set(layers), 'lighting requires lightmaps, volume and the environment sun layer')
    material_ev = inputs.json(f'{args.materials_tag}/materials-evidence.json', 'mapkit-materials/1', map_path)
    material_handoff = inputs.json(f'{args.materials_tag}/map-pack-layers.json')
    need(material_ev.get('scene', {}).get('sha256') == scene_sha and
         set(material_ev.get('products', {})) == set(material_handoff['layers']), 'material products are missing or belong to a different scene')
    for name, product in material_ev['products'].items():
        need(all(product.get(key) == material_handoff['layers'][name].get(key) for key in ('file', 'sha256')),
             f'material product pin differs: {name}')
    pairing_inputs(inputs, material_handoff)
    env_ev = inputs.json(f'{args.env_tag}/environment-evidence.json', 'mapkit-environment/1', map_path)
    need(not env_ev.get('refused'), 'environment evidence contains refused products')
    env_handoff = inputs.json(f'{args.env_tag}/map-pack-layers.json')
    env_products = env_ev.get('products', {})
    expected_env = set(env_products) - {'sky', 'post_process'}
    need(set(env_handoff['layers']) == expected_env, 'environment products and layers differ')
    need({'sun', 'sky'} <= set(env_products), 'environment needs both native sun and sky products')
    for name, product in env_products.items():
        if name == 'post_process':
            # Reference-only products still need their original bytes preserved.
            spec = env_handoff['files'].get(product.get('file'), {})
            need(spec.get('sha256') == product.get('sha256') and bool(spec), 'post-process reference pin differs')
            continue
        spec = env_handoff['layers']['sun'].get(name, {}) if name in ('sun', 'sky') else env_handoff['layers'][name]
        need(all(product.get(key) == spec.get(key) for key in ('file', 'sha256')),
             f'environment product pin differs: {name}')
    # Reference-only post-process and unsupported backdrop findings remain explicit evidence.
    backdrop = source / 'backdrop' / 'backdrop-evidence.json'
    if backdrop.exists():
        inputs.json('backdrop/backdrop-evidence.json', 'mapkit-backdrop/1', map_path)
    external = {}
    for value in (args.compatibility_evidence, args.far_vistas):
        if value:
            path = safe_path(value)
            need(path.is_file(), f'missing explicit evidence: {path}')
            external[path] = pin(path)
    inputs.unchanged()
    out.parent.mkdir(parents=True, exist_ok=True)
    # TemporaryDirectory owns only this newly created staging directory. The final
    # destination appears after wrapping, pin checks and evidence capture succeed.
    with tempfile.TemporaryDirectory(prefix='.mapkit-package-', dir=out.parent) as temporary:
        staged = Path(temporary) / 'pack'
        command = [sys.executable, '-B', str(WRAPPER), str(staged), '--output-root', str(boundary),
                   '--scene', str(scenes['world']), '--codename', code, '--name', args.name,
                   '--leaves', str(geometry['leaves']),
                   '--note', 'Generated mapkit layers preserved. Native rendering parity is not established.',
                   '--mapkit', *[str(source / tag / 'map-pack-layers.json') for tag, _, _ in stages]]
        if 'mra' in layers:
            command += ['--pair-blend-mra', str(source / 'export')]
        if 'sky' in scenes:
            command += ['--sky-dome', str(scenes['sky']), '--export-root', str(source / 'export')]
            for name in extras:
                command += ['--sky-extra', str(scenes[name])]
        for option, value in (('--compatibility-evidence', args.compatibility_evidence), ('--far-vistas', args.far_vistas)):
            if value:
                command += [option, str(safe_path(value))]
        result = subprocess.run(command, capture_output=True, text=True, errors='replace')
        need(result.returncode == 0, 'map wrapper refused the pass: ' + (result.stderr or result.stdout).strip())
        packed = json.loads((staged / 'map-manifest.json').read_text(encoding='utf-8'))
        need(set(packed['layers']) == set(layers) | ({'sky_dome'} if 'sky' in scenes else set()), 'wrapper omitted a generated layer')
        changes = packed.get('derived_layers', {}).get('mra', {}).get('changes', [])
        need(all(change.get('to') for change in changes), 'MRA pairing would drop a generated binding; export the missing native MRA first')
        audit_dir = staged / 'mapkit-evidence'
        for relative in inputs.evidence:
            target = audit_dir / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(source / relative, target)
            need(pin(target) == inputs.evidence[relative], f'evidence changed while packaging: {relative}')
        for path, expected in external.items():
            need(pin(path) == expected, f'explicit evidence changed while packaging: {path}')
        inputs.unchanged()
        audit = {'schema': 'mapkit-packaging-receipt/1', 'map': map_path, 'scene_sha256': scene_sha,
                 'rendering_parity': 'not_established', 'layers': sorted(packed['layers']),
                 'sky_products': ['sky', *extras] if 'sky' in scenes else [], 'evidence': inputs.evidence,
                 'limitations': ['Verification reports preserve their original coverage, skipped checks and warnings.',
                                 'Post-process and backdrop evidence is reference only unless represented by a runtime layer.',
                                 'Replay compatibility is not inferred from the map name or completed stages.']}
        receipt = audit_dir / 'packaging-receipt.json'
        receipt.write_text(json.dumps(audit, indent=2) + '\n', encoding='utf-8')
        packed['generated_pass'] = {'file': 'mapkit-evidence/packaging-receipt.json', 'sha256': sha(receipt)}
        packed['scene']['linked'] = 'copy'
        for item in packed.get('layer_sources', []):
            item['linked'] = ['copy']
        (staged / 'map-manifest.json').write_text(json.dumps(packed, indent=2) + '\n', encoding='utf-8')
        # The lower-level wrapper hard-links by default. Detach the final pack so
        # a later resumable pass cannot silently mutate a published file's bytes.
        for path in sorted(staged.rglob('*')):
            if path.is_file():
                replacement = path.with_name(path.name + '.packaging-copy')
                need(not replacement.exists(), f'packaging temporary collision: {replacement}')
                shutil.copyfile(path, replacement)
                os.replace(replacement, path)
        inputs.unchanged()
        need(not out.exists(), f'pack destination appeared while packaging: {out}')
        staged.rename(out)
    return {'pack': str(out), 'map': map_path, 'layers': sorted(packed['layers']),
            'sky_products': audit['sky_products'], 'rendering_parity': 'not_established',
            'native_compatibility': 'explicit_evidence' if args.compatibility_evidence else 'not_established'}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--pass-dir', required=True, help='Completed mapkit pass, read only')
    parser.add_argument('--output-root', required=True, help='Existing owned directory; all writes stay below it')
    parser.add_argument('--out', required=True, help='New pack directory inside --output-root')
    parser.add_argument('--name', required=True, help='Public display name, e.g. Corrode')
    parser.add_argument('--env-tag', default='env')
    parser.add_argument('--materials-tag', default='materials')
    parser.add_argument('--compatibility-evidence', help='Explicit native map/build evidence; never inferred')
    parser.add_argument('--far-vistas', help='Exact hash-pinned authorization used by geometry verification')
    args = parser.parse_args(argv)
    try:
        result = package(args)
    except (OSError, ValueError, KeyError, TypeError) as error:
        parser.exit(1, f'Cannot package completed map: {error}\n')
    print(json.dumps(result))


if __name__ == '__main__':
    main()
