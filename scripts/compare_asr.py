"""Two versions of a recognition model on the same pieces of sound. Local only, prints numbers and never words.

    python -B scripts/compare_asr.py speak <work>                         invented talks said by the voices of Windows
    python -B scripts/compare_asr.py hear <work> old [--models folder]    recognize with the models of this folder
    python -B scripts/compare_asr.py hear <work> new --models folder --calls folder [--minutes 10]
    python -B scripts/compare_asr.py report <work> old new

`speak` knows what was said, so the report shows errors there. For calls (`--calls`) nobody has written the words down:
the report shows only how far the two versions differ. <work> keeps texts, so it must stay out of git.
"""

import argparse
import json
from pathlib import Path
import re
import statistics
import subprocess
import sys
import time
import wave

import numpy as np

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / 'core'))
RATE = 16_000
LONGEST = 15 * RATE
VOICES = dict(ru='Microsoft Irina Desktop', en='Microsoft Zira Desktop')
NOISE_DB = 10  # Speech above the noise.


def keys(text):
    return re.findall(r'\w+', text.casefold().replace('ё', 'е'))


def sentences():
    for talk in sorted((ROOT / 'scripts' / 'minutes_talks').glob('*.txt')):
        for line in talk.read_text(encoding='utf-8').splitlines():
            if line.count('|') >= 2 and not line.startswith('#'):
                yield 'ru', line.split('|', 2)[2]
    for path in sorted(ROOT.glob('overlay/*/texts/en.json')):
        for value in json.loads(path.read_text(encoding='utf-8')).values():
            for line in value if isinstance(value, list) else [value]:
                if isinstance(line, str) and re.fullmatch(r"[A-Z][\w ,.’'?!-]+[.?!]", line):
                    yield 'en', line


def speak(work):
    folder = work / 'spoken'
    folder.mkdir(parents=True, exist_ok=True)
    rows = []
    for language, text in dict.fromkeys(sentences()):
        # Digits are written in several ways, and the comparison is about words.
        if not re.search(r'\d', text) and 4 <= len(keys(text)) <= 32:
            rows.append(dict(name=f'{language}-{len(rows):03}', language=language, text=text))
    (folder / 'rows.json').write_text(json.dumps(rows, ensure_ascii=False), encoding='utf-8')
    script = f'''
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Speech
$format = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo 16000, 'Sixteen', 'Mono'
$voice = New-Object System.Speech.Synthesis.SpeechSynthesizer
foreach ($row in (Get-Content -Raw -Encoding UTF8 '{folder}/rows.json' | ConvertFrom-Json)) {{
    if ($row.language -eq 'ru') {{ $voice.SelectVoice('{VOICES['ru']}') }} else {{ $voice.SelectVoice('{VOICES['en']}') }}
    $voice.SetOutputToWaveFile("{folder}/$($row.name).wav", $format)
    $voice.Speak($row.text)
}}
$voice.Dispose()'''
    path = work / 'speak.ps1'
    path.write_text(script, encoding='utf-8-sig')
    subprocess.run(['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', str(path)], check=True)
    print('sentences', {name: sum(row['language'] == name for row in rows) for name in VOICES})


def samples(path, start=0, end=None):
    with wave.open(str(path), 'rb') as file:
        if (file.getframerate(), file.getnchannels(), file.getsampwidth()) != (RATE, 1, 2):
            raise ValueError('16 kHz mono expected')
        start = max(0, start)
        file.setpos(min(start, file.getnframes()))
        return np.frombuffer(file.readframes((file.getnframes() if end is None else end) - start), np.int16)


def noisy(sound, seed):
    level = np.sqrt(np.mean(sound.astype(np.float64) ** 2)) / 10 ** (NOISE_DB / 20)
    noise = np.random.default_rng(seed).normal(0, level, len(sound))
    return np.clip(sound + noise, -32768, 32767).astype(np.int16)


def spoken(work):
    path = work / 'spoken' / 'rows.json'
    if path.exists():
        for number, row in enumerate(json.loads(path.read_text(encoding='utf-8'))):
            sound = samples(work / 'spoken' / f"{row['name']}.wav")[:LONGEST]
            yield row['language'], row['name'], sound
            if number % 3 == 0:
                yield f"{row['language']} noise", row['name'], noisy(sound, number)


def called(folder, minutes):
    """The pieces the program itself has found in calls."""
    for call in sorted(folder.iterdir()):
        if not (call / 'mic.wav').exists() or not (call / 'session.json').exists():
            continue
        for row in json.loads((call / 'session.json').read_text(encoding='utf-8'))['utterances']:
            if row['end'] is None or row['start'] > minutes * 60 or row['end'] - row['start'] < 0.3:
                continue
            start = int((row['start'] - 0.2) * RATE)
            end = min(int((row['end'] + 0.2) * RATE), max(0, start) + LONGEST)
            yield 'calls', f"{call.name}-{row['track']}-{row['start']}", samples(call / f"{row['track']}.wav", start, end)


