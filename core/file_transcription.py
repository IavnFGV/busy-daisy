"""Resume and transcribe a single mixed track. No live capture or service."""

from bisect import bisect_right
from collections import Counter, deque
from concurrent.futures import ThreadPoolExecutor
from contextlib import ExitStack, closing, contextmanager, nullcontext, suppress
import json
import logging
import os
from pathlib import Path
import queue
import sqlite3
import threading
import time

import numpy as np

from audio import EMPTY_PCM
from call_sound import not_written, open_track, own_sound, place_of, still_unclear, unexplained
from diarization import OnlineDiarization, SpeakerTimeline, default_speaker, reason_text
from diarization_models import DiarizationModels
from file_audio import BLOCK, MediaError, hold_source, identify, local_attributes, match, open_sound
from pipes import private_stdin, private_stdout, write_all
from recognition import GigaVAD, load_recognizer
from second import checked, second_settings
from segment import LIMIT, OVERLAP, RATE, SHIFT, Segmenter, Word, hear_holes, stitch
from recognition_status import is_incomplete
from session import load_utterances, merge_lanes, recording_lock, seconds, text, write_transcript
from text_versions import FRESH, digest, is_heard, loss, write_json
from words import choose, say


DATABASE = 'file-import.sqlite3'
REVISE_EVERY_S = 1.0
log = logging.getLogger(__name__)
SEGMENT_STATE = ('offset', 'edge', 'speech_start', 'low', 'origin', 'last_draft', 'seam', 'speech')
CHECKPOINT = 2 * RATE
VOICES_REPORT_S = 1
GAP_PADS_S = (1.0, 0.3, 2.0)  # Other sound around a gap often lets the same model hear it.
GAP_SLACK_S = 0.3


@contextmanager
def store(folder, create=False):
    path = folder / DATABASE
    target = str(path) if create else path.as_uri() + '?mode=rw'
    with closing(sqlite3.connect(target, uri=not create, timeout=0.1)) as db:
        yield db


def create_import(folder, source):
    with store(folder, create=True) as db:
        create_tables(db, source)


def create_tables(db, source):
    with db:
        db.execute('CREATE TABLE state (data TEXT NOT NULL)')
        db.execute('CREATE TABLE transcript (id INTEGER PRIMARY KEY, data TEXT NOT NULL)')
        db.execute('INSERT INTO state VALUES (?)', (json.dumps(dict(
            source=source, stage='loading', position=0, done=0, total=None, segment=None, pending=[], error=None,
        )),))


def state_of(db):
    return json.loads(db.execute('SELECT data FROM state').fetchone()[0])


def rows_of(db):
    return [json.loads(data) for data, in db.execute('SELECT data FROM transcript ORDER BY id')]


def checkpoint(db, state, rows=()):
    with db:
        db.executemany('INSERT INTO transcript(data) VALUES (?)', [(json.dumps(row, ensure_ascii=False),) for row in rows])
        db.execute('UPDATE state SET data = ?', (json.dumps(state, ensure_ascii=False),))


def source_view(source):
    path = Path(source['path'])
    view = dict(name=path.name, size=source['size'], mtime_ns=source['mtime_ns'])
    try:
        current = match(source, identify(str(path)))
        return dict(**view, path=current['path'], error=None)
    except MediaError as error:
        return dict(**view, path=None, error=dict(code=error.code, message=str(error)))


def status(state):
    progress = None
    ready = state['done'] if state['stage'] == 'speech' else state.get('voices') if state['stage'] == 'speakers' else None
    if ready is not None and state['total'] is not None and state['total'] > 0:
        progress = min(100, max(0, 100 * ready / RATE / state['total']))
    stages = state.get('stages') if state['stage'] == 'loading' else None
    return dict(processed_s=state['done'] / RATE, duration_s=state['total'], error=state['error'],
                stage=state['stage'], progress=progress, stages=stages)


def has_import(folder):
    path = folder / DATABASE
    local_attributes(path)
    return path.is_file()


def imported(folder):
    if has_import(folder):
        with store(folder) as db:
            return state_of(db)


class Pieces:
    def __init__(self, model, pending, committed, second=None, track='system'):
        self.model, self.track = model, track
        self.second = second and Pieces(second, [], [], track=track)  # Hears the same pieces and cuts its words at the same places.
        self.pending = [Word(*word) for word in pending]
        self.committed = committed
        self.rows = []
        self.encoded = deque()  # Of the next pieces, in their order.

    def __call__(self, piece):
        if piece.kind == 'draft':
            return
        try:
            ready = dict(encoded=self.encoded.popleft().result()) if self.encoded else {}
            current = self.model.decode(piece.samples, piece.origin, **ready)
        except Exception:
            try:
                current = self.model.decode(piece.samples, piece.origin)
            except Exception as error:
                raise MediaError('processing', say('core.file.part-failed')) from error
        silent = 0
        try:
            current, silent = hear_holes(self.model.decode, piece, current)
        except Exception as error:  # The first hearing is already here and must not be lost.
            log.warning('Second hearing failed: %s', type(error).__name__)
            silent = 1
        empty = int(not current and (piece.seam is None or piece.speech_end > piece.seam))
        combined = stitch(self.committed + self.pending, current, piece.seam, edge_slack=SHIFT)
        if self.committed:
            combined = [word for word in combined if not any(word is old for old in self.committed)]
            self.committed = []
        end = piece.speech_end
        if piece.kind == 'split':
            end -= OVERLAP
            boundary = end - SHIFT
            cut = next((index for index, word in enumerate(combined)
                        if word.start >= boundary or (word.end or word.start) > boundary), len(combined))
            combined, self.pending = combined[:cut], combined[cut:]
        else:
            self.pending = []
        if combined or empty:
            start = max(piece.speech_start, piece.origin)
            self.rows.append(default_speaker(dict(
                track=self.track, start=(combined[0].start if combined else start) / RATE,
                end=combined[-1].end / RATE if combined and combined[-1].end is not None else None,
                speech_start=start / RATE, speech_end=end / RATE,
                text=text(combined), words=[seconds(word) for word in combined], delay_s=0,
                status='ok' if combined else 'unrecognized', failed_chunks=0, empty_chunks=empty,
                incomplete=bool(empty or silent),
            )))
        self.check(piece, bool(combined))

    def check(self, piece, heard):
        if self.second is None:
            return
        try:
            self.second(piece)
        except MediaError:  # The text does not depend on the model that checks it.
            log.warning('The second model has stopped')
            self.second = None
            return
        if heard and self.second.rows:
            self.rows[-1] = checked(self.rows[-1], self.second.rows[-1])
        self.second.rows.clear()


