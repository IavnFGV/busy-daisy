from contextlib import contextmanager
import ctypes
import json
import os
from pathlib import Path
from queue import Empty, SimpleQueue
import shutil
import sys
import threading
import time
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch
from uuid import uuid4
import wave

import numpy as np

from audio import BLOCK, Clock, EMPTY_PCM, NotChosen, PCM, WaveOutput, WasapiInput, capture, prepare_com
from recognition import Parakeet
from diarization import default_speaker
from segment import DRAFT_WINDOW, LIMIT, RATE, Piece, Segmenter, Word, hear_holes, holes, stitch
from session import EarlyCancelled, Jobs, ModelCalls, ModelStalled, Session, uncovered
from settings import Recordings, load_settings
from words import say


@contextmanager
def workspace_temp():
    workspace = Path(__file__).resolve().parent
    folder = (workspace / 'recordings' / f'test-{uuid4().hex}').resolve()
    if not folder.is_relative_to(workspace):
        raise ValueError('Test output directory resolves outside the workspace')
    folder.mkdir(parents=True)
    try:
        yield folder
    finally:
        shutil.rmtree(folder)


class TestVAD:
    step = 0.04

    def probabilities(self, samples):
        return (samples[::640] != 0).astype(float)

    def reference(self, samples):
        return [(0, len(samples) / RATE)]


class Signal:
    hold = 0

    def __init__(self, value=1, unplug=False):
        self.value = value
        self.unplug = unplug

    def read(self, start, end):
        return np.full(end - start, self.value, dtype=np.int16), end - start

    def check(self):
        if self.unplug:
            raise OSError('отключено')

    def close(self):
        pass


def segment(samples):
    pieces = []
    splitter = Segmenter(TestVAD(), pieces.append)
    for start in range(0, len(samples), 3_200):
        splitter.push(samples[start:start + 3_200])
    splitter.push(EMPTY_PCM, final=True)
    return pieces


def wave_data(path):
    with wave.open(str(path), 'rb') as wav:
        return np.frombuffer(wav.readframes(wav.getnframes()), '<i2')


class SettingsTests(unittest.TestCase):
    def test_copies_share_recordings_through_the_personal_file(self):
        with workspace_temp() as tmp:
            personal = tmp / 'personal.json'
            personal.write_text(json.dumps(dict(recordings=str(tmp / 'calls'))), encoding='utf-8-sig')
            base = dict(models='models', recordings='recordings')
            copies = []
            for name in ('installed', 'source'):
                (tmp / name).mkdir()
                file = tmp / name / 'settings.json'
                file.write_text(json.dumps(base), encoding='utf-8')
                copies.append(load_settings(file, personal))
                self.assertEqual(load_settings(file, tmp / 'absent.json')['recordings'], tmp / name / 'recordings')
                self.assertEqual(copies[-1]['encoder'], tmp / name / 'models' / 'parakeet' / 'encoder-int8.xml')
            self.assertEqual([copy['recordings'] for copy in copies], [tmp / 'calls'] * 2)


