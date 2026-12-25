"""Does the recognition model know which of its words are wrong (#152)? Local only, prints numbers and never words.

    runtime\\python\\python.exe -X utf8 -B scripts/word_doubt.py <work> --models folder

<work> is the folder of scripts/compare_asr.py after `speak`: invented phrases, so it is known what was said.
"""

import argparse
from difflib import SequenceMatcher
import json
from pathlib import Path
import sys
import time

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import compare_asr as base
from recognition import Parakeet
from settings import load_settings, personal_settings


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('work', type=Path)
    parser.add_argument('--models', type=Path, required=True)
    parser.add_argument('--device', default='NPU')
    parser.add_argument('--step', type=int, default=1)
    args = parser.parse_args()
    said = {row['name']: row['text'] for row in json.loads((args.work / 'spoken' / 'rows.json').read_text(encoding='utf-8'))}
    settings = load_settings(base.ROOT / 'settings.json', personal_settings())
    settings.update(encoder=args.models / 'parakeet/encoder-int8.xml', parakeet_assets=args.models / 'parakeet',
                    model_cache=args.models / 'cache', encoder_device=args.device)
    model = Parakeet(settings)
    joint, sure, spent = model.joint, [], [0.0]

    class Watching:
        def infer(self, inputs):
            joint.infer(inputs)
            started = time.perf_counter()
            scores = joint.get_tensor('outputs').data.reshape(-1)[:len(model.vocab)]
            token = int(scores.argmax())
            if token != model.blank:
                sure.append(float(1 / np.exp(scores - scores[token]).sum()))
            spent[0] += time.perf_counter() - started

        def get_tensor(self, name):
            return joint.get_tensor(name)

    model.joint = Watching()
    make = Parakeet.word
    rows, decoding = {}, 0.0
    for kind, key, sound in list(base.spoken(args.work))[::args.step]:
        sure.clear()
        encoded = model.encode(sound)
        started = time.perf_counter()
        words = []
        # word() is called in order, so the probabilities of its pieces are the next ones. Service tokens have no piece.
        taken = [0]
        model.word = lambda group: words.append(len(group)) or make(group)
        found = model.decode(sound, 0, encoded=encoded)
        decoding += time.perf_counter() - started
        if sum(words) != len(sure) or len(found) != len(words):
            continue  # A service token or an empty word: the pieces cannot be matched for certain.
        marks = []
        for count in words:
            marks.append(min(sure[taken[0]:taken[0] + count]))
            taken[0] += count
        heard = [(part, mark) for word, mark in zip(found, marks) for part in base.keys(word.text)]
        right = base.keys(said[key])
        good = set()
        for a, _, size in SequenceMatcher(None, [part for part, _ in heard], right, autojunk=False).get_matching_blocks():
            good.update(range(a, a + size))
        rows.setdefault(kind, []).extend((mark, index in good) for index, (_, mark) in enumerate(heard))
    print(f'softmax {1000 * spent[0] / max(1, len(said)):.2f} ms a phrase at most, {100 * spent[0] / decoding:.1f} % of decoding')
    for kind, pairs in rows.items():
        wrong = np.array([mark for mark, good in pairs if not good])
        fine = np.array([mark for mark, good in pairs if good])
        if not len(wrong):
            print(kind, len(fine), 'words, no errors')
            continue
        rank = np.mean([(np.sum(fine > mark) + .5 * np.sum(fine == mark)) / len(fine) for mark in wrong])
        print(f'{kind:9} {len(pairs):5} words, {len(wrong)} wrong, AUC {rank:.2f}')
        for level in (.3, .5, .7, .9):
            marked, hit = np.sum(wrong < level) + np.sum(fine < level), np.sum(wrong < level)
            print(f'   below {level}: marks {100 * marked / len(pairs):4.1f} % of words, {100 * hit / max(1, marked):3.0f} % of the marks are errors, '
                  f'{100 * hit / len(wrong):3.0f} % of errors are marked')


main()
