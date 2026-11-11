"""Map packaging owned-write boundary regressions; synthetic data only."""
import json
from pathlib import Path
import os
import tempfile
import unittest
import make_map_pack

class MapOutputTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory(dir=os.environ.get('TEMP'))
        self.addCleanup(self.temp.cleanup)
        self.root=Path(self.temp.name)
        self.out=self.root/'pack';self.out.mkdir()
        self.source=self.root/'source';self.source.mkdir()
        (self.source/'data.txt').write_text('fixture')
    def test_layer_destination_escape_rejected_before_copy(self):
        for dest in ('../escaped',str(self.root/'absolute')):
            manifest=self.root/'layers.json'
            manifest.write_text(json.dumps(dict(schema='mapkit-fixture/1',copy_into_pack={dest:str(self.source)},files={},layers={})))
            with self.assertRaisesRegex(ValueError,'escapes'):
                make_map_pack.mapkit_layers(self.out,'0'*64,[manifest])
        self.assertFalse((self.root/'escaped').exists())
        self.assertFalse((self.root/'absolute').exists())
    def test_valid_nested_layer_still_copies_and_verifies(self):
        manifest=self.root/'layers.json'
        manifest.write_text(json.dumps(dict(schema='mapkit-fixture/1',copy_into_pack={'textures':str(self.source)},
            files={'textures/data.txt':dict(bytes=7,sha256=make_map_pack.sha(self.source/'data.txt'))},layers={})))
        layers,sources=make_map_pack.mapkit_layers(self.out,'0'*64,[manifest])
        self.assertEqual((self.out/'textures/data.txt').read_text(),'fixture')
        self.assertEqual(len(sources),1)
if __name__=='__main__':unittest.main()
