"""Resume and transcribe a single mixed track. No live capture or service."""

from contextlib import ExitStack, closing, contextmanager, nullcontext
import json
import os
from pathlib import Path
import queue
import sqlite3
import threading

import numpy as np

from audio import EMPTY_PCM
from diarization import OnlineDiarization, SpeakerTimeline, default_speaker
from diarization_models import DiarizationModels
from file_audio import MediaError, hold_source, identify, local_attributes, match, open_sound
from pipes import private_stdin, private_stdout, write_all
from recognition import GigaVAD, Parakeet
from segment import OVERLAP, RATE, SHIFT, Segmenter, Word, stitch
from session import recording_lock, seconds, text, write_transcript


DATABASE = 'file-import.sqlite3'
SEGMENT_STATE = ('offset', 'edge', 'speech_start', 'low', 'origin', 'last_draft', 'seam')
CHECKPOINT = 2 * RATE


@contextmanager
def store(folder, create=False):
    path = folder / DATABASE
    target = str(path) if create else path.as_uri() + '?mode=rw'
    with closing(sqlite3.connect(target, uri=not create, timeout=0.1)) as db:
        yield db


def create_import(folder, source):
    with store(folder, create=True) as db, db:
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
    if state['stage'] == 'speech' and state['total'] is not None and state['total'] > 0:
        progress = min(100, max(0, 100 * state['done'] / RATE / state['total']))
    return dict(processed_s=state['done'] / RATE, duration_s=state['total'], error=state['error'],
                stage=state['stage'], progress=progress)


def has_import(folder):
    path = folder / DATABASE
    local_attributes(path)
    return path.is_file()


def imported(folder):
    if has_import(folder):
        with store(folder) as db:
            return state_of(db)


class Pieces:
    def __init__(self, model, pending, committed):
        self.model = model
        self.pending = [Word(*word) for word in pending]
        self.committed = committed
        self.rows = []

    def __call__(self, piece):
        if piece.kind == 'draft':
            return
        try:
            current = self.model.decode(piece.samples, piece.origin)
        except Exception:
            try:
                current = self.model.decode(piece.samples, piece.origin)
            except Exception as error:
                raise MediaError('processing', 'Модель не смогла распознать фрагмент. Обработку можно продолжить.') from error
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
                track='system', start=(combined[0].start if combined else start) / RATE,
                end=combined[-1].end / RATE if combined and combined[-1].end is not None else None,
                speech_start=start / RATE, speech_end=end / RATE,
                text=text(combined), words=[seconds(word) for word in combined], delay_s=0,
                status='ok' if combined else 'unrecognized', failed_chunks=0, empty_chunks=empty,
                incomplete=bool(empty),
            )))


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


def recognize(db, state, blocks, vad, model):
    saved_segment = state['segment'] or {}
    pieces = Pieces(model, state['pending'], committed_edge(db, saved_segment.get('seam')))
    segment = Segmenter(vad, pieces)
    position = 0
    saved = state['position']
    for key, value in saved_segment.items():
        if key in SEGMENT_STATE:
            setattr(segment, key, value)
    def save(final=False):
        done = segment.edge if segment.speech_start is None else segment.origin
        state.update(position=position, done=max(state['done'], done), pending=[
            (word.text, word.start, word.end) for word in pieces.pending],
            segment={key: getattr(segment, key) for key in SEGMENT_STATE})
        if final:
            state.update(stage='speakers', done=position, total=position / RATE)
        checkpoint(db, state, pieces.rows)
        pieces.rows.clear()

    for block in blocks:
        start, position = position, position + len(block)
        if start < saved:
            lo, hi = max(start, segment.offset), min(saved, position)
            if hi > lo:
                segment.audio = np.concatenate((segment.audio, block[lo - start:hi - start]))
            block = block[max(0, saved - start):]
        if len(block):
            segment.push(block)
            if pieces.rows or position - state['position'] >= CHECKPOINT:
                save()
    if position < saved:
        raise MediaError('different_file', 'Звук заканчивается раньше сохранённого места. Укажите исходный файл.')
    if not position:
        raise MediaError('no_audio', 'В файле нет звука для распознавания.')
    segment.push(EMPTY_PCM, final=True)
    save(final=True)


def label(rows, blocks, engine):
    timeline = SpeakerTimeline()
    for block in blocks:
        for _, spans in engine.push(block):
            timeline.extend(spans)
    for _, spans in engine.push(EMPTY_PCM, final=True):
        timeline.extend(spans)
    if hasattr(engine, 'recluster'):
        timeline.replace(engine.recluster())
    return [part for row in rows for part in timeline.partition(row)]


