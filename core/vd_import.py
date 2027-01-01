"""One-time move of Video Descriptor records into our own format. The VD folder is only read, never changed."""

from contextlib import nullcontext, suppress
from datetime import datetime
import json
import os
from pathlib import Path
import re
import shutil
import sqlite3
import time
from uuid import uuid4

from archive import Busy, NAME
from file_audio import AWAY, MediaError, identify
from file_transcription import DATABASE, store
from projects import ProjectError, Projects
from recording_info import write_info
from segment import RATE
from session import recording_lock, write_transcript
import vd_library
from words import say


LEDGER = 'video-descriptor.json'  # In the recordings folder: what has been moved, so nothing is moved twice.
MARK = 'vd-record.json'  # In each moved recording: the ledger can be rebuilt from these.
LOCK = '.vd-import'
NEW = re.compile(r'new-[0-9a-f]{32}')  # In the folder of the lock: a recording that is not whole yet. Never in the list.
NOTES, ARTICLE = 'vd-notes.md', 'vd-article.md'


class Stopped(Exception):
    """The program is being closed."""


def installed_at():
    """Where the user put Video Descriptor when installing it (any drive), from its uninstall entry; None if unknown."""
    try:
        import winreg
    except ImportError:
        return None
    key = r'Software\Microsoft\Windows\CurrentVersion\Uninstall'
    for hive in (winreg.HKEY_CURRENT_USER, winreg.HKEY_LOCAL_MACHINE):
        with suppress(OSError), winreg.OpenKey(hive, key) as apps:
            for i in range(winreg.QueryInfoKey(apps)[0]):
                with suppress(OSError), winreg.OpenKey(apps, winreg.EnumKey(apps, i)) as app:
                    if winreg.QueryValueEx(app, 'DisplayName')[0] == 'Video Descriptor':
                        place = winreg.QueryValueEx(app, 'InstallLocation')[0]
                        if place:
                            return Path(place)
    return None


def default_workspace(environ=None, installed=installed_at):
    """Where the installed Video Descriptor keeps its records, or None."""
    environ = os.environ if environ is None else environ
    appdata = environ.get('LOCALAPPDATA')
    roots = [Path(appdata) / 'Programs' / 'VideoDescriptor'] if appdata else []
    # The installer lets the user choose the folder, e.g. D:\Programs\VideoDescriptor.
    if (chosen := installed()) is not None and chosen not in roots:
        roots.append(chosen)
    for root in roots:
        app = root / 'windows-app'
        configs = [app / 'config.example.json', environ.get('VIDEO_DESCRIPTOR_CONFIG') or app / 'config.local.json']
        if (found := vd_library.find_workspace(None, configs, app / 'runtime' / 'workspace')) is not None:
            return found
    return None


def read_ledger(root):
    """None until the user has answered the offer once. `unfinished`: a move was broken off, so it is offered again."""
    try:
        data = json.loads((root / LEDGER).read_text(encoding='utf-8'))
    except FileNotFoundError:
        return None
    except (OSError, ValueError):
        return dict(records={}, projects={})
    if not isinstance(data, dict):
        return dict(records={}, projects={})
    records = data.get('records') if isinstance(data.get('records'), dict) else {}
    projects = data.get('projects') if isinstance(data.get('projects'), dict) else {}
    return dict(records=records, projects=projects, **(dict(unfinished=True) if data.get('unfinished') is True else {}))


def write_ledger(root, ledger):
    root.mkdir(parents=True, exist_ok=True)
    part = root / (LEDGER + '.part')
    part.write_text(json.dumps(ledger, ensure_ascii=False, indent=1), encoding='utf-8')
    part.replace(root / LEDGER)


def source_of(path):
    """Size and time of the file as it is now, so that it plays as our own imports do. Never opened."""
    try:
        return identify(path), None
    except MediaError as error:
        if error.code != 'offline':
            # Kept as it was: "Указать файл" finds it later.
            return dict(path=str(path), size=None, mtime_ns=None), say('core.vd.original-not-found')
    try:
        info = os.lstat(path)  # Attributes only: this does not download the file.
    except OSError:
        return dict(path=str(path), size=None, mtime_ns=None), say('core.vd.original-gone')
    if getattr(info, 'st_file_attributes', 0) & AWAY:
        note = say('core.vd.original-in-cloud')
    else:
        note = None
    return dict(path=str(path), size=info.st_size, mtime_ns=info.st_mtime_ns), note


