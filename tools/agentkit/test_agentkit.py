"""CPU checks for the agent kit's job writer and argument handling. They read no game files and start no exporter."""
import json, os, tempfile, unittest
from pathlib import Path
from unittest import mock

import agentkit


class AgentKitTests(unittest.TestCase):
    def test_jobs_follow_the_default_mesh_layout(self):
        jobs = agentkit.job_documents('Phoenix')
        body, arms = jobs['body.job.json'], jobs['arms.job.json']
        self.assertEqual([i['path'] for i in body['items']], [
            'ShooterGame/Content/Characters/Phoenix/S0/3P/Models/TP_Phoenix_S0_Skelmesh.uasset',
            'ShooterGame/Content/Characters/Phoenix/Phoenix_UIData.uasset'])
        self.assertEqual([i['kind'] for i in body['items']], ['export', 'metadata'])
        self.assertEqual(arms['items'], [{'path': 'ShooterGame/Content/Characters/Phoenix/S0/1P/Models/FP_Phoenix_S0_Skelmesh.uasset', 'kind': 'export'}])
        self.assertTrue(all(j['schema'] == 'agent-asset-export-job/1' for j in jobs.values()))

    def test_sibling_skeleton_marks_only_the_meshes(self):
        jobs = agentkit.job_documents('Paprika', sibling_skeleton=True)
        flags = [i.get('use_sibling_skeleton', False) for j in jobs.values() for i in j['items']]
        self.assertEqual(flags, [True, False, True])

    def test_codes_cannot_carry_paths(self):
        for bad in ('', '../Phoenix', 'Phoenix/S0', 'a b', 'x' * 33, 'Phoenix.uasset'):
            with self.assertRaises(ValueError): agentkit.job_documents(bad)

    def test_jobs_are_written_to_a_new_folder_only(self):
        with tempfile.TemporaryDirectory() as root:
            target = Path(root) / 'jobs'
            agentkit.write_jobs('Killjoy', target)
            self.assertEqual(sorted(p.name for p in target.iterdir()), ['arms.job.json', 'body.job.json'])
            self.assertEqual(json.loads((target / 'body.job.json').read_text(encoding='utf-8'))['items'][0]['kind'], 'export')
            with self.assertRaises(FileExistsError): agentkit.write_jobs('Killjoy', target)

    def test_run_refuses_without_inputs_and_writes_nothing(self):
        with tempfile.TemporaryDirectory() as root:
            out = Path(root) / 'run'
            with mock.patch.dict(os.environ, {'MVM_PAKS': '', 'MVM_USMAP': '', 'MVM_BUNDLE': ''}):
                with self.assertRaises(SystemExit) as stop: agentkit.run('Phoenix', out)
            self.assertIn('MVM_PAKS', str(stop.exception)); self.assertFalse(out.exists())

    def test_run_refuses_while_the_game_runs(self):
        with tempfile.TemporaryDirectory() as root:
            root = Path(root); out = root / 'run'
            exe = root / 'tool.exe'; guard = root / 'guard.ps1'; exe.write_bytes(b''); guard.write_text('', encoding='utf-8')
            env = {'MVM_PAKS': str(root), 'MVM_USMAP': str(exe), 'MVM_BUNDLE': str(root), 'MVM_CHARACTER_EXPORT': str(exe), 'MVM_RUN_LOCKED': str(guard)}
            with mock.patch.dict(os.environ, env), mock.patch.object(agentkit, 'game_running', return_value=True):
                with self.assertRaises(SystemExit) as stop: agentkit.run('Phoenix', out)
            self.assertIn('running', str(stop.exception)); self.assertFalse(out.exists())

    def test_stage_agent_batches_normal_maps_into_one_textool_call(self):
        import stage_agent
        with tempfile.TemporaryDirectory() as root:
            root = Path(root)
            a, b = root / 'a.png', root / 'b.png'
            a.write_bytes(b'raw-a')
            b.write_bytes(b'raw-b')
            calls = []

            def fake_run(cmd, capture_output=True, text=True):
                calls.append(cmd)
                self.assertEqual(cmd[1], 'normal')
                job = json.loads(Path(cmd[2]).read_text(encoding='utf-8'))
                for item in job['items']:
                    Path(item['dst']).write_bytes(b'conv:' + Path(item['png']).read_bytes())
                return mock.Mock(returncode=0, stdout='', stderr='')

            with mock.patch.dict(os.environ, {'MVM_TEXTOOL': 'fake-textool.exe'}), \
                 mock.patch.object(stage_agent.subprocess, 'run', side_effect=fake_run):
                result = stage_agent.normal_pngs([a, b, a])
            self.assertEqual(len(calls), 1)
            self.assertEqual(result, {a: b'conv:raw-a', b: b'conv:raw-b'})


if __name__ == '__main__':
    unittest.main()
