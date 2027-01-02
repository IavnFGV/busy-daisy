"""Calls already saved: the list, opening one again, throwing one away, and old sound."""

from contextlib import ExitStack, suppress
import ctypes
from ctypes import wintypes
import json
import os
from queue import SimpleQueue
import re
import shutil
import sqlite3
import subprocess
import threading
import time
from uuid import uuid4

from audio import TRACKS
from corrections import bare, taken
from diarization import SpeakerTimeline
from file_audio import AWAY
from file_transcription import DATABASE, has_import, imported, rows_of, source_view, state_of, status, store
from segment import RATE
from recognition_status import is_incomplete
from recording_info import read_info
from recording_media import read_media
from session import (JOURNAL, KEPT, LOCK, NAME, RECOVERY, Session, find_call, load_utterances, read_recovery, recording_lock,
                     store_json)
from text_versions import is_heard


HEADER = 44  # Of our own WAV files.
PREVIEW = 600
MINUTES_MAX = 4 << 20
SILENCE_PEAK = 0.01
SOUND = [f'{track}.wav' for track in TRACKS]
GONE = 'sound.json'  # Left in place of the sound: how long the call was.
GROUP = re.compile(r'[0-9a-f]{32}')
CHOICE = 'sound-choice.json'  # What a person has answered about sound that is the only copy of the words.
DAY = 24 * 3600


class Busy(Exception):
    """Another copy of the program is writing this call."""


def started(name):
    return time.strftime('%Y-%m-%dT%H:%M:%S', time.strptime(name[:15], '%Y%m%d-%H%M%S'))


def length(folder, info):
    """Seconds of sound. Both tracks have the same beginning."""
    seconds = max([0] + [info[name].st_size - HEADER for name in SOUND if name in info]) / 2 / RATE
    if GONE in info and not is_away(info[GONE]):
        with suppress(OSError, ValueError, KeyError, TypeError):
            seconds = max(seconds, float(json.loads((folder / GONE).read_text(encoding='utf-8'))['length_s']))
    return seconds


def files(folder):
    with os.scandir(folder) as entries:
        return {entry.name: entry.stat() for entry in entries if entry.is_file()}


def is_away(info):
    return bool(getattr(info, 'st_file_attributes', 0) & AWAY)


def topic(folder):
    data = json.loads((folder / 'minutes.json').read_text(encoding='utf-8'))
    return next((str(item['text']) for item in data['items'] if item['kind'] == 'topic'), None)


def first_words(folder):
    with (folder / 'session.txt').open('rb') as file:
        head = file.read(PREVIEW).decode('utf-8', errors='ignore')
    words = ' '.join(line.partition(': ')[2] for line in head.splitlines())
    return words[:200] or None


def has_utterances(folder, info):
    """Cheap check for the list: session.txt has one line per utterance."""
    entry = info.get('session.txt')
    if entry is not None:
        return entry.st_size > 0
    entry = info.get('session.json')
    if entry is None or is_away(entry):
        return False
    try:
        with (folder / 'session.json').open('rb') as file:
            head = file.read(PREVIEW).decode('utf-8', errors='ignore')
    except OSError:
        return False
    match = re.search(r'"utterances"\s*:\s*\[', head)
    return bool(match and not re.match(r'\s*\]', head[match.end():]))


def unread(folder, info=None, *, owned=False):
    """What is known to be missing from the text, or None. It is read from the disk, so it is the same after every start.

    `partial`: something was not read. `unread`: no text was made of the sound at all. `owned`: the lock is ours already.
    """
    info = files(folder) if info is None else info
    if DATABASE in info:  # A file keeps its own account of what is done.
        return None
    kept = [name for name in info if name.startswith(KEPT)]
    pending = JOURNAL in info or 'session.json' not in info
    if not (pending or kept or RECOVERY in info):
        return None
    if pending and not owned and LOCK in info:
        with suppress(OSError), recording_lock(folder) as free:
            if not free:
                return None  # It is being written now.
    if not pending and is_heard(folder):
        return None
    note = read_recovery(folder) if RECOVERY in info and not is_away(info[RECOVERY]) else None
    note = note or dict(journals={}, text_until_s=None, sound_s=None, unknown=True)
    return dict(state='partial' if 'session.json' in info else 'unread',
                lost_after_s=sorted(place for places in note['journals'].values() for place in places),
                text_until_s=note['text_until_s'], sound_s=round(length(folder, info), 2) if note['sound_s'] is None else note['sound_s'])


