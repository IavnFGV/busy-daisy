"""Preemptible media work after recording, outside the live process."""

from contextlib import contextmanager, suppress
from pathlib import Path
import threading
import subprocess
import sqlite3

from file_process import Worker
from archive import files, is_away, file_details
from file_transcription import DATABASE
from recording_media import read_media


class MediaJobs:
    def __init__(self, lock, report, start=None, progress=None, blocked=None):
        self.lock, self.report = lock, report
        self.progress = progress
        self.blocked = blocked or (lambda: False)
        self.start = start or (lambda folder: Worker(folder, {}, script=Path(__file__).with_name('recording_media.py')))
        self.pending = []
        self.process = self.folder = None
        self.live = False
        self.editing = set()
        self.closed = threading.Event()
        self.thread = threading.Thread(target=self.watch, name='recording media', daemon=True)
        self.thread.start()

    def enqueue(self, folder):
        with self.lock:
            if not self.closed.is_set() and folder != self.folder and folder not in self.pending:
                if self.available(folder):
                    self.pending.append(folder)

    def available(self, folder):
        try:
            info = files(folder)
            if any(is_away(item) for item in info.values()):
                return False
            if DATABASE in info:
                file = file_details(folder)
                return bool(file and file['stage'] == 'done'
                            and (file['source']['error'] or {}).get('code') != 'offline')
            return True
        except (OSError, ValueError, sqlite3.Error):
            return False

    def watch(self):
        while not self.closed.wait(.25):
            with suppress(OSError, ValueError):
                self.tick()

    def tick(self):
        with self.lock:
            if self.process is not None:
                result = self.process.poll()
                if result is None:
                    # Only a new portion goes to the window: the list is a thousand numbers.
                    latest = self.process.progress
                    if self.progress and latest is not None and latest is not getattr(self.process, 'sent', None):
                        self.process.sent = latest
                        self.progress(self.folder, **latest)
                    return
                folder = self.folder
                self.process.close()
                self.process = self.folder = None
                if result == 2:
                    self.pending.append(folder)
                    return
            else:
                folder = None
            if not self.live and not self.blocked() and self.pending and self.pending[0] not in self.editing:
                candidate = self.pending.pop(0)
                if self.available(candidate) and not read_media(candidate)['loudness']:
                    self.folder = candidate
                    try:
                        self.process = self.start(candidate)
                        self.process.send()
                    except Exception:
                        self.cancel()
                        raise
        if folder is not None:
            self.report(folder)

    def cancel(self):
        if self.process is not None:
            with suppress(OSError):
                if self.process.poll() is None:
                    self.process.kill()
                with suppress(subprocess.TimeoutExpired):
                    self.process.wait(timeout=.1)
                self.process.close()
            self.process = None
        self.folder = None

    def defer(self):
        with self.lock:
            if self.folder is not None:
                self.pending.insert(0, self.folder)
            self.cancel()

    @contextmanager
    def edit(self, folder):
        with self.lock:
            self.editing.add(folder)
            if self.folder == folder:
                self.cancel()
                self.enqueue(folder)
        try:
            yield
        finally:
            with self.lock:
                self.editing.discard(folder)

    @contextmanager
    def live_start(self):
        with self.lock:
            self.live = True
            self.defer()
        try:
            yield
        except BaseException:
            with self.lock:
                self.live = False
            raise

    def close(self):
        with self.lock:
            self.closed.set()
            self.cancel()
        self.thread.join(.1)
