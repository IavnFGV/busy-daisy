"""Локальное сравнение симуляций звонка в двух worktree."""

import argparse
from collections import Counter, defaultdict, deque
from difflib import SequenceMatcher
from functools import wraps
import hashlib
import importlib.util
from itertools import combinations
import json
import os
from pathlib import Path
import re
import statistics
import subprocess
import sys
import threading
import time
import wave


ROOT = Path(__file__).resolve().parent.parent
TRACKS = ('mic', 'system')


class InputError(ValueError):
    pass


def read(path):
    return json.loads(path.read_text(encoding='utf-8'))


def write(path, data):
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2, default=os.fspath), encoding='utf-8')


def prepare(code, out):
    spec = importlib.util.spec_from_file_location('compare_settings', code / 'core/settings.py')
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    settings = module.load_settings(code / 'settings.json', module.personal_settings())
    settings.pop('own_recordings', None)
    settings.pop('keep_sound_days', None)
    settings.update(recordings=str(out / 'recordings'), python=sys.executable)
    write(out / 'settings.json', settings)


def trim(source, target, seconds):
    with wave.open(str(source), 'rb') as src, wave.open(str(target), 'wb') as dst:
        dst.setparams(src.getparams())
        remaining = min(src.getnframes(), int(seconds * src.getframerate()))
        while remaining:
            data = src.readframes(min(remaining, 65536))
            if not data:
                raise ValueError('short_wav')
            dst.writeframesraw(data)
            remaining -= len(data) // (src.getsampwidth() * src.getnchannels())


def run(args):
    code, out = args.code.resolve(), args.out.resolve()
    paths = [args.mic.resolve(), args.system.resolve()]
    if not (code / 'core/main.py').is_file() or not all(p.is_file() for p in paths):
        raise InputError('missing_input')
    if args.seconds is not None and not 0 < args.seconds < float('inf'):
        raise InputError('seconds')
    out.mkdir(parents=True, exist_ok=True)
    if any(out.iterdir()):
        raise InputError('out_not_empty')
    prepare(code, out)
    if args.seconds is not None:
        for i, track in enumerate(TRACKS):
            target = out / f'{track}.wav'
            trim(paths[i], target, args.seconds)
            paths[i] = target
    local, tmp = out / 'local', out / 'tmp'
    local.mkdir()
    tmp.mkdir()
    env = dict(os.environ, LOCALAPPDATA=str(local), TEMP=str(tmp), TMP=str(tmp),
               PYTHONIOENCODING='utf-8')
    from load_test import Monitor, psutil, MB

    background = [dict(cpu_system_pct=psutil.cpu_percent(interval=1),
                       available_mb=psutil.virtual_memory().available / MB) for _ in range(10)]
    write(out / 'background.json', background)
    print('background', fmt(mean(background, 'cpu_system_pct')), fmt(mean(background, 'available_mb')), flush=True)
    command = [sys.executable, '-B', str(Path(__file__).resolve()), 'child',
               str(code), str(out), *map(str, paths)]
    with (out / 'stdout.log').open('wb') as stdout, (out / 'stderr.log').open('wb') as stderr:
        process = subprocess.Popen(command, cwd=code / 'core', env=env, stdout=stdout, stderr=stderr)
        monitor = None
        try:
            monitor = Monitor(process.pid, 1, time.monotonic())
            monitor.start()
            status = process.wait()
        finally:
            if process.poll() is None:
                process.terminate()
                process.wait()
            if monitor is not None:
                monitor.stop.set()
                monitor.join()
                monitor.close()
                write(out / 'monitor.json', dict(rows=monitor.rows, peak_mb=monitor.peak_tree / MB,
                                                peak_core_mb=monitor.peak_core / MB))
            write(out / 'exit.json', dict(code=process.returncode))
    print('exit', status)
    return status


