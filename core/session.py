"""Run one recording and emit final utterances for the UI or a future consumer."""

import codecs
from collections import OrderedDict, deque
from contextlib import ExitStack, contextmanager, suppress
from dataclasses import asdict, dataclass
import errno
import hashlib
from heapq import merge
import json
import logging
import math
import os
from pathlib import Path
from queue import Empty, SimpleQueue
import re
import shutil
import stat
import struct
import threading
import time
from uuid import uuid4
import wave

import numpy as np
import psutil

from audio import BLOCK, Clock, EMPTY_PCM, TRACKS, WaveOutput, capture, shown
from corrections import applied, corrections, shown_text
from diarization import OnlineDiarization, SpeakerTimeline, default_speaker
from diarization_models import DiarizationModels
from file_audio import AWAY
from recognition import GigaVAD, Recognizer, load_recognizer
from second import SecondListener, second_settings, ukrainian, variants
from segment import OVERLAP, RATE, Piece, Segmenter, hear_holes, stitch
from words import joined, say


MODEL_IDLE_S = 30  # A healthy call is silent for 2.4 s at most, also on a busy processor: scripts/model_silence.py.
MODEL_LOAD_S = 600  # The first compilation for an NPU is silent for minutes: 128 s was measured.
MODEL_POLL_S = 0.05
RECOGNITION_BACKLOG_S = 120
SECOND_BACKLOG_S = 240  # For both tracks together: the second model may be preparing itself for the NPU for two minutes.
MARK_EVERY = 30 * RATE  # How often the mark of sound nobody listens to grows.
SILENT_END_S = 1  # A shorter end of the sound without text is not worth a word.

log = logging.getLogger(__name__)


@dataclass(frozen=True)
class Gap:
    """A span of sound skipped to keep an audio queue bounded."""

    start: int
    end: int


class _Entry:
    __slots__ = ('track', 'value', 'start', 'end', 'gap')

    def __init__(self, track, value, start, end, gap):
        self.track, self.value, self.start, self.end, self.gap = track, value, start, end, gap


class BoundedAudio:
    """Audio queue bounded by seconds of sound per track; oldest blocks become a Gap."""

    def __init__(self, limit=None, *, track=None, label='распознавания'):
        self.limit = RECOGNITION_BACKLOG_S * RATE if limit is None else limit
        self.track = track
        self.label = label
        self.items = OrderedDict()
        self.blocks = {track: deque() for track in TRACKS}
        self.gaps = dict.fromkeys(TRACKS)
        self.held = dict.fromkeys(TRACKS, 0)
        self.dropped = dict.fromkeys(TRACKS, 0)
        self.next = dict.fromkeys(TRACKS, 0)
        self.condition = threading.Condition()

    def loading(self):
        """Nothing reads the queue while a model loads: that sound waits instead of being skipped."""
        with self.condition:
            self.limit += MODEL_LOAD_S * RATE

    def loaded(self):
        """Back to the usual bound plus the sound that has gathered. Returns that extra."""
        with self.condition:
            extra = max(self.held.values())
            self.limit += extra - MODEL_LOAD_S * RATE
            return extra

    def put(self, item):
        if self.track is None:
            track, value = item
        else:
            track, value = self.track, item
        with self.condition:
            if value is None:
                self.items[_Entry(track, None, None, None, False)] = None
            else:
                start = self.next[track]
                end = start + len(value)
                self.next[track] = end
                self.held[track] += len(value)
                entry = _Entry(track, value, start, end, False)
                self.items[entry] = None
                self.blocks[track].append(entry)
                self.trim(track, entry)
            self.condition.notify()

    def trim(self, track, newest):
        skipped = 0
        while self.held[track] > self.limit:
            if self.blocks[track][0] is newest:
                break
            victim = self.blocks[track].popleft()
            start, end = victim.start, victim.end
            skipped += end - start
            self.held[track] -= end - start
            self.dropped[track] += end - start
            previous = self.gaps[track]
            if previous is not None and previous.end >= start:
                previous.end = max(previous.end, end)
                del self.items[victim]
            else:
                victim.value = None
                victim.gap = True
                self.gaps[track] = victim
        if skipped:
            log.warning('Очередь %s: пропущено %.3f с (%s)', self.label, self.dropped[track] / RATE, track)

    def unwrap(self, entry):
        value = Gap(entry.start, entry.end) if entry.gap else entry.value
        if entry.gap:
            self.gaps[entry.track] = None
        elif entry.value is not None:
            self.blocks[entry.track].popleft()
            self.held[entry.track] -= len(entry.value)
        return value if self.track is not None else (entry.track, value)

    def get(self):
        with self.condition:
            self.condition.wait_for(lambda: bool(self.items))
            return self.unwrap(self.items.popitem(last=False)[0])

    def get_nowait(self):
        with self.condition:
            if not self.items:
                raise Empty
            return self.unwrap(self.items.popitem(last=False)[0])

    def empty(self):
        with self.condition:
            return not self.items

    def qsize(self):
        with self.condition:
            return len(self.items)


class ModelStalled(TimeoutError):
    pass


class EarlyCancelled(Exception):
    pass


class ModelCalls:
    """One thread for the calls of a model. A model that gives no sign of life for too long is left behind for good."""

    def __init__(self, clock, idle=None, late=lambda waiting: None):
        """`late` is told True when an early call is silent for too long, and False when the thread is free again."""
        self.clock = clock
        self.late = late
        self.waiting = False
        self.lock = threading.Lock()  # An answer and the end of the wait may come at the same moment.
        self.idle = MODEL_IDLE_S if idle is None else idle
        self.requests = SimpleQueue()
        self.closed = False
        self.beats = self.seen = 0
        self.quiet = 0  # Since the last sign of life, also over several calls: behind a hung one they all stand in one queue.
        threading.Thread(target=self.run, name='model-calls', daemon=True).start()

    def progress(self):
        if self.closed:
            raise ModelStalled()
        self.beats += 1

    def run(self):
        while (request := self.requests.get()) is not None:
            fn, args, kwargs, done, result = request
            try:
                if self.closed:
                    raise ModelStalled()
                result.append((True, fn(*args, **kwargs)))
            except BaseException as error:
                result.append((False, error))
            finally:
                with self.lock:
                    self.beats += 1
                    done.set()
                    self.wait(False)
            del request, fn, args, kwargs, done, result

    def call(self, fn, *args, speculative=False, **kwargs):
        if self.closed:
            raise ModelStalled()
        done, result = threading.Event(), []
        self.requests.put((fn, args, kwargs, done, result))
        while not done.wait(MODEL_POLL_S):
            stopped = self.clock.target()[1]
            if speculative and stopped:
                raise EarlyCancelled()
            if self.seen != self.beats:
                self.seen, self.quiet = self.beats, 0
                continue
            # Polls are counted, not time: a sleeping or busy computer holds them back together with the model.
            self.quiet += MODEL_POLL_S
            if self.quiet < self.idle:
                continue
            with self.lock:
                if self.seen != self.beats:
                    continue
                if speculative:  # The phrase itself is still to come. It waits once more, in the same thread.
                    self.quiet = 0
                    self.wait(True)
                else:
                    self.close()
                raise ModelStalled()
        ok, value = result[0]
        if not ok:
            raise value
        return value

    def wait(self, waiting):
        if not self.closed and self.waiting != waiting:
            self.waiting = waiting
            self.late(waiting)

    def close(self):
        if not self.closed:
            self.closed = True
            self.requests.put(None)


@dataclass
class Early:
    piece: Piece
    started: bool = False
    cancelled: bool = False
    words: list | None = None
    decoding_from: float = 0
    decoding_until: float = 0


def same_piece(a, b):
    return ((a.origin, a.speech_start, a.speech_end, a.seam) ==
            (b.origin, b.speech_start, b.speech_end, b.seam) and np.array_equal(a.samples, b.samples))


class _RequiredJob:
    def __init__(self, job, previous):
        self.job = job
        self.previous = previous
        self.next = None