def put(stage, root, created):
    """Give a whole recording its place at once. Named by the time Video Descriptor made the record, so the list puts it on its own day."""
    when = created if isinstance(created, (int, float)) else time.time()
    try:
        stamp = datetime.fromtimestamp(when).strftime('%Y%m%d-%H%M%S')
    except (OverflowError, OSError, ValueError):
        stamp = time.strftime('%Y%m%d-%H%M%S')
    for tail in range(1_000_000):
        folder = root / f'{stamp}-{tail:09d}'
        if folder.exists():
            continue
        for attempt in range(5, -1, -1):
            try:
                stage.rename(folder)
                return folder
            except FileExistsError:
                break  # Taken just now.
            except PermissionError:  # An antivirus may still be reading the new files.
                if not attempt:
                    raise
                time.sleep(.1)
    raise OSError('no free name')


def sweep(root):
    """Throw away what a killed import has left. Nothing else is touched."""
    place = root / LOCK
    if not place.is_dir():
        return
    with recording_lock(place) as free:
        if free:
            remove_unfinished(place)


def remove_unfinished(place):
    for entry in list(os.scandir(place)):
        if NEW.fullmatch(entry.name) and entry.is_dir(follow_symlinks=False):
            shutil.rmtree(entry.path, ignore_errors=True)


def rows_of(data):
    """Utterances in the shape of session.json. Speakers are numbered from 1 in the order they first speak."""
    names, numbers, rows = data['speaker_names'], {}, []
    for key, segment in enumerate(data['segments']):
        speaker, number = segment['speaker'], None
        if speaker is not None and speaker != 'unknown':
            number = numbers.setdefault(speaker, len(numbers) + 1)
        name = names.get(str(speaker)) if number is not None else None
        label = name.strip() if isinstance(name, str) and name.strip() else (
            f'Собеседник {number}' if number is not None else 'Собеседник ?')
        start = segment['start'] or 0
        text = segment['text']
        rows.append(dict(
            track='system', start=start, end=segment['end'], speech_start=start, speech_end=segment['end'] if segment['end'] is not None else start,
            text=text, words=[], delay_s=0, status='ok' if text.strip() else 'unrecognized',
            failed_chunks=0, empty_chunks=0, incomplete=False, utterance_id=key,
            speaker=label, speaker_id=number, speaker_confidence=None, speaker_level=None, speaker_reason=None,
            speaker_manual=False, overlap=False, speaker_pending=False))
    return rows


def marked(root):
    """VD record → our folder, as the moved recordings themselves say. Survives a crash before the ledger is written."""
    found = {}
    try:
        entries = sorted(entry.name for entry in os.scandir(root) if NAME.fullmatch(entry.name))
    except FileNotFoundError:
        return found
    for name in entries:
        with suppress(OSError, ValueError, KeyError, TypeError):
            key = json.loads((root / name / MARK).read_text(encoding='utf-8'))['id']
            if isinstance(key, str):
                found.setdefault(key, name)
    return found


def overlap(a, b):
    a, b = Path(os.path.abspath(a)), Path(os.path.abspath(b))
    return a == b or a in b.parents or b in a.parents


def write_record(root, record, data, cancelled=lambda: False):
    """One VD record becomes one recording of ours, made from a file and already recognised. It appears whole or not at all."""
    rows = rows_of(data)
    duration = record.get('duration_s')
    if duration is None:
        duration = max([0] + [row['end'] or row['start'] for row in rows])
    source, note = source_of(record['source'])
    folder = root / LOCK / f'new-{uuid4().hex}'
    folder.mkdir()
    try:
        with store(folder, create=True) as db, db:
            db.execute('CREATE TABLE state (data TEXT NOT NULL)')
            db.execute('CREATE TABLE transcript (id INTEGER PRIMARY KEY, data TEXT NOT NULL)')
            db.execute('INSERT INTO state VALUES (?)', (json.dumps(dict(
                source=source, stage='done', position=0, done=round(duration * RATE), total=duration,
                segment=None, pending=[], error=None), ensure_ascii=False),))
        (folder / MARK).write_text(json.dumps(dict(id=record['id']), ensure_ascii=False), encoding='utf-8')
        write_transcript(folder, rows)
        write_info(folder, dict(title=record['title'], kind=record.get('kind') or 'audio', marked=False,
                                length_s=duration))
        for name, text in ((NOTES, data['notes']), (ARTICLE, data['article'])):
            if text is not None:
                (folder / name).write_text(text, encoding='utf-8')
        if cancelled():
            raise Stopped
        return put(folder, root, record.get('created')), note
    except BaseException:
        shutil.rmtree(folder, ignore_errors=True)
        raise


