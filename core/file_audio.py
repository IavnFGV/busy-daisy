"""Local, read-only media input on the recognition sample clock."""

from contextlib import contextmanager
import ctypes
from ctypes import wintypes
import os
from pathlib import Path
import stat

import numpy as np
import soundfile

from audio import PCM
from media_foundation import MediaError, TICKS, open_media
from segment import RATE


SOUNDFILE = {'.wav', '.mp3', '.flac', '.ogg'}
MEDIA_FOUNDATION = {'.mp4', '.mkv', '.mov', '.webm', '.m4a'}
EXTENSIONS = SOUNDFILE | MEDIA_FOUNDATION
AWAY = 0x1000 | 0x40000 | 0x400000
BLOCK = RATE // 2
REPARSE = 0x400
PATH_MESSAGE = 'Укажите полный путь к файлу на этом компьютере.'


def local_attributes(path, *, strict=False):
    if os.name == 'nt':
        query = ctypes.windll.kernel32.GetFileAttributesW
        query.argtypes, query.restype = (ctypes.c_wchar_p,), ctypes.c_uint32
        attrs = query('\\\\?\\' + str(path))
        if attrs == 0xffffffff:
            if strict:
                raise ctypes.WinError()
        else:
            if attrs & AWAY:
                raise MediaError('offline', 'Файл хранится только в облаке. Сначала скачайте его на этот компьютер.')
            return attrs


class FindData(ctypes.Structure):
    _fields_ = [('attributes', wintypes.DWORD), ('times', wintypes.FILETIME * 3),
                ('size_high', wintypes.DWORD), ('size_low', wintypes.DWORD),
                ('tag', wintypes.DWORD), ('reserved', wintypes.DWORD),
                ('name', wintypes.WCHAR * 260), ('short_name', wintypes.WCHAR * 14)]


def reparse_tag(path):
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    kernel.FindFirstFileW.argtypes = (wintypes.LPCWSTR, ctypes.POINTER(FindData))
    kernel.FindFirstFileW.restype = wintypes.HANDLE
    kernel.FindClose.argtypes = (wintypes.HANDLE,)
    data = FindData()
    handle = kernel.FindFirstFileW('\\\\?\\' + str(path), ctypes.byref(data))
    if handle == ctypes.c_void_p(-1).value:
        raise ctypes.WinError(ctypes.get_last_error())
    kernel.FindClose(handle)
    return data.tag


def windows_path(path):
    # Inspect each hop before a filesystem call can follow it.
    for _ in range(64):
        if (not path.is_absolute() or not path.drive.endswith(':') or ':' in str(path)[2:]
                or any(part.endswith((' ', '.')) for part in path.parts[1:])):
            raise MediaError('bad_arguments', PATH_MESSAGE)
        parts = path.parts
        prefix = Path(parts[0])
        for index, part in enumerate(parts[1:], 2):
            prefix /= part
            if not local_attributes(prefix, strict=True) & REPARSE:
                continue
            tag = reparse_tag(prefix)
            if tag & 0xFFFF0FFF == 0x9000001A:  # Hydrated cloud files and directories.
                continue
            if tag not in (stat.IO_REPARSE_TAG_SYMLINK, stat.IO_REPARSE_TAG_MOUNT_POINT):
                raise OSError('unsupported reparse point')
            value = os.readlink('\\\\?\\' + str(prefix))
            if value.startswith('\\\\?\\') and value[5:7] == ':\\':
                value = value[4:]
            target = Path(value)
            path = Path(os.path.abspath(prefix.parent.joinpath(target, *parts[index:])))
            break
        else:
            return path
    raise OSError('too many links')