def child(code, out, paths):
    core = code / 'core'
    sys.path.insert(0, str(core))
    names = {p.stem for folder in (core, ROOT / 'core') for p in folder.glob('*.py')}

    def verify():
        for name in names & sys.modules.keys():
            path = getattr(sys.modules[name], '__file__', None)
            if path and not Path(path).resolve().is_relative_to(core.resolve()):
                raise RuntimeError('wrong_core')

    verify()
    import main
    import session as s
    verify()
    settings = main.load_settings(out / 'settings.json')
    settings.pop('own_recordings', None)
    current = threading.local()
    sessions, fragments, calls, early, drafts = [], [], [], [], []
    events = Counter()
    raw = dict(results=[], latency_parts={}, fragments=fragments, decode=calls,
               early=None, drafts=drafts, speakers=[], metrics={}, errors={})

    original_init = s.Session.__init__

    def init(self, *args, **kwargs):
        sessions.append(self)
        original_init(self, *args, **kwargs)

    s.Session.__init__ = init
    original_put = s.Jobs.put

    def put(self, track, piece):
        if piece.kind in ('final', 'split', 'draft'):
            fragments.append(dict(track=track, kind=piece.kind, origin=piece.origin,
                                  samples=len(piece.samples), speech_start=piece.speech_start,
                                  speech_end=piece.speech_end, seam=piece.seam,
                                  sha256=hashlib.sha256(piece.samples).hexdigest()))
        return original_put(self, track, piece)

    s.Jobs.put = put
    if hasattr(s, 'Early'):
        original_early = s.Early.__init__

        def early_init(self, *args, **kwargs):
            original_early(self, *args, **kwargs)
            self.compare_index = len(early)
            early.append(dict(started=False, used=False, ready=False, interrupted=False))

        s.Early.__init__ = early_init

    original_get = s.Jobs.get

    def get(self):
        job = original_get(self)
        current.job = job
        candidate = getattr(self, 'running_early', None)
        current.candidate = candidate
        speculative = candidate is not None and self.queued_at is None
        current.kind = 'early' if speculative else 'draft' if job and job[1].kind == 'draft' else 'required'
        if speculative:
            early[candidate.compare_index]['started'] = True
        return job

    s.Jobs.get = get
    original_stitch = s.stitch

    def stitch(left, right, *args, **kwargs):
        candidate = getattr(current, 'candidate', None)
        if candidate is not None and current.kind == 'required' and candidate.words is right:
            early[candidate.compare_index]['used'] = True
        return original_stitch(left, right, *args, **kwargs)

    s.stitch = stitch
    original_call = s.ModelCalls.call

    def call(self, fn, *args, **kwargs):
        if getattr(fn, '__name__', '') != 'decode':
            return original_call(self, fn, *args, **kwargs)
        kind = current.kind
        track = current.job[0]
        candidate = current.candidate
        entry = early[candidate.compare_index] if kind == 'early' else None

        def timed(*a, **kw):
            item = dict(kind=kind, track=track, start=time.perf_counter(), duration_s=None, error=None,
                        early_index=candidate.compare_index if entry is not None else None)
            calls.append(item)
            try:
                words = fn(*a, **kw)
                if entry is not None:
                    entry['ready'] = True
                return words
            except BaseException as error:
                item['error'] = type(error).__name__
                raise
            finally:
                item['duration_s'] = time.perf_counter() - item['start']

        try:
            return original_call(self, timed, *args, **kwargs)
        except BaseException:
            if entry is not None and not entry['ready']:
                entry['interrupted'] = True
            raise

    s.ModelCalls.call = call
    original_decode = main.Parakeet.decode

    @wraps(original_decode)
    def decode(self, *args, **kwargs):
        if threading.current_thread() is not threading.main_thread():
            return original_decode(self, *args, **kwargs)
        item = dict(kind='warmup', track=None, start=time.perf_counter(), duration_s=None, error=None)
        calls.append(item)
        try:
            return original_decode(self, *args, **kwargs)
        except BaseException as error:
            item['error'] = type(error).__name__
            raise
        finally:
            item['duration_s'] = time.perf_counter() - item['start']

    main.Parakeet.decode = decode
    original_progress = getattr(s.Jobs, 'early_progress', None)
    if original_progress is not None:
        def progress(self, candidate):
            try:
                return original_progress(self, candidate)
            except s.EarlyCancelled:
                entry = early[candidate.compare_index]
                if not entry['ready']:
                    entry['interrupted'] = True
                raise

        s.Jobs.early_progress = progress

    class ObservedQueue(s.SimpleQueue):
        def put(self, item, *args, **kwargs):
            draft = isinstance(item, tuple) and len(item) == 2 and item[0] == 'draft'
            stamp = time.perf_counter() if draft else None
            result = super().put(item, *args, **kwargs)
            if isinstance(item, tuple) and len(item) == 2:
                kind, value = item
                if kind == 'draft' and getattr(current, 'job', None):
                    track, piece = current.job
                    drafts.append(dict(track=track, kind=piece.kind,
                                       delay_s=stamp - sessions[0].clock.started - piece.speech_end / s.RATE))
                elif isinstance(kind, str) and value is not None and (
                        'error' in kind or kind == 'lost' and value[1] is not None):
                    events[kind] += 1
            return result

    s.SimpleQueue = ObservedQueue
    original_metrics = s.Session.save_metrics

    def metrics(self, *args, **kwargs):
        cpu = self.process.cpu_times()
        raw['cpu_seconds'] = cpu.user + cpu.system - self.cpu_start.user - self.cpu_start.system
        return original_metrics(self, *args, **kwargs)

    s.Session.save_metrics = metrics
    try:
        return main.simulate(settings, paths)
    except BaseException as error:
        raw['exception'] = type(error).__name__
        raise
    finally:
        if sessions and hasattr(sessions[0], 'folder'):
            session = sessions[0]
            if hasattr(session, 'worker'):
                session.worker.join()
            keys = ('track', 'delay_s', 'speech_start', 'speech_end', 'status', 'incomplete')
            raw['results'] = [{**{key: row.get(key) for key in keys},
                               'words': [{k: w.get(k) for k in ('text', 'start', 'end')} for w in row['words']]}
                              for row in session.results]
            raw['latency_parts'] = getattr(session, 'latency_parts', {})
            if (session.folder / 'metrics.json').exists():
                raw['metrics'] = read(session.folder / 'metrics.json')
            if (session.folder / 'session.json').exists():
                raw['speakers'] = [
                    dict(track=row['track'], **{k: word.get(k) for k in ('text', 'start', 'end')},
                         **{k: row.get(k) for k in ('speaker_id', 'speaker_level', 'overlap')})
                    for row in read(session.folder / 'session.json')['utterances'] for word in row['words']]
            raw['errors'] = dict(events)
        if hasattr(s, 'Early'):
            wasted = [c for c in calls if c['kind'] == 'early' and not early[c['early_index']]['used']]
            now = time.perf_counter()
            raw['early'] = dict(created=len(early), started=sum(e['started'] for e in early),
                                decode_started=sum(c['kind'] == 'early' for c in calls),
                                used=sum(e['used'] for e in early),
                                discarded=sum(e['started'] and not e['used'] for e in early),
                                discarded_ready=sum(e['started'] and not e['used'] and e['ready'] for e in early),
                                interrupted=sum(e['interrupted'] for e in early),
                                wasted_s=sum(c['duration_s'] if c['duration_s'] is not None else now - c['start']
                                             for c in wasted),
                                unfinished=sum(c['duration_s'] is None for c in wasted))
        raw['draft_latency'] = {
            track: dict(zip(('n', 'p50', 'p90', 'max'),
                            stats([d['delay_s'] for d in drafts if d['track'] == track])))
            for track in TRACKS}
        raw['decode'] = [dict(c) for c in calls]
        write(out / 'raw.json', raw)
        verify()


