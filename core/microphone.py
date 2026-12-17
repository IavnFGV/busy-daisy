"""The microphone switch of Windows: off here means off for every program.

The state is never guessed. Windows keeps it, but does not notice the button of a headset, so a headset that can be
asked has the last word. What was switched off here is switched on again when the core
closes, or by the next start if the core was killed.
"""

import ctypes
from ctypes import wintypes
import json
import os
import threading
import time
from uuid import UUID

import psutil

from audio import endpoint_keys, prepare_com


ENUMERATOR = 'BCDE0395-E52F-467C-8E3D-C4579291692E'
IENUMERATOR = 'A95664D2-9614-4F35-A746-DE8DB63617E6'
IVOLUME = '5CDF2C82-841E-4546-9722-0CF74078229A'
CLSCTX_ALL = 23
ANSWER_S = 0.5  # The headset follows Windows in less than 0.1 s.
RELEASE, ACTIVATE, GET_DEVICE, SET_MUTE, GET_MUTE, QUERY_HARDWARE = 2, 3, 5, 14, 15, 19


def guid(text):
    return ctypes.create_string_buffer(UUID(text).bytes_le, 16)


def call(pointer, index, *arguments):
    """Call a COM method by its place in the table."""
    table = ctypes.cast(pointer, ctypes.POINTER(ctypes.POINTER(ctypes.c_void_p))).contents
    kinds = [type(item) if isinstance(item, ctypes._SimpleCData) else ctypes.c_void_p for item in arguments]
    result = ctypes.WINFUNCTYPE(ctypes.c_long, ctypes.c_void_p, *kinds)(table[index])(pointer, *arguments)
    if index != RELEASE and result < 0:
        raise OSError(result, 'COM')


def with_volume(endpoint, action):
    prepare_com()
    opened = []
    try:
        enumerator = ctypes.c_void_p()
        result = ctypes.windll.ole32.CoCreateInstance(guid(ENUMERATOR), None, CLSCTX_ALL, guid(IENUMERATOR),
                                                      ctypes.byref(enumerator))
        if result:
            raise OSError(result, 'COM')
        opened.append(enumerator)
        device = ctypes.c_void_p()
        call(enumerator, GET_DEVICE, ctypes.c_wchar_p(endpoint), ctypes.byref(device))
        opened.append(device)
        volume = ctypes.c_void_p()
        call(device, ACTIVATE, guid(IVOLUME), wintypes.DWORD(CLSCTX_ALL), None, ctypes.byref(volume))
        opened.append(volume)
        return action(volume)
    finally:
        for pointer in reversed(opened):
            call(pointer, RELEASE)


def read_mute(endpoint):
    def read(volume):
        muted = wintypes.BOOL()
        call(volume, GET_MUTE, ctypes.byref(muted))
        return bool(muted.value)
    return with_volume(endpoint, read)


def write_mute(endpoint, muted):
    with_volume(endpoint, lambda volume: call(volume, SET_MUTE, wintypes.BOOL(muted), None))


def hardware_mute(endpoint):
    def read(volume):
        support = wintypes.DWORD()
        call(volume, QUERY_HARDWARE, ctypes.byref(support))
        return bool(support.value & 2)
    return with_volume(endpoint, read)


def endpoints(device):
    return ['{0.0.1.00000000}.' + key.rsplit('\\', 1)[1] for key in endpoint_keys(device)]


