"""Independent WAV writers, a sample clock, and file / WASAPI sources."""

import audioop
from contextlib import suppress
import ctypes
import errno
from functools import cache
import os
from pathlib import Path
from queue import Empty, SimpleQueue
import re
import struct
import threading
import time
import wave

import numpy as np

from segment import RATE
from words import say


BLOCK = RATE // 5
NATIVE_LAG = 0.30
RETRY_S = 2
PORTAUDIO_LOCK = threading.Lock()
TRACKS = ('mic', 'system')
LABEL = dict(zip(TRACKS, ('Я', 'Собеседники')))  # Kept in the files, so one for every language.
EMPTY_PCM = np.empty(0, dtype=np.int16)
GAP_TOLERANCE = round(0.06 * RATE)
SOURCE_COUNTERS = ('overflows', 'late', 'gaps', 'gap_samples')


def shown(track):
    return say('Я', 'Me') if track == 'mic' else say('Собеседники', 'Others')


class WaveOutput:
    # The recorder owns this canonical PCM layout. Commit the header after the payload.
    header = struct.Struct('<4sI4s4sIHHIIHH4sI')

    def __init__(self, path, resume):
        self.path = path
        self.frames = 0
        self.handle = None
        if resume and path.exists():
            with path.open('rb') as old:
                data = old.read(self.header.size)
                if len(data) == self.header.size:
                    riff, size, kind, fmt, _, pcm, channels, rate, _, _, bits, chunk, length = self.header.unpack(data)
                    if (riff, kind, fmt, pcm, channels, rate, bits, chunk) == (
                            b'RIFF', b'WAVE', b'fmt ', 1, 1, RATE, 16, b'data'):
                        self.frames = max(0, min(size - 36, length,
                                                os.fstat(old.fileno()).st_size - self.header.size)) // 2

    def open(self):
        self.handle = self.path.open('r+b' if self.path.exists() else 'w+b', buffering=0)
        self.commit(self.frames)
        self.handle.truncate(self.header.size + 2 * self.frames)

    def write(self, data):
        self.handle.seek(self.header.size + 2 * self.frames)
        if self.handle.write(data) != len(data):
            raise OSError('short WAV payload')
        self.commit(self.frames + len(data) // 2)

    def commit(self, frames):
        size = 2 * frames
        data = self.header.pack(b'RIFF', 36 + size, b'WAVE', b'fmt ', 16,
                                1, 1, RATE, 2 * RATE, 2, 16, b'data', size)
        self.handle.seek(0)
        if self.handle.write(data) != len(data):
            raise OSError('short WAV header')
        self.frames = frames

    def close(self):
        if self.handle is not None:
            handle, self.handle = self.handle, None
            handle.close()


class Clock:
    def __init__(self, duration=None):
        self.started = time.perf_counter()
        self.duration = duration
        self.stop_at = None
        self.lock = threading.Lock()

    def stop(self):
        with self.lock:
            if self.stop_at is None:
                self.stop_at = self.position()

    def position(self, hold=0):
        now = max(0, int((time.perf_counter() - self.started - hold) * RATE))
        return min(now, self.duration) if self.duration is not None else now

    def target(self, hold=0):
        with self.lock:
            if self.stop_at is not None:
                return self.stop_at, True
            now = self.position()
            if self.duration is not None and now >= self.duration:
                return self.duration, True
            return max(0, now - round(hold * RATE)), False


class PCM:
    def __init__(self, rate, channels, width=2):
        self.rate, self.channels, self.width = rate, channels, width
        self.state = None

    def convert(self, raw):
        if not raw:
            return EMPTY_PCM
        if self.width == 1:
            raw = audioop.bias(raw, 1, -128)
        if self.width != 2:
            raw = audioop.lin2lin(raw, self.width, 2)
        if self.channels == 2:
            raw = audioop.tomono(raw, 2, 0.5, 0.5)
        elif self.channels > 2:
            raw = np.frombuffer(raw, '<i2').reshape(-1, self.channels).mean(axis=1).astype('<i2').tobytes()
        if self.rate != RATE:
            raw, self.state = audioop.ratecv(raw, 2, 1, self.rate, RATE, self.state)
        return np.frombuffer(raw, '<i2')


class WaveInput:
    hold = 0

    def __init__(self, path):
        self.wav = wave.open(str(path), 'rb')
        self.pcm = PCM(self.wav.getframerate(), self.wav.getnchannels(), self.wav.getsampwidth())
        self.duration = round(self.wav.getnframes() * RATE / self.pcm.rate)
        self.pending = EMPTY_PCM

    def read(self, start, end):
        count = end - start
        while len(self.pending) < count:
            missing = count - len(self.pending)
            raw = self.wav.readframes(max(1, (missing * self.pcm.rate + RATE - 1) // RATE))
            if not raw:
                break
            self.pending = np.concatenate((self.pending, self.pcm.convert(raw)))
        present = min(len(self.pending), count)
        block = np.zeros(count, dtype=np.int16)
        block[:present] = self.pending[:present]
        self.pending = self.pending[present:]
        return block, present

    def close(self):
        self.wav.close()


@cache
def prepare_com():
    """PortAudio prepares COM only on the first thread that uses it. Without this the second track fails with -9999."""
    ctypes.windll.ole32.CoIncrementMTAUsage(ctypes.byref(ctypes.c_void_p()))


def wasapi_devices():
    import pyaudiowpatch as pa

    prepare_com()
    with PORTAUDIO_LOCK, pa.PyAudio() as audio:
        host = audio.get_host_api_info_by_type(pa.paWASAPI)
        devices = list(audio.get_device_info_generator_by_host_api(host_api_index=host['index']))
        mic = [d for d in devices if d['maxInputChannels'] and not d['isLoopbackDevice']]
        loop = [d for d in devices if d['isLoopbackDevice']]
        mic.sort(key=lambda d: d['index'] != host['defaultInputDevice'])
        with suppress(OSError):
            default = audio.get_default_wasapi_loopback()['index']
            loop.sort(key=lambda d: d['index'] != default)
        return dict(zip(TRACKS, (mic, loop)))


def endpoint_active(key):
    import winreg

    try:
        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, key) as endpoint:
            return bool(winreg.QueryValueEx(endpoint, 'DeviceState')[0] & 1)
    except OSError:
        return False


def endpoint_keys(device):
    import winreg

    kind = 'Render' if device['isLoopbackDevice'] else 'Capture'
    name = device['name'].removesuffix(' [Loopback]').casefold()
    name = re.sub(r'(?<=\()\d+- ', '', name)
    base = rf'SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\{kind}'
    keys = []
    try:
        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, base) as root:
            for n in range(winreg.QueryInfoKey(root)[0]):
                key = base + '\\' + winreg.EnumKey(root, n)
                with suppress(OSError):
                    with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, key + r'\Properties') as props:
                        try:
                            friendly = winreg.QueryValueEx(props, '{a45c254e-df1c-4efd-8020-67d146a850e0},14')[0]
                        except FileNotFoundError:
                            label = winreg.QueryValueEx(props, '{a45c254e-df1c-4efd-8020-67d146a850e0},2')[0]
                            interface = winreg.QueryValueEx(props, '{b3f8fa53-0004-438e-9003-51a46e139bfc},6')[0]
                            friendly = f'{label} ({interface})'
                    if friendly.casefold() == name and endpoint_active(key):
                        keys.append(key)
    except OSError:
        pass
    return keys


