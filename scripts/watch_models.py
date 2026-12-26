"""Has anything happened to the models the program uses? Opens an issue for every new event, once.

Runs daily in GitHub Actions. Changed or vanished files, and models that appeared next to ours. --dry only prints.
"""

import hashlib
import json
from pathlib import Path
import subprocess
import sys
import urllib.error
import urllib.parse
import urllib.request

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / 'core'))
import setup

KNOWN = Path(__file__).with_name('known_models.json')  # Already looked at. Add a model here when its issue is closed.
SEARCHES = (('nvidia', 'parakeet'), ('istupakov', 'parakeet'), ('istupakov', 'gigaam'), ('ai-sage', 'gigaam'),
            ('pyannote', 'speaker-diarization'))
LABEL = 'models'


def get(path):
    """None: there is no such thing. Any other trouble is an error of this check, not news."""
    for attempt in range(3):
        try:
            with urllib.request.urlopen(f'{setup.SITE}/api/models{path}', timeout=30) as answer:
                return json.load(answer)
        except urllib.error.HTTPError as error:
            if error.code == 404:
                return None
            if attempt == 2:
                raise
        except OSError:
            if attempt == 2:
                raise


def files(repository, revision):
    tree = get(f'/{repository}/tree/{revision}?recursive=true')
    if tree is None:
        return None
    return {item['path']: item.get('lfs', {}).get('oid') or item['oid'] for item in tree
            if item['type'] == 'file' and not item['path'].endswith(('.md', '.gitattributes', '.png', '.gif'))}


def used():
    """repository -> (revisions we take it from, names of our files)"""
    result = {}
    for source, names in (*setup.FILES.values(), (setup.GIGAAM, setup.GIGAAM_TEXT), (setup.PARAKEET, setup.ENCODER), (setup.COMMUNITY, setup.SPEAKERS)):
        result.setdefault(source[0], (setup.MOVED.get(source, source[1:]), set()))[1].update(names)
    return result


def compare(repository, ours, names, before, now):
    """An event about one repository: (mark, title, text). The mark tells one event from another."""
    if now is None:
        return f'gone:{repository}', f'Исчезла модель {repository}', 'Репозитория больше нет или он закрыт. Скоро новые пользователи не смогут её скачать.'
    changes = [('изменился', name) for name in sorted(before.keys() & now.keys()) if before[name] != now[name]]
    changes += [('добавился', name) for name in sorted(now.keys() - before.keys())]
    changes += [('удалён', name) for name in sorted(before.keys() - now.keys())]
    if not changes:
        return None
    state = hashlib.sha256(json.dumps(now, sort_keys=True).encode()).hexdigest()[:16]
    lines = [f'- {"**наш** " if name in names else ""}`{name}` — {what}' for what, name in changes]
    return (f'changed:{repository}:{state}', f'Обновилась модель {repository}',
            f'В `main` файлы не те, что в нашей версии `{ours[:12]}`:\n' + '\n'.join(lines) +
            f'\n\nИстория: {setup.SITE}/{repository}/commits/main')


def events():
    for repository, (revisions, names) in used().items():
        trees = {revision: files(repository, revision) for revision in revisions}
        for revision, tree in trees.items():
            if tree is None:
                yield (f'gone:{repository}:{revision}', f'Исчезла закреплённая версия модели {repository}',
                       f'Версия `{revision}` отвечает 404. Если это последняя, новые пользователи **полностью заблокированы**. '
                       'Найдите те же файлы по SHA-256 в другой версии и впишите её в `MOVED` в `core/setup.py`.')
        ours = next((revision for revision in revisions if trees[revision] is not None), None)
        if ours and (event := compare(repository, ours, names, trees[ours], files(repository, 'main'))):
            yield event
    known = set(json.loads(KNOWN.read_text(encoding='utf-8')))
    for model in found():
        if model not in known:
            yield f'new:{model}', f'Появилась модель {model}', f'Рядом с нашими появилась новая: {setup.SITE}/{model}'


def found():
    names = set()
    for author, search in SEARCHES:
        names.update(item['id'] for item in get('?' + urllib.parse.urlencode(dict(author=author, search=search, limit=500))) or ())
    return sorted(names)


STEPS = '''

### Что сделать
- [ ] Решить, нужна ли она нам: что изменилось, лицензия, размер.
- [ ] Если берём: новые версии и суммы в `core/setup.py`, `setup.cmd` с нуля, сравнить распознавание со старой.
- [ ] Проверка `new-user` и полный путь установки зелёные.
- [ ] Если не берём: записать почему и закрыть. Новую модель добавить в `scripts/known_models.json`.
'''


def gh(*arguments):
    return subprocess.run(['gh', *arguments], check=True, stdout=subprocess.PIPE, encoding='utf-8').stdout


def main():
    if '--remember' in sys.argv:
        KNOWN.write_text(json.dumps(found(), indent=2) + '\n', encoding='utf-8')
        return
    news = list(events())
    dry = '--dry' in sys.argv
    if not dry:
        gh('label', 'create', LABEL, '--force', '--color', '1d76db', '--description', 'Изменилась или появилась модель')
    told = '' if dry else gh('issue', 'list', '--state', 'all', '--label', LABEL, '--limit', '1000', '--json', 'body')
    for mark, title, text in news:
        note = f'<!-- {mark} -->'
        if note in told:
            print('Уже есть:', title)
            continue
        print('Новое:', title, *([text] if dry else []))
        if not dry:
            gh('issue', 'create', '--title', title, '--body', text + STEPS + note,
               '--label', LABEL, '--label', 'bug' if mark.startswith('gone') else 'enhancement')
    if not news:
        print('Всё по-прежнему.')


if __name__ == '__main__':
    main()
