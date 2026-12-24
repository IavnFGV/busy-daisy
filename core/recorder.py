"""Sound capture in its own process, so that no calculation can hold it up.

The child opens the devices and writes the WAV files. The parent gets the same samples through a pipe
and passes them to recognition. The child stops when its stdin closes: it must never record alone.
"""

from contextlib import suppress
import json
import os
from pathlib import Path
from queue import SimpleQueue
import struct
import subprocess
import sys
import threading
import time

import numpy as np
import psutil

from audio import BLOCK, Clock, LABEL, NotChosen, RETRY_S, TRACKS, WasapiInput, capture
from pipes import private_stdin, private_stdout, write_all
from words import say


COMMAND = [sys.executable, '-B', str(Path(__file__).resolve())]
HEADER = struct.Struct('<BBI')
AUDIO_INFO = struct.Struct('<II')
AUDIO, EVENT, END = range(3)
POLL_S = 0.05
SILENT_S = 10
ATTEMPTS = 5
ORPHAN_S = 10


# The child

class Outbox:
    """Looks like the queues `capture` writes to. Never blocks it: a slow reader only makes this longer."""

    def __init__(self):
        self.frames = SimpleQueue()
        self.stats = {}
        self.checkpoints = {}

    def send(self, kind, track, *parts):
        data = b''.join(parts)
        self.frames.put(HEADER.pack(kind, TRACKS.index(track), len(data)) + data)

    def meter(self, track, block, written):
        stats = json.dumps(self.checkpoints[track]).encode()
        self.send(AUDIO, track, AUDIO_INFO.pack(written, len(stats)), stats, block.astype('<i2', copy=False).tobytes())

    def put(self, item):
        kind, value = item
        if kind not in TRACKS:
            self.send(EVENT, TRACKS[0], json.dumps(item).encode())
        elif value is None:
            self.send(END, kind, json.dumps(self.stats[kind]).encode())
            self.frames.put(None)


def main(open_source=WasapiInput):
    commands, output = private_stdin(), private_stdout()
    line = commands.readline()
    if not line:
        return
    config = json.loads(line)
    with suppress(psutil.Error, AttributeError):
        psutil.Process().nice(psutil.HIGH_PRIORITY_CLASS)
    clock = Clock()
    clock.started = config['started']

    def listen():
        for line in commands:
            with clock.lock:
                clock.stop_at = json.loads(line)['stop']
        clock.stop()
        time.sleep(ORPHAN_S)
        os._exit(1)

    threading.Thread(target=listen, name='commands', daemon=True).start()
    outbox = Outbox()

    def source(device):
        if device is None:
            raise NotChosen(say('устройство не выбрано', 'no device is chosen'))
        return open_source(device, clock)

    for track, item in config['tracks'].items():
        threading.Thread(target=capture, name=f'capture-{track}', daemon=True, args=(
            track, lambda device=item['device']: source(device), clock, config['folder'], outbox, outbox, outbox.stats),
            kwargs=dict(meter=outbox.meter, resume=item['position'], previous_stats=item.get('stats'),
                        checkpoint=outbox.checkpoints.__setitem__)).start()
    left = len(config['tracks'])
    connected = True
    while left:
        frame = outbox.frames.get()
        if frame is None:
            left -= 1
        elif connected:
            try:
                write_all(output, frame)
            except OSError:
                connected = False  # The files still have to be closed properly.


# The parent