class WasapiInput:
    hold = NATIVE_LAG

    def __init__(self, device, clock):
        import pyaudiowpatch as pa

        prepare_com()
        self.clock = clock
        self.incoming = SimpleQueue()
        self.chunks = []
        self.cursor = None
        self.previous_end = None
        self.overflows = 0
        self.late = 0
        self.gaps = 0
        self.gap_samples = 0
        self.coverage = None
        self.keys = endpoint_keys(device)
        self.checked = clock.started
        rate = round(device['defaultSampleRate'])
        channels = device['maxInputChannels']
        self.pcm = PCM(rate, channels)

        def callback(data, frames, times, status):
            now = time.perf_counter()
            delta = times['current_time'] - times['input_buffer_adc_time']
            if times['input_buffer_adc_time'] > 0 and 0 <= delta <= 0.25:
                begin = now - delta
            else:
                begin = now - frames / rate
            start = round((begin - clock.started) * RATE)
            self.incoming.put((start, data, status))
            stop = clock.stop_at
            return None, pa.paComplete if stop is not None and start + frames * RATE / rate >= stop else pa.paContinue

        with PORTAUDIO_LOCK:
            self.audio = pa.PyAudio()
            try:
                device = self.find(device)
                self.stream = self.audio.open(format=pa.paInt16, channels=channels, rate=rate,
                                              input=True, input_device_index=device['index'],
                                              frames_per_buffer=max(1, rate // 50), stream_callback=callback)
            except BaseException:
                self.audio.terminate()
                raise

    def find(self, device):
        """The same device may get another number after it was unplugged."""
        def same(other):
            return all(other[key] == device[key] for key in ('name', 'isLoopbackDevice', 'hostApi'))

        found = [d for d in self.audio.get_device_info_generator() if same(d)]
        if not found:
            raise SourceError(say('устройство не найдено', 'the device was not found'))
        return min(found, key=lambda d: d['index'] != device['index'])

    def read(self, start, end):
        while True:
            try:
                begin, raw, status = self.incoming.get_nowait()
            except Empty:
                break
            self.overflows += bool(status)
            # Keep adjacent callbacks sample-contiguous; re-anchor on a real gap.
            previous = self.cursor if self.cursor is not None else self.previous_end
            if self.cursor is not None and abs(begin - self.cursor) <= GAP_TOLERANCE and not status:
                begin = self.cursor
            else:
                if previous is not None and begin > previous + (0 if status else GAP_TOLERANCE):
                    self.gaps += 1
                    self.gap_samples += begin - previous
                self.pcm.state = None
            block = self.pcm.convert(raw)
            self.cursor = begin + len(block)
            self.late += max(0, min(self.cursor, start) - max(begin, 0))
            self.chunks.append((begin, block))
        audio = np.zeros(end - start, dtype=np.int16)
        remaining = []
        written = start
        present = 0
        first = None
        for begin, block in self.chunks:
            finish = begin + len(block)
            lo, hi = max(written, begin), min(end, finish)
            if lo < hi:
                audio[lo-start:hi-start] = block[lo-begin:hi-begin]
                present += hi - lo
                if first is None:
                    first = lo
                written = hi
            if finish > end:
                remaining.append((begin, block))
        self.chunks = remaining
        self.coverage = (first, written) if first is not None else None
        return audio, present

    def check(self):
        if not self.stream.is_active():
            raise SourceError(say('поток WASAPI остановился', 'the WASAPI stream stopped'))
        now = time.perf_counter()
        if now - self.checked >= 1:
            self.checked = now
            if self.keys and not any(endpoint_active(key) for key in self.keys):
                raise SourceError(say('устройство WASAPI отключено', 'the WASAPI device was disconnected'))

    def close(self):
        with PORTAUDIO_LOCK:
            try:
                self.stream.close()
            finally:
                self.audio.terminate()


class SourceError(OSError):
    """Its text is ours, so it can be shown to the user."""


class NotChosen(SourceError):
    """The user left this track without a device, so there is nothing to retry."""


def cause(error):
    if isinstance(error, SourceError):
        return str(error)
    # PortAudio puts its code into errno. Its text is in English and may hold a device name.
    code = getattr(error, 'errno', None)
    return say(f"устройство звука недоступно{f', код {code}' if isinstance(code, int) else ''} ({type(error).__name__})", f'the sound device is unavailable{f", code {code}" if isinstance(code, int) else ""} ({type(error).__name__})')


def capture(track, factory, clock, folder, audio, events, stats, diar_feed=None, meter=None, resume=None,
            previous_stats=None, checkpoint=None):
    path = Path(folder) / f'{track}.wav'
    position = 0
    source = None
    previous_stats = dict(previous_stats or {})
    present = previous_stats.pop('source_samples', 0)
    first = previous_stats.pop('first_source_sample', None)
    last = previous_stats.pop('last_source_sample_exclusive', None)
    write_down = previous_stats.pop('write_down', False)
    loss = previous_stats
    for key in SOURCE_COUNTERS:
        loss.setdefault(key, 0)
    drain_to = None
    retry_at = refusal = None
    lost = False
    wav = None
    write_retry = 0
    absent = 0
    gap_warning = False

    def mark_gap(kind, start, end):
        ranges = loss.setdefault(kind, [])
        if ranges and ranges[-1][1] == start:
            ranges[-1][1] = end
        else:
            ranges.append([start, end])

    def disconnected(error):
        loss['source_failed_s'] = round(time.perf_counter() - clock.started, 3)
        events.put(('device', (track, cause(error))))

    def lose(error):
        nonlocal lost
        lost = True
        loss['source_failed_s'] = round(time.perf_counter() - clock.started, 3)
        loss['source_losses'] = loss.get('source_losses', 0) + 1
        events.put(('lost', (track, cause(error))))

    def connect():
        """A busy or waking device often opens a little later, so a failed start is not final."""
        nonlocal source, retry_at, refusal, lost
        try:
            source = factory()
        except NotChosen as error:
            retry_at = None
            disconnected(error)
        except Exception as error:
            now = time.perf_counter()
            retry_at = now + RETRY_S
            loss.setdefault('source_failed_s', round(now - clock.started, 3))
            loss['source_refusals'] = loss.get('source_refusals', 0) + 1
            if not lost and refusal != cause(error):
                refusal = loss['source_refusal'] = cause(error)
                events.put(('source', (track, refusal, True)))
        else:
            retry_at = None
            if isinstance(source, WasapiInput):
                source.previous_end = last
            loss['source_open_s'] = round(time.perf_counter() - clock.started, 3)
            if lost:
                lost = False
                events.put(('lost', (track, None)))
            if refusal is not None:
                refusal = None
                events.put(('source', (track, None, True)))

    def close_source():
        nonlocal source
        if source is not None:
            for key in SOURCE_COUNTERS:
                loss[key] = loss.get(key, 0) + getattr(source, key, 0)
            with suppress(Exception):
                source.close()
            source = None

    def write_failed(error):
        nonlocal write_retry, write_down
        write_retry = time.perf_counter() + RETRY_S
        loss['write_error'] = True
        if not write_down:
            write_down = True
            reason = {errno.ENOSPC: say('нет места на диске', 'no space on the disk'), errno.EACCES: say('нет доступа к папке записи', 'no access to the recording folder'),
                      errno.EPERM: say('нет доступа к папке записи', 'no access to the recording folder')}.get(getattr(error, 'errno', None))
            message = say(f'не удалось записать звук: {reason}', f'could not write the sound: {reason}') if reason else say(f'не удалось записать WAV ({type(error).__name__})', f'could not write the WAV ({type(error).__name__})')
            events.put(('wave_error', (track, f'{shown(track)}: {message}')))
        if wav is not None:
            with suppress(OSError):
                wav.close()

    def snapshot():
        counts = loss.copy()
        if source is not None:
            for key in SOURCE_COUNTERS:
                counts[key] += getattr(source, key, 0)
        if write_down:
            counts['write_down'] = True
        return dict(source_samples=present, first_source_sample=first, last_source_sample_exclusive=last, **counts)

    def deliver(block, written):
        if checkpoint is not None:
            checkpoint(track, snapshot())
        if meter is not None:
            meter(track, block, written)
        audio.put((track, block))
        if diar_feed is not None:
            diar_feed(block)

    try:
        position = resume or 0
        connect()
        try:
            wav = WaveOutput(path, resume is not None)
            if wav.frames > position:
                with path.open('rb') as old:
                    old.seek(WaveOutput.header.size + 2 * position)
                    while position < wav.frames:
                        raw = old.read(2 * min(BLOCK, wav.frames - position))
                        if not raw:
                            raise OSError('short WAV replay')
                        block = np.frombuffer(raw, '<i2')
                        deliver(block, block.nbytes)
                        position += len(block)
            wav.open()
        except Exception as error:
            write_failed(error)
        last_sync = time.perf_counter()
        while True:
            if retry_at is not None and time.perf_counter() >= retry_at and not clock.target()[1]:
                connect()
            target, finished = clock.target(source.hold if source else 0)
            if drain_to is not None:
                target = min(drain_to, clock.target()[0])
            elif finished:
                if target <= position:  # The stop may arrive late, when a little more is already saved.
                    break
                if source is not None and clock.stop_at is not None:
                    remaining = clock.started + target / RATE + source.hold - time.perf_counter()
                    if remaining > 0:
                        time.sleep(min(remaining, 0.015))
                        continue
            elif target - position < BLOCK:
                time.sleep(0.015)
                continue
            end = min(position + BLOCK, target)
            block = np.zeros(end - position, dtype=np.int16)
            seen = 0
            if source is not None:
                try:
                    block, seen = source.read(position, end)
                except Exception as error:
                    lose(error)
                    drain_to = end
                else:
                    present += seen
                    if seen:
                        lo, hi = getattr(source, 'coverage', (position, position + seen))
                        if first is None:
                            first = lo
                        last = hi
                    if drain_to is None and not finished and clock.stop_at is None and hasattr(source, 'check'):
                        try:
                            source.check()
                        except Exception as error:
                            lose(error)
                            # The normal capture clock trails queued WASAPI samples.
                            drain_to = clock.target()[0] if source.hold else end
            if seen < end - position:
                mark_gap('source_gap_ranges', position, end)
            if isinstance(source, WasapiInput):
                absent = 0 if seen else absent + end - position
                warning = absent >= RATE
                if warning != gap_warning:
                    gap_warning = warning
                    events.put(('source_gap', (track, warning)))
            elif gap_warning:
                gap_warning = False
                absent = 0
                events.put(('source_gap', (track, False)))
            before = wav.frames if wav is not None else 0
            if time.perf_counter() >= write_retry:
                try:
                    if wav is None:
                        wav = WaveOutput(path, resume is not None)
                    if wav.frames > position:
                        raise OSError('WAV ahead of capture position')
                    if wav.handle is None:
                        wav.open()
                    while wav.frames < position:
                        wav.write(bytes(2 * min(BLOCK, position - wav.frames)))
                    wav.write(block.astype('<i2', copy=False).tobytes())
                    if time.perf_counter() - last_sync >= 1:
                        os.fsync(wav.handle.fileno())
                        last_sync = time.perf_counter()
                    if write_down:
                        write_down = False
                        gap = say(' На месте пропуска в файле тишина.', ' The gap in the file is silence.') if loss.get('write_missing_samples') else ''
                        events.put(('wave_error', (track, say(f'{shown(track)}: запись WAV продолжилась.{gap}', f'{shown(track)}: writing the WAV goes on.{gap}'))))
                except Exception as error:
                    write_failed(error)
            if wav is None or wav.frames < end:
                loss['write_missing_samples'] = loss.get('write_missing_samples', 0) + len(block)
                mark_gap('disk_gap_ranges', position, end)
            deliver(block, 2 * (wav.frames - before) if wav is not None else 0)
            position = end
            if drain_to is not None and position >= min(drain_to, clock.target()[0]):
                close_source()
                drain_to = None
                retry_at = time.perf_counter() + RETRY_S
        if wav is not None and wav.handle is not None:
            try:
                os.fsync(wav.handle.fileno())
            except Exception as error:
                write_failed(error)
    except Exception as error:
        events.put(('error', say(f'{shown(track)}: захват дорожки остановился ({type(error).__name__})', f'{shown(track)}: capturing the track stopped ({type(error).__name__})')))
    finally:
        try:
            if wav is not None:
                wav.close()
        except Exception as error:
            write_failed(error)
        close_source()
        if refusal is not None:
            events.put(('source', (track, refusal, False)))
        stats[track] = dict(samples=position, **snapshot())
        audio.put((track, None))
        if diar_feed is not None:
            diar_feed(None)
