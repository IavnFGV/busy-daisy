"""Watch the stream of background recording work (`work`, #157)."""

import argparse
from collections import deque
import json
from pathlib import Path
import re
import subprocess
import sys
import threading
import time

ROOT = Path(__file__).resolve().parent.parent
FALLBACK_RUNTIME = Path(r'D:\projects\live-call\runtime')
KINDS = ('loudness', 'frames', 'text', 'speakers')
TERMINAL = {'done', 'failed', 'skipped'}
ID_TOKEN = re.compile(r'[A-Za-z0-9_:-]{1,80}')
CODE_TOKEN = re.compile(r'[a-z0-9_]{1,32}')
WINDOW_S = 1.0 - 1e-9  # Guard against float drift at exact 4 Hz.
MAX_PER_SECOND = 4


def find_python(root=ROOT):
    runtime = root / 'runtime'
    if not (runtime / 'python' / 'python.exe').exists():
        runtime = FALLBACK_RUNTIME
    return runtime / 'python' / 'python.exe'


def safe_id(value):
    return value if isinstance(value, str) and ID_TOKEN.fullmatch(value) else '?'


def safe_code(value):
    return value if isinstance(value, str) and CODE_TOKEN.fullmatch(value) else '?'


def is_int(value):
    return isinstance(value, int) and not isinstance(value, bool)


def is_number(value):
    return isinstance(value, (int, float)) and not isinstance(value, bool)


def format_state(state, reason):
    text = safe_code(state)
    if reason is not None and reason != '':
        return f'{text}({safe_code(reason)})'
    return text


class JobTrack:
    def __init__(self, call, job):
        self.call = call
        self.job = job
        self.state = '?'
        self.reason = None
        self.messages = 0
        self.chunks = {kind: 0 for kind in KINDS}
        self.warnings = 0
        self.last_time = None
        self.times = deque()
        self.max_seq = 0
        self.seen_seqs = set()
        self.loudness_seen = set()
        self.finished = None


class Watcher:
    def __init__(self, out=None, clock=time.monotonic, started=None, check_rate=True):
        self.out = out if out is not None else sys.stdout
        # A saved file has no timing, so the rate cannot be judged from it.
        self.check_rate = check_rate
        self.clock = clock
        self.started = started
        self.jobs = {}

    def emit(self, text):
        print(text, file=self.out, flush=True)

    def feed(self, line, now=None):
        text = line.strip()
        if not text:
            return
        try:
            message = json.loads(text)
        except ValueError:
            return
        if not isinstance(message, dict) or message.get('type') != 'work':
            return
        work = message.get('work')
        if not isinstance(work, dict):
            return
        if now is None:
            now = self.clock()
        if self.started is None:
            self.started = now
        self._handle_work(work, now)

    def _handle_work(self, work, now):
        raw_call = work.get('call')
        raw_job = work.get('job')
        key = (
            raw_call if isinstance(raw_call, str) else (str(raw_call) if is_int(raw_call) else '?'),
            raw_job if isinstance(raw_job, str) else '?',
        )
        call = safe_id(key[0])
        job = safe_code(key[1])
        track = self.jobs.get(key)
        if track is None:
            track = JobTrack(call, job)
            self.jobs[key] = track

        elapsed_s = max(0.0, now - self.started)
        pause = '-' if track.last_time is None else f'{round((now - track.last_time) * 1000)} мс'
        track.last_time = now

        seq = work.get('seq')
        valid_seq = is_int(seq) and seq >= 1
        seq_text = str(seq) if is_int(seq) else '?'

        warnings = []

        # A rerun after a terminal state starts from seq=1 with empty chunks.
        if track.finished is not None:
            if valid_seq and seq == 1:
                track.finished = None
                track.max_seq = 0
                track.seen_seqs.clear()
                track.loudness_seen.clear()
            else:
                warnings.append(f'сообщение после {track.finished} без нового seq=1')

        expected = track.max_seq + 1
        if not valid_seq:
            warnings.append(f'разрыв seq (неверный seq={seq_text}, ждали {expected})')
        elif seq in track.seen_seqs:
            warnings.append(f'повтор seq (ждали {expected}, получен {seq})')
        else:
            if seq != expected:
                warnings.append(f'разрыв seq (ждали {expected}, получен {seq})')
            track.seen_seqs.add(seq)
            if seq > track.max_seq:
                track.max_seq = seq

        # Start and end messages may come at once; the limit is on batches of pieces.
        if self.check_rate and work.get('add'):
            while track.times and now - track.times[0] >= WINDOW_S:
                track.times.popleft()
            track.times.append(now)
        if self.check_rate and len(track.times) > MAX_PER_SECOND and work.get('add'):
            warnings.append(f'превышена частота: {len(track.times)} сообщ./с (больше {MAX_PER_SECOND})')

        added, overlaps = self._read_add(work.get('add'), track.loudness_seen)
        for low, high, count in overlaps:
            span = f'{low}' if low == high else f'{low}..{high}'
            warnings.append(f'наложение кусков громкости ({span}, повтор {count})')

        state_raw = work.get('state')
        reason_raw = work.get('reason')
        state_col = format_state(state_raw, reason_raw)

        revise_raw = work.get('revise')
        revise_text = ''
        if revise_raw is not None:
            pieces = revise_raw.get(job) if isinstance(revise_raw, dict) else None
            revise_text = f'  revise={len(pieces)}' if isinstance(pieces, list) else '  revise=?'
            if state_raw != 'done':
                warnings.append(f'revise не в done (state={safe_code(state_raw)})')

        queue = work.get('queue')
        queue_text = str(queue) if is_int(queue) else '-'

        at_s = work.get('at_s')
        at_text = f'{float(at_s):.1f}' if is_number(at_s) else '-'

        track.state = safe_code(state_raw)
        track.reason = safe_code(reason_raw) if reason_raw is not None and reason_raw != '' else None
        if track.state in TERMINAL:
            track.finished = track.state
        track.messages += 1
        for kind in KINDS:
            track.chunks[kind] += added[kind]
        track.warnings += len(warnings)

        chunks_text = ' '.join(f'{kind}={added[kind]}' for kind in KINDS)
        self.emit(
            f'{elapsed_s:7.3f} с  {call}  {job}  seq={seq_text}  {state_col}'
            f'  queue={queue_text}  at_s={at_text}  {chunks_text}{revise_text}  пауза={pause}'
        )
        for item in warnings:
            self.emit(f'! {call} {job} seq={seq_text}: {item}')

    @staticmethod
    def _read_add(add, loudness_seen):
        added = {kind: 0 for kind in KINDS}
        overlaps = []
        if not isinstance(add, dict):
            return added, overlaps

        loudness = add.get('loudness')
        blocks = [loudness] if isinstance(loudness, dict) else loudness if isinstance(loudness, list) else []
        for block in blocks:
            if not isinstance(block, dict):
                continue
            values = block.get('values')
            if not isinstance(values, list):
                continue
            count = len(values)
            added['loudness'] += count
            start = block.get('from')
            if is_int(start) and count > 0:
                indices = set(range(start, start + count))
                overlap = indices & loudness_seen
                if overlap:
                    overlaps.append((min(overlap), max(overlap), len(overlap)))
                loudness_seen.update(indices)

        for kind in ('frames', 'text', 'speakers'):
            items = add.get(kind)
            if isinstance(items, list):
                added[kind] = len(items)
        return added, overlaps

    def finish(self):
        if not self.jobs:
            self.emit('Итог: работ 0, сообщений 0, предупреждений 0')
            return
        self.emit('Итог:')
        for track in self.jobs.values():
            state_col = f'{track.state}({track.reason})' if track.reason else track.state
            chunks_text = ' '.join(f'{kind}={track.chunks[kind]}' for kind in KINDS)
            self.emit(
                f'  {track.call}  {track.job}  {state_col}  сообщений={track.messages}'
                f'  {chunks_text}  предупреждений={track.warnings}'
            )