def unrecognized(folder):
    """How many phrases of a saved call were heard but not, or not wholly, recognized."""
    missed = set()
    for number, row in enumerate(load_utterances(folder / 'session.json')):
        if not isinstance(row['text'], str) or type(row['start']) not in (int, float):
            raise ValueError('not a transcript')
        if is_incomplete(row) or not row['text'].strip():
            missed.add(row.get('utterance_id', f'row {number}'))
    return len(missed)


def only_copy(folder, info, owned=False):
    """Why the sound is the only copy of some words, or None when all of them are in the text."""
    found = unread(folder, info, owned=owned)
    if found is None and DATABASE not in info and 'session.json' in info:
        if is_away(info['session.json']):  # Reading would download it.
            found = dict(state='away')
        else:
            try:
                phrases = unrecognized(folder)
                found = dict(state='phrases', phrases=phrases) if phrases else None
            except (ValueError, KeyError, TypeError, AttributeError, RecursionError):
                found = dict(state='damaged')
    return found and {**dict(state=None, lost_after_s=[], text_until_s=None, sound_s=None, phrases=0), **found}


def choice_of(folder, info):
    if CHOICE not in info or is_away(info[CHOICE]):
        return None
    try:
        data = json.loads((folder / CHOICE).read_bytes())
    except (ValueError, RecursionError):
        return None
    if not isinstance(data, dict) or data.get('version') != 1 or not isinstance(data.get('keep'), bool):
        return None
    return data if 'group' not in data or is_given(folder, data['group']) else None


def answer_mark(root, group):
    return root / f'sound-answer-{group}.json'


def is_given(folder, group):
    """Was the answer about the whole group given to the end? Only its one mark says so, whatever is in the folders."""
    if not isinstance(group, str) or not GROUP.fullmatch(group):
        return False
    path = answer_mark(folder.parent, group)
    try:
        if is_away(path.lstat()):
            return False
        data = json.loads(path.read_bytes())
    except (FileNotFoundError, ValueError, RecursionError):
        return False
    return (isinstance(data, dict) and data.get('version') == 1 and data.get('group') == group
            and isinstance(data.get('calls'), list) and folder.name in data['calls'])


def waits(folder, info, owned=False):
    """(must the sound stay, the question to a person or None)."""
    choice = choice_of(folder, info)
    if choice and choice['keep']:
        return True, None
    why = only_copy(folder, info, owned)
    if why is None or choice and choice.get('about') == why:
        return False, None
    return True, why


def sound_question(folder):
    """What to ask before the sound of this recording may go by its age. None when there is nothing to ask."""
    info = files(folder)
    return waits(folder, info)[1] if any(name in info for name in SOUND) else None


def sound_mark(folder):
    """Which sound and which text the question is about: another recording may take the same name, or another sound the same reason."""
    place, info = os.stat(folder), files(folder)
    return (place.st_dev, place.st_ino, *((name, info[name].st_size, info[name].st_mtime_ns)
                                          for name in (*SOUND, 'session.json', JOURNAL, RECOVERY) if name in info))


def answer_sounds(shown, keep):
    """One answer about every (folder, why, mark) that was shown, or about none of them.

    Sound that may go goes by its age, as any other. False, and nothing is written, when something is not as it was shown.
    What is written into the folders means nothing until the mark of the group is there: one file, one moment. So neither
    a failure, nor a failure to clean up after it, nor the end of the program leaves an answer about a part.
    """
    with ExitStack() as locks:
        for folder, _, _ in shown:
            try:
                if not locks.enter_context(recording_lock(folder)):
                    raise Busy
            except FileNotFoundError:
                return False
        for folder, why, mark in shown:
            if why is None or sound_mark(folder) != mark or waits(folder, files(folder), owned=True)[1] != why:
                return False
        if not shown:
            return False
        answers = [(folder / CHOICE, dict(version=1, keep=keep, about=why)) for folder, why, _ in shown]
        if len(answers) == 1:
            store_json(*answers[0])
            return True
        group, prepared = uuid4().hex, []
        given = answer_mark(shown[0][0].parent, group)
        try:
            for path, answer in answers:
                store_json(path, dict(answer, group=group))
                prepared.append(path)
            store_json(given, dict(version=1, group=group, calls=[folder.name for folder, _, _ in shown]))
        except OSError:
            for path in prepared:  # Only for order: without the mark they allow nothing.
                with suppress(OSError):
                    path.unlink()
            raise
        with suppress(OSError):  # The answer is given. Now each folder may do without the mark; if not, the mark stays.
            for path, answer in answers:
                store_json(path, answer)
            given.unlink()
        return True