def fmt(value):
    return '-' if value is None else f'{value:.6g}'


def mean(rows, key):
    values = [r[key] for r in rows if isinstance(r.get(key), (int, float))]
    return statistics.fmean(values) if values else None


def percentile(values, p):
    if not values:
        return None
    values = sorted(values)
    index = (len(values) - 1) * p
    lo = int(index)
    return values[lo] + (values[min(lo + 1, len(values) - 1)] - values[lo]) * (index - lo)


def stats(values):
    return [len(values), percentile(values, .5), percentile(values, .9), max(values, default=None)]


def load_run(arg, number):
    label, sep, folder = arg.partition('=')
    if not sep:
        folder, label = label, str(number)
    if not re.fullmatch(r'[\w-]{1,40}', label):
        raise InputError('label')
    folder = Path(folder)
    raw = read(folder / 'raw.json')
    for key in ('background', 'monitor', 'exit'):
        path = folder / f'{key}.json'
        raw[key] = read(path) if path.exists() else None
    return label, raw


def report(raw):
    result = {}

    def distribution(key, values):
        for suffix, value in zip(('n', 'p50', 'p90', 'max'), stats(values)):
            result[f'{key}.{suffix}'] = value

    rows = raw['results']
    for track in (*TRACKS, 'all'):
        indices = [i for i, r in enumerate(rows) if track == 'all' or r['track'] == track]
        for subset, selected in [('all', indices), ('recognized', [i for i in indices if rows[i]['words']])]:
            distribution(f'{track}.delay.{subset}', [rows[i]['delay_s'] for i in selected
                                                     if rows[i]['delay_s'] is not None])
        for key in ('waiting', 'queue', 'recognition', 'rest'):
            parts = raw.get('latency_parts', {}).get(key, [])
            distribution(f'{track}.latency.{key}', [parts[i] for i in indices if i < len(parts)])
        distribution(f'{track}.draft', [d['delay_s'] for d in raw.get('drafts', [])
                                        if track == 'all' or d['track'] == track])
        for kind in ('draft', 'split'):
            distribution(f'{track}.draft.{kind}', [d['delay_s'] for d in raw.get('drafts', [])
                                                  if (track == 'all' or d['track'] == track) and d['kind'] == kind])
        result[f'{track}.unrecognized'] = sum(not rows[i]['words'] for i in indices)
        result[f'{track}.incomplete'] = sum(bool(rows[i]['incomplete']) for i in indices)
    metrics = raw.get('metrics', {})
    monitor = raw.get('monitor') or {}
    samples = monitor.get('rows', [])
    result['cpu.one_core_pct'] = metrics.get('cpu_percent_one_core', {}).get('average')
    result['cpu.seconds'] = raw.get('cpu_seconds')
    result['cpu.system_pct'] = mean(samples, 'cpu_system_pct')
    result['cpu.other_pct'] = mean([dict(other=r['cpu_system_pct'] - r['cpu_tree_pct'])
                                    for r in samples[1:] if r.get('cpu_tree_pct') is not None
                                    and r.get('cpu_system_pct') is not None], 'other')
    result['npu.pct'] = mean(samples, 'npu_pct')
    result['memory.peak_mb'] = monitor.get('peak_mb')
    result['memory.core_peak_mb'] = monitor.get('peak_core_mb')
    for key in ('cpu_system_pct', 'available_mb'):
        result['background.' + key] = mean(raw.get('background') or [], key)
    result['exit'] = (raw.get('exit') or {}).get('code')
    result['errors'] = metrics.get('errors')
    result['speaker_errors'] = metrics.get('diarization', {}).get('errors')
    result['exception'] = int(bool(raw.get('exception')))
    for key, count in raw.get('errors', {}).items():
        if re.fullmatch(r'[a-z_]+', key):
            result['event.' + key] = count
    for track in TRACKS:
        info = metrics.get('tracks', {}).get(track, {})
        for key, value in info.items():
            if (key.startswith('source_missing_') or key in ('offline_vad_uncovered_s', 'unrecognized_vad_s')
                    or key in ('overflows', 'late', 'gaps', 'gap_samples')
                    or 'lost' in key or 'drop' in key or 'missing' in key):
                if isinstance(value, (int, float)):
                    result[f'{track}.{key}'] = value
    for kind in ('required', 'draft', 'early', 'warmup'):
        selected = [c for c in raw.get('decode', []) if c['kind'] == kind]
        durations = [c['duration_s'] for c in selected if c['duration_s'] is not None]
        result[f'decode.{kind}.calls'] = len(selected)
        distribution(f'decode.{kind}.duration_s', durations)
        result[f'decode.{kind}.total_s'] = sum(durations)
        result[f'decode.{kind}.errors'] = sum(bool(c.get('error')) for c in selected)
        result[f'decode.{kind}.unfinished'] = sum(c['duration_s'] is None for c in selected)
    for key, value in (raw.get('early') or {}).items():
        result['early.' + key] = value
    result['early.supported'] = int(raw.get('early') is not None)
    return result


