from pathlib import Path
import json,sys,unittest,numpy as np
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'fidelity-pass'))
from fidelity_pose_rig import load_gltf
class ActualScenePackageTests(unittest.TestCase):
 def test_snapshot_is_self_contained_and_preserves_observed_world_points(self):
  root=Path(__file__).resolve().parent;file=root/'package-input/B Site Partial Snapshot.glb'
  self.assertTrue(file.is_file(),'packaged actual B Site scene is missing')
  doc,read=load_gltf(file)
  self.assertEqual(len(doc['nodes']),14)
  self.assertFalse(doc.get('skins'));self.assertFalse(doc.get('animations'))
  self.assertTrue(all('uri' not in x for k in ('buffers','images') for x in doc.get(k,[])))
  points=np.concatenate([read(p['attributes']['POSITION']) for mesh in doc['meshes'] for p in mesh['primitives']])[:,[0,2,1]]*100
  observed=json.loads((root.parent/'matched-reference-20261014/rendered/reference-comparison-evidence.json').read_text())['poster_landmarks']
  for anchor in observed:self.assertLess(np.linalg.norm(points-np.array(anchor['world_ue_cm']),axis=1).min(),.05,anchor['label'])
  for mesh in doc['meshes']:
   for p in mesh['primitives']:
    xyz=read(p['attributes']['POSITION']);ind=read(p['indices']);self.assertTrue(np.isfinite(xyz).all());self.assertLess(ind.max(),len(xyz));self.assertIn('baseColorTexture',doc['materials'][p['material']]['pbrMetallicRoughness'])
  self.assertTrue(doc['asset']['extras']['StaticSnapshot']);self.assertEqual(doc['asset']['extras']['SourceReplayTimeSeconds'],50.834)
if __name__=='__main__':unittest.main()
