"""The same comparison on many hours of open speech, on a rented Colab card (#257). Open sets only, never the recordings of a person.

From WSL, where the `colab` command is set up:
    colab --auth adc new -s asr --gpu T4
    colab --auth adc upload -s asr two_models_colab.py /content/job.py
    colab --auth adc upload -s asr two_models.py /content/two_models.py
    colab --auth adc exec -s asr -f start.py       start.py: subprocess.Popen('nohup python -u /content/job.py > /content/job.log 2>&1 &', shell=True)
    colab --auth adc download -s asr /content/results.json results.json
    colab --auth adc stop -s asr                   the card costs units until it is stopped
"""

import gc, io, json, os, subprocess, sys, tarfile, time, traceback
os.chdir('/content'); sys.path.insert(0, '/content')
def sh(c): print('$', c, flush=True); subprocess.run(c, shell=True, check=True, stdout=subprocess.DEVNULL)
sh('pip -q install "nemo_toolkit[asr]" num2words soundfile hydra-core sentencepiece pyarrow huggingface_hub')
import numpy as np, soundfile as sf, torch, pyarrow.parquet as pq
from huggingface_hub import hf_hub_download
from two_models import keys, align
def load_ami():
    rows = []
    for n in range(4):
        t = pq.read_table(hf_hub_download('edinburghcstr/ami', f'ihm/test-0000{n}-of-00004.parquet', repo_type='dataset')).to_pylist()
        for r in t:
            s, rate = sf.read(io.BytesIO(r['audio']['bytes']), dtype='float32')
            if .3 < len(s) / rate <= 30 and keys(r['text']): rows.append(dict(id=r['audio_id'], text=r['text'], sound=s, group=r['meeting_id'], language='en'))
    return rows
def load_fleurs(folder='ru_ru', language='ru'):
    get = lambda f: hf_hub_download('google/fleurs', f'data/{folder}/{f}', repo_type='dataset')
    said = {p[1]: p[2] for p in (l.split('\t') for l in open(get('test.tsv'), encoding='utf-8'))}
    rows = []
    with tarfile.open(get('audio/test.tar.gz')) as pack:
        for item in pack:
            name = os.path.basename(item.name)
            if name in said:
                s, rate = sf.read(io.BytesIO(pack.extractfile(item).read()), dtype='float32')
                if len(s) / rate <= 30: rows.append(dict(id=name, text=said[name], sound=s, group=name, language=language))
    return rows
RESULTS = {}
def run(name, which, hear):
    rows, t = DATA[which], time.time(); out = hear(rows); spent = time.time() - t
    texts = [o[0] for o in out]; total, by = np.zeros(4, int), {}
    for r, x in zip(rows, texts):
        a, b = keys(r['text'], r['language']), keys(x, r['language']); p = align(a, b)
        one = np.array([len(a), sum(i is not None and j is not None and a[i] != b[j] for i, j in p), sum(j is None for _, j in p), sum(i is None for i, _ in p)])
        total += one; by[r['group']] = (np.array(by.get(r['group'], [0]*4)) + one).tolist()
    RESULTS[f'{name}/{which}'] = dict(words=int(total[0]), wer=100 * total[1:].sum() / total[0], changed=int(total[1]), lost=int(total[2]), added=int(total[3]), seconds=spent, groups=by, texts=texts, sure=[o[1] for o in out])
    print('RESULT', name, which, f"{100 * total[1:].sum() / total[0]:.2f} %", total.tolist(), round(spent), 's', flush=True)
    json.dump(dict(rows={k: [dict(id=r['id'], text=r['text'], group=r['group']) for r in v] for k, v in DATA.items()}, results=RESULTS), open('results.json', 'w'), ensure_ascii=False, default=float)
