"""Synthetic index topology, no installed assets."""
import unittest
from toc_directory_paths import directory_paths,INVALID as I
class PathsTests(unittest.TestCase):
    def test_sibling_directories_remain_siblings(self):
        dirs=[(I,1,I,I),(0,I,2,0),(1,I,I,1)]
        files=[(2,I,0),(3,I,1)]
        self.assertEqual(list(directory_paths('../../../',dirs,files,['A','B','a.uasset','b.uasset'])),['../../../A/a.uasset','../../../B/b.uasset'])
    def test_cycles_are_refused(self):
        with self.assertRaises(ValueError):list(directory_paths('/',[(I,0,I,I)],[],[]))
        with self.assertRaises(ValueError):list(directory_paths('/',[(I,I,I,0)],[(0,0,0)],['a']))
if __name__=='__main__':unittest.main()
