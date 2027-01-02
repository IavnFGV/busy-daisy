"""How long a healthy model gives no sign of life: the measure behind MODEL_IDLE_S and MODEL_LOAD_S in core/session.py (#301).

    runtime\\python\\python.exe -X utf8 -B scripts\\model_silence.py [work folder]

Invented talks said by the voices of Windows, the models of this computer, an empty cache of its own. A folder keeps the
cache: the second run with it shows models prepared before. Nothing is recorded,
no call is read, only numbers are printed. The first preparation for an NPU takes minutes, the rest about two. The processor is busy.
Silence is the longest time between two signs of life; `counted` is what the watch of a call would have counted.
"""

from itertools import islice
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import time
import wave

import numpy as np

import compare_asr

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / 'core'))

import session  # noqa: E402
from audio import Clock  # noqa: E402
from recognition import GigaVAD, load_recognizer  # noqa: E402
from segment import HOP, LEFT, LIMIT, RIGHT  # noqa: E402
from settings import load_settings  # noqa: E402

BUSY_S = 20
FROZEN_S = session.MODEL_IDLE_S + 5


class Watch(session.ModelCalls):
    """The same watch as in a call, which also remembers the longest silence."""

    def __init__(self, idle=None):
        self.now = self.peak = self.longest = 0
        self.began = self.steps = 0
        super().__init__(Clock(), idle)

    @property
    def quiet(self):
        return self.now

    @quiet.setter
    def quiet(self, value):
        self.now, self.peak = value, max(self.peak, value)

    def note(self):
        now = time.perf_counter()
        self.longest, self.began = max(self.longest, now - self.began), now
        self.steps += 1

    def progress(self, *_):
        self.note()
        super().progress()

    def call(self, fn, *args, **kwargs):
        def timed(*args, **kwargs):
            self.began = time.perf_counter()
            try:
                return fn(*args, **kwargs)
            finally:
                self.note()

        return super().call(timed, *args, **kwargs)

    def report(self, what, started):
        print(f'{what:<58} {self.steps:6} signs, {time.perf_counter() - started:6.1f} s, '
              f'silence {self.longest:7.3f} s, counted {self.peak:6.2f} s', flush=True)
        self.close()


def spoken(work):
    if not (work / 'spoken').exists():
        known = compare_asr.sentences
        compare_asr.sentences = lambda: islice(known(), 60)
        compare_asr.speak(work)
    clips = []
    for path in sorted((work / 'spoken').glob('*.wav')):
        with wave.open(str(path), 'rb') as wav:
            clips.append(np.frombuffer(wav.readframes(wav.getnframes()), '<i2'))
    sound = np.concatenate(clips)
    return [sound[at:at + LIMIT] for at in range(0, len(sound) - LIMIT, LIMIT)]


def load(what, settings, kind=load_recognizer):
    watch, started = Watch(session.MODEL_LOAD_S), time.perf_counter()
    model = (watch.call(load_recognizer, settings, watch.progress) if kind is load_recognizer else
             watch.call(GigaVAD, settings['gigaam_vad_assets'], settings['vad_threads']))
    watch.report(f'{what}{" on " + model.device if hasattr(model, "device") else ""}', started)
    return model


def work(what, pieces, vad, models, until=None):
    """Every piece by the detector, as a call does it, and by every model. With `until`, round and round up to that moment."""
    watches, started = {name: Watch() for name in ('detector', *models)}, time.perf_counter()

    def lane(name):
        while True:
            for piece in pieces:
                if name == 'detector':
                    for edge in range(LEFT, len(piece) - HOP - RIGHT, HOP):
                        watches[name].call(vad.probabilities, piece[edge - LEFT:edge + HOP + RIGHT])
                else:
                    watches[name].call(models[name].decode, piece, 0, progress=watches[name].progress)
                if until is not None and until():
                    return
            if until is None:
                return

    lanes = [threading.Thread(target=lane, args=(name,)) for name in watches]
    for thread in lanes:
        thread.start()
    for thread in lanes:
        thread.join()
    for name, watch in watches.items():
        watch.report(f'{what}: {name}', started)


def main(folder):
    pieces = spoken(folder)
    print(f'{len(pieces)} pieces of {LIMIT // session.RATE} s, {os.cpu_count()} processors')
    settings = {**load_settings(ROOT / 'settings.json'), 'model_cache': folder / 'cache'}
    parakeet = {**settings, 'speech_model': 'parakeet'}
    vad = load('detector, load', settings, GigaVAD)
    models = {settings['speech_model']: load(f"{settings['speech_model']}, first preparation", settings)}
    work('quiet computer', pieces, vad, models)

    second = []
    other = threading.Thread(target=lambda: second.append(load('parakeet, first preparation beside the call', parakeet)))
    other.start()
    work('another model is being prepared', pieces, vad, models, lambda: not other.is_alive())
    load('parakeet, prepared before', parakeet)
    both = {**models, 'second parakeet': second[0]}

    burners = [subprocess.Popen([sys.executable, '-c', 'while True: pass']) for _ in range(2 * os.cpu_count())]
    try:
        started = time.perf_counter()
        work(f'busy processor, {len(burners)} programs', pieces, vad, both, lambda: time.perf_counter() - started > BUSY_S)
    finally:
        for burner in burners:
            burner.kill()

    # Sleep for the program: none of its threads runs, the clock goes on. The devices stay awake.
    subprocess.Popen([sys.executable, '-c', f'import psutil, time; time.sleep(2); p = psutil.Process({os.getpid()}); p.suspend(); '
                                            f'time.sleep({FROZEN_S}); p.resume()'])
    started = time.perf_counter()
    work(f'the program stood still for {FROZEN_S} s', pieces, vad, both, lambda: time.perf_counter() - started > FROZEN_S + 5)

    slow = {**settings, 'encoder_device': 'CPU'}
    models = {name: load(f'{name}, load', {**slow, 'speech_model': name}) for name in dict.fromkeys((settings['speech_model'], 'parakeet'))}
    work('encoder on the processor', pieces, vad, models)


if __name__ == '__main__':
    if len(sys.argv) > 1:
        main(Path(sys.argv[1]).resolve())
        raise SystemExit
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as temporary:
        main(Path(temporary))
