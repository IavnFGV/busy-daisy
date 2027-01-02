"""May a model be loaded again while a hung call still holds its device? An invented probe for #301, Windows only.

    runtime\\python\\python.exe -X utf8 -B scripts\\reload_probe.py

No model, no NPU, no sound: the device is a named mutex of Windows, which has one owner and whose wait cannot be broken off
from Python, like a call of a library. The calls go through the same ModelCalls as in a call. The program itself never loads
a model again. What the probe cannot show: whether the driver of an NPU is exclusive, and whether it lets go of a killed process.
"""

import ctypes
from ctypes import wintypes
import os
from pathlib import Path
import subprocess
import sys
import threading
import time
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / 'core'))

from audio import Clock  # noqa: E402
from session import ModelCalls, ModelStalled  # noqa: E402

LIMIT_S = 1  # For every call. The program gives a load 600 s.
kernel = ctypes.WinDLL('kernel32', use_last_error=True)
kernel.CreateMutexW.restype = wintypes.HANDLE
kernel.CreateMutexW.argtypes = wintypes.LPVOID, wintypes.BOOL, wintypes.LPCWSTR
kernel.WaitForSingleObject.argtypes = wintypes.HANDLE, wintypes.DWORD
kernel.ReleaseMutex.argtypes = kernel.CloseHandle.argtypes = wintypes.HANDLE,
FOREVER, ABANDONED, FAILED = 0xFFFFFFFF, 0x80, 0xFFFFFFFF


def load(name):
    """Takes the device for a moment, as loading does."""
    handle = kernel.CreateMutexW(None, False, name)
    answer = kernel.WaitForSingleObject(handle, FOREVER)
    if not handle or answer == FAILED:
        raise ctypes.WinError(ctypes.get_last_error())
    kernel.ReleaseMutex(handle)
    kernel.CloseHandle(handle)
    return 'after a dead owner' if answer == ABANDONED else 'free'


def hang(name, held, release):
    """A call that has taken the device and does not come back."""
    handle = kernel.CreateMutexW(None, False, name)
    kernel.WaitForSingleObject(handle, FOREVER)
    held()
    release()
    kernel.ReleaseMutex(handle)
    kernel.CloseHandle(handle)


def attempt(what, fn, *args, stalls):
    """One call with the limit of the program. Anything but the expected end stops the probe."""
    calls, started = ModelCalls(Clock(), LIMIT_S), time.perf_counter()
    try:
        end = calls.call(fn, *args)
    except ModelStalled:
        end = None
    finally:
        calls.close()
    spent = time.perf_counter() - started
    good = (end is None) == stalls and spent < 5 * LIMIT_S
    print(f'{"ok  " if good else "FAIL"} {spent:5.2f} s  {what}: {"given up" if end is None else end}, '
          f'{stuck()} threads left behind', flush=True)
    if not good:
        raise SystemExit(1)


def stuck():
    time.sleep(.1)  # A thread that has its answer needs a moment to end.
    return sum(thread.name == 'model-calls' for thread in threading.enumerate())


def main():
    print('The same process')
    name, release = f'Local\\steno-probe-{uuid4().hex}', threading.Event()
    attempt('control, nobody holds the device', load, name, stalls=False)
    attempt('a call takes the device and hangs', hang, name, lambda: None, release.wait, stalls=True)
    attempt('the second load beside it', load, name, stalls=True)
    release.set()
    attempt('control, the hung call has come back', load, name, stalls=False)

    print('The hung call in a process of its own')
    name = f'Local\\steno-probe-{uuid4().hex}'
    child = subprocess.Popen([sys.executable, '-X', 'utf8', '-B', __file__, name], stdout=subprocess.PIPE, text=True)
    try:
        if child.stdout.readline().strip() != 'held':
            raise SystemExit('the other process has not taken the device')
        attempt('the second load beside it', load, name, stalls=True)
    finally:
        child.kill()
        child.wait()
        child.stdout.close()
    attempt('control, that process is killed', load, name, stalls=False)


if __name__ == '__main__':
    if len(sys.argv) > 1:
        hang(sys.argv[1], lambda: print('held', flush=True), lambda: time.sleep(60))
        os._exit(0)
    main()
