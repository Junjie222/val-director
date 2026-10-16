"""Real fixture metadata expectations independently recorded by the pinned parser."""
from pathlib import Path
import tempfile
import unittest
from demo_inventory import read_metadata, inventory, compatibility

FIXTURES=Path(__file__).resolve().parents[1]/'test-data/public-vrf'
EXPECTED={
 '12974d2b-848f-490d-80ba-5f03a033c2d5.13_00.vrf':(39080,'13.00'),
 '5c673443-5bdc-4576-b416-aab3f62471a5.12_11.vrf':(23540,'12.11'),
 '9f8b32c5-c243-41ec-bbbb-832582edf652.12_10.vrf':(69698,'12.10'),
 'c96127a8-f003-48db-a2cd-9c71de5aba15.12_08.vrf':(81610,'12.08'),
 'harbor.vrf':(84278,'13.01'),'omen.vrf':(68168,'13.01'),'viper_wall.vrf':(148212,'13.01')}


class InventoryTests(unittest.TestCase):
    @unittest.skipUnless(FIXTURES.exists(),'Download attributed public fixtures to run capture integration tests')
    def test_all_seven_real_headers_match_independent_metadata(self):
        records=inventory(FIXTURES,client_branch='++Ares-Core+release-13.08')
        self.assertEqual(len(records),7)
        for record in records:
            duration,patch=EXPECTED[record['file_name']]
            with self.subTest(file=record['file_name']):
                self.assertEqual(record['metadata_status'],'readable')
                self.assertEqual(record['duration_ms'],duration)
                self.assertEqual(record['branch'],'++Ares-Core+release-'+patch)
                self.assertEqual(record['replay_version'],'5.3.2')
                self.assertEqual(record['client_compatibility'],'branch_mismatch_unverified')
                self.assertFalse(record['native_playability_verified'])
                self.assertEqual(len(record['source_sha256']),64)

    def test_compatibility_never_infers_native_playability(self):
        self.assertEqual(compatibility('++Ares-Core+release-13.08',None),'unknown_client_version')
        self.assertEqual(compatibility('++Ares-Core+release-13.08','++Ares-Core+release-13.08'),'same_branch_unverified')
        self.assertEqual(compatibility('++Ares-Core+release-13.01','++Ares-Core+release-13.08'),'branch_mismatch_unverified')

    def test_malformed_files_are_reported_without_aborting_inventory(self):
        with tempfile.TemporaryDirectory(dir=Path(__file__).parent) as directory:
            root=Path(directory);(root/'broken.vrf').write_bytes(b'not a replay');(root/'ignore.txt').write_text('ignored')
            rows=inventory(root)
            self.assertEqual(len(rows),1)
            self.assertEqual(rows[0]['metadata_status'],'invalid_or_unsupported')
            self.assertFalse(rows[0]['native_playability_verified'])

    @unittest.skipUnless((FIXTURES/'harbor.vrf').exists(),'Public capture not downloaded')
    def test_truncation_and_unknown_container_version_are_refused(self):
        original=(FIXTURES/'harbor.vrf').read_bytes()
        with tempfile.TemporaryDirectory(dir=Path(__file__).parent) as directory:
            path=Path(directory)/'bad.vrf'
            path.write_bytes(original[:64])
            with self.assertRaises(ValueError):read_metadata(path)
            changed=bytearray(original);changed[4:8]=(99).to_bytes(4,'little');path.write_bytes(changed)
            with self.assertRaises(ValueError):read_metadata(path)
