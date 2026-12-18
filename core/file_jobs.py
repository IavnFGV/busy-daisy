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
from file_process import Workers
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


class FileJobs:
    def __init__(self, settings, lock, report, start=None, observe=None):
        self.settings, self.lock, self.report = settings, lock, report
        self.start = Workers() if start is None else start
        self.observe = observe
        self.folder = self.process = self.last = None
        self.pending = []
        self.jobs = {}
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
                self.unload(self.live)
        finally:
            if self.process is not None:
                with suppress(OSError):
                    self.process.close()
            self.unload(True)

    def publish(self, phase, data, error=None):
        message = dict(call=self.folder.name, name=Path(data['source']['path']).name, state=phase, **status(data))
        if error is not None:
            message['error'] = dict(code=error.code, message=str(error))
        if message != self.last:
            self.last = message
            self.jobs[self.folder] = message
            self.report(message)

    def phase(self, phase):
        message = {**self.last, 'state': phase}
        if message != self.last:
            self.last = message
            self.jobs[self.folder] = message
            self.report(message)

    def tick(self):
        try:
            self.step()
        except (*STORAGE, ValueError, TypeError) as error:
            if isinstance(error, sqlite3.OperationalError) and getattr(error, 'sqlite_errorcode', None) in (sqlite3.SQLITE_BUSY, sqlite3.SQLITE_LOCKED):
                return
            with self.lock:
                process = self.process
                if process is not None and process.poll() is None:
                    self.interrupt()
                    return
            if process is not None:
                with suppress(OSError):
                    process.close()
            with self.lock:
                self.process = self.stopping = None
                self.starting = self.wanted = self.send_failed = False
                if self.last:
                    self.last = {**self.last, 'state': 'failed', 'error': dict(
                        code='storage', message='Не удалось прочитать или сохранить данные файла.')}
                    self.jobs[self.folder] = self.last
                    self.report(self.last)
        if self.observe is not None:
            with suppress(*STORAGE, ValueError, TypeError):
                self.observe()

    def step(self):
        with self.lock:
            if not self.wanted and not self.starting and self.process is None and self.pending:
                self.folder = self.pending.pop(0)
                self.last = self.jobs[self.folder]
                self.wanted = True
                self.ticket = object()
                self.report(self.last)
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

    def busy(self, folder):
        with self.lock:
            return folder in self.pending or (folder == self.folder and (self.wanted or self.starting or self.process is not None))

    def enqueue(self, folder, data):
        with self.lock:
            if self.busy(folder):
                return False
            if self.wanted or self.starting or self.process is not None or self.pending:
                self.pending.append(folder)
                message = dict(call=folder.name, name=Path(data['source']['path']).name, state='waiting', **status(data))
                self.jobs[folder] = message
                self.report(message)
                return True
            self.folder, self.wanted = folder, True
            self.ticket = object()
            self.publish('waiting' if self.live else 'running', data)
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

    def forget(self, folder):
        with self.lock:
            self.jobs.pop(folder, None)
            if folder == self.folder:
                self.folder = self.last = None

    def unload(self, now):
        # Idle models leave after a quiet spell; a live call takes the memory and NPU at once.
        action = getattr(self.start, 'release' if now else 'trim', None)
        if callable(action):
            with suppress(OSError):
                action()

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
