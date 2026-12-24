"""Start file recognition only after Windows can reap it with the core."""

from contextlib import suppress
import ctypes
from ctypes import wintypes
import json
import os
from pathlib import Path
import subprocess
import sys
import threading
from queue import SimpleQueue
import time

from pipes import write_all
import words


class BasicLimits(ctypes.Structure):
    _fields_ = [('process_time', ctypes.c_int64), ('job_time', ctypes.c_int64),
                ('flags', wintypes.DWORD), ('min_working_set', ctypes.c_size_t),
                ('max_working_set', ctypes.c_size_t), ('active_processes', wintypes.DWORD),
                ('affinity', ctypes.c_size_t), ('priority', wintypes.DWORD), ('scheduling', wintypes.DWORD)]


class ExtendedLimits(ctypes.Structure):
    _fields_ = [('basic', BasicLimits), ('io_counters', ctypes.c_uint64 * 6),
                ('process_memory', ctypes.c_size_t), ('job_memory', ctypes.c_size_t),
                ('peak_process_memory', ctypes.c_size_t), ('peak_job_memory', ctypes.c_size_t)]


def job_for(process):
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    kernel.CreateJobObjectW.argtypes = (ctypes.c_void_p, wintypes.LPCWSTR)
    kernel.CreateJobObjectW.restype = wintypes.HANDLE
    kernel.SetInformationJobObject.argtypes = (wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.DWORD)
    kernel.AssignProcessToJobObject.argtypes = (wintypes.HANDLE, wintypes.HANDLE)
    kernel.CloseHandle.argtypes = (wintypes.HANDLE,)
    job = kernel.CreateJobObjectW(None, None)
    if not job:
        raise ctypes.WinError(ctypes.get_last_error())
    limits = ExtendedLimits()
    limits.basic.flags = 0x2000  # JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
    if not (kernel.SetInformationJobObject(job, 9, ctypes.byref(limits), ctypes.sizeof(limits))
            and kernel.AssignProcessToJobObject(job, int(process._handle))):
        error = ctypes.WinError(ctypes.get_last_error())
        kernel.CloseHandle(job)
        raise error
    return lambda: kernel.CloseHandle(job)


# EOF also releases a child whose parent died before assigning it to the job.
GATE = """\
import os
import runpy
import sys

if os.read(0, 1) == b'1':
    script = sys.argv[1]
    sys.path.insert(0, os.path.dirname(script))
    runpy.run_path(script, run_name='__main__')
"""


REPEATS = ('find_speakers', 'find_text', 'recognize_again')  # Work over a ready recording; the models are the same.
IDLE_S = 180  # Loaded models wait this long for the next queued file.


class Worker(subprocess.Popen):
    """One recognition process. It keeps its models for the file pipeline."""

    def __init__(self, folder, settings, script=None):
        script = script or Path(__file__).with_name('file_transcription.py')
        self.gate = b'1'
        self.results = {}
        self.progress = None
        self.work = SimpleQueue()
        self.replies_done = threading.Event()
        self.next_id = 0
        self.request = self.ask(folder, settings)
        super().__init__([sys.executable, '-B', '-c', GATE, str(script)], stdin=subprocess.PIPE,
                         stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, bufsize=0,
                         creationflags=(subprocess.CREATE_NO_WINDOW | subprocess.BELOW_NORMAL_PRIORITY_CLASS) if os.name == 'nt' else 0)
        self.close_job = None
        try:
            if os.name == 'nt':
                self.close_job = job_for(self)
        except OSError:
            self.stdin.close()
            self.stdout.close()
            raise
        threading.Thread(target=self.read, name='file worker replies', daemon=True).start()

    def ask(self, folder, settings):
        settings = dict(settings)
        repeat = {name: settings.pop(name) for name in REPEATS if name in settings}
        self.settings = json.dumps(settings, default=os.fspath, sort_keys=True)
        self.next_id += 1
        self.language = words.language
        return self.next_id, json.dumps(dict(id=self.next_id, language=self.language, folder=folder, settings=settings, **repeat),
                                        default=os.fspath).encode() + b'\n'

    def read(self):
        try:
            with suppress(OSError, ValueError), self.stdout:
                for line in self.stdout:
                    reply = json.loads(line)
                    if 'loudness_ready' in reply:
                        self.progress = reply
                    elif 'work' in reply:
                        piece = reply['work']
                        if 'loudness' in piece:
                            self.media_progress(piece['loudness'])
                        self.work.put(piece)
                    else:
                        self.results[reply['id']] = reply['code']
        finally:
            self.replies_done.set()

    def media_progress(self, piece):
        from recording_media import POINTS

        # Keep the legacy session prefix without sending it from the child.
        values = list(self.progress['loudness']) if self.progress else [0.] * POINTS
        start = piece['from']
        end = start + len(piece['values'])
        values[start:end] = piece['values']
        self.progress = dict(loudness=values, loudness_ready=end / POINTS)

    def exit_after_replies(self):
        return self.poll() if self.replies_done.is_set() else None

    def send(self, request=None):
        write_all(self.stdin, self.gate + (request or self.request)[1])
        self.gate = b''

    def speak(self):
        """Only from the thread that sends requests: two writers would mix their lines."""
        if self.language != words.language and not self.gate:
            self.language = words.language
            with suppress(OSError):  # A dead worker is noticed elsewhere.
                write_all(self.stdin, json.dumps(dict(language=self.language)).encode() + b'\n')

    def close(self):
        if self.close_job is not None:
            self.close_job()
            self.close_job = None
        with suppress(OSError):
            self.stdin.close()
        if os.name != 'nt':
            with suppress(OSError):
                self.kill()


