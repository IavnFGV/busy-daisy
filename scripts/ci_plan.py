"""Only completed GitHub jobs for the actual checkout can stand in for tests."""
import json
import os
from pathlib import Path
import subprocess
import time


def documents(paths):
    return bool(paths) and all(p in {'README.md', 'README.en.md', 'AGENTS.md', 'CLAUDE.md'} or
                               (p.startswith('docs/') and p.endswith('.md')) for p in paths)


def proven(tree, conclusion, jobs):
    required = [f'tree {tree}', 'required', 'new-user', 'check', 'demo (ru, light)', 'demo (en, dark)']
    return conclusion == 'success' and all(jobs.get(name) == 'success' for name in required)


def plan(event, docs=False, verified=False, labelled=False):
    full = event == 'release' or labelled or (event == 'schedule' and not docs)
    tests = not (docs or verified) or (full and event != 'release')
    return tests, tests or full, full


def git(*args):
    return subprocess.check_output(['git', *args], encoding='utf8').strip()


def api(path):
    return json.loads(subprocess.check_output(
        ['gh', 'api', 'repos/' + os.environ['GITHUB_REPOSITORY'] + '/actions/' + path],
        timeout=20))


def verified_run(event, sha, tree):
    runs = api(f'workflows/ci.yml/runs?event={event}&head_sha={sha}')['workflow_runs']
    for run in runs:
        if run['event'] != event or run['head_sha'] != sha or run['path'] != '.github/workflows/ci.yml':
            continue
        if run['head_repository']['full_name'] != os.environ['GITHUB_REPOSITORY']:
            continue
        if event == 'push' and run['head_branch'] != 'master':
            continue
        if run['status'] != 'completed':
            if event != 'push':
                continue
            # A release often starts while master is still testing.
            for _ in range(60):
                time.sleep(20)
                run = api(f"runs/{run['id']}")
                if run['status'] == 'completed':
                    break
        if run['conclusion'] != 'success':
            continue
        data = api(f"runs/{run['id']}/attempts/{run['run_attempt']}/jobs?per_page=100")
        jobs = {job['name']: job['conclusion'] for job in data['jobs']}
        if len(jobs) == data['total_count'] and proven(tree, run['conclusion'], jobs):
            print("Checked tree", tree, "in", run['html_url'])
            return True
    return False


def checked(commit, include_push=False):
    tree = git('rev-parse', commit + '^{tree}')
    if include_push and verified_run('push', git('rev-parse', commit), tree):
        return True
    parents = git('show', '-s', '--format=%P', commit).split()
    return len(parents) == 2 and verified_run('pull_request', parents[1], tree)


def prepared():
    from release import full_name, number

    build = number()
    notes = f'docs/releases/{full_name(build)}.md'
    changes = git('diff', '--name-status', '-M100%', 'HEAD^', 'HEAD').splitlines()
    return (changes == ['M\tBUILD', f'R100\tdocs/releases/next-build.md\t{notes}']
            and git('show', 'HEAD^:BUILD') == f'{build - 1:04d}'
            and git('show', 'HEAD:BUILD') == f'{build:04d}'
            and git('ls-tree', 'HEAD', notes).startswith('100644 blob ')
            and git('ls-tree', 'HEAD^', 'docs/releases/next-build.md').startswith('100644 blob '))


def decide(event, payload):
    if event == 'release':
        return plan(event, verified=prepared() and checked('HEAD^', include_push=True))
    if event == 'schedule':
        runs = api('workflows/ci.yml/runs?event=schedule&status=success&per_page=1')['workflow_runs']
        if not runs:
            return plan(event)
        base = runs[0]['head_sha']
        if base == git('rev-parse', 'HEAD'):
            return plan(event, docs=True)
    elif event == 'pull_request':
        pr = payload['pull_request']
        base = git('merge-base', 'HEAD^1', 'HEAD^2')
        if any(label['name'] == 'full-path' for label in pr['labels']):
            return plan(event, labelled=True)
    else:
        base = payload['before']
    paths = git('diff', '--no-renames', '--name-only', '-z', base, 'HEAD').rstrip('\0').split('\0')
    if documents(paths):
        return plan(event, docs=True)
    return plan(event, verified=event == 'push' and checked('HEAD'))


if __name__ == '__main__':
    event = 'release' if os.environ.get('RELEASE') == 'true' else os.environ['GITHUB_EVENT_NAME']
    try:
        result = decide(event, json.loads(Path(os.environ['GITHUB_EVENT_PATH']).read_bytes()))
    except (KeyError, ValueError, TypeError, OSError, subprocess.SubprocessError) as error:
        print('No proof, running checks:', type(error).__name__)
        result = plan(event, labelled=event == 'pull_request')
    with open(os.environ['GITHUB_OUTPUT'], 'a', encoding='utf8') as output:
        print('tree=' + git('rev-parse', 'HEAD^{tree}'), file=output)
        for key, value in zip(['tests', 'package', 'full'], result):
            print(f'{key}={str(value).lower()}', file=output)
