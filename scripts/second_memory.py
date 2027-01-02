"""Memory of an hour-long call while the second model works, is late, fails or hangs (#15).

    runtime\\python\\python.exe -X utf8 -B scripts\\second_memory.py                 stand-ins for the models, about a minute
    runtime\\python\\python.exe -X utf8 -B scripts\\second_memory.py --real           the models of this computer, ten minutes
    ... --core <folder>          another version of the core, to compare

The sound is made here: noise in place of phrases, or an invented talk said by the voices of Windows with --real. Two tracks take
turns, four fifths of the hour are speech. The clock runs faster than life and every limit of waiting is shortened as much. No
microphone, no call is read, everything is thrown away at the end. Only numbers are printed.
"""

import argparse
import gc
import logging
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import threading
import time
from types import SimpleNamespace
import wave

import numpy as np

ROOT = Path(__file__).resolve().parent.parent
CASES = {'healthy': 'works', 'slow-load': 'loads for 10 minutes', 'failed-load': 'fails to load in 2 minutes', 'failure': 'fails in half an hour',
         'hang': 'hangs in half an hour', 'late': 'hears slower than they talk'}
HEADER = f"{'second model':<30}{'sound held, s':>14}{'MB':>7}{'at the end, s':>15}{'process +MB':>13}{'phrases':>9}{'unchecked':>11}{'WAV':>6}"


def talk(seconds, real, folder):
    """(what to read at any moment) for two tracks that take turns of 5 seconds: 4 of speech and a pause."""
    from audio import BLOCK
    from segment import RATE
    if real:
        import model_silence
        sound = np.concatenate(model_silence.spoken(folder))
        turn, speech = 10 * RATE, 8 * RATE  # Whole clauses.
        sound = sound[:len(sound) // speech * speech].reshape(-1, speech)
    else:
        turn, speech = 5 * RATE, 4 * RATE
        sound = np.random.default_rng(15).integers(-3000, 3000, (64, speech), np.int16) | 1
    sound = np.pad(sound, ((0, 0), (0, turn - speech)))
    lanes = [np.zeros_like(sound), np.zeros_like(sound)]
    for lane in (0, 1):
        lanes[lane][lane::2] = sound[lane::2]
    lanes = [lane.reshape(-1) for lane in lanes]

    class Lane:
        hold = 0

        def __init__(self, sound):
            self.sound = sound

        def read(self, start, end):
            return self.sound.take(np.arange(start, end), mode='wrap'), end - start

        def check(self):
            pass

        def close(self):
            pass

    return Lane(lanes[0]), Lane(lanes[1]), seconds * RATE // BLOCK * BLOCK


def run(case, args):
    sys.path.insert(0, str(Path(args.core).resolve()))
    import psutil
    import session
    from segment import RATE, Piece, Word

    speed = args.speed

    class Fast(session.Clock):
        def position(self, hold=0):
            now = max(0, int((time.perf_counter() - self.started - hold) * RATE * speed))
            return min(now, self.duration) if self.duration is not None else now

    class VAD:
        step = 0.04

        def probabilities(self, samples):
            return (samples[::640] != 0).astype(float)

    def wait(call_seconds):
        time.sleep(call_seconds / speed)

    stuck = threading.Event()
    began = []

    def first(sound, origin):
        return [Word('слово', origin, origin + RATE)]

    def second(sound, origin):
        if case == 'hang' and origin > args.seconds * RATE / 2:
            stuck.wait()
        if case == 'failure' and origin > args.seconds * RATE / 2:
            raise RuntimeError
        wait(len(sound) / RATE * (1.5 if case == 'late' else .1))
        return first(sound, origin)

    def load(settings, progress):
        began.append(1)
        if case == 'slow-load':
            wait(600)
        if case == 'failed-load':
            wait(120)
            raise RuntimeError
        return SimpleNamespace(device='-', decode=second)

    def held():
        return sum(len(item.samples) for item in gc.get_objects() if type(item) is Piece and item.kind in ('split', 'final')) / RATE

    logging.disable()
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as temporary:
        folder = Path(temporary)
        mic, system, duration = talk(args.seconds, args.real, folder / 'talk')
        session.Clock = Fast
        session.MODEL_IDLE_S /= speed
        session.MODEL_LOAD_S /= speed
        if args.real:
            from settings import load_settings
            settings = {**load_settings(ROOT / 'settings.json'), 'diarization_models': None}
            # A copy, so that nothing is written beside the program. Without it an NPU would prepare the models for minutes.
            settings['model_cache'] = shutil.copytree(settings['model_cache'], folder / 'cache')
            # The call itself begins when the first model is ready: its loading is not what is measured.
            models = session.GigaVAD(settings['gigaam_vad_assets'], settings['vad_threads']), session.load_recognizer(settings)
        else:
            settings, models = dict(second_model='parakeet'), (VAD(), SimpleNamespace(device='-', decode=first))
            session.load_recognizer = load
        process = psutil.Process()
        before = process.memory_info().private
        call = session.Session({**settings, 'recordings': folder / 'calls'}, {'mic': lambda _: mic, 'system': lambda _: system},
                               duration=duration, models=models)
        call.save_metrics = lambda *_: None
        most = memory = at_end = 0
        while call.worker.is_alive():
            sound = held()
            most, memory = max(most, sound), max(memory, process.memory_info().private - before)
            if not call.clock.target()[1]:
                at_end = sound
            call.worker.join(.5)
        rows = session.load_utterances(call.folder / 'session.json')
        whole = True
        for name, lane in (('mic', mic), ('system', system)):
            with wave.open(str(call.folder / f'{name}.wav'), 'rb') as wav:
                whole &= wav.getnframes() == duration
                for start in range(0, duration, 60 * RATE):
                    piece = np.frombuffer(wav.readframes(60 * RATE), '<i2')
                    whole &= bool(np.array_equal(piece, lane.read(start, start + len(piece))[0]))
        missed = [row for row in rows if not row['text']]
        name = 'the real one' if args.real else CASES[case]
        print(f"{name:<30}{most:>14.0f}{most * RATE * 2 / 1e6:>7.1f}{at_end:>15.0f}{memory / 1e6:>13.1f}{len(rows):>9}"
              f"{sum(row.get('unchecked', False) for row in rows):>11}{'whole' if whole else 'BAD':>6}"
              + (f'  {len(missed)} phrases without text, behind by {call.max_backlog * speed:.0f} s' if missed or args.real else ''), flush=True)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--real', action='store_true')
    parser.add_argument('--core', default=ROOT / 'core')
    parser.add_argument('--seconds', type=int, default=3600)
    parser.add_argument('--speed', type=float)
    parser.add_argument('--case', choices=CASES)
    args = parser.parse_args()
    args.speed = args.speed or (6 if args.real else 60)
    if args.case or args.real:
        return run(args.case, args)
    print(f'{args.seconds} s of a call, {args.speed:g} times faster than life\n{HEADER}', flush=True)
    options = ['--core', str(args.core), '--seconds', str(args.seconds), '--speed', str(args.speed)]
    for work in [subprocess.Popen([sys.executable, '-X', 'utf8', '-B', __file__, '--case', case, *options]) for case in CASES]:
        work.wait()


if __name__ == '__main__':
    main()