def aligned(a, b):
    return SequenceMatcher(None, [w['text'] for w in a], [w['text'] for w in b], autojunk=False).get_opcodes()


def speaker_matches(pairs):
    # Maximum-weight one-to-one assignment, with dummy columns for unmatched IDs.
    counts = Counter((a, b) for a, b in pairs if a is not None and b is not None)
    left = list(dict.fromkeys(a for a, _ in counts))
    right = list(dict.fromkeys(b for _, b in counts))
    size = max(len(left), len(right))
    if not size:
        return {}
    weights = [[counts[left[i], right[j]] if i < len(left) and j < len(right) else 0
                for j in range(size)] for i in range(size)]
    u, v, p, way = ([0] * (size + 1) for _ in range(4))
    for i in range(1, size + 1):
        p[0], j = i, 0
        best, used = [float('inf')] * (size + 1), [False] * (size + 1)
        while True:
            used[j] = True
            row, delta, next_j = p[j], float('inf'), 0
            for k in range(1, size + 1):
                if not used[k]:
                    cost = -weights[row - 1][k - 1] - u[row] - v[k]
                    if cost < best[k]:
                        best[k], way[k] = cost, j
                    if best[k] < delta:
                        delta, next_j = best[k], k
            for k in range(size + 1):
                if used[k]:
                    u[p[k]] += delta
                    v[k] -= delta
                else:
                    best[k] -= delta
            j = next_j
            if not p[j]:
                break
        while j:
            p[j], j = p[way[j]], way[j]
    return {left[p[j] - 1]: right[j - 1] for j in range(1, len(right) + 1)
            if 0 < p[j] <= len(left) and weights[p[j] - 1][j - 1]}


