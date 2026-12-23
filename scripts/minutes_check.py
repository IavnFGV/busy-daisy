"""Quality of the minutes on an invented call, with a real model. Not a part of CI.

    python -B scripts/minutes_check.py ollama
    python -B scripts/minutes_check.py codex --talk move           through the subscription, uses its limit
    python -B scripts/minutes_check.py gemini --limit 0.10     the key comes from GEMINI_API_KEY

Only the invented talks next to this file are sent. Their marks: T1 a topic, Q1 a question, Q1= its answer, D1 a decision,
A1 an action, x cancelled, > changed. Lines "# A1 Bor сегодня" give the final owner and a word of the deadline.
"""

import argparse
import json
import os
from pathlib import Path
import re
import statistics
import sys
import tempfile
import threading
import time

ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT.parent / 'core'))

from minutes_keeper import Desk, Keeper  # noqa: E402
from minutes_models import Connections  # noqa: E402

KINDS = dict(T='topic', Q='question', D='decision', A='action')
NEAR = 3


def load(path):
    turns, gold = [], {}
    for row in path.read_text(encoding='utf-8').splitlines():
        if row.startswith('#'):
            key, owner, due = row[1:].split()
            gold.setdefault(key, {}).update(owner=owner, due=due)
        elif row.strip():
            who, mark, text = row.split('|')
            turns.append((who, text))
            for found in re.finditer(r'([TQDA]\d+)([=x>]?)', mark):
                role = {'': 'turns', '=': 'answer', 'x': 'cancelled', '>': 'changed'}[found[2]]
                gold.setdefault(found[1], {}).setdefault(role, []).append(len(turns))
    return turns, gold