class Job:
    """One request on a shared worker."""

    def __init__(self, workers, worker, request, cold=False):
        self.workers, self.worker, self.request = workers, worker, request
        self.cold = cold
        self.closed = False
        self.result = None

    @property
    def pid(self):
        return self.worker.pid

    def send(self):
        self.worker.send(self.request)

    def speak(self):
        self.worker.speak()

    def poll(self):
        if self.closed:
            return self.result
        exit_code = self.worker.exit_after_replies()
        return self.worker.results.get(self.request[0], exit_code)

    def crashed(self):
        return self.worker.exit_after_replies() is not None and self.request[0] not in self.worker.results

    def stop_group(self):
        # Prevent a new request from attaching before the asynchronous kill.
        with self.workers.lock:
            if self.workers.worker is self.worker:
                self.workers.tainted = True

    def kill(self):
        with self.workers.lock:
            if self.workers.worker is self.worker and self.workers.tainted and self.worker.poll() is None:
                self.worker.kill()

    def wait(self, timeout=None):
        if self.worker.poll() is None or self.crashed():
            return self.worker.wait(timeout=timeout)

    def close(self):
        self.workers.finished(self)


class Workers:
    """At most one process and two outstanding requests."""

    def __init__(self, idle_s=IDLE_S, spawn=Worker, clock=time.monotonic):
        self.idle_s, self.spawn, self.clock = idle_s, spawn, clock
        self.lock = threading.Lock()
        self.parked, self.since = None, 0
        self.worker = None
        self.jobs = set()
        self.tainted = False
        self.retiring = None
        self.started = 0
        self.spawning = False

    def _healthy(self, settings):
        worker = self.worker
        if worker is None or self.tainted or worker.poll() is not None:
            return False
        wanted = json.dumps({key: value for key, value in settings.items() if key not in REPEATS},
                            default=os.fspath, sort_keys=True)
        return worker.settings == wanted and all(job.poll() in (None, 0) for job in self.jobs)

    def warm(self, settings):
        with self.lock:
            return self._healthy(settings)

    def __call__(self, folder, settings):
        with self.lock:
            if self.spawning:
                return None
            if self.retiring is not None:
                if self.retiring.poll() is None:
                    return None
                self.retiring = None
            worker = self.worker
            if worker is not None:
                if self._healthy(settings) and len(self.jobs) < 2:
                    self.parked = None
                    job = Job(self, worker, worker.ask(folder, settings))
                    self.jobs.add(job)
                    return job
                if self.jobs:
                    return None
                self.retire()
                if self.retiring.poll() is None:
                    return None
                self.retiring = None
            self.spawning = True
        try:
            worker = self.spawn(folder, settings)
        except BaseException:
            with self.lock:
                self.spawning = False
            raise
        with self.lock:
            self.spawning = False
            self.worker = worker
            self.tainted = False
            self.started += 1
            job = Job(self, worker, worker.request, cold=True)
            self.jobs.add(job)
            return job

    def retire(self):
        self.retiring = self.worker
        self.worker = self.parked = None
        self.retiring.close()

    def finished(self, job):
        with self.lock:
            if job.closed:
                return
            job.result = job.poll()
            job.closed = True
            self.tainted |= job.result != 0
            self.jobs.remove(job)
            job.worker.results.pop(job.request[0], None)
            if self.jobs:
                return
            if self.tainted or job.worker.poll() is not None:
                self.retire()
            else:
                self.parked, self.since = self.worker, self.clock()

    def trim(self):
        with self.lock:
            if self.parked is not None and self.clock() - self.since >= self.idle_s:
                self.retire()

    def release(self):
        with self.lock:
            if self.parked is not None:
                self.retire()
