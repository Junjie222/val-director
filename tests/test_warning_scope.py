"""Real retained diagnostics; counterfactual mutations test fail-closed admission."""
from copy import deepcopy
import json
from pathlib import Path
import unittest
from actor_tracks import movement_warning_scope


class CapturedWarningTests(unittest.TestCase):
    def test_only_audited_round_summary_diagnostics_are_admitted(self):
        fixture=json.loads((Path(__file__).parent/'fixtures/captured-warning-manifests.json').read_text(encoding='utf-8-sig'))
        for manifest in fixture['manifests']:
            self.assertEqual(movement_warning_scope(manifest),('RoundResults',))
            for key,bad in [('field_name','Movement'),('code','partial_bunch_error'),('message','different layout')]:
                altered=deepcopy(manifest);altered['diagnostics'][0][key]=bad
                with self.subTest(key=key),self.assertRaises(ValueError):
                    movement_warning_scope(altered)
            altered=deepcopy(manifest);altered['suppressed_diagnostic_count']=1
            with self.assertRaises(ValueError):movement_warning_scope(altered)
