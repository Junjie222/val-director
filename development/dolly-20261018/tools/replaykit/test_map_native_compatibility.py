import copy
import hashlib
import json
from pathlib import Path
import tempfile
import unittest
import make_map_pack

REPO=next(p for p in Path(__file__).resolve().parents if (p/'AGENTS.md').is_file())

class NativeCompatibilityTests(unittest.TestCase):
    def setUp(self):
        tmp=REPO/'.local/tmp';tmp.mkdir(parents=True,exist_ok=True)
        self.folder=tempfile.TemporaryDirectory(prefix='map-compat-',dir=tmp)
        self.root=Path(self.folder.name).resolve();self.assertTrue(self.root.is_relative_to(REPO))
        self.out=self.root/'pack';self.out.mkdir()
        self.proof={'schema':'mvm-map-compatibility-evidence-1','codename':'Duality',
            'native_package':'/Game/Maps/Duality/Duality','replay_builds':['++Ares-Core+release-13.08'],
            'kind':'source_native_metadata','native_property_proof':'Fixture native label and persistent world reference.',
            'property_chain':[{'source':{'file':'fixture.metadata.json','sha256':'a'*64},'json_pointer':'/Properties/MapURL','value':'/Game/Maps/Duality/Duality'}]}
        self.file=self.root/'proof.json'
    def tearDown(self):self.folder.cleanup()
    def write(self,value):self.file.write_text(json.dumps(value),encoding='utf-8')
    def test_identity_and_proof_are_frozen_in_pack(self):
        self.write(self.proof)
        claim=make_map_pack.attach_native_compatibility(self.out,self.file,'Duality')
        frozen=self.out/claim['evidence']['file']
        self.assertEqual(claim['native_package'],self.proof['native_package'])
        self.assertEqual(claim['replay_builds'],self.proof['replay_builds'])
        self.assertEqual(hashlib.sha256(frozen.read_bytes()).hexdigest(),claim['evidence']['sha256'])
        self.file.write_text('changed after staging',encoding='utf-8')
        self.assertEqual(json.loads(frozen.read_text()),self.proof)
    def test_incomplete_or_conflicting_identity_is_refused(self):
        mutations=[{'codename':'Triad'},{'native_package':'/Game/Maps/Triad/Triad'},
            {'replay_builds':[]},{'replay_builds':['13.08']},{'replay_builds':['++Ares-Core+release-13.08']*2},
            {'replay_builds':['++Ares-Core+release-13.'+str(i) for i in range(17)]},
            {'kind':'filename_guess'},{'native_property_proof':''},{'property_chain':[]},
            {'schema':'unrelated'}]
        for mutation in mutations:
            with self.subTest(mutation=mutation):
                proof=copy.deepcopy(self.proof);proof.update(mutation);self.write(proof)
                with self.assertRaises(ValueError):make_map_pack.attach_native_compatibility(self.out,self.file,'Duality')
        self.assertFalse(list(self.out.iterdir()))
    def test_oversized_evidence_is_refused(self):
        self.file.write_bytes(b' '*((1<<20)+1))
        with self.assertRaises(ValueError):make_map_pack.attach_native_compatibility(self.out,self.file,'Duality')

if __name__=='__main__':unittest.main()
