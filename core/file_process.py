"""Start file recognition only after Windows can reap it with the core."""

import ctypes
from ctypes import wintypes
import json
import os
from pathlib import Path
import subprocess
import sys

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


class Worker(subprocess.Popen):
    def __init__(self, folder, settings, script=None):
        script = script or Path(__file__).with_name('file_transcription.py')
        self.request = b'1' + json.dumps(dict(folder=folder, settings=settings), default=os.fspath).encode() + b'\n'
        super().__init__([sys.executable, '-B', '-c', GATE, str(script)], stdin=subprocess.PIPE,
                         stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, bufsize=0,
                         creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0)
        self.close_job = None
        try:
            if os.name == 'nt':
                self.close_job = job_for(self)
        except OSError:
            self.stdin.close()
            raise

    def send(self):
        write_all(self.stdin, self.request)

    def close(self):
        if self.close_job is not None:
            self.close_job()
            self.close_job = None
        self.stdin.close()
