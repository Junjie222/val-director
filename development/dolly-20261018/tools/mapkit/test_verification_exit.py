import unittest
from mapkit import require_verified


class VerificationExitTests(unittest.TestCase):
    def test_partial_verdict_cannot_exit_successfully(self):
        for total in ('total', 'of', 'checks'):
            with self.assertRaises(SystemExit) as error:
                require_verified({'passed': 25, total: 26}, 'source')
            self.assertNotEqual(error.exception.code, 0)

    def test_full_verdict_accepts_each_current_report_schema(self):
        for total in ('total', 'of', 'checks'):
            require_verified({'passed': 26, total: 26}, 'source')

    def test_missing_or_empty_verdict_is_not_success(self):
        for report in ({}, {'passed': 0, 'total': 0}, {'passed': True, 'total': 1}):
            with self.assertRaises(SystemExit):
                require_verified(report, 'source')


if __name__ == '__main__':
    unittest.main()