def nemo(name, path, sets, sure=False, **options):
    model = None
    try:
        import nemo.collections.asr as asr
        from omegaconf import OmegaConf, open_dict
        model = asr.models.ASRModel.from_pretrained(path).cuda().eval()
        if sure:
            cfg = model.cfg.decoding
            with open_dict(cfg): cfg.confidence_cfg = OmegaConf.create(dict(preserve_frame_confidence=True, preserve_token_confidence=True, preserve_word_confidence=True, exclude_blank=True, aggregation='min', method_cfg=dict(name='entropy', entropy_type='tsallis', alpha=.33, entropy_norm='lin')))
            model.change_decoding_strategy(cfg)
        def hear(rows):
            order = sorted(range(len(rows)), key=lambda i: len(rows[i]['sound'])); extra = dict(return_hypotheses=True) if sure else {}
            out = model.transcribe([rows[i]['sound'] for i in order], batch_size=4 if 'nemotron' in name else 16, verbose=False, **extra, **options)
            out = out[0] if isinstance(out, tuple) else out; back = [None] * len(rows)
            for i, o in zip(order, out):
                c = getattr(o, 'word_confidence', None); back[i] = (getattr(o, 'text', o), [float(x) for x in c] if c is not None else [])
            return back
        for which in sets: run(name, which, hear)
    except Exception: print('FAILED', name, traceback.format_exc()[-900:], flush=True)
    model = None; gc.collect(); torch.cuda.empty_cache()

def load_earnings():
    rows, seen = [], 0
    for n in range(5):
        name = hf_hub_download('hf-audio/open-asr-leaderboard', f'earnings22/test-0000{n}-of-00005.parquet', repo_type='dataset')
        for batch in pq.ParquetFile(name).iter_batches(64):
            for r in batch.to_pylist():
                seen += 1
                s, rate = sf.read(io.BytesIO(r['audio']['bytes']), dtype='float32')
                if s.ndim > 1: s = s.mean(1)
                if rate != 16000:
                    from math import gcd
                    from scipy.signal import resample_poly
                    s, rate = resample_poly(s, 16000 // gcd(rate, 16000), rate // gcd(rate, 16000)).astype('float32'), 16000
                if .3 < len(s) / rate <= 30 and keys(r['text']): rows.append(dict(id=r['id'], text=r['text'], sound=s, group=str(r['id']).split('/')[0], language='en'))
    print('earnings kept', len(rows), 'of', seen, flush=True)
    return rows[::2]
DATA = dict(ami=load_ami(), fleurs=load_fleurs(), earnings=load_earnings(), fleurs_en=load_fleurs('en_us', 'en'), fleurs_uk=load_fleurs('uk_ua', 'uk'))
for k, v in DATA.items(): print(k, len(v), round(sum(len(r['sound']) for r in v) / 960000), 'minutes, groups', len({r['group'] for r in v}), flush=True)
sh('test -d /content/GigaAM || git clone -q --depth 1 https://github.com/salute-developers/GigaAM /content/GigaAM')
sys.path.insert(0, '/content/GigaAM')
def giga(name, model_name, sets, **options):
    model = None
    try:
        import gigaam
        model = gigaam.load_model(model_name)
        def hear(rows):
            order, back = sorted(range(len(rows)), key=lambda i: len(rows[i]['sound'])), [None] * len(rows)
            for at in range(0, len(order), 8):
                part = order[at:at + 8]; sizes = torch.tensor([len(rows[i]['sound']) for i in part])
                wave = torch.zeros(len(part), int(sizes.max()))
                for k, i in enumerate(part): wave[k, :sizes[k]] = torch.from_numpy(rows[i]['sound'])
                with torch.inference_mode():
                    encoded, lengths = model.forward(wave.cuda(), sizes.cuda(), **options)
                    for i, text in zip(part, model.decode(encoded, lengths)['e2e']): back[i] = (text, [])
            return back
        for which in sets: run(name, which, hear)
    except Exception: print('FAILED', name, traceback.format_exc()[-900:], flush=True)
    model = None; gc.collect(); torch.cuda.empty_cache()
every = list(DATA)
giga('gigaam-v4', 'v4_rnnt', every)
giga('gigaam-v4-stream160', 'v4_rnnt', every, future_context_ms=160)
giga('gigaam-v4-stream640', 'v4_rnnt', every, future_context_ms=640)
nemo('parakeet-v3', 'nvidia/parakeet-tdt-0.6b-v3', ['earnings', 'fleurs_en', 'fleurs_uk'])
nemo('nemotron-en', 'nvidia/nemotron-speech-streaming-en-0.6b', ['ami', 'earnings', 'fleurs_en'])
nemo('parakeet-v2-en', 'nvidia/parakeet-tdt-0.6b-v2', ['earnings', 'fleurs_en'])
giga('gigaam-multi-v2', 'multilingual_v2_rnnt', every)
nemo('nemotron-3.5', 'nvidia/nemotron-3.5-asr-streaming-0.6b', ['earnings', 'fleurs_en'], target_lang='en-US')
print('ALL DONE', flush=True)