class Microphone:
    def __init__(self, folder, find=endpoints, read=read_mute, write=write_mute, headset=lambda endpoint: None,
                 watch=None, hardware=hardware_mute):
        self.folder = folder
        self.find, self.read, self.write = find, read, write
        self.headset = headset
        self.watch, self.hardware, self.monitor = watch, hardware, None
        self.lock = threading.RLock()
        self.current = []
        self.ours = set()
        me = psutil.Process()
        self.owner = dict(pid=me.pid, started=me.create_time())
        self.note = folder / f'muted-{me.pid}.json'
        self.recover()

    def recover(self):
        for note in self.folder.glob('muted-*.json'):
            try:
                left = json.loads(note.read_text(encoding='utf-8'))
                if self.alive(left):
                    continue
                for endpoint in left['endpoints']:
                    self.write(endpoint, False)
                note.unlink()
            except (OSError, ValueError, KeyError, TypeError):
                pass  # An unplugged microphone is switched on by a later start.

    @staticmethod
    def alive(left):
        try:
            return psutil.Process(left['pid']).create_time() == left['started']
        except psutil.Error:
            return False

    def remember(self, endpoints):
        """Write the note first: a crash must not leave the microphone off for good."""
        if not endpoints:
            self.note.unlink(missing_ok=True)
        elif endpoints != self.ours:
            self.folder.mkdir(parents=True, exist_ok=True)
            part = self.note.with_suffix('.part')
            with part.open('w', encoding='utf-8') as file:
                json.dump({**self.owner, 'endpoints': sorted(endpoints)}, file)
                file.flush()
                os.fsync(file.fileno())
            part.replace(self.note)
        self.ours = set(endpoints)

    def choose(self, device, emit=None):
        """The microphone of the call, or None after it."""
        with self.lock:
            self.stop_watch()
            self.monitor = None
            self.current = self.find(device) if device is not None else []
            if device is not None and emit is not None and self.watch is not None:
                # Identical endpoint names can make the physical device ambiguous.
                endpoint = self.current[0] if len(self.current) == 1 else None
                self.monitor = self.watch(endpoint, self.read, self.hardware, emit)
                self.monitor.thread.start()

    def stop_watch(self):
        if (monitor := self.monitor) is not None:
            monitor.stop.set()

    def headset_state(self, endpoint):
        if (monitor := self.monitor) is not None and endpoint == monitor.endpoint and not monitor.stop.is_set():
            return monitor.answer
        return self.headset(endpoint)

    def off(self, endpoint):
        in_windows = self.read(endpoint)  # Also fails when the microphone is unplugged.
        in_headset = self.headset_state(endpoint)
        return in_windows if in_headset is None else in_headset

    def switch(self, endpoint, muted, again=False):
        if self.read(endpoint) == muted and (again or self.off(endpoint) != muted):
            self.write(endpoint, not muted)  # Windows tells the headset only about changes.
        self.write(endpoint, muted)
        deadline = time.monotonic() + ANSWER_S
        while self.off(endpoint) != muted:
            if time.monotonic() > deadline:
                raise OSError('the headset did not follow')
            time.sleep(0.02)

    def state(self):
        """muted: None when there is nothing to switch. left_off: one that the call does not use is still off."""
        with self.lock:
            muted = None
            try:
                if self.current:
                    muted = all([self.off(endpoint) for endpoint in self.current])
                    monitor = self.monitor
                    if not muted and not (monitor and monitor.pressing) and (back := self.ours & set(self.current)):
                        for endpoint in back:
                            if self.read(endpoint) and not self.off(endpoint):
                                # Correct Windows after taking the button's after-sample.
                                if monitor:
                                    monitor.writes += 1
                                try:
                                    self.write(endpoint, False)
                                finally:
                                    if monitor:
                                        monitor.writes += 1
                        self.remember(self.ours - back)
            except OSError:
                muted = None
            return dict(muted=muted, left_off=bool(self.ours - set(self.current)))

    def mute(self, muted, again=False):
        """`again`: Windows may already say so, but the microphone does not."""
        with self.lock:
            monitor = self.monitor
            if monitor is not None:
                before = monitor.windows() if monitor.endpoint is not None else None
                headset = monitor.answer
                monitor.writes += 1
            succeeded = False
            try:
                self.set_muted(muted, again)
                succeeded = True
            finally:
                if monitor is not None:
                    after = monitor.windows() if monitor.endpoint is not None else None
                    monitor.tell('switched', requested=muted, windows_before=before, windows_after=after,
                                 headset_before=headset, headset_after=monitor.answer, succeeded=succeeded)
                    monitor.writes += 1

    def set_muted(self, muted, again):
        if muted:
            if not self.current:
                raise OSError('no microphone')
            off = {endpoint for endpoint in self.current if again or not self.off(endpoint)}
            self.remember(self.ours | off)
            for endpoint in off:
                self.switch(endpoint, True, again)
        else:
            for endpoint in self.current:
                self.switch(endpoint, False, again)
            self.release()

    def release(self):
        with self.lock:
            left = set()
            for endpoint in self.ours:
                try:
                    self.write(endpoint, False)
                except OSError:
                    left.add(endpoint)  # Unplugged. The note stays for the next start.
            self.remember(left)