def pair(a, b):
    result, shifts, delays, speakers = Counter(), [], [], []
    for track in TRACKS:
        for group, kinds in [('required', ('final', 'split')), ('draft', ('draft',))]:
            def fragments(raw):
                return [tuple(f[k] for k in ('kind', 'origin', 'samples', 'speech_start', 'speech_end', 'seam', 'sha256'))
                        for f in raw['fragments'] if f['track'] == track and f['kind'] in kinds]
            x, y = fragments(a), fragments(b)
            result[f'{track}.segments.{group}.different'] = sum(
                max(i2 - i1, j2 - j1) for op, i1, i2, j1, j2 in SequenceMatcher(None, x, y, autojunk=False).get_opcodes()
                if op != 'equal')
        ra, rb = ([r for r in data['results'] if r['track'] == track] for data in (a, b))
        result[f'{track}.rows.a'], result[f'{track}.rows.b'] = len(ra), len(rb)
        by_bounds = defaultdict(deque)
        for r in rb:
            by_bounds[r['speech_start'], r['speech_end']].append(r)
        matched = 0
        for r in ra:
            matches = by_bounds[r['speech_start'], r['speech_end']]
            if matches:
                other = matches.popleft()
                matched += 1
                if r['delay_s'] is not None and other['delay_s'] is not None:
                    delays.append(other['delay_s'] - r['delay_s'])
        result[f'{track}.rows.boundaries_equal'] = matched
        result[f'{track}.rows.boundaries_different'] = max(len(ra), len(rb)) - matched
        wa, wb = ([w for r in sorted(rows, key=lambda r: (r['speech_start'], r['speech_end'])) for w in r['words']]
                  for rows in (ra, rb))
        for key in ('inserted', 'deleted', 'replaced', 'time_different'):
            result[f'{track}.words.{key}'] = 0
        for op, i, j, k, l in aligned(wa, wb):
            if op == 'equal':
                for x, y in zip(wa[i:j], wb[k:l]):
                    if (x['start'], x['end']) != (y['start'], y['end']):
                        result[f'{track}.words.time_different'] += 1
                        shifts.extend(abs(x[field] - y[field]) for field in ('start', 'end')
                                      if x[field] is not None and y[field] is not None)
            else:
                replaced = min(j - i, l - k)
                result[f'{track}.words.replaced'] += replaced
                result[f'{track}.words.inserted'] += l - k - replaced
                result[f'{track}.words.deleted'] += j - i - replaced
        result[f'{track}.words.equal'] = int(wa == wb)
        sa, sb = ([w for w in data.get('speakers', []) if w['track'] == track] for data in (a, b))
        for op, i, j, k, l in aligned(sa, sb):
            if op == 'equal':
                speakers.extend(zip(sa[i:j], sb[k:l]))
    mapping = speaker_matches([(x['speaker_id'], y['speaker_id']) for x, y in speakers])
    result['speaker.compared'] = len(speakers)
    result['speaker.different'] = sum(
        (y['speaker_id'] is not None if x['speaker_id'] is None else
         x['speaker_id'] not in mapping or mapping[x['speaker_id']] != y['speaker_id']) for x, y in speakers)
    for key in ('speaker_level', 'overlap'):
        result[key + '.different'] = sum(x[key] != y[key] for x, y in speakers)
    result['words.max_time_shift_s'] = max(shifts, default=0)
    for suffix, value in zip(('n', 'p50', 'p90', 'max'), stats(delays)):
        result['delay.b_minus_a.' + suffix] = value
    result['delay.worse_gt_50ms_share'] = sum(d > .05 for d in delays) / len(delays) if delays else None
    result['delay.max_worsening_s'] = max(0, max(delays, default=0)) if delays else None
    return result


