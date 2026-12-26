"""Several recognition models on the same live speech (#257). Local only.

    prepare <work> --ami part.parquet ... [--russian part.parquet]   the pieces, once (needs pyarrow)
    hear <work> <name> --engine parakeet|onnx|nemotron --models folder [--device D] [--stream] [--language en] [--onnx-type T]
    report <work> <name> ...          errors against people's words; the first name is what the others are compared with
    doubt <work> <name> <second>      how well doubts of the first one and disagreement with the second find errors
    merge <work> <name> <second>      in a dispute the surer model wins: are there fewer errors

The engine `onnx` needs the package onnx-asr. <work> keeps texts, so it must stay out of git.
"""

import argparse
import io
import json
from pathlib import Path
import re
import sys
import time

import numpy as np

ROOT = Path(__file__).resolve().parent.parent
sys.path[:0] = [str(ROOT / 'core'), str(ROOT / 'scripts')]
RATE = 16_000
FILLERS = set('um uh uhm hmm hm mm mhm mmhmm uhhuh hmmhmm er erm ah eh э эм ээ мм гм хм м ммм эээ'.split())
SAME = dict(ok='okay', gonna='going to', wanna='want to', gotta='got to', kinda='kind of', alright='all right', cause='because',
            cuz='because', yep='yeah', yup='yeah', mr='mister', dr='doctor', vs='versus', ё='е')


def keys(text, language='en'):
    """Words as people compare them: no case, no marks, no fillers, numbers in words."""
    from num2words import num2words
    text = re.sub(r'\b(?:[A-Za-z]\.\s*){2,}', lambda m: re.sub(r'[.\s]', '', m[0]) + ' ', text)
    text = text.casefold().replace('ё', 'е').replace('’', "'").replace('%', ' percent ' if language == 'en' else ' процентов ')
    text = re.sub(r"(?<=\w)['\-](?=\w)", lambda m: '' if m[0] == "'" else ' ', text)
    text = re.sub(r'(?<=\d),(?=\d{3})', '', text)
    text = re.sub(r'\d+(?:\.\d+)?', lambda m: f' {num2words(float(m[0]) if "." in m[0] else int(m[0]), lang=language)} ', text)
    out = []
    for word in re.findall(r'\w+', text.replace('-', ' ')):
        if word not in FILLERS and word != 'and' * (language == 'number'):
            out += SAME.get(word, word).split()
    # Letters said one by one: t v -> tv.
    joined, run = [], []
    for word in out + ['']:
        if len(word) == 1 and word not in 'ai' and language == 'en':
            run.append(word)
            continue
        if run:
            joined.append(''.join(run))
            run = []
        if word:
            joined.append(word)
    return joined


