import json
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from mk_export import export, index_exports


class ExportRecoveryTests(unittest.TestCase):
    package = 'ShooterGame/Content/Maps/Test/mesh.uasset'
    stem = package.removesuffix('.uasset').lower()
    first = 'map-test-001'
    second = 'map-test-002'

    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        (self.root / 'plan' / 'jobs').mkdir(parents=True)
        (self.root / 'export').mkdir()

    def plan(self, name, package):
        (self.root / 'plan' / 'jobs' / f'{name}.json').write_text(
            json.dumps({'items': [{'path': package}]}), encoding='utf-8')

    def receipt(self, folder, success, package=None):
        package = package or self.package
        folder.mkdir()
        (folder / 'provenance.json').write_text(json.dumps({
            'ExitCode': 0 if success else 1,
            'FatalError': None if success else 'native export interrupted',
            'ItemCount': 1,
            'ItemsPassed': 1,
            # A completed item and its output can precede a batch-level failure.
            'Items': [{'Path': package, 'Passed': True}],
            'Outputs': [{'Path': f"export/{package.removesuffix('.uasset')}.glb",
                         'Sha256': 'a' * 64 if success else 'b' * 64, 'Bytes': 1}],
        }), encoding='utf-8')

    def test_failed_export_cannot_shadow_successful_geometry(self):
        target = self.root / 'export'
        self.receipt(target / self.first, False)
        self.assertNotIn(self.package, index_exports(self.root)['passed'])
        self.receipt(target / self.second, True)
        index = index_exports(self.root)
        self.assertEqual(index['jobs'], [self.second])
        self.assertEqual(index['glb'][self.stem]['sha256'], 'a' * 64)

    def test_resume_preserves_failed_receipt_and_retries_job(self):
        self.plan(self.first, self.package)
        target = self.root / 'export'
        self.receipt(target / self.first, False)
        original = (target / self.first / 'provenance.json').read_bytes()

        def run(_, args, timeout):
            self.receipt(args[1], True)
            return 0, []

        with patch('mk_export.run_native', side_effect=run) as native:
            self.assertTrue(export(self.root))
        native.assert_called_once()
        self.assertEqual((target / f'{self.first}.incomplete-1' / 'provenance.json').read_bytes(), original)
        self.assertIn(self.package, index_exports(self.root)['passed'])

    def test_memory_shortage_keeps_the_partial_output_and_tries_again(self):
        self.plan(self.first, self.package)
        calls = []

        def run(_, args, timeout):
            calls.append(args[1])
            if len(calls) == 1:
                args[1].mkdir()
                (args[1] / 'partial.bin').write_bytes(b'x')
                return 97, ['GUARD: available physical RAM floor', 'exit=97']
            self.receipt(args[1], True)
            return 0, []

        with patch('mk_export.run_native', side_effect=run):
            self.assertTrue(export(self.root))
        self.assertEqual(len(calls), 2)
        self.assertTrue((self.root / 'export' / f'{self.first}.incomplete-1' / 'partial.bin').exists())

    def test_failure_stops_before_another_planned_job(self):
        self.plan(self.first, self.package)
        self.plan(self.second, self.package.replace('mesh', 'other'))

        def run(_, args, timeout):
            self.receipt(args[1], False)
            return 1, []

        with patch('mk_export.run_native', side_effect=run) as native:
            with self.assertRaisesRegex(SystemExit, self.first):
                export(self.root)
        native.assert_called_once()
        self.assertFalse((self.root / 'export' / self.second).exists())
        self.assertNotIn(self.stem, index_exports(self.root)['glb'])
