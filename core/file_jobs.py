"""Schedule file transcription beside live recording."""

from contextlib import contextmanager, suppress
import os
from pathlib import Path
import signal
import sqlite3
import subprocess
import threading

from archive import NAME
from file_audio import MediaError, identify, match
from file_process import Worker
from file_transcription import DATABASE, checkpoint, create_import, imported, status, store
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


class FileJobs:
    def __init__(self, settings, lock, report, start=Worker):
        self.settings, self.lock, self.report, self.start = settings, lock, report, start
        self.folder = self.process = self.last = None
        self.live = self.wanted = False
        self.starting = False
        self.ticket = self.stopping = None
        self.send_failed = False
        self.closed = threading.Event()
        self.thread = threading.Thread(target=self.watch, name='file imports', daemon=True)
        self.thread.start()

    def watch(self):
        try:
            while not self.closed.wait(0.25):
                with suppress(*STORAGE):
                    self.tick()
        finally:
            if self.process is not None:
                with suppress(OSError):
                    self.process.close()

    def publish(self, phase, data, error=None):
        message = dict(call=self.folder.name, name=Path(data['source']['path']).name, state=phase, **status(data))
        if error is not None:
            message['error'] = dict(code=error.code, message=str(error))
        if message != self.last:
            self.last = message
            self.report(message)

    def phase(self, phase):
        message = {**self.last, 'state': phase}
        if message != self.last:
            self.last = message
            self.report(message)

    def tick(self):
        with self.lock:
            folder, ticket, process = self.folder, self.ticket, self.process
            if process is None and (not self.wanted or self.live):
                if self.wanted:
                    self.phase('waiting')
                return
            if process is not None:
                read_progress = self.stopping is None and not self.live
        if process is not None:
            result = process.poll()
            if result is not None:
                self.reap(folder, process, result)
            elif read_progress:
                data = imported(folder)
                with self.lock:
                    if self.stopping is None and not self.live and data is not None:
                        self.publish('running', data)
            return

        data = imported(folder)
        with self.lock:
            if not self.ready(ticket):
                return
            if data is None or data['stage'] == 'done':
                self.finish(data, 'done')
                return
        try:
            settings = self.settings()
        except Exception:
            self.launch_failed(ticket, data)
            return
        with self.lock:
            if not self.ready(ticket):
                return
            self.starting = True
        try:
            process = self.start(folder, settings)
        except Exception:
            self.launch_failed(ticket, data)
            return

        with self.lock:
            self.starting = False
            self.process = process
            if not self.ready(ticket):
                self.interrupt()
                return
        try:
            process.send()
        except OSError:
            with self.lock:
                self.send_failed = self.stopping is None
                self.interrupt()
        else:
            with self.lock:
                if self.stopping is None:
                    self.publish('running', data)

    def ready(self, ticket):
        return self.ticket is ticket and self.wanted and not self.live and not self.closed.is_set()

    def launch_failed(self, ticket, data):
        with self.lock:
            self.starting = False
            if self.ready(ticket):
                self.finish(data, 'failed', MediaError('processing', 'Не удалось запустить обработку файла.'))
            elif self.ticket is ticket and not self.wanted:
                self.publish('paused', data)

    def reap(self, folder, process, result):
        with self.lock:
            interrupted = self.stopping is not None and result == KILLED and not self.send_failed
        error = None
        if interrupted or result == 2:
            data = imported(folder)
            if result == 2 and not interrupted:
                error = MediaError('busy', 'Этот файл обрабатывает другая копия программы.')
        else:
            try:
                with recording_lock(folder) as free:
                    if not free:
                        return
                    data = imported(folder)
                    if data and data['stage'] != 'done' and not data['error']:
                        data['error'] = dict(code='processing', message=(
                            f'Процесс обработки завершился с кодом {result}. Обработку можно продолжить.'))
                        with store(folder) as db:
                            checkpoint(db, data)
            except FileNotFoundError:
                data = None
        process.close()
        with self.lock:
            self.process = self.stopping = None
            self.send_failed = False
            if data is None or data['stage'] == 'done':
                self.finish(data, 'done')
            elif not interrupted or data['error']:
                self.finish(data, 'failed', error)
            elif self.wanted:
                self.publish('waiting', data)
            else:
                self.publish('paused', data)

    def finish(self, data, phase, error=None):
        self.wanted = False
        if data is None:
            self.folder = self.last = None
            self.report(None)
            return
        self.publish(phase, data, error)

    def available(self):
        with self.lock:
            if self.wanted or self.starting or self.process is not None:
                raise MediaError('busy', 'Другой файл уже обрабатывается или ждёт окончания звонка.')

    def busy(self, folder):
        with self.lock:
            return folder == self.folder and (self.wanted or self.starting or self.process is not None)

    def enqueue(self, folder, data):
        with self.lock:
            self.folder, self.wanted = folder, True
            self.ticket = object()
            self.publish('waiting' if self.live else 'running', data)
        return True

    def add(self, root, path):
        self.available()
        source = selected_source(path)
        folder = new_recording_folder(root)
        try:
            create_import(folder, source)
        except STORAGE:
            (folder / DATABASE).unlink(missing_ok=True)
            folder.rmdir()
            raise
        return self.enqueue(folder, imported(folder))

    def resume(self, folder):
        self.available()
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
            if folder != self.folder or not self.wanted:
                return False
            self.wanted = False
            self.interrupt()
            if self.process is None and not self.starting:
                self.phase('paused')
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

    def interrupt(self):
        if self.process is not None and self.stopping is None:
            self.stopping = threading.Event()
            threading.Thread(target=terminated, args=(self.process, self.stopping), daemon=True).start()
        return self.stopping

    @contextmanager
    def live_start(self):
        with self.lock:
            self.live = True
            notified = self.interrupt()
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
        if notified is not None:
            notified.wait(STOP_TIMEOUT)
        self.thread.join(STOP_TIMEOUT)