def identify(value):
    if not isinstance(value, str) or '\x00' in value:
        raise MediaError('bad_arguments', PATH_MESSAGE)
    path = Path(value)
    if not path.is_absolute() or (os.name == 'nt' and (not path.drive.endswith(':') or ':' in value[2:])):
        raise MediaError('bad_arguments', PATH_MESSAGE)
    if path.suffix.lower() not in EXTENSIONS:
        raise MediaError('format', 'Этот формат файла не поддерживается.')
    try:
        path = Path(os.path.abspath(path))
        path = windows_path(path) if os.name == 'nt' else path.resolve(strict=True)
        info = path.lstat()
    except MediaError:
        raise
    except FileNotFoundError as error:
        raise MediaError('missing', 'Файл не найден. Укажите, где он находится.') from error
    except (OSError, RuntimeError) as error:
        raise MediaError('unreadable', 'Не удалось прочитать файл. Проверьте доступ к нему.') from error
    if getattr(info, 'st_file_attributes', 0) & AWAY:
        raise MediaError('offline', 'Файл хранится только в облаке. Сначала скачайте его на этот компьютер.')
    if not stat.S_ISREG(info.st_mode):
        raise MediaError('unreadable', 'Нужен обычный файл.')
    if path.suffix.lower() not in EXTENSIONS:
        raise MediaError('format', 'Этот формат файла не поддерживается.')
    return dict(path=str(path), size=info.st_size, mtime_ns=info.st_mtime_ns)


def match(saved, found):
    if any(saved[key] != found[key] for key in ('size', 'mtime_ns')):
        raise MediaError('different_file', 'Размер или время изменения отличаются. Укажите исходный файл.')
    return found


@contextmanager
def hold_source(source):
    path = source['path']
    match(source, identify(path))
    if os.name != 'nt':
        yield
        return
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    open_file = kernel.CreateFileW
    open_file.argtypes = (ctypes.c_wchar_p, ctypes.c_uint32, ctypes.c_uint32, ctypes.c_void_p,
                          ctypes.c_uint32, ctypes.c_uint32, ctypes.c_void_p)
    open_file.restype = ctypes.c_void_p
    handle = open_file('\\\\?\\' + path, 0x80000000, 1, None, 3, 0x00100000, None)
    if handle == ctypes.c_void_p(-1).value:
        raise MediaError('unreadable', 'Не удалось открыть файл для чтения. Возможно, его меняет другая программа.')
    try:
        match(source, identify(path))
        yield
    finally:
        kernel.CloseHandle.argtypes = (ctypes.c_void_p,)
        kernel.CloseHandle(handle)


def sound_blocks(stream):
    try:
        while len(block := stream.read(max(1, stream.samplerate // 5), dtype='float32', always_2d=True)):
            yield np.clip(block * 32768, -32768, 32767).astype('<i2').tobytes()
    except (OSError, soundfile.SoundFileError) as error:
        raise MediaError('codec', 'Не удалось дочитать звук. Возможно, файл повреждён.') from error


def media_blocks(stream):
    frames = 0
    width = stream.channels * 2
    step = max(1, stream.rate // 5)
    for ticks, raw in stream.samples():
        if len(raw) % width:
            raise MediaError('codec', 'Windows вернула неполный отсчёт звука.')
        stamp = round(ticks * stream.rate / TICKS)
        gap = stamp - frames
        while gap > 2:
            count = min(gap, step)
            yield bytes(count * width)
            frames += count
            gap -= count
        if gap < -2:
            raw = raw[min(-gap * width, len(raw)):]
        frames += len(raw) // width
        for offset in range(0, len(raw), step * width):
            yield raw[offset:offset + step * width]


def normalized(blocks, pcm):
    pending = np.empty(0, dtype=np.int16)
    for raw in blocks:
        pending = np.concatenate((pending, pcm.convert(raw)))
        while len(pending) >= BLOCK:
            yield pending[:BLOCK]
            pending = pending[BLOCK:]
    if len(pending):
        yield pending


@contextmanager
def open_sound(path):
    if Path(path).suffix.lower() in SOUNDFILE:
        try:
            stream = soundfile.SoundFile(path)
        except (OSError, soundfile.SoundFileError) as error:
            raise MediaError('codec', 'Не удалось прочитать звук. Проверьте формат и целостность файла.') from error
        with stream:
            yield stream.frames / stream.samplerate, normalized(sound_blocks(stream), PCM(stream.samplerate, stream.channels))
    else:
        with open_media(path) as stream:
            yield stream.duration, normalized(media_blocks(stream), PCM(stream.rate, stream.channels))
