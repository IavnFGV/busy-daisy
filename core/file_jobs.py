"""Schedule file transcription beside live recording."""

from contextlib import contextmanager, suppress
import os
import re
from pathlib import Path
import signal
import sqlite3
import subprocess
import threading
from queue import Empty, SimpleQueue

from archive import NAME, find_call, no_speech
from call_sound import own_sound
from file_audio import MediaError, hold_source, identify, local_attributes, match, media_kind, open_sound
from file_process import Job, Workers
from file_transcription import DATABASE, checkpoint, create_import, imported, status, store, waiting_stages
from recording_info import read_info, write_info
from segment import RATE
from session import new_recording_folder, recording_lock, write_transcript
from words import say


STORAGE = (OSError, sqlite3.Error)
STOP_TIMEOUT = 0.1
KILLED = 1 if os.name == 'nt' else -signal.SIGKILL


def selected_source(path):
    source = identify(path)
    for folder in Path(source['path']).parents:
        if NAME.fullmatch(folder.name):
            with os.scandir(folder) as entries:
                if any(entry.name.casefold() in ('session.json', 'mic.wav', 'system.wav', DATABASE)
                       and entry.is_file(follow_symlinks=False) for entry in entries):
                    raise MediaError('managed_file', say('core.file.already-in-call'))
    return source


def own_call(folder, whole):
    """A saved call of this program as the queue sees a ready file. MediaError says why it cannot be heard again."""
    lengths = own_sound(folder, whole)
    total = max(lengths.values())
    name = read_info(folder, from_file=False)['title'] or f'{folder.name[6:8]}.{folder.name[4:6]}.{folder.name[:4]} {folder.name[9:11]}:{folder.name[11:13]}'
    return dict(name=name, stage='done', position=0, done=round(total * RATE), total=total, error=None)


def terminated(process, notified):
    try:
        with suppress(OSError, subprocess.TimeoutExpired):
            process.kill()
            process.wait(timeout=STOP_TIMEOUT)
    finally:
        notified.set()


class Slot:
    def __init__(self, folder):
        self.folder = folder
        self.process = None
        self.wanted = True
        self.starting = False
        self.stopping = None
        self.send_failed = False
        self.isolated = False
        self.retry_crash = False
        self.text_work = False
        self.speakers_work = False
        self.speakers_revise = None
        self.speakers_reason = None
        self.cold = False
        self.old_stages = None


# What the worker is asked to do at each stage of repeated work.
REPEATED = dict(speakers='find_speakers', gaps='find_text', again='recognize_again')