def no_speech(folder, info=None, *, media=None, ready=None):
    """None when the recording has speech or is not ready; otherwise why speech is missing."""
    info = files(folder) if info is None else info
    if ready is None:
        ready = 'session.json' in info and unread(folder, info) is None and JOURNAL not in info
        if ready and DATABASE in info:
            data = imported(folder)
            ready = bool(data and data['stage'] == 'done')
    if not ready or has_utterances(folder, info):
        return None
    if media is None:
        media = {} if any(is_away(item) for item in info.values()) else read_media(folder)
    loudness = media.get('loudness') or []
    if not loudness:
        return 'unknown'
    return 'silence' if max(loudness) < SILENCE_PEAK else 'sound'


def file_details(folder):
    data = imported(folder)
    return file_view(data) if data is not None else None


def file_view(data):
    state = 'done' if data['stage'] == 'done' else 'failed' if data['error'] else 'paused'
    return dict(state=state, source=source_view(data['source']), **status(data))


def describe(folder):
    """One line of the list, or None. A file that is only in the cloud is not touched: reading would download it."""
    with suppress(OSError, ValueError, sqlite3.Error):
        info = files(folder)
        sizes = {name: item.st_size for name, item in info.items()}
        if not {'session.json', DATABASE, GONE, *SOUND} & set(info):
            return None
        call = dict(id=folder.name, started=started(folder.name), length_s=length(folder, info), bytes=sum(sizes.values()),
                    sound=sum(sizes.get(name, 0) for name in SOUND),
                    minutes='minutes.json' in info, away=any(is_away(item) for item in info.values()), topic=None, words=None,
                    from_file=DATABASE in info)
        call.update(title=None, kind='audio' if DATABASE in info else 'call', marked=False)
        call.update(parts=[], frames=[])
        media = {}
        if not call['away']:
            media = read_media(folder)
            call.update(parts=media['parts'], frames=media['frames'])
        with suppress(OSError, ValueError, sqlite3.Error):
            if not call['away']:
                call.update(read_info(folder, from_file=DATABASE in info))
        if DATABASE in info and not is_away(info[DATABASE]):
            call['file'] = file_details(folder)
            if call['file']:
                call['length_s'] = call['file']['duration_s'] or call['file']['processed_s']
        call['duration_s'] = call['length_s']
        call['length_s'] = int(call['length_s'])
        for field, name, read in (('topic', 'minutes.json', topic), ('words', 'session.txt', first_words)):
            if name in info and not is_away(info[name]) and (name != 'minutes.json' or sizes[name] < MINUTES_MAX):
                with suppress(OSError, ValueError, KeyError, TypeError):
                    call[field] = read(folder)
        call['unread'] = unread(folder, info)
        ready = 'session.json' in info and JOURNAL not in info and call['unread'] is None
        if ready and call['from_file']:
            ready = bool(call.get('file') and call['file'].get('stage') == 'done')
        call['no_speech'] = no_speech(folder, info, media=media, ready=ready)
        return call
    return None


def list_calls(root):
    """Newest first."""
    try:
        names = [name for name in os.listdir(root) if find_call(root, name)]
    except FileNotFoundError:
        return []
    return [call for name in sorted(names, reverse=True) if (call := describe(root / name))]