class Jobs:
    def __init__(self, limit=None):
        self.ready = threading.Condition()
        self.required = OrderedDict()
        self.audio_jobs = {track: deque() for track in TRACKS}
        self.last_job = dict.fromkeys(TRACKS)
        self.limit = RECOGNITION_BACKLOG_S * RATE if limit is None else limit
        self.required_samples = dict.fromkeys(TRACKS, 0)
        self.dropped = dict.fromkeys(TRACKS, 0)
        self.drafts = {}
        self.early = {}
        self.running_early = None
        self.queued_at = None
        self.early_disabled = False
        self.closed = False
        self.running_since = None
        self.waits = []
        self.pending_peak = 0
        self.execution_max = 0

    @staticmethod
    def gap_for(piece):
        start = piece.seam if piece.seam is not None else piece.speech_start
        end = max(start, piece.speech_end)
        return Piece('gap', start, EMPTY_PCM, start, end, None)

    def trim(self, track, newest):
        skipped = 0
        while self.required_samples[track] > self.limit:
            if self.audio_jobs[track][0] is newest:
                break
            victim = self.audio_jobs[track].popleft()
            queued, _, piece, candidate = victim.job
            self.required_samples[track] -= len(piece.samples)
            if candidate is not None:
                candidate.cancelled = True
            gap = self.gap_for(piece)
            skipped += gap.speech_end - gap.speech_start
            previous = victim.previous
            if previous is not None and previous.job[2].kind == 'gap' and \
                    gap.speech_start <= previous.job[2].speech_end:
                old = previous.job[2]
                merged = Piece('gap', old.origin, EMPTY_PCM, old.speech_start,
                               max(old.speech_end, gap.speech_end), None)
                previous.job = (previous.job[0], track, merged, None)
                self.remove_required(victim)
            else:
                victim.job = (queued, track, gap, None)
        return skipped

    def remove_required(self, entry):
        track = entry.job[1]
        if entry.previous is not None:
            entry.previous.next = entry.next
        if entry.next is not None:
            entry.next.previous = entry.previous
        else:
            self.last_job[track] = entry.previous
        del self.required[entry]
        entry.previous = entry.next = None

    def first_required(self):
        return next(iter(self.required))

    def put(self, track, piece):
        with self.ready:
            job = time.perf_counter(), track, piece, None
            if piece.kind == 'draft':
                self.drafts[track] = job
            else:
                self.drafts.pop(track, None)
                candidate = self.early.pop(track, None)
                if candidate is not None:
                    if piece.kind == 'final' and candidate.started and same_piece(candidate.piece, piece):
                        job = (*job[:3], candidate)
                    else:
                        candidate.cancelled = True
                entry = _RequiredJob(job, self.last_job[track])
                if entry.previous is not None:
                    entry.previous.next = entry
                self.last_job[track] = entry
                self.required[entry] = None
                self.pending_peak = max(self.pending_peak, len(self.required))
                if piece.kind != 'gap' and len(piece.samples):
                    self.audio_jobs[track].append(entry)
                    self.required_samples[track] += len(piece.samples)
                    skipped = self.trim(track, entry)
                    if skipped:
                        self.dropped[track] += skipped
                        log.warning('Очередь распознавания: пропущено %.3f с (%s)',
                                    self.dropped[track] / RATE, track)
            self.ready.notify()

    def offer(self, track, piece):
        with self.ready:
            old = self.early.get(track)
            if old is not None:
                if piece is not None and same_piece(old.piece, piece):
                    return
                old.cancelled = True
                del self.early[track]
            if piece is not None and not self.closed and not self.early_disabled:
                self.early[track] = Early(piece)
                self.ready.notify()

    def early_progress(self, candidate):
        with self.ready:
            if (candidate.cancelled or (self.required and self.first_required().job[3] is not candidate)
                    or (not self.required and (self.closed or self.drafts))):
                raise EarlyCancelled()

    def get(self):
        with self.ready:
            self.ready.wait_for(lambda: self.required or self.drafts or self.closed or
                                any(not item.started for item in self.early.values()))
            self.running_early = None
            self.queued_at = None
            if self.required:
                entry = self.first_required()
                queued, track, piece, self.running_early = entry.job
                self.remove_required(entry)
                if piece.kind != 'gap' and len(piece.samples):
                    self.audio_jobs[track].popleft()
                    self.required_samples[track] -= len(piece.samples)
                self.queued_at = queued
                self.running_since = time.perf_counter()
                self.waits.append(self.running_since - queued)
            elif self.drafts:
                track = min(self.drafts, key=lambda lane: self.drafts[lane][0])
                _, track, piece, _ = self.drafts.pop(track)
            elif self.closed:
                return None
            else:
                track, candidate = next((track, item) for track, item in self.early.items() if not item.started)
                candidate.started = True
                self.running_early = candidate
                piece = candidate.piece
                return track, piece
            return track, piece

    def done(self):
        with self.ready:
            if self.running_since is not None:
                self.execution_max = max(self.execution_max, time.perf_counter() - self.running_since)
            self.running_since = None

    def finish(self):
        with self.ready:
            self.drafts.clear()
            for candidate in self.early.values():
                candidate.cancelled = True
            self.early.clear()
            self.closed = True
            self.ready.notify_all()

    def backlog(self):
        with self.ready:
            age = time.perf_counter() - self.first_required().job[0] if self.required else 0
            return age, len(self.required)


def text(words):
    return ' '.join(word.text for word in words)


def seconds(word):
    data = asdict(word)
    data['start'] = word.start / RATE
    data['end'] = word.end / RATE if word.end is not None else None
    return data


def distribution(values):
    if not values:
        return dict(n=0, median=None, p90=None, max=None)
    return dict(n=len(values), median=round(float(np.median(values)), 3),
                p90=round(float(np.percentile(values, 90)), 3), max=round(max(values), 3))


def union(intervals):
    result = []
    for lo, hi in sorted(intervals):
        if result and lo <= result[-1][1]:
            result[-1] = (result[-1][0], max(result[-1][1], hi))
        elif hi > lo:
            result.append((lo, hi))
    return result


def uncovered(reference, covered):
    merged = union(covered)
    missing = 0.0
    for a, b in reference:
        missing += b - a - sum(max(0, min(b, d) - max(a, c)) for c, d in merged)
    return round(max(0, missing), 3)


def load_utterances(path):
    rows = json.loads(path.read_text(encoding='utf-8'))['utterances']
    if not isinstance(rows, list):
        raise ValueError('not a transcript')
    return [{**default_speaker(row), **row} for row in rows]


JOURNAL = 'transcript.jsonl'
KEPT = 'transcript-torn-'  # A journal with something that could not be read.
RECOVERY = 'recovery.json'  # What recovery could not read. It stays with the recording for good.
LOCK = '.transcript.lock'
NAME = re.compile(r'\d{8}-\d{6}-\d{9}', re.ASCII)
# Every field the program writes to the journal, with the kind of its value. A cut off line is recognised by them.
WORD = dict(text=str, start=float, end=float, other=(int, str), fixed=str)
PART = dict(utterance_id=int, track=('mic', 'system'), start=float, end=float, speech_start=float, speech_end=float, text=str,
            words=[WORD], delay_s=float, status=str, failed_chunks=int, empty_chunks=int, incomplete=bool,
            speaker=str, speaker_id=int, speaker_confidence=float, speaker_level=str,
            speaker_reason=str, speaker_manual=bool, overlap=bool, speaker_pending=bool, word_offset=int, fixed=str,
            unchecked=bool,  # The second model has not heard the phrase.
            unfinished=bool)  # A mark of sound nobody listens to: the call still goes on.
REQUIRED = {'utterance_id', 'track', 'start', 'end', 'text', 'speaker', 'overlap'}, {'text', 'start', 'end'}  # Of a part, of a word.
NULLABLE = {'end', 'speaker_id', 'speaker_confidence', 'speaker_level', 'speaker_reason'}
# A whole value as json.dumps writes it, and one cut off by the end of the text.
LETTERS = r'"(?:[^"\\\x00-\x1f]|\\(?:["\\nrtbf]|u00[01][0-9a-f]))*'
SCALARS = {
    str: (re.compile(LETTERS + '"'), re.compile(LETTERS + r'(?:\\(?:u(?:0(?:0[01]?)?)?)?)?|')),
    int: (re.compile(r'-?(?:0|[1-9][0-9]*)'), re.compile(r'-?(?:0|[1-9][0-9]*)?')),
    float: (re.compile(r'-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:e[-+]?[0-9]+)?'),
            re.compile(r'-?(?:(?:0|[1-9][0-9]*)(?:\.|(?:\.[0-9]+)?(?:e[-+]?[0-9]*)?))?')),
}


def linked(info):
    return getattr(info, 'st_reparse_tag', 0) in (stat.IO_REPARSE_TAG_SYMLINK, stat.IO_REPARSE_TAG_MOUNT_POINT)


def find_call(root, name):
    """The folder of a call, or None. Only a name made by this program and a real folder, not a link: nothing else is ours."""
    if not isinstance(name, str) or not NAME.fullmatch(name):
        return None
    folder = root / name
    try:
        info = folder.lstat()
    except (FileNotFoundError, NotADirectoryError):
        return None
    return folder if stat.S_ISDIR(info.st_mode) and not linked(info) else None


