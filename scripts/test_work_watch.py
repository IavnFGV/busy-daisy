from contextlib import contextmanager
import io
import json
from pathlib import Path
import shutil
import subprocess
import sys
import threading
import unittest
from unittest.mock import patch
from uuid import uuid4

SCRIPTS = Path(__file__).resolve().parent
if str(SCRIPTS) not in sys.path:
    sys.path.insert(0, str(SCRIPTS))

import work_watch  # noqa: E402


@contextmanager
def workspace_temp():
    base = SCRIPTS.parent / 'recordings'
    existed = base.exists()
    folder = base / f'test-work-watch-{uuid4().hex}'
    folder.mkdir(parents=True)
    try:
        yield folder
    finally:
        shutil.rmtree(folder, ignore_errors=True)
        if not existed:
            try:
                base.rmdir()
            except OSError:
                pass


def work_line(call, job, seq, state='working', queue=0, at_s=10.0, reason=None, add=None, revise=None):
    payload = dict(call=call, job=job, seq=seq, state=state, queue=queue, at_s=at_s)
    if reason is not None:
        payload['reason'] = reason
    if add is not None:
        payload['add'] = add
    if revise is not None:
        payload['revise'] = revise
    return json.dumps(dict(type='work', work=payload), ensure_ascii=False)