class Recorder:
    def __init__(self, devices, clock, folder, audio, events, stats, diar_feed=None, meter=None):
        self.devices, self.clock, self.folder = devices, clock, folder
        self.audio, self.events, self.stats = audio, events, stats
        self.diar_feed, self.meter = diar_feed, meter
        self.received = dict.fromkeys(TRACKS, 0)
        self.checkpoints = {track: {} for track in TRACKS}
        self.waiting = list(TRACKS)
        self.beats = 0
        self.restarts = 0
        self.down = False

    def run(self):
        failures = 0
        while self.waiting:
            before = sum(self.received.values())
            try:
                self.record()
            except OSError:
                pass  # The process did not start or its pipe broke. Both are handled below.
            if not self.waiting:
                break
            failures = 1 if sum(self.received.values()) > before else failures + 1
            if failures >= ATTEMPTS:
                self.events.put(('error', say('Запись звука остановилась и не запускается снова', 'Recording the sound stopped and does not start again')))
                break
            self.restarts += 1
            self.announce(say('процесс записи остановился', 'the recording process stopped'))
            again = time.perf_counter() + (RETRY_S if failures > 1 else 0)
            while time.perf_counter() < again and self.clock.stop_at is None:
                time.sleep(POLL_S)
        for track in list(self.waiting):
            self.end(track, {**dict(source_samples=0, first_source_sample=None, last_source_sample_exclusive=None),
                             **self.checkpoints[track], 'samples': self.received[track]})

    def announce(self, why):
        self.down = why is not None
        for track in self.waiting:
            if self.devices[track] is not None:
                if why is not None:
                    self.events.put(('source', (track, None, True)))  # The new process reports its own refusals.
                self.events.put(('lost', (track, why)))

    def record(self):
        tracks = {track: dict(device=self.devices[track], position=self.received[track] if self.restarts else None,
                              stats=self.checkpoints[track])
                  for track in self.waiting}
        process = subprocess.Popen(COMMAND, cwd=Path(__file__).resolve().parent, stdin=subprocess.PIPE,
                                   stdout=subprocess.PIPE, creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
        reader = threading.Thread(target=self.read, args=(process.stdout,), name='recorder', daemon=True)
        try:
            reader.start()

            def tell(message):
                write_all(process.stdin, json.dumps(message).encode() + b'\n')
                process.stdin.flush()

            tell(dict(started=self.clock.started, folder=str(self.folder), tracks=tracks))
            stopped = False
            beats = quiet = 0
            # Count polls, not seconds: a computer that has slept is not a stuck process.
            while reader.is_alive() and quiet < SILENT_S / POLL_S:
                if not stopped and self.clock.stop_at is not None:
                    tell(dict(stop=self.clock.stop_at))
                    stopped = True
                quiet = quiet + 1 if beats == self.beats else 0
                beats = self.beats
                reader.join(POLL_S)
        finally:
            with suppress(OSError):
                process.stdin.close()
            try:
                process.wait(0 if self.waiting else 5)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait()
            reader.join()
            process.stdout.close()

    def read(self, pipe):
        while len(head := pipe.read(HEADER.size)) == HEADER.size:
            kind, index, size = HEADER.unpack(head)
            data = pipe.read(size)
            if len(data) < size:
                return
            self.beats += 1
            track = TRACKS[index]
            if kind == AUDIO:
                written, size = AUDIO_INFO.unpack_from(data)
                offset = AUDIO_INFO.size + size
                block = np.frombuffer(data, '<i2', offset=offset)
                self.checkpoints[track] = json.loads(data[AUDIO_INFO.size:offset])
                if self.down:
                    self.announce(None)
                self.received[track] += len(block)
                if self.meter is not None:
                    self.meter(track, block, written)
                self.audio.put((track, block))
                if track == 'system' and self.diar_feed is not None:
                    self.diar_feed(block)
            elif kind == EVENT:
                name, item = json.loads(data)
                self.events.put((name, tuple(item) if isinstance(item, list) else item))
            else:
                self.end(track, json.loads(data))

    def end(self, track, stats):
        if self.restarts:
            stats['recorder_restarts'] = self.restarts
        self.stats[track] = stats
        self.waiting.remove(track)
        self.audio.put((track, None))
        if track == 'system' and self.diar_feed is not None:
            self.diar_feed(None)


if __name__ == '__main__':
    main()
