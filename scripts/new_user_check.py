"""A new user on a clean computer: download the real models, lose the connection halfway, continue, get a working program.

Without this nobody new can use the program at all (#184), so CI runs it on every change, before a release and daily.
Needs the Python and libraries of the program: runtime/python/python.exe -B scripts/new_user_check.py [empty folder]
"""

import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time

ROOT = Path(__file__).resolve().parent.parent
BREAK_AT = 300 << 20
started = time.monotonic()


def check(good, what):
    print(f'{time.monotonic() - started:5.0f} s  {"ok  " if good else "FAIL"}  {what}', flush=True)
    if not good:
        raise SystemExit(1)


def command(*arguments):
    return [sys.executable, '-X', 'utf8', '-B', str(ROOT / 'core' / 'setup.py'), *arguments]


def state(environment):
    return json.loads(subprocess.run(command('--state'), env=environment, stdout=subprocess.PIPE, check=True).stdout)


def prepare(environment, break_at=None):
    """The same command as the window's button. Returns its messages."""
    messages = []
    with subprocess.Popen(command('--models', '--json'), env=environment, stdin=subprocess.DEVNULL,
                          stdout=subprocess.PIPE, encoding='utf-8') as process:
        for line in process.stdout:
            message = json.loads(line)
            if message.get('step') != (messages[-1].get('step') if messages else None):
                print(f'{time.monotonic() - started:5.0f} s        {message}', flush=True)
            messages.append(message)
            if break_at and message.get('done', 0) >= break_at:
                process.kill()
                break
    return messages


def main(folder):
    # A clean profile: no models, no personal settings.
    environment = {**os.environ, 'LOCALAPPDATA': str(folder)}
    environment.pop('HF_TOKEN', None)
    models = folder / 'HandySteno' / 'models'
    check(not models.exists() and not state(environment)['models'], 'the program sees that there are no models')

    first = prepare(environment, BREAK_AT)
    check(first[-1].get('done', 0) >= BREAK_AT, f'the download goes on: {first[-1]}')
    kept = sum(path.stat().st_size for path in models.rglob('*.part'))
    check(kept > 0 and not state(environment)['models'], f'after a break {kept >> 20} MB are kept, the models are not called ready')

    second = prepare(environment)
    downloads = [message for message in second if message.get('step') == 'download']
    check(downloads and downloads[0]['done'] >= kept, 'the second start continues from the same place')
    check(second[-1].get('ok') is True, f'the models are downloaded, compressed and run: {second[-1]}')
    after = state(environment)
    check(after['models'] and after['gigaam'], 'the program is ready to work, both speech models')
    check(not list(models.rglob('*.part')) and not list(models.glob('parakeet/encoder-model*')) and not (models / 'gigaam-source').exists(), 'nothing extra is left on the disk')
    check(prepare(environment) == [dict(ok=True, error=None)], 'the next start downloads nothing')


if __name__ == '__main__':
    if len(sys.argv) > 1:
        main(Path(sys.argv[1]).resolve())
    else:
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as temporary:
            main(Path(temporary))