def committed_edge(db, seam):
    # Older checkpoints already wrote some of the words at this edge.
    if seam is None:
        return []
    row = db.execute('SELECT data FROM transcript ORDER BY id DESC LIMIT 1').fetchone()
    if row is None:
        return []
    boundary = seam - OVERLAP
    return [Word(word['text'], round(word['start'] * RATE),
                 round(word['end'] * RATE) if word['end'] is not None else None)
            for word in json.loads(row[0])['words']
            if boundary - SHIFT <= round(word['start'] * RATE) < boundary]


class Listener(Segmenter):
    """Cuts the same pieces as the real segmenter, so both models can start on them early."""

    def __init__(self, vad, segment, encode=None):
        super().__init__(vad, self.prepare)
        for key in SEGMENT_STATE:
            setattr(self, key, getattr(segment, key))
        self.speech = list(segment.speech)
        self.detect, self.probabilities = self.probabilities, self.remember
        self.encode = encode
        self.heard, self.encoded = [], []

    def remember(self, window):
        self.heard.append(self.detect(window))
        return self.heard[-1]

    def prepare(self, piece):
        if self.encode is not None and piece.kind != 'draft':
            self.encoded.append(self.encode(piece.samples))

    def take(self):
        taken = self.heard, self.encoded
        self.heard, self.encoded = [], []
        return taken


def listen(blocks, listener, saved):
    """Position, sound only for context, new sound, what the models already know and the end mark."""
    position = 0
    for block in blocks:
        start, position = position, position + len(block)
        lead = EMPTY_PCM
        if start < saved:
            lo, hi = max(start, listener.offset), min(saved, position)
            if hi > lo:
                lead = block[lo - start:hi - start]
                listener.audio = np.concatenate((listener.audio, lead))
            block = block[max(0, saved - start):]
        if len(block):
            listener.push(block)
        yield position, lead, block, listener.take(), False
    if position >= saved:  # Otherwise the file was cut short, and recognize() says so.
        listener.push(EMPTY_PCM, final=True)
    yield position, EMPTY_PCM, EMPTY_PCM, listener.take(), True


@contextmanager
def ahead(items, size=32, stop=None):
    """The same items, prepared on another thread. It has stopped by the time the block ends."""
    ready, stop = queue.Queue(size), stop or threading.Event()

    def put(value):
        while not stop.is_set():
            try:
                return ready.put(value, timeout=0.1)
            except queue.Full:
                pass

    def work():
        try:
            for item in items:
                put((item, None))
                if stop.is_set():
                    return
            put((None, None))
        except BaseException as error:
            put((None, error))

    def results():
        while not stop.is_set():
            try:
                item, error = ready.get(timeout=0.1)
            except queue.Empty:
                continue
            if error is not None:
                raise error
            if item is None:
                return
            yield item

    thread = threading.Thread(target=work, name='file sound', daemon=True)
    thread.start()
    try:
        yield results()
    finally:
        stop.set()
        thread.join()


def recognize(db, state, blocks, vad, model, second=None, emit=lambda piece: None, committed=None, track='system'):
    saved_segment = state['segment'] or {}
    pieces = Pieces(model, state['pending'], committed_edge(db, saved_segment.get('seam')), second, track)
    heard = deque()
    segment = Segmenter(vad, pieces, probabilities=lambda window: heard.popleft())
    position = 0
    saved = state['position']
    for key, value in saved_segment.items():
        if key in SEGMENT_STATE:
            setattr(segment, key, value)

    def report(rows):
        times = [dict(start_s=row['start'], end_s=row['end']) for row in rows]
        if times or committed:
            emit(dict(job='text', at_s=state['done'] / RATE, duration_s=state['total'], text=times))

    existing = rows_of(db)
    report(existing)
    if committed:
        committed(state, existing)
    del existing

    def save(final=False):
        done = segment.edge if segment.speech_start is None else segment.origin
        state.update(position=position, done=max(state['done'], done), pending=[
            (word.text, word.start, word.end) for word in pieces.pending],
            segment={key: getattr(segment, key) for key in SEGMENT_STATE})
        if final:
            state.update(stage='speakers', done=position, total=position / RATE)
        checkpoint(db, state, pieces.rows)
        report(pieces.rows)
        if committed:
            committed(state, pieces.rows)
        pieces.rows.clear()

    encode = getattr(model, 'encode', None)
    with ThreadPoolExecutor(1) as pool, ahead(listen(blocks, Listener(
            vad, segment, encode and (lambda samples: pool.submit(encode, samples))), saved)) as sound:
        for position, lead, block, (probabilities, encoded), last in sound:
            heard.extend(probabilities)
            pieces.encoded.extend(encoded)
            if last:
                break
            if len(lead):
                segment.audio = np.concatenate((segment.audio, lead))
            if len(block):
                segment.push(block)
                if pieces.rows or position - state['position'] >= CHECKPOINT:
                    save()
    if position < saved:
        raise MediaError('different_file', say('core.file.sound-shorter'))
    if not position:
        raise MediaError('no_audio', say('core.file.nothing-to-transcribe'))
    segment.push(EMPTY_PCM, final=True)
    save(final=True)


