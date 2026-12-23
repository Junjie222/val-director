import importlib.util
import json
import os
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import mapkit
import mk_common


class NativeInputTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.exe = self.root / 'MapCensus.exe'
        self.exe.touch()
        self.map = '/Game/Maps/Test/Test'

    def run_census(self):
        with patch.object(mapkit, 'MAP_CENSUS', self.exe), \
             patch.object(mk_common, 'valorant_running', return_value=False), \
             patch.object(mk_common.subprocess, 'run', side_effect=AssertionError('native process launched')):
            return mapkit.census(self.root / 'map', self.map)

    def test_census_requires_explicit_game_and_mapping_paths(self):
        with patch.object(mk_common, 'PAKS', None), patch.object(mk_common, 'USMAP', None):
            with self.assertRaisesRegex(SystemExit, r'(?s)MVM_PAKS.*MVM_USMAP'):
                self.run_census()

    def test_defaults_stay_in_the_workspace_and_explicit_paths_are_retained(self):
        spec = importlib.util.spec_from_file_location('mapkit_config_fixture', mk_common.__file__)
        config = importlib.util.module_from_spec(spec)
        keys = ('MVM_PAKS', 'MVM_USMAP', 'MVM_TASK5', 'MVM_BUNDLE', 'MVM_RUN_LOCKED', 'MVM_AGENT_EXPORT')
        with patch.dict(os.environ, {key: '' for key in keys}):
            spec.loader.exec_module(config)
        self.assertIsNone(config.PAKS)
        self.assertIsNone(config.USMAP)
        for path in (config.TASK5, config.BUNDLE, config.RUN_LOCKED, config.AGENT_EXPORT):
            self.assertTrue(Path(config.plain_path(path)).is_relative_to(config.WORKSPACE), path)
        overrides = {key: str(self.root / key) for key in keys}
        with patch.dict(os.environ, overrides):
            spec.loader.exec_module(config)
        for key, path in overrides.items():
            self.assertEqual(Path(config.plain_path(getattr(config, key.removeprefix('MVM_')))), Path(path))

    def test_census_rejects_wrong_input_kinds_before_launch(self):
        wrong_paks = self.root / 'not-a-directory'
        wrong_paks.touch()
        wrong_mapping = self.root / 'not-a-file'
        wrong_mapping.mkdir()
        with patch.object(mk_common, 'PAKS', wrong_paks), patch.object(mk_common, 'USMAP', wrong_mapping):
            with self.assertRaisesRegex(SystemExit, r'(?s)MVM_PAKS.*not-a-directory.*MVM_USMAP.*not-a-file'):
                self.run_census()

    def test_native_preflight_preserves_guard_argument_order(self):
        bundle, paks, mapping = (self.root / name for name in ('bundle', 'game paks', 'patch.usmap'))
        bundle.mkdir()
        paks.mkdir()
        mapping.touch()
        with patch.object(mk_common, 'BUNDLE', bundle), patch.object(mk_common, 'PAKS', paks), \
             patch.object(mk_common, 'USMAP', mapping), patch.object(mk_common, 'run_locked', return_value=(0, [])) as guard:
            self.assertEqual(mk_common.run_native(self.exe, [self.map, self.root / 'census'], 30), (0, []))
        guard.assert_called_once_with(self.exe, [bundle, paks, mapping, self.map, self.root / 'census'], 30)

    def test_cached_census_can_be_read_without_installed_assets(self):
        census = self.root / 'map' / 'census'
        census.mkdir(parents=True)
        counts = {'Levels': 3}
        (census / 'census.json').write_text(json.dumps({'Map': self.map, 'Counts': counts}), encoding='utf-8')
        with patch.object(mk_common, 'PAKS', None), patch.object(mk_common, 'USMAP', None):
            self.assertEqual(self.run_census(), counts)
