"""A call with one model or two (#260, #264). The program's own cutting; time is counted from the sound. Prints numbers only.

    words <work> --parakeet models --nemotron folder [--device GPU]     when every word is first seen: today and with a streaming draft
    load <work> --parakeet models [--nemotron folder] [--device GPU] [--seconds 75]   two tracks in real time with speakers told apart
"""

import argparse
import json
from pathlib import Path
import sys
import threading
import time

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import two_models as base
from two_models import RATE, ROOT, keys

BLOCK = RATE // 10


def settings(models):
    from settings import load_settings, personal_settings
    value = load_settings(ROOT / 'settings.json', personal_settings())
    value.update(encoder=models / 'parakeet/encoder-int8.xml', parakeet_assets=models / 'parakeet', model_cache=models / 'cache',
                 gigaam_vad_assets=models / 'gigaam', diarization_models=models / 'speakers', encoder_device='NPU')
    return value


def spoken(work, limit=None):
    """A whole track of one speaker with its pauses, and what people wrote down."""
    rows = json.loads((work / 'rows.json').read_text(encoding='utf-8'))
    sound = np.load(work / 'sound.npz')
    tracks = {}
    for n, row in enumerate(rows):
        if row['set'] == 'en':
            tracks.setdefault(row['track'], []).append(n)
    for name, members in list(tracks.items())[:limit]:
        parts = []
        for n in members:
            if parts:
                gap = min(1.5, max(.5, rows[n]['start'] - rows[n - 1]['end']))
                parts.append(np.random.default_rng(n).integers(-8, 9, int(gap * RATE), np.int16))
            parts.append(sound[str(n)])
        yield name, np.concatenate(parts + [np.zeros(2 * RATE, np.int16)]), [key for n in members for key in keys(rows[n]['text'])]


def pieces(vad, sound):
    """What the program cuts, and the second of sound at which it does."""
    from segment import Segmenter
    now, out = [0], []
    segment = Segmenter(vad, lambda piece: out.append((now[0] / RATE, piece)))
    for start in range(0, len(sound), BLOCK):
        now[0] = min(len(sound), start + BLOCK)
        segment.push(sound[start:start + BLOCK], final=now[0] == len(sound))
    return out


def seen(truth, shown):
    """How long after a word was said it first appears. shown: (moment, word, start)."""
    waits = []
    for key, start, end in truth:
        moments = [moment for moment, word, at in shown if word == key and abs(at - start) < .6]
        waits.append(min(moments) - end if moments else None)
    return waits


