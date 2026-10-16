"""Integration regression against real decoder outputs, not synthetic defaults."""
from pathlib import Path
import json,sys,unittest
folder=Path(sys.argv.pop(1))
class DefaultPublicationTests(unittest.TestCase):
    def test_failed_character_defaults_are_withheld(self):
        # Publishing a caught, partially deserialized CDO is the production
        # behavior that would make this regression fail.
        for name in ('BasePawn','BasePlayerCharacter','AggroBot_PC'):
            with self.subTest(character=name):
                self.assertFalse((folder/('Default__'+name+'_C.json')).exists(),
                    'Partial character default was published as a normal JSON input')
    def test_successful_camera_default_remains_available(self):
        # Keep the gate selective: a recovered camera Blueprint with no
        # deserialization error should still be readable.
        file=folder/'Default__BaseShooterCamera_C.json'
        self.assertTrue(file.exists(),'Valid camera default was rejected')
        obj=json.loads(file.read_text())
        self.assertEqual(obj['Properties']['SpectatorFocusObjectCameraSettings']['CameraSpectatorFocusObjectPitchLowerBound'],-85)
if __name__=='__main__':unittest.main()
