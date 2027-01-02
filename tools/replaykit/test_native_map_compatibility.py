"""Tiny pinned native-map identity evidence fixtures; no native source reads."""
import copy
import hashlib
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import prepare_replay


ROOT = Path(__file__).resolve().parents[2]
BUILD = '++Ares-Core+release-13.08'
PACKAGE = '/Game/Maps/UnknownCode/UnknownCode'


class NativeCompatibilityTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(dir=ROOT / '.local' / 'tmp')
        self.addCleanup(self.temp.cleanup)
        self.base = Path(self.temp.name)
        self.pack = self.base / 'map'
        self.pack.mkdir()
        self.evidence = dict(schema='mvm-map-compatibility-evidence-1', codename='UnknownCode',
            native_package=PACKAGE, replay_builds=[BUILD], kind='source_native_metadata',
            native_property_proof='Fixture native map-definition property explicitly references this package.',
            property_chain=[dict(source=dict(file='../../unopened-source-property.json', sha256='0'*64),
                                 json_pointer='/Fixture/NativeMapPackage', value=PACKAGE)])
        self.manifest = dict(schema='mvm-map-pack-1', codename='UnknownCode', name='Fixture', placeholder=False,
            scene=dict(file='scene.glb', sha256=hashlib.sha256(b'fixture scene').hexdigest()),
            layers=dict(fixture=dict(file='scene.glb', sha256=hashlib.sha256(b'fixture scene').hexdigest())),
            native_compatibility=dict(native_package=PACKAGE, replay_builds=[BUILD],
                evidence=dict(file='evidence.json', sha256=''), basis='Fixture source metadata identity'))
        (self.pack / 'scene.glb').write_bytes(b'fixture scene')
        self.pin_evidence()

    def pin_evidence(self, raw=None):
        raw = json.dumps(self.evidence).encode() if raw is None else raw
        (self.pack / 'evidence.json').write_bytes(raw)
        self.manifest['native_compatibility']['evidence']['sha256'] = hashlib.sha256(raw).hexdigest()

    def validate(self, build=BUILD):
        helper = getattr(prepare_replay, 'validate_native_compatibility', None)
        self.assertIsNotNone(helper, 'worker must revalidate native compatibility evidence before Ready')
        return helper(self.manifest, self.pack, PACKAGE, 'UnknownCode', build)

    def selected(self):
        manifest_path = self.pack / 'map-manifest.json'
        manifest_path.write_text(json.dumps(self.manifest))
        entry = dict(codename='UnknownCode', native_package=PACKAGE, replay_builds=[BUILD], placeholder=False,
            manifest_path=str(manifest_path), manifest_sha256=prepare_replay.sha(manifest_path))
        return prepare_replay.select_map({'maps': [entry]}, PACKAGE, 'UnknownCode', self.base, BUILD)

    def test_valid_unknown_native_package_is_supported_with_exact_pinned_evidence(self):
        self.assertTrue(self.validate())
        self.assertIsNotNone(self.selected())

    def test_legacy_map_without_native_section_keeps_existing_support(self):
        self.manifest.pop('native_compatibility')
        self.assertTrue(self.validate())
        self.assertIsNotNone(self.selected())

    def test_empty_build_claim_cannot_claim_current_replay_build(self):
        self.manifest['native_compatibility']['replay_builds'] = []
        self.assertFalse(self.validate())
        self.assertIsNone(self.selected())

    def test_current_build_must_be_in_validated_evidence_builds(self):
        self.assertFalse(self.validate('++Ares-Core+release-13.09'))

    def test_changed_evidence_bytes_are_rejected_at_map_selection(self):
        (self.pack / 'evidence.json').write_bytes(b'changed proof')
        with self.assertRaisesRegex(ValueError, 'compatibility'):
            self.selected()

    def test_claim_and_evidence_code_package_and_builds_must_match_exactly(self):
        for key, value in [('codename', 'Other'), ('native_package', '/Game/Maps/Other/Other'),
                           ('replay_builds', ['++Ares-Core+release-13.09'])]:
            with self.subTest(key=key):
                original = copy.deepcopy(self.evidence)
                self.evidence[key] = value
                self.pin_evidence()
                with self.assertRaisesRegex(ValueError, 'compatibility'):
                    self.validate()
                self.evidence = original
        self.pin_evidence()

    def test_noncanonical_or_duplicate_builds_are_rejected(self):
        for builds in [[BUILD, BUILD], ['13.08'], [BUILD+' '], ['++Ares-Core+release-X.08']]:
            with self.subTest(builds=builds):
                self.manifest['native_compatibility']['replay_builds'] = builds
                self.evidence['replay_builds'] = builds
                self.pin_evidence()
                with self.assertRaisesRegex(ValueError, 'compatibility'):
                    self.validate()

    def test_unknown_kind_empty_or_structured_proof_and_empty_basis_are_rejected(self):
        cases = [('kind', 'source-native-metadata'), ('native_property_proof', ''),
                 ('native_property_proof', '  '), ('native_property_proof', {'property': 'freeform object'})]
        for key, value in cases:
            with self.subTest(key=key, value=value):
                original = copy.deepcopy(self.evidence)
                self.evidence[key] = value
                self.pin_evidence()
                with self.assertRaisesRegex(ValueError, 'compatibility'):
                    self.validate()
                self.evidence = original
        self.pin_evidence()
        self.manifest['native_compatibility']['basis'] = ' '
        with self.assertRaisesRegex(ValueError, 'compatibility'):
            self.validate()

    def test_proof_basis_and_evidence_sizes_are_bounded(self):
        self.evidence['native_property_proof'] = 'x' * 32769
        self.pin_evidence()
        with self.assertRaisesRegex(ValueError, 'compatibility'):
            self.validate()
        self.evidence['native_property_proof'] = 'fixture'
        self.pin_evidence()
        self.manifest['native_compatibility']['basis'] = 'x' * 4097
        with self.assertRaisesRegex(ValueError, 'compatibility'):
            self.validate()
        self.manifest['native_compatibility']['basis'] = 'fixture'
        self.pin_evidence(b' ' * ((1 << 20) + 1))
        with self.assertRaisesRegex(ValueError, 'compatibility'):
            self.validate()

    def test_absolute_traversal_and_reparse_evidence_paths_are_rejected(self):
        for name in [str((self.pack / 'evidence.json').resolve()), '../outside.json']:
            with self.subTest(path=name):
                self.manifest['native_compatibility']['evidence']['file'] = name
                with self.assertRaisesRegex(ValueError, 'compatibility'):
                    self.validate()
        self.manifest['native_compatibility']['evidence']['file'] = 'evidence.json'
        original = Path.is_symlink
        with patch.object(Path, 'is_symlink', lambda path: path.name == 'evidence.json' or original(path)):
            with self.assertRaisesRegex(ValueError, 'compatibility'):
                self.validate()

    def test_deep_evidence_is_rejected_without_following_provenance(self):
        nested = None
        for _ in range(49):
            nested = [nested]
        self.evidence['property_chain'] = nested
        self.pin_evidence()
        with self.assertRaisesRegex(ValueError, 'compatibility'):
            self.validate()
        self.evidence['property_chain'] = [dict(source=dict(file='../../unopened-private-reference', sha256='0'*64),
            json_pointer='/Fixture/Property', value=PACKAGE)]
        self.pin_evidence()
        self.assertTrue(self.validate())

    def test_property_chain_is_required_bounded_and_has_pinned_source_pointer_and_value(self):
        valid = copy.deepcopy(self.evidence['property_chain'])
        # Patch 13.11 has 18 unencrypted IoStore containers -> 15 + 3*18 = 69 edges.
        self.evidence['property_chain'] = valid * 69
        self.pin_evidence()
        self.assertTrue(self.validate())
        cases = [None, [], {}, [dict(source=dict(file='source.json', sha256='X'*64), json_pointer='/P', value=PACKAGE)],
                 [dict(source=dict(file='source.json', sha256='0'*64), json_pointer='P', value=PACKAGE)],
                 [dict(source=dict(file='source.json', sha256='0'*64), json_pointer='/P')], valid*513,
                 [dict(source=dict(file='x'*32769, sha256='0'*64), json_pointer='/P', value=PACKAGE)],
                 [dict(source=dict(file='source\0.json', sha256='0'*64), json_pointer='/P', value=PACKAGE)],
                 [dict(source=dict(file='source.json', sha256='0'*64), json_pointer='/'+'x'*4096, value=PACKAGE)]]
        for chain in cases:
            with self.subTest(chain_type=type(chain).__name__):
                self.evidence['property_chain'] = chain
                self.pin_evidence()
                with self.assertRaisesRegex(ValueError, 'compatibility'):
                    self.validate()

    def test_generic_compatibility_requires_nonempty_runtime_layers(self):
        for value in [None, {}, []]:
            with self.subTest(value=value):
                self.manifest['layers'] = value
                with self.assertRaisesRegex(ValueError, 'compatibility'):
                    self.validate()


if __name__ == '__main__':
    unittest.main()