def words(args):
    from recognition import GigaVAD, Parakeet
    from segment import OVERLAP, stitch
    own = settings(args.parakeet)
    vad, model = GigaVAD(own['gigaam_vad_assets'], own.get('vad_threads', 2)), Parakeet(own)
    second = base.Nemotron(argparse.Namespace(models=args.nemotron, device=args.device, language='en'))
    waits, errors, sizes = dict(today=[], streaming=[]), dict(final=0, draft=0, streaming=0), 0
    for name, sound, said in spoken(args.work, args.tracks):
        shown, finals, drafts, previous, last, busy = [], [], [], [], (0, 0, []), 0
        for moment, piece in pieces(vad, sound):
            started = time.perf_counter()
            current = model.decode(piece.samples, piece.origin)
            busy = max(busy, moment) + time.perf_counter() - started
            if piece.kind == 'draft':
                if last[2] and piece.origin > last[0]:
                    current = stitch(last[2], current, piece.origin + min(OVERLAP, max(0, last[1] - piece.origin) // 2))
                last = (piece.origin, piece.origin + len(piece.samples), current)
            combined = stitch(previous, current, piece.seam)
            shown += [(busy, key, word.start / RATE) for word in combined for key in keys(word.text)]
            if piece.kind == 'split':
                previous = combined
            elif piece.kind == 'final':
                finals += combined
                drafts += stitch(previous, last[2], piece.seam) if last[2] else []
                previous = []
            if piece.kind != 'draft':
                last = (0, 0, [])
        truth = [(key, word.start / RATE, word.end / RATE) for word in finals for key in keys(word.text)]
        waits['today'] += seen(truth, shown)
        mel, state, busy, stream, word = second.mel(sound), second.begin(), 0, [], None
        for start in range(0, mel.shape[2] - second.before, second.size):
            started = time.perf_counter()
            found = second.chunk(state, mel[:, :, start:start + second.before + second.size])
            busy = max(busy, (start + second.size) / 100) + time.perf_counter() - started
            for text, at, _ in found:
                if text.startswith('▁') or word is None:
                    word = [text.lstrip('▁'), at, busy]
                    stream.append(word)
                else:
                    word[0], word[2] = word[0] + text, busy
        waits['streaming'] += seen(truth, [(moment, key, at) for text, at, moment in stream for key in keys(text)])
        score = lambda got: sum(i is None or j is None or said[i] != got[j] for i, j in base.align(said, got))
        errors['final'] += score(keys(' '.join(word.text for word in finals)))
        errors['streaming'] += score(keys(' '.join(text for text, *_ in stream)))
        errors['draft'] += score(keys(' '.join(word.text for word in drafts)))
        sizes += len(said)
    print(sizes, 'words;', ', '.join(f'{name} errors {100 * value / sizes:.1f} %' for name, value in errors.items()))
    for name, values in waits.items():
        known = np.array([value for value in values if value is not None])
        print(f'{name}: seen after the word, median {np.median(known):.2f} s, p90 {np.quantile(known, .9):.2f} s; {len(values) - len(known)} of {len(values)} not found')
    pairs = np.array([(a, b) for a, b in zip(waits['today'], waits['streaming']) if a is not None and b is not None])
    print(f'the same words: median {np.median(pairs[:, 0]):.2f} -> {np.median(pairs[:, 1]):.2f} s, p90 {np.quantile(pairs[:, 0], .9):.2f} -> {np.quantile(pairs[:, 1], .9):.2f} s')


def load(args):
    import psutil
    from diarization import OnlineDiarization
    from diarization_models import DiarizationModels
    from recognition import GigaVAD, load_recognizer
    from segment import Segmenter
    free = lambda: psutil.virtual_memory().available / 2 ** 30
    own, before, process = settings(args.parakeet), free(), psutil.Process()
    if args.gigaam:
        own.update(speech_model='gigaam', gigaam_text_assets=args.gigaam / 'gigaam-text', model_cache=args.gigaam / 'cache')
    vad, model = GigaVAD(own['gigaam_vad_assets'], own.get('vad_threads', 2)), load_recognizer(own)
    speakers = OnlineDiarization(DiarizationModels(own['diarization_models'], 2))
    model.decode(np.zeros(RATE, np.int16), 0)
    vad.probabilities(np.zeros(RATE, np.int16))
    one = free()
    second = args.nemotron and base.Nemotron(argparse.Namespace(models=args.nemotron, device=args.device, language='en'))
    if second:
        second.chunk(second.begin(), np.zeros((1, 128, second.before + second.size), np.float32))
    both = free()
    # Two people talk at once without a rest: harder than a real call.
    whole = [sound for _, sound, _ in spoken(args.work)]
    whole.sort(key=len)
    tracks = [np.resize(sound, args.seconds * RATE) for sound in whole[-2:]]
    jobs, waiting, delays, chunks, voices, stop = [], threading.Condition(), [], [], [], []
    begun = time.perf_counter()
    clock = lambda: time.perf_counter() - begun

    def recognize():
        while True:
            with waiting:
                waiting.wait_for(lambda: jobs or stop)
                if not jobs:
                    return
                # Ready phrases go first, as in the program.
                job = min(jobs, key=lambda item: (item[1].kind == 'draft', item[0]))
                jobs.remove(job)
            model.decode(job[1].samples, job[1].origin)
            if job[1].kind == 'final':
                delays.append(clock() - job[1].speech_end / RATE)

    def cut(track):
        def add(piece):
            with waiting:
                if piece.kind == 'draft':
                    if second:
                        return  # The streaming model writes the draft.
                    jobs[:] = [job for job in jobs if job[1].kind != 'draft' or job[2] != track]
                jobs.append((clock(), piece, track))
                waiting.notify()
        segment = Segmenter(vad, add)
        for start in range(0, len(tracks[track]), BLOCK):
            time.sleep(max(0, (start + BLOCK) / RATE - clock()))
            with lock:
                segment.push(tracks[track][start:start + BLOCK])

    def stream():
        mels, states = [second.mel(sound) for sound in tracks], [second.begin() for _ in tracks]
        for start in range(0, args.seconds * 100 - second.size, second.size):
            time.sleep(max(0, (start + second.size) / 100 - clock()))
            for mel, state in zip(mels, states):
                second.chunk(state, mel[:, :, start:start + second.before + second.size])
            chunks.append(clock() - (start + second.size) / 100)

    def tell():
        for start in range(0, len(tracks[1]), 2 * RATE):
            time.sleep(max(0, start / RATE + 2 - clock()))
            list(speakers.push(tracks[1][start:start + 2 * RATE]))
            voices.append(clock() - start / RATE - 2)

    lock = threading.Lock()  # One detector serves both tracks.
    worker = threading.Thread(target=recognize)
    others = [threading.Thread(target=cut, args=(track,)) for track in (0, 1)] + [threading.Thread(target=tell)]
    if second:
        others.append(threading.Thread(target=stream))
    psutil.cpu_percent()
    spent, least = sum(process.cpu_times()[:2]), free()
    for thread in (worker, *others):
        thread.start()
    while any(thread.is_alive() for thread in others):
        time.sleep(.5)
        least = min(least, free())
    system = psutil.cpu_percent()
    with waiting:
        stop.append(True)
        waiting.notify_all()
    worker.join()
    spent = sum(process.cpu_times()[:2]) - spent
    show = lambda values: f'median {np.median(values):.2f} s, p90 {np.quantile(values, .9):.2f} s, worst {max(values):.2f} s' if values else 'none'
    print(type(model).__name__ + ',', 'two models,' if second else 'one model,', args.device if second else 'NPU')
    print(f'   memory taken: program {before - one:.1f} GB, second model {one - both:.1f} GB; least free {least:.1f} GB; process {process.memory_info().private / 2 ** 30:.1f} GB')
    print(f'   cores busy: {spent / clock():.1f} by this, {system:.0f} % of the whole computer')
    print(f'   ready phrase after its end: {show(delays)} ({len(delays)})')
    print(f'   streaming draft after its chunk: {show(chunks)}; last quarter {show(chunks[-len(chunks) // 4:])}')
    print(f'   voices behind the sound: {show(voices)}')


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('command', choices=('words', 'load'))
    parser.add_argument('work', type=Path)
    parser.add_argument('--parakeet', type=Path, required=True)
    parser.add_argument('--nemotron', type=Path)
    parser.add_argument('--gigaam', type=Path, help='a folder of models with gigaam-text: it writes the text instead of Parakeet')
    parser.add_argument('--device', default='GPU')
    parser.add_argument('--tracks', type=int)
    parser.add_argument('--seconds', type=int, default=75)
    args = parser.parse_args()
    dict(words=words, load=load)[args.command](args)


if __name__ == '__main__':
    main()
