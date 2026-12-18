"""Local, read-only media input on the recognition sample clock."""

from contextlib import contextmanager
import ctypes
from ctypes import wintypes
import os
from pathlib import Path
import stat

import numpy as np

from segment import RATE


AUDIO = {'.wav', '.mp3', '.m4a', '.aac', '.flac', '.ogg', '.opus', '.wma', '.aiff', '.amr'}
VIDEO = {'.mp4', '.mkv', '.mov', '.webm', '.avi', '.wmv', '.m4v', '.3gp', '.ts', '.mpg'}
EXTENSIONS = AUDIO | VIDEO
# FFmpeg trusts the content, not the name. Playlists are left out: they can point to other files and to the network.
CONTAINERS = 'mov,matroska,webm,avi,asf,mpegts,mpeg,wav,w64,mp3,aac,flac,ogg,aiff,amr'
BAD_PACKETS = 50  # In a row. A few damaged ones are normal, players skip them too.
DRIFT = RATE // 20  # Containers round their time stamps, so small differences are not gaps.
LONGEST_GAP = 600 * RATE  # With an unknown duration.
AWAY = 0x1000 | 0x40000 | 0x400000
BLOCK = RATE // 2
REPARSE = 0x400
PATH_MESSAGE = 'Укажите полный путь к файлу на этом компьютере.'


class MediaError(OSError):
    def __init__(self, code, message):
        super().__init__(message)
        self.code = code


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
    if saved.get('size') is None and saved.get('mtime_ns') is None:
        return found  # Moved from Video Descriptor while the file was away: nothing to compare with.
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


def frames_of(container, stream):
    import av

    bad, any_frame = 0, False
    for packet in container.demux(stream):
        try:
            frames = packet.decode()
        except av.FFmpegError:
            bad += 1
            if bad >= BAD_PACKETS:
                raise
            continue
        if frames:
            bad, any_frame = 0, True
            yield from frames
    if bad and not any_frame:
        raise MediaError('codec', 'Не удалось прочитать звук. Возможно, файл повреждён.')


def samples_of(container, stream, duration):
    """Mono samples at RATE. Silence stands where the file has a hole, so that times stay right."""
    from av.audio.resampler import AudioResampler

    def convert(frame):
        return [part.to_ndarray().reshape(-1) for part in resampler.resample(frame)] if resampler else []

    resampler = kind = None
    start = (container.start_time or 0) / 1_000_000
    limit = round(duration * RATE) if duration else None
    taken = written = 0  # What has been read is ahead of what the resampler has given back.
    for frame in frames_of(container, stream):
        changed = kind != (kind := (frame.format.name, frame.layout.name, frame.sample_rate))
        gap = 0 if frame.time is None else round((frame.time - start) * RATE - taken)
        if gap <= DRIFT or (gap > LONGEST_GAP if limit is None else taken + gap > limit):
            gap = 0  # Overlaps and broken clocks: the sound itself is never dropped.
        if changed or gap:
            for part in convert(None):
                written += len(part)
                yield part
            resampler = AudioResampler(format='s16', layout='mono', rate=RATE)
        if gap:
            taken += gap
            while (missing := round(taken) - written) > 0:
                part = np.zeros(min(BLOCK, missing), dtype=np.int16)
                written += len(part)
                yield part
        taken += frame.samples * RATE / frame.sample_rate
        for part in convert(frame):
            written += len(part)
            yield part
    yield from convert(None)


def normalized(parts):
    import av

    pending = np.empty(0, dtype=np.int16)
    try:
        for part in parts:
            pending = np.concatenate((pending, part))
            while len(pending) >= BLOCK:
                yield pending[:BLOCK]
                pending = pending[BLOCK:]
    except av.FFmpegError as error:
        raise MediaError('codec', 'Не удалось дочитать звук. Возможно, файл повреждён.') from error
    if len(pending):
        yield pending


@contextmanager
def open_sound(path):
    import av  # Large, and a live call does not need it.

    try:
        container = av.open(str(path),
                            options={'protocol_whitelist': 'file', 'format_whitelist': CONTAINERS})
    except (av.FFmpegError, OSError, ValueError) as error:
        raise MediaError('codec', 'Не удалось прочитать файл. Возможно, он повреждён или внутри другой формат.') from error
    with container:
        if not container.streams.audio:
            raise MediaError('no_audio', 'В файле нет звуковой дорожки.')
        stream = container.streams.audio[0]
        if stream.codec_context is None:
            raise MediaError('codec', 'Звук в файле записан незнакомым способом.')
        if container.format.name == 'aac':
            duration = None  # Bare AAC does not store it, and the guess is far off.
        elif container.duration:
            duration = container.duration / 1_000_000
        else:
            duration = float(stream.duration * stream.time_base) if stream.duration else None
        yield duration, normalized(samples_of(container, stream, duration))


def media_kind(source):
    import av

    with hold_source(source):
        try:
            with av.open(source['path'], options={'protocol_whitelist': 'file', 'format_whitelist': CONTAINERS}) as container:
                return 'video' if container.streams.video else 'audio'
        except (av.FFmpegError, OSError, ValueError) as error:
            raise MediaError('codec', 'Не удалось прочитать файл. Возможно, он повреждён.') from error