def hear(work, name, models, calls, minutes, device):
    from recognition import Parakeet
    from settings import load_settings, personal_settings

    settings = load_settings(ROOT / 'settings.json', personal_settings())
    if models:
        settings.update(encoder=models / 'parakeet/encoder-int8.xml', parakeet_assets=models / 'parakeet',
                        model_cache=models / 'cache')
    settings['encoder_device'] = device
    started = time.perf_counter()
    model = Parakeet(settings)
    result = dict(device=model.device, load_s=time.perf_counter() - started, rows=[])
    pieces = [*spoken(work), *(called(calls, minutes) if calls else ())]
    for kind, key, sound in pieces:
        started = time.perf_counter()
        encoded = model.encode(sound)
        middle = time.perf_counter()
        words = model.decode(sound, 0, encoded=encoded)
        result['rows'].append(dict(kind=kind, key=key, seconds=len(sound) / RATE, encode=middle - started,
                                   decode=time.perf_counter() - middle, words=[word.text for word in words],
                                   starts=[word.start / RATE for word in words]))
    (work / f'heard-{name}.json').write_text(json.dumps(result, ensure_ascii=False), encoding='utf-8')
    print(name, result['device'], f"load {result['load_s']:.1f} s", 'pieces', len(pieces))


def distance(a, b):
    """Changed, lost and added words between two lists."""
    row = [(j, 0, 0, j) for j in range(len(b) + 1)]  # total, changed, lost, added
    for i, left in enumerate(a, 1):
        previous, row = row, [(i, 0, i, 0)]
        for j, right in enumerate(b, 1):
            if left == right:
                row.append(previous[j - 1])
                continue
            total, changed, lost, added = min(previous[j - 1], previous[j], row[j - 1], key=lambda item: item[0])
            if total == previous[j - 1][0]:
                total, changed, lost, added = previous[j - 1]
                row.append((total + 1, changed + 1, lost, added))
            elif total == previous[j][0]:
                row.append((total + 1, changed, lost + 1, added))
            else:
                row.append((total + 1, changed, lost, added + 1))
    return row[-1]


def share(pairs):
    pairs = list(pairs)
    parts = [distance(a, b) for a, b in pairs]
    size = max(1, sum(len(a) for a, _ in pairs))
    total, changed, lost, added = (sum(part[i] for part in parts) for i in range(4))
    return f'{100 * total / size:5.1f} %  (changed {changed}, lost {lost}, added {added} of {size})'


def report(work, names):
    heard = {name: json.loads((work / f'heard-{name}.json').read_text(encoding='utf-8')) for name in names}
    path = work / 'spoken' / 'rows.json'
    said = {row['name']: keys(row['text']) for row in json.loads(path.read_text(encoding='utf-8'))} if path.exists() else {}
    tables = {name: {(row['kind'], row['key']): row for row in data['rows']} for name, data in heard.items()}
    common = [key for key in tables[names[0]] if all(key in table for table in tables.values())]
    kinds = list(dict.fromkeys(kind for kind, _ in common))
    for name, data in heard.items():
        rows = [tables[name][key] for key in common]
        each = {part: [row[part] * 1000 for row in rows] for part in ('encode', 'decode')}
        print(f"{name}: {data['device']}, load {data['load_s']:.1f} s, " + ', '.join(
            f'{part} median {statistics.median(values):.0f} ms, p90 {statistics.quantiles(values, n=10)[8]:.0f} ms'
            for part, values in each.items()))
        for kind in kinds:
            chosen = [key for key in common if key[0] == kind]
            texts = {key: keys(' '.join(tables[name][key]['words'])) for key in chosen}
            line = f"  {kind:9} words {sum(map(len, texts.values())):6}, silent pieces {sum(not text for text in texts.values()):4}"
            if kind != 'calls':
                line += ', errors ' + share((said[key[1]], texts[key]) for key in chosen)
            print(line)
    if len(names) == 2:
        for kind in kinds:
            chosen = [key for key in common if key[0] == kind]
            pairs = [[keys(' '.join(tables[name][key]['words'])) for name in names] for key in chosen]
            same = sum(a == b for a, b in pairs)
            moved = [abs(x - y) for key in chosen
                     if tables[names[0]][key]['words'] == tables[names[1]][key]['words']
                     for x, y in zip(*(tables[name][key]['starts'] for name in names))]
            print(f'difference, {kind:9} {share(pairs)}, same pieces {same} of {len(pairs)}, '
                  f'words moved over 0.16 s: {sum(value > 0.161 for value in moved)} of {len(moved)}')


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('mode', choices=('speak', 'hear', 'report'))
    parser.add_argument('work', type=Path)
    parser.add_argument('names', nargs='*')
    parser.add_argument('--models', type=Path, help='the folder with parakeet/ inside, the installed one by default')
    parser.add_argument('--calls', type=Path, help='a folder with recordings of the program')
    parser.add_argument('--minutes', type=float, default=10, help='from the start of every call')
    parser.add_argument('--device', default='AUTO')
    args = parser.parse_args()
    if args.mode == 'speak':
        speak(args.work.resolve())
    elif args.mode == 'hear' and len(args.names) == 1:
        hear(args.work, args.names[0], args.models and args.models.resolve(), args.calls, args.minutes, args.device)
    elif args.mode == 'report' and 1 <= len(args.names) <= 2:
        report(args.work, args.names)
    else:
        parser.error('names')


if __name__ == '__main__':
    main()