def compare(args):
    runs = [load_run(arg, i) for i, arg in enumerate(args.runs, 1)]
    reports = [report(raw) for _, raw in runs]
    print('metric', *(label for label, _ in runs), sep='\t')
    for key in sorted(set().union(*reports)):
        print(key, *(fmt(r.get(key)) for r in reports), sep='\t')
    for (label_a, a), (label_b, b) in combinations(runs, 2):
        print('pair', label_a, label_b, sep='\t')
        for key, value in sorted(pair(a, b).items()):
            print(key, fmt(value), sep='\t')
    return 0


class Parser(argparse.ArgumentParser):
    def error(self, message):
        self.exit(2, 'error arguments\n')


def main():
    if not sys.stdout.isatty():
        sys.stdout.reconfigure(encoding='utf-8')
    if len(sys.argv) > 1 and sys.argv[1] == 'child':
        code, out, *paths = map(Path, sys.argv[2:])
        return child(code, out, paths)
    parser = Parser(description='Сравнение двух копий ядра на готовом звуке.')
    commands = parser.add_subparsers(dest='command', required=True)
    run_parser = commands.add_parser('run', help='Симуляция звонка')
    for key in ('code', 'mic', 'system', 'out'):
        run_parser.add_argument('--' + key, type=Path, required=True)
    run_parser.add_argument('--seconds', type=float, help='Первые N секунд обеих дорожек')
    compare_parser = commands.add_parser('compare', help='Только числа и коды')
    compare_parser.add_argument('runs', nargs='+', help='Папки прогонов или метка=папка')
    args = parser.parse_args()
    try:
        return run(args) if args.command == 'run' else compare(args)
    except InputError as error:
        print('error', str(error), file=sys.stderr)
        return 2
    except KeyboardInterrupt:
        print('error interrupted', file=sys.stderr)
        return 130
    except Exception as error:
        print('error', type(error).__name__, file=sys.stderr)
        return 1


if __name__ == '__main__':
    raise SystemExit(main())