class FileJobs:
    def __init__(self, settings, lock, report, start=None, observe=None, before_start=None, work=None, speakers_ready=None,
                 text_ready=None):
        self.settings, self.lock, self.report = settings, lock, report
        self.start = Workers() if start is None else start
        self.observe = observe
        self.before_start = before_start
        self.work, self.speakers_ready, self.text_ready = work, speakers_ready, text_ready
        self.may_repeat = lambda folder, command: None  # Raises when the recording is busy with something else. Called under `lock`.
        self.voices = {}
        self.taken = set()  # Being looked at before repeated work: busy for everyone else.
        self.slots = []
        self.previous = None
        self.pending = []
        self.jobs = {}
        self.live = False
        self.closed = threading.Event()
        self.thread = threading.Thread(target=self.watch, name='file imports', daemon=True)
        self.thread.start()

    @property
    def folder(self):
        return self.slots[0].folder if self.slots else self.previous

    @property
    def process(self):
        return self.slots[0].process if self.slots else None

    @property
    def last(self):
        return self.jobs.get(self.folder)

    def owns(self, folder):
        with self.lock:
            return any(slot.folder == folder and slot.process is not None for slot in self.slots)

    def watch(self):
        try:
            while not self.closed.wait(0.25):
                with suppress(*STORAGE):
                    self.tick()
                self.unload(self.live)
        finally:
            self.release_jobs()

    def release_jobs(self):
        with self.lock:
            for slot in self.slots:
                if slot.process is not None:
                    with suppress(OSError):
                        slot.process.close()
                    slot.process = None
        self.unload(True)

    def publish(self, slot, phase, data=None, error=None):
        folder = slot.folder
        message = ({**self.jobs[folder], 'state': phase} if data is None else
                   dict(call=folder.name, name=data.get('name') or Path(data['source']['path']).name, state=phase, **status(data)))
        if phase == 'running' and message['stage'] == 'loading':
            # Keep the ring visible until the worker replaces the previous checkpoint.
            if not message['stages'] or message['stages'] == slot.old_stages:
                message['stages'] = waiting_stages() if slot.cold else None
            else:
                slot.old_stages = None
        elif phase == 'waiting':
            message['stages'] = None
        if error is not None:
            message['error'] = dict(code=error.code, message=str(error))
        if message != self.jobs.get(folder):
            self.jobs[folder] = message
            self.report(message)

    def recording(self, folder):
        """What is known of a file on the disk. A call has no such account: what was found when it was asked for."""
        return imported(folder) or self.voices.get(folder, {}).get('call')

    def repeats(self, folder, job):
        return self.voices.get(folder, {}).get('job') == job

    def replaces_text(self, folder):
        """Will the core put the new text in place? Then the minutes, which point to its words, must rest."""
        with self.lock:
            voice = self.voices.get(folder, {})
            return voice.get('stage') == 'again' or voice.get('stage') == 'gaps' and voice.get('call') is not None

    def positions(self):
        if self.work:
            folders = [slot.folder for slot in self.slots if slot.process is None] + self.pending
            for position, folder in enumerate(folders, 1):
                if (self.repeats(folder, 'text') if folder in self.voices else self.jobs[folder]['stage'] in ('loading', 'speech')):
                    self.work.queued(folder.name, 'text', position)
            folders = [slot.folder for slot in self.slots if not slot.speakers_work and
                       (slot.folder not in self.voices or slot.process is None)] + self.pending
            for position, folder in enumerate(folders, 1):
                if self.repeats(folder, 'text'):
                    continue
                duration = self.voices[folder]['duration'] if folder in self.voices else self.jobs[folder]['duration_s']
                self.work.queued(folder.name, 'speakers', position, duration)

    def updates(self, process):
        pieces = getattr(getattr(process, 'worker', process), 'work', None)
        if not isinstance(pieces, SimpleQueue) or self.work is None:
            return
        while True:
            try:
                item = pieces.get_nowait()
            except Empty:
                break
            call = item.pop('call', None)
            job = item.pop('job')
            folder = next((folder for folder in self.voices if folder.name == call), None)
            if folder is not None:
                if 'revise' in item:
                    self.voices[folder]['revise'] = item['revise']
                else:
                    self.work.add(call, job, **item)
                continue
            if job == 'text':
                slot = next((slot for slot in self.slots if slot.folder.name == call and slot.text_work), None)
                if slot is not None:
                    if item.get('state') == 'done':
                        self.work.finish(call, 'text', 'done')
                        slot.text_work = False
                    else:
                        self.work.add(call, job, **item)
                continue
            slot = next((slot for slot in self.slots if slot.folder.name == call), None)
            if slot is not None and job == 'speakers':
                if slot.text_work:
                    self.work.flush_job(call, 'text')
                if item.get('state') == 'skipped':
                    slot.speakers_reason = item['reason']
                    continue
                if not slot.speakers_work:
                    self.work.started(call, job, item.get('duration_s'))
                    slot.speakers_work = True
                if 'revise' in item:
                    slot.speakers_revise = item['revise']
                elif item.get('state') != 'working':
                    self.work.add(call, job, **item)
        self.work.flush()

    def tick(self):
        with self.lock:
            if not self.slots and self.pending:
                self.slots.append(Slot(self.pending.pop(0)))
                self.report(self.last)
            slots = list(self.slots)
            self.positions()
        for slot in slots:
            if self.closed.is_set():
                return
            try:
                self.step(slot)
            except (*STORAGE, ValueError, TypeError, KeyError) as error:
                if isinstance(error, sqlite3.OperationalError) and getattr(error, 'sqlite_errorcode', None) in (
                        sqlite3.SQLITE_BUSY, sqlite3.SQLITE_LOCKED):
                    continue
                # A damaged checkpoint must not cancel the other file.
                if slot.process is None or slot.process.poll() is not None:
                    with self.lock:
                        if slot not in self.slots:
                            continue
                        if slot.process is not None:
                            with suppress(OSError):
                                slot.process.close()
                        slot.process = None
                        self.finish(slot, 'failed', error=MediaError(
                            'storage', say('core.file.data-failed')))
        with self.lock:
            if (len(self.slots) == 1 and self.pending and self.pending[0] not in self.voices and not self.live and
                    self.slots[0].process is not None and not self.slots[0].stopping and
                    not self.slots[0].isolated and self.last['stage'] == 'speakers'):
                self.slots.append(Slot(self.pending.pop(0)))
        if self.observe is not None and not self.closed.is_set():
            with suppress(*STORAGE, ValueError, TypeError):
                self.observe()

    def ready(self, slot):
        return slot in self.slots and slot.wanted and not self.live and not self.closed.is_set()

    def step(self, slot):
        left = self.recording(slot.folder) if not slot.wanted and self.repeats(slot.folder, 'text') else None
        with self.lock:
            if slot not in self.slots:
                return
            process = slot.process
            if process is None:
                if not slot.wanted:
                    self.finish(slot, 'paused', left if self.repeats(slot.folder, 'text') else None)
                    return
                if not self.ready(slot):
                    self.publish(slot, 'waiting')
                    return
                if any(other.stopping for other in self.slots):
                    return
                if slot is not self.slots[0] and (self.slots[0].process is None or
                        self.slots[0].isolated or self.last['stage'] != 'speakers'):
                    return
        if process is not None:
            result = process.poll()
            with self.lock:
                self.updates(process)
            if self.closed.is_set():
                return
            if result is not None:
                self.reap(slot, result)
                return
            if isinstance(process, Job) and not slot.stopping:
                process.speak()
            if not slot.stopping and not self.live:
                data = self.recording(slot.folder)
                with self.lock:
                    if not slot.stopping and not self.live:
                        if data is None:
                            self.interrupt()
                        else:
                            if slot.folder not in self.voices:
                                self.publish(slot, 'running', data)
            return

        data = self.recording(slot.folder)
        with self.lock:
            if not self.ready(slot):
                return
            if data is None:
                raise FileNotFoundError(slot.folder / DATABASE)
            if data['stage'] == 'done' and slot.folder not in self.voices:
                self.finish(slot, 'done', data)
                return
        try:
            settings = self.settings()
            if slot.folder in self.voices:
                settings = {**settings, REPEATED[self.voices[slot.folder]['stage']]: True}
            with self.lock:
                if not self.ready(slot):
                    return
                if self.before_start is not None:
                    if not self.before_start(None if slot.folder in self.voices else slot.folder):
                        return
                    if (slot.folder not in self.voices and data['stage'] == 'loading' and
                            not data['position'] and no_speech(slot.folder, ready=True) == 'silence'):
                        self.finish_silence(slot, data)
                        return
                slot.starting = True
                slot.old_stages = data.get('stages')
            process = self.start(slot.folder, settings)
        except Exception:
            with self.lock:
                slot.starting = False
                if self.ready(slot):
                    self.finish(slot, 'failed', data, MediaError('processing', say('core.file.not-started')))
            return

        with self.lock:
            slot.starting = False
            slot.process = process
            if process is None:
                return
            slot.cold = isinstance(process, Job) and process.cold
            if not self.ready(slot) or any(other.stopping for other in self.slots):
                self.interrupt()
                return
            if self.work and slot.folder not in self.voices and data['stage'] in ('loading', 'speech'):
                self.work.started(slot.folder.name, 'text')
                slot.text_work = True
            if slot.folder not in self.voices and data['stage'] == 'loading':
                self.publish(slot, 'running', data)
        try:
            process.send()
        except OSError:
            with self.lock:
                active = [other for other in self.slots if other.process is not None]
                if len(active) > 1:
                    for other in active:
                        other.isolated = other.retry_crash = True
                else:
                    slot.send_failed = not slot.stopping
                self.interrupt()
        else:
            with self.lock:
                if not slot.stopping and not self.closed.is_set():
                    if slot.folder in self.voices:
                        if self.work:
                            self.work.started(slot.folder.name, self.voices[slot.folder]['job'])
                        self.publish(slot, 'running', {**data, 'stage': self.voices[slot.folder]['stage'], 'error': None})
                    else:
                        self.publish(slot, 'running', data)
                    self.positions()

    def finish_silence(self, slot, data):
        with recording_lock(slot.folder) as free:
            if not free or imported(slot.folder) != data:
                return
            with hold_source(data['source']), open_sound(data['source']['path']) as (duration, _):
                position = round(duration * RATE)
                write_transcript(slot.folder, [])
                data = dict(data, stage='done', total=duration, position=position, done=position, error=None)
                with store(slot.folder) as db:
                    checkpoint(db, data)
        slot.speakers_reason = 'silence'
        self.finish(slot, 'done', data)

    def reap(self, slot, result):
        process = slot.process
        with self.lock:
            interrupted = (slot.stopping is not None and result == KILLED and not slot.send_failed
                           and (not isinstance(process, Job) or process.crashed()))
            if isinstance(process, Job) and process.crashed() and not interrupted:
                peers = [other for other in self.slots if isinstance(other.process, Job)
                         and other.process.worker is process.worker and other.process.crashed()]
                if len(peers) == 2:
                    for other in peers:
                        other.isolated = True
                        other.retry_crash = True
        retry = interrupted or slot.retry_crash
        if slot.folder in self.voices:
            if result == 0 and not retry and self.replaces_text(slot.folder) and self.text_ready:
                try:
                    self.text_ready(slot.folder)  # Takes the locks it needs itself.
                except Exception:
                    result = 1  # The present text stays.
            # The end of a call waits for `lock`: the disk is read and written before it.
            data = self.recording(slot.folder)
            if result not in (0, 2) and not retry and data is not None and not data['error'] and self.repeats(slot.folder, 'speakers'):
                data['error'] = dict(code='speakers', message=say('core.file.speakers-failed'))
                with recording_lock(slot.folder) as free:
                    if free:
                        with store(slot.folder) as db:
                            checkpoint(db, data)
            with self.lock:
                process.close()
                slot.process = slot.stopping = None
                slot.send_failed = slot.retry_crash = False
                if retry or result == 2:
                    if self.work:
                        self.work.finish(slot.folder.name, self.voices[slot.folder]['job'], 'skipped', 'busy' if slot.wanted else 'stopped')
                    if slot.wanted:
                        self.voices[slot.folder]['revise'] = None
                        self.publish(slot, 'waiting')
                        self.positions()
                    else:
                        self.finish(slot, 'paused', data)
                else:
                    self.finish(slot, 'done' if result == 0 else 'failed', data)
            return
        error = None
        if retry or result == 2:
            data = imported(slot.folder)
            if result == 2 and not retry:
                error = MediaError('busy', say('core.file.busy-elsewhere'))
        else:
            with recording_lock(slot.folder) as free:
                if not free:
                    return
                data = imported(slot.folder)
                if data and data['stage'] != 'done' and not data['error']:
                    data['error'] = dict(code='processing', message=(
                        say('core.file.ended-with-code', code=result)))
                    with store(slot.folder) as db:
                        checkpoint(db, data)
        if data is None:
            raise FileNotFoundError(slot.folder / DATABASE)
        with self.lock:
            process.close()
            slot.process = slot.stopping = None
            slot.send_failed = slot.retry_crash = False
            if retry and not data['error'] and data['stage'] != 'done' and self.work and slot.text_work:
                self.work.finish(slot.folder.name, 'text', 'skipped', 'busy')
                slot.text_work = False
            if retry and not data['error'] and data['stage'] != 'done' and self.work:
                self.work.finish(slot.folder.name, 'speakers', 'skipped', 'busy')
                slot.speakers_work = False
                slot.speakers_revise = slot.speakers_reason = None
            if data['stage'] == 'done':
                self.finish(slot, 'done', data)
            elif not retry or data['error']:
                self.finish(slot, 'failed', data, error)
            elif slot.wanted:
                self.publish(slot, 'waiting', data)
            else:
                self.finish(slot, 'paused', data)

    def finish(self, slot, phase, data=None, error=None):
        front = slot is self.slots[0]
        self.slots.remove(slot)
        if front:
            self.previous = slot.folder
        voice = self.voices.pop(slot.folder, None)
        if voice is None and self.work:
            self.work.finish(slot.folder.name, 'text',
                             'done' if phase == 'done' else 'skipped' if phase == 'paused' else 'failed',
                             None if phase == 'done' else 'busy' if phase == 'paused' else 'error')
        if voice is None and self.work:
            code = ((data or {}).get('error') or {}).get('code')
            reason = slot.speakers_reason if phase == 'done' and not code else None
            if phase == 'paused' or (error is not None and error.code == 'busy'):
                self.work.finish(slot.folder.name, 'speakers', 'skipped', 'busy')
            elif phase != 'done' or code:
                self.work.finish(slot.folder.name, 'speakers', 'failed',
                                 code if code in ('offline', 'missing') else 'error')
            elif reason:
                self.work.finish(slot.folder.name, 'speakers', 'skipped', reason)
            else:
                self.work.finish(slot.folder.name, 'speakers', 'done', revise=slot.speakers_revise)
        if voice is not None:
            if self.work:
                code = (data or {}).get('error') or {}
                reason = code.get('code')
                self.work.finish(slot.folder.name, voice['job'],
                                 'done' if phase == 'done' else 'skipped' if phase == 'paused' else 'failed',
                                 None if phase == 'done' else 'stopped' if phase == 'paused' else
                                 reason if reason in ('offline', 'missing') else 'error',
                                 revise=voice['revise'] if phase == 'done' else None)
        # The recording itself is ready whatever has happened to the repeated work.
        ready = voice is not None and voice['job'] == 'text' and data is not None
        self.publish(slot, 'done' if ready else phase, data, error)
        if voice is not None and phase == 'done' and self.speakers_ready:
            self.speakers_ready(slot.folder)
        self.positions()
        if front and self.slots:
            self.report(self.last)

    def busy(self, folder):
        with self.lock:
            return folder in self.taken or folder in self.pending or any(slot.folder == folder for slot in self.slots)

    def enqueue(self, folder, data):
        with self.lock:
            if self.busy(folder):
                return False
            slot = Slot(folder)
            if self.slots or self.pending:
                self.pending.append(folder)
                self.publish(slot, 'waiting', data)
            else:
                slot.old_stages = data.get('stages')
                if not self.live and data['stage'] == 'loading' and isinstance(self.start, Workers):
                    slot.cold = True
                    with suppress(OSError, ValueError, TypeError):
                        slot.cold = not self.start.warm(self.settings())
                self.slots.append(slot)
                self.publish(slot, 'waiting' if self.live else 'running', data)
        return True

    def find_speakers(self, folder):
        return self.repeat(folder, 'speakers', 'speakers')

    def find_text(self, folder):
        return self.repeat(folder, 'text', 'gaps')

    def recognize_again(self, folder):
        return self.repeat(folder, 'text', 'again')

    def repeat(self, folder, job, stage):
        with self.lock:
            if self.busy(folder):
                raise MediaError('busy', say('core.record.processing'))
            self.taken.add(folder)
        try:
            data = self.repeatable(folder, stage)
            with self.lock:
                self.may_repeat(folder, REPEATED[stage])  # A call or the minutes may have begun meanwhile.
                self.taken.discard(folder)
                self.voices[folder] = dict(job=job, stage=stage, duration=data['total'], revise=None, call=None if 'source' in data else data)
                self.enqueue(folder, {**data, 'stage': stage, 'error': None})
                self.positions()
                return True
        finally:
            with self.lock:
                self.taken.discard(folder)

    def repeatable(self, folder, stage):
        """Any disk here may be slow, and the end of a call waits for `lock`: so never under it."""
        try:
            file = imported(folder)
            if file is None and stage == 'speakers':
                raise MediaError('unavailable', say('core.speaker.only-in-file'))
            if file is not None:
                if file['stage'] != 'done':
                    raise MediaError('unavailable', say('core.file.finish-first'))
                if not (folder / 'session.json').is_file():
                    raise MediaError('unavailable', say('core.file.no-transcript'))
                local_attributes(folder / 'session.json', strict=True)
                match(file['source'], identify(file['source']['path']))
            data = file or own_call(folder, whole=stage == 'again')
        except MediaError as error:
            raise MediaError('unavailable', str(error)) from error
        with recording_lock(folder) as free:
            if not free or imported(folder) != file:  # Another copy of the program is at work, or has been meanwhile.
                raise MediaError('busy', say('core.record.processing'))
        return data

    def add(self, root, path):
        source = selected_source(path)
        root.mkdir(parents=True, exist_ok=True)
        with os.scandir(root) as entries:
            folders = [folder for entry in entries if (folder := find_call(root, entry.name))]
        for previous in sorted(folders):
            data = None
            with suppress(*STORAGE, ValueError, TypeError):
                data = imported(previous)
            if data and all(os.path.normcase(data['source'][key]) == os.path.normcase(source[key]) if key == 'path'
                            else data['source'][key] == source[key] for key in ('path', 'size', 'mtime_ns')):
                return dict(changed=False, same=previous.name)
        kind = media_kind(source)
        folder = new_recording_folder(root)
        try:
            create_import(folder, source)
            write_info(folder, dict(title=Path(source['path']).stem, kind=kind, marked=False))
        except STORAGE:
            (folder / DATABASE).unlink(missing_ok=True)
            (folder / 'recording.json').unlink(missing_ok=True)
            (folder / 'recording.json.part').unlink(missing_ok=True)
            folder.rmdir()
            raise
        self.enqueue(folder, imported(folder))
        return dict(changed=True, call=folder.name)

    def add_many(self, root, paths):
        if not isinstance(paths, list) or not paths or any(not isinstance(path, str) for path in paths):
            raise MediaError('bad_arguments', say('core.file.need-paths'))
        def order(path):
            return [(1, int(part)) if part.isdecimal() else (0, part.casefold())
                    for part in re.split(r'(\d+)', Path(path).name)]
        results = []
        for path in sorted(paths, key=order):
            try:
                results.append(dict(path=path, **self.add(root, path)))
            except STORAGE as error:
                results.append(dict(path=path, changed=False, error=dict(
                    code=getattr(error, 'code', 'storage'), message=str(error) if isinstance(error, MediaError)
                    else say('core.file.data-failed'))))
        return dict(changed=any(item['changed'] for item in results), files=results)

    def resume(self, folder):
        if self.busy(folder):
            return False
        with recording_lock(folder) as free:
            if not free:
                raise MediaError('busy', say('core.file.busy-elsewhere'))
            data = imported(folder)
            if data is None:
                raise MediaError('not_file', say('core.file.recorded-here'))
            if data['stage'] == 'done':
                return False
            match(data['source'], selected_source(data['source']['path']))
            data['error'] = None
            with store(folder) as db:
                checkpoint(db, data)
        return self.enqueue(folder, data)

    def pause(self, folder):
        data = self.recording(folder) if self.repeats(folder, 'text') else None  # Not under `lock`.
        with self.lock:
            if folder in self.pending:
                self.pending.remove(folder)
                voice = self.voices.pop(folder, None)
                if voice is not None and self.work:
                    self.work.finish(folder.name, voice['job'], 'skipped', 'stopped')
                elif self.work:
                    self.work.finish(folder.name, 'text', 'skipped', 'busy')
                    self.work.finish(folder.name, 'speakers', 'skipped', 'busy')
                self.positions()
                again = voice is not None and voice['job'] == 'text'
                self.jobs[folder] = {**self.jobs[folder], **(dict(state='done', stage='done') if again else dict(state='paused'))}
                self.report(self.jobs[folder])
                return True
            slot = next((slot for slot in self.slots if slot.folder == folder and slot.wanted), None)
            if slot is None:
                return False
            if (isinstance(slot.process, Job) and not slot.stopping and
                    slot.process.poll() is not None and not slot.process.crashed()):
                return False
            slot.wanted = False
            if slot.process is not None:
                self.interrupt()
            elif not slot.starting:  # A starting file has not joined the worker yet: step() looks at it next.
                self.finish(slot, 'paused', data if self.repeats(folder, 'text') else None)
            return True

    def relink(self, folder, path):
        if self.busy(folder):
            raise MediaError('busy', say('core.file.stop-first'))
        with recording_lock(folder) as free:
            if not free:
                raise MediaError('busy', say('core.file.busy-elsewhere'))
            data = imported(folder)
            if data is None:
                raise MediaError('not_file', say('core.file.recorded-here'))
            source = match(data['source'], selected_source(path))
            changed = source != data['source']
            if changed:
                data.update(source=source, error=None if data['stage'] != 'done' else data['error'])
                with store(folder) as db:
                    checkpoint(db, data)
            return changed, data

    def forget(self, folder):
        with self.lock:
            self.jobs.pop(folder, None)
            if folder == self.previous:
                self.previous = None

    def unload(self, now):
        # Idle models leave after a quiet spell; a live call takes the memory and NPU at once.
        action = getattr(self.start, 'release' if now else 'trim', None)
        if callable(action):
            with suppress(OSError):
                action()

    def interrupt(self):
        active = [slot for slot in self.slots if slot.process is not None]
        if not active:
            return None
        notified = next((slot.stopping for slot in active if slot.stopping is not None), None)
        if notified is None:
            notified = threading.Event()
            running = [slot.process for slot in active if slot.process.poll() is None]
            target = next((slot.process for slot in active if isinstance(slot.process, Job)),
                          running[0] if running else None)
            if target is not None:
                if isinstance(target, Job):
                    target.stop_group()
                threading.Thread(target=terminated, args=(target, notified), daemon=True).start()
            else:
                notified.set()
        for slot in active:
            slot.stopping = notified
        return notified

    @contextmanager
    def live_start(self):
        with self.lock:
            self.live = True
            notified = self.interrupt()
        self.unload(True)
        if notified is not None:
            notified.wait(STOP_TIMEOUT)
        try:
            yield
        except BaseException:
            with self.lock:
                self.live = False
            raise

    def close(self):
        with self.lock:
            self.closed.set()
            notified = self.interrupt()
        self.unload(True)
        if notified is not None:
            notified.wait(STOP_TIMEOUT)
        self.thread.join(STOP_TIMEOUT)
        if not self.thread.is_alive():
            self.release_jobs()
