import os
import unittest
from unittest.mock import patch
from types import SimpleNamespace
import mk_common

class GameGuardTests(unittest.TestCase):
    def test_studio_is_not_the_game(self):
        output='"Valorant-Director.exe","1","Console"\n"VALORANT-MVM-Dolly-Trial.exe","2","Console"'
        with patch.object(mk_common.subprocess,'run',return_value=SimpleNamespace(stdout=output)):
            self.assertFalse(mk_common.valorant_running())
            self.assertEqual(mk_common.valorant_named_processes(),[])
    def test_exact_game_processes_are_detected(self):
        for name in ('VALORANT.exe','VALORANT-Win64-Shipping.exe'):
            with self.subTest(name=name), patch.object(mk_common.subprocess,'run',return_value=SimpleNamespace(stdout=f'"{name}","1","Console"')):
                self.assertTrue(mk_common.valorant_running())
                self.assertEqual(mk_common.valorant_named_processes(),[name])

    @unittest.skipUnless(os.name == 'nt', 'Windows-only Win32 snapshot check')
    def test_win32_process_enumeration_avoids_tasklist_subprocess(self):
        names = mk_common._win32_process_names()
        self.assertIsNotNone(names)
        self.assertTrue(any(n.lower() == 'python.exe' for n in names), 'expected python.exe in Toolhelp32 snapshot')
        with patch.object(mk_common, '_win32_process_names', return_value=['Valorant-Director.exe', 'VALORANT-MVM.exe']):
            self.assertFalse(mk_common.valorant_running())
            self.assertEqual(mk_common.valorant_named_processes(), [])
        with patch.object(mk_common, '_win32_process_names', return_value=['python.exe', 'VALORANT-Win64-Shipping.exe']):
            self.assertTrue(mk_common.valorant_running())
            self.assertEqual(mk_common.valorant_named_processes(), ['VALORANT-Win64-Shipping.exe'])
