"""What became of the minutes of one call, from its minutes-log.jsonl. Numbers only, no texts of the call.

    python -B scripts/minutes_log.py <папка звонка>
"""

import argparse
from collections import Counter
import json
from pathlib import Path
import sys


def summary(rows):
    kinds = Counter(row.get('kind') for row in rows)
    changes = Counter(verdict for row in rows for verdict in row.get('changes') or [])
    errors = Counter((row.get('error') or {}).get('code') for row in rows if row.get('error'))
    seconds = [row.get('seconds') or 0 for row in rows]
    lines = [
        f"Запросов: {len(rows)} ({', '.join(f'{kind} {count}' for kind, count in kinds.items())})",
        f"Модели: {', '.join(sorted({str(row.get('provider')) + ' ' + str(row.get('model')) for row in rows}))}",
        f"Токены: {sum(row.get('tokens_in') or 0 for row in rows)} на вход, {sum(row.get('tokens_out') or 0 for row in rows)} на выход",
        f"Время ответа: всего {sum(seconds):.0f} с, самое долгое {max(seconds, default=0):.0f} с",
        f"Пустых ответов (ни одного изменения): {sum(1 for row in rows if row.get('answer') is not None and not row.get('changes'))}",
        f"Изменения: {', '.join(f'{verdict} {count}' for verdict, count in changes.most_common()) or 'нет'}",
        f"Ошибки: {', '.join(f'{code} {count}' for code, count in errors.most_common()) or 'нет'}",
        f"Прервано: {sum(1 for row in rows if row.get('stopped'))}, ответ пришёл не к месту: {sum(1 for row in rows if row.get('ignored'))}",
    ]
    return '\n'.join(lines)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('folder', type=Path)
    path = parser.parse_args().folder / 'minutes-log.jsonl'
    if not path.is_file():
        sys.exit('Журнала протокола нет: протокол не включали или звонок записан до журнала.')
    rows = []
    for number, text in enumerate(path.read_text(encoding='utf-8').splitlines(), 1):
        try:
            rows.append(json.loads(text))
        except ValueError:
            print(f'Строка {number} не читается, пропущена.')
    getattr(sys.stdout, 'reconfigure', lambda **_: None)(encoding='utf-8')
    print(summary(rows))


if __name__ == '__main__':
    main()
