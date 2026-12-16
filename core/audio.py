"""Independent WAV writers, a sample clock, and file / WASAPI sources."""

import audioop
from contextlib import ExitStack, suppress
import ctypes
from functools import cache
import os
from pathlib import Path
from queue import Empty, SimpleQueue
import re
import threading
import time
import wave

import numpy as np

from segment import RATE


BLOCK = RATE // 5
NATIVE_LAG = 0.30
RETRY_S = 2
PORTAUDIO_LOCK = threading.Lock()
TRACKS = ('mic', 'system')
LABEL = dict(zip(TRACKS, ('Я', 'Собеседники')))
EMPTY_PCM = np.empty(0, dtype=np.int16)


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
            raise SourceError('устройство не найдено')
        return min(found, key=lambda d: d['index'] != device['index'])

    def read(self, start, end):
        while True:
            try:
                begin, raw, status = self.incoming.get_nowait()
            except Empty:
                break
            self.overflows += bool(status)
            # Keep adjacent callbacks sample-contiguous; re-anchor on a real gap.
            if self.cursor is not None and abs(begin - self.cursor) <= 0.06 * RATE and not status:
                begin = self.cursor
            else:
                if self.cursor is not None and begin > self.cursor:
                    self.gaps += 1
                    self.gap_samples += begin - self.cursor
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
            raise SourceError('поток WASAPI остановился')
        now = time.perf_counter()
        if now - self.checked >= 1:
            self.checked = now
            if self.keys and not any(endpoint_active(key) for key in self.keys):
                raise SourceError('устройство WASAPI отключено')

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
    return f"устройство звука недоступно{f', код {code}' if isinstance(code, int) else ''} ({type(error).__name__})"


def capture(track, factory, clock, folder, audio, events, stats, diar_feed=None, meter=None, resume=None):
    path = Path(folder) / f'{track}.wav'
    position = present = 0
    source = None
    loss = {}
    first = last = None
    drain_to = None
    retry_at = refusal = None
    lost = False
    storage = ExitStack()
    wav = None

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
            for key in ('overflows', 'late', 'gaps', 'gap_samples'):
                loss[key] = loss.get(key, 0) + getattr(source, key, 0)
            with suppress(Exception):
                source.close()
            source = None

    def write_failed(error):
        nonlocal wav
        wav = None
        loss['write_error'] = True
        events.put(('wave_error', (track, f'{LABEL[track]}: не удалось записать WAV ({type(error).__name__})')))
        with suppress(Exception):
            storage.close()

    def replay(samples):
        """Pass on what the previous process saved but had no time to send."""
        nonlocal position
        for at in range(0, len(samples), BLOCK):
            block = samples[at:at + BLOCK]
            deliver(block, block.nbytes)
            position += len(block)

    def deliver(block, written):
        if meter is not None:
            meter(track, block, written)
        audio.put((track, block))
        if diar_feed is not None:
            diar_feed(block)

    try:
        position = resume or 0
        connect()
        try:
            earlier = b''
            if resume is not None and path.exists():
                with suppress(EOFError, wave.Error), wave.open(str(path), 'rb') as old:
                    earlier = old.readframes(old.getnframes())
            handle = storage.enter_context(path.open('r+b' if earlier else 'w+b'))
            wav = storage.enter_context(wave.open(handle, 'wb'))
            wav.setparams((1, 2, RATE, 0, 'NONE', 'not compressed'))
            if resume is not None:
                # Same bytes in the same place, then whatever the listener had but the file did not.
                wav.writeframes(earlier.ljust(resume * 2, b'\0'))
                replay(np.frombuffer(earlier, '<i2')[resume:])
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
            written = 0
            if wav is not None:
                try:
                    wav.writeframes(block.astype('<i2', copy=False).tobytes())
                    handle.flush()
                    written = block.nbytes
                    if time.perf_counter() - last_sync >= 1:
                        os.fsync(handle.fileno())
                        last_sync = time.perf_counter()
                except Exception as error:
                    write_failed(error)
            deliver(block, written)
            position = end
            if drain_to is not None and position >= min(drain_to, clock.target()[0]):
                close_source()
                drain_to = None
                retry_at = time.perf_counter() + RETRY_S
        if wav is not None:
            try:
                wav.writeframes(b'')
                handle.flush()
                os.fsync(handle.fileno())
            except Exception as error:
                write_failed(error)
    except Exception as error:
        events.put(('error', f'{LABEL[track]}: захват дорожки остановился ({type(error).__name__})'))
    finally:
        try:
            storage.close()
        except Exception as error:
            write_failed(error)
        close_source()
        if refusal is not None:
            events.put(('source', (track, refusal, False)))
        stats[track] = dict(samples=position, source_samples=present, first_source_sample=first,
                            last_source_sample_exclusive=last, **loss)
        audio.put((track, None))
        if diar_feed is not None:
            diar_feed(None)
