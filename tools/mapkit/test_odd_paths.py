"""The map tools' own lines, written to a pipe the way the app reads them, for a folder name with letters outside the PC's code page."""
from pathlib import Path
import subprocess
import sys
import unittest

HERE = Path(__file__).resolve().parent


class OddPaths(unittest.TestCase):
    def test_a_line_with_any_letter_does_not_end_the_run(self):
        code = 'import sys; sys.path.insert(0, sys.argv[1]); import mk_common; mk_common.log("made", sys.argv[2])'
        run = subprocess.run([sys.executable, '-B', '-c', code, str(HERE), 'C:/Łuk 日本 Жü/map'], capture_output=True)
        self.assertEqual(run.returncode, 0, run.stderr.decode('ascii', 'replace'))
        self.assertTrue(run.stdout.startswith(b'made C:/'))

    def test_another_program_with_any_name_does_not_end_the_check_for_the_game(self):
        import unittest.mock
        sys.path.insert(0, str(HERE))
        import mk_common
        real = subprocess.run
        listing = [sys.executable, '-c', r'import sys; sys.stdout.buffer.write(b"\"\x81\x8d\x9d\xff.exe\",\"1\"\r\n\"VALORANT.exe\",\"2\"\r\n")']
        with unittest.mock.patch.object(mk_common.subprocess, 'run', lambda command, **options: real(listing, **options)):
            self.assertTrue(mk_common.valorant_running())
            self.assertEqual(mk_common.valorant_named_processes(), ['VALORANT.exe'])


if __name__ == '__main__':
    unittest.main()