@contextmanager
def recording_lock(folder):
    # Keep the lock file in place so every process locks the same file.
    with (folder / LOCK).open('a+b') as handle:
        try:
            if os.name == 'nt':
                import msvcrt

                handle.seek(0)
                msvcrt.locking(handle.fileno(), msvcrt.LK_NBLCK, 1)
            else:
                import fcntl

                fcntl.flock(handle, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError as error:
            if error.errno not in (errno.EACCES, errno.EAGAIN, errno.EDEADLK):
                raise
            yield False
        else:
            yield True


def append_transcript(folder, groups):
    if not groups:
        return
    line = json.dumps(groups, ensure_ascii=False).encode() + b'\n'
    with (folder / JOURNAL).open('ab', buffering=0) as file:
        offset = file.tell()
        try:
            if file.write(line) != len(line):
                raise OSError('short write')
            file.flush()
        except OSError:
            with suppress(OSError):
                file.truncate(offset)
            raise


def merge_lanes(rows):
    lanes = [[row for row in rows if row['track'] == track] for track in TRACKS]
    return list(merge(*lanes, key=lambda row: (row['start'], row['track'])))


def own_file(path):
    """Is the file there? A link or anything else under its name is an error: it may lead to somebody's data."""
    try:
        info = path.lstat()
    except FileNotFoundError:
        return False
    if not stat.S_ISREG(info.st_mode) or linked(info):
        raise ValueError('not a file')
    return True


def own_part(part):
    """Does it look like a part of an utterance as this program writes it?"""
    def number(value):
        return type(value) in (int, float) and math.isfinite(value)

    return (isinstance(part, dict) and type(part.get('utterance_id')) is int and part.get('track') in TRACKS
            and number(part.get('start')) and 'end' in part and (part['end'] is None or number(part['end']))
            and all(isinstance(part.get(name), str) for name in ('text', 'speaker')) and type(part.get('overlap')) is bool
            and type(part.get('unfinished', False)) is bool and (not part.get('unfinished') or number(part.get('speech_end')))
            and isinstance(part.get('words', []), list)
            and all(isinstance(word, dict) and isinstance(word.get('text'), str) and isinstance(word.get('fixed', ''), str)
                    for word in part.get('words', [])))


class CutOff(Exception):
    """The text has ended, and everything before its end was right."""


def own_beginning(data):
    """Can these bytes be the beginning of a line of the journal? Everything up to the cut must be as the program writes it."""
    at, utterance = 0, None

    def token(*choices):
        nonlocal at
        for choice in choices:
            if text.startswith(choice, at):
                at += len(choice)
                return choice
        if any(choice.startswith(text[at:]) for choice in choices):
            raise CutOff
        raise ValueError('not a journal')

    def scalar(kind):
        nonlocal at
        whole, cut = SCALARS[kind]
        found = whole.match(text, at)
        if found and kind is not str and not math.isfinite(float(found[0])):
            raise ValueError('not a number')
        if cut.fullmatch(text, at):
            raise CutOff
        if not found:
            raise ValueError('not a journal')
        at = found.end()
        return found[0]

    def fields(kind):
        nonlocal utterance
        token('{')
        seen = set()
        while True:
            name = token(*(f'"{name}": ' for name in kind if name not in seen))[1:-3]
            seen.add(name)
            if name in NULLABLE and text.startswith('n', at):
                token('null')
            elif name == 'utterance_id':  # One in the whole group. The next token sees that no digits are left.
                utterance = scalar(int) if utterance is None else token(utterance)
            else:
                value(kind[name])
            if token(', ', '}') == '}':
                if not REQUIRED[kind is WORD] <= seen:
                    raise ValueError('not a journal')
                return

    def value(kind):
        nonlocal utterance
        if isinstance(kind, dict):
            return fields(kind)
        if isinstance(kind, list):
            token('[')
            if kind[0] is WORD and text.startswith(']', at):
                return token(']')
            while True:
                if kind[0] == [PART]:
                    utterance = None
                value(kind[0])
                if token(', ', ']') == ']':
                    return
        if kind in SCALARS:
            return scalar(kind)
        if kind is bool:
            return token('true', 'false')
        if kind == WORD['other']:
            token('[')
            value(int)
            token(', ')
            value(str)
            return token(']')
        return token(*(f'"{choice}"' for choice in kind))

    try:
        decoder = codecs.getincrementaldecoder('utf-8')()
        text = decoder.decode(data)
        half = decoder.getstate()[0]
        if half[:1] == b'\xed' and half[1:] >= b'\xa0':  # Python waits for the end of a surrogate, but no text has it.
            return False
        if half:
            text += '\ufffd'  # Half of a letter: right only where a letter may stand.
        value([[PART]])
    except CutOff:
        return True
    except ValueError:
        return False
    return at == len(text)


def own_json(text):
    """A field written twice is not ours, and only the last value would be left of it."""
    def unique(pairs):
        if len(dict(pairs)) != len(pairs):
            raise ValueError('written twice')
        return dict(pairs)

    return json.loads(text, object_pairs_hook=unique)


def own_line(line):
    """The utterances of a whole line of the journal. ValueError when it is not one."""
    try:
        data = own_json(line)
    except RecursionError as error:
        raise ValueError('not a journal') from error
    if not isinstance(data, list) or not data:
        raise ValueError('not a journal')
    for parts in data:
        if (not isinstance(parts, list) or not parts or not all(map(own_part, parts))
                or len({part['utterance_id'] for part in parts}) != 1):
            raise ValueError('not a journal')
    return data


OWN_START = re.compile(rb'\[\[\{"utterance_id": [0-9]+, "track": "(?:mic|system)", "')


def own_damage(line):
    """Was the last line, which has its end but cannot be read, written by this program? Before a whole line there is nothing to ask."""
    zero = line.find(b'\0')
    return bool(OWN_START.match(line)) or own_beginning(line if zero < 0 else line[:zero])


def until(groups):
    return max((max(part['end'] or part['start'], part.get('speech_end') or 0) for parts in groups.values() for part in parts), default=0.0)


@dataclass
class Unfinished:
    """What is left of a call that was cut off."""

    rows: list | None  # None when the saved ones are right.
    lost: list  # For every line that cannot be read: where the text before it ends, in seconds.
    until: float  # Where all the text ends.


def unfinished(folder):
    """Only reads; ValueError when the files do not look like ours."""
    groups = {}
    if own_file(folder / 'session.json'):
        saved = own_json((folder / 'session.json').read_text(encoding='utf-8'))
        if not isinstance(saved, dict) or not isinstance(saved.get('utterances'), list):
            raise ValueError('not a transcript')
        for row in saved['utterances']:
            row = {**default_speaker(row), **row}
            if not own_part(row):
                raise ValueError('not a transcript')
            groups.setdefault(row['utterance_id'], []).append(row)
    lines = (folder / JOURNAL).read_bytes().split(b'\n')
    tail = lines.pop()
    with suppress(ValueError):
        own_json(tail)
        lines.append(tail)  # Only the end of the line was not written.
        tail = b''
    lost, doubtful = [], []
    whole = False
    for line in lines:
        try:
            data = own_line(line)
        except ValueError:
            lost.append(round(until(groups), 2))
            doubtful.append(line)
            continue
        whole = True
        doubtful.clear()  # Only this program writes here line after line, so what stands before its line was its own too.
        for parts in data:
            groups[parts[0]['utterance_id']] = parts
    if tail:
        lost.append(round(until(groups), 2))
    # Windows may leave zeros instead of the last bytes after a power cut. Alone they prove nothing.
    if not groups or not all(map(own_damage, doubtful)) or tail and not own_beginning(tail.rstrip(b'\0') if whole else tail):
        raise ValueError('not a journal')
    rows = None
    if whole:
        ordered = sorted(groups.values(), key=lambda p: (p[0]['start'], p[0]['track'], p[0]['utterance_id']))
        rows = merge_lanes([{**part, 'speaker_pending': False} for parts in ordered for part in parts])
    return Unfinished(rows, lost, until(groups))


def sound_length(folder):
    """Seconds of sound by the sizes of the files: after a sudden end their headers are old."""
    seconds = 0.0
    for track in TRACKS:
        with suppress(OSError):
            seconds = max(seconds, ((folder / f'{track}.wav').stat().st_size - 44) / 2 / RATE)
    return seconds


def track_length(path):
    """Seconds of a track as this program writes it, or None: no file, only in the cloud, or damaged. Nothing is downloaded."""
    header = WaveOutput.header
    try:
        info = path.lstat()
        if not own_file(path) or getattr(info, 'st_file_attributes', 0) & AWAY:
            return None
        with path.open('rb') as file:
            riff, _, kind, fmt, fmt_size, pcm, channels, rate, _, _, bits, chunk, length = header.unpack(file.read(header.size))
            payload = os.fstat(file.fileno()).st_size - header.size
    except (OSError, ValueError, struct.error):
        return None
    ours = (riff, kind, fmt, fmt_size, pcm, channels, rate, bits, chunk) == (b'RIFF', b'WAVE', b'fmt ', 16, 1, 1, RATE, 16, b'data')
    # The header is written after the sound, so it may say less than there is, never more.
    return payload // 2 / RATE if ours and length <= payload else None


def finish_marks(folder, rows):
    """A mark of the failed detector goes on to the end of its own track. Returns where the marks end whose track cannot tell it.

    Words, their times and ordinary gaps are left alone.
    """
    open_ends = []
    for row in rows:
        if not row.get('unfinished'):
            continue
        length = track_length(folder / f"{row['track']}.wav")
        if length is None:
            open_ends.append(round(row['speech_end'], 2))
            continue
        del row['unfinished']
        row['speech_end'] = max(row['speech_end'], length)
        if not row.get('words') and not row['text']:
            row['end'] = row['speech_end']
    return open_ends


def was_finished(folder):
    """Was all the text of the call saved once? Then the silence at its end is only silence."""
    from recording_info import read_info

    with suppress(OSError, ValueError, TypeError, AttributeError):
        if read_info(folder, from_file=False).get('length_s') is not None:
            return True
    return (folder / 'metrics.json').exists()


def read_recovery(folder):
    """What could not be read in this recording, or None. A damaged note still says that something was lost."""
    unknown = dict(journals={}, text_until_s=None, sound_s=None, unknown=True)

    def number(value):
        return type(value) in (int, float) and math.isfinite(value) and value >= 0

    try:
        data = json.loads((folder / RECOVERY).read_bytes())
    except FileNotFoundError:
        return None
    except (OSError, ValueError, RecursionError):
        return unknown
    if (not isinstance(data, dict) or data.get('version') != 1 or not isinstance(data.get('journals'), dict)
            or not all(isinstance(places, list) and all(map(number, places)) for places in data['journals'].values())
            or not all(data.get(name) is None or number(data[name]) for name in ('text_until_s', 'sound_s'))
            or not isinstance(data.get('marks', []), list) or not all(map(number, data.get('marks', [])))):
        return unknown
    return dict(journals=data['journals'], text_until_s=data.get('text_until_s'), sound_s=data.get('sound_s'), unknown=data.get('unknown') is True,
                **({'marks': data['marks']} if data.get('marks') else {}))


def note_recovery(folder, found, journal, open_ends):
    """Before anything else is changed. The same journal is noted once, however many times recovery starts again."""
    note = read_recovery(folder) or dict(journals={}, text_until_s=None, sound_s=None, unknown=False)
    before = json.dumps(note)
    if open_ends:
        note['marks'] = open_ends  # Nobody knows where these places end: the recording is not whole.
    if found.lost:
        note['journals'].setdefault(journal, found.lost)  # After a half done recovery the saved text would move the places.
    sound = sound_length(folder)
    if not was_finished(folder) and (found.lost or sound - found.until >= SILENT_END_S):
        note.update(text_until_s=round(found.until, 2), sound_s=round(max(sound, found.until), 2))
    if json.dumps(note) != before:
        store_json(folder / RECOVERY, dict(version=1, **note))


def store_json(path, data):
    """Whole or not at all, and never into a file that is there already: it may be another name of somebody's data."""
    text = json.dumps(data, ensure_ascii=False)
    part = path.with_name(f'{path.name}.{uuid4().hex}.part')
    file = part.open('x', encoding='utf-8')
    made = os.fstat(file.fileno())
    try:
        with file:
            file.write(text)
            file.flush()
            os.fsync(file.fileno())
        part.replace(path)
    except BaseException:
        with suppress(OSError):  # Only the file made here, not another one under its name.
            if os.path.samestat(os.lstat(part), made):
                part.unlink()
        raise


def keep_journal(path, name):
    path.replace(path.with_name(name))


def recover_recordings(root):
    try:
        names = os.listdir(root)
    except FileNotFoundError:
        return
    except OSError as error:
        yield 'error', type(error).__name__
        return
    for name in names:
        try:
            folder = find_call(root, name)
            if folder is None or not own_file(folder / JOURNAL):
                continue
            if not own_file(folder / LOCK):
                unfinished(folder)  # Even the lock file appears only in a folder that is surely ours.
            with recording_lock(folder) as owned:
                if not owned or not own_file(folder / JOURNAL):
                    continue
                found = unfinished(folder)
                kept = f'{KEPT}{hashlib.sha256((folder / JOURNAL).read_bytes()).hexdigest()[:32]}.jsonl'
                open_ends = finish_marks(folder, found.rows or [])
                note_recovery(folder, found, kept, open_ends)
                if found.rows is not None:
                    write_transcript(folder, found.rows)
                if found.lost:  # What was not read is not shown, but it is not thrown away either.
                    keep_journal(folder / JOURNAL, kept)
                else:
                    (folder / JOURNAL).unlink()
                from recording_info import read_info
                try:
                    title = read_info(folder)['title']
                except (OSError, ValueError, TypeError):
                    title = None
                yield 'recovered', folder.name, title
        except Exception as error:
            yield 'error', type(error).__name__


def write_transcript(folder, rows):
    # Stage both versions before replacing either destination. Retain the old
    # JSON until the TXT replacement succeeds so a failed edit can be retried.
    stage = folder / f'.transcript-{uuid4().hex}'
    stage.mkdir()
    backup = stage / 'previous.json'
    keep_backup = False
    try:
        payloads = {
            'session.json': json.dumps({'sample_rate': RATE, 'utterances': rows}, ensure_ascii=False, indent=2),
            'session.txt': ''.join(
                f"[{r['start']:08.2f}] {r['speaker']}{' (наложение)' if r['overlap'] else ''}: "
                f"{shown_text(r) or 'не распознано'}\n" for r in rows),
        }
        for name, value in payloads.items():
            with (stage / name).open('w', encoding='utf-8') as file:
                file.write(value)
                file.flush()
                os.fsync(file.fileno())
        json_path = folder / 'session.json'
        if json_path.exists():
            shutil.copyfile(json_path, backup)
        (stage / 'session.json').replace(json_path)
        try:
            (stage / 'session.txt').replace(folder / 'session.txt')
        except OSError:
            try:
                if backup.exists():
                    backup.replace(json_path)
                else:
                    json_path.unlink()
            except OSError:
                keep_backup = True
                raise
            raise
    finally:
        if not keep_backup:
            with suppress(OSError):
                backup.unlink(missing_ok=True)
                (stage / 'session.json').unlink(missing_ok=True)
                (stage / 'session.txt').unlink(missing_ok=True)
                stage.rmdir()


def new_recording_folder(root):
    stamp = time.strftime('%Y%m%d-%H%M%S') + f'-{time.time_ns() % 1_000_000_000:09d}'
    folder = root / stamp
    folder.mkdir(parents=True)
    return folder


class Session:
    def __init__(self, settings, sources, *, duration=None, models=None, diar_factory=None, reference=None, recorder=None, early=True):
        self.settings = settings
        self.sources = sources
        self.recorder = recorder
        self.duration = duration
        self.models = models
        self.second = None
        self.checking = set()  # Utterances the second model has not heard yet.
        self.unchecked = set()  # And the ones it never will.
        self.events = SimpleQueue()
        self.audio = BoundedAudio()
        self.jobs = Jobs()
        self.jobs.early_disabled = not early
        self.latency_parts = {name: [] for name in ('waiting', 'queue', 'recognition', 'rest')}
        self.stats = {}
        self.progress = dict.fromkeys(TRACKS, 0)
        self.results = []
        self.unheard = {}  # {track: the row of the sound the detector has not listened to}
        self.diar_factory = diar_factory
        self.reference = reference
        self.diar_state = 'pending' if diar_factory or settings.get('diarization_models') else 'off'
        self.diar_audio = BoundedAudio(track='system', label='диаризации')
        self.diar_abort = threading.Event()
        self.diar_feed_lock = threading.Lock()
        self.diar_edge = 0
        self.diar_progress = 0
        self.diar_loaded = False
        self.diar_errors = 0
        self.stages = {name: dict(state='waiting', done=0, total=0) for name, used in (
            ('speech', models is None), ('text', models is None), ('speakers', self.diar_state != 'off')) if used}
        self.peaks = dict.fromkeys(TRACKS, 0.0)
        self.written = dict.fromkeys(TRACKS, 0)
        self.timeline = SpeakerTimeline()
        self.labels = {}
        self.part_ends = {}
        self.assignments = {}
        self.pins = {}
        self.named_spans = {}
        self.fixes = {}  # {utterance: {index of a word: what a person has written instead}}
        self.first_manual_id = self.next_manual_id = -1
        self.speaker_history = []
        self.pending_labels = {}
        self.label_delay = []
        self.label_after_text = []
        self.numbered_label_delay = []
        self.numbered_rows = set()
        self.recluster_times = []
        self.finalize_s = None
        self.online_spans = None
        self.manual_revisions = 0
        self.lock = threading.Lock()
        self.covered = {track: [] for track in TRACKS}
        self.max_backlog = 0
        self.max_vad_lag = 0
        self.errors = 0
        self.vad_stalled = False
        self.device = None
        self.recording = True
        self.text_finalized = False
        self.saved = False
        self.folder = new_recording_folder(settings['recordings'])
        self.process = psutil.Process()
        self.initial_available = psutil.virtual_memory().available
        self.clock = Clock(duration)
        self.cpu_start = self.process.cpu_times()
        self.cpu_percent = []
        self.worker = threading.Thread(target=self.run_recording, name='session')
        self.worker.start()

    def stop(self):
        self.clock.stop()

    def status(self):
        age, pending = self.jobs.backlog()
        end, _ = self.clock.target()
        vad_lag = max(0, end - min(self.progress.values())) / RATE
        return age, pending, vad_lag

    def stage(self, name, state, done=0, total=0):
        if name in self.stages:
            self.stages[name] = dict(state=state, done=done, total=total)
            self.events.put(('stage', name))

    def meter(self, track, block, written):
        """Remember the loudest sample until the next reading, and how much audio is in the file."""
        peak = float(np.abs(block.astype(np.int32)).max()) / 32768 if len(block) else 0.0
        self.peaks[track] = max(self.peaks[track], peak)
        self.written[track] += written

    def take_levels(self):
        levels, self.peaks = self.peaks, dict.fromkeys(TRACKS, 0.0)
        return {track: round(level, 4) for track, level in levels.items()}

    def feed_diarization(self, samples):
        with self.diar_feed_lock:
            if not self.diar_abort.is_set():
                self.diar_audio.put(samples)

    def label_ready(self, row):
        stamp = max((w['start'] for w in row['words']), default=row['speech_start'])
        return (round(stamp * RATE) < self.diar_edge and round(row['speech_end'] * RATE) <= self.diar_edge
                or self.diar_state == 'done')

    def revise(self, row, measured=False):
        key = row['utterance_id']
        parts = self.timeline.partition(row, raw=True)
        previous = self.labels[key]
        self.labels[key] = parts
        visible = ('start', 'end', 'speaker_id', 'speaker_level', 'speaker_reason', 'overlap', 'speaker_pending')
        if [tuple(p[k] for k in visible) + (len(p['words']),) for p in parts] != [
                tuple(p[k] for k in visible) + (len(p['words']),) for p in previous]:
            self.emit_utterance('speaker_update', key, self.speaker_parts(key))
        delay = max(0.0, time.perf_counter() - self.clock.started - row['speech_end'])
        if measured:
            self.label_delay.append(delay)
            self.label_after_text.append(max(0.0, delay - row['delay_s']))
        if key not in self.numbered_rows and any(part['speaker_id'] is not None for part in parts):
            self.numbered_rows.add(key)
            self.numbered_label_delay.append(delay)

    def apply_revision(self, spans, final=False):
        self.timeline.replace(spans)
        for row in self.results:
            # Nobody can say who speaks where nobody has listened.
            if row['track'] == 'system' and row['utterance_id'] not in self.pending_labels and (row['words'] or row is not self.unheard.get('system')):
                self.revise(row)
        self.publish_labels(final=final)

    def recluster(self, engine):
        with self.lock:
            preferred = self.timeline.manual.copy()
        return engine.recluster(preferred=preferred)

    def fail_diarization(self):
        self.diar_abort.set()
        with self.lock:
            if self.diar_state not in ('pending', 'refining'):
                return
            self.diar_state = 'failed'
            self.diar_errors += 1
            self.events.put(('speaker_failure', None))
            for key, row in self.pending_labels.items():
                self.labels[key] = [default_speaker(row)]
                self.emit_utterance('speaker_update', key, self.speaker_parts(key))
            self.pending_labels.clear()

    def push_diarization(self, engine, pcm, final=False):
        for edge, spans in engine.push(pcm, final=final):
            self.diar_progress += 1
            replacement = None
            if not final and getattr(engine, 'revision_due', False):
                started = time.perf_counter()
                replacement = self.recluster(engine)
            with self.lock:
                if self.diar_abort.is_set():
                    return
                if replacement is not None:
                    self.recluster_times.append(time.perf_counter() - started)
                self.diar_edge = edge
                if replacement is None:
                    self.timeline.extend(spans)
                    self.publish_labels()
                else:
                    self.apply_revision(replacement)

    def diarize(self):
        self.stage('speakers', 'loading')
        self.diar_audio.loading()
        try:
            engine = (self.diar_factory() if self.diar_factory else OnlineDiarization(
                DiarizationModels(self.settings['diarization_models'], self.settings.get('diarization_threads', 2)),
                **self.settings.get('diarization_options', {})))
            with self.lock:
                if self.diar_abort.is_set():
                    return
                self.diar_loaded = True
                self.diar_audio.loaded()
                self.stage('speakers', 'ready')
            while not self.diar_abort.is_set():
                pcm = self.diar_audio.get()
                self.diar_progress += 1
                if isinstance(pcm, Gap):
                    remaining = pcm.end - pcm.start
                    while remaining > 0 and not self.diar_abort.is_set():
                        size = min(remaining, RATE)
                        remaining -= size
                        self.diar_progress += 1
                        self.push_diarization(engine, np.zeros(size, dtype=np.int16))
                    continue
                if pcm is None:
                    finalized_at = time.perf_counter()
                    with self.lock:
                        if self.diar_abort.is_set():
                            break
                        if self.reference is not None:
                            self.online_spans = list(self.timeline.spans)
                        self.diar_state = 'refining'
                        self.events.put(('speaker_finalize', None))
                self.push_diarization(engine, pcm if pcm is not None else EMPTY_PCM, final=pcm is None)
                if pcm is None:
                    replacement = (self.recluster(engine) if hasattr(engine, 'recluster') and
                                   not self.diar_abort.is_set() else None)
                    with self.lock:
                        if not self.diar_abort.is_set():
                            if replacement is None:
                                self.publish_labels(final=True)
                            else:
                                self.apply_revision(replacement, final=True)
                            self.finalize_s = time.perf_counter() - finalized_at
                            self.diar_state = 'done'
                            return
        except Exception as error:
            if not self.diar_abort.is_set():
                self.stage('speakers', 'failed')
                self.events.put(('speaker_error', say('core.session.speakers-stopped', error=type(error).__name__)))
                self.fail_diarization()
        finally:
            self.clear_diar_audio()

    def clear_diar_audio(self):
        with self.diar_feed_lock:
            self.diar_abort.set()
        with suppress(Empty):
            while True:
                self.diar_audio.get_nowait()

    def publish_labels(self, final=False):
        ready = [key for key, row in self.pending_labels.items() if final or self.label_ready(row)]
        for key in ready:
            self.revise(self.pending_labels[key], measured=True)
            del self.pending_labels[key]

    def speakers(self):
        with self.lock:
            ids = {self.timeline.resolve(i) for i in range(self.first_manual_id, self.next_manual_id, -1)}
            ids.update(self.timeline.resolve(i) for i in self.timeline.manual)
            ids.update(self.timeline.resolve(i) for offsets in self.assignments.values()
                       for i in offsets.values() if i is not None)
            counts = dict.fromkeys(ids, 0)
            for key in self.labels:
                for part in self.speaker_parts(key):
                    if (speaker := part['speaker_id']) is not None:
                        counts[speaker] = counts.get(speaker, 0) + 1
            speakers = {i: (self.timeline.label(i), counts[i]) for i in sorted(counts, key=lambda i: (i < 0, abs(i)))}
            return speakers, bool(self.speaker_history)

    def speaker_parts(self, key):
        """Project manual changes onto the automatic parts by original word index."""
        overrides = self.assignments.get(key, {})
        pins = self.pins.get(key, {})
        offset = 0
        parts = []
        previous_edit = None
        history = [(speaker, timeline) for speaker, (revision, timeline) in self.named_spans.items()
                   if revision != self.timeline.revision]
        for base in self.labels[key]:
            words = base['words']
            end = offset + max(1, len(words))
            if history:
                historical = {}
                for index, stamp in enumerate([w['start'] for w in words] or [base['speech_start']], offset):
                    sample = round(stamp * RATE)
                    for speaker, timeline in history:
                        span = timeline.at(sample)
                        if span.start <= sample < span.end:
                            historical[index] = speaker
                            break
                pins = {**historical, **pins}
            while offset < end:
                start = offset
                manual = start in overrides or start in pins
                raw = overrides.get(start, pins.get(start, base['speaker_id']))
                offset += 1
                while offset < end and (offset in overrides or offset in pins,
                                        overrides.get(offset, pins.get(offset, base['speaker_id']))) == (manual, raw):
                    offset += 1
                part = {**base, 'word_offset': start}
                if words and offset - start != len(words):
                    first = start - (end - len(words))
                    subset = words[first:first + offset - start]
                    part.update(words=subset, start=subset[0]['start'], end=subset[-1]['end'],
                                text=' '.join(word['text'] for word in subset))
                speaker = self.timeline.resolve(raw)
                if manual or speaker is not None:
                    suffix = '?' if not manual and part['speaker_level'] == 'weak' else ''
                    part.update(speaker_id=speaker, speaker=self.timeline.label(speaker) + suffix,
                                speaker_manual=manual or speaker in self.timeline.manual)
                if manual:
                    part.update(speaker_confidence=None, speaker_reason=None, speaker_pending=False,
                                speaker_level='certain' if speaker is not None else 'unknown')
                if manual and previous_edit == (manual, raw) and words:
                    prior = parts[-1]
                    prior.update(end=part['end'], words=prior['words'] + part['words'],
                                 text=prior['text'] + ' ' + part['text'],
                                 overlap=prior['overlap'] or part['overlap'])
                else:
                    parts.append(part)
                previous_edit = (manual, raw)
        return self.marked(key, applied(parts, self.fixes.get(key)))

    def marked(self, key, parts):
        """Until the check is over, the saved phrase says that there was none: the program may not live to its end."""
        return [{**part, 'unchecked': True} for part in parts] if key in self.checking or key in self.unchecked else parts

    def spoken_parts(self, key):
        """The parts of an utterance nobody divides between speakers, as the model gave them."""
        return [default_speaker(row) for row in self.results if row['utterance_id'] == key]

    def shown_parts(self, key):
        return self.speaker_parts(key) if key in self.labels else self.marked(key, applied(self.spoken_parts(key), self.fixes.get(key)))

    def speaker_state(self):
        return (self.timeline.names.copy(), self.timeline.aliases.copy(), self.timeline.manual.copy(),
                self.assignments.copy(), self.pins.copy(), self.named_spans.copy(), self.next_manual_id, self.fixes)

    def restore_speakers(self, state):
        (self.timeline.names, self.timeline.aliases, self.timeline.manual,
         self.assignments, self.pins, self.named_spans, self.next_manual_id, self.fixes) = state

    def pin_speakers(self, previous, speakers):
        for key, parts in previous.items():
            pinned = self.pins.get(key, {}).copy()
            for part in parts:
                speaker = part['speaker_id']
                if speaker in speakers:
                    start = part['word_offset']
                    indices = range(start, start + max(1, len(part['words'])))
                    for index in indices:
                        pinned.setdefault(index, speaker)
            if pinned:
                self.pins[key] = pinned

    def commit_speakers(self, before, previous):
        updates = {key: parts for key, old in previous.items() if (parts := self.shown_parts(key)) != old}
        try:
            with ExitStack() as locks:
                if not self.recording and not locks.enter_context(recording_lock(self.folder)):
                    raise BlockingIOError()
                append_transcript(self.folder, list(updates.values()))
                if self.text_finalized or not self.recording:
                    self.save_text(final=True)
        except OSError:
            self.restore_speakers(before)
            raise
        for key, parts in updates.items():
            self.remember_part_ends(key, parts)
            self.tell('speaker_update', key, parts)
        self.manual_revisions += 1
        return updates

    def edit_speaker(self, speaker=None, *, name=None, into=None, anchor=None, new=False):
        with self.lock:
            before = self.speaker_state()
            previous = {key: self.speaker_parts(key) for key in self.labels}
            if anchor is not None:
                key, index = anchor
                part = next((p for p in previous.get(key, ()) if p['word_offset'] <= index <
                             p['word_offset'] + max(1, len(p['words']))), None)
                if part is None:
                    return False
                if new:
                    into = self.next_manual_id
                    self.next_manual_id -= 1
                    self.timeline.names[into] = f'Новый собеседник {abs(into)}'
                end = part['word_offset'] + max(1, len(part['words']))
                end = min(end, self.part_ends.get(key, {}).get(index, end))
                target = self.timeline.resolve(into)
                overrides = self.assignments.get(key, {}).copy()
                indices = range(index, end)
                if all(i in overrides and overrides[i] == target for i in indices):
                    return False
                overrides.update(dict.fromkeys(indices, target))
                self.assignments[key] = overrides
            elif speaker is None:
                return False
            elif name is not None:
                name = ' '.join(name.split())
                if not name or name == self.timeline.label(self.timeline.resolve(speaker)):
                    return False
                speaker = self.timeline.resolve(speaker)
                self.pin_speakers(previous, {speaker})
                if speaker not in self.named_spans:
                    timeline = SpeakerTimeline()
                    timeline.replace([span for span in self.timeline.spans
                                      if self.timeline.resolve(span.speaker) == speaker])
                    self.named_spans[speaker] = (self.timeline.revision, timeline)
                self.timeline.rename(speaker, name)
            else:
                pair = {self.timeline.resolve(speaker), self.timeline.resolve(into)}
                if into is None or not self.timeline.merge(speaker, into):
                    return False
                self.pin_speakers(previous, pair)
            updates = self.commit_speakers(before, previous)
            automatic = {key: self.labels[key] for key in updates if key not in self.pending_labels}
            self.speaker_history.append((before, automatic))
            return True

    def fix_text(self, key, index, text):
        """Show `text` in the part that has this word. None returns what the model heard."""
        with self.lock:
            parts, offset = self.shown_parts(key), 0
            for part in parts:
                size = max(1, len(part['words']))
                if offset <= index < offset + size:
                    break
                offset += size
            else:
                return False
            # The person may see a shorter part than there is now.
            end = min(offset + size, self.part_ends.get(key, {}).get(index, offset + size))
            heard = part['words'][index - offset:end - offset]
            if text is None:
                fresh = {}
            elif heard:
                fresh = {index + place: value for place, value in corrections(heard, text).items()}
            else:
                fresh = {} if text == part['text'] else {index: text}
            present = self.fixes.get(key, {})
            words = {offset + place: word['text'] for place, word in enumerate(part['words'])}
            wanted = {place: value for place, value in present.items() if not index <= place < end
                      or text is not None and value == words.get(place)} | fresh  # Confirmed words stay confirmed.
            if wanted == present:
                return False
            before = self.speaker_state()
            self.fixes = {**self.fixes, key: wanted}
            self.commit_speakers(before, {key: parts})
            self.speaker_history.append((before, {}))
            return True

    def settle_doubt(self, key, index, other):
        """A person has chosen between the two models: the words stay as they are, or the variant takes their place."""
        with self.lock:
            parts = self.shown_parts(key)
            words = [word for part in parts for word in part['words']]
            if not 0 <= index < len(words) or 'other' not in words[index] or key in self.checking:
                return False
            count, variant = words[index]['other']
            group = words[index:index + count]
            if len(group) < count or any('fixed' in word for word in group):
                return False
            fresh = {index + n: (variant if not n else '') if other else word['text'] for n, word in enumerate(group)}
            before = self.speaker_state()
            self.fixes = {**self.fixes, key: {**self.fixes.get(key, {}), **fresh}}
            self.commit_speakers(before, {key: parts})
            self.speaker_history.append((before, {}))
            return True

    def undo_speaker(self):
        with self.lock:
            if not self.speaker_history:
                return False
            before = self.speaker_state()
            state, automatic = self.speaker_history[-1]
            previous = {key: self.shown_parts(key) for key in dict.fromkeys([*self.labels, *self.fixes, *state[-1]])}
            current = {key: self.labels[key] for key in automatic}
            self.restore_speakers(state)
            self.labels.update(automatic)
            self.extend_labels()
            try:
                self.commit_speakers(before, previous)
            except OSError:
                self.labels.update(current)
                raise
            self.speaker_history.pop()
            return True

    def analyze(self, vad):
        calls = ModelCalls(self.clock) if vad is not None else None
        try:
            self.analyze_tracks(vad, calls)
        finally:
            if calls is not None:
                calls.close()

    def analyze_tracks(self, vad, calls):
        segments = {track: Segmenter(vad, lambda piece, track=track: self.jobs.put(track, piece),
                                     probabilities=lambda pcm: calls.call(vad.probabilities, pcm),
                                     final_clock=time.perf_counter)
                    for track in TRACKS} if vad else {}
        finished = set()
        tails = dict.fromkeys(TRACKS, 0)
        unavailable = {} if vad else dict.fromkeys(TRACKS, 0)  # {track: where nobody listens from}
        marked = {}

        def lose(track, error):
            unavailable[track] = segments.pop(track).give_up()
            if isinstance(error, ModelStalled):
                if not self.vad_stalled:
                    self.text_lost(say('core.session.detector-silent-live'), say('core.session.detector-silent'))
                self.vad_stalled = True
            else:
                self.failure(say('core.session.track-detector-stopped', track=shown(track)), error)
            self.jobs.offer(track, None)

        while len(finished) < len(TRACKS):
            track, samples = self.audio.get()
            if isinstance(samples, Gap):
                gap = samples
                tails[track] = max(tails[track] + gap.end - gap.start, gap.end)
                self.progress[track] = max(self.progress[track], gap.end)
                if track in segments:
                    segment = segments[track]
                    try:
                        segment.skip(gap.end)
                        self.progress[track] = segment.edge
                        self.jobs.put(track, Piece('gap', gap.start, EMPTY_PCM, gap.start, gap.end, None))
                        self.jobs.offer(track, None)
                    except Exception as error:
                        lose(track, error)
                elif track not in unavailable:
                    self.jobs.put(track, Piece('gap', gap.start, EMPTY_PCM, gap.start, gap.end, None))
                continue
            if samples is None:
                finished.add(track)
            else:
                tails[track] += len(samples)
            if track in segments:
                segment = segments[track]
                try:
                    segment.push(samples if samples is not None else EMPTY_PCM, final=samples is None)
                    self.progress[track] = segment.edge
                    if not self.jobs.early_disabled:
                        self.jobs.offer(track, segment.candidate() if samples is not None else None)
                except Exception as error:
                    lose(track, error)
            if track in unavailable:
                self.progress[track] = tails[track]  # Nothing is late: this sound waits for nobody.
                start = unavailable[track]
                before = marked.get(track, start)
                # The mark is in the journal at once and grows: the program may not live to the end of the call.
                if before < tails[track] and (samples is None or track not in marked or tails[track] - before >= MARK_EVERY):
                    marked[track] = tails[track]
                    self.jobs.put(track, Piece('unavailable', start, EMPTY_PCM, start, tails[track], None))

    def decode(self, model):
        calls = ModelCalls(self.clock, late=self.text_late) if model is not None else None
        try:
            self.decode_jobs(model, calls)
        finally:
            if calls is not None:
                with calls.lock:
                    calls.wait(False)  # Nothing is left that the model has not heard.
                    calls.close()

    def decode_jobs(self, model, calls):
        previous = {track: [] for track in TRACKS}
        bounds = {track: None for track in TRACKS}
        after_gap = dict.fromkeys(TRACKS, 0)
        drafts = {track: (0, 0, []) for track in TRACKS}
        preview = {track: [] for track in TRACKS}
        failed = dict.fromkeys(TRACKS, 0)
        empty = dict.fromkeys(TRACKS, 0)
        silent = dict.fromkeys(TRACKS, 0)
        pending = deque()
        while True:
            if pending:
                track, piece, owns_job, queued, candidate = pending.popleft()
            else:
                job = self.jobs.get()
                if job is None:
                    break
                track, piece = job
                owns_job = True
                candidate = self.jobs.running_early
                queued = self.jobs.queued_at
            if candidate is not None and queued is None:
                if model is not None and not self.clock.target()[1]:
                    try:
                        def progress(candidate=candidate):
                            calls.progress()
                            self.jobs.early_progress(candidate)

                        progress()
                        kwargs = {'progress': progress} if isinstance(model, Recognizer) else {}
                        candidate.decoding_from = time.perf_counter()
                        words = calls.call(model.decode, piece.samples, piece.origin, speculative=True, **kwargs)
                        candidate.decoding_until = time.perf_counter()
                        self.jobs.early_progress(candidate)
                        candidate.words = words
                    except ModelStalled:
                        # A native call may still be running. The same worker serializes the retry.
                        with self.jobs.ready:
                            candidate.cancelled = True
                            self.jobs.early_disabled = True
                            for item in self.jobs.early.values():
                                item.started = True
                    except EarlyCancelled:
                        candidate.cancelled = True
                    except Exception:
                        pass
                continue
            if piece.kind == 'gap' and bounds[track] is not None:
                start, end = bounds[track]
                pending.appendleft((track, piece, owns_job, queued, candidate))
                pending.appendleft((track, Piece('flush', 0, EMPTY_PCM, start, end, None),
                                    False, time.perf_counter(), None))
                continue
            if piece.kind == 'unavailable' and track in self.unheard:
                with self.lock:
                    self.extend_unheard(track, piece.speech_end / RATE)
                self.jobs.done()
                continue
            gap = piece.kind == 'gap'
            flush = piece.kind == 'flush'
            speech_start = piece.speech_start if gap else max(piece.speech_start, after_gap[track])
            if gap:
                after_gap[track] = max(after_gap[track], piece.speech_end)
            recognition_start = time.perf_counter()
            if gap:
                current = []
            elif flush:
                current = previous[track]
                previous[track] = []
            else:
                try:
                    if model is None or piece.kind == 'unavailable':
                        raise RuntimeError(say('core.session.model-not-loaded'))
                    kwargs = {'progress': calls.progress} if isinstance(model, Recognizer) else {}
                    current = (candidate.words if candidate is not None and candidate.words is not None else
                               calls.call(model.decode, piece.samples, piece.origin, **kwargs))
                    if piece.kind != 'draft':
                        self.covered[track].append((piece.origin / RATE, (piece.origin + len(piece.samples)) / RATE))
                        if not current and (piece.seam is None or piece.speech_end > piece.seam):
                            empty[track] += 1
                except ModelStalled:
                    self.model_lost(calls)
                    model = None
                    failed[track] += piece.kind != 'draft'
                    current = []
                except Exception as error:
                    if piece.kind != 'draft':
                        failed[track] += 1
                        if model is not None and piece.kind != 'unavailable':
                            self.failure(say('core.session.track-transcribing-failed', track=shown(track)), error)
                    current = []
            if current and piece.kind in ('split', 'final'):
                current, missed, model = self.hear_again(model, calls, piece, current)
                silent[track] += missed
            if self.second is not None and piece.kind in ('split', 'final'):
                self.second.hold(track, piece)
            recognition_end = time.perf_counter()
            recognized = bool(current)
            if piece.kind == 'draft':
                last_start, last_end, last_words = drafts[track]
                if last_words and piece.origin > last_start:
                    overlap = max(0, last_end - piece.origin)
                    current = stitch(last_words, current, piece.origin + min(OVERLAP, overlap // 2))
                drafts[track] = (piece.origin, piece.origin + len(piece.samples), current)
            else:
                drafts[track] = (0, 0, [])
            combined = stitch(previous[track], current, piece.seam)
            if piece.kind == 'split':
                previous[track] = combined
                start, end = bounds[track] or (speech_start, piece.speech_end)
                bounds[track] = (min(start, speech_start), max(end, piece.speech_end))
                if recognized:
                    preview[track] = []
            if piece.kind in ('split', 'draft'):
                if combined:
                    if piece.kind == 'draft' and recognized:
                        preview[track] = combined
                    self.events.put(('draft', (track, text(combined))))
            else:
                using_preview = not recognized and not gap and not flush and bool(preview[track])
                if using_preview:
                    combined = preview[track]
                row_failed = 0 if gap else failed[track]
                row_empty = 0 if gap else empty[track]
                row_incomplete = True if gap else bool(using_preview or failed[track] or empty[track] or silent[track])
                final = dict(track=track, start=(combined[0].start if combined else speech_start) / RATE,
                             end=(combined[-1].end / RATE if combined and combined[-1].end is not None else None),
                             speech_start=speech_start / RATE, speech_end=piece.speech_end / RATE,
                             text=text(combined), words=[seconds(word) for word in combined],
                             delay_s=max(0.0, time.perf_counter() - self.clock.started - piece.speech_end / RATE),
                             status='ok' if combined else 'unrecognized', failed_chunks=row_failed,
                             empty_chunks=row_empty, incomplete=row_incomplete)
                unheard = piece.kind == 'unavailable'
                if unheard and not combined:
                    final['end'] = final['speech_end']  # Not a phrase of unknown length: all of this place is without text.
                delay = final['delay_s']
                confirmed = piece.confirmed_at if piece.confirmed_at is not None else queued
                waiting = min(delay, max(0, confirmed - self.clock.started - piece.speech_end / RATE))
                queue = min(delay - waiting, max(0, self.jobs.running_since - queued))
                recognition = min(delay - waiting - queue, recognition_end - recognition_start)
                if candidate is not None and candidate.words is not None:
                    recognition = min(queue, max(0, candidate.decoding_until - max(queued, candidate.decoding_from)))
                    queue -= recognition
                parts = dict(waiting=waiting, queue=queue, recognition=recognition,
                             rest=max(0, delay - waiting - queue - recognition))
                for name, value in parts.items():
                    self.latency_parts[name].append(value)
                with self.lock:
                    key = len(self.results)
                    final['utterance_id'] = key
                    self.results.append(final)
                    if unheard:
                        self.unheard[track] = final
                        final['unfinished'] = True
                    use_diarization = track == 'system' and (combined or not unheard) and self.diar_state in ('pending', 'refining', 'done')
                    initial = default_speaker(final, use_diarization)
                    if track == 'system':
                        self.labels[key] = [initial]
                        initial = {**initial, 'word_offset': 0}
                    if self.second is not None and final['words']:
                        (self.unchecked if self.second.failed else self.checking).add(key)
                    self.emit_utterance('final', key, self.marked(key, [initial]))
                    if use_diarization:
                        if self.label_ready(final):
                            self.revise(final, measured=True)
                        else:
                            self.pending_labels[key] = final
                if self.second is not None and not self.second.put(key if final['words'] else None, track):
                    self.miss([key])
                previous[track] = []
                preview[track] = []
                bounds[track] = None
                failed[track] = 0
                empty[track] = 0
                silent[track] = 0
            if owns_job:
                self.jobs.done()

    def extend_unheard(self, track, end):
        """The place nobody has listened to is longer now. What a person has changed in its row stays."""
        row = self.unheard[track]
        row['speech_end'] = end
        if not row['words']:
            row['end'] = end
        self.extend_labels()
        self.emit_utterance('speaker_update', row['utterance_id'], self.shown_parts(row['utterance_id']))

    def extend_labels(self):
        for row in self.unheard.values():
            for part in self.labels.get(row['utterance_id'], ()):
                part['speech_end'] = row['speech_end']
                if not row['words']:
                    part['end'] = row['end']
                if 'unfinished' not in row:
                    part.pop('unfinished', None)

    def finish_unheard(self):
        """The call is over: the marks end where the sound of their tracks does."""
        for track, row in self.unheard.items():
            del row['unfinished']
            self.extend_unheard(track, max(row['speech_end'], self.stats.get(track, {}).get('samples', 0) / RATE))

    def start_second(self):
        """Another model checks the words of the first one, when there is one and the memory allows it."""
        if settings := second_settings(self.settings):
            self.events.put(('second_model', True))  # Before its thread: the load may fail at once.
            self.second = SecondListener(lambda progress: load_recognizer(settings, progress), self.compare,
                                         self.miss, self.stop_checking, SECOND_BACKLOG_S * RATE)

    def watch_second(self, waited):
        if self.second is not None:
            self.second.watch(waited, MODEL_IDLE_S if self.second.loaded else MODEL_LOAD_S)

    def compare(self, key, heard):
        with self.lock:
            if self.text_finalized or key not in self.checking:
                return
            row = next(row for row in reversed(self.results) if row['utterance_id'] == key)
            before, words = row.copy(), row['words']
            labels, ends = self.labels.get(key), self.part_ends.get(key, {}).copy()
            self.checking.remove(key)
            try:
                self.take_check(row, heard)
                self.emit_utterance('speaker_update', key, self.shown_parts(key))
            except BaseException:  # A phrase whose check has failed is as it was, and still without a check.
                self.checking.add(key)
                row.update(before)
                for word in words:
                    word.pop('other', None)
                for kept, value in ((self.labels, labels), (self.part_ends, ends)):
                    if value:
                        kept[key] = value
                    else:
                        kept.pop(key, None)
                raise

    def take_check(self, row, heard):
        key = row['utterance_id']
        touched = key in self.assignments or key in self.pins or key in self.fixes
        if ukrainian([word.text for word in heard]) and not touched:
            self.replace_words(row, heard)
        else:
            found = variants([word['text'] for word in row['words']], [word.text for word in heard])
            for index, other in found.items():  # The parts of the phrase share these words.
                row['words'][index]['other'] = list(other)

    def stop_checking(self):
        with self.lock:
            self.events.put(('second_model', False))
            left = sorted(self.checking)
        self.miss(left)

    def miss(self, keys):
        """Nobody will check these phrases. What the first model has written stays."""
        with self.lock:
            for key in keys:
                if key in self.checking:
                    self.checking.remove(key)
                    self.unchecked.add(key)
                    self.emit_utterance('speaker_update', key, self.shown_parts(key))

    def replace_words(self, row, heard):
        key = row['utterance_id']
        row.update(words=[seconds(word) for word in heard], text=text(heard), start=heard[0].start / RATE,
                   end=heard[-1].end / RATE if heard[-1].end is not None else None)
        self.part_ends.pop(key, None)
        if key in self.labels:
            self.labels[key] = ([default_speaker(row)] if key in self.pending_labels or self.diar_state in ('off', 'failed')
                                else self.timeline.partition(row, raw=True))

    def hear_again(self, model, calls, piece, words):
        """The words, the holes that stay silent and the model. A failure here keeps what is already heard."""
        kwargs = {'progress': calls.progress} if isinstance(model, Recognizer) else {}
        try:
            return *hear_holes(lambda sound, origin: calls.call(model.decode, sound, origin, **kwargs), piece, words), model
        except ModelStalled:
            self.model_lost(calls)
            return words, 1, None
        except Exception as error:
            log.warning('Second hearing failed: %s', type(error).__name__)
            return words, 1, model

    def remember_part_ends(self, key, parts):
        # An offset alone cannot distinguish a displayed part from a newer, longer one.
        ends = self.part_ends.setdefault(key, {})
        for part in parts:
            start = part.get('word_offset', 0)
            end = start + max(1, len(part['words']))
            ends[start] = min(ends.get(start, end), end)

    def emit_utterance(self, kind, key, parts):
        try:
            append_transcript(self.folder, [parts])
        except OSError as error:
            self.failure(say('core.session.journal-not-saved'), error, 'journal_error')
        if parts[0]['track'] == 'system':
            self.remember_part_ends(key, parts)
        self.tell(kind, key, parts)

    def tell(self, kind, key, parts):
        if key in self.checking:
            parts = [{**part, 'checking': True} for part in parts]
        self.events.put((kind, parts[0] if kind == 'final' else (key, parts)))

    def text_late(self, waiting):
        """The model is silent, but the text may still come: nothing is missed yet."""
        self.events.put(('text_late', say('core.session.model-late') if waiting else None))

    def model_lost(self, calls):
        self.text_lost(say('core.session.model-silent-live'), say('core.session.model-silent'))
        if calls.waiting:
            self.text_late(False)

    def text_lost(self, during, after):
        """A model is silent, during the call or after it. Its own notice: later errors must not hide it."""
        self.events.put(('text_lost', after if self.clock.target()[1] else during))

    def failure(self, message, error, kind='error'):
        self.errors += 1
        self.events.put((kind, joined(message, f' ({type(error).__name__})')))

    def get_models(self):
        calls = ModelCalls(self.clock, MODEL_LOAD_S)
        try:
            return self.load_models(calls)
        finally:
            calls.close()

    def load_models(self, calls):
        vad = model = None
        self.stage('speech', 'loading')
        try:
            vad = calls.call(GigaVAD, self.settings['gigaam_vad_assets'], self.settings['vad_threads'])
            self.stage('speech', 'ready')
        except Exception as error:
            self.vad_stalled = isinstance(error, ModelStalled)
            self.stage('speech', 'failed')
            self.failure(say('core.session.detector-not-loaded'), error, 'text_lost' if self.vad_stalled else 'error')
        self.stage('text', 'loading')
        try:
            def progress(done, total):
                calls.progress()
                self.stage('text', 'loading', done, total)

            model = calls.call(load_recognizer, self.settings, progress)
            self.stage('text', 'ready')
        except Exception as error:
            self.stage('text', 'failed')
            self.failure(say('core.session.text-model-not-loaded'), error,
                         'text_lost' if isinstance(error, ModelStalled) else 'error')
        return vad, model

    def run_recording(self):
        locks = ExitStack()
        try:
            if not locks.enter_context(recording_lock(self.folder)):
                raise BlockingIOError()
            self.run()
        except Exception as error:
            self.failure(say('core.session.stopped'), error)
        finally:
            with self.lock:
                locks.close()
                self.recording = False
            self.events.put(('done', self.folder))

    def process_audio(self, action, model, message, finish):
        try:
            action(model)
        except Exception as error:
            self.failure(message, error)
            self.stop()
        finally:
            finish()

    def run(self):
        feed = self.feed_diarization if self.diar_state != 'off' else None
        writers = [threading.Thread(target=self.recorder, name='capture', args=(
            self.clock, self.folder, self.audio, self.events, self.stats, feed, self.meter))] if self.recorder else [
            threading.Thread(target=capture, name=f'capture-{track}', args=(
                track, lambda track=track: self.sources[track](self.clock), self.clock, self.folder,
                self.audio, self.events, self.stats, feed if track == 'system' else None, self.meter))
            for track in TRACKS]
        diar = (threading.Thread(target=self.diarize, name='diarization', daemon=True)
                if self.diar_state != 'off' else None)
        vad = None
        started = []
        try:
            for writer in writers:
                writer.start()
                started.append(writer)
            if diar is not None:
                diar.start()
            if self.models is None:
                self.audio.loading()
                vad, model = self.get_models()
                self.jobs.limit += self.audio.loaded()
            else:
                vad, model = self.models
            self.device = getattr(model, 'device', None)
            self.events.put(('models', vad is not None and model is not None))
            if model is not None:
                self.start_second()
            analysis = threading.Thread(target=self.process_audio, name='vad', args=(
                self.analyze, vad, say('core.session.detector-thread-stopped'), self.jobs.finish))
            decoder = threading.Thread(target=self.process_audio, name='asr', args=(
                self.decode, model, say('core.session.transcribing-thread-stopped'), self.jobs.done))
            for worker in (analysis, decoder):
                worker.start()
                started.append(worker)
            self.process.cpu_percent()
            poll_at = time.perf_counter() + 1
            while decoder.is_alive():
                age, _, lag = self.status()
                self.max_backlog = max(self.max_backlog, age)
                self.max_vad_lag = max(self.max_vad_lag, lag)
                if time.perf_counter() >= poll_at:
                    self.cpu_percent.append(self.process.cpu_percent())
                    poll_at = time.perf_counter() + 1
                self.watch_second(0.10)
                decoder.join(0.10)
        except Exception as error:
            self.failure(say('core.session.threads-stopped'), error)
        finally:
            self.stop()
            for worker in started:
                worker.join()
            with self.lock:
                self.finish_unheard()
            if diar is not None and diar.ident is not None:
                if diar.is_alive():
                    with self.lock:
                        self.save_text()
                quiet, beats = 0, self.diar_progress
                while diar.is_alive():
                    diar.join(MODEL_POLL_S)
                    self.watch_second(MODEL_POLL_S)
                    quiet = quiet + MODEL_POLL_S if beats == self.diar_progress else 0
                    beats = self.diar_progress
                    if diar.is_alive() and quiet >= (MODEL_IDLE_S if self.diar_loaded else MODEL_LOAD_S):
                        self.events.put(('speaker_error', say('core.session.speakers-silent')))
                        self.fail_diarization()
                        self.stage('speakers', 'failed')
                        self.clear_diar_audio()
                        break
        if self.second is not None:
            self.second.finish(MODEL_IDLE_S)
            self.stop_checking()
        if self.jobs.waits:
            self.max_backlog = max(self.max_backlog, max(self.jobs.waits))
        with self.lock:
            rows = self.save_text(final=True)
        cpu = self.process.cpu_times()
        self.cpu_average = 100 * (cpu.user + cpu.system - self.cpu_start.user - self.cpu_start.system) / (
            time.perf_counter() - self.clock.started)
        try:
            self.save_metrics(vad, rows)
        except Exception as error:
            self.failure(say('core.session.metrics-not-saved'), error, 'metrics_error')

    def transcript_rows(self):
        rows = [part for row in sorted(self.results, key=lambda r: (r['start'], r['track']))
                for part in (self.speaker_parts(row['utterance_id']) if row['track'] == 'system'
                             else self.marked(row['utterance_id'], applied([default_speaker(row)], self.fixes.get(row['utterance_id']))))]
        # Merge the lanes by time while preserving each ASR phrase's word order.
        return merge_lanes(rows)

    def save_text(self, final=False):
        rows = self.transcript_rows()
        if final:
            self.text_finalized = True
        try:
            write_transcript(self.folder, rows)
            if final:
                from recording_info import read_info, write_info

                info = read_info(self.folder, from_file=False)
                info['length_s'] = self.clock.target()[0] / RATE
                gaps = {}
                for track, stats in self.stats.items():
                    source_s = max(0, stats['samples'] - stats['source_samples']) / RATE
                    disk_s = stats.get('write_missing_samples', 0) / RATE
                    if source_s or disk_s:
                        gaps[track] = dict(source_s=source_s, disk_s=disk_s,
                                           source_ranges_s=[[a / RATE, b / RATE] for a, b in stats.get('source_gap_ranges', [])],
                                           disk_ranges_s=[[a / RATE, b / RATE] for a, b in stats.get('disk_gap_ranges', [])])
                if gaps:
                    info['audio_gaps'] = gaps
                self.audio_gaps = gaps
                write_info(self.folder, info)
                for track, track_stats in self.stats.items():
                    if not track_stats.get('write_down'):
                        continue
                    wav = WaveOutput(self.folder / f'{track}.wav', resume=True)
                    try:
                        wav.open()
                        while wav.frames < track_stats['samples']:
                            wav.write(bytes(2 * min(BLOCK, track_stats['samples'] - wav.frames)))
                        os.fsync(wav.handle.fileno())
                        self.written[track] = 2 * wav.frames
                    finally:
                        wav.close()
                    track_stats.pop('write_down', None)
                (self.folder / JOURNAL).unlink(missing_ok=True)
            if final:
                self.saved = True
            self.events.put(('save_error', None))
        except Exception as error:
            if final:
                self.saved = False
            reason = {errno.ENOSPC: say('core.disk.no-space'), errno.EACCES: say('core.disk.no-access'),
                      errno.EPERM: say('core.disk.no-access')}.get(getattr(error, 'errno', None))
            if reason:
                self.errors += 1
                self.events.put(('save_error', say('core.session.transcript-not-saved-because', reason=reason)))
            else:
                self.failure(say('core.session.transcript-not-saved'), error, 'save_error')
        return rows

    def save_metrics(self, vad, rows):
        mem = self.process.memory_info()
        metrics = dict(latency_s=distribution([r['delay_s'] for r in self.results]),
                       recognized_latency_s=distribution([r['delay_s'] for r in self.results if r['text']]),
                       required_queue_wait_s=distribution(self.jobs.waits),
                       backlog_max_s=round(self.max_backlog, 3), pending_max=self.jobs.pending_peak,
                       vad_lag_max_s=round(self.max_vad_lag, 3), required_execution_max_s=round(self.jobs.execution_max, 3),
                       cpu_percent_one_core=dict(average=round(self.cpu_average, 3), **distribution(self.cpu_percent)),
                       errors=self.errors, tracks=self.stats,
                       memory_bytes=dict(rss=mem.rss, private=mem.private, peak_rss=mem.peak_wset,
                                         peak_private_commit=mem.peak_pagefile,
                                         system_used_delta=self.initial_available - psutil.virtual_memory().available))
        metrics.update({f'latency_{name}_s': distribution(values) for name, values in self.latency_parts.items()})
        for track, info in self.stats.items():
            utterances = [result for result in self.results if result['track'] == track]
            info['latency_s'] = distribution([r['delay_s'] for r in utterances])
            info['source_missing_s'] = (info['samples'] - info['source_samples']) / RATE
            first, last = info['first_source_sample'], info['last_source_sample_exclusive']
            info['source_missing_start_s'] = (info['samples'] if first is None else first) / RATE
            info['source_missing_end_s'] = 0 if last is None else (info['samples'] - last) / RATE
            info['source_missing_inside_s'] = max(0, (last or 0) - (first or 0) - info['source_samples']) / RATE
            info['unrecognized'] = sum(not r['text'] for r in utterances)
            info['unrecognized_vad_s'] = round(sum(r['speech_end'] - r['speech_start']
                                                   for r in utterances if not r['text']), 3)
            if self.duration is not None and vad is not None and not self.vad_stalled and not info.get('write_error'):
                with wave.open(str(self.folder / f'{track}.wav'), 'rb') as wav:
                    reference = vad.reference(np.frombuffer(wav.readframes(wav.getnframes()), '<i2'))
                info['offline_vad_s'] = round(sum(b - a for a, b in reference), 3)
                info['offline_vad_uncovered_s'] = uncovered(reference, self.covered[track])
        if self.diar_state != 'off':
            from diarization_metrics import evaluate

            reference = self.reference if self.reference is not None and self.reference.is_file() else None
            metrics['diarization'] = dict(evaluate(self.results, rows, self.timeline.spans, reference),
                                          errors=self.diar_errors, label_delay_s=distribution(self.label_delay),
                                          after_text_s=distribution(self.label_after_text),
                                          numbered_label_delay_s=distribution(self.numbered_label_delay),
                                          manual_revisions=self.manual_revisions, finalization_s=self.finalize_s,
                                          recluster_s=distribution(self.recluster_times))
            if self.online_spans is not None and reference is not None:
                timeline = SpeakerTimeline()
                timeline.replace(self.online_spans)
                online_rows = [part for row in self.results for part in (
                    timeline.partition(row) if row['track'] == 'system' else [default_speaker(row)])]
                metrics['diarization']['online'] = evaluate(self.results, online_rows, self.online_spans, reference)
            if self.reference is not None:
                timing = [asdict(span) for span in self.timeline.spans]
                (self.folder / 'diarization-timing.json').write_text(json.dumps(timing), encoding='utf-8')
        (self.folder / 'metrics.json').write_text(json.dumps(metrics, ensure_ascii=False, indent=2), encoding='utf-8')
