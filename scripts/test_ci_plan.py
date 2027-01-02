import unittest
from unittest.mock import patch

import ci_plan

from ci_plan import documents, proven, plan


class Planning(unittest.TestCase):
    def test_docs(self):
        for path in ['README.md', 'docs/architecture.md']:
            self.assertTrue(documents([path]))
        for path in ['core/x.md', 'BUILD', 'busy-garden', 'docs/x.py', '.github/workflows/ci.yml']:
            self.assertFalse(documents(['README.md', path]))
        self.assertFalse(documents([]))

    def test_proof(self):
        jobs = {name: 'success' for name in ['tree abc', 'required', 'new-user', 'check', 'demo (ru, light)', 'demo (en, dark)']}
        self.assertTrue(proven('abc', 'success', jobs))
        self.assertFalse(proven('old', 'success', jobs))
        for result in [None, 'cancelled', 'failure', 'skipped']:
            self.assertFalse(proven('abc', result, jobs))
            for name in jobs:
                self.assertFalse(proven('abc', 'success', dict(jobs, **{name: result})))

    def test_events(self):
        # tests, package, full-path
        self.assertEqual(plan('pull_request'), (True, True, False))
        self.assertEqual(plan('pull_request', docs=True), (False, False, False))
        self.assertEqual(plan('pull_request', docs=True, labelled=True), (True, True, True))
        self.assertEqual(plan('push', verified=True), (False, False, False))
        self.assertEqual(plan('push'), (True, True, False))
        self.assertEqual(plan('release', verified=True), (False, True, True))
        self.assertEqual(plan('release'), (True, True, True))
        self.assertEqual(plan('schedule'), (True, True, True))
        self.assertEqual(plan('schedule', docs=True), (False, False, False))


    @patch.dict('os.environ', GITHUB_REPOSITORY='sample/test')
    @patch('ci_plan.api')
    def test_exact_attempt(self, api):
        run = dict(id=9, run_attempt=2, event='pull_request', path='.github/workflows/ci.yml',
                   head_sha='tip', head_repository={'full_name': 'sample/test'},
                   status='completed', conclusion='success', html_url='synthetic')
        names = ['tree abc', 'required', 'new-user', 'check', 'demo (ru, light)', 'demo (en, dark)']
        data = dict(total_count=len(names), jobs=[dict(name=n, conclusion='success') for n in names])
        for sha, tree, expected in [('tip', 'abc', True), ('tip', 'stale', False), ('old', 'abc', False)]:
            api.side_effect = [{'workflow_runs': [run]}, data]
            self.assertEqual(ci_plan.verified_run('pull_request', sha, tree), expected)
        data['total_count'] += 1
        api.side_effect = [{'workflow_runs': [run]}, data]
        self.assertFalse(ci_plan.verified_run('pull_request', 'tip', 'abc'))

    @patch('ci_plan.git')
    def test_release_delta(self, git):
        delta = 'M\tBUILD\nR100\tdocs/releases/next-build.md\tdocs/releases/1.2.3-build.0002.md'
        with patch('release.number', return_value=2), patch('release.product', return_value='1.2.3'):
            for change, expected in [(delta, True), (delta + '\nM\tcore/main.py', False),
                                     (delta.replace('100', '099'), False)]:
                git.side_effect = [change, '0001', '0002', '100644 blob x', '100644 blob x']
                self.assertEqual(ci_plan.prepared(), expected)

    def test_readmes(self):
        for paths in [['README.en.md'], ['README.md', 'README.en.md'], ['AGENTS.md', 'CLAUDE.md']]:
            self.assertEqual(plan('push', docs=documents(paths)), (False, False, False))
        for path in ['THIRD-PARTY.md', 'LICENSE', 'package.ps1', 'README.ps1']:
            self.assertFalse(documents(['README.en.md', path]))

    def test_workflow(self):
        import re
        from pathlib import Path
        root = Path(__file__).resolve().parents[1]
        yaml = (root / '.github/workflows/ci.yml').read_text(encoding='utf8')
        check = yaml.split('\n  check:\n')[1].split('\n  demo:')[0]
        self.assertIn("if: needs.changes.outputs.package == 'true'", check.split('steps:')[0])
        steps = check.split('\n      - ')[1:]

        def condition(command):
            step, = [s for s in steps if command in s]
            return re.findall(r'(?m)^ *if: (.*)$', step)

        smoke, = [step for step in steps if 'core/main.py' in step]
        self.assertIn('cd dist/HandySteno', smoke)
        self.assertIn('runtime/python/python.exe -B core/main.py --core --demo < /dev/null > ../core.jsonl', smoke)
        self.assertIn("""grep -q '"snapshot"' ../core.jsonl""", smoke)
        for command in ['pip install', 'python -B -m unittest', 'scripts/test_watch_models.py', 'dotnet test']:
            with self.subTest(command=command):
                self.assertEqual(condition(command), ["needs.changes.outputs.tests == 'true'"])
        for command in ['./package.ps1', 'core/main.py', '--bar-check', '--header-check', './installer/test.ps1']:
            self.assertEqual(condition(command), [])
        self.assertIn("if: needs.changes.outputs.full == 'true'", yaml.split('\n  full-path:')[1])
        self.assertIn('needs: [changes, tree, new-user, check, demo, full-path]', yaml)
        self.assertIn('REPORT_HUB_UPLOAD_TOKEN is not set', check)
        self.assertIn('installer/new-user.ps1', yaml)
        package = (root / 'package.ps1').read_text(encoding='utf8')
        publish, = [line for line in package.splitlines() if 'dotnet publish' in line]
        self.assertNotIn('--no-restore', publish)
        self.assertNotIn('--no-build', publish)
