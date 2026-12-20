"""Schedule file transcription beside live recording."""

from contextlib import contextmanager, suppress
import os
import re
from pathlib import Path
import signal
import sqlite3
import subprocess
import threading

from archive import NAME
from file_audio import MediaError, identify, match, media_kind
from file_process import Job, Workers
from file_transcription import DATABASE, checkpoint, create_import, imported, status, store
from recording_info import write_info
from session import new_recording_folder, recording_lock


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
                    raise MediaError('managed_file', 'Этот файл уже в папке сохранённого звонка. Выберите исходный файл вне неё.')
    return source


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


class FileJobs:
    def __init__(self, settings, lock, report, start=None, observe=None, before_start=None):
        self.settings, self.lock, self.report = settings, lock, report
        self.start = Workers() if start is None else start
        self.observe = observe
        self.before_start = before_start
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
                   dict(call=folder.name, name=Path(data['source']['path']).name, state=phase, **status(data)))
        if error is not None:
            message['error'] = dict(code=error.code, message=str(error))
        if message != self.jobs.get(folder):
            self.jobs[folder] = message
            self.report(message)

    def tick(self):
        with self.lock:
            if not self.slots and self.pending:
                self.slots.append(Slot(self.pending.pop(0)))
                self.report(self.last)
            slots = list(self.slots)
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
                            'storage', 'Не удалось прочитать или сохранить данные файла.'))
        with self.lock:
            if (len(self.slots) == 1 and self.pending and not self.live and
                    self.slots[0].process is not None and not self.slots[0].stopping and
                    not self.slots[0].isolated and self.last['stage'] == 'speakers'):
                self.slots.append(Slot(self.pending.pop(0)))
        if self.observe is not None and not self.closed.is_set():
            with suppress(*STORAGE, ValueError, TypeError):
                self.observe()

    def ready(self, slot):
        return slot in self.slots and slot.wanted and not self.live and not self.closed.is_set()

    def step(self, slot):
        with self.lock:
            if slot not in self.slots:
                return
            process = slot.process
            if process is None:
                if not slot.wanted:
                    self.finish(slot, 'paused')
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
            if self.closed.is_set():
                return
            if result is not None:
                self.reap(slot, result)
            elif not slot.stopping and not self.live:
                data = imported(slot.folder)
                with self.lock:
                    if not slot.stopping and not self.live:
                        if data is None:
                            self.interrupt()
                        else:
                            self.publish(slot, 'running', data)
            return

        data = imported(slot.folder)
        with self.lock:
            if not self.ready(slot):
                return
            if data is None:
                raise FileNotFoundError(slot.folder / DATABASE)
            if data['stage'] == 'done':
                self.finish(slot, 'done', data)
                return
        try:
            settings = self.settings()
            with self.lock:
                if not self.ready(slot):
                    return
                if self.before_start is not None:
                    self.before_start()
                slot.starting = True
            process = self.start(slot.folder, settings)
        except Exception:
            with self.lock:
                slot.starting = False
                if self.ready(slot):
                    self.finish(slot, 'failed', data, MediaError('processing', 'Не удалось запустить обработку файла.'))
            return

        with self.lock:
            slot.starting = False
            slot.process = process
            if process is None:
                return
            if not self.ready(slot) or any(other.stopping for other in self.slots):
                self.interrupt()
                return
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
                    self.publish(slot, 'running', data)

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
        error = None
        if retry or result == 2:
            data = imported(slot.folder)
            if result == 2 and not retry:
                error = MediaError('busy', 'Этот файл обрабатывает другая копия программы.')
        else:
            with recording_lock(slot.folder) as free:
                if not free:
                    return
                data = imported(slot.folder)
                if data and data['stage'] != 'done' and not data['error']:
                    data['error'] = dict(code='processing', message=(
                        f'Процесс обработки завершился с кодом {result}. Обработку можно продолжить.'))
                    with store(slot.folder) as db:
                        checkpoint(db, data)
        if data is None:
            raise FileNotFoundError(slot.folder / DATABASE)
        with self.lock:
            process.close()
            slot.process = slot.stopping = None
            slot.send_failed = slot.retry_crash = False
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
        self.publish(slot, phase, data, error)
        if front and self.slots:
            self.report(self.last)

    def busy(self, folder):
        with self.lock:
            return folder in self.pending or any(slot.folder == folder for slot in self.slots)

    def enqueue(self, folder, data):
        with self.lock:
            if self.busy(folder):
                return False
            slot = Slot(folder)
            if self.slots or self.pending:
                self.pending.append(folder)
                self.publish(slot, 'waiting', data)
            else:
                self.slots.append(slot)
                self.publish(slot, 'waiting' if self.live else 'running', data)
        return True

    def add(self, root, path):
        source = selected_source(path)
        root.mkdir(parents=True, exist_ok=True)
        with os.scandir(root) as entries:
            folders = [Path(entry.path) for entry in entries if NAME.fullmatch(entry.name) and entry.is_dir(follow_symlinks=False)]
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
            raise MediaError('bad_arguments', 'Укажите список путей к файлам.')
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
                    else 'Не удалось прочитать или сохранить данные файла.')))
        return dict(changed=any(item['changed'] for item in results), files=results)

    def resume(self, folder):
        if self.busy(folder):
            return False
        with recording_lock(folder) as free:
            if not free:
                raise MediaError('busy', 'Этот файл обрабатывает другая копия программы.')
            data = imported(folder)
            if data is None:
                raise MediaError('not_file', 'Этот звонок записан в программе.')
            if data['stage'] == 'done':
                return False
            match(data['source'], selected_source(data['source']['path']))
            data['error'] = None
            with store(folder) as db:
                checkpoint(db, data)
        return self.enqueue(folder, data)

    def pause(self, folder):
        with self.lock:
            if folder in self.pending:
                self.pending.remove(folder)
                self.jobs[folder] = {**self.jobs[folder], 'state': 'paused'}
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
                self.finish(slot, 'paused')
            return True

    def relink(self, folder, path):
        if self.busy(folder):
            raise MediaError('busy', 'Сначала остановите обработку файла.')
        with recording_lock(folder) as free:
            if not free:
                raise MediaError('busy', 'Этот файл обрабатывает другая копия программы.')
            data = imported(folder)
            if data is None:
                raise MediaError('not_file', 'Этот звонок записан в программе.')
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
