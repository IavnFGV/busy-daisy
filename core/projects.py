"""Ordered collections of recordings; no audio or voice matching."""

from contextlib import contextmanager, suppress
from copy import deepcopy
import json
import math
import os
import re
import sqlite3
from uuid import uuid4

from archive import Busy, End, NAME, PastSession, describe, find_call
from file_audio import local_attributes
from recording_media import read_media
from session import recording_lock
from words import say


FILE = 'projects.json'
ID = re.compile(r'project-[0-9a-f]{32}')


class ProjectError(Exception):
    def __init__(self, code, message):
        super().__init__(message)
        self.code = code


class DamagedProjects(ValueError):
    """The list of projects cannot be read. It is not changed until a person has decided."""

    def __init__(self):
        super().__init__(say('core.project.damaged'))


def title_of(value):
    if not isinstance(value, str) or not value.strip() or len(value) > 500:
        raise ProjectError('bad_title', say('core.project.need-title'))
    return value.strip()


def ordered(calls):
    def key(call):
        numbers = tuple(int(n) for n in re.findall(r'\d+', call['title'] or ''))
        return (not bool(numbers), numbers, call['started'], call['id'])
    return sorted(calls, key=key)


def common_title(calls):
    words = [re.split(r'[\s,.]+', call['title'] or '') for call in calls]
    common = []
    for group in zip(*words):
        if not group[0] or len(set(group)) != 1:
            break
        common.append(group[0])
    return ' '.join(common).rstrip(' _-–—') or calls[0]['title'] or say('core.project.new')


class Projects:
    def __init__(self, root):
        self.root = root

    def read(self):
        local_attributes(self.root / FILE)
        try:
            return self.checked()
        except (ValueError, TypeError, RecursionError) as error:
            raise DamagedProjects() from error

    def set_aside(self):
        """A person has decided to begin the list anew. The damaged file stays beside under another name."""
        with recording_lock(self.root) as free:
            if not free:
                raise Busy
            try:
                self.read()
            except DamagedProjects:
                (self.root / FILE).rename(self.root / f'projects-damaged-{uuid4().hex}.json')
                return True
            return False

    def checked(self):
        try:
            data = json.loads((self.root / FILE).read_text(encoding='utf-8'))
        except FileNotFoundError:
            return []
        if not isinstance(data, dict) or data.get('version') != 1 or not isinstance(data.get('projects'), list):
            raise ValueError('projects')
        ids, owned = set(), set()
        for project in data['projects']:
            if (not isinstance(project, dict) or not isinstance(project.get('id'), str)
                    or not ID.fullmatch(project['id']) or project['id'] in ids
                    or not isinstance(project.get('title'), str) or not project['title'].strip()
                    or not isinstance(project.get('calls'), list) or not isinstance(project.get('saved'), dict)):
                raise ValueError('project')
            ids.add(project['id'])
            for call in project['calls']:
                if not isinstance(call, str) or not NAME.fullmatch(call) or call in owned:
                    raise ValueError('membership')
                owned.add(call)
                saved = project['saved'].get(call)
                if (not isinstance(saved, dict) or not isinstance(saved.get('length_s'), (int, float))
                        or isinstance(saved['length_s'], bool) or not math.isfinite(saved['length_s'])
                        or saved['length_s'] < 0):
                    raise ValueError('duration')
        return data['projects']

    def write(self, projects):
        text = json.dumps(dict(version=1, projects=projects), ensure_ascii=False)
        part = self.root / f'{FILE}.{uuid4().hex}.part'
        file = part.open('x', encoding='utf-8')  # Never into something that is there already.
        made = os.fstat(file.fileno())
        try:
            with file:
                file.write(text)
            part.replace(self.root / FILE)
        except BaseException:
            self.discard(part, made)
            raise

    @staticmethod
    def discard(part, made):
        """Only the file made by us, not another one under its name."""
        with suppress(OSError):
            if os.path.samestat(os.lstat(part), made):
                part.unlink()

    @contextmanager
    def change(self):
        self.root.mkdir(parents=True, exist_ok=True)
        with recording_lock(self.root) as free:
            if not free:
                raise Busy
            data = self.read()
            before = deepcopy(data)
            yield data
            if data != before:
                self.write(data)

    def get(self, data, project):
        if not isinstance(project, str):
            raise ProjectError('bad_arguments', say('core.command.wrong-arguments'))
        found = next((p for p in data if p['id'] == project), None)
        if found is None:
            raise ProjectError('unknown_project', say('core.project.gone'))
        return found

    def selection(self, data, calls):
        if (not isinstance(calls, list) or not calls or any(not isinstance(c, str) for c in calls)
                or len(set(calls)) != len(calls)):
            raise ProjectError('bad_arguments', say('core.project.no-repeats'))
        owned = {c for p in data for c in p['calls']}
        if owned.intersection(calls):
            raise ProjectError('call_in_project', say('core.project.already-in'))
        result = []
        for call in calls:
            folder = find_call(self.root, call)
            item = describe(folder) if folder is not None else None
            if item is None:
                raise ProjectError('unknown_call', say('core.record.gone'))
            result.append(item)
        return result

    def create(self, data, calls, title):
        items = ordered(self.selection(data, calls))
        project = dict(id='project-' + uuid4().hex, title=title_of(title) if title is not None else common_title(items),
                       calls=[c['id'] for c in items], saved={c['id']: c for c in items})
        data.append(project)
        return project

    def view(self, project, calls):
        items, parts, start = [], [], 0
        for index, call in enumerate(project['calls']):
            item = deepcopy(calls.get(call) or project['saved'][call])
            item.update(missing=call not in calls, project=project['id'], index=index, start_s=start)
            duration = item.get('duration_s', item['length_s'])
            item['end_s'] = start + duration
            items.append(item)
            parts.append(dict(call=call, index=index, start_s=start, end_s=start + duration,
                              missing=item['missing'], parts=item.get('parts', [])))
            start += duration
        return dict(id=project['id'], title=project['title'], kind='project', items=items, parts=parts,
                    length_s=int(start), duration_s=start, started=max((c['started'] for c in items), default=''),
                    bytes=sum(c.get('bytes', 0) for c in items), sound=sum(c.get('sound', 0) for c in items),
                    minutes=False, away=any(c.get('away', False) for c in items), frames=[])

    def grouped(self, calls, *, people=True):
        if not self.read():
            return calls
        by_id = {c['id']: c for c in calls}
        with self.change() as data:
            for project in data:
                for call in project['calls']:
                    if call in by_id:
                        project['saved'][call] = by_id[call]
            owned = {c for p in data for c in p['calls']}
            result = [c for c in calls if c['id'] not in owned] + [self.view(p, by_id) for p in data]
        if people:
            for row in result:
                if row['kind'] == 'project':
                    session = ProjectSession(self.root, row, summary=True)
                    row['speakers'] = [dict(id=i, name=n, count=c) for i, (n, c) in session.people.items()]
        return sorted(result, key=lambda c: (c['started'], c['id']), reverse=True)

    def detach(self, data, call):
        for project in data:
            if call in project['calls']:
                project['calls'].remove(call)
                project['saved'].pop(call, None)