def models_for(settings):
    return GigaVAD(settings['gigaam_vad_assets'], settings['vad_threads']), Parakeet(settings)


def diarizer_for(settings):
    models = DiarizationModels(settings['diarization_models'], settings.get('diarization_threads', 2))
    return OnlineDiarization(models, **settings.get('diarization_options', {}))


def transcribe(folder, settings, *, reader=open_sound, models=models_for, diarizer=diarizer_for, speech_only=False,
               locked=False):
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
            try:
                with hold_source(state['source']):
                    path = state['source']['path']
                    if state['stage'] in ('loading', 'speech'):
                        with reader(path) as (duration, blocks):
                            state['total'] = duration
                            state['stage'] = 'loading'
                            checkpoint(db, state)
                            loaded = models(settings)
                            state['stage'] = 'speech'
                            checkpoint(db, state)
                            recognize(db, state, blocks, *loaded)
                    if speech_only:
                        return 0
                    rows = [{**row, 'utterance_id': key} for key, row in enumerate(rows_of(db))]
                    if settings.get('diarization_models') and rows:
                        try:
                            with reader(path) as (_, blocks):
                                rows = label(rows, blocks, diarizer(settings))
                        except MediaError:
                            raise
                        except Exception:
                            state['error'] = dict(code='speakers', message='Не удалось различить собеседников. Текст сохранён.')
                    write_transcript(folder, rows)
                state['stage'] = 'done'
                with db:
                    db.execute('DELETE FROM transcript')
                    db.execute('UPDATE state SET data = ?', (json.dumps(state, ensure_ascii=False),))
                return 0
            except Exception as error:
                # Only durable checkpoints may advance the cursor after a failed write.
                state = state_of(db)
                state['error'] = dict(code=error.code, message=str(error)) if isinstance(error, MediaError) else dict(
                    code='processing', message=f'Не удалось обработать файл ({type(error).__name__}).')
                checkpoint(db, state)
                return 1


def request_of(request):
    settings = request['settings']
    for name in ('gigaam_vad_assets', 'parakeet_assets', 'encoder', 'model_cache', 'diarization_models'):
        if settings.get(name):
            settings[name] = Path(settings[name])
    if settings.get('model_cache'):
        settings['model_cache'] /= 'file-import'
    return Path(request['folder']), settings


class Loaded:
    """Models stay loaded between files of one worker. The pool restarts it when settings change."""

    def __init__(self, models=None, speakers=None):
        self.make_models = models or models_for
        self.make_speakers = speakers or (lambda settings: DiarizationModels(
            settings['diarization_models'], settings.get('diarization_threads', 2)))
        self.speech = self.speakers = None
        self.loading = threading.Lock()

    def models(self, settings):
        if self.speech is None:
            with self.loading:
                self.speech = self.make_models(settings)
        return self.speech

    def diarizer(self, settings):
        if self.speakers is None:
            with self.loading:
                self.speakers = self.make_speakers(settings)
        return OnlineDiarization(self.speakers, **settings.get('diarization_options', {}))


def serve_files(requests, reply, work=transcribe, loaded=None):
    loaded = loaded or Loaded()
    speakers = queue.Queue()
    slots = threading.Semaphore(2)
    writing = threading.Lock()

    def finish(request, code):
        with writing:
            reply(dict(id=request, code=code))
        slots.release()

    def label_files():
        while (item := speakers.get()) is not None:
            request, folder, settings, lock = item
            try:
                with lock:
                    code = work(folder, settings, models=loaded.models, diarizer=loaded.diarizer, locked=True)
                if code or (imported(folder) or {}).get('error'):
                    loaded.speakers = None
            except Exception:
                code = 1
                loaded.speakers = None
            finish(request, code)

    thread = threading.Thread(target=label_files, name='file speakers')
    thread.start()
    try:
        for line in requests:
            slots.acquire()
            message = json.loads(line)
            request = message['id']
            try:
                folder, settings = request_of(message)
                with ExitStack() as lock:
                    code = 2
                    if lock.enter_context(recording_lock(folder)):
                        code = work(folder, settings, models=loaded.models, diarizer=loaded.diarizer,
                                    speech_only=True, locked=True)
                    if not code and (imported(folder) or {}).get('stage') == 'speakers':
                        # The file stays locked while it waits for the other thread.
                        speakers.put((request, folder, settings, lock.pop_all()))
                        continue
            except Exception:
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
            requests.put(line)
        os._exit(1)

    threading.Thread(target=watch_parent, daemon=True).start()
    # The core drains outstanding requests before replacing a tainted worker.
    serve_files(iter(requests.get, None), lambda result: write_all(replies, json.dumps(result).encode() + b'\n'))
    return 0


if __name__ == '__main__':
    os._exit(run_worker())
