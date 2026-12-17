"""A synchronous Windows Media Foundation audio reader."""

from contextlib import ExitStack, contextmanager
import ctypes as C
from pathlib import Path
from uuid import UUID


PTR = C.c_void_p
UINT = C.c_uint32
TIME = C.c_int64
HR = C.c_int32
TICKS = 10_000_000
FIRST_AUDIO, ALL, MEDIA_SOURCE = 0xfffffffd, 0xfffffffe, 0xffffffff
MAJOR = '48eba18e-f8c9-4687-bf11-0a74c9f96a8f'
SUBTYPE = 'f7e34c9a-42e8-4714-b74b-cb29d72c35e5'
CHANNELS = '37e48bf5-645e-4c5b-89de-ada9e29b696a'
SAMPLE_RATE = '5faeeae7-0290-4c31-9e8a-c534f68d9dba'
BITS = 'f2deb57f-40fa-4764-aa33-ed4f2d1ff669'
AVG_BYTES = '1aab75c8-cfef-451c-ab95-ac034b8e1731'
BLOCK_ALIGN = '322de230-9eeb-43bd-ab7a-ff412251541d'
DURATION = '6c990d33-bb8e-477a-8598-0d5d96fcd88a'
AUDIO = '73647561-0000-0010-8000-00aa00389b71'
PCM = '00000001-0000-0010-8000-00aa00389b71'
AAC = '00001610-0000-0010-8000-00aa00389b71'


class MediaError(OSError):
    def __init__(self, code, message):
        super().__init__(message)
        self.code = code


def guid(value):
    # COM GUIDs have native alignment and mixed byte order.
    return (UINT * 4).from_buffer_copy(UUID(value).bytes_le)


def check(hr):
    if hr < 0:
        raise OSError(hr & 0xffffffff, 'Media Foundation')


def call(obj, slot, types=(), *args, result=HR):
    vtable = C.cast(obj, C.POINTER(C.POINTER(PTR))).contents
    status = C.WINFUNCTYPE(result, PTR, *types)(vtable[slot])(obj, *args)
    if result is HR:
        check(status)
    return status


def api(dll, name, types, *args):
    fn = getattr(dll, name)
    fn.argtypes, fn.restype = types, HR
    check(fn(*args))


def release(obj):
    if obj:
        call(obj, 2, result=UINT)


@contextmanager
def platform():
    ole = C.OleDLL('ole32')
    mf = C.WinDLL('mfplat')
    rw = C.WinDLL('mfreadwrite')
    with ExitStack() as stack:
        ole.CoInitializeEx(None, 0)
        stack.callback(ole.CoUninitialize)
        api(mf, 'MFStartup', (UINT, UINT), 0x00020070, 0)
        stack.callback(mf.MFShutdown)
        yield mf, rw


@contextmanager
def media_type(mf, subtype, **attrs):
    value = PTR()
    api(mf, 'MFCreateMediaType', (PTR,), C.byref(value))
    try:
        for key, item in ((MAJOR, AUDIO), (SUBTYPE, subtype)):
            call(value, 24, (PTR, PTR), guid(key), guid(item))
        for name, item in attrs.items():
            key = dict(rate=SAMPLE_RATE, channels=CHANNELS, bits=BITS, avg_bytes=AVG_BYTES, block_align=BLOCK_ALIGN)[name]
            call(value, 21, (PTR, UINT), guid(key), item)
        yield value
    finally:
        release(value)


class PropVariant(C.Structure):
    _fields_ = [('kind', C.c_uint16), ('reserved', C.c_uint16 * 3), ('value', C.c_uint64 * 2)]


class Reader:
    def __init__(self, mf, rw, path, stack):
        self.reader = PTR()
        try:
            api(rw, 'MFCreateSourceReaderFromURL', (C.c_wchar_p, PTR, PTR), str(Path(path)), None, C.byref(self.reader))
        except OSError as error:
            raise MediaError('codec', 'Windows не удалось открыть файл. Возможно, нет нужного кодека или файл повреждён.') from error
        stack.callback(release, self.reader)
        native = PTR()
        try:
            call(self.reader, 5, (UINT, UINT, PTR), FIRST_AUDIO, 0, C.byref(native))
        except OSError as error:
            if error.errno == 0xc00d36b3:  # MF_E_INVALIDSTREAMNUMBER
                raise MediaError('no_audio', 'В файле нет звуковой дорожки.') from error
            raise
        finally:
            release(native)
        call(self.reader, 4, (UINT, C.c_int), ALL, False)
        call(self.reader, 4, (UINT, C.c_int), FIRST_AUDIO, True)
        with media_type(mf, PCM, bits=16) as output:
            call(self.reader, 7, (UINT, PTR, PTR), FIRST_AUDIO, None, output)
        self.format = self.audio_format()
        self.rate, self.channels = self.format
        duration = PropVariant()
        self.duration = None
        try:
            call(self.reader, 12, (UINT, PTR, PTR), MEDIA_SOURCE, guid(DURATION), C.byref(duration))
            if duration.kind == 21:  # VT_UI8
                self.duration = duration.value[0] / TICKS
        except OSError:
            pass
        finally:
            C.OleDLL('ole32').PropVariantClear(C.byref(duration))

    def audio_format(self):
        value = PTR()
        try:
            call(self.reader, 6, (UINT, PTR), FIRST_AUDIO, C.byref(value))
            attrs = []
            for key in (SAMPLE_RATE, CHANNELS, BITS):
                item = UINT()
                call(value, 7, (PTR, PTR), guid(key), C.byref(item))
                attrs.append(item.value)
            rate, channels, bits = attrs
            if not rate or not channels or bits != 16:
                raise OSError('PCM')
            return rate, channels
        finally:
            release(value)

    def samples(self):
        while True:
            flags, stamp, sample = UINT(), TIME(), PTR()
            try:
                call(self.reader, 9, (UINT, UINT, PTR, PTR, PTR, PTR), FIRST_AUDIO, 0, None,
                     C.byref(flags), C.byref(stamp), C.byref(sample))
                if flags.value & 1 or (flags.value & 0x20 and self.audio_format() != self.format):
                    raise OSError('audio stream')
                if sample:
                    yield stamp.value, self.copy(sample)
                if flags.value & 2:
                    break
            except OSError as error:
                raise MediaError('codec', 'Не удалось прочитать звук. Проверьте файл и звуковой кодек Windows.') from error
            finally:
                release(sample)

    @staticmethod
    def copy(sample):
        buf, data, size = PTR(), PTR(), UINT()
        call(sample, 41, (PTR,), C.byref(buf))
        try:
            call(buf, 3, (PTR, PTR, PTR), C.byref(data), None, C.byref(size))
            try:
                return C.string_at(data, size.value)
            finally:
                call(buf, 4)
        finally:
            release(buf)


@contextmanager
def open_media(path):
    with ExitStack() as stack:
        try:
            mf, rw = stack.enter_context(platform())
            reader = Reader(mf, rw, path, stack)
        except MediaError:
            raise
        except OSError as error:
            raise MediaError('codec', 'Не удалось открыть звук. Проверьте файл и звуковой кодек Windows.') from error
        yield reader