class StreamTests(unittest.TestCase):
    def test_pauses_and_live_draft(self):
        clips = [(0.8, 0), (2, 1), (0.32, 0), (0.8, 1), (0.8, 0), (0.8, 1), (0.8, 0)]
        signal = np.concatenate([np.full(round(duration * RATE), amplitude, dtype=np.int16)
                                 for duration, amplitude in clips])
        pieces = segment(signal)
        final = [p for p in pieces if p.kind == 'final']
        self.assertEqual(len(final), 2)
        self.assertEqual(pieces[0].kind, 'draft')
        self.assertFalse(hasattr(pieces[0], 'phrase'))
        self.assertEqual(final[0].speech_start, round(0.8 * RATE))
        self.assertEqual(final[0].speech_end, round(3.92 * RATE))
        self.assertTrue(all(len(p.samples) <= LIMIT for p in pieces))

    def test_limit_with_overlap_and_eof(self):
        all_pieces = segment(np.ones(36 * RATE, dtype=np.int16))
        self.assertTrue(all(len(p.samples) <= DRAFT_WINDOW for p in all_pieces if p.kind == 'draft'))
        pieces = [p for p in all_pieces if p.kind != 'draft']
        self.assertEqual([p.kind for p in pieces], ['split', 'split', 'final'])
        for left, right in zip(pieces, pieces[1:]):
            self.assertEqual(right.seam, left.speech_end)
            self.assertGreater(left.origin + len(left.samples) - right.origin, 0)
            overlap = left.origin + len(left.samples) - right.origin
            np.testing.assert_array_equal(left.samples[-overlap:], right.samples[:overlap])
        self.assertTrue(all(len(p.samples) <= LIMIT for p in pieces))
        self.assertEqual(pieces[-1].speech_end, 36 * RATE)

    def test_seam_matches_shifted_word_and_preserves_repeat(self):
        left = [Word('а', 9000, 9000), Word('да', 10500, 11500)]
        right = [Word('да', 9700, 10600), Word('да', 13200, 15000), Word('б', 15200, None)]
        self.assertEqual(stitch(left, right, 10000), left + right[1:])
        self.assertEqual(stitch(left, [], 10000), left)

    def test_seam_keeps_words_recognized_by_only_one_chunk(self):
        seam = 100_000
        right_only, left_only = Word('слева', 93_000, 96_000), Word('справа', 105_000, 108_000)
        common = Word('вместе', 98_000, 102_000)
        for shared in (False, True):
            with self.subTest(shared=shared):
                left = ([common] if shared else []) + [left_only]
                right = [right_only] + ([Word('Вместе,', 99_300, 103_000)] if shared else [])
                self.assertEqual(stitch(left, right, seam), [right_only] + ([common] if shared else []) + [left_only])

    def test_seam_keeps_one_reading_of_the_same_moment(self):
        before, after = Word('лишнее', 95_000, 99_000), Word('рас', 104_000, 108_000)
        left = [before, after]
        right = [Word('лишние', 95_500, 99_200), Word('рассказ', 104_200, 110_000)]
        self.assertEqual(stitch(left, right, 100_000), [before, right[1]])
        # Each chunk puts the word on the other side of the seam: one of them still has to stay.
        self.assertEqual(len(stitch([Word('лишнее', 100_500, 104_000)], [Word('лишние', 99_500, 103_000)], 100_000)), 1)

    def test_seam_keeps_spoken_repeat_and_drops_shifted_copy(self):
        first, second = Word('да', 93_000, 95_000), Word('да', 101_000, 103_000)
        self.assertEqual(stitch([first, second], [first], 100_000), [first, second])
        self.assertEqual(stitch([first], [second], 100_000), [first, second])
        # 0.1 s is a shift of the model, not a repeat.
        self.assertEqual(stitch([first], [Word('да', 94_600, 96_600)], 100_000), [first])
        self.assertEqual(stitch([first, second], [Word('да', 93_800, 95_800), Word('да', 101_800, 103_800)], 100_000), [first, second])

    def test_queue_keeps_all_required_jobs(self):
        queue = Jobs()
        for index in range(100):
            queue.put('mic', Piece('draft', index, EMPTY_PCM, 0, 0, None))
            queue.put('mic', Piece('final', index, EMPTY_PCM, 0, 0, None))
        queue.finish()
        self.assertEqual(queue.backlog()[1], 100)
        self.assertEqual(queue.pending_peak, 100)
        for index in range(100):
            self.assertEqual(queue.get()[1].origin, index)
            queue.done()
        self.assertIsNone(queue.get())

    def test_clocks_and_device_loss(self):
        with workspace_temp() as tmp:
            clock = Clock(round(0.63 * RATE))
            packets, events = SimpleQueue(), SimpleQueue()
            stats = {}
            tracks = [threading.Thread(target=capture, args=(lane, factory, clock, tmp, packets, events, stats))
                      for lane, factory in [('mic', lambda: Signal(1, unplug=True)), ('system', lambda: Signal(2))]]
            for worker in tracks:
                worker.start()
            for worker in tracks:
                worker.join(3)
                self.assertFalse(worker.is_alive())
            mic = wave_data(Path(tmp) / 'mic.wav')
            system = wave_data(Path(tmp) / 'system.wav')
            self.assertEqual(len(mic), len(system))
            self.assertEqual(len(mic), round(0.63 * RATE))
            self.assertTrue(np.all(system == 2))
            self.assertTrue(np.all(mic[:3_200] == 1))
            self.assertTrue(np.all(mic[3_200:] == 0))
            self.assertEqual(stats['mic']['source_samples'], 3_200)
            self.assertEqual(stats['mic']['first_source_sample'], 0)
            self.assertEqual(stats['mic']['last_source_sample_exclusive'], 3_200)
            self.assertEqual(stats['mic']['source_gap_ranges'], [[3_200, round(0.63 * RATE)]])
            self.assertNotIn('source_gap_ranges', stats['system'])
            self.assertGreaterEqual(stats['mic']['source_failed_s'], 0.2)
            self.assertEqual(events.get_nowait(), ('lost', ('mic', 'устройство звука недоступно (OSError)')))
            self.assertTrue(events.empty())

    def test_capture_survives_backlog_and_empty_response(self):
        release = threading.Event()
        entered = threading.Event()

        class EmptyModel:
            def decode(self, audio, origin):
                entered.set()
                release.wait(5)
                return []

        with workspace_temp() as tmp:
            session = Session({'recordings': Path(tmp)}, {'mic': lambda clock: Signal(),
                              'system': lambda clock: Signal(0)}, duration=2 * RATE,
                              models=(TestVAD(), EmptyModel()))
            try:
                self.assertTrue(entered.wait(4))
                deadline = time.perf_counter() + 3
                while len(session.stats) != 2 and time.perf_counter() < deadline:
                    time.sleep(.02)
                self.assertEqual(len(session.stats), 2)
                self.assertTrue(session.worker.is_alive())
                self.assertTrue(np.all(wave_data(session.folder / 'mic.wav') == 1))
                self.assertEqual(len(wave_data(session.folder / 'system.wav')), 2 * RATE)
            finally:
                release.set()
                session.worker.join(5)
            data = json.loads((session.folder / 'session.json').read_text(encoding='utf-8'))
            rows = data['utterances']
            self.assertEqual(len(rows), 1)
            self.assertEqual(rows[0]['status'], 'unrecognized')
            self.assertEqual(rows[0]['words'], [])
            self.assertEqual(rows[0]['empty_chunks'], 1)
            self.assertIsNone(rows[0]['end'])
            self.assertIn('не распознано', (session.folder / 'session.txt').read_text(encoding='utf-8'))

    def test_disconnect_drains_queued_tail_before_close(self):
        packets, events = SimpleQueue(), SimpleQueue()
        tail = 2 * BLOCK + 123

        class Buffered(Signal):
            hold = 0.3
            closed = False

            def close(self):
                self.closed = True
                self.delivered = sum(len(packets.get_nowait()[1]) for _ in range(packets.qsize()))

        source = Buffered(unplug=True)
        clock = SimpleNamespace(started=time.perf_counter(), stop_at=None, target=lambda hold=0: (
            (3 * BLOCK, True) if source.closed else (BLOCK if hold else tail, False)))
        with workspace_temp() as folder:
            stats = {}
            capture('mic', lambda: source, clock, folder, packets, events, stats)
            self.assertEqual(source.delivered, tail)
            self.assertEqual(stats['mic']['source_samples'], tail)
            data = wave_data(folder / 'mic.wav')
            np.testing.assert_array_equal(data[:tail], 1)
            np.testing.assert_array_equal(data[tail:], 0)
            self.assertEqual(len(data), 3 * BLOCK)

    @unittest.skipUnless(os.name == 'nt', 'COM')
    def test_every_thread_can_use_windows_sound(self):
        found = []

        def look():
            kind, qualifier = ctypes.c_int(), ctypes.c_int()
            found.append(ctypes.windll.ole32.CoGetApartmentType(ctypes.byref(kind), ctypes.byref(qualifier)))

        prepare_com()
        worker = threading.Thread(target=look)
        worker.start()
        worker.join()
        self.assertEqual(found, [0])

    def test_refused_device_is_opened_again(self):
        attempts = []

        def factory():
            attempts.append(1)
            if len(attempts) < 3:
                raise OSError(-9999, 'Secret headset')
            return Signal(2)

        with workspace_temp() as folder, patch('audio.RETRY_S', .4):
            packets, events, stats = SimpleQueue(), SimpleQueue(), {}
            capture('system', factory, Clock(2 * RATE), folder, packets, events, stats)
            data = wave_data(folder / 'system.wav')
        why = 'устройство звука недоступно, код -9999 (OSError)'
        self.assertEqual(events.get_nowait(), ('source', ('system', why, True)))
        self.assertEqual(events.get_nowait(), ('source', ('system', None, True)))
        self.assertTrue(events.empty())
        self.assertEqual(len(data), 2 * RATE)
        self.assertEqual((data[0], data[-1]), (0, 2))
        self.assertEqual((stats['system']['source_refusals'], stats['system']['source_refusal']), (2, why))

    def test_unplugged_device_continues_after_it_returns(self):
        opened = []

        def factory():
            opened.append(1)
            if len(opened) == 2:
                raise OSError(-9996, 'x')
            return Signal(len(opened), unplug=len(opened) == 1)

        with workspace_temp() as folder, patch('audio.RETRY_S', .4):
            packets, events, stats = SimpleQueue(), SimpleQueue(), {}
            capture('mic', factory, Clock(2 * RATE), folder, packets, events, stats)
            data = wave_data(folder / 'mic.wav')
        seen = [events.get_nowait() for _ in range(events.qsize())]
        self.assertEqual(seen, [('lost', ('mic', 'устройство звука недоступно (OSError)')), ('lost', ('mic', None))])
        self.assertEqual(len(data), 2 * RATE)
        values = data[np.flatnonzero(np.diff(data, prepend=-1))]
        self.assertEqual(values.tolist(), [1, 0, 3])
        self.assertEqual(stats['mic']['source_losses'], 1)

    def test_track_without_sound_says_so_and_unchosen_is_not_retried(self):
        def refuse(error, attempts):
            attempts.append(1)
            raise error

        with workspace_temp() as folder, patch('audio.RETRY_S', .05):
            for error, expected in ((OSError(-9985, 'x'), 'source'), (NotChosen('устройство не выбрано'), 'device')):
                attempts, events = [], SimpleQueue()
                capture('mic', lambda: refuse(error, attempts), Clock(RATE // 4), folder, SimpleQueue(), events, {})
                seen = [events.get_nowait() for _ in range(events.qsize())]
                self.assertEqual({kind for kind, _ in seen}, {expected})
                if expected == 'source':
                    self.assertGreater(len(attempts), 1)
                    self.assertEqual([item[2] for _, item in seen], [True, False])
                else:
                    self.assertEqual((len(attempts), len(seen)), (1, 1))

    def test_wave_write_failure_does_not_stop_recognition(self):
        write = WaveOutput.write

        def disk_full(wav, data):
            if wav.path.name == 'mic.wav' and wav.frames > 0:
                raise OSError('private')
            return write(wav, data)

        model = SimpleNamespace(decode=lambda pcm, origin: [Word(str(len(pcm)), origin, None)])
        with workspace_temp() as folder, patch.object(WaveOutput, 'write', new=disk_full):
            session = Session({'recordings': folder}, {'mic': lambda _: Signal(), 'system': lambda _: Signal(0)},
                              duration=3 * BLOCK, models=(TestVAD(), model))
            session.worker.join(5)
            self.assertFalse(session.worker.is_alive())
            self.assertTrue(session.stats['mic']['write_error'])
            self.assertFalse(session.saved)
            self.assertEqual(session.stats['mic']['disk_gap_ranges'], [[BLOCK, 3 * BLOCK]])
            self.assertEqual(session.stats['mic']['samples'], 3 * BLOCK)
            self.assertEqual(session.written['mic'], 2 * BLOCK)
            row, = json.loads((session.folder / 'session.json').read_text(encoding='utf-8'))['utterances']
            self.assertEqual(row['text'], str(3 * BLOCK))
            self.assertIn(('wave_error', ('mic', 'Я: не удалось записать WAV (OSError)')), self.events(session))

    def test_wave_reopens_after_partial_write_at_the_same_position(self):
        write = WaveOutput.write
        failed = False

        def partial(wav, data):
            nonlocal failed
            if wav.frames == BLOCK and not failed:
                wav.handle.seek(WaveOutput.header.size + 2 * wav.frames)
                wav.handle.write(data[:len(data) // 2])
                failed = True
                raise OSError('disk full')
            write(wav, data)

        class Ramp(Signal):
            def read(self, start, end):
                return np.arange(start + 1, end + 1, dtype=np.int16), end - start

        with workspace_temp() as folder, patch.object(WaveOutput, 'write', partial), patch('audio.RETRY_S', .01):
            packets, events, stats = SimpleQueue(), SimpleQueue(), {}
            capture('mic', Ramp, Clock(4 * BLOCK), folder, packets, events, stats)
            samples = wave_data(folder / 'mic.wav')
        expected = np.arange(1, 4 * BLOCK + 1, dtype=np.int16)
        expected[BLOCK:2 * BLOCK] = 0
        np.testing.assert_array_equal(samples, expected)
        self.assertEqual(stats['mic']['write_missing_samples'], BLOCK)
        self.assertEqual(events.get_nowait()[0], 'wave_error')
        self.assertIn('запись WAV продолжилась', events.get_nowait()[1][1])
        self.assertTrue(events.empty())

    @staticmethod
    def callback_source(chunks, unplug=False):
        class Source(WasapiInput):
            def check(self):
                if unplug:
                    raise OSError()

            def close(self):
                pass

        source = Source.__new__(Source)
        source.incoming = SimpleQueue()
        source.chunks, source.cursor = [], None
        source.pcm = PCM(RATE, 1)
        source.overflows = source.late = source.gaps = source.gap_samples = 0
        for start, count in chunks:
            source.incoming.put((start, np.ones(count, dtype='<i2').tobytes(), 0))
        return source

    def test_statusless_tenth_second_gap_is_in_metrics_for_both_tracks(self):
        gap = RATE // 10
        with workspace_temp() as folder:
            session = Session({'recordings': folder}, {
                track: lambda _: self.callback_source([(0, BLOCK), (BLOCK + gap, BLOCK)]) for track in ('mic', 'system')
            }, duration=3 * BLOCK, models=(None, None))
            session.worker.join(5)
            metrics = json.loads((session.folder / 'metrics.json').read_text(encoding='utf-8'))
            for track in ('mic', 'system'):
                data = wave_data(session.folder / f'{track}.wav')
                self.assertEqual(data[BLOCK:BLOCK + gap].tolist(), [0] * gap)
                self.assertEqual((metrics['tracks'][track]['gaps'], metrics['tracks'][track]['gap_samples']), (1, gap))
                self.assertEqual(metrics['tracks'][track]['overflows'], 0)

    def test_gap_counters_include_disconnect_and_keep_earlier_gaps(self):
        gap = RATE // 10
        instances = iter([self.callback_source([(0, gap), (2 * gap, gap)], unplug=True),
                          self.callback_source([(8 * gap, gap), (10 * gap, gap)])])
        with workspace_temp() as folder, patch('audio.RETRY_S', 0):
            stats = {}
            capture('system', lambda: next(instances), Clock(8 * BLOCK), folder, SimpleQueue(), SimpleQueue(), stats)
        self.assertEqual(stats['system']['source_losses'], 1)
        self.assertEqual((stats['system']['gaps'], stats['system']['gap_samples']), (3, 7 * gap))

    def test_clock_jump_keeps_small_blocks_at_the_same_position(self):
        with workspace_temp() as folder:
            jump = 120
            stats = {}
            for track, hold in [('mic', .3), ('system', 0)]:
                now = 0.
                packets, events = SimpleQueue(), SimpleQueue()

                def sleep(seconds):
                    nonlocal now
                    now += jump if now >= 1 and now < jump else seconds

                class Marker(Signal):
                    def read(self, start, end):
                        self.assert_block(end - start)
                        return (np.arange(start, end) // RATE == jump).astype(np.int16), end - start

                source = Marker()
                source.hold, source.assert_block = hold, lambda size: self.assertLessEqual(size, BLOCK)
                with patch('audio.time', SimpleNamespace(perf_counter=lambda: now, sleep=sleep)):
                    capture(track, lambda: source, Clock((jump + 2) * RATE), folder, packets, events, stats)
                self.assertTrue(events.empty())
            expected = np.zeros((jump + 2) * RATE, dtype=np.int16)
            expected[jump * RATE:(jump + 1) * RATE] = 1
            for track in ('mic', 'system'):
                np.testing.assert_array_equal(wave_data(folder / f'{track}.wav'), expected)

    def test_vad_thread_failure_closes_decoder_queue_and_saves(self):
        class BrokenVAD:
            @property
            def step(self):
                raise ValueError('private')

        with workspace_temp() as folder:
            session = Session({'recordings': folder}, {t: lambda _: Signal(0) for t in ('mic', 'system')},
                              duration=BLOCK, models=(BrokenVAD(), None))
            try:
                session.worker.join(3)
                self.assertTrue(session.jobs.closed)
                self.assertFalse(session.worker.is_alive())
            finally:
                session.jobs.finish()
                session.worker.join(3)
            self.assertTrue((session.folder / 'session.txt').exists())
            self.assertIn(('error', 'Поток VAD остановился (ValueError)'), self.events(session))

    def test_decoder_thread_failure_stops_capture_and_saves_ready_words(self):
        def two_jobs(session, _vad):
            for start in (0, BLOCK):
                session.jobs.put('mic', Piece('final', start, np.ones(BLOCK, dtype=np.int16), start, start + BLOCK, None))
            session.jobs.finish()

        model = SimpleNamespace(decode=lambda _pcm, origin: [Word('Проверка', origin, None)] if not origin else [None])
        with workspace_temp() as folder, patch.object(Session, 'analyze', new=two_jobs):
            session = Session({'recordings': folder}, {t: lambda _: Signal(0) for t in ('mic', 'system')},
                              models=(None, model))
            try:
                session.worker.join(3)
                self.assertFalse(session.worker.is_alive())
            finally:
                session.stop()
                session.worker.join(3)
            self.assertIn('Проверка', (session.folder / 'session.txt').read_text(encoding='utf-8'))
            events = self.events(session)
            self.assertIn(('error', 'Поток распознавания остановился (AttributeError)'), events)
            self.assertEqual(events[-1][0], 'done')

    def test_edit_after_text_save_while_session_finishes(self):
        entered, release = threading.Event(), threading.Event()

        def finish_metrics(*_):
            entered.set()
            release.wait(5)

        model = SimpleNamespace(decode=lambda _pcm, origin: [Word('Проверка', origin, None)])
        with workspace_temp() as folder, patch.object(Session, 'save_metrics', new=finish_metrics):
            session = Session({'recordings': folder}, {'mic': lambda _: Signal(0), 'system': lambda _: Signal()},
                              duration=BLOCK, models=(TestVAD(), model))
            try:
                self.assertTrue(entered.wait(4))
                self.assertTrue(session.edit_speaker(anchor=(0, 0), new=True))
                row, = json.loads((session.folder / 'session.json').read_text(encoding='utf-8'))['utterances']
                self.assertEqual(row['speaker'], 'Новый собеседник 1')
                self.assertFalse((session.folder / 'transcript.jsonl').exists())
            finally:
                release.set()
                session.worker.join(5)

    def test_stop_keeps_successful_draft_when_final_is_empty_or_fails(self):
        for failing in (False, True):
            with self.subTest(failing=failing), workspace_temp() as folder:
                word = Word('черновик', 256, 777)
                model = Mock()
                model.decode.side_effect = [[word], ValueError('private') if failing else []]
                session = Session({'recordings': folder}, {'mic': lambda _: Signal(), 'system': lambda _: Signal(0)},
                                  models=(TestVAD(), model))
                try:
                    while session.events.get(timeout=5) != ('draft', ('mic', word.text)):
                        pass
                finally:
                    session.stop()
                    session.worker.join(5)
                self.assertFalse(session.worker.is_alive())
                row, = json.loads((session.folder / 'session.json').read_text(encoding='utf-8'))['utterances']
                self.assertTrue(row['incomplete'])
                self.assertEqual(row['words'], [dict(text=word.text, start=word.start / RATE, end=word.end / RATE)])
                self.assertEqual((row['failed_chunks'], row['empty_chunks']), (int(failing), int(not failing)))

    def test_hung_recognition_saves_pending_speech_and_ignores_late_reply(self):
        release, entered, returned = (threading.Event() for _ in range(3))

        def decode(pcm, origin):
            entered.set()
            release.wait(5)
            returned.set()
            return [Word('поздно', origin, None)]

        with workspace_temp() as folder, patch('session.MODEL_IDLE_S', .15):
            session = Session({'recordings': folder}, {track: lambda _: Signal() for track in ('mic', 'system')},
                              models=(TestVAD(), SimpleNamespace(decode=decode)))
            try:
                self.assertTrue(entered.wait(4))
                self.assertTrue(session.recording)
                session.stop()
                session.worker.join(3)
                self.assertFalse(session.worker.is_alive())
                data = (session.folder / 'session.json').read_bytes()
                rows = json.loads(data)['utterances']
                self.assertEqual({row['track'] for row in rows}, {'mic', 'system'})
                self.assertTrue(all(row['status'] == 'unrecognized' and row['incomplete'] for row in rows))
                self.assertIn('не распознано', (session.folder / 'session.txt').read_text(encoding='utf-8'))
            finally:
                release.set()
                session.stop()
                session.worker.join(6)
            self.assertTrue(returned.wait(1))
            self.assertEqual((session.folder / 'session.json').read_bytes(), data)

    def test_slow_recognition_with_progress_is_not_timed_out(self):
        word = Word('сохранено', 123, 456)

        def decode(pcm, origin, progress):
            for _ in range(15):
                time.sleep(.025)
                progress()
            return [word]

        model = Parakeet.__new__(Parakeet)
        model.decode = decode
        with workspace_temp() as folder, patch('session.MODEL_IDLE_S', .15):
            session = Session({'recordings': folder}, {'mic': lambda _: Signal(), 'system': lambda _: Signal(0)},
                              duration=2 * BLOCK, models=(TestVAD(), model))
            session.worker.join(4)
            self.assertFalse(session.worker.is_alive())
            row, = json.loads((session.folder / 'session.json').read_bytes())['utterances']
            self.assertEqual(row['words'], [dict(text=word.text, start=word.start / RATE, end=word.end / RATE)])
            self.assertFalse(row['incomplete'])

    def test_silent_loading_has_more_time_than_a_hung_call(self):
        def slow_model(*_):
            time.sleep(.6)  # Says nothing, like the first compilation for an NPU.
            return SimpleNamespace(device='NPU', decode=lambda pcm, origin: [Word('сохранено', origin, None)])

        with workspace_temp() as folder, patch('session.MODEL_IDLE_S', .15), patch(
                'session.GigaVAD', lambda *_: TestVAD()), patch('session.load_recognizer', type('Slow', (), {'__new__': slow_model})):
            settings = {'recordings': folder, 'gigaam_vad_assets': None, 'vad_threads': 1}
            session = Session(settings, {'mic': lambda _: Signal(), 'system': lambda _: Signal(0)}, duration=2 * BLOCK)
            session.worker.join(5)
            self.assertFalse(session.worker.is_alive())
            self.assertIn('сохранено', (session.folder / 'session.txt').read_text(encoding='utf-8'))

    def test_hung_vad_marks_the_unprocessed_tail(self):
        release = threading.Event()
        vad = TestVAD()
        vad.probabilities = lambda _: release.wait(5)
        with workspace_temp() as folder, patch('session.MODEL_IDLE_S', .15):
            session = Session({'recordings': folder}, {track: lambda _: Signal() for track in ('mic', 'system')},
                              duration=2 * BLOCK, models=(vad, None))
            try:
                session.worker.join(3)
                self.assertFalse(session.worker.is_alive())
                rows = json.loads((session.folder / 'session.json').read_bytes())['utterances']
                self.assertEqual({row['track'] for row in rows}, {'mic', 'system'})
                self.assertTrue(all(row['status'] == 'unrecognized' and row['speech_end'] == .4 for row in rows))
            finally:
                release.set()
                session.worker.join(6)

    @staticmethod
    def events(session):
        events = []
        try:
            while True:
                events.append(session.events.get_nowait())
        except Empty:
            return events

    def test_uncovered_speech_counts_union(self):
        self.assertEqual(uncovered([(1, 5), (7, 9)], [(0, 3), (2, 4), (7, 8)]), 2)


class Recorded(Signal):
    """An invented track from an array; silence after its end."""

    def __init__(self, sound):
        self.sound = sound

    def read(self, start, end):
        result = np.zeros(end - start, dtype=np.int16)
        part = self.sound[start:end]
        result[:len(part)] = part
        return result, end - start


class FailingVAD(TestVAD):
    """Fails on the n-th window of a track. The tracks are told apart by the loudness of their sound."""

    def __init__(self, **fails):
        self.fails = fails  # {track: index of the window}
        self.calls = dict.fromkeys(('mic', 'system'), 0)

    def probabilities(self, samples):
        track = 'mic' if samples.max() < 10 else 'system'
        self.calls[track] += 1
        if self.calls[track] > self.fails.get(track, 10 ** 9):
            raise RuntimeError('private')
        return (samples[::640] % 2 != 0).astype(float)  # An even sample is silence.


class DetectorFailureTests(unittest.TestCase):
    """The speech detector has failed: nothing is lost without a mark (#300)."""

    STEP = .48  # Seconds of one window of the detector.

    def setUp(self):
        temp = workspace_temp()
        self.root = temp.__enter__()
        self.addCleanup(temp.__exit__, None, None, None)

    @staticmethod
    def sound(track, *clips):
        """(seconds, is it speech) one after another."""
        silence, speech = (2, 1) if track == 'mic' else (20, 21)
        return np.concatenate([np.full(round(length * RATE), speech if loud else silence, dtype=np.int16) for length, loud in clips])

    @staticmethod
    def decode(pcm, origin):
        """One word for every whole second that has speech."""
        return [Word(f'с{second}', second * RATE, second * RATE + RATE // 2)
                for second in range(-(-origin // RATE), (origin + len(pcm)) // RATE)
                if pcm[second * RATE - origin] % 2]

    def record(self, vad, sounds, settings=None, **options):
        self.length = max(map(len, sounds.values()))
        if 'models' not in options and settings is None:
            options['models'] = vad, SimpleNamespace(decode=self.decode)
        session = Session({'recordings': self.root, **(settings or {})},
                          {track: lambda _, track=track: Recorded(sounds[track]) for track in sounds}, duration=self.length, **options)
        session.clock.started -= 600
        self.addCleanup(session.worker.join, 5)
        self.addCleanup(session.stop)
        return session

    def finish(self, session, sounds):
        session.worker.join(20)
        self.assertFalse(session.worker.is_alive())
        self.assertNotIn(b'unfinished', (session.folder / 'session.json').read_bytes())
        for track, sound in sounds.items():
            np.testing.assert_array_equal(wave_data(session.folder / f'{track}.wav'), sound)
        rows = json.loads((session.folder / 'session.json').read_bytes())['utterances']
        return {track: [row for row in rows if row['track'] == track] for track in sounds}

    def call(self, vad, sounds, **options):
        session = self.record(vad, sounds, **options)
        return session, self.finish(session, sounds)

    def assertUnheard(self, row, start, end=None):
        self.assertEqual((row['text'], row['words'], row['status'], row['incomplete']), ('', [], 'unrecognized', True))
        end = self.length / RATE if end is None else end
        for name, value in dict(start=start, end=end, speech_start=start, speech_end=end).items():
            self.assertAlmostEqual(row[name], value, places=6, msg=name)

    def pair(self, *clips):
        return {track: self.sound(track, *clips) for track in ('mic', 'system')}

    def test_failure_at_the_beginning_marks_both_tracks_whole(self):
        session, rows = self.call(FailingVAD(mic=0, system=0), self.pair((2, 1)))
        for track in rows:
            self.assertEqual(len(rows[track]), 1)
            self.assertUnheard(rows[track][0], 0)
        self.assertEqual(session.errors, 2)

    def test_failure_inside_a_phrase_keeps_what_was_heard(self):
        _, rows = self.call(FailingVAD(mic=10), self.pair((12, 1)))
        heard, unheard = rows['mic']
        self.assertEqual(heard['text'], 'с0 с1 с2 с3 с4')
        self.assertEqual([word['start'] for word in heard['words']], [0, 1, 2, 3, 4])
        self.assertFalse(heard['incomplete'])
        self.assertAlmostEqual(heard['speech_end'], 10 * self.STEP)
        self.assertUnheard(unheard, 10 * self.STEP)

    def test_failure_inside_a_long_phrase_keeps_its_first_chunk_too(self):
        _, rows = self.call(FailingVAD(mic=40), self.pair((24, 1)))
        heard, unheard = rows['mic']
        self.assertEqual(heard['text'], ' '.join(f'с{n}' for n in range(19)))
        self.assertUnheard(unheard, 40 * self.STEP)

    def test_failure_in_silence(self):
        for name, clips, window in (('before any speech', ((3, 0), (3, 1)), 3), ('after a phrase', ((2, 1), (4, 0), (2, 1)), 7),
                                    ('before the pause is long enough', ((2, 1), (4, 0), (2, 1)), 5)):
            with self.subTest(name):
                _, rows = self.call(FailingVAD(mic=window), self.pair(*clips))
                *heard, unheard = rows['mic']
                self.assertEqual([row['text'] for row in heard], [] if window == 3 else ['с0 с1'])
                if heard:
                    self.assertAlmostEqual(heard[0]['speech_end'], 2, places=6)
                self.assertUnheard(unheard, window * self.STEP)

    def test_a_sound_too_short_for_a_phrase_is_inside_the_mark(self):
        _, rows = self.call(FailingVAD(mic=2), self.pair((.92, 0), (2, 1)))
        unheard, = rows['mic']
        self.assertUnheard(unheard, .92)

    def test_failure_while_sound_is_skipped(self):
        """The computer was late, and the detector fails just when the phrase before the skipped sound is being ended."""
        length = 6 * RATE

        def recorder(clock, folder, audio, events, stats, feed, meter):
            clock.duration = length
            audio.put(('mic', self.sound('mic', (2, 1))))
            held.wait(5)
            audio.limit = RATE  # From here on the queue is too long.
            for _ in range(4):
                audio.put(('mic', self.sound('mic', (1, 1))))
            going.set()
            audio.put(('mic', None))
            audio.put(('system', None))

        held, going = threading.Event(), threading.Event()
        vad = FailingVAD(mic=4)
        known = vad.probabilities

        def probabilities(samples):
            held.set()
            going.wait(5)
            return known(samples)

        vad.probabilities = probabilities
        session = Session({'recordings': self.root}, {}, models=(vad, SimpleNamespace(decode=self.decode)), recorder=recorder)
        session.worker.join(20)
        self.assertFalse(session.worker.is_alive())
        heard, unheard = json.loads((session.folder / 'session.json').read_bytes())['utterances']
        self.assertEqual(heard['text'], 'с0 с1')
        self.assertUnheard(unheard, 4 * self.STEP, 6)

    def test_the_other_track_is_the_same_as_without_the_failure(self):
        sounds = self.pair((3, 1), (2, 0), (3, 1), (1, 0))
        rows = []
        for broken, whole in (('mic', 'system'), ('system', 'mic')):
            for fails in ({}, {broken: 2}):
                _, found = self.call(FailingVAD(**fails), sounds)
                rows.append([{name: value for name, value in row.items() if name not in ('delay_s', 'utterance_id')} for row in found[whole]])
            self.assertEqual([row['text'] for row in rows[-1]], ['с0 с1 с2', 'с5 с6 с7'])
            self.assertEqual(rows[-1], rows[-2])

    def test_detector_that_did_not_load_marks_both_tracks_whole(self):
        from archive import describe, drop_sound, sound_question

        sounds, settings = self.pair((1, 0), (4, 1)), dict(gigaam_vad_assets=None, vad_threads=1)
        with patch('session.GigaVAD', side_effect=OSError('private')), patch(
                'session.load_recognizer', return_value=SimpleNamespace(device='NPU', decode=self.decode)):
            session, rows = self.call(None, sounds, settings=settings)
        for track in rows:
            self.assertEqual(len(rows[track]), 1)
            self.assertUnheard(rows[track][0], 0)
        self.assertEqual(session.status()[2], 0, 'Nothing waits for a detector that is not there')
        # Nobody has looked for words: it is not a recording without speech, and its sound is the only copy.
        self.assertIsNone(describe(session.folder)['no_speech'])
        self.assertEqual(sound_question(session.folder)['phrases'], 2)
        self.assertFalse(drop_sound(session.folder, remove=lambda path: self.fail('sound removed')))

        quiet, rows = self.call(FailingVAD(), self.pair((5, 0)))
        self.assertEqual(rows, dict(mic=[], system=[]))
        self.assertIsNotNone(describe(quiet.folder)['no_speech'])
        removed = []
        self.assertTrue(drop_sound(quiet.folder, remove=removed.append))
        self.assertEqual(len(removed), 2)

    def test_sound_with_a_mark_waits_for_a_person(self):
        from archive import drop_sound, sound_question

        session, _ = self.call(FailingVAD(system=4), self.pair((4, 1)))
        self.assertEqual(sound_question(session.folder)['phrases'], 1)
        self.assertFalse(drop_sound(session.folder, remove=lambda path: self.fail('sound removed')))

    def test_the_mark_grows_during_the_call_and_survives_the_death_of_the_program(self):
        from archive import drop_sound, sound_question
        from session import JOURNAL, recover_recordings

        ready, more, end = threading.Event(), threading.Event(), threading.Event()

        def recorder(clock, folder, audio, events, stats, feed, meter):
            for wait in (None, more):
                if wait is not None:
                    wait.wait(5)
                for _ in range(40):
                    audio.put(('mic', self.sound('mic', (1, 1))))
                    audio.put(('system', self.sound('system', (1, 0))))
            end.wait(5)
            audio.put(('mic', None))
            audio.put(('system', None))

        session = Session({'recordings': self.root}, {}, models=(FailingVAD(mic=4), SimpleNamespace(decode=self.decode)), recorder=recorder)
        try:
            def journal(seconds):
                until = time.perf_counter() + 5
                while time.perf_counter() < until:
                    lines = (session.folder / JOURNAL).read_bytes().splitlines() if (session.folder / JOURNAL).exists() else []
                    marks = [row for text in lines for row, in json.loads(text) if not row['text']]
                    if marks and marks[-1]['speech_end'] >= seconds:
                        return marks
                    time.sleep(.01)
                self.fail('no mark')

            journal(5)
            more.set()
            marks = journal(60)
            self.assertEqual(len({row['utterance_id'] for row in marks}), 1, 'One place is one row')
            self.assertLess(len(marks), 6)
            killed = self.root / '20200101-120000-000000001'  # What is on the disk now is all that is left of the killed program.
            killed.mkdir()
            (killed / JOURNAL).write_bytes((session.folder / JOURNAL).read_bytes())
            (killed / '.transcript.lock').touch()
            with wave.open(str(killed / 'mic.wav'), 'wb') as wav:
                wav.setparams((1, 2, RATE, 0, 'NONE', ''))
                wav.writeframes(self.sound('mic', (80, 1)).tobytes())
        finally:
            more.set()
            end.set()
            session.worker.join(10)
        rows = json.loads((session.folder / 'session.json').read_bytes())['utterances']
        self.assertEqual(len(rows), 2)
        self.assertUnheard(rows[1], 4 * self.STEP, 80)
        self.assertIn(('recovered', killed.name, None), list(recover_recordings(self.root)))
        rows = json.loads((killed / 'session.json').read_bytes())['utterances']
        self.assertEqual([row['text'] for row in rows], ['с0 с1', ''])
        self.assertUnheard(rows[1], 4 * self.STEP, 80)
        self.assertEqual(sound_question(killed)['state'], 'partial')
        self.assertFalse(drop_sound(killed, remove=lambda path: self.fail('sound removed')))

    def test_recovery_ends_every_mark_where_its_own_track_ends(self):
        from archive import drop_sound, sound_question, unread
        from file_audio import AWAY
        from session import JOURNAL, own_beginning, recover_recordings, track_length

        def mark(key, track, **fields):
            return [{**default_speaker(dict(
                utterance_id=key, track=track, start=10.0, end=30.0, speech_start=10.0, speech_end=30.0, text='', words=[], delay_s=0.0,
                status='unrecognized', failed_chunks=1, empty_chunks=0, incomplete=True, unfinished=True)), **fields}]

        def wav(seconds):
            path = self.root / 'sound.wav'
            output = WaveOutput(path, resume=False)
            output.open()
            output.write(bytes(2 * round(seconds * RATE)))
            output.close()
            return path.read_bytes()

        words = [dict(text='слово', start=1.0, end=1.5)]
        phrase = [{**mark(2, 'system')[0], 'text': 'слово', 'words': words, 'start': 1.0, 'end': 1.5, 'speech_start': 1.0, 'speech_end': 2.0,
                   'status': 'ok', 'failed_chunks': 0, 'incomplete': False}]
        del phrase[0]['unfinished']
        gap = [{**mark(3, 'mic')[0], 'start': 3.0, 'end': None, 'speech_start': 3.0, 'speech_end': 4.0}]
        del gap[0]['unfinished']
        whole, stale, cut = wav(80), bytearray(wav(80)), wav(80)[:-RATE]
        WaveOutput.header.pack_into(stale, 0, *WaveOutput.header.unpack(wav(79.8)[:44]))
        cases = {  # {name: (mic.wav, system.wav, where the marks end, is an end unknown)}
            'different lengths': (whole, wav(50), (80, 50), False),
            'the header is older than the sound': (bytes(stale), wav(80), (80, 80), False),
            'sound shorter than the mark': (whole, wav(20), (80, 30), False),
            'no file': (None, whole, (30, 80), True),
            'empty file': (b'', whole, (30, 80), True),
            'zeros': (bytes(len(whole)), whole, (30, 80), True),
            'cut off': (cut, whole, (30, 80), True),
            'another rate': (whole[:24] + (8000).to_bytes(4, 'little') + whole[28:], whole, (30, 80), True),
            'only in the cloud': (whole, wav(50), (30, 50), True)}
        for number, (name, (mic, system, ends, unknown)) in enumerate(cases.items()):
            with self.subTest(name):
                folder = self.root / f'20200101-120000-{number:09}'
                folder.mkdir()
                for track, data in dict(mic=mic, system=system).items():
                    if data is not None:
                        (folder / f'{track}.wav').write_bytes(data)
                line = json.dumps([phrase, gap, mark(0, 'mic'), mark(1, 'system')], ensure_ascii=False).encode() + b'\n'
                (folder / JOURNAL).write_bytes(line)
                cloud, lstat, opened = folder / 'mic.wav', Path.lstat, Path.open

                def info(path):
                    found = lstat(path)
                    if name != 'only in the cloud' or path != cloud:
                        return found
                    return SimpleNamespace(st_mode=found.st_mode, st_size=found.st_size, st_reparse_tag=0, st_file_attributes=AWAY)

                def open_(path, *args, **kwargs):
                    self.assertFalse(name == 'only in the cloud' and path == cloud, 'The file would be downloaded')
                    return opened(path, *args, **kwargs)

                with patch.object(Path, 'lstat', info), patch.object(Path, 'open', open_):
                    self.assertEqual(list(recover_recordings(self.root)), [('recovered', folder.name, None)])
                rows = {row['utterance_id']: row for row in json.loads((folder / 'session.json').read_bytes())['utterances']}
                for key, end in enumerate(ends):
                    self.assertUnheard(rows[key], 10, end)
                self.assertEqual([key for key in (0, 1) if rows[key].get('unfinished')], [0] if unknown else [])
                self.assertEqual([rows[2]], phrase)
                self.assertEqual([rows[3]], gap)
                self.assertEqual(unread(folder)['state'], 'partial')
                self.assertEqual(sound_question(folder)['state'], 'partial')
                self.assertFalse(drop_sound(folder, remove=lambda path: self.fail('sound removed')))
                shutil.rmtree(folder)
        for at in range(len(line) - 1):
            self.assertTrue(own_beginning(line[:at]), line[:at])
        self.assertFalse(own_beginning(line.replace(b'"unfinished": true', b'"unfinished": "yes"')[:-1]))
        self.assertIsNone(track_length(self.root))

    def test_an_unknown_end_of_a_mark_is_told_even_when_the_other_track_has_text_to_its_end(self):
        from archive import unread
        from session import JOURNAL, recover_recordings

        folder = self.root / '20200101-120000-000000001'
        folder.mkdir()
        row = default_speaker(dict(utterance_id=0, track='mic', start=1.0, end=3.0, speech_start=1.0, speech_end=3.0, text='', words=[],
                                   delay_s=0.0, status='unrecognized', failed_chunks=1, empty_chunks=0, incomplete=True, unfinished=True))
        line = json.dumps([[row]]).encode() + b'\n'
        (folder / JOURNAL).write_bytes(line)
        for _ in range(2):  # The second time as after a failure just before the journal was deleted.
            self.assertEqual(list(recover_recordings(self.root)), [('recovered', folder.name, None)])
            self.assertEqual(unread(folder)['state'], 'partial')
            self.assertEqual(json.loads((folder / 'recovery.json').read_bytes())['marks'], [3.0])
            (folder / JOURNAL).write_bytes(line)
        with wave.open(str(folder / 'mic.wav'), 'wb') as wav:
            wav.setparams((1, 2, RATE, 0, 'NONE', ''))
            wav.writeframes(bytes(2 * 9 * RATE))
        for _ in range(2):
            self.assertEqual(list(recover_recordings(self.root)), [('recovered', folder.name, None)])
            row, = json.loads((folder / 'session.json').read_bytes())['utterances']
            self.assertUnheard(row, 1, 9)
            self.assertEqual(unread(folder)['state'], 'partial')
            (folder / JOURNAL).write_bytes(line)
        (folder / JOURNAL).write_bytes(line.replace(b'"unfinished": true', b'"unfinished": 1'))
        before = (folder / 'session.json').read_bytes()
        # A line of ours that is damaged (#303, #310): it is not applied and not thrown away.
        self.assertEqual(list(recover_recordings(self.root)), [('recovered', folder.name, None)])
        self.assertEqual((folder / 'session.json').read_bytes(), before)
        self.assertEqual(len(list(folder.glob('transcript-torn-*.jsonl'))), 1)

    def test_the_mark_reaches_the_end_of_the_sound_when_the_detector_thread_stops(self):
        sounds = self.pair((70, 1))
        session = self.record(FailingVAD(mic=0), sounds)
        put = session.jobs.put

        def broken(track, piece):
            if piece.kind == 'unavailable' and piece.speech_end > 30 * RATE:
                raise ValueError('private')
            put(track, piece)

        session.jobs.put = broken
        session.worker.join(20)
        self.assertFalse(session.worker.is_alive())
        rows = json.loads((session.folder / 'session.json').read_bytes())['utterances']
        mark = next(row for row in rows if row['track'] == 'mic')
        self.assertUnheard(mark, 0, len(wave_data(session.folder / 'mic.wav')) / RATE)
        self.assertNotIn('unfinished', mark)

    def test_nobody_is_named_for_a_place_that_was_not_heard(self):
        from diarization import Span

        class Voices:
            edge = 0

            def push(self, pcm, final=False):
                start, self.edge = self.edge, self.edge + len(pcm)
                return [(self.edge, [Span(start, self.edge, 1, 1.)])] if len(pcm) else []

        _, rows = self.call(FailingVAD(system=4), self.pair((4, 1)), diar_factory=Voices)
        heard, unheard = rows['system']
        self.assertEqual(heard['speaker_id'], 1)
        self.assertEqual((unheard['speaker_id'], unheard['speaker_pending']), (None, False))
        self.assertUnheard(unheard, 4 * self.STEP)

    def test_undo_does_not_make_the_mark_shorter(self):
        session, rows = self.call(FailingVAD(system=0), self.pair((4, 1)))
        key = rows['system'][0]['utterance_id']
        self.assertTrue(session.edit_speaker(anchor=(key, 0), new=True))
        session.labels[key] = [{**session.labels[key][0]}]
        session.extend_unheard('system', 5)
        self.assertTrue(session.undo_speaker())
        self.assertEqual([(part['end'], part['speech_end']) for part in session.shown_parts(key)], [(5, 5)])

    def test_silence_of_the_detector_is_told_after_a_failure_on_the_other_track(self):
        release = threading.Event()
        vad = FailingVAD(mic=0)
        known = vad.probabilities
        vad.probabilities = lambda samples: known(samples) if samples.max() < 10 else release.wait(5)
        with patch('session.MODEL_IDLE_S', .15):
            session, rows = self.call(vad, self.pair((1, 1)))
        release.set()
        self.assertUnheard(rows['mic'][0], 0)
        self.assertUnheard(rows['system'][0], 0)
        self.assertIn(('text_lost', say('core.session.detector-silent')), StreamTests.events(session))


class LiveRecorded(Recorded):
    """The same track in a call nobody has stopped: the device is asked whether it still works."""

    def check(self):
        pass


class Silence:
    """Blocks a call the way a hung library does, until the test lets it go."""

    def __init__(self):
        self.entered, self.release, self.returned = (threading.Event() for _ in range(3))

    def hang(self):
        self.entered.set()
        self.release.wait(20)
        self.returned.set()


class SilentModelTests(unittest.TestCase):
    """A call to a model does not come back while the call goes on (#301)."""

    PHRASES = (2, 1), (1, 0), (2, 1), (1, 0), (2, 1), (1, 0)

    def setUp(self):
        temp = workspace_temp()
        self.root = temp.__enter__()
        self.addCleanup(temp.__exit__, None, None, None)
        self.silence = Silence()
        self.events = []
        idle = patch('session.MODEL_IDLE_S', .4)
        idle.start()
        self.addCleanup(idle.stop)

    def live(self, sounds, **options):
        """A call nobody has stopped: after the invented sound there is silence."""
        session = Session({'recordings': self.root, **options.pop('settings', {})},
                          {track: lambda _, track=track: LiveRecorded(sounds[track]) for track in sounds}, **options)
        session.clock.started -= max(map(len, sounds.values())) / RATE
        self.addCleanup(session.worker.join, 10)
        self.addCleanup(session.stop)
        self.addCleanup(self.silence.release.set)
        return session

    def until(self, condition, what):
        deadline = time.perf_counter() + 10
        while not condition():
            self.assertLess(time.perf_counter(), deadline, what)
            time.sleep(.01)

    def told(self, session, *keys):
        """The window learns about it before anybody has pressed Stop."""
        def look():
            self.events += StreamTests.events(session)
            return any(kind in ('error', 'text_lost') for kind, _ in self.events)

        self.until(look, 'nothing is said during the call')
        self.assertFalse(session.clock.target()[1])
        self.assertTrue(session.recording)
        self.assertEqual([event for event in self.events if event[0] in ('error', 'text_lost')],
                         [('text_lost', say(key)) for key in keys])

    def journal(self, session):
        rows = {}
        for line in (session.folder / 'transcript.jsonl').read_text(encoding='utf-8').splitlines():
            for parts in json.loads(line):
                rows[parts[0]['utterance_id']] = parts
        return [part for parts in rows.values() for part in parts]

    def end(self, session, sounds):
        """Stop, then a late answer. Returns the saved rows of every track."""
        written = dict(session.written)
        self.until(lambda: all(session.written[track] > written[track] for track in written), 'the sound is not written any more')
        session.stop()
        session.worker.join(10)
        self.assertFalse(session.worker.is_alive())
        saved = {name: (session.folder / name).read_bytes() for name in ('session.json', 'session.txt')}
        if self.silence.entered.is_set():
            self.silence.release.set()
            self.assertTrue(self.silence.returned.wait(5))
            time.sleep(.1)
        self.assertEqual({name: (session.folder / name).read_bytes() for name in saved}, saved)
        for track, sound in sounds.items():
            wav = wave_data(session.folder / f'{track}.wav')
            self.assertEqual(len(wav), session.clock.target()[0])
            np.testing.assert_array_equal(wav[:len(sound)], sound)
            self.assertFalse(wav[len(sound):].any())
        rows = json.loads(saved['session.json'])['utterances']
        self.assertNotIn(b'unfinished', saved['session.json'])
        return {track: [row for row in rows if row['track'] == track] for track in sounds}

    def sounds(self, mic, system=((9, 0),)):
        return {track: DetectorFailureTests.sound(track, *clips) for track, clips in (('mic', mic), ('system', system))}

    def vad(self, **fails):
        vad, silence = FailingVAD(), self.silence
        known = vad.probabilities

        def probabilities(samples):
            track = 'mic' if samples.max() < 10 else 'system'
            if vad.calls[track] >= fails.get(track, 10 ** 9):
                silence.hang()
            return known(samples)

        vad.probabilities = probabilities
        return vad

    def assertPhrases(self, rows, *expected):
        self.assertEqual([(row['text'], row['status'], row['incomplete']) for row in rows],
                         [(text, 'ok' if text else 'unrecognized', incomplete) for text, incomplete in expected])

    def test_a_hung_model_is_told_during_the_call_and_every_later_phrase_is_marked(self):
        def decode(pcm, origin):
            if origin > 2.5 * RATE:
                self.silence.hang()
            return DetectorFailureTests.decode(pcm, origin)

        sounds = self.sounds(self.PHRASES)
        session = self.live(sounds, models=(FailingVAD(), SimpleNamespace(decode=decode)))
        self.told(session, 'core.session.model-silent-live')
        self.until(lambda: len(session.results) == 3, 'the later phrases are not marked')
        self.assertPhrases(self.journal(session), ('с0 с1', False), ('', True), ('', True))
        rows = self.end(session, sounds)
        self.assertPhrases(rows['mic'], ('с0 с1', False), ('', True), ('', True))
        self.assertEqual([word['start'] for word in rows['mic'][0]['words']], [0, 1])
        for row, start in zip(rows['mic'][1:], (3, 6)):
            self.assertAlmostEqual(row['speech_start'], start, delta=.05)
            self.assertAlmostEqual(row['speech_end'], start + 2, delta=.05)

    def test_an_answer_after_the_deadline_but_before_the_end_changes_nothing(self):
        def decode(pcm, origin):
            if origin > 2.5 * RATE:
                self.silence.hang()
            return DetectorFailureTests.decode(pcm, origin)

        sounds = self.sounds(self.PHRASES)
        session = self.live(sounds, models=(FailingVAD(), SimpleNamespace(decode=decode)))
        self.told(session, 'core.session.model-silent-live')
        self.silence.release.set()
        self.assertTrue(self.silence.returned.wait(5))
        self.until(lambda: len(session.results) == 3, 'the later phrases are not marked')
        self.assertPhrases(self.end(session, sounds)['mic'], ('с0 с1', False), ('', True), ('', True))

    def test_a_hung_second_hearing_keeps_the_words_and_marks_the_rest(self):
        again = threading.Event()

        def second(decode, piece, words):
            again.set()
            try:
                return hear_holes(decode, piece, words)
            finally:
                again.clear()

        def decode(pcm, origin):
            if again.is_set():
                self.silence.hang()
            return [word for word in DetectorFailureTests.decode(pcm, origin) if word.start < RATE or word.start > 7 * RATE]

        sounds = self.sounds(((6, 1), (1, 0), (2, 1), (1, 0)))
        with patch('session.hear_holes', second):
            session = self.live(sounds, models=(FailingVAD(), SimpleNamespace(decode=decode)))
            self.told(session, 'core.session.model-silent-live')
            self.until(lambda: len(session.results) == 2, 'the later phrases are not marked')
            rows = self.end(session, sounds)['mic']
        self.assertPhrases(rows, ('с0', True), ('', True))
        self.assertEqual(rows[0]['words'], [dict(text='с0', start=0, end=.5)])

    def test_a_hung_detector_is_told_and_the_mark_grows_on_both_tracks(self):
        sounds = self.sounds(((9, 1),), ((3, 1), (6, 0)))
        session = self.live(sounds, models=(self.vad(mic=10), SimpleNamespace(decode=DetectorFailureTests.decode)))
        self.told(session, 'core.session.detector-silent-live')
        self.until(lambda: len(session.unheard) == 2, 'no mark')
        marks = [row for row in self.journal(session) if row.get('unfinished')]
        self.assertEqual({row['track'] for row in marks}, {'mic', 'system'})
        rows = self.end(session, sounds)
        end = session.clock.target()[0] / RATE
        self.assertEqual([row['text'] for row in rows['mic']], ['с0 с1 с2 с3 с4', ''])
        for track, row in ((track, rows[track][-1]) for track in rows):
            self.assertEqual((row['status'], row['incomplete'], row['words']), ('unrecognized', True, []), track)
            self.assertAlmostEqual(row['speech_end'], end, places=6, msg=track)
        self.assertAlmostEqual(rows['mic'][-1]['speech_start'], 10 * DetectorFailureTests.STEP)

    def early(self):
        """The decoding before the end of a phrase hangs. The phrase itself is held back until `self.final` is set."""
        self.final, self.threads = threading.Event(), []
        put, final = Jobs.put, self.final

        def held(jobs, track, piece):
            if piece.kind == 'final':
                final.wait(20)
            put(jobs, track, piece)

        def decode(pcm, origin):
            self.threads.append(threading.get_ident())
            if len(self.threads) == 1:
                self.silence.hang()
            return DetectorFailureTests.decode(pcm, origin)

        for change in (patch.object(Jobs, 'put', held), patch('segment.DRAFT_EVERY', 10 ** 9)):
            change.start()
            self.addCleanup(change.stop)
        sounds = self.sounds(((2, 1), (1, 0)), ((3, 0),))
        session = self.live(sounds, models=(FailingVAD(), SimpleNamespace(decode=decode)))
        self.addCleanup(final.set)
        self.assertTrue(self.silence.entered.wait(10))
        return session, sounds

    def told_of(self, session):
        self.events += StreamTests.events(session)
        return [event for event in self.events if event[0] in ('error', 'text_late', 'text_lost')]

    def test_an_early_call_that_hangs_is_told_before_the_phrase_ends_and_taken_back_when_it_returns(self):
        waiting = 'text_late', say('core.session.model-late')
        for returns_first in (True, False):
            with self.subTest(returns_first=returns_first):
                self.silence, self.events = Silence(), []
                session, sounds = self.early()
                self.until(lambda: self.told_of(session), 'nothing is said while the phrase has not ended')
                self.assertTrue(session.jobs.early_disabled)
                self.assertFalse(session.clock.target()[1])
                time.sleep(.5)  # Longer than a call may be silent: nothing new to say, the text may still come.
                self.assertEqual(self.told_of(session), [waiting])
                for event in (self.silence.release, self.final) if returns_first else (self.final, self.silence.release):
                    event.set()
                    time.sleep(.1)
                self.until(lambda: session.results, 'no text after the model has come back')
                self.assertEqual(self.told_of(session), [waiting, ('text_late', None)])
                self.assertPhrases(self.end(session, sounds)['mic'], ('с0 с1', False))
                self.assertEqual(self.told_of(session), [waiting, ('text_late', None)])
                self.assertEqual((len(self.threads), len(set(self.threads))), (2, 1))

    def test_an_early_call_that_never_returns_ends_in_one_final_message(self):
        for stop in (False, True):
            with self.subTest(stop=stop):
                self.silence, self.events = Silence(), []
                session, sounds = self.early()
                self.until(lambda: self.told_of(session), 'nothing is said while the phrase has not ended')
                if stop:
                    written = session.written['mic']
                    self.until(lambda: session.written['mic'] > written, 'the sound is not written any more')
                    session.stop()
                self.final.set()
                self.until(lambda: session.results, 'the phrase is not marked')
                said = [('text_late', say('core.session.model-late')),
                        ('text_lost', say('core.session.model-silent') if stop else say('core.session.model-silent-live')), ('text_late', None)]
                self.until(lambda: len(self.told_of(session)) == 3, 'no final message')
                self.assertEqual(self.told_of(session), said)
                if stop:
                    session.worker.join(10)
                    row, = json.loads((session.folder / 'session.json').read_bytes())['utterances']
                    self.silence.release.set()
                    np.testing.assert_array_equal(wave_data(session.folder / 'mic.wav')[:len(sounds['mic'])], sounds['mic'])
                else:
                    row, = self.end(session, sounds)['mic']
                self.assertPhrases([row], ('', True))
                self.assertEqual(self.told_of(session), said)
                self.assertEqual(len(self.threads), 1)

    def load(self, vad=None, text=None):
        """Loading with real calls and invented models. What is given is called instead of a model."""
        def loading(what, model):
            if what is not None:
                what()
            return model

        for name, value in (('GigaVAD', lambda *_: loading(vad, FailingVAD())),
                            ('load_recognizer', lambda *_: loading(text, SimpleNamespace(decode=DetectorFailureTests.decode)))):
            replaced = patch(f'session.{name}', value)
            replaced.start()
            self.addCleanup(replaced.stop)
        return dict(gigaam_vad_assets=None, vad_threads=1)

    def test_a_long_preparation_is_not_a_hang(self):
        sounds = self.sounds(self.PHRASES)
        with patch('session.MODEL_LOAD_S', 5):
            session = self.live(sounds, settings=self.load(text=lambda: time.sleep(1.2)))  # Three times as long as a call may be silent.
            self.until(lambda: len(session.results) == 3, 'no text after the preparation')
            rows = self.end(session, sounds)
        self.assertPhrases(rows['mic'], ('с0 с1', False), ('с3 с4', False), ('с6 с7', False))
        self.assertFalse([event for event in self.events + StreamTests.events(session) if event[0] in ('error', 'text_lost')])

    def test_a_hung_preparation_is_told_during_the_call(self):
        for what in ('vad', 'text'):
            with self.subTest(what), patch('session.MODEL_LOAD_S', .6):
                self.silence, self.events = Silence(), []
                sounds = self.sounds(self.PHRASES)
                session = self.live(sounds, settings=self.load(**{what: self.silence.hang}))

                def lost():
                    self.events.extend(StreamTests.events(session))
                    return any(kind == 'text_lost' for kind, _ in self.events)

                self.until(lost, 'nothing is said during the call')
                self.assertFalse(session.clock.target()[1])
                self.until(lambda: len(session.results) >= (2 if what == 'vad' else 3), 'no marks')
                rows = self.end(session, sounds)
                self.assertEqual({row['status'] for track in rows.values() for row in track}, {'unrecognized'})
                self.assertEqual([len(rows[track]) for track in ('mic', 'system')], [1, 1] if what == 'vad' else [3, 0])


class ModelCallsTests(unittest.TestCase):
    """How long a model may be silent. Counted in looks at it, not in time on the clock."""

    def setUp(self):
        self.silence = Silence()
        self.addCleanup(self.silence.release.set)
        poll = patch('session.MODEL_POLL_S', .01)
        poll.start()
        self.addCleanup(poll.stop)
        self.looks, self.stop_after, self.freeze = 0, None, None
        self.calls = ModelCalls(SimpleNamespace(target=self.target), .2)  # Twenty looks.
        self.addCleanup(self.calls.close)

    def target(self):
        self.looks += 1
        if self.freeze is not None and self.looks == 3:
            self.freeze()
        return 0, self.stop_after is not None and self.looks > self.stop_after

    def test_a_silent_call_ends_without_stop(self):
        with self.assertRaises(ModelStalled):
            self.calls.call(self.silence.hang)
        self.assertIn(self.looks, (19, 20, 21))
        self.assertTrue(self.calls.closed)

    def test_stop_does_not_start_the_wait_again(self):
        self.stop_after = 15
        with self.assertRaises(ModelStalled):
            self.calls.call(self.silence.hang)
        self.assertIn(self.looks, (19, 20, 21))

    def test_the_phrase_behind_a_hung_early_call_waits_once_more_and_no_longer(self):
        with self.assertRaises(ModelStalled):
            self.calls.call(self.silence.hang, speculative=True)
        self.assertFalse(self.calls.closed)
        self.looks = 0
        with self.assertRaises(ModelStalled):
            self.calls.call(lambda: 'late')
        self.assertIn(self.looks, (19, 20, 21))
        self.assertTrue(self.calls.closed)

    def test_stop_in_an_early_call_keeps_what_is_already_waited(self):
        self.stop_after = 15
        with self.assertRaises(EarlyCancelled):
            self.calls.call(self.silence.hang, speculative=True)
        with self.assertRaises(ModelStalled):
            self.calls.call(lambda: 'late')
        self.assertIn(self.looks, (20, 21, 22))

    def test_an_early_call_that_has_come_back_leaves_the_model_working(self):
        with self.assertRaises(ModelStalled):
            self.calls.call(self.silence.hang, speculative=True)
        self.silence.release.set()
        self.assertTrue(self.silence.returned.wait(5))
        time.sleep(.05)
        self.assertEqual(self.calls.call(lambda: time.sleep(.1) or 'heard'), 'heard')
        self.assertFalse(self.calls.closed)

    def test_signs_of_life_start_the_wait_again(self):
        def slow():
            for _ in range(12):
                time.sleep(.05)
                self.calls.progress()
            return 'heard'

        self.assertEqual(self.calls.call(slow), 'heard')

    def test_time_when_nothing_ran_is_not_silence(self):
        """Sleep and a busy processor stop the watch together with the model."""
        def asleep():
            time.sleep(.6)  # Three times the limit on the clock, one look.
            self.silence.release.set()

        self.freeze = asleep
        self.calls.call(self.silence.hang)
        self.assertFalse(self.calls.closed)


class EarlyTests(unittest.TestCase):
    def run_phrase(self, *, early=True, resume=False, both=False, failure=None, close=False, timeout=False):
        entered, release, sent = threading.Event(), threading.Event(), threading.Event()
        unblock_model = threading.Event()
        calls = []
        prefix = np.concatenate((np.ones(int(.8 * RATE), dtype=np.int16), np.zeros(int(.4 * RATE), dtype=np.int16)))
        suffix = np.concatenate((np.ones(int(.4 * RATE), dtype=np.int16) if resume else EMPTY_PCM,
                                 np.zeros(RATE, dtype=np.int16)))

        def decode(pcm, origin, progress):
            calls.append((origin, pcm.copy()))
            if len(calls) == 1:
                entered.set()
                if timeout:
                    release.wait(5)
                if close:
                    unblock_model.wait(5)
                    progress()
                if failure is not None:
                    raise failure()
            return [Word(str(int(pcm.sum())), origin, origin + len(pcm))]

        def recorder(clock, folder, audio, events, stats, feed, meter):
            clock.started -= 4
            audio.put(('mic', prefix))
            if both:
                audio.put(('system', prefix * 2))
            release.wait(5)
            if not close:
                audio.put(('mic', suffix))
                if both:
                    audio.put(('system', suffix * 2))
            audio.put(('mic', None))
            audio.put(('system', None))
            sent.set()

        model = Parakeet.__new__(Parakeet)
        model.decode = decode
        with workspace_temp() as folder:
            session = Session({'recordings': folder}, {}, models=(TestVAD(), model),
                              recorder=recorder, early=early)
            try:
                if early:
                    self.assertTrue(entered.wait(3), 'No recognition during the pause')
                    if timeout:
                        deadline = time.perf_counter() + 3
                        while not session.jobs.early_disabled and time.perf_counter() < deadline:
                            time.sleep(.005)
                        self.assertTrue(session.jobs.early_disabled)
                    elif not close:
                        deadline = time.perf_counter() + 3
                        while time.perf_counter() < deadline:
                            with session.jobs.ready:
                                candidates = list(session.jobs.early.values())
                                if len(candidates) == (2 if both else 1) and (
                                        failure or all(candidate.words is not None for candidate in candidates)):
                                    break
                            time.sleep(.005)
                        self.assertEqual(len(candidates), 2 if both else 1)
                        if failure is None:
                            self.assertTrue(all(candidate.words is not None for candidate in candidates))
                if close:
                    candidate = session.jobs.running_early
                    session.stop()
                    release.set()
                    deadline = time.perf_counter() + 3
                    while not candidate.cancelled and time.perf_counter() < deadline:
                        time.sleep(.005)
                    self.assertTrue(candidate.cancelled)
            finally:
                release.set()
                unblock_model.set()
                session.worker.join(5)
                session.stop()
            self.assertFalse(session.worker.is_alive())
            self.assertTrue(sent.is_set())
            self.assertEqual(session.errors, 0)
            self.assertEqual(len(session.results), 2 if both else 1)
            self.assertTrue(all(not row['incomplete'] for row in session.results))
            metrics = json.loads((session.folder / 'metrics.json').read_text(encoding='utf-8'))
            for i, row in enumerate(session.results):
                self.assertAlmostEqual(sum(parts[i] for parts in session.latency_parts.values()), row['delay_s'])
                self.assertTrue(all(parts[i] >= 0 for parts in session.latency_parts.values()))
            for name in session.latency_parts:
                self.assertEqual(metrics[f'latency_{name}_s']['n'], len(session.results))
            if not early:
                self.assertTrue(all(value > 0 for value in session.latency_parts['recognition']))
            if early and not (resume or both or failure or timeout or close):
                self.assertEqual(session.latency_parts['recognition'], [0])
            self.assertTrue(all(value > 0 for value in session.latency_parts['waiting']))
            return sorted([{k: v for k, v in row.items() if k not in ('delay_s', 'utterance_id')}
                           for row in session.results], key=lambda row: row['track']), calls

    def test_early_result_matches_normal(self):
        expected, _ = self.run_phrase(early=False)
        actual, calls = self.run_phrase()
        self.assertEqual(actual, expected)
        self.assertEqual(len(calls), 1)

    def test_resumed_speech_discards_early_result(self):
        expected, _ = self.run_phrase(early=False, resume=True)
        actual, calls = self.run_phrase(resume=True)
        self.assertEqual(actual, expected)
        self.assertGreaterEqual(len(calls), 2)
        self.assertTrue(all(len(pcm) > len(calls[0][1]) for _, pcm in calls[1:]))

    def test_both_tracks(self):
        expected, _ = self.run_phrase(early=False, both=True)
        actual, calls = self.run_phrase(both=True)
        self.assertEqual(actual, expected)
        self.assertEqual(len(calls), 2)
        self.assertEqual({int(pcm.max()) for _, pcm in calls}, {1, 2})

    def test_early_failure_retries(self):
        expected, _ = self.run_phrase(early=False)
        actual, calls = self.run_phrase(failure=ValueError)
        self.assertEqual(actual, expected)
        self.assertEqual(len(calls), 2)

    def test_early_stall_retries(self):
        expected, _ = self.run_phrase(early=False)
        actual, calls = self.run_phrase(failure=ModelStalled)
        self.assertEqual(actual, expected)
        self.assertEqual(len(calls), 2)

    def test_early_watchdog_retries_on_same_worker(self):
        expected, _ = self.run_phrase(early=False)
        with patch('session.MODEL_IDLE_S', .15):
            actual, calls = self.run_phrase(timeout=True)
        self.assertEqual(actual, expected)
        self.assertEqual(len(calls), 2)

    def test_close_during_early_work(self):
        actual, calls = self.run_phrase(close=True)
        self.assertEqual(len(actual), 1)
        self.assertEqual(len(calls), 2)

    def test_required_and_drafts_take_priority(self):
        jobs = Jobs()
        piece = Piece('final', 0, np.ones(640, dtype=np.int16), 0, 640, None)
        jobs.offer('mic', piece)
        jobs.put('system', Piece('draft', 0, EMPTY_PCM, 0, 0, None))
        jobs.put('mic', Piece('split', 0, EMPTY_PCM, 0, 0, None))
        jobs.offer('mic', piece)
        self.assertEqual(jobs.get()[1].kind, 'split')
        jobs.done()
        self.assertEqual(jobs.get()[1].kind, 'draft')
        jobs.done()
        self.assertIs(jobs.get()[1], piece)
        candidate = jobs.running_early
        jobs.put('system', piece)
        with self.assertRaises(EarlyCancelled):
            jobs.early_progress(candidate)

    def test_different_samples_cannot_reuse_result(self):
        jobs = Jobs()
        piece = Piece('final', 0, np.ones(640, dtype=np.int16), 0, 640, None)
        jobs.offer('mic', piece)
        jobs.get()
        candidate = jobs.running_early
        candidate.words = [Word('early', 0, 640)]
        final = Piece('final', 0, np.zeros(640, dtype=np.int16), 0, 640, None)
        jobs.put('mic', final)
        self.assertIs(jobs.get()[1], final)
        self.assertIsNone(jobs.running_early)
        self.assertTrue(candidate.cancelled)


class EncoderTests(unittest.TestCase):
    def test_auto_uses_npu_or_dynamic_cpu_and_explicit_device_never_falls_back(self):
        cases = [('AUTO', ['CPU'], False, 'CPU', ['CPU']),
                 ('AUTO', ['CPU', 'NPU'], False, 'NPU', ['NPU', 'NPU']),
                 ('AUTO', ['CPU', 'NPU'], True, 'CPU', ['NPU', 'NPU', 'CPU']),
                 ('NPU', ['CPU', 'NPU'], True, None, ['NPU', 'NPU'])]
        with workspace_temp() as folder:
            (folder / 'vocab.txt').write_text('<blk> 0\n', encoding='utf-8')
            settings = dict(parakeet_assets=folder, encoder=folder / 'encoder.onnx',
                            encoder_buckets=[64, 128], asr_threads=2)
            for requested, available, fail, chosen, attempts in cases:
                with self.subTest(requested=requested, available=available, fail=fail):
                    core, dynamic = Mock(), []
                    core.available_devices = available
                    core.get_property.return_value = 'Processor'
                    core.read_model.side_effect = lambda _: Mock()
                    devices = []

                    def compile_model(model, device, _params):
                        if model == str(folder / 'decoder_joint-model.onnx'):
                            return Mock()
                        devices.append(device)
                        if device == 'CPU':
                            dynamic.append(model)
                        if fail and devices == ['NPU', 'NPU']:
                            raise RuntimeError('compile failed')
                        return Mock()

                    core.compile_model.side_effect = compile_model
                    modules = dict(openvino=SimpleNamespace(Core=lambda: core),
                                   onnxruntime=SimpleNamespace(SessionOptions=lambda: SimpleNamespace(),
                                                               InferenceSession=lambda *_a, **_kw: SimpleNamespace(
                                                                   get_inputs=lambda: [])))
                    with patch.dict(sys.modules, modules):
                        if chosen is None:
                            with self.assertRaises(RuntimeError):
                                Parakeet({**settings, 'encoder_device': requested})
                        else:
                            model = Parakeet({**settings, 'encoder_device': requested})
                            self.assertEqual(model.device, chosen)
                            self.assertEqual(list(model.encoders), [0] if chosen == 'CPU' else [64, 128])
                    self.assertEqual(devices, attempts)
                    for model in dynamic:
                        model.reshape.assert_not_called()



class SecondHearingTests(unittest.TestCase):
    def piece(self, *speech, kind='final', origin=0, seconds=12):
        return Piece(kind, origin, np.ones(seconds * RATE, np.int16), origin, origin + seconds * RATE, None,
                     speech=tuple((origin + round(a * RATE), origin + round(b * RATE)) for a, b in speech))

    def words(self, *starts, text='да'):
        return [Word(text, round(start * RATE), None) for start in starts]

    def test_speech_without_words_is_a_hole(self):
        piece = self.piece((0, 10))
        self.assertEqual(holes(piece, self.words(0, .8, 1.6, 2.4)), [(3 * RATE, 10 * RATE)])
        self.assertEqual(holes(piece, self.words(*np.arange(0, 10, .8))), [])

    def test_silence_and_a_breath_are_not_holes(self):
        self.assertEqual(holes(self.piece((0, 1)), self.words(0, .4)), [])
        self.assertEqual(holes(self.piece((0, 1), (5, 5.6)), self.words(0, .4)), [])
        self.assertEqual(len(holes(self.piece((0, 1), (3, 4), (6, 7)), self.words(0, .4))), 2)
        self.assertEqual(len(holes(self.piece((0, 1), (3, 3.5), (3.7, 4.2)), self.words(0, .4))), 1)

    def test_a_number_takes_long_to_say(self):
        piece = self.piece((0, 3))
        self.assertEqual(holes(piece, self.words(0, text='1889')), [])
        self.assertEqual(len(holes(piece, self.words(0, text='году'))), 1)

    def test_only_the_hole_is_heard_again_and_the_words_stay(self):
        first, asked = self.words(5, 5.8, 6.6, 7.4), []

        def decode(sound, origin):
            asked.append((origin / RATE, len(sound) / RATE))
            return self.words(9.0, 9.6, 14, text='yes')

        got, silent = hear_holes(decode, self.piece((0, 7), origin=5 * RATE), first)
        self.assertEqual(silent, 0)
        self.assertEqual([(word.text, word.start / RATE) for word in got],
                         [('да', 5), ('да', 5.8), ('да', 6.6), ('да', 7.4), ('yes', 9.0), ('yes', 9.6)])
        self.assertEqual(asked, [(7.8, 4.4)])

    def test_a_silent_hole_is_counted_and_an_empty_piece_is_not_heard_twice(self):
        first = self.words(0)
        self.assertEqual(hear_holes(lambda sound, origin: [], self.piece((0, 9)), first), (first, 1))
        self.assertEqual(hear_holes(lambda sound, origin: self.words(4, text='э'), self.piece((0, 9)), first), (first, 1))
        self.assertEqual(hear_holes(lambda sound, origin: self.fail('again'), self.piece((0, 9)), []), ([], 0))

    def test_the_segmenter_tells_where_it_heard_speech(self):
        pieces = []
        segment = Segmenter(TestVAD(), pieces.append)
        sound = np.concatenate([np.zeros(RATE), np.ones(2 * RATE), np.zeros(RATE // 5), np.ones(RATE), np.zeros(2 * RATE),
                                np.ones(RATE), np.zeros(RATE)]).astype(np.int16)
        for at in range(0, len(sound), 4000):
            segment.push(sound[at:at + 4000])
        segment.push(sound[:0], final=True)
        spans = [[(round(a / RATE, 1), round(b / RATE, 1)) for a, b in piece.speech] for piece in pieces if piece.kind == 'final']
        self.assertEqual(spans, [[(1.0, 3.0), (3.2, 4.2)], [(6.2, 7.2)]])


class GigaAMTests(unittest.TestCase):
    """The decoder without the model: the joint says the next word of a script at its frame."""

    def model(self, script):
        import recognition

        model = recognition.GigaAM.__new__(recognition.GigaAM)
        pieces = ['▁he', 'llo', ',', '▁мир', '.']
        model.blank, model.vocab, said = len(pieces), Mock(), []
        model.vocab.IdToPiece.side_effect = pieces.__getitem__
        model.vocab.IsControl.return_value = model.vocab.IsUnknown.return_value = False

        def predict(token, state):
            if token != model.blank:
                said.append(token)
            return None, state

        def infer(inputs):
            frames = inputs[0][0, 0]
            scores = np.zeros((1, len(frames), 1, len(pieces) + 1), np.float32)
            for n, frame in enumerate(frames):
                due = len(said) < len(script) and script[len(said)][0] <= frame
                scores[0, n, 0, script[len(said)][1] if due else model.blank] = 1
            model.joint.get_output_tensor.return_value = SimpleNamespace(data=scores)

        model.predict, model.joint = predict, Mock()
        model.joint.infer.side_effect = infer
        return model

    def test_words_get_their_marks_and_time_across_windows(self):
        encoded = np.arange(30, dtype=np.float32)[None, None]
        words = self.model([(3, 0), (3, 1), (9, 2), (20, 3), (21, 4)]).decode(np.ones(RATE, np.int16), RATE, encoded=(encoded, 30))
        self.assertEqual([(word.text, (word.start - RATE) / RATE, (word.end - RATE) / RATE) for word in words],
                         [('hello,', .12, .4), ('мир.', .8, .88)])

    def test_silence_gives_nothing_and_an_endless_word_ends(self):
        encoded = np.arange(4, dtype=np.float32)[None, None]
        self.assertEqual(self.model([]).decode(np.ones(RATE, np.int16), 0, encoded=(encoded, 4)), [])
        words = self.model([(0, 1)] * 1000).decode(np.ones(RATE, np.int16), 0, encoded=(encoded, 4))
        self.assertEqual(words[0].text, 'llo' * 40)

    def test_without_its_files_the_first_model_works(self):
        with workspace_temp() as folder:
            program, personal = folder / 'settings.json', folder / 'personal.json'
            program.write_text(json.dumps(dict(models='models', recordings='recordings')), encoding='utf-8')
            settings = load_settings(program, personal)
            self.assertEqual((settings['speech_model'], settings['second_model']), ('parakeet', None))
            (folder / 'models' / 'gigaam-text').mkdir(parents=True)
            (folder / 'models' / 'gigaam-text' / 'ready').touch()
            settings = load_settings(program, personal)
            self.assertEqual((settings['speech_model'], settings['second_model']), ('gigaam', 'parakeet'))
            personal.write_text(json.dumps(dict(speech_model='parakeet')), encoding='utf-8')
            settings = load_settings(program, personal)
            self.assertEqual((settings['speech_model'], settings['second_model']), ('parakeet', None))


if __name__ == '__main__':
    unittest.main()
