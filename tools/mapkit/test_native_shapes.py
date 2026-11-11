import json
import tempfile
import unittest
from array import array
from pathlib import Path
from unittest.mock import patch
from mk_common import sha256
from mk_engine import engine_shapes, native_shape_checks
from mk_glb import GlbWriter

class NativeShapesTests(unittest.TestCase):
    mesh = 'Engine/Content/BasicShapes/Plane.uasset'
    def setUp(self):
        t = tempfile.TemporaryDirectory(); self.addCleanup(t.cleanup); self.out = Path(t.name)
        (self.out/'plan/jobs').mkdir(parents=True); (self.out/'census').mkdir()
        self.cm = dict(NumVertices=3, Triangles=1, Sections=[{}], BoundsOriginUECm=[50,0,50], BoundsExtentUECm=[50,0,50])
        self.write('census/census.json', {'Meshes': {self.mesh:self.cm}})
        self.write('plan/placements.json', [{'mesh':self.mesh,'include':True}])
        self.write('mapkit-map.json', {'map':'/Game/Maps/Test/Test'})
        self.glb = self.out/'native.glb'
        w=GlbWriter({'version':'2.0'})
        attrs={'POSITION':w.floats(array('f',[0,0,0,1,0,0,0,1,0]),'VEC3',bounds=True),
               'NORMAL':w.floats(array('f',[0,0,1]*3),'VEC3'),
               'TEXCOORD_0':w.floats(array('f',[0,0,1,0,0,1]),'VEC2'),
               'TEXCOORD_1':w.floats(array('f',[0,0,1,0,0,1]),'VEC2')}
        w.doc['meshes'].append({'primitives':[{'attributes':attrs,'indices':w.indices(array('I',[0,1,2]))}]})
        w.doc['nodes'].append({'mesh':0});w.doc['scenes'][0]['nodes'].append(0)
        self.glb.write_bytes(w.encode()[0])
    def write(self,name,data): (self.out/name).write_text(json.dumps(data))
    def index(self):return {'glb':{self.mesh[:-7].lower():{'path':str(self.glb),'sha256':sha256(self.glb)}}}
    def test_native_export_preserves_original_uv_and_bytes(self):
        before=self.glb.read_bytes()
        with patch('mk_export.export',return_value=True) as export, patch('mk_export.index_exports',return_value=self.index()):
            result=engine_shapes(self.out)
        self.assertEqual(result['shapes'][0]['lightmap_uv'],'present')
        self.assertEqual(before,self.glb.read_bytes())
        job=json.loads(next((self.out/'plan/jobs').glob('*.json')).read_text())
        self.assertEqual(job['items'][0]['path'],self.mesh)
        export.assert_called_once()
    def test_changed_hash_rejected(self):
        index=self.index();index['glb'][self.mesh[:-7].lower()]['sha256']='wrong'
        with patch('mk_export.export',return_value=True),patch('mk_export.index_exports',return_value=index),self.assertRaises(ValueError):engine_shapes(self.out)
    def test_incomplete_export_stops(self):
        with patch('mk_export.export',return_value=False),self.assertRaises(RuntimeError):engine_shapes(self.out)
    def test_unknown_engine_shape_rejected_before_export(self):
        self.write('plan/placements.json',[{'mesh':'Engine/Content/BasicShapes/Unknown.uasset','include':True}])
        with patch('mk_export.export') as export,self.assertRaises(ValueError):engine_shapes(self.out)
        export.assert_not_called()
    def test_no_shapes_needs_no_native_job(self):
        self.write('plan/placements.json',[{'mesh':None,'include':False}])
        with patch('mk_export.export') as export: self.assertEqual(engine_shapes(self.out)['shapes'],[])
        export.assert_not_called()
    def test_counts_and_bounds_rejected(self):
        with self.assertRaises(ValueError):native_shape_checks(self.glb,{**self.cm,'Triangles':2})
        with self.assertRaises(ValueError):native_shape_checks(self.glb,{**self.cm,'BoundsExtentUECm':[1,1,1]})
