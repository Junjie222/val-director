from pathlib import Path
import json,struct,unittest,hashlib
ROOT=Path(__file__).resolve().parent
class MaterialBindingTest(unittest.TestCase):
 def test_ground_uses_recovered_stone_base_layer_and_authored_tint(self):
  raw=(ROOT/'bundle/playback-data/B Site Replay Slice.glb').read_bytes();n=struct.unpack_from('<I',raw,12)[0];d=json.loads(raw[20:20+n]);m=d['materials'][6]
  self.assertEqual(m['name'],'Stone_M2_DarkGrass_MI');image=d['images'][d['textures'][m['pbrMetallicRoughness']['baseColorTexture']['index']]['source']]
  self.assertEqual(image['name'],'Stone_M2_DF','Ground still selects grass instead of its recovered base layer')
  self.assertEqual(m['pbrMetallicRoughness']['baseColorFactor'],[.6,.6,.6,1])
  v=d['bufferViews'][image['bufferView']];blob=raw[28+n:];self.assertEqual(hashlib.sha256(blob[v.get('byteOffset',0):v.get('byteOffset',0)+v['byteLength']]).hexdigest(),'8883e25bf8156e13e34747e5ae47de08d540de28dcea8ec02688b5f9c77d21cd')
if __name__=='__main__':unittest.main()