class ProjectSession:
    """A read-only view. Local timestamps and utterance IDs never change."""

    def __init__(self, root, view, *, summary=False):
        self.folder = root / view['id']
        self.project = view['id']
        self.worker = self.file = None
        self.clock = End(view['duration_s'])
        self.view = view
        self.utterances, self.people = [], {}
        names = {}
        for item in view['items']:
            if item['missing'] or item.get('away'):
                item['error'] = say('core.record.unavailable')
                view['parts'][item['index']]['parts'] = [[None, 1]] if item['length_s'] else []
                continue
            try:
                folder = find_call(root, item['id'])
                if folder is None:
                    raise FileNotFoundError()
                session = PastSession(folder)
                item.update(read_media(folder, summary=summary))
                if not summary:
                    item['folder'] = str(folder)
                if session.file:
                    if item.get('file'):
                        session.file['state'] = item['file']['state']
                    item['file'] = session.file
                speaker_map = {}
                for key, rows in session.rows():
                    parts = []
                    for row in rows:
                        row = deepcopy(row)
                        local = row['speaker_id']
                        name = row['speaker']
                        if row['track'] == 'mic':
                            name, identity = 'Я', ('name', 'Я')
                        elif local is not None:
                            name = session.timeline.names.get(local)
                            if name is None:
                                name = f'{session.timeline.label(local)}, запись {item["index"] + 1}'
                                identity = ('local', item['id'], local)
                            else:
                                identity = ('name', name)
                        else:
                            identity = None
                        if identity is not None:
                            speaker = names.setdefault(identity, len(names) + 1)
                            person = self.people.setdefault(speaker, [name, 0])
                            person[1] += 1
                            row.update(speaker_id=speaker, speaker=name)
                            speaker_map[0 if row['track'] == 'mic' else local] = speaker
                        parts.append(row)
                    self.utterances.append((item['id'], key, item['start_s'], parts))
                boundary = view['parts'][item['index']]
                boundary['parts'] = [[speaker_map.get(speaker), width] for speaker, width in item['parts']]
            except (OSError, sqlite3.Error, ValueError, KeyError, TypeError) as error:
                item['error'] = say('core.record.unreadable-error', error=type(error).__name__)
                view['parts'][item['index']]['parts'] = [[None, 1]] if item['length_s'] else []
        self.diar_state = 'done' if self.people else 'off'
        # Ordering recordings must not change a person's color ID.
        stable = {names[identity]: index + 1 for index, identity in enumerate(sorted(names, key=repr))}
        self.people = {stable[key]: value for key, value in self.people.items()}
        for _, _, _, rows in self.utterances:
            for row in rows:
                if row['speaker_id'] is not None:
                    row['speaker_id'] = stable[row['speaker_id']]
        for boundary in view['parts']:
            if not view['items'][boundary['index']].get('error'):
                boundary['parts'] = [[stable.get(speaker), width] for speaker, width in boundary['parts']]

    def speakers(self):
        return self.people, False