class Scout(OnlineDiarization):
    """Cuts the same windows as the real engine and hands them to the segmentation model early."""

    def __init__(self, engine, pool):
        super().__init__(engine.models)
        self.step, self.lookahead = engine.step, engine.lookahead
        self.pool, self.found = pool, deque()

    def window(self, pcm, origin, edge):
        self.found.append(self.pool.submit(self.models.segment, pcm))
        return []

    def walk(self, blocks):
        for block in blocks:
            for _ in self.push(block):
                pass
            yield block, False
        for _ in self.push(EMPTY_PCM, final=True):
            pass
        yield EMPTY_PCM, True


def voices_progress(db, state):
    """The voices always start over, so their place is only for the eyes."""
    last = None

    def report(position):
        nonlocal last
        now = time.monotonic()
        if last is None or now - last >= VOICES_REPORT_S:
            last = now
            state['voices'] = position
            with suppress(sqlite3.Error):  # The next report or the result is saved anyway.
                checkpoint(db, state)

    return report


def label(rows, blocks, engine, report=lambda position: None, *, pieces=None, complete=None, stop=None, audio_clock=False):
    timeline = SpeakerTimeline()
    parallel = getattr(getattr(engine, 'models', None), 'parallel', 1)
    revised = 0 if audio_clock else time.monotonic()

    def extend(edge, spans, final=False):
        nonlocal revised
        timeline.extend(spans)
        # Waiting for text must not change the revision schedule of a new file.
        now = edge / RATE if audio_clock else time.monotonic()
        if (pieces and not final and getattr(engine, 'revision_due', False)
                and now - revised >= REVISE_EVERY_S):
            timeline.replace(engine.recluster())
            revised = now
        if pieces:
            pieces(edge, timeline)

    if parallel == 1:
        for block in blocks:
            for edge, spans in engine.push(block):
                extend(edge, spans)
                report(edge)
        for edge, spans in engine.push(EMPTY_PCM, final=True):
            extend(edge, spans, final=True)
    else:
        with ThreadPoolExecutor(parallel) as pool:
            scout = Scout(engine, pool)
            engine.segment = lambda pcm: scout.found.popleft().result()
            with ahead(scout.walk(blocks), stop=stop) as sound:
                for block, final in sound:
                    for edge, spans in engine.push(block, final=final):
                        extend(edge, spans, final)
                        report(edge)
    if hasattr(engine, 'recluster'):
        timeline.replace(engine.recluster())
    if complete:
        return complete(timeline)
    return [part for row in rows for part in timeline.partition(row)]



class Numbers:
    """Revisions on the way burn cluster numbers; people are numbered by first appearance."""

    def __init__(self):
        self.known = {}

    def __call__(self, row):
        speaker = row['speaker_id']
        if speaker is None:
            return row
        speaker = self.known.setdefault(speaker, len(self.known) + 1)
        return dict(row, speaker_id=speaker,
                    speaker=SpeakerTimeline().label(speaker) + ('?' if row['speaker_level'] == 'weak' else ''))


def speaker_piece(row):
    speaker = row['speaker_id']
    sign = ('manual' if row['speaker_manual'] else 'unknown' if speaker is None else
            'weak' if row['speaker_level'] == 'weak' else 'sure')
    return dict(start_s=row['start'], end_s=row['end'] or row['start'], speaker=speaker, sign=sign)


