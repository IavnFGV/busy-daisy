import ctypes
import json
import os
from pathlib import Path
from queue import SimpleQueue
import subprocess
import sys
import threading
import time
import unittest
from unittest.mock import patch

import numpy as np
import psutil

from audio import Clock
import recorder
from recorder import Recorder
from segment import RATE
from test_session import wave_data, workspace_temp


# Every sample tells its own position, so a lost or repeated piece is visible.
FAKE_RECORDER = """
import numpy as np
import recorder

class Ramp:
    hold = 0
    def read(self, start, end):
        return (np.arange(start, end) % 30000 + 1).astype(np.int16), end - start
    def check(self):
        pass
    def close(self):
        pass

recorder.main(lambda device, clock: Ramp())
"""
COMMAND = [sys.executable, '-B', '-c', FAKE_RECORDER]
DEVICES = dict(mic=dict(name='mic'), system=dict(name='system'))


def ramp(count):
    return (np.arange(count) % 30000 + 1).astype(np.int16)


class RecorderTests(unittest.TestCase):
    def run_recorder(self, folder, devices=DEVICES):
        self.clock, self.audio, self.events, self.stats, self.written = Clock(), SimpleQueue(), SimpleQueue(), {}, []
        self.recorder = Recorder(devices, self.clock, folder, self.audio, self.events, self.stats,
                                 meter=lambda track, block, written: self.written.append(written))
        worker = threading.Thread(target=self.recorder.run)
        worker.start()
        self.addCleanup(worker.join, 10)
        self.addCleanup(self.clock.stop)
        return worker

    def until(self, ready, seconds=15):
        deadline = time.perf_counter() + seconds
        while not ready():
            self.assertLess(time.perf_counter(), deadline)
            time.sleep(.02)

    def heard(self):
        tracks = dict(mic=[], system=[])
        ends = []
        while not self.audio.empty():
            track, block = self.audio.get()
            (ends.append(track) if block is None else tracks[track].append(block))
        self.assertEqual(sorted(ends), ['mic', 'system'])
        return {track: np.concatenate(blocks) for track, blocks in tracks.items()}

    def seen(self):
        return [self.events.get() for _ in range(self.events.qsize())]

    def test_everything_recorded_is_also_heard(self):
        with workspace_temp() as folder, patch.object(recorder, 'COMMAND', COMMAND):
            worker = self.run_recorder(folder)
            self.until(lambda: min(self.recorder.received.values()) > RATE)
            self.clock.stop()
            worker.join(10)
            self.assertFalse(worker.is_alive())
            for track, pcm in self.heard().items():
                np.testing.assert_array_equal(pcm, ramp(self.clock.stop_at))
                np.testing.assert_array_equal(wave_data(Path(folder) / f'{track}.wav'), pcm)
                self.assertEqual(self.stats[track]['source_samples'], len(pcm))
            self.assertEqual(sum(self.written), 4 * self.clock.stop_at)
            self.assertEqual(self.seen(), [])

    @unittest.skipUnless(os.name == 'nt', 'Windows')
    def test_frozen_recognition_does_not_stop_the_recording(self):
        with workspace_temp() as folder, patch.object(recorder, 'COMMAND', COMMAND):
            worker = self.run_recorder(folder)
            self.until(lambda: min(self.recorder.received.values()) > 0)
            files = [Path(folder) / f'{track}.wav' for track in DEVICES]
            before = [file.stat().st_size for file in files]
            ctypes.PyDLL('kernel32').Sleep(2000)  # PyDLL keeps the interpreter lock, so nothing of ours runs.
            after = [file.stat().st_size for file in files]
            for old, new in zip(before, after):
                self.assertGreater(new - old, 2 * RATE)
            self.clock.stop()
            worker.join(10)
            for pcm in self.heard().values():
                np.testing.assert_array_equal(pcm, ramp(self.clock.stop_at))

    def test_crash_keeps_the_sound_and_continues(self):
        with workspace_temp() as folder, patch.object(recorder, 'COMMAND', COMMAND):
            worker = self.run_recorder(folder, dict(DEVICES, mic=None))
            self.until(lambda: self.recorder.received['system'] > RATE)
            child, = [p for p in psutil.Process().children() if 'recorder.main' in ' '.join(p.cmdline())]
            child.kill()
            self.until(lambda: self.recorder.restarts and not self.recorder.down)
            heard = self.recorder.received['system']
            self.until(lambda: self.recorder.received['system'] > heard + RATE)
            self.clock.stop()
            worker.join(10)
            self.assertFalse(worker.is_alive())
            pcm = self.heard()['system']
            self.assertEqual(len(pcm), self.clock.stop_at)
            np.testing.assert_array_equal(wave_data(Path(folder) / 'system.wav'), pcm)
            np.testing.assert_array_equal(pcm, ramp(len(pcm)))
            self.assertEqual(self.stats['system']['recorder_restarts'], 1)
            lost = [item for kind, item in self.seen() if kind == 'lost']
            self.assertEqual(lost, [('system', 'процесс записи остановился'), ('system', None)])

    def test_gives_up_when_it_cannot_start(self):
        with workspace_temp() as folder, patch.object(recorder, 'COMMAND', [sys.executable, '-c', '']), \
                patch.object(recorder, 'RETRY_S', .05):
            worker = self.run_recorder(folder)
            worker.join(20)
            self.assertFalse(worker.is_alive())
            self.assertEqual([self.audio.get(), self.audio.get()], [('mic', None), ('system', None)])
            self.assertEqual(self.seen()[-1][0], 'error')
            self.assertEqual(self.stats['mic']['samples'], 0)

    def test_never_records_alone(self):
        with workspace_temp() as folder:
            process = subprocess.Popen(COMMAND, cwd=Path(recorder.__file__).parent, stdin=subprocess.PIPE,
                                       stdout=subprocess.PIPE)
            try:
                tracks = {track: dict(device=device, position=None) for track, device in DEVICES.items()}
                config = dict(started=time.perf_counter(), folder=str(folder), tracks=tracks)
                process.stdin.write(json.dumps(config).encode() + b'\n')
                process.stdin.flush()
                self.assertTrue(process.stdout.read(1000))
                process.stdout.close()
                process.stdin.close()
                self.assertEqual(process.wait(5), 0)
                pcm = wave_data(Path(folder) / 'mic.wav')
                np.testing.assert_array_equal(pcm, ramp(len(pcm)))
            finally:
                process.kill()
                process.wait()


if __name__ == '__main__':
    unittest.main()
