"""Pinned rich products remain usable without claiming a generic native reducer."""
import json
import unittest
import test_stage_replay_pack as fixtures
from test_stage_replay_pack import write, digest

class SupplementalLayerTests(unittest.TestCase):
    setUp = fixtures.StageLayerTests.setUp
    stage = fixtures.StageLayerTests.stage
    death = fixtures.StageLayerTests.death
    def receipt(self):
        layer = self.death()
        return write(self.root/'rich.json', {
            'schema':'mvm-replay-supplemental-layers-1',
            'source_replay_sha256':self.sha,
            'match_data_sha256':digest(self.match/'match-data.json'),
            'layers':{'deaths':{'file':layer.name,'sha256':digest(layer)}}})

    def mutate(self, callback):
        path=self.receipt(); data=json.loads(path.read_text()); callback(data)
        write(path,data)
        result=self.stage('--supplemental-layers',path)
        self.assertNotEqual(result.returncode,0)
        self.assertFalse((self.root/'pack').exists())

    def test_supplemental_stages_verified_existing_deaths(self):
        result=self.stage('--supplemental-layers',self.receipt())
        self.assertEqual(result.returncode,0,result.stderr)
        pack=json.loads((self.root/'pack/replay-manifest.json').read_text())
        self.assertEqual(pack['layers']['deaths']['counts'],{'recorded':0})
        self.assertNotIn('deaths',pack['absent_layers'])

    def test_supplemental_wrong_replay_rejected(self):
        self.mutate(lambda d:d.update(source_replay_sha256='0'*64))

    def test_supplemental_different_canonical_match_rejected(self):
        self.mutate(lambda d:d.update(match_data_sha256='0'*64))

    def test_supplemental_tampered_layer_rejected(self):
        self.mutate(lambda d:d['layers']['deaths'].update(sha256='0'*64))

    def test_supplemental_escape_rejected(self):
        self.mutate(lambda d:d['layers']['deaths'].update(file='../death.json'))

    def test_supplemental_unknown_layer_rejected(self):
        self.mutate(lambda d:d['layers'].update(guessed={}))

    def test_supplemental_does_not_overwrite_explicit_layer(self):
        result=self.stage('--supplemental-layers',self.receipt(),'--deaths',self.death())
        self.assertNotEqual(result.returncode,0)
        self.assertFalse((self.root/'pack').exists())

    def test_supplemental_cannot_be_declared_absent(self):
        result=self.stage('--supplemental-layers',self.receipt(),'--absent','deaths=missing')
        self.assertNotEqual(result.returncode,0)
        self.assertFalse((self.root/'pack').exists())