def wave(raw):
    import wave as plain
    try:
        with plain.open(io.BytesIO(raw)) as file:
            rate, channels, data = file.getframerate(), file.getnchannels(), np.frombuffer(file.readframes(file.getnframes()), np.int16)
    except plain.Error:  # 32-bit float, the standard library does not read it.
        place = raw.index(b'data')
        rate, channels = int.from_bytes(raw[24:28], 'little'), int.from_bytes(raw[22:24], 'little')
        data = np.frombuffer(raw[place + 8:place + 8 + (len(raw) - place - 8) // 4 * 4], np.float32)
        data = (np.clip(data, -1, 1) * 32767).astype(np.int16)
    assert rate == RATE and channels == 1, (rate, channels)
    return data


def prepare(args):
    import pyarrow.parquet as pq
    rows, sounds = [], []
    quiet = np.random.default_rng(1)
    hush = lambda size: quiet.integers(-8, 9, size, np.int16)
    for path in args.ami:
        table = pq.read_table(path)
        head = table.drop(['audio']).to_pydict()
        for meeting in sorted(set(head['meeting_id'])):
            mine = [i for i, name in enumerate(head['meeting_id']) if name == meeting]
            begin = min(head['begin_time'][i] for i in mine) + args.skip
            mine = [i for i in mine if begin <= head['begin_time'][i] and head['end_time'][i] <= begin + args.window]
            for speaker in sorted({head['speaker_id'][i] for i in mine}):
                now = None
                for i in sorted((i for i in mine if head['speaker_id'][i] == speaker), key=lambda i: head['begin_time'][i]):
                    start, sound = head['begin_time'][i], wave(table['audio'][i].as_py()['bytes'])
                    gap = start - now['end'] if now else 9
                    # Short pauses do not cut a phrase in the program either.
                    if now and gap < .5 and now['seconds'] + gap + len(sound) / RATE < 14:
                        sounds[-1] = np.concatenate((sounds[-1], hush(max(0, int(gap * RATE))), sound))
                        now.update(text=now['text'] + ' ' + head['text'][i])
                    else:
                        now = dict(set='en', track=f'{meeting}-{speaker}', start=start, text=head['text'][i])
                        rows.append(now)
                        sounds.append(sound)
                    now.update(seconds=len(sounds[-1]) / RATE, end=start + len(sound) / RATE)
    if args.fleurs:
        import tarfile
        texts = {parts[1]: parts[2] for parts in (line.split('\t') for line in (args.fleurs / 'test.tsv').read_text(encoding='utf-8').splitlines())}
        with tarfile.open(args.fleurs / 'test.tar.gz') as pack:
            taken = 0
            for item in pack:
                text = texts.get(Path(item.name).name)
                if not text or taken == args.fleurs_count:
                    continue
                sound = wave(pack.extractfile(item).read())
                if len(sound) <= 15 * RATE:
                    rows.append(dict(set='ru', track=f'ru-{taken}', start=0, end=0, text=text, seconds=len(sound) / RATE))
                    sounds.append(sound)
                    taken += 1
    if args.calls:
        # Nobody has written these down: only the difference between the models is seen.
        import compare_asr
        for n, (_, key, sound) in enumerate(compare_asr.called(args.calls, args.minutes)):
            if len(sound) <= 15 * RATE:
                rows.append(dict(set='my', track=f'my-{n}', start=0, end=0, text='', key=key, seconds=len(sound) / RATE))
                sounds.append(sound)
    if args.russian:
        table = pq.read_table(args.russian)
        text = next(name for name in ('transcription', 'text', 'sentence') if name in table.schema.names)
        for i in range(table.num_rows):
            sound = wave(table['audio'][i].as_py()['bytes'])
            if len(sound) <= 15 * RATE:
                rows.append(dict(set='ru', track=f'ru-{i // 5}', start=0, end=0, text=table[text][i].as_py(), seconds=len(sound) / RATE))
                sounds.append(sound)
    for row in rows:
        row['words'] = len(keys(row['text'], row['set']))
    kept = [i for i, row in enumerate(rows) if (row['words'] or row['set'] == 'my') and row['seconds'] <= 15]
    args.work.mkdir(exist_ok=True)
    np.savez(args.work / 'sound.npz', **{str(n): sounds[i] for n, i in enumerate(kept)})
    rows = [rows[i] for i in kept]
    (args.work / 'rows.json').write_text(json.dumps(rows, ensure_ascii=False), encoding='utf-8')
    for name in ('en', 'ru', 'my'):
        mine = [row for row in rows if row['set'] == name]
        print(name, len(mine), 'pieces', sum(row['words'] for row in mine), 'words', round(sum(row['seconds'] for row in mine) / 60, 1),
              'minutes', len({row['track'] for row in mine}), 'tracks')


def certainty(scores, token):
    """The share of the chosen piece, and 1 minus the Tsallis entropy with 1/3 scaled to 0..1: what NVIDIA advises."""
    share = np.exp(scores.astype(np.float64) - float(scores[token]))
    share /= share.sum()
    return share[token], 1 - ((share ** (1 / 3)).sum() - 1) / (len(share) ** (2 / 3) - 1)


class Parakeet:
    def __init__(self, args):
        from recognition import Parakeet as Real
        from settings import load_settings, personal_settings
        settings = load_settings(ROOT / 'settings.json', personal_settings())
        settings.update(encoder=args.models / 'parakeet/encoder-int8.xml', parakeet_assets=args.models / 'parakeet',
                        model_cache=args.models / 'cache', encoder_device=args.device)
        self.model = model = Real(settings)
        joint, sure, make = model.joint, [], Real.word
        self.sure = sure

        class Watching:
            def infer(self, inputs):
                joint.infer(inputs)
                scores = joint.get_tensor('outputs').data.reshape(-1)[:len(model.vocab)]
                token = int(scores.argmax())
                if token != model.blank:
                    sure.append(certainty(scores, token))

            def get_tensor(self, name):
                return joint.get_tensor(name)

        model.joint = Watching()
        self.sizes = []
        model.word = lambda group: self.sizes.append(len(group)) or make(group)

    def hear(self, sound):
        self.sure.clear()
        self.sizes.clear()
        words = self.model.decode(sound, 0)
        marks, place = [], 0
        if len(words) == len(self.sizes) and sum(self.sizes) == len(self.sure):
            for size in self.sizes:
                marks.append([min(pair[k] for pair in self.sure[place:place + size]) for k in (0, 1)])
                place += size
        return [(word.text, word.start / RATE) for word in words], marks


class Onnx:
    def __init__(self, args):
        import onnx_asr
        import onnxruntime as ort
        options = ort.SessionOptions()
        options.intra_op_num_threads = 6
        self.model = onnx_asr.load_model(args.onnx_type, args.models, quantization='int8', sess_options=options,
                                         providers=['CPUExecutionProvider'])

    def hear(self, sound):
        return [(word, 0) for word in self.model.recognize(sound.astype(np.float32) / 32768, sample_rate=RATE).split()], []


class Nemotron:
    def __init__(self, args):
        import openvino as ov
        folder = args.models
        self.meta = meta = json.loads((folder / 'metadata.json').read_text(encoding='utf-8'))
        self.vocab = {int(k): v for k, v in json.loads((folder / 'nemotron_vocab.json').read_text(encoding='utf-8')).items()}
        self.tags, self.blank = set(meta.get('lang_tag_token_ids', [])), meta['blank_idx']
        core, few = ov.Core(), dict(INFERENCE_NUM_THREADS=4)
        make = lambda name, device, options: core.compile_model(folder / f'nemotron_{name}.xml', device, options).create_infer_request()
        self.pre = make('preprocessor', 'CPU', few)
        self.encoder = make('encoder', args.device, few if args.device == 'CPU' else dict(CACHE_DIR=str(folder / 'cache')))
        self.predictor, self.joint = make('decoder', 'CPU', few), make('joint', 'CPU', few)
        self.inputs = {item.any_name for item in self.encoder.model_inputs}
        languages = meta.get('prompt_dictionary', {})
        self.prompt = np.array([languages.get(args.language, 101)], np.int32)
        self.size, self.before = meta['chunk_mel_frames'], meta['pre_encode_cache']
        self.times = []

    def predict(self, token, h, c):
        self.predictor.infer(dict(token=np.array([[token]], np.int32), token_length=np.array([1], np.int32), h_in=h, c_in=c))
        return [self.predictor.get_tensor(name).data.copy() for name in ('decoder_out', 'h_out', 'c_out')]

    def begin(self):
        zero = np.zeros((2, 1, 640), np.float32)
        return dict(channel=np.zeros(self.meta['cache_channel_shape'], np.float32), time=np.zeros(self.meta['cache_time_shape'], np.float32),
                    length=np.array([0], np.int32), said=self.predict(self.blank, zero, zero), frame=0)

    def chunk(self, state, mel):
        started = time.perf_counter()
        feed = dict(mel=np.ascontiguousarray(mel), mel_length=np.array([mel.shape[2]], np.int32), cache_channel=state['channel'],
                    cache_time=state['time'], cache_len=state['length'], prompt_id=self.prompt)
        self.encoder.infer({name: value for name, value in feed.items() if name in self.inputs})
        encoded = self.encoder.get_tensor('encoded').data.copy()
        state['channel'], state['time'], state['length'] = (self.encoder.get_tensor(name).data.copy()
                                                            for name in ('cache_channel_out', 'cache_time_out', 'cache_len_out'))
        found = []
        for frame in range(int(self.encoder.get_tensor('encoded_length').data[0])):
            for _ in range(10):
                self.joint.infer(dict(encoder=np.ascontiguousarray(encoded[:, :, frame:frame + 1]), decoder=state['said'][0]))
                scores = self.joint.get_tensor('logits').data.reshape(-1)
                token = int(scores.argmax())
                if token == self.blank:
                    break
                state['said'] = self.predict(token, *state['said'][1:])
                piece = self.vocab[token]
                if token not in self.tags and not re.fullmatch(r'<.*>', piece):
                    found.append((piece, (state['frame'] + frame) * .08, certainty(scores, token)))
        state['frame'] += encoded.shape[2]
        self.times.append(time.perf_counter() - started)
        return found

    def mel(self, sound):
        hop, size = 160, self.size * 160
        length = -(-(len(sound) + 4800) // size) * size
        audio = np.pad(sound.astype(np.float32) / 32768, (0, length - len(sound)))[None]
        self.pre.infer(dict(audio=audio, audio_length=np.array([length], np.int32)))
        mel = self.pre.get_tensor('mel').data.copy()[:, :, :length // hop]
        return np.concatenate([np.zeros((1, mel.shape[1], self.before), np.float32), mel], 2)

    def hear(self, sound):
        mel, state, pieces = self.mel(sound), self.begin(), []
        for start in range(0, mel.shape[2] - self.before, self.size):
            pieces += self.chunk(state, mel[:, :, start:start + self.before + self.size])
        words = []
        for piece, at, sure in pieces:
            if piece.startswith('▁') or not words:
                words.append([piece.lstrip('▁'), at, list(sure)])
            else:
                words[-1][0] += piece
                words[-1][2] = [min(pair) for pair in zip(words[-1][2], sure)]
        words = [word for word in words if word[0]]
        return [(word, at) for word, at, _ in words], [sure for *_, sure in words]


def memory():
    import psutil
    mine = psutil.Process().memory_info()
    return mine.private / 2 ** 30, psutil.virtual_memory().available / 2 ** 30


def hear(args):
    rows = json.loads((args.work / 'rows.json').read_text(encoding='utf-8'))
    sound = np.load(args.work / 'sound.npz')
    before = memory()
    started = time.perf_counter()
    engine = dict(parakeet=Parakeet, onnx=Onnx, nemotron=Nemotron)[args.engine](args)
    loaded = time.perf_counter() - started
    done, spent, heard = [], 0.0, 0.0
    if args.stream:
        jobs = {}
        for n, row in enumerate(rows):
            jobs.setdefault((row['set'], row['track']), []).append(n)
    else:
        jobs = {(row['set'], row['track'], n): [n] for n, row in enumerate(rows)}
    for job, members in jobs.items():
        if args.only and job[0] != args.only:
            continue
        parts = []
        for n in members:
            if parts:
                gap = min(1.5, max(.5, rows[n]['start'] - rows[n - 1]['end']))
                parts.append(np.random.default_rng(n).integers(-8, 9, int(gap * RATE), np.int16))
            parts.append(sound[str(n)])
        whole = np.concatenate(parts)
        begun = time.perf_counter()
        words, marks = engine.hear(whole)
        took = time.perf_counter() - begun
        spent, heard = spent + took, heard + len(whole) / RATE
        done.append(dict(set=job[0], track=job[1], members=members, seconds=len(whole) / RATE, took=took, words=words, marks=marks))
    after = memory()
    times = [1000 * value for value in getattr(engine, 'times', [])]
    line = dict(name=args.name, device=args.device, load_s=round(loaded, 1), realtime=round(heard / spent, 1),
                process_gb=round(after[0] - before[0], 2), system_gb=round(before[1] - after[1], 2), free_gb=round(after[1], 1),
                chunk_ms=[round(float(np.quantile(times, q))) for q in (.5, .9, .99)] if times else None)
    (args.work / f'heard-{args.name}.json').write_text(json.dumps(dict(about=line, rows=done), ensure_ascii=False, default=float), encoding='utf-8')
    print(line)


def align(a, b):
    """Pairs of places (i or None, j or None), the fewest changes."""
    cost = np.zeros((len(a) + 1, len(b) + 1), np.int32)
    cost[:, 0], cost[0] = np.arange(len(a) + 1), np.arange(len(b) + 1)
    for i in range(1, len(a) + 1):
        above, row = cost[i - 1].tolist(), [i]
        for j in range(1, len(b) + 1):
            row.append(min(above[j - 1] + (a[i - 1] != b[j - 1]), above[j] + 1, row[-1] + 1))
        cost[i] = row
    pairs, i, j = [], len(a), len(b)
    while i or j:
        if i and j and cost[i, j] == cost[i - 1, j - 1] + (a[i - 1] != b[j - 1]):
            i, j = i - 1, j - 1
            pairs.append((i, j))
        elif i and cost[i, j] == cost[i - 1, j] + 1:
            i -= 1
            pairs.append((i, None))
        else:
            j -= 1
            pairs.append((None, j))
    return pairs[::-1]


def load(args, name):
    rows = json.loads((args.work / 'rows.json').read_text(encoding='utf-8'))
    data = json.loads((args.work / f'heard-{name}.json').read_text(encoding='utf-8'))
    return rows, data['about'], data['rows']


def tracks(args, name, language):
    """For every track: words, changed, lost, added, silent pieces."""
    rows, _, done = load(args, name)
    result = {}
    for item in done:
        if item['set'] != language:
            continue
        said = [key for n in item['members'] for key in keys(rows[n]['text'], language)]
        got = [key for word, _ in item['words'] for key in keys(word, language)]
        # Joined at once: letters and numbers may be spread over several words.
        got = keys(' '.join(word for word, _ in item['words']), language)
        pairs = align(said, got)
        counts = np.array([len(said), sum(i is not None and j is not None and said[i] != got[j] for i, j in pairs),
                           sum(j is None for _, j in pairs), sum(i is None for i, _ in pairs), not got])
        result[item['track']] = result.get(item['track'], 0) + counts
    return result


def report(args):
    draw = np.random.default_rng(0)
    for language in ('en', 'ru'):
        first = tracks(args, args.names[0], language)
        for name in args.names:
            mine = tracks(args, name, language)
            if not mine:
                continue
            total = sum(mine.values())
            line = f'{language} {name:22} {100 * total[1:4].sum() / total[0]:5.1f} %  changed {total[1]}, lost {total[2]}, added {total[3]} of {total[0]}, silent {total[4]}'
            if name != args.names[0] and mine.keys() == first.keys():
                a, b = (np.array([side[key] for key in mine]) for side in (first, mine))
                picks = draw.integers(0, len(a), (4000, len(a)))
                spread = 100 * (b[picks, 1:4].sum((1, 2)) / b[picks, 0].sum(1) - a[picks, 1:4].sum((1, 2)) / a[picks, 0].sum(1))
                line += f'   difference {np.quantile(spread, .025):+.1f}..{np.quantile(spread, .975):+.1f}'
            print(line)


def rank(values):
    """The place of each value among its own: models are sure in different ways."""
    order = np.argsort(np.argsort(values, kind='stable'), kind='stable')
    return order / max(1, len(values) - 1)


def paired(args, language):
    """Every track once: what people wrote, and the words of both models with how sure they were (two measures)."""
    first, second = args.names[:2]
    rows, _, one = load(args, first)
    sides = []
    for done in (one, load(args, second)[2]):
        side = {}
        for item in done:
            if item['set'] == language:
                marks = item['marks'] or [[.5, .5]] * len(item['words'])
                side.setdefault(item['track'], []).extend(
                    (key, *mark) for (word, _), mark in zip(item['words'], marks) for key in keys(word, language))
        sides.append(side)
    said = {}
    for row in rows:
        if row['set'] == language:
            said.setdefault(row['track'], []).extend(keys(row['text'], language))
    names = [name for name in said if name in sides[0] and name in sides[1]]
    for side in sides:
        flat = [word for name in names for word in side[name]]
        if not flat:
            return []
        places = [rank(np.array([word[k] for word in flat])) for k in (1, 2)]
        at = 0
        for name in names:
            side[name] = [(word[0], places[0][at + n], places[1][at + n]) for n, word in enumerate(side[name])]
            at += len(side[name])
    return [(name, said[name], sides[0][name], sides[1][name]) for name in names]


def doubt(args):
    first, second = args.names
    for language in ('en', 'ru'):
        table, lost = [], 0  # wrong, sure by share, sure by entropy, differs, the other is sure in the same word
        for _, said, mine, other in paired(args, language):
            words = [word[0] for word in mine]
            pairs = align(said, words)
            right = {j for i, j in pairs if i is not None and j is not None and said[i] == words[j]}
            lost += sum(j is None for _, j in pairs)
            twin = {j: other[i] for i, j in align([word[0] for word in other], words) if i is not None and j is not None}
            for j, word in enumerate(mine):
                match = twin.get(j)
                same = match is not None and match[0] == word[0]
                table.append((j not in right, word[1], word[2], not same, match[2] if match else 0))
        if not table:
            continue
        table = np.array(table, float)
        wrong, differs = table[:, 0] > 0, table[:, 3] > 0
        print(f'{language}: {len(table)} words of {first}, {wrong.sum()} wrong; {lost} lost words have nothing to mark')

        def show(name, marked):
            hit = (marked & wrong).sum()
            print(f'   {name:46} marks {100 * marked.mean():4.1f} %, right {100 * hit / max(1, marked.sum()):3.0f} %, finds {100 * hit / wrong.sum():3.0f} % of wrong words')
        show(f'differs from {second}', differs)
        for column, name in ((1, 'own share'), (2, 'own entropy'), (4, f'entropy of {second}')):
            for part in (.05, .15):
                show(f'{name}, lowest {100 * part:.0f} %', table[:, column] < np.quantile(table[:, column], part))
        for limit in (.2, .35, .5):
            show(f'differs and own entropy in the lowest {100 * limit:.0f} %', differs & (table[:, 2] < limit))
        show('differs, and the other is surer', differs & (table[:, 4] > table[:, 2]))
        show('differs, or own entropy in the lowest 5 %', differs | (table[:, 2] < .05))


def merge(args):
    """In a dispute the surer model wins. The threshold is chosen on half of the talks and checked on the other half."""
    def joined(mine, other, edge):
        out, block = [], []

        def settle():
            if block:
                own = [mine[j] for _, j in block if j is not None]
                strange = [other[i] for i, _ in block if i is not None]
                sure = lambda words: min((word[2] for word in words), default=.3)
                out.extend(word[0] for word in (strange if sure(strange) > sure(own) + edge else own))
                block.clear()
        for i, j in align([word[0] for word in other], [word[0] for word in mine]):
            if i is not None and j is not None and other[i][0] == mine[j][0]:
                settle()
                out.append(mine[j][0])
            else:
                block.append((i, j))
        settle()
        return out

    def wrong(said, got):
        return sum(i is None or j is None or said[i] != got[j] for i, j in align(said, got))
    for language in ('en', 'ru'):
        talks = paired(args, language)
        if not talks:
            continue
        edges = np.arange(-.6, 1.01, .1)
        counts = np.array([[wrong(said, joined(mine, other, edge)) for edge in edges] for _, said, mine, other in talks])
        sizes = np.array([len(said) for _, said, *_ in talks])
        plain = np.array([[wrong(said, [word[0] for word in side]) for side in (mine, other)] for _, said, mine, other in talks])
        total, dice = [], np.random.default_rng(3)
        for _ in range(200):
            half = dice.permutation(len(talks)) < len(talks) // 2
            best = counts[half].sum(0).argmin()
            total.append([100 * counts[~half, best].sum() / sizes[~half].sum(), *(100 * plain[~half].sum(0) / sizes[~half].sum())])
        mean = np.mean(total, 0)
        print(f'{language}: merged {mean[0]:.1f} %, {args.names[0]} {mean[1]:.1f} %, {args.names[1]} {mean[2]:.1f} % (halves that did not choose the threshold)')


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('command', choices=('prepare', 'hear', 'report', 'doubt', 'merge'))
    parser.add_argument('work', type=Path)
    parser.add_argument('names', nargs='*')
    parser.add_argument('--ami', nargs='*', type=Path, default=[])
    parser.add_argument('--russian', type=Path)
    parser.add_argument('--fleurs', type=Path)
    parser.add_argument('--fleurs-count', type=int, default=180)
    parser.add_argument('--calls', type=Path)
    parser.add_argument('--minutes', type=float, default=10)
    parser.add_argument('--skip', type=float, default=300)
    parser.add_argument('--window', type=float, default=240)
    parser.add_argument('--engine')
    parser.add_argument('--models', type=Path)
    parser.add_argument('--device', default='NPU')
    parser.add_argument('--stream', action='store_true')
    parser.add_argument('--language', default='auto')
    parser.add_argument('--onnx-type')
    parser.add_argument('--only')
    args = parser.parse_args()
    args.name = args.names[0] if args.names else None
    dict(prepare=prepare, hear=hear, report=report, doubt=doubt, merge=merge)[args.command](args)


if __name__ == '__main__':
    main()
