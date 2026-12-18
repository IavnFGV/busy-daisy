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
import time

from pipes import write_all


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


IDLE_S = 180  # Loaded models wait this long for the next queued file.


class Worker(subprocess.Popen):
    """One recognition process. It keeps its models and takes files one by one."""

    def __init__(self, folder, settings, script=None):
        script = script or Path(__file__).with_name('file_transcription.py')
        self.gate = b'1'
        self.result = None
        self.ask(folder, settings)
        super().__init__([sys.executable, '-B', '-c', GATE, str(script)], stdin=subprocess.PIPE,
                         stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, bufsize=0,
                         creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0)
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
        self.settings = json.dumps(settings, default=os.fspath, sort_keys=True)
        self.request = json.dumps(dict(folder=folder, settings=settings), default=os.fspath).encode() + b'\n'
        self.result = None

    def read(self):
        with suppress(OSError, ValueError), self.stdout:
            for line in self.stdout:
                self.result = int(line)

    def send(self):
        write_all(self.stdin, self.gate + self.request)
        self.gate = b''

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
    """One file on a worker. A clean finish hands the worker back for the next file."""

    def __init__(self, workers, worker):
        self.workers, self.worker = workers, worker
        self.lock = threading.Lock()
        self.killed = self.parked = False

    @property
    def pid(self):
        return self.worker.pid

    def send(self):
        self.worker.send()

    def poll(self):
        if self.worker.result is not None:
            return self.worker.result
        return self.worker.poll()

    def kill(self):
        with self.lock:
            # A late stop must not reach the next file on a parked worker.
            if self.parked:
                return
            self.killed = True
            self.worker.kill()

    def wait(self, timeout=None):
        return self.worker.wait(timeout=timeout)

    def close(self):
        # After a failure the models may be broken, so the next file starts fresh.
        with self.lock:
            self.parked = not self.killed and self.worker.result == 0 and self.worker.poll() is None
        if self.parked:
            self.workers.park(self.worker)
        else:
            self.worker.close()


class Workers:
    """Start file workers and keep the last one loaded while files keep coming."""

    def __init__(self, idle_s=IDLE_S, spawn=Worker, clock=time.monotonic):
        self.idle_s, self.spawn, self.clock = idle_s, spawn, clock
        self.lock = threading.Lock()
        self.parked, self.since = None, 0
        self.started = 0

    def __call__(self, folder, settings):
        with self.lock:
            worker, self.parked = self.parked, None
        if worker is not None:
            wanted = json.dumps(settings, default=os.fspath, sort_keys=True)
            if worker.settings == wanted and worker.poll() is None:
                worker.ask(folder, settings)
                return Job(self, worker)
            worker.close()
        worker = self.spawn(folder, settings)
        self.started += 1
        return Job(self, worker)

    def park(self, worker):
        with self.lock:
            old, self.parked, self.since = self.parked, worker, self.clock()
        if old is not None:
            old.close()

    def trim(self):
        with self.lock:
            worker = self.parked if self.parked is not None and self.clock() - self.since >= self.idle_s else None
            if worker is not None:
                self.parked = None
        if worker is not None:
            worker.close()

    def release(self):
        with self.lock:
            worker, self.parked = self.parked, None
        if worker is not None:
            worker.close()
