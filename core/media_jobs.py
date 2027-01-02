"""Preemptible media work after recording, outside the live process."""

from contextlib import contextmanager, suppress
from pathlib import Path
import threading
import subprocess
import sqlite3
from queue import SimpleQueue, Empty

from file_process import Worker
from archive import SILENCE_PEAK, files, is_away, file_details, describe
from file_transcription import DATABASE
from recording_media import read_media


class MediaJobs:
    def __init__(self, lock, report, start=None, progress=None, blocked=None, work=None):
        self.lock, self.report = lock, report
        self.progress = progress
        self.work = work
        self.kinds = {}
        self.durations = {}
        self.blocked = blocked or (lambda: False)
        self.start = start or (lambda folder: Worker(folder, {}, script=Path(__file__).with_name('recording_media.py')))
        self.pending = []
        self.arrived = SimpleQueue()
        self.process = self.folder = None
        self.preparing = False
        self.has_sound = False
        self.prepared = None
        self.live = False
        self.editing = set()
        self.closed = threading.Event()
        self.thread = threading.Thread(target=self.watch, name='recording media', daemon=True)
        self.thread.start()

    def hand(self, folder):
        """For those who hold the lock: nothing is read here, the next tick enqueues it."""
        self.arrived.put(folder)

    def known(self, folder):
        return self.closed.is_set() or folder == self.folder or folder in self.pending

    def enqueue(self, folder):
        with self.lock:
            if self.known(folder):
                return
        # The disk of the recording, or of the file it was made from, may be slow.
        cached = read_media(folder)
        info = describe(folder) or {}
        reason = self.unavailable(folder)
        with self.lock:
            if self.known(folder):
                return
            if cached['loudness'] and (cached['parts'] or info.get('kind') == 'call') and (
                    info.get('kind') != 'video' or cached['frames']):
                return
            self.kinds[folder] = [] if cached['loudness'] else ['loudness']
            if info.get('kind') == 'video':
                self.kinds[folder].append('frames')
            self.durations[folder] = info.get('duration_s')
            if reason:
                if reason != 'unfinished':
                    self.queued(folder, len(self.pending) + 1)
                    self.finish(folder, 'skipped', reason)
                return
            self.pending.append(folder)
            self.positions()

    def unavailable(self, folder):
        try:
            info = files(folder)
            if any(is_away(item) for item in info.values()):
                return 'offline'
            if DATABASE in info:
                file = file_details(folder)
                if not file or file['stage'] != 'done':
                    return 'unfinished'
                error = (file['source']['error'] or {}).get('code')
                if error in ('offline', 'missing'):
                    return error
            return None
        except (OSError, ValueError, sqlite3.Error):
            return 'missing'

    def available(self, folder):
        return self.unavailable(folder) is None

    def queued(self, folder, position):
        if self.work:
            for job in self.kinds[folder]:
                self.work.queued(folder.name, job, position, self.durations[folder])

    def positions(self):
        for position, folder in enumerate(self.pending, 1):
            self.queued(folder, position)

    def finish(self, folder, state, reason=None):
        if self.work:
            for job in self.kinds[folder]:
                self.work.finish(folder.name, job, state, reason)

    def updates(self):
        latest = self.process.progress
        if self.progress and isinstance(latest, dict) and latest is not getattr(self.process, 'sent', None):
            self.process.sent = latest
            self.progress(self.folder, **latest)
        pieces = getattr(self.process, 'work', None)
        if isinstance(pieces, SimpleQueue):
            while True:
                try:
                    item = pieces.get_nowait()
                except Empty:
                    break
                job = item.pop('job')
                if self.preparing and job == 'loudness':
                    self.has_sound |= any(value >= SILENCE_PEAK for value in item['loudness']['values'])
                if self.work:
                    self.work.add(self.folder.name, job, **item)
        if self.work:
            self.work.flush()

    def watch(self):
        while not self.closed.wait(.25):
            with suppress(OSError, ValueError):
                self.tick()

    def tick(self):
        with suppress(Empty):
            while True:
                self.enqueue(self.arrived.get_nowait())
        reports = []
        with self.lock:
            if self.process is not None:
                result = (self.process.exit_after_replies() if isinstance(self.process, Worker)
                          else self.process.poll())
                self.updates()
                if result is None:
                    return
                folder = self.folder
                self.process.close()
                self.process = self.folder = None
                preparing, self.preparing = self.preparing, False
                if result == 2:
                    self.finish(folder, 'skipped', 'busy')
                    if preparing:
                        self.prepared = folder
                    else:
                        self.pending.append(folder)
                        self.positions()
                    return
                if result == 0:
                    self.finish(folder, 'done')
                elif result in (3, 4):
                    self.finish(folder, 'skipped', 'offline' if result == 3 else 'missing')
                else:
                    self.finish(folder, 'failed', 'error')
                if preparing:
                    self.prepared = folder
                    if self.available(folder):
                        self.enqueue(folder)
                reports.append(folder)
            if not self.live and not self.blocked() and self.pending and self.pending[0] not in self.editing:
                candidate = self.pending.pop(0)
                self.positions()
                reason = self.unavailable(candidate)
                if reason:
                    self.finish(candidate, 'skipped', 'missing' if reason == 'unfinished' else reason)
                elif ((cached := read_media(candidate))['loudness'] and cached['parts'] and
                      ('frames' not in self.kinds[candidate] or cached['frames'])):
                    if self.work:
                        for job in self.kinds[candidate]:
                            self.work.started(candidate.name, job)
                            pieces = {'loudness': {'from': 0, 'values': cached['loudness']}} if job == 'loudness' else {
                                'frames': sorted(cached['frames'], key=lambda frame: not frame['cover'])}
                            self.work.add(candidate.name, job, at_s=self.durations[candidate], **pieces)
                    self.finish(candidate, 'done')
                    reports.append(candidate)
                else:
                    self.folder = candidate
                    if self.work:
                        for job in self.kinds[candidate]:
                            self.work.started(candidate.name, job)
                    try:
                        self.process = self.start(candidate)
                        self.process.send()
                    except Exception:
                        self.finish(candidate, 'failed', 'error')
                        self.cancel()
        for folder in reports:
            self.report(folder)

    def prepare(self, folder):
        """Wait for the first sound while the selected import's loudness is calculated."""
        with self.lock:
            if self.preparing:
                if self.folder == folder:
                    self.updates()
                    return self.has_sound
                return folder is None
            self.defer()
            if folder is not None and self.prepared == folder:
                self.prepared = None
                return True
            if folder is None or read_media(folder)['loudness']:
                return True
            if self.live or self.closed.is_set() or folder in self.editing:
                return False
            self.kinds[folder] = ['loudness']
            self.durations[folder] = (describe(folder) or {}).get('duration_s')
            self.queued(folder, 1)
            if self.work:
                self.work.started(folder.name, 'loudness')
            self.folder = folder
            self.preparing = True
            self.has_sound = False
            try:
                self.process = self.start(folder)
                self.process.send()
            except Exception:
                self.finish(folder, 'failed', 'error')
                self.cancel()
                return True
            return False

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
        self.preparing = False

    def defer(self):
        with self.lock:
            if self.folder is not None:
                self.updates()
                self.finish(self.folder, 'skipped', 'busy')
                if not self.preparing:
                    self.pending.insert(0, self.folder)
            self.cancel()
            self.positions()

    @contextmanager
    def edit(self, folder):
        with self.lock:
            self.editing.add(folder)
            if self.folder == folder:
                self.finish(folder, 'skipped', 'busy')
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
