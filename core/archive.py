"""Calls already saved: the list, opening one again and throwing one away."""

from contextlib import suppress
import ctypes
from ctypes import wintypes
import json
import os
from queue import SimpleQueue
import re
import stat
import threading
import time

from audio import TRACKS
from diarization import SpeakerTimeline
from segment import RATE
from session import Session, load_utterances, recording_lock


NAME = re.compile(r'\d{8}-\d{6}-\d{9}')
HEADER = 44  # Of our own WAV files.
AWAY = 0x1000 | 0x40000 | 0x400000  # The file is only in the cloud: offline, recall on open, recall on data access.
PREVIEW = 600
MINUTES_MAX = 4 << 20


class Busy(Exception):
    """Another copy of the program is writing this call."""


def started(name):
    return time.strftime('%Y-%m-%dT%H:%M:%S', time.strptime(name[:15], '%Y%m%d-%H%M%S'))


def length(sizes):
    """Seconds of sound. Both tracks have the same beginning."""
    return max([0] + [sizes.get(f'{track}.wav', 0) - HEADER for track in TRACKS]) / 2 / RATE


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


def describe(folder):
    """One line of the list, or None. A file that is only in the cloud is not touched: reading would download it."""
    with suppress(OSError, ValueError):
        info = files(folder)
        sizes = {name: item.st_size for name, item in info.items()}
        if not {'session.json', 'mic.wav', 'system.wav'} & set(info):
            return None
        call = dict(id=folder.name, started=started(folder.name), length_s=int(length(sizes)), bytes=sum(sizes.values()),
                    minutes='minutes.json' in info, away=any(is_away(item) for item in info.values()), topic=None, words=None)
        for field, name, read in (('topic', 'minutes.json', topic), ('words', 'session.txt', first_words)):
            if name in info and not is_away(info[name]) and (name != 'minutes.json' or sizes[name] < MINUTES_MAX):
                with suppress(OSError, ValueError, KeyError, TypeError):
                    call[field] = read(folder)
        return call
    return None


def list_calls(root):
    """Newest first."""
    try:
        names = [entry.name for entry in os.scandir(root) if NAME.fullmatch(entry.name) and entry.is_dir()]
    except FileNotFoundError:
        return []
    return [call for name in sorted(names, reverse=True) if (call := describe(root / name))]


def find_call(root, name):
    """The folder of a call. Only a name made by this program is accepted, so nothing else can be opened or deleted."""
    if not isinstance(name, str) or not NAME.fullmatch(name):
        return None
    folder = root / name
    info = folder.lstat() if folder.exists() else None
    linked = info and getattr(info, 'st_reparse_tag', 0) in (stat.IO_REPARSE_TAG_SYMLINK, stat.IO_REPARSE_TAG_MOUNT_POINT)
    return folder if info and folder.is_dir() and not linked else None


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


def discard(folder, remove=recycle):
    with recording_lock(folder) as free:
        if not free:
            raise Busy
    remove(folder)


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
        self.clock = End(max([length(sizes)] + [row['end'] or row['start'] for row in rows]))
        self.timeline = SpeakerTimeline()
        self.labels, self.part_ends, self.assignments, self.pins = {}, {}, {}, {}
        self.speaker_history = []
        self.results = []
        self.groups = {}
        for number, row in enumerate(rows):
            # The oldest recordings had no numbers.
            self.groups.setdefault(row.setdefault('utterance_id', number), []).append({**row, 'speaker_pending': False})
        for key, parts in self.groups.items():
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

    def rows(self):
        """Every utterance as it is shown: its number and its parts."""
        return [(key, self.speaker_parts(key) if key in self.labels else parts) for key, parts in self.groups.items()]