def run(workspace, root, on_moved=None, on_progress=None, cancelled=lambda: False, turn=nullcontext()):
    """Moves what has not been moved yet. One unreadable record never stops the rest.

    `on_progress(done, total)` is told before every record. Once `cancelled()` is true the move ends between two records;
    the next run goes on from there. `turn` is held while the list of projects changes.
    """
    if overlap(workspace, root):
        raise ValueError(say('core.vd.same-folder'))
    os.scandir(Path(workspace) / 'output').close()  # An unreachable folder is an error, not an empty one.
    root.mkdir(parents=True, exist_ok=True)
    (root / LOCK).mkdir(exist_ok=True)
    with recording_lock(root / LOCK) as free:
        if not free:
            raise Busy
        remove_unfinished(root / LOCK)
        return moving(workspace, root, on_moved, on_progress, cancelled, turn)


def moving(workspace, root, on_moved, on_progress, cancelled, turn):
    ledger = read_ledger(root) or dict(records={}, projects={})
    ledger['unfinished'] = True
    for key, name in marked(root).items():
        ledger['records'].setdefault(key, name)
    # The folder is for the window of the user only: it is never written to logs or reports.
    report = dict(folder=str(workspace), moved=0, before=0, projects=0, failed=[], notes=[], stopped=False)
    records = vd_library.list_records(workspace)
    for done, record in enumerate(records):
        if cancelled():
            break
        if on_progress:
            on_progress(done, len(records))
        key = record['id']
        name = record.get('title') or key
        if key in ledger['records']:
            report['before'] += 1
            continue
        if record.get('error'):
            report['failed'].append(dict(title=name, reason=record['error']))
            continue
        try:
            data = vd_library.read_record(workspace, key)
            output = Path(workspace) / 'output' / key
            ready = (output / 'speech.json').is_file() or (output / 'transcript.json').is_file()
        except (OSError, ValueError, KeyError, TypeError, AttributeError) as error:
            report['failed'].append(dict(title=name, reason=say('core.vd.unreadable', error=type(error).__name__)))
            continue
        if not ready:
            report['failed'].append(dict(title=name, reason=say('core.vd.no-transcript')))
            continue
        if data.get('error'):
            # A part missing, such as the edits, would give a wrong text: better not to move it now.
            report['failed'].append(dict(title=name, reason=data['error']))
            continue
        try:
            folder, note = write_record(root, record, data, cancelled)
        except Stopped:
            break
        except (OSError, sqlite3.Error, ValueError, TypeError) as error:
            report['failed'].append(dict(title=name, reason=say('core.vd.not-saved', error=type(error).__name__)))
            continue
        ledger['records'][key] = folder.name
        write_ledger(root, ledger)
        report['moved'] += 1
        if on_moved:
            on_moved(folder)
        if note:
            report['notes'].append(dict(title=name, reason=note))
    if not cancelled():
        report['projects'] = move_projects(workspace, root, ledger, report, cancelled, turn)
    report['stopped'] = cancelled()
    if not report['stopped']:
        del ledger['unfinished']
    write_ledger(root, ledger)
    return report


def move_projects(workspace, root, ledger, report, cancelled, turn):
    moved = 0
    projects = Projects(root)
    for project in vd_library.list_projects(workspace):
        if cancelled():
            break
        key, title = project.get('id'), project.get('title')
        if project.get('error') or not isinstance(key, str) or key in ledger['projects']:
            if project.get('error'):
                report['failed'].append(dict(title=title or say('core.vd.project'), reason=project['error']))
            continue
        known = [part for part in project['parts'] if part is not None]
        if any(part not in ledger['records'] for part in known):
            # Waits for all its records, so that it is not moved without some of them for good.
            report['failed'].append(dict(title=title or say('core.vd.project'), reason=say('core.vd.project-later')))
            continue
        calls = [ledger['records'][part] for part in known]
        calls = [call for call in calls if NAME.fullmatch(call) and (root / call).is_dir()]
        if not calls:
            continue
        try:
            with turn, projects.change() as data:
                owned = {c for p in data for c in p['calls']}
                calls = [call for call in calls if call not in owned]
                if not calls:
                    continue
                made = projects.create(data, calls, title if isinstance(title, str) and title.strip() else None)
                made['calls'] = calls  # The order of Video Descriptor, not by the numbers in the names.
        except (ProjectError, Busy, OSError, sqlite3.Error, ValueError, KeyError, TypeError) as error:
            report['failed'].append(dict(title=title or say('core.vd.project'), reason=say('core.vd.project-failed', error=type(error).__name__)))
            continue
        ledger['projects'][key] = made['id']
        moved += 1
    return moved


def decline(root):
    """The user said no: do not offer again. The button in the settings still works."""
    ledger = read_ledger(root) or dict(records={}, projects={}, unfinished=True)
    if ledger.pop('unfinished', False):
        write_ledger(root, ledger)

