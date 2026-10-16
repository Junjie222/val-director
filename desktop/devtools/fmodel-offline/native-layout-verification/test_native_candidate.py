"""Real copied-CDO regression: wrong native widths and component associations."""
from pathlib import Path
import json,sys,unittest
target=Path(sys.argv.pop(1))
data=json.loads(target.read_text())
class OwnedNativeLayoutRegression(unittest.TestCase):
    def test_native_widths_decode_all_three_owned_defaults(self):
        for r in data['Records']:
            with self.subTest(package=r['ExportName']):
                self.assertFalse([t for t in r['Trace'] if 'Error' in t], 'native property width/order mismatch')
                self.assertFalse(r['InvalidReferences'], 'native field decoded as invalid object reference')
                self.assertIn(r['ExportEnd']-r['Trace'][-1]['End'],(0,4), 'unconsumed CDO data')
    def test_named_native_components_match_asset_references(self):
        expected={'Persistence':('Persistence','RoundPersistenceComponent'),
                  'AbilitiesAndBuffs':('AbilitiesAndBuffsComponent','AresAbilitySystemComponent'),
                  'BlindManagerComponent':('BlindManagerComponent','BlindManagerComponent'),
                  'FresnelComponent':('FresnelComponent','FresnelComponent'),
                  'Inventory':('InventoryComponent','AresInventory'),
                  'DamageHandler':('DamageHandlerComponent','DamageableComponent')}
        for r in data['Records']:
            for name,(target_name,target_class)in expected.items():
                found=[t for t in r['Trace'] if t['Name']==name and t['Nonzero']]
                self.assertTrue(found, 'required named native component missing from decoded default')
                with self.subTest(package=r['ExportName'],field=name):
                    ref=found[0].get('Reference') or {}
                    self.assertEqual(ref.get('Target'),target_name)
                    self.assertEqual(ref.get('DeclaredClass'),target_class)
if __name__=='__main__':unittest.main()
