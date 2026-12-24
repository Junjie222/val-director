"""A stopped map run after a tools update: parts made by the same programs stay, the others and what was built from them are made again."""
import json
import tempfile
import unittest
from pathlib import Path

import mk_resume
from mk_resume import RECORD, SCHEMA, STAGES, keep_what_still_fits, scripts, stage_code, stale_stages


def code(**changed):
    return {stage: changed.get(stage, 'one') for stage in STAGES}


class Resume(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.out = Path(self.temp.name)

    def finish(self, before=None):
        for _, _, _, products in STAGES.values():
            for product in products:
                if product.endswith('.json'):
                    (self.out / product).write_text('{}')
                else:
                    (self.out / product).mkdir()
                    (self.out / product / 'made').write_text(product)
        if before:
            (self.out / RECORD).write_text(json.dumps(dict(schema=SCHEMA, stages=before)))

    def kept(self):
        return {stage for stage, row in STAGES.items() if all((self.out / p).exists() for p in row[3])}

    def test_same_tools_keep_everything(self):
        self.finish(code())
        self.assertEqual(keep_what_still_fits(self.out, code()), [])
        self.assertEqual(self.kept(), set(STAGES))

    def test_a_fixed_last_step_keeps_the_exports(self):
        self.finish(code())
        self.assertEqual(keep_what_still_fits(self.out, code(backdrop='two')), ['backdrop'])
        self.assertEqual(self.kept(), set(STAGES) - {'backdrop'})
        self.assertEqual((self.out / 'backdrop.earlier-1' / 'made').read_text(), 'backdrop')

    def test_what_was_built_from_a_changed_part_is_made_again(self):
        self.finish(code())
        keep_what_still_fits(self.out, code(scene='two'))
        self.assertEqual(self.kept(), {'census', 'plan', 'export', 'engine', 'marks', 'builtdata', 'envdump', 'env'})

    def test_a_new_listing_keeps_the_exported_files_only(self):
        self.finish(code())
        keep_what_still_fits(self.out, code(census='two'))
        self.assertEqual(self.kept(), {'export'})

    def test_without_a_readable_record_nothing_is_kept(self):
        self.finish()
        for text in (None, 'not json', '[]', '{"schema": "another", "stages": {}}'):
            with self.subTest(text=text):
                if text is not None:
                    (self.out / 'census').mkdir()
                    (self.out / RECORD).write_text(text)
                keep_what_still_fits(self.out, code())
                self.assertFalse((self.out / 'census').exists())
                self.assertEqual(json.loads((self.out / RECORD).read_text())['stages'], code())

    def test_a_second_update_keeps_both_earlier_copies(self):
        self.finish(code())
        keep_what_still_fits(self.out, code(backdrop='two'))
        (self.out / 'backdrop').mkdir()
        keep_what_still_fits(self.out, code(backdrop='three'))
        self.assertTrue((self.out / 'backdrop.earlier-1').is_dir() and (self.out / 'backdrop.earlier-2').is_dir())

    def test_a_new_run_starts_with_a_record(self):
        self.assertEqual(keep_what_still_fits(self.out, code()), [])
        self.assertEqual(json.loads((self.out / RECORD).read_text())['stages'], code())

    def test_stages_are_listed_after_what_they_are_built_from(self):
        done = set()
        for stage, (_, _, sources, _) in STAGES.items():
            self.assertLessEqual(set(sources), done, stage)
            done.add(stage)
        self.assertEqual(stale_stages({}, code()), set(STAGES))

    def test_code_follows_the_scripts_the_program_and_the_data_layout(self):
        tool = self.out / 'Tool.exe'
        tool.write_bytes(b'starter')
        library = self.out / 'Tool.dll'
        library.write_bytes(b'first')
        layout = self.out / 'game.usmap'
        layout.write_bytes(b'layout')
        stages = dict(script=(('mk_plan',), (), (), ()), program=((), (tool,), (), ()))
        saved, mk_resume.USMAP = mk_resume.USMAP, layout
        try:
            first = stage_code(stages)
            self.assertEqual(first, stage_code(stages))
            library.write_bytes(b'second')
            second = stage_code(stages)
            layout.write_bytes(b'another')
            third = stage_code(stages)
        finally:
            mk_resume.USMAP = saved
        self.assertEqual(first['script'], third['script'])
        self.assertEqual(len({first['program'], second['program'], third['program']}), 3)
        self.assertIn('mk_common.py', [p.name for p in scripts(['mk_plan'])])


if __name__ == '__main__':
    unittest.main()