class SHFILEOPSTRUCTW(ctypes.Structure):
    _fields_ = [('hwnd', wintypes.HWND), ('wFunc', wintypes.UINT), ('pFrom', wintypes.LPCWSTR), ('pTo', wintypes.LPCWSTR),
                ('fFlags', ctypes.c_uint16), ('fAnyOperationsAborted', wintypes.BOOL), ('hNameMappings', ctypes.c_void_p),
                ('lpszProgressTitle', wintypes.LPCWSTR)]


def recycle(folder):
    """To the recycle bin of Windows, so a mistake can be undone."""
    delete, quiet = 3, 0x4 | 0x10 | 0x40 | 0x400  # No window, no questions, keep for undo, no error window.
    names = ctypes.create_unicode_buffer(f'{folder}\0')  # The list ends with two zeros.
    action = SHFILEOPSTRUCTW(wFunc=delete, pFrom=ctypes.cast(names, wintypes.LPCWSTR), fFlags=quiet)
    code = ctypes.windll.shell32.SHFileOperationW(ctypes.byref(action))
    if code or action.fAnyOperationsAborted or folder.exists():
        raise OSError(code, 'SHFileOperation')


def restore_recycled(folder, _deleted_at=None):
    """The newest item deleted from this place under this name, never over an existing folder."""
    if folder.exists():
        raise OSError('Folder already exists')
    restore_all_recycled([folder])
    if not folder.is_dir():
        raise OSError('Folder was not restored')