def find_speakers(folder, settings, *, reader=open_sound, diarizer=None, emit=lambda piece: None):
    with store(folder) as db:
        state = state_of(db)
        try:
            local_attributes(folder / 'session.json', strict=True)
            rows = load_utterances(folder / 'session.json')
            reserved = {row['speaker_id'] for row in rows if row['speaker_manual']}
            shift = max(reserved - {None} | {0})
            pending = deque(sorted(rows, key=lambda row: row['end'] or row['start']))
            numbers = {}
            duration = state['total']

            def annotate(row, timeline):
                if row['speaker_manual']:
                    return row
                parts = timeline.partition(row)
                weights = Counter()
                for part in parts:
                    weights[part['speaker_id']] += len(part['words'])
                speaker = weights.most_common(1)[0][0]
                part = max((part for part in parts if part['speaker_id'] == speaker),
                           key=lambda part: len(part['words']))
                if not row['words']:
                    lo, hi = round(row['start'] * RATE), round((row['end'] or row['start']) * RATE)
                    first = max(0, bisect_right(timeline.starts, lo) - 1)
                    last = bisect_right(timeline.starts, hi)
                    spans = [span for span in timeline.spans[first:last] if span.start < hi and span.end > lo]
                    weights = Counter()
                    for span in spans:
                        weights[span.speaker] += min(hi, span.end) - max(lo, span.start)
                    speaker = weights.most_common(1)[0][0] if weights else None
                    span = max((span for span in spans if span.speaker == speaker),
                               key=lambda span: min(hi, span.end) - max(lo, span.start), default=None)
                    if span is not None:
                        speaker = span.speaker
                        part = dict(part, speaker_id=speaker, speaker_level='unknown' if speaker is None else
                                    'weak' if span.weak or span.reason in ('tentative', 'threshold', 'neighbor') else 'certain',
                                    speaker_reason=reason_text(span.reason),
                                    speaker_confidence=span.confidence, overlap=span.overlap)
                result = {**row, **{key: value for key, value in part.items()
                                    if key.startswith('speaker') or key == 'overlap'}}
                speaker = result['speaker_id']
                if speaker is not None:
                    # Revisions on the way burn cluster numbers; people are numbered by first appearance.
                    speaker = numbers.setdefault(speaker, shift + len(numbers) + 1)
                    result['speaker_id'] = speaker
                result['speaker'] = timeline.label(speaker) + ('?' if result['speaker_level'] == 'weak' else '')
                return result

            def progress(edge, timeline):
                ready = []
                while pending and (pending[0]['end'] or pending[0]['start']) * RATE <= edge:
                    ready.append(speaker_piece(annotate(pending.popleft(), timeline)))
                emit(dict(job='speakers', at_s=edge / RATE, duration_s=duration, speakers=ready))

            with hold_source(state['source']), reader(state['source']['path']) as (_, blocks):
                engine = (diarizer or diarizer_for)(settings)
                if isinstance(engine, OnlineDiarization):
                    engine.keep_guess = True
                result = label(rows, blocks, engine, pieces=progress,
                               complete=lambda timeline: [annotate(row, timeline) for row in rows])
            state['error'] = None
            checkpoint(db, state)
            write_transcript(folder, result)
        except Exception as error:
            state['error'] = dict(code=error.code, message=str(error)) if isinstance(error, MediaError) else dict(
                code='speakers', message=say('core.file.speakers-failed'))
            checkpoint(db, state)
            return 1
        emit(dict(job='speakers', revise={'speakers': [speaker_piece(row) for row in result]}))
        return 0


_reporting = threading.local()


def report(name, state, done=0, total=0):
    """Says how one model is loading, to whoever is listening in this thread (see transcribe)."""
    hook = getattr(_reporting, 'hook', None)
    if hook:
        hook(name, state, done, total)


def models_for(settings):
    name = 'speech'
    try:
        report(name, 'loading')
        vad = GigaVAD(settings['gigaam_vad_assets'], settings['vad_threads'])
        report(name, 'ready')
        name = 'text'
        report(name, 'loading')
        model = load_recognizer(settings, lambda done, total: report('text', 'loading', done, total))
        report(name, 'ready')
        return vad, model, second_for(settings)
    except Exception:
        report(name, 'failed')
        raise


def second_for(settings):
    try:
        return (settings := second_settings(settings)) and load_recognizer(settings)
    except Exception as error:
        log.warning('The second model has not loaded: %s', type(error).__name__)


def speaker_models(settings):
    return DiarizationModels(settings['diarization_models'], settings.get('diarization_threads', 2),
                             settings.get('diarization_device', 'AUTO'), parallel=2)


def diarizer_for(settings):
    return OnlineDiarization(speaker_models(settings), **settings.get('diarization_options', {}))


def unheard(rows):
    """Replies the model has left without a word."""
    return [index for index, row in enumerate(rows) if not row['text'] and not row['words'] and not row.get('fixed')]


def understood(row, words):
    """The reply that had no words, with these."""
    last = words[-1]
    return {**row, 'start': words[0].start / RATE, 'end': last.end / RATE if last.end is not None else row['end'],
            'text': text(words), 'words': [seconds(word) for word in words],
            'status': 'ok', 'empty_chunks': 0, 'incomplete': False}