def watch_stream(stream, watcher):
    while line := stream.readline():
        watcher.feed(line)


def watch_core(seconds, watcher, root=ROOT):
    python = find_python(root)
    if not python.exists():
        raise SystemExit('Не найден Python для запуска ядра.')
    process = subprocess.Popen(
        [str(python), '-B', str(Path('core') / 'main.py'), '--core', '--demo'],
        cwd=str(root),
        stdin=subprocess.PIPE,
        stdout=subprocess.PIPE,
    )
    lock = threading.Lock()

    def close_stdin():
        with lock:
            if process.stdin is not None and not process.stdin.closed:
                try:
                    process.stdin.close()
                except OSError:
                    pass

    timer = threading.Timer(max(0.0, seconds), close_stdin)
    timer.daemon = True
    timer.start()
    try:
        while raw := process.stdout.readline():
            watcher.feed(raw.decode('utf-8', errors='replace'))
    except KeyboardInterrupt:
        pass
    finally:
        timer.cancel()
        close_stdin()
        if process.stdout is not None:
            try:
                process.stdout.close()
            except OSError:
                pass
        try:
            process.wait(timeout=15)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait(timeout=5)


def main(argv=None, out=None):
    if out is None and not sys.stdout.isatty() and hasattr(sys.stdout, 'reconfigure'):
        sys.stdout.reconfigure(encoding='utf-8')
    parser = argparse.ArgumentParser(description='Смотреть поток фоновой работы ядра (work, #157).')
    parser.add_argument('--file', help='читать строки JSON из файла, - из stdin')
    parser.add_argument('--seconds', type=float, default=20,
                        help='сколько секунд слушать ядро (по умолчанию 20)')
    args = parser.parse_args(argv)

    if args.file is not None:
        watcher = Watcher(out=out)
        try:
            if args.file == '-':
                if hasattr(sys.stdin, 'reconfigure'):
                    sys.stdin.reconfigure(encoding='utf-8', errors='replace')
                watch_stream(sys.stdin, watcher)
            else:
                watcher.check_rate = False
                with Path(args.file).open('r', encoding='utf-8-sig', errors='replace') as stream:
                    watch_stream(stream, watcher)
        except KeyboardInterrupt:
            pass
    else:
        watcher = Watcher(out=out, started=time.monotonic())
        watch_core(args.seconds, watcher)
    watcher.finish()
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
