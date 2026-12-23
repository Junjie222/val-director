"""CPU-only completed-pass packaging tests; no game archives or native tools."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import tempfile
import unittest
import zlib


SCRIPT = Path(__file__).with_name('package_generated_map.py')
MAP = '/Game/Maps/Test/Test'


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def write(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value), encoding='utf-8')


def read(path):
    return json.loads(path.read_text(encoding='utf-8'))


class PackageGeneratedMapTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(prefix='mapkit-package-', dir=os.environ.get('TEMP'))
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        self.source = self.root / 'pass'
        self.output = self.root / 'output'
        self.output.mkdir()
        self.pack = self.output / 'test-pack'
        write(self.source / 'mapkit-map.json', dict(schema='mapkit-map/1', map=MAP, code='Test'))
        self.products = {}
        self.scene('world')
        self.report('scene', 'mapkit-verification/1', checks=1, results=[dict(passed=True)], failed=[],
                    sha256=self.products['world']['sha256'], bytes=self.products['world']['bytes'], leaves=1)
        self.layer('lighting', 'mapkit-lighting-layers/1', {'lightmaps': b'lightmap', 'volume': b'volume'})
        self.layer('env', 'mapkit-env-layers/1', {'sun': b'sun', 'sky': b'sky', 'fog': b'fog'})
        self.layer('materials', 'mapkit-material-layers/1', {'emissive': b'emissive', 'normals': b'normals'})

    def report(self, folder, schema, **extra):
        write(self.source / folder / 'verification.json',
              dict(schema=schema, map=MAP, passed=1, total=1, checks=[dict(passed=True)], **{}) | extra)

    def scene(self, product):
        path = self.source / 'scene' / f'test-{product}.glb'
        path.parent.mkdir(parents=True, exist_ok=True)
        doc = dict(asset={'version': '2.0'}, scenes=[{'nodes': [0]}], nodes=[{'mesh': 0}],
                   meshes=[{'primitives': [{'attributes': {'POSITION': 0}, 'indices': 1}]}],
                   accessors=[{'count': 3, 'min': [0, 0, 0], 'max': [1, 1, 0]}, {'count': 3}])
        data = json.dumps(doc).encode()
        data += b' ' * (-len(data) % 4)
        path.write_bytes(struct.pack('<4sIII4s', b'glTF', 2, 20 + len(data), len(data), b'JSON') + data)
        summary = dict(product=product, glb=str(path), sha256=digest(path), bytes=path.stat().st_size,
                       leaves=1, triangles=1, skipped_placements={}, skipped_primitives={})
        self.products[product] = summary
        evidence = dict(schema='mapkit-scene-evidence/1', summary=summary)
        if product != 'world':
            image = self.source / 'export' / f'{product}.png'
            image.parent.mkdir(parents=True, exist_ok=True)
            def chunk(kind, content):
                return struct.pack('>I', len(content)) + kind + content + struct.pack('>I', zlib.crc32(kind + content))
            image.write_bytes(b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', 1, 1, 8, 6, 0, 0, 0)) +
                              chunk(b'IDAT', zlib.compress(b'\0\xff\xff\xff\xff')) + chunk(b'IEND', b''))
            evidence.update(materials=[dict(package=f'ShooterGame/Content/{product}.uasset', name=product,
                                            shading='MSM_Unlit', blend='BLEND_Opaque')],
                            images=[dict(source=str(image), source_sha256=digest(image), source_size=[1, 1])])
            write(self.source / 'export' / 'job' / 'materials' / 'ShooterGame' / 'Content' / f'{product}.properties.json',
                  {'Properties': {'TextureParameterValues': [{'ParameterInfo': {'Name': 'Diffuse'},
                   'ParameterValue': {'ObjectName': f"Texture2D'{product}'"}}]}})
        write(path.with_suffix('.evidence.json'), evidence)
        write(self.source / 'scene' / 'scene-manifest.json',
              dict(schema='mapkit-scene-manifest/1', map=MAP, code='Test', products=self.products))

    def layer(self, stage, schema, contents):
        folder = self.source / stage
        copy, files, layers = {}, {}, {}
        for name, data in contents.items():
            destination = 'source-lighting' if name in ('sun', 'sky') else name
            relative = f'{destination}/{name}.bin'
            path = folder / relative
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(data)
            copy[destination + '/'] = str(path.parent)
            files[relative] = dict(bytes=len(data), sha256=digest(path))
            layers[name] = dict(file=relative, sha256=digest(path))
        pin = self.products['world']['sha256']
        products = dict(layers)
        if stage == 'env':
            layers['sun'] = {'sun': layers['sun'], 'sky': layers.pop('sky')}
        write(folder / 'map-pack-layers.json', dict(schema=schema, map=MAP, scene_sha256=pin,
              copy_into_pack=copy, files=files, layers=layers))
        report_schema = 'mapkit-materials-verification/1' if stage == 'materials' else f'mapkit-{stage}-verification/1'
        self.report(stage, report_schema, scene_sha256=pin)
        if stage == 'materials':
            write(folder / 'materials-evidence.json', dict(schema='mapkit-materials/1', map=MAP,
                  scene={'sha256': pin}, products=layers))
        if stage == 'env':
            write(folder / 'environment-evidence.json', dict(schema='mapkit-environment/1', map=MAP,
                  products=products, refused=[]))

    def run_pack(self, *extra):
        self.assertTrue(SCRIPT.is_file(), 'completed-pass packaging command is missing')
        return subprocess.run([sys.executable, '-B', str(SCRIPT), '--pass-dir', str(self.source),
                               '--output-root', str(self.output), '--out', str(self.pack), '--name', 'Synthetic', *extra],
                              capture_output=True, text=True)

    def accepted(self, *extra):
        result = self.run_pack(*extra)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        return read(self.pack / 'map-manifest.json')

    def refused(self):
        result = self.run_pack()
        self.assertNotEqual(result.returncode, 0)
        self.assertFalse(self.pack.exists(), result.stdout + result.stderr)

    def test_packages_all_verified_layers_and_frozen_evidence(self):
        manifest = self.accepted()
        self.assertEqual(set(manifest['layers']), {'lightmaps', 'volume', 'sun', 'fog', 'normals', 'emissive'})
        self.assertEqual(manifest['scene'].get('leaves'), 1)
        self.assertNotIn('native_compatibility', manifest)
        receipt = self.pack / manifest['generated_pass']['file']
        self.assertEqual(digest(receipt), manifest['generated_pass']['sha256'])
        audit = read(receipt)
        self.assertEqual(audit['map'], MAP)
        self.assertEqual(audit['rendering_parity'], 'not_established')
        self.assertIn('lighting/map-pack-layers.json', audit['evidence'])
        self.assertTrue((receipt.parent / 'lighting/map-pack-layers.json').is_file())
        (self.source / 'scene/test-world.glb').write_bytes(b'changed after packaging')
        self.assertEqual(digest(self.pack / 'scene.glb'), manifest['scene']['sha256'])

    def test_objects_that_change_during_a_match_are_an_extra(self):
        self.layer('objects', 'mapkit-object-layers/1', {'objects': b'objects'})
        manifest = self.accepted()
        self.assertEqual(manifest['layers']['objects']['file'], 'objects/objects.bin')
        self.assertTrue((self.pack / 'objects/objects.bin').is_file())

    def test_a_failed_objects_report_refuses(self):
        self.layer('objects', 'mapkit-object-layers/1', {'objects': b'objects'})
        write(self.source / 'objects' / 'verification.json', dict(schema='mapkit-objects-verification/1', map=MAP, passed=0, total=1, checks=[dict(passed=False)]))
        self.refused()

    def test_discovers_all_generated_sky_parts(self):
        self.scene('sky')
        self.scene('sky-part-001')
        manifest = self.accepted()
        self.assertEqual(manifest['layers']['sky_dome']['additional'][0]['material'], 'sky-part-001')
        self.assertTrue((self.pack / 'sky/part-001/sky-part-001.png').is_file())

    def test_failed_or_inconsistent_reports_refuse(self):
        for stage, mutation in [('scene', {'passed': 0}), ('lighting', {'checks': [{'passed': False}]}),
                                ('env', {'total': 2}), ('materials', {'scene_sha256': '0' * 64})]:
            path = self.source / stage / 'verification.json'
            original = read(path)
            write(path, original | mutation)
            with self.subTest(stage=stage):
                self.refused()
            write(path, original)

    def test_missing_handoff_never_downgrades_to_flat_pack(self):
        (self.source / 'materials/map-pack-layers.json').unlink()
        self.refused()

    def test_modified_pinned_file_refuses(self):
        (self.source / 'lighting/lightmaps/lightmaps.bin').write_bytes(b'wrong')
        self.refused()

    def mra_pair(self, with_texture):
        binding = {'Material': 'Fixture', 'MaterialFile': 'material.json', 'Mra': '/Game/MaskA.MaskA'}
        self.layer('materials', 'mapkit-material-layers/1', {'mra': json.dumps({'Bindings': [binding]}).encode()})
        path = self.source / 'materials/mra/material.json'
        write(path, {'Textures': {'PM_Diffuse': '/Game/ColorB.ColorB', 'PM_SpecularMasks': '/Game/MaskA.MaskA',
                                 'Diffuse A': '/Game/ColorA.ColorA', 'Diffuse B': '/Game/ColorB.ColorB',
                                 'MRA A': '/Game/MaskA.MaskA', 'MRA B': '/Game/MaskB.MaskB'}})
        receipt_path = self.source / 'materials/map-pack-layers.json'
        receipt = read(receipt_path)
        receipt['files']['mra/material.json'] = {'bytes': path.stat().st_size, 'sha256': digest(path)}
        write(receipt_path, receipt)
        if with_texture:
            texture = self.source / 'export/job/export/ShooterGame/Content/MaskB.png'
            texture.parent.mkdir(parents=True, exist_ok=True)
            texture.write_bytes(b'synthetic pairing source, not rendered')

    def test_mra_pairing_cannot_silently_drop_binding(self):
        self.mra_pair(False)
        self.refused()

    def test_mra_pairing_retains_native_source_and_derivation(self):
        self.mra_pair(True)
        manifest = self.accepted()
        self.assertEqual(manifest['derived_layers']['mra']['changes'][0]['to'], '/Game/MaskB.MaskB')
        self.assertEqual(manifest['layers']['mra']['count'], 1)

    def test_conflicting_mra_exports_refuse_instead_of_picking_first(self):
        self.mra_pair(True)
        other = self.source / 'export/other/export/ShooterGame/Content/MaskB.png'
        other.parent.mkdir(parents=True, exist_ok=True)
        other.write_bytes(b'different native bytes')
        self.refused()

    def test_unpinned_copied_file_refuses(self):
        (self.source / 'lighting/lightmaps/extra.bin').write_bytes(b'unpinned')
        self.refused()

    def test_sky_material_path_cannot_escape_the_pass(self):
        self.scene('sky')
        path = self.source / 'scene/test-sky.evidence.json'
        evidence = read(path)
        evidence['materials'][0]['package'] = '../outside.uasset'
        write(path, evidence)
        self.refused()

    def test_missing_generated_material_layer_refuses(self):
        path = self.source / 'materials/map-pack-layers.json'
        receipt = read(path)
        del receipt['layers']['emissive']
        write(path, receipt)
        self.refused()

    def test_map_mismatch_refuses(self):
        path = self.source / 'env/map-pack-layers.json'
        write(path, read(path) | {'map': '/Game/Maps/Other/Other'})
        self.refused()

    def test_environment_product_pin_cannot_drift_from_handoff(self):
        path = self.source / 'env/environment-evidence.json'
        evidence = read(path)
        evidence['products']['sky']['sha256'] = '0' * 64
        write(path, evidence)
        self.refused()

    def test_material_report_must_carry_the_scene_pin(self):
        path = self.source / 'materials/verification.json'
        report = read(path)
        del report['scene_sha256']
        write(path, report)
        self.refused()

    def test_failed_sky_wrapping_leaves_no_partial_destination(self):
        self.scene('sky')
        path = self.source / 'scene/test-sky.evidence.json'
        evidence = read(path)
        evidence['materials'][0]['shading'] = 'MSM_DefaultLit'
        write(path, evidence)
        self.refused()
        self.assertEqual(list(self.output.iterdir()), [])

    def test_explicit_compatibility_evidence_is_preserved_without_inference(self):
        proof = self.root / 'compatibility.json'
        write(proof, {'schema': 'mvm-map-compatibility-evidence-1', 'codename': 'Test',
              'native_package': MAP, 'replay_builds': ['++Ares-Core+release-13.08'],
              'kind': 'source_native_metadata', 'native_property_proof': 'Synthetic metadata test only.',
              'property_chain': [{'source': {'file': 'fixture.json', 'sha256': 'a' * 64},
                                  'json_pointer': '/MapURL', 'value': MAP}]})
        manifest = self.accepted('--compatibility-evidence', str(proof))
        self.assertEqual(manifest['native_compatibility']['replay_builds'], ['++Ares-Core+release-13.08'])
        self.assertEqual(read(self.pack / 'native-compatibility.json'), read(proof))

    def test_explicit_rerun_tags_select_their_evidence(self):
        for before, after in [('env', 'env-r2'), ('materials', 'materials-r2')]:
            shutil.copytree(self.source / before, self.source / after)
            path = self.source / after / 'map-pack-layers.json'
            receipt = read(path)
            receipt['copy_into_pack'] = {key: value.replace(str(self.source / before), str(self.source / after))
                                         for key, value in receipt['copy_into_pack'].items()}
            write(path, receipt)
        manifest = self.accepted('--env-tag', 'env-r2', '--materials-tag', 'materials-r2')
        receipt = read(self.pack / manifest['generated_pass']['file'])
        self.assertIn('env-r2/verification.json', receipt['evidence'])

    def test_case_colliding_pack_destinations_refuse(self):
        path = self.source / 'materials/map-pack-layers.json'
        receipt = read(path)
        old = receipt['copy_into_pack'].pop('normals/')
        receipt['copy_into_pack']['FOG/'] = old
        (Path(old) / 'normals.bin').rename(Path(old) / 'fog.bin')
        entry = receipt['files'].pop('normals/normals.bin')
        receipt['files']['FOG/fog.bin'] = entry
        receipt['layers']['normals']['file'] = 'FOG/fog.bin'
        write(path, receipt)
        self.refused()

    def test_orphan_or_missing_sky_refuses(self):
        shutil.copyfile(self.source / 'scene/test-world.glb', self.source / 'scene/test-sky.glb')
        self.refused()

    def test_stage_collision_refuses(self):
        path = self.source / 'env/map-pack-layers.json'
        receipt = read(path)
        receipt['layers']['volume'] = receipt['layers']['fog']
        write(path, receipt)
        self.refused()

    def test_output_boundary_and_existing_destination_are_protected(self):
        self.pack = self.root / 'outside'
        self.refused()
        self.pack = self.output / 'test-pack'
        self.pack.mkdir()
        marker = self.pack / 'marker'
        marker.write_text('untouched')
        self.assertNotEqual(self.run_pack().returncode, 0)
        self.assertEqual(marker.read_text(), 'untouched')

    def test_receipt_cannot_copy_external_or_unpinned_files(self):
        path = self.source / 'lighting/map-pack-layers.json'
        receipt = read(path)
        receipt['copy_into_pack']['lightmaps/'] = str(self.output)
        write(path, receipt)
        self.refused()

    def test_unsupported_generated_product_refuses(self):
        path = self.source / 'scene/scene-manifest.json'
        value = read(path)
        value['products']['vfx'] = value['products']['world']
        write(path, value)
        self.refused()


if __name__ == '__main__':
    unittest.main()