class Metered:
    """Counts time and money, and stops before the limit."""

    def __init__(self, model, limit):
        self.model, self.limit = model, limit
        self.after_call, self.style = model.after_call, model.style
        self.spent, self.seconds, self.errors = 0, [], []

    def cost(self, *tokens):
        return self.model.cost(*tokens)

    def ask(self, rules, text, request):
        # The dearest possible answer is counted in advance. An unknown price must not pass for a free one.
        ahead = self.cost((len(rules) + len(text)) // 2, 16384)
        if ahead is None or self.spent + ahead > self.limit:
            raise SystemExit(f'Предел расхода: потрачено {self.spent:.4f} $ из {self.limit} $')
        started, tokens = time.monotonic(), (0, 0)
        try:
            answer, *tokens = self.model.ask(rules, text, request)
            return answer, *tokens
        except Exception as error:
            tokens = getattr(error, 'tokens', tokens)
            self.errors.append(getattr(error, 'code', type(error).__name__))
            raise
        finally:
            self.spent += self.cost(*tokens)
            self.seconds.append(time.monotonic() - started)
            print(f'  запрос {len(self.seconds)}: {self.seconds[-1]:.1f} с, {tokens[0]} + {tokens[1]} токенов', flush=True)


def run(turns, model, info, minutes, folder):
    """The real keeper with an invented clock: a call of `minutes` takes as long as the model thinks."""
    now = 0.0
    pace = minutes * 60 / sum(len(text.split()) for _, text in turns)
    people = {who: number for number, who in enumerate(dict.fromkeys(who for who, _ in turns))}
    utterances = {}
    desk = Desk(threading.RLock())
    keeper = Keeper(utterances, lambda: now, lambda *_: None, lambda code, text: text and print(text), folder, desk, clock=lambda: now)

    def work():
        nonlocal now
        while keeper.wanted():
            if job := keeper.take():
                keeper.work(job)
                if keeper.broken:
                    raise SystemExit(f'Модель не справилась: {keeper.error.message}')
            elif keeper.ended or keeper.error:
                now = max(now + 1, keeper.retry_at)
            else:
                return

    with desk.ready:  # There are no other threads here, and the keeper expects its lock.
        keeper.turn_on(model, info, earlier=True)
        for number, (who, text) in enumerate(turns, 1):
            start, now = now, now + len(text.split()) * pace
            me = people[who] == 0
            utterances[number] = dict(id=number, track='mic' if me else 'system', parts=[dict(
                offset=0, start=start, end=now, text=text, speaker=None if me else people[who], label=who, pending=False)])
            keeper.feed(number)
            work()
        live = keeper.minutes.view(), list(keeper.rejected), len(model.seconds)
        keeper.finish()
        work()
    keeper.save()
    return live, (keeper.minutes.view(), keeper.rejected[len(live[1]):], len(model.seconds) - live[2])


def digits(word):
    return {'десят': '10', 'двадцат': '20', 'пятнадцат': '15', 'перв': '1'}.get(word)


def score(view, gold):
    left, right, near, missed, wrong = list(view), 0, [], [], []
    pairs = {}
    for reach in (0, NEAR):
        for key, want in gold.items():
            if key in pairs:
                continue
            first, last = want['turns'][0], want['turns'][-1]
            item = next((x for x in left if x['kind'] == KINDS[key[0]] and (
                x['utterance'] in want['turns'] if not reach else first <= x['utterance'] <= last + reach)), None)
            if item:
                pairs[key] = item
                left.remove(item)
                if reach:
                    near.append((key, item))
    for key, want in gold.items():
        if key not in pairs:
            missed.append(key)
            continue
        x, faults = pairs[key], []
        if key[0] == 'Q':
            got = x['answer'] and x['answer']['utterance']
            if bool(got) != ('answer' in want) or got and got not in range(want['answer'][0], want['answer'][0] + 2):
                faults.append(f"ответ {got}, а нужен {want.get('answer')}")
        if bool(x['cancelled']) != ('cancelled' in want):
            faults.append(f"отмена {x['cancelled']}, а нужна {want.get('cancelled')}")
        if 'owner' in want and 'cancelled' not in want:
            due = (x['due'] or '').lower()
            if not x['owner'] or x['owner']['label'] != want['owner']:
                faults.append(f"исполнитель {x['owner']}, а нужен {want['owner']}")
            if want['due'] not in due and (digits(want['due']) or '?') not in due:
                faults.append(f"срок {x['due']}, а нужен {want['due']}")
        if faults:
            wrong.append((key, x['text'], faults))
        else:
            right += 1
    return right, near, missed, wrong, left


def report(title, result, gold):
    view, rejected, requests = result
    right, near, missed, wrong, extra = score(view, gold)
    print(f'\n== {title}: верно {right} из {len(gold)}, не найдено {len(missed)}, с ошибкой {len(wrong)}, лишних {len(extra)} '
          f"(из них тем {sum(x['kind'] == 'topic' for x in extra)}). Запросов {requests}, отброшено изменений {rejected}")
    for key, x in near:
        print(f"  рядом, проверь глазами: {key} — реплика {x['utterance']}: {x['text']}")
    if missed:
        print('  не найдено:', ', '.join(missed))
    for key, text, faults in wrong:
        print(f'  с ошибкой: {key} {text}: {"; ".join(faults)}')
    for x in extra:
        print(f"  лишнее: {x['kind']} {x['utterance']} {x['text']}")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('provider', choices=('gemini', 'codex', 'ollama'))
    parser.add_argument('--model')
    parser.add_argument('--talk', default='bikes', choices=sorted(p.stem for p in (ROOT / 'minutes_talks').glob('*.txt')))
    parser.add_argument('--minutes', type=float, default=60, help='сколько длился разговор')
    parser.add_argument('--limit', type=float, default=0.10, help='предел расхода в долларах')
    parser.add_argument('--save', type=Path, help='куда записать итог в JSON')
    args = parser.parse_args()
    sys.stdout.reconfigure(encoding='utf-8')
    turns, gold = load(ROOT / 'minutes_talks' / f'{args.talk}.txt')
    connections = Connections()
    if key := os.environ.get('GEMINI_API_KEY'):
        connections.keys.set('gemini', key.strip(), remember=False)
    about = connections.describe(args.provider)
    name = args.model or about['model']
    model = Metered(connections.open(args.provider, name), args.limit)
    info = dict(provider=args.provider, model=name, place=about['place'], address=about['address'])
    with tempfile.TemporaryDirectory(prefix='handy-steno-minutes-') as folder:
        live, final = run(turns, model, info, args.minutes, Path(folder))
    if model.style == 'simple':
        gold = {key: want for key, want in gold.items() if key[0] == 'T'}  # Nothing else is asked for.
    if live[2]:
        report('На ходу', live, gold)
    report('После полного прохода', final, gold)
    steps = sorted(model.seconds[:live[2]]) or [0]
    print(f'\nОтвет на ходу: медиана {statistics.median(steps):.1f} с, p90 {steps[int(len(steps) * .9)]:.1f} с, худший {steps[-1]:.1f} с. '
          f'Полный проход {sum(model.seconds[live[2]:]):.1f} с. Сбои: {model.errors or "нет"}. Расход {model.spent:.4f} $')
    if args.save:
        args.save.write_text(json.dumps(dict(live=live[0], final=final[0]), ensure_ascii=False, indent=1), encoding='utf-8')


if __name__ == '__main__':
    main()