def restore_all_recycled(folders):
    """One pass over the recycle bin for all of them. The caller checks which folders are back."""
    script = r"""
$ErrorActionPreference = 'Stop'
$wanted = @{}
foreach ($path in ([Console]::In.ReadToEnd() | ConvertFrom-Json)) {
    if (-not (Test-Path -LiteralPath $path)) { $wanted[$path] = $null }
}
$bin = (New-Object -ComObject Shell.Application).NameSpace(10)
# The shell may give the date in UTC or local time: take the newest match instead of comparing.
foreach ($item in @($bin.Items())) {
    if (-not $item.IsFolder) { continue }
    $path = [string]$item.ExtendedProperty('System.Recycle.DeletedFrom') + '\' + $item.Name
    if (-not $wanted.ContainsKey($path)) { continue }
    $date = [datetime]$item.ExtendedProperty('System.Recycle.DateDeleted')
    if ($null -eq $wanted[$path] -or $wanted[$path].Date -lt $date) { $wanted[$path] = @{ Item = $item; Date = $date } }
}
foreach ($path in @($wanted.Keys)) {
    if ($null -eq $wanted[$path]) { $wanted.Remove($path); continue }
    try { $wanted[$path].Item.InvokeVerb('undelete') } catch { $wanted.Remove($path) }
}
for ($i = 0; $i -lt 100; $i++) {
    if (-not @($wanted.Keys | Where-Object { -not (Test-Path -LiteralPath $_ -PathType Container) }).Count) { exit 0 }
    Start-Sleep -Milliseconds 100
}
exit 1
"""
    try:
        subprocess.run(['powershell.exe', '-NoProfile', '-NonInteractive', '-Command', script],
                       input=json.dumps([str(folder) for folder in folders]).encode('ascii'), timeout=20 + len(folders),
                       creationflags=subprocess.CREATE_NO_WINDOW, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    except (subprocess.SubprocessError, OSError) as error:
        raise OSError('Recycle restore failed') from error


def erase(path):
    """For good, without the recycle bin. Only for invented calls."""
    if path.is_dir():
        shutil.rmtree(path)
    else:
        path.unlink()


def discard(folder, remove=recycle):
    with recording_lock(folder) as free:
        if not free:
            raise Busy
    remove(folder)


def old_calls(root, days, now=None):
    """Calls that began more than this many days ago and still have sound, judged by their names only."""
    limit = (time.time() if now is None else now) - days * DAY
    with suppress(FileNotFoundError), os.scandir(root) as entries:
        for name in sorted(entry.name for entry in entries if NAME.fullmatch(entry.name)):
            with suppress(ValueError, OverflowError):
                if time.mktime(time.strptime(name[:15], '%Y%m%d-%H%M%S')) < limit and (folder := find_call(root, name)):
                    yield folder


def drop_sound(folder, remove=recycle):
    """Leaves the text and the minutes. Sound that is the only copy of some words stays until a person has answered."""
    if not any(name in files(folder) for name in SOUND):
        return False
    with recording_lock(folder) as free:
        if not free:
            return False
        info = files(folder)
        sound = [name for name in SOUND if name in info]
        if not sound or any(is_away(info[name]) for name in sound) or waits(folder, info, owned=True)[0]:
            return False
        if DATABASE in info and ('session.json' not in info or JOURNAL in info):
            return False
        store_json(folder / GONE, dict(length_s=round(length(folder, info), 2)))
        for name in sound:
            remove(folder / name)
    return True


class End:
    """The clock of a call that is over."""

    def __init__(self, seconds):
        self.samples = round(seconds * RATE)

    def target(self):
        return self.samples, True


class PastSession(Session):
    """A saved call: its speakers can be corrected as right after the call. Nothing runs and no models are needed."""

    def __init__(self, folder):
        info = files(folder)
        sizes = {name: item.st_size for name, item in info.items()}
        data, rows = None, None
        if has_import(folder):
            with store(folder) as db:
                db.execute('BEGIN')
                data = state_of(db)
                if data['stage'] != 'done':
                    rows = [{**row, 'utterance_id': key} for key, row in enumerate(rows_of(db))]
        self.file = file_view(data) if data is not None else None
        if self.file and rows is None:
            rows = load_utterances(folder / 'session.json')
        elif rows is None:
            rows = load_utterances(folder / 'session.json') if 'session.json' in info else []
        self.folder = folder
        self.worker = None
        self.events = SimpleQueue()
        self.lock = threading.Lock()
        self.recording = False
        self.text_finalized = True
        self.errors = self.manual_revisions = 0
        self.stages = {}
        self.device = None
        self.written = {track: sizes.get(f'{track}.wav', 0) for track in TRACKS}
        duration = self.file and (self.file['duration_s'] if self.file['state'] == 'done' else self.file['processed_s'])
        if not self.file:
            duration = read_info(folder, from_file=False).get('length_s', duration)
        self.clock = End(max([duration or length(folder, info)] + [row['end'] or row['start'] for row in rows]))
        self.timeline = SpeakerTimeline()
        if self.file:
            self.timeline.names[0] = 'Я'
        self.labels, self.part_ends, self.assignments, self.pins = {}, {}, {}, {}
        self.named_spans = {}
        self.fixes = {}
        self.pending_labels = {}
        self.checking, self.unchecked = set(), set()
        self.speaker_history = []
        self.results = []
        self.unheard = {}
        self.groups = {}
        for number, row in enumerate(rows):
            # The oldest recordings had no numbers.
            self.groups.setdefault(row.setdefault('utterance_id', number), []).append({**row, 'speaker_pending': False})
        for key, parts in self.groups.items():
            if fixes := taken(parts):
                self.fixes[key] = fixes
                parts[:] = map(bare, parts)
            self.results.append(parts[0])
            if parts[0]['track'] == 'system':
                self.take_speakers(key, parts)
        people = {part['speaker_id'] for parts in self.labels.values() for part in parts} - {None}
        self.diar_state = 'done' if people else 'off'
        self.first_manual_id = self.next_manual_id = min(people | {0}) - 1

    def take_speakers(self, key, parts):
        """The saved parts become the automatic ones. What was chosen by hand stays chosen by hand."""
        self.labels[key] = parts
        offset = 0
        for part in parts:
            part['word_offset'] = offset
            end = offset + max(1, len(part['words']))
            speaker = part['speaker_id']
            if part['speaker_manual']:
                self.pins.setdefault(key, {}).update(dict.fromkeys(range(offset, end), speaker))
            if speaker is not None:
                name = part['speaker']
                if part['speaker_level'] == 'weak':
                    name = name.removesuffix('?')
                if name != self.timeline.label(speaker):
                    self.timeline.names[speaker] = name
            offset = end
        self.remember_part_ends(key, parts)

    def spoken_parts(self, key):
        return self.groups[key]

    def rows(self):
        """Every utterance as it is shown: its number and its parts."""
        return [(key, self.shown_parts(key)) for key in self.groups]
