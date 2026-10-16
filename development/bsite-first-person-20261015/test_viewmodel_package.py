from pathlib import Path
import unittest,sys,json,numpy as np
ROOT=Path(__file__).resolve().parent
sys.path.insert(0,str(ROOT.parent/'fidelity-pass'))
from fidelity_pose_rig import load_gltf
class ActualViewmodelPackage(unittest.TestCase):
 def test_recovered_pose_and_original_world_are_preserved(self):
  path=ROOT/'package-input/B Site First Person.glb'
  self.assertTrue(path.exists(),'first-person package is missing')
  d,read=load_gltf(path);old,oldread=load_gltf(ROOT.parent/'native-bsite-milestone-20261015/package-input/B Site Partial Snapshot.glb')
  self.assertEqual(len(d['nodes']),17);self.assertEqual(d['asset']['extras']['mvmCameraRelativeNodes'],[14,15,16])
  for n in old['nodes']:
   self.assertEqual(d['nodes'][old['nodes'].index(n)],n)
  for mesh in old['meshes']:
   for p in mesh['primitives']:
    self.assertTrue(np.array_equal(oldread(p['attributes']['POSITION']),read(p['attributes']['POSITION'])))
    self.assertTrue(np.array_equal(oldread(p['indices']),read(p['indices'])))
  arrays=np.load(ROOT.parent/'fidelity-pass/firing-rig/camera-relative-rig.npz',allow_pickle=False)
  for i,node in enumerate(d['nodes'][14:]):
   p=d['meshes'][node['mesh']]['primitives'][0]
   np.testing.assert_allclose(read(p['attributes']['POSITION']),arrays[f'{i}_positions'],atol=3e-8,rtol=0)
   np.testing.assert_array_equal(read(p['indices']).reshape(-1,3),arrays[f'{i}_faces'])
  self.assertFalse(d.get('skins'));self.assertFalse(d.get('animations'))
  self.assertTrue(all('uri' not in x for k in ('images','buffers') for x in d[k]))
  note=d['asset']['extras']['mvmScopeNote'];self.assertIn('Approximate',note);self.assertIn('cosmetics missing',note);self.assertIn('asset fire frame 6',note)
if __name__=='__main__':unittest.main()