def fill_gap(model, row, before, after, sound, origin):
    """The words said inside this gap, or nothing. Neighbours are heard only for context, their words stay as they are."""
    lo, hi = place_of(row)
    if hi <= lo:
        return []
    slack = round(GAP_SLACK_S * RATE)
    for pad in GAP_PADS_S:
        pad = max(0, min(round(pad * RATE), (LIMIT - (hi - lo)) // 2))
        first = max(origin, lo - pad)
        words = [word for word in model.decode(sound[first - origin:hi + pad - origin], first)
                 if lo - slack <= (word.start + (word.end or word.start)) / 2 <= hi + slack
                 and word.start >= before and (word.end or word.start) <= after]
        if words:
            return words
    return []


def leave_filled(folder, rows, known):
    """For the core: it puts the text of a call in place together with the minutes, which point to words by their number."""
    write_json(folder / FRESH, dict(known=digest(known), utterances=rows))


def write_filled(folder, rows, known):
    if rows is not known:
        write_transcript(folder, rows)


def fill_gaps(folder, settings, *, reader=open_sound, models=models_for, emit=lambda piece: None, save=write_filled):
    """Listens again only to what has not been understood in a ready recording. Nothing is written until all is heard."""
    state = imported(folder)
    if state is None:
        return fill_call(folder, settings, models, emit, save)
    path = folder / 'session.json'
    local_attributes(path, strict=True)
    rows = load_utterances(path)
    margin = round(max(GAP_PADS_S) * RATE)
    gaps = deque(sorted(unheard(rows), key=lambda index: place_of(rows[index])))
    if not gaps:
        return 0
    total = max(place_of(rows[index])[1] for index in gaps) / RATE
    emit(dict(job='text', at_s=0, duration_s=total))
    spoken = sorted((round(word['start'] * RATE), round((word['end'] or word['start']) * RATE))
                    for row in rows for word in row['words'])
    starts = [start for start, _ in spoken]
    result = list(rows)
    with hold_source(state['source']):
        _, model, *_ = models(settings)
        with reader(state['source']['path']) as (_, blocks):
            kept, origin, position = deque(), 0, 0

            def ready():
                sound = np.concatenate(kept) if kept else EMPTY_PCM
                while gaps and (ended or place_of(rows[gaps[0]])[1] + margin <= position):
                    index = gaps.popleft()
                    row = rows[index]
                    lo, hi = place_of(row)
                    place = bisect_right(starts, lo)
                    words = fill_gap(model, row, spoken[place - 1][1] if place else 0,
                                     starts[place] if place < len(starts) else hi + margin, sound, origin)
                    if words:
                        result[index] = understood(row, words)
                    emit(dict(job='text', at_s=min(total, hi / RATE), duration_s=total))

            ended = False
            for block in blocks:
                kept.append(block)
                position += len(block)
                if gaps:
                    needed = place_of(rows[gaps[0]])[0] - margin
                    while kept and origin + len(kept[0]) <= needed:
                        origin += len(kept.popleft())
                    if place_of(rows[gaps[0]])[1] + margin <= position:
                        ready()
                if not gaps:
                    break
            ended = True
            ready()
    if result != rows:
        write_transcript(folder, result)
    return 0


def fill_call(folder, settings, models, emit, save):
    """The same for a call of this program: each track is heard by itself. Here a place without text may last for an hour.

    What was missed inside a phrase is heard too. The words found there are put where they were said, the known ones stay as they are.
    """
    lengths = own_sound(folder, whole=False)
    rows = load_utterances(folder / 'session.json')
    places = {}
    partly = {index for index, row in enumerate(rows) if row['words'] and is_incomplete(row)}
    for index in sorted({*unheard(rows), *partly}):
        places.setdefault(rows[index]['track'], []).append(index)
    if not places:
        save(folder, rows, rows)
        return 0
    margin = round(max(GAP_PADS_S) * RATE)
    key = max(row.get('utterance_id', number) for number, row in enumerate(rows))

    def ends(row):
        # Nobody has said where this mark ends: its track does.
        lo, hi = place_of(row)
        return lo, round(lengths[row['track']] * RATE) if row.get('unfinished') else hi

    total = sum(max(0, hi - lo) for indices in places.values() for lo, hi in (ends(rows[index]) for index in indices)) or 1
    passed = 0

    def report(heard):
        emit(dict(job='text', at_s=min(heard, total) / RATE, duration_s=total / RATE))

    report(0)
    vad, model, *second = models(settings)
    filled = {}
    for track, indices in places.items():
        spoken = sorted((round(word['start'] * RATE), round((word['end'] or word['start']) * RATE))
                        for row in rows if row['track'] == track for word in row['words'])
        starts = [start for start, _ in spoken]
        missing = not_written(folder, track)
        with open_track(folder, track) as sound:
            def hear(row, lo, hi, report, slack=0):
                place = bisect_right(starts, lo)
                before, after = spoken[place - 1][1] if place else 0, starts[place] if place < len(starts) else sound.length + 1
                if hi - lo > LIMIT or row.get('unfinished'):
                    return hear_place(vad, model, *second, sound=sound, lo=lo, hi=hi, before=before, after=after, report=report)
                row = {**row, 'speech_start': lo / RATE, 'speech_end': hi / RATE, 'failed_chunks': 0}
                # The same word may be timed a little differently beside another sound, so here its middle decides.
                words = [word for word in fill_gap(model, row, before - slack, after + slack, sound.read(lo - margin, hi + margin), max(0, lo - margin))
                         if not slack or lo <= (word.start + (word.end or word.start)) / 2 <= hi]
                return [understood(row, words)] if words else []

            for index in sorted(indices, key=lambda index: place_of(rows[index])):
                row = rows[index]
                lo, hi = ends(row)
                if index in partly:
                    others = [other for other in rows if other['track'] == track]
                    found = [part for _, _, first, last in unexplained(others, lo, hi, sound, missing)
                             for part in hear(row, first, last, lambda at: None, slack=margin)]
                    fresh = put_in(row, found, [word['start'] for other in others if other is not row for word in other['words']])
                else:
                    fresh = hear(row, lo, hi, lambda at, passed=passed: report(passed + at))
                if fresh:
                    fresh = [{**row, **part, 'unfinished': False} if not part['words'] else part for part in still_unclear(
                        fresh, [(lo, hi)], sound, missing, [other for other in rows if other is not row and other['track'] == track])]
                    # The minutes may point here: the number stays with the words known before, or with the first found in a mark.
                    first = next(n for n, part in enumerate(fresh) if index not in partly or part.get('known'))
                    for part in fresh:
                        part.pop('known', None)
                    filled[index] = [{**part, 'utterance_id': row.get('utterance_id', index) if n == first else (key := key + 1)}
                                     for n, part in enumerate(fresh)]
                passed += max(0, hi - lo)
                report(passed)
    save(folder, merge_lanes(sorted((part for index, row in enumerate(rows) for part in filled.get(index, [row])),
                                    key=lambda row: row['start'])) if filled else rows, rows)
    return 0


def put_in(row, found, others):
    """This phrase with the words found in it, in the order they were said, and what was found beyond the `others` of its track."""
    others, known = sorted(others), [word['start'] for word in row['words']]
    inside, apart = [], []
    for part in found:
        # Somebody's phrase between these words and the known ones keeps them apart.
        near = all(any(bisect_right(others, word['start']) == bisect_right(others, start) for start in known) for word in part['words'])
        if part['words'] and near:
            inside += part['words']
        else:
            apart.append(part)
    if not inside and not any(part['words'] for part in apart):
        return []
    words = sorted([*row['words'], *inside], key=lambda word: word['start'])
    return [{**row, 'words': words, 'text': ' '.join(word['text'] for word in words), 'start': min(row['start'], words[0]['start']),
             'end': max(row['end'] or words[-1]['start'], words[-1]['end'] or words[-1]['start']), 'known': True,
             'status': 'ok', 'failed_chunks': 0, 'empty_chunks': 0, 'incomplete': False}, *apart]


def hear_place(vad, model, second=None, *, sound, lo, hi, before, after, report):
    """Replies found in a long place. It goes through the detector of speech as a whole recording does."""
    pieces = Pieces(model, [], [], second, sound.name)
    segment = Segmenter(vad, pieces)
    segment.skip(lo)
    for block in sound.blocks(lo, hi):
        segment.push(block)
        report(segment.edge - lo)
    segment.push(EMPTY_PCM, final=True)
    result = []
    for row in pieces.rows:
        # The neighbours are already in the text.
        words = [word for word in row['words'] if before <= round(word['start'] * RATE) < after]
        if words != row['words']:
            if not words:
                continue
            row.update(words=words, text=' '.join(word['text'] for word in words), start=words[0]['start'], end=words[-1]['end'])
        result.append(row)
    return result if any(row['words'] for row in result) else []


def hear_again(folder, settings, *, reader=open_sound, models=models_for, emit=lambda piece: None):
    """Recognizes a ready recording from its start. The core puts the result in place of the present text."""
    state = imported(folder)
    if state is None:
        return hear_call(folder, settings, models, emit)
    source = state['source']
    with hold_source(source), closing(sqlite3.connect(':memory:')) as db:
        create_tables(db, source)
        loaded = models(settings)
        with reader(source['path']) as (duration, blocks):
            state = {**state_of(db), 'stage': 'speech', 'total': duration}
            emit(dict(job='text', at_s=0, duration_s=duration))
            recognize(db, state, blocks, *loaded,
                      emit=lambda piece: emit({key: value for key, value in piece.items() if key != 'text'}))
        write_json(folder / FRESH, [{**row, 'utterance_id': key} for key, row in enumerate(rows_of(db))])
    return 0


def hear_call(folder, settings, models, emit):
    """Both tracks of a call, one after the other: what the microphone heard is said by the user."""
    lengths = {track: length for track, length in own_sound(folder, whole=True).items() if length}
    places = unclear_before(folder, lengths)
    duration = max(lengths.values())
    emit(dict(job='text', at_s=0, duration_s=duration))
    loaded = models(settings)
    rows = []
    for number, track in enumerate(lengths):
        with open_track(folder, track) as sound, closing(sqlite3.connect(':memory:')) as db:
            create_tables(db, None)
            recognize(db, {**state_of(db), 'stage': 'speech', 'total': duration}, sound.blocks(), *loaded, track=track,
                      emit=lambda piece, number=number: emit(dict(
                          job='text', at_s=(number * duration + min(duration, piece['at_s'])) / len(lengths), duration_s=duration)))
            rows += still_unclear(rows_of(db), places[track], sound, not_written(folder, track))
    rows.sort(key=lambda row: (row['start'], row['track']))
    write_json(folder / FRESH, [{**row, 'utterance_id': key} for key, row in enumerate(rows)])
    return 0


def unclear_before(folder, lengths):
    """{track: places} that the present text does not wholly tell about, in samples, in order and without overlaps."""
    path = folder / 'session.json'
    if not path.exists() or loss(folder) and not is_heard(folder):  # Nobody knows where the lost words were.
        return {track: [(0, round(length * RATE))] for track, length in lengths.items()}
    result = {track: [] for track in lengths}
    for row in load_utterances(path):
        if row['track'] in result and (is_incomplete(row) or not row['text'].strip()):
            lo, hi = place_of(row)
            result[row['track']].append((lo, round(lengths[row['track']] * RATE) if row.get('unfinished') else hi))
    for track, places in result.items():
        merged = []
        for lo, hi in sorted(places):
            if merged and lo <= merged[-1][1]:
                merged[-1] = merged[-1][0], max(hi, merged[-1][1])
            else:
                merged.append((lo, hi))
        result[track] = merged
    return result


def waiting_stages():
    return [dict(id=name, state='waiting', done=0, total=0) for name in ('speech', 'text')]


def stage_reporter(db, state, interval_s=0.25):
    """Writes the state of each model into the file state; the size of a model is written no more than four times a second."""
    written = [0.0]

    def hook(name, stage, done, total):
        for item in state['stages']:
            if item['id'] == name:
                moved = item['state'] != stage
                item.update(state=stage, done=done, total=total)
                break
        else:
            return
        now = time.monotonic()
        if moved or now - written[0] >= interval_s:
            written[0] = now
            checkpoint(db, state)

    return hook


class FollowingVoices:
    def __init__(self, source, settings, reader, diarizer, emit, gate):
        self.changed = threading.Condition()
        self.stop = threading.Event()
        self.edge = 0
        self.position = None
        self.final = False
        self.duration = None
        self.rows, self.pending = [], deque()
        self.result = self.error = None
        self.thread = threading.Thread(target=self.run, args=(source, settings, reader, diarizer, emit, gate),
                                       name='file voices')
        self.thread.start()

    def committed(self, state, rows):
        with self.changed:
            for row in rows:
                row = dict(row, utterance_id=len(self.rows))
                self.rows.append(row)
                self.pending.append(row)
            self.edge, self.duration = state['done'], state['total']
            self.final = state['stage'] == 'speakers'
            self.changed.notify_all()

    def wait(self, ready):
        with self.changed:
            while not self.stop.is_set() and not ready():
                self.changed.wait(0.1)
            return not self.stop.is_set()

    def blocks(self, blocks):
        position = 0
        blocks = iter(blocks)
        while self.wait(lambda: self.final or position + BLOCK <= self.edge):
            block = next(blocks, None)
            if block is None:
                return
            position += len(block)
            if not self.wait(lambda: self.final or position <= self.edge):
                return
            if position > self.edge:
                raise MediaError('different_file', say('core.file.sound-size-changed'))
            yield block

    def run(self, source, settings, reader, diarizer, emit, gate):
        try:
            if not self.wait(lambda: self.rows or self.final) or not self.rows:
                return
            while not gate.acquire(timeout=0.1):
                if self.stop.is_set():
                    return
            try:
                if self.stop.is_set():
                    return
                emit(dict(job='speakers', state='working', duration_s=self.duration))
                try:
                    engine = diarizer(settings)
                    numbers = Numbers()
                    self.position = 0

                    def progress(edge, timeline):
                        ready = []
                        with self.changed:
                            while self.pending and (self.pending[0]['end'] or self.pending[0]['start']) * RATE <= edge:
                                ready.append(self.pending.popleft())
                            duration = self.duration
                        emit(dict(job='speakers', at_s=edge / RATE, duration_s=duration,
                                  speakers=[speaker_piece(numbers(part)) for row in ready for part in timeline.partition(row)]))
                        self.position = edge

                    with hold_source(source), reader(source['path']) as (_, blocks):
                        rows = label(self.rows, self.blocks(blocks), engine, pieces=progress,
                                     stop=self.stop, audio_clock=True)
                    self.result = [numbers(row) for row in rows]
                except BaseException:
                    owner = getattr(diarizer, '__self__', None)
                    if isinstance(owner, Loaded):
                        owner.speakers = None
                    raise
            finally:
                gate.release()
        except BaseException as error:
            self.error = error

    def cancel(self):
        self.stop.set()
        with self.changed:
            self.changed.notify_all()
        self.thread.join()

    def finish(self, db, state):
        report = voices_progress(db, state)
        while self.thread.is_alive():
            if self.position is not None:
                report(self.position)
            self.thread.join(0.1)
        if self.error is not None:
            raise self.error
        return self.result


def transcribe(folder, settings, *, reader=open_sound, models=models_for, diarizer=diarizer_for, speech_only=False,
               locked=False, emit=lambda piece: None, following=None, second_pass=False):
    with nullcontext(True) if locked else recording_lock(folder) as free:
        if not free:
            return 2
        with store(folder) as db:
            state = state_of(db)
            if state['stage'] == 'done':
                return 0
            if speech_only and state['stage'] == 'speakers':
                return 0
            state['error'] = None
            state.pop('voices', None)
            voice = following.get('voice') if following is not None else None
            try:
                with hold_source(state['source']):
                    path = state['source']['path']
                    if state['stage'] in ('loading', 'speech'):
                        with reader(path) as (duration, blocks):
                            state['total'] = duration
                            state['stage'] = 'loading'
                            owner = getattr(models, '__self__', None)
                            warm = isinstance(owner, Loaded) and owner.speech is not None
                            state.pop('stages', None)
                            if not warm:
                                state['stages'] = waiting_stages()
                            checkpoint(db, state)
                            _reporting.hook = None if warm else stage_reporter(db, state)
                            try:
                                loaded = models(settings)
                            finally:
                                _reporting.hook = None
                                state.pop('stages', None)
                            state['stage'] = 'speech'
                            checkpoint(db, state)
                            if settings.get('diarization_models') and not second_pass and (not speech_only or following is not None):
                                gate = getattr(getattr(diarizer, '__self__', None), 'voice_gate', None) or threading.Lock()
                                voice = FollowingVoices(state['source'], settings, reader, diarizer, emit, gate)
                                if following is not None:
                                    following['voice'] = voice
                            recognize(db, state, blocks, *loaded, emit=emit,
                                      committed=voice.committed if voice else None)
                    if speech_only:
                        return 0
                    rows = voice.rows if voice else [{**row, 'utterance_id': key} for key, row in enumerate(rows_of(db))]
                    if settings.get('diarization_models') and rows:
                        checkpoint(db, state)  # Forgets the place of an interrupted pass.
                        try:
                            if voice:
                                rows = voice.finish(db, state)
                            else:
                                emit(dict(job='speakers', state='working', duration_s=state['total']))
                                pending, numbers = deque(rows), Numbers()

                                def progress(edge, timeline):
                                    ready = []
                                    while pending and (pending[0]['end'] or pending[0]['start']) * RATE <= edge:
                                        ready.extend(speaker_piece(numbers(part)) for part in timeline.partition(pending.popleft()))
                                    emit(dict(job='speakers', at_s=edge / RATE, duration_s=state['total'], speakers=ready))

                                gate = getattr(getattr(diarizer, '__self__', None), 'voice_gate', None) or threading.Lock()
                                with gate:
                                    try:
                                        engine = diarizer(settings)
                                        report = voices_progress(db, state)
                                        report(0)
                                        with reader(path) as (_, blocks):
                                            rows = [numbers(row) for row in label(rows, blocks, engine, report, pieces=progress,
                                                                                  audio_clock=not second_pass)]
                                    except Exception:
                                        owner = getattr(diarizer, '__self__', None)
                                        if isinstance(owner, Loaded):
                                            owner.speakers = None
                                        raise
                        except MediaError:
                            raise
                        except Exception:
                            state['error'] = dict(code='speakers', message=say('core.file.speakers-failed'))
                    if voice and not rows:
                        voice.finish(db, state)
                    write_transcript(folder, rows)
                state['stage'] = 'done'
                state.pop('voices', None)
                with db:
                    db.execute('DELETE FROM transcript')
                    db.execute('UPDATE state SET data = ?', (json.dumps(state, ensure_ascii=False),))
                if not rows:
                    emit(dict(job='speakers', state='skipped', reason='silence'))
                elif settings.get('diarization_models') and not state['error']:
                    emit(dict(job='speakers', revise={'speakers': [speaker_piece(row) for row in rows]}))
                return 0
            except BaseException as error:
                if voice:
                    voice.cancel()
                if not isinstance(error, Exception):
                    raise
                # Only durable checkpoints may advance the cursor after a failed write.
                state = state_of(db)
                state['error'] = dict(code=error.code, message=str(error)) if isinstance(error, MediaError) else dict(
                    code='processing', message=say('core.file.failed', error=type(error).__name__))
                checkpoint(db, state)
                return 1


def request_of(request):
    settings = request['settings']
    for name in ('gigaam_vad_assets', 'gigaam_text_assets', 'parakeet_assets', 'encoder', 'model_cache', 'diarization_models'):
        if settings.get(name):
            settings[name] = Path(settings[name])
    if settings.get('model_cache'):
        settings['model_cache'] /= 'file-import'
    return Path(request['folder']), settings


class Loaded:
    """Models stay loaded between files of one worker. The pool restarts it when settings change."""

    def __init__(self, models=None, speakers=None):
        self.make_models = models or models_for
        self.make_speakers = speakers or speaker_models
        self.speech = self.speakers = None
        self.loading = threading.Lock()
        self.voice_gate = threading.Lock()

    def models(self, settings):
        if self.speech is None:
            with self.loading:
                self.speech = self.make_models(settings)
        return self.speech

    def diarizer(self, settings):
        if self.speakers is None:
            self.speakers = self.make_speakers(settings)
        return OnlineDiarization(self.speakers, **settings.get('diarization_options', {}))


def serve_files(requests, reply, work=transcribe, loaded=None):
    loaded = loaded or Loaded()
    speakers = queue.Queue()
    slots = threading.Semaphore(2)
    writing = threading.Lock()

    def emit(folder, piece):
        with writing:
            reply(dict(work=dict(call=folder.name, **piece)))

    def finish(request, code):
        with writing:
            reply(dict(id=request, code=code))
        slots.release()

    def label_files():
        while (item := speakers.get()) is not None:
            request, folder, settings, lock, only_voices, following = item
            try:
                with lock:
                    if only_voices:
                        with loaded.voice_gate:
                            code = find_speakers(folder, settings, diarizer=loaded.diarizer,
                                                 emit=lambda piece: emit(folder, piece))
                            if code:
                                loaded.speakers = None
                    else:
                        code = work(folder, settings, models=loaded.models, diarizer=loaded.diarizer, locked=True,
                                    emit=lambda piece: emit(folder, piece), **following)
                if work is not transcribe and (code or (imported(folder) or {}).get('error')):
                    loaded.speakers = None
            except Exception:
                code = 1
                if work is not transcribe:
                    loaded.speakers = None
            finish(request, code)

    thread = threading.Thread(target=label_files, name='file speakers')
    thread.start()
    try:
        for line in requests:
            slots.acquire()
            message = json.loads(line)
            request = message['id']
            following = {}
            try:
                folder, settings = request_of(message)
                only_voices = message.get('find_speakers', False)
                only_text = (fill_gaps if message.get('find_text') else
                             hear_again if message.get('recognize_again') else None)
                following = {'following': {}} if work is transcribe and settings.get('diarization_models') and not only_voices and not only_text else {}
                with ExitStack() as lock:
                    code = 2
                    if lock.enter_context(recording_lock(folder)):
                        code = 0 if only_voices else only_text(
                            folder, settings, models=loaded.models, emit=lambda piece, folder=folder: emit(folder, piece),
                            **({'save': leave_filled} if only_text is fill_gaps else {})
                        ) if only_text else work(folder, settings, models=loaded.models, diarizer=loaded.diarizer,
                                    speech_only=True, locked=True, emit=lambda piece, folder=folder: emit(folder, piece),
                                    **following)
                    if not code and not only_text and (only_voices or (imported(folder) or {}).get('stage') == 'speakers'):
                        if not only_voices:
                            emit(folder, dict(job='text', state='done'))
                        # The file stays locked while it waits for the other thread.
                        speakers.put((request, folder, settings, lock.pop_all(), only_voices, following))
                        continue
            except Exception:
                voice = following.get('following', {}).get('voice')
                if voice:
                    voice.cancel()
                code = 1
            finish(request, code)
    finally:
        speakers.put(None)
        thread.join()


def run_worker():
    parent = private_stdin()
    replies = private_stdout()
    requests = queue.SimpleQueue()

    def watch_parent():
        # EOF means the core closed us or died.
        for line in parent:
            message = json.loads(line)
            choose(message['language'])
            if 'id' in message:  # Otherwise only the language has changed.
                requests.put(line)
        os._exit(1)

    threading.Thread(target=watch_parent, daemon=True).start()
    # The core drains outstanding requests before replacing a tainted worker.
    serve_files(iter(requests.get, None), lambda result: write_all(replies, json.dumps(result).encode() + b'\n'))
    return 0


if __name__ == '__main__':
    os._exit(run_worker())
