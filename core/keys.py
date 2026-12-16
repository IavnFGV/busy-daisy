"""Keys of the models. They live in memory or in a file that only this Windows user can decrypt."""

import base64
import ctypes
import json
import os
import threading
from uuid import uuid4


class Blob(ctypes.Structure):
    _fields_ = [('size', ctypes.c_uint32), ('data', ctypes.POINTER(ctypes.c_char))]


def dpapi(name, data):
    from ctypes import wintypes

    action = getattr(ctypes.WinDLL('crypt32', use_last_error=True), name)
    action.argtypes = [ctypes.POINTER(Blob), ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p,
                       wintypes.DWORD, ctypes.POINTER(Blob)]
    action.restype = wintypes.BOOL
    free = ctypes.WinDLL('kernel32').LocalFree
    free.argtypes, free.restype = [ctypes.c_void_p], ctypes.c_void_p
    source, result = Blob(len(data), ctypes.create_string_buffer(data, len(data))), Blob()
    if not action(ctypes.byref(source), None, None, None, None, 1, ctypes.byref(result)):  # 1: never show a window
        raise OSError(ctypes.get_last_error(), 'DPAPI')
    try:
        return ctypes.string_at(result.data, result.size)
    finally:
        free(ctypes.cast(result.data, ctypes.c_void_p))


class Keys:
    def __init__(self, path=None):
        self.path = path
        self.lock = threading.Lock()
        self.memory = {}

    def saved(self):
        try:
            data = json.loads(self.path.read_text(encoding='utf-8')) if self.path else {}
        except (OSError, ValueError):
            return {}
        return data if isinstance(data, dict) else {}

    def state(self, name):
        with self.lock:
            return 'memory' if name in self.memory else 'saved' if name in self.saved() else 'none'

    def get(self, name):
        with self.lock:
            if name in self.memory:
                return self.memory[name]
            try:
                return dpapi('CryptUnprotectData', base64.b64decode(self.saved()[name])).decode()
            except (KeyError, TypeError, ValueError, OSError, AttributeError):
                return None  # Another user or computer: the key has to be entered again.

    def set(self, name, key, remember):
        """None forgets the key everywhere."""
        with self.lock:
            saved = self.saved()
            changed = dict(saved)
            changed.pop(name, None)
            if key and remember:
                if self.path is None or os.name != 'nt':
                    raise OSError('no protected storage')
                changed[name] = base64.b64encode(dpapi('CryptProtectData', key.encode())).decode()
            if changed != saved:
                self.path.parent.mkdir(parents=True, exist_ok=True)
                part = self.path.with_name(f'{self.path.name}.{uuid4().hex}.part')
                try:
                    part.write_text(json.dumps(changed), encoding='utf-8')
                    part.replace(self.path)
                finally:
                    part.unlink(missing_ok=True)
            self.memory.pop(name, None)
            if key and not remember:
                self.memory[name] = key
