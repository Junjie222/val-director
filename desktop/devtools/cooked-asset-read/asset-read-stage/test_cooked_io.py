"""Synthetic protocol-boundary tests; no fixture is an actual game asset."""
import unittest
from cooked_io import offset_length,block_info,paths,INVALID as I
class ProtocolTests(unittest.TestCase):
    def test_big_endian_offset_length(self):
        self.assertEqual(offset_length(bytes.fromhex('01020304050a0b0c0d0e')),(0x0102030405,0x0a0b0c0d0e))
    def test_little_endian_block_table_fields(self):
        self.assertEqual(block_info(bytes.fromhex('050403020134120000000101')),(0x0102030405,0x1234,65536,1))
    def test_sibling_topology_and_userdata(self):
        self.assertEqual(list(paths('../../../',[(I,1,I,I),(0,I,2,0),(1,I,I,1)],[(2,I,17),(3,I,99)],['A','B','x.uasset','y.umap'])),[('../../../A/x.uasset',17),('../../../B/y.umap',99)])
    def test_short_records_and_cycles_refused(self):
        with self.assertRaises(ValueError):offset_length(b'123')
        with self.assertRaises(ValueError):block_info(b'123')
        with self.assertRaises(ValueError):list(paths('/',[(I,0,I,I)],[],[]))
if __name__=='__main__':unittest.main()