class WorkWatchTests(unittest.TestCase):
    def test_formats_work_skips_other_messages_and_hides_texts_names_paths(self):
        out = io.StringIO()
        watcher = work_watch.Watcher(out=out, started=10.0)
        watcher.feed(json.dumps(dict(type='snapshot', state=dict(work=[]))), now=10.0)
        watcher.feed(json.dumps(dict(
            type='utterance',
            utterance=dict(id=1, track='system', parts=[dict(text='Секретная фраза', label='Иван Петров')]),
        ), ensure_ascii=False), now=10.1)
        watcher.feed(work_line(
            '2026-12-20_1405', 'frames', 1, state='working', queue=0, at_s=30.0,
            add=dict(frames=[dict(file=r'C:\secret\frame-03.jpg', at_s=30.0, cover=True)]),
        ), now=10.25)
        watcher.feed(work_line(
            '2026-12-20_1405', 'frames', 2, state='done', queue=0, at_s=60.0,
            add=dict(frames=[dict(file='frame-04.jpg', at_s=60.0, cover=False)]),
        ), now=10.55)
        watcher.feed(work_line(
            '2026-12-20_1410', 'loudness', 1, state='skipped', queue=1, at_s=None, reason='offline',
        ), now=10.80)
        watcher.feed(work_line(
            '2026-12-20_1411', 'loudness', 1, state='failed', queue=0, at_s=None,
            reason=r'Не удалось открыть C:\Users\Ivan\meeting.mp4',
        ), now=10.95)
        watcher.finish()

        text = out.getvalue()
        lines = text.splitlines()
        self.assertFalse(any(line.startswith('!') for line in lines))
        self.assertNotIn('Секретная', text)
        self.assertNotIn('Иван', text)
        self.assertNotIn('Ivan', text)
        self.assertNotIn('meeting.mp4', text)
        self.assertNotIn('secret', text)
        self.assertNotIn('frame-03', text)
        self.assertIn('0.250 с  2026-12-20_1405  frames  seq=1  working  queue=0  at_s=30.0  loudness=0 frames=1 text=0 speakers=0  пауза=-', lines[0])
        self.assertIn('0.550 с  2026-12-20_1405  frames  seq=2  done  queue=0  at_s=60.0  loudness=0 frames=1 text=0 speakers=0  пауза=300 мс', lines[1])
        self.assertIn('skipped(offline)  queue=1  at_s=-', lines[2])
        self.assertIn('failed(?)', lines[3])
        self.assertIn('2026-12-20_1405  frames  done  сообщений=2  loudness=0 frames=2 text=0 speakers=0  предупреждений=0', text)
        self.assertIn('2026-12-20_1410  loudness  skipped(offline)  сообщений=1  loudness=0 frames=0 text=0 speakers=0  предупреждений=0', text)

    def test_detects_seq_gap_and_repeat_per_call_and_job(self):
        out = io.StringIO()
        watcher = work_watch.Watcher(out=out, started=0.0)
        watcher.feed(work_line('2026-12-20_1405', 'speakers', 1, add=dict(
            speakers=[dict(start_s=0.0, end_s=4.0, speaker=1, sign='sure')],
        )), now=0.0)
        watcher.feed(work_line('2026-12-20_1405', 'frames', 1), now=0.1)
        watcher.feed(work_line('2026-12-20_1405', 'speakers', 3), now=0.4)
        watcher.feed(work_line('2026-12-20_1405', 'speakers', 3), now=0.8)
        watcher.feed(work_line('2026-12-20_1405', 'speakers', 4, state='done'), now=1.2)
        watcher.feed(work_line('2026-12-20_1405', 'frames', 2, state='done'), now=1.3)
        watcher.finish()

        text = out.getvalue()
        warnings = [line for line in text.splitlines() if line.startswith('!')]
        self.assertEqual(len(warnings), 2)
        self.assertIn('разрыв seq', warnings[0])
        self.assertIn('повтор seq', warnings[1])
        self.assertIn('2026-12-20_1405  speakers  done  сообщений=4  loudness=0 frames=0 text=0 speakers=1  предупреждений=2', text)
        self.assertIn('2026-12-20_1405  frames  done  сообщений=2  loudness=0 frames=0 text=0 speakers=0  предупреждений=0', text)

    def test_detects_rate_over_four_messages_per_second(self):
        out = io.StringIO()
        watcher = work_watch.Watcher(out=out, started=0.0)
        # Steady 4 msg/s on steady_call must not trigger warnings.
        for index, moment in enumerate((0.0, 0.25, 0.50, 0.75, 1.00), start=1):
            watcher.feed(work_line('call-steady', 'loudness', index, add={'loudness': {'from': index, 'values': [0.1]}}), now=moment)
        # Five messages within 0.4 s on burst_call must trigger a rate warning.
        for index, moment in enumerate((2.00, 2.10, 2.20, 2.30, 2.40), start=1):
            watcher.feed(work_line('call-burst', 'loudness', index, add={'loudness': {'from': index, 'values': [0.1]}}), now=moment)
        watcher.finish()

        text = out.getvalue()
        warnings = [line for line in text.splitlines() if line.startswith('!')]
        self.assertEqual(len(warnings), 1)
        self.assertIn('call-burst loudness seq=5', warnings[0])
        self.assertIn('частота', warnings[0])
        self.assertIn('call-steady  loudness  working  сообщений=5  loudness=5 frames=0 text=0 speakers=0  предупреждений=0', text)
        self.assertIn('call-burst  loudness  working  сообщений=5  loudness=5 frames=0 text=0 speakers=0  предупреждений=1', text)

    def test_detects_loudness_overlap_and_post_terminal_messages(self):
        out = io.StringIO()
        watcher = work_watch.Watcher(out=out, started=0.0)
        watcher.feed(work_line(
            'call-1', 'loudness', 1,
            add={'loudness': {'from': 0, 'values': [0.1, 0.2, 0.3]}},
        ), now=0.0)
        watcher.feed(work_line(
            'call-1', 'loudness', 2, state='done',
            add={'loudness': {'from': 2, 'values': [0.3, 0.4]}},
        ), now=0.4)
        watcher.feed(work_line('call-1', 'loudness', 3, state='working'), now=0.8)

        # Legitimate rerun after skipped(busy) begins with seq=1 and fresh chunks.
        watcher.feed(work_line(
            'call-2', 'loudness', 1,
            add={'loudness': {'from': 0, 'values': [0.5, 0.6]}},
        ), now=1.0)
        watcher.feed(work_line('call-2', 'loudness', 2, state='skipped', reason='busy'), now=1.4)
        watcher.feed(work_line(
            'call-2', 'loudness', 1, state='working',
            add={'loudness': {'from': 0, 'values': [0.5, 0.6]}},
        ), now=2.0)
        watcher.finish()

        text = out.getvalue()
        warnings = [line for line in text.splitlines() if line.startswith('!')]
        self.assertEqual(len(warnings), 2)
        self.assertIn('наложение кусков громкости', warnings[0])
        self.assertIn('сообщение после done без нового seq=1', warnings[1])
        self.assertIn('call-2  loudness  working  сообщений=3  loudness=4 frames=0 text=0 speakers=0  предупреждений=0', text)

    def test_file_and_stdin_modes_on_invented_lines(self):
        lines = [
            json.dumps(dict(type='snapshot', state={})),
            work_line('2026-12-20_1500', 'loudness', 1, state='queued', queue=1, at_s=None),
            work_line('2026-12-20_1500', 'loudness', 3, state='working', queue=0, at_s=10.0,
                      add={'loudness': {'from': 0, 'values': [0.1, 0.2]}}),
            work_line('2026-12-20_1500', 'loudness', 4, state='working', queue=0, at_s=20.0,
                      add={'loudness': {'from': 2, 'values': [0.3, 0.4]}}),
            work_line('2026-12-20_1500', 'loudness', 5, state='working', queue=0, at_s=30.0,
                      add={'loudness': {'from': 4, 'values': [0.5]}}),
            work_line('2026-12-20_1500', 'loudness', 6, state='done', queue=0, at_s=40.0),
        ]
        payload = '\n'.join(lines) + '\n'

        with workspace_temp() as folder:
            sample = folder / 'invented.jsonl'
            sample.write_text(payload, encoding='utf-8')
            python = work_watch.find_python()
            if python.exists():
                completed = subprocess.run(
                    [str(python), '-B', str(SCRIPTS / 'work_watch.py'), '--file', str(sample)],
                    capture_output=True, text=True, encoding='utf-8', check=True,
                )
                cli_output = completed.stdout
            else:
                buf = io.StringIO()
                work_watch.main(['--file', str(sample)], out=buf)
                cli_output = buf.getvalue()

        cli_warnings = [line for line in cli_output.splitlines() if line.startswith('!')]
        self.assertTrue(any('разрыв seq' in line for line in cli_warnings))
        # A saved file has no timing: the rate is not judged.
        self.assertFalse(any('частота' in line for line in cli_warnings))
        self.assertNotIn('invented.jsonl', cli_output)

        stdin_out = io.StringIO()
        with patch.object(sys, 'stdin', io.StringIO(payload)):
            self.assertEqual(work_watch.main(['--file', '-'], out=stdin_out), 0)
        self.assertIn('2026-12-20_1500  loudness  done  сообщений=5  loudness=5 frames=0 text=0 speakers=0', stdin_out.getvalue())

    def test_shows_revise_count_and_warns_outside_done(self):
        out = io.StringIO()
        watcher = work_watch.Watcher(out=out, started=0.0)
        revise = dict(speakers=[
            dict(start_s=0.0, end_s=1.0, speaker=0, sign='weak'),
            dict(start_s=1.0, end_s=2.0, speaker=1, sign='sure'),
        ])
        watcher.feed(work_line('call-1', 'speakers', 1, state='working', add=dict(
            speakers=[dict(start_s=0.0, end_s=1.0, speaker=0, sign='sure')],
        )), now=0.0)
        watcher.feed(work_line('call-1', 'speakers', 2, state='done', revise=revise), now=0.4)
        watcher.feed(work_line('call-2', 'speakers', 1, state='working', revise=revise), now=0.8)
        watcher.finish()

        text = out.getvalue()
        lines = text.splitlines()
        self.assertNotIn('revise=', lines[0])
        self.assertIn('call-1  speakers  seq=2  done', lines[1])
        self.assertIn('revise=2', lines[1])
        warnings = [line for line in lines if line.startswith('!')]
        self.assertEqual(len(warnings), 1)
        self.assertIn('call-2 speakers seq=1', warnings[0])
        self.assertIn('revise', warnings[0])
        self.assertIn('не в done', warnings[0])

    def test_find_python_prefers_local_runtime_and_falls_back(self):
        with workspace_temp() as folder:
            self.assertEqual(
                work_watch.find_python(folder),
                Path(r'D:\projects\live-call\runtime\python\python.exe'),
            )
            local_python = folder / 'runtime' / 'python' / 'python.exe'
            local_python.parent.mkdir(parents=True)
            local_python.write_bytes(b'')
            self.assertEqual(work_watch.find_python(folder), local_python)

    def test_watch_core_closes_stdin_and_waits_for_exit(self):
        stdin_closed = threading.Event()
        waited = []

        class FakeStdin:
            closed = False

            def close(self):
                self.closed = True
                stdin_closed.set()

        class FakeStdout:
            def __init__(self):
                self.items = [
                    (work_line('demo-1', 'speakers', 1, state='working', at_s=5.0) + '\n').encode('utf-8'),
                ]

            def readline(self):
                if self.items:
                    return self.items.pop(0)
                stdin_closed.wait(timeout=2)
                return b''

            def close(self):
                pass

        class FakeProcess:
            def __init__(self):
                self.stdin = FakeStdin()
                self.stdout = FakeStdout()

            def wait(self, timeout=None):
                waited.append(timeout)
                return 0

            def kill(self):
                pass

        with workspace_temp() as folder:
            local_python = folder / 'runtime' / 'python' / 'python.exe'
            local_python.parent.mkdir(parents=True)
            local_python.write_bytes(b'')
            out = io.StringIO()
            watcher = work_watch.Watcher(out=out, started=0.0)
            with patch.object(subprocess, 'Popen', return_value=FakeProcess()) as popen:
                work_watch.watch_core(0.05, watcher, root=folder)
            watcher.finish()

        self.assertTrue(stdin_closed.is_set())
        self.assertTrue(waited)
        args, kwargs = popen.call_args
        self.assertEqual(args[0], [str(local_python), '-B', r'core\main.py', '--core', '--demo'])
        self.assertEqual(kwargs['cwd'], str(folder))
        self.assertIn('demo-1  speakers  working  сообщений=1', out.getvalue())


if __name__ == '__main__':
    unittest.main()
