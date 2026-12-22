import json
import re
import threading
import time
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import numpy as np

from audio import BLOCK, EMPTY_PCM
from segment import Piece, RATE, Segmenter, Word
from session import BoundedAudio, Gap, Jobs, RECOGNITION_BACKLOG_S, Session
from test_session import Signal, TestVAD, wave_data, workspace_temp


class BoundedAudioTests(unittest.TestCase):
    def test_concurrent_producers_and_consumer_preserve_track_positions(self):
        queue = BoundedAudio(limit=3 * BLOCK)
        start = threading.Barrier(3)
        overflowed = threading.Event()

        def produce(track):
            start.wait()
            for index in range(100):
                queue.put((track, np.full(BLOCK, index, dtype=np.int16)))
                if index == 4:
                    overflowed.set()
            queue.put((track, None))

        threads = [threading.Thread(target=produce, args=(track,)) for track in ('mic', 'system')]
        for thread in threads:
            thread.start()
        positions = dict.fromkeys(('mic', 'system'), 0)
        finished = set()
        with self.assertLogs('session', level='WARNING'):
            start.wait()
            self.assertTrue(overflowed.wait(3))
            while len(finished) < 2:
                track, value = queue.get()
                if value is None:
                    finished.add(track)
                elif isinstance(value, Gap):
                    self.assertEqual(value.start, positions[track])
                    positions[track] = value.end
                else:
                    self.assertTrue(np.all(value == positions[track] // BLOCK))
                    positions[track] += len(value)
        for thread in threads:
            thread.join()
        self.assertEqual(positions, dict.fromkeys(positions, 100 * BLOCK))
        self.assertEqual(queue.held, dict.fromkeys(positions, 0))

    def test_default_bound_is_120_seconds(self):
        self.assertEqual(RECOGNITION_BACKLOG_S, 120)
        self.assertEqual(BoundedAudio().limit, 120 * RATE)

    def test_bound_is_per_track_and_keeps_newest_blocks(self):
        blocks = {track: [np.full(BLOCK, i + 1, dtype=np.int16) for i in range(5)]
                  for track in ('mic', 'system')}
        with self.assertLogs('session', level='WARNING') as logs:
            queue = BoundedAudio(limit=2 * BLOCK)
            for index in range(5):
                for track in ('mic', 'system'):
                    queue.put((track, blocks[track][index]))
            self.assertEqual(queue.held, {'mic': 2 * BLOCK, 'system': 2 * BLOCK})
            self.assertEqual(queue.dropped, {'mic': 3 * BLOCK, 'system': 3 * BLOCK})
            got = {track: [] for track in ('mic', 'system')}
            while not queue.empty():
                track, value = queue.get_nowait()
                got[track].append(value)
        self.assertEqual(queue.held, {'mic': 0, 'system': 0})
        for track in ('mic', 'system'):
            self.assertIsInstance(got[track][0], Gap)
            self.assertEqual((got[track][0].start, got[track][0].end), (0, 3 * BLOCK))
            np.testing.assert_array_equal(got[track][1], blocks[track][3])
            np.testing.assert_array_equal(got[track][2], blocks[track][4])
        text = '\n'.join(logs.output)
        self.assertRegex(text, r'пропущено [0-9]+\.[0-9]{3} с')
        self.assertIn('распознавания', text)
        self.assertIn('mic', text)
        self.assertIn('system', text)

    def test_diarization_queue_is_bounded_and_keeps_end_marker(self):
        blocks = [np.full(BLOCK, i + 1, dtype=np.int16) for i in range(5)]
        with self.assertLogs('session', level='WARNING') as logs:
            queue = BoundedAudio(limit=2 * BLOCK, track='system', label='диаризации')
            for block in blocks:
                queue.put(block)
            queue.put(None)
            got = [queue.get_nowait() for _ in range(4)]
            self.assertTrue(queue.empty())
        self.assertEqual(queue.held['system'], 0)
        self.assertIsInstance(got[0], Gap)
        self.assertEqual((got[0].start, got[0].end), (0, 3 * BLOCK))
        self.assertIs(got[1], blocks[3])
        self.assertIs(got[2], blocks[4])
        self.assertIsNone(got[3])
        self.assertIn('диаризации', '\n'.join(logs.output))
        self.assertRegex('\n'.join(logs.output), r'пропущено [0-9]+\.[0-9]{3} с')

    def test_sound_gathered_while_models_load_is_not_skipped(self):
        def slow_models(session):
            deadline = time.perf_counter() + 4
            while session.audio.held['mic'] < 5 * BLOCK and time.perf_counter() < deadline:
                time.sleep(.01)
            return TestVAD(), SimpleNamespace(decode=lambda pcm, origin: [Word('слово', origin, origin + len(pcm))])

        with workspace_temp() as folder, patch('session.RECOGNITION_BACKLOG_S', 2 * BLOCK / RATE), \
                patch.object(Session, 'get_models', slow_models):
            session = Session({'recordings': folder}, {'mic': lambda _: Signal(1), 'system': lambda _: Signal(0)},
                              duration=10 * BLOCK)
            session.worker.join(15)
            self.assertFalse(session.worker.is_alive())
            self.assertEqual(session.audio.dropped, {'mic': 0, 'system': 0})
            self.assertEqual(session.jobs.dropped, {'mic': 0, 'system': 0})
            self.assertEqual([row['status'] for row in session.results], ['ok'])
            self.assertLessEqual(session.audio.limit, 10 * BLOCK)


class JobsBoundTests(unittest.TestCase):
    def test_trim_cancels_promoted_early_job_and_preserves_disjoint_gaps(self):
        def piece(origin):
            return Piece('final', origin, np.ones(BLOCK, dtype=np.int16), origin, origin + BLOCK, None)

        queue = Jobs(limit=BLOCK)
        first = piece(0)
        queue.offer('mic', first)
        queue.get()
        candidate = queue.running_early
        queue.put('mic', first)
        queue.put('system', piece(0))
        with self.assertLogs('session', level='WARNING'):
            queue.put('mic', piece(2 * BLOCK))
            queue.put('mic', piece(4 * BLOCK))
        self.assertTrue(candidate.cancelled)
        queue.finish()
        got = []
        while (job := queue.get()) is not None:
            track, item = job
            got.append((track, item.kind, item.speech_start, item.speech_end))
            queue.done()
        self.assertEqual(got, [
            ('mic', 'gap', 0, BLOCK), ('system', 'final', 0, BLOCK),
            ('mic', 'gap', 2 * BLOCK, 3 * BLOCK), ('mic', 'final', 4 * BLOCK, 5 * BLOCK),
        ])

    def test_segmenter_keeps_sample_positions_after_gap(self):
        pieces = []
        segment = Segmenter(TestVAD(), pieces.append)
        segment.push(np.ones(RATE, dtype=np.int16))
        end = 4 * RATE + 17
        segment.skip(end)
        second = np.full(RATE, 2, dtype=np.int16)
        for start in range(0, len(second), BLOCK):
            segment.push(second[start:start + BLOCK])
        segment.push(EMPTY_PCM, final=True)
        finals = [piece for piece in pieces if piece.kind == 'final']
        self.assertEqual(len(finals), 2)
        self.assertEqual((finals[1].origin, finals[1].speech_start, finals[1].speech_end),
                         (end, end, end + RATE))
        np.testing.assert_array_equal(finals[1].samples, second)

    def test_gap_flushes_empty_split_and_later_bounds_start_after_gap(self):
        model = SimpleNamespace(decode=lambda pcm, origin: [] if origin == 0 else
                                [Word('word', origin, origin + len(pcm))])
        with workspace_temp() as folder, patch.object(Session, 'run'):
            session = Session({'recordings': folder}, {}, models=(None, model), early=False)
            session.worker.join()
            for piece in (
                Piece('split', 0, np.ones(BLOCK, dtype=np.int16), 0, BLOCK, None),
                Piece('gap', BLOCK, EMPTY_PCM, BLOCK, 2 * BLOCK, None),
                Piece('final', 2 * BLOCK, np.ones(BLOCK, dtype=np.int16), 0, 3 * BLOCK, 2 * BLOCK),
            ):
                session.jobs.put('mic', piece)
            session.jobs.finish()
            session.decode(model)
            self.assertEqual([row['status'] for row in session.results], ['unrecognized', 'unrecognized', 'ok'])
            self.assertEqual(session.results[0]['empty_chunks'], 1)
            self.assertEqual(session.results[2]['speech_start'], 2 * BLOCK / RATE)

    def test_required_jobs_are_bounded_by_samples_and_report_gap(self):
        def piece(origin):
            return Piece('final', origin, np.ones(BLOCK, dtype=np.int16),
                         origin, origin + BLOCK, None)

        with patch('session.RECOGNITION_BACKLOG_S', 2 * BLOCK / RATE), \
                self.assertLogs('session', level='WARNING') as logs:
            queue = Jobs()
            for index in range(6):
                queue.put('mic', piece(index * BLOCK))
            queue.put('system', piece(0))
            self.assertEqual(queue.required_samples['mic'], 2 * BLOCK)
            self.assertEqual(queue.required_samples['system'], BLOCK)
            self.assertEqual(len(queue.required), 4)
            queue.finish()
            jobs = []
            while (job := queue.get()) is not None:
                jobs.append(job)
                queue.done()
        self.assertEqual(queue.required_samples, {'mic': 0, 'system': 0})
        self.assertEqual([(track, item.kind) for track, item in jobs],
                         [('mic', 'gap'), ('mic', 'final'), ('mic', 'final'), ('system', 'final')])
        gap = jobs[0][1]
        self.assertEqual((gap.speech_start, gap.speech_end), (0, 4 * BLOCK))
        self.assertEqual((jobs[1][1].origin, jobs[2][1].origin), (4 * BLOCK, 5 * BLOCK))
        text = '\n'.join(logs.output)
        self.assertRegex(text, r'пропущено [0-9]+\.[0-9]{3} с')
        self.assertIn('распознавания', text)

    def test_gap_while_words_are_pending_keeps_them_and_marks_span(self):
        model = SimpleNamespace(decode=lambda pcm, origin: [Word('слово', origin, origin + len(pcm))])
        with workspace_temp() as folder, patch.object(Session, 'run'):
            session = Session({'recordings': folder}, {}, models=(None, model), early=False)
            session.worker.join()
            pieces = [
                Piece('split', 0, np.ones(BLOCK, dtype=np.int16), 0, 2 * BLOCK, None),
                Piece('gap', 2 * BLOCK, EMPTY_PCM, 2 * BLOCK, 4 * BLOCK, None),
                Piece('final', 4 * BLOCK, np.ones(BLOCK, dtype=np.int16), 4 * BLOCK, 5 * BLOCK, None),
            ]
            for piece in pieces:
                session.jobs.put('mic', piece)
            session.jobs.finish()
            session.decode(model)
            session.save_text()
            rows = session.results
            self.assertEqual([row['status'] for row in rows], ['ok', 'unrecognized', 'ok'])
            self.assertEqual(rows[0]['text'], 'слово')
            self.assertEqual(rows[0]['speech_start'], 0)
            self.assertEqual(rows[0]['speech_end'], 2 * BLOCK / RATE)
            self.assertEqual((rows[1]['text'], rows[1]['words']), ('', []))
            self.assertEqual(rows[1]['speech_start'], 2 * BLOCK / RATE)
            self.assertEqual(rows[1]['speech_end'], 4 * BLOCK / RATE)
            self.assertIn('не распознано', (session.folder / 'session.txt').read_text(encoding='utf-8'))


class SessionBacklogTests(unittest.TestCase):
    def test_live_backlog_reports_gap_and_wav_keeps_all_frames(self):
        entered, release = threading.Event(), threading.Event()

        class BlockingVAD(TestVAD):
            def probabilities(self, pcm):
                entered.set()
                release.wait(5)
                return super().probabilities(pcm)

        model = SimpleNamespace(decode=lambda pcm, origin: [Word('слово', origin, origin + len(pcm))])
        duration = 10 * BLOCK
        with workspace_temp() as folder, patch('session.RECOGNITION_BACKLOG_S', 2 * BLOCK / RATE), \
                self.assertLogs('session', level='WARNING') as logs:
            session = Session({'recordings': folder},
                              {'mic': lambda _: Signal(1), 'system': lambda _: Signal(0)},
                              duration=duration, models=(BlockingVAD(), model))
            try:
                self.assertTrue(entered.wait(3))
                deadline = time.perf_counter() + 4
                while session.audio.dropped['mic'] < BLOCK and time.perf_counter() < deadline:
                    time.sleep(.01)
                self.assertGreaterEqual(session.audio.dropped['mic'], BLOCK)
                self.assertLessEqual(session.audio.held['mic'], session.audio.limit)
                release.set()
                session.worker.join(6)
                self.assertFalse(session.worker.is_alive())
            finally:
                release.set()
                session.stop()
                session.worker.join(6)
            self.assertEqual(session.errors, 0)
            self.assertEqual(session.audio.held, {'mic': 0, 'system': 0})
            rows = session.results
            gaps = [row for row in rows if row['status'] == 'unrecognized']
            self.assertTrue(gaps)
            self.assertTrue(all(row['text'] == '' and row['words'] == [] for row in gaps))
            self.assertTrue(any(row['speech_end'] > row['speech_start'] for row in gaps))
            self.assertTrue(any(row['status'] == 'ok' and 'слово' in row['text'] for row in rows))
            self.assertIn('не распознано', (session.folder / 'session.txt').read_text(encoding='utf-8'))
            saved = json.loads((session.folder / 'session.json').read_text(encoding='utf-8'))['utterances']
            self.assertTrue(any(row['status'] == 'unrecognized' and row['text'] == '' for row in saved))
            for track, expected in (('mic', 1), ('system', 0)):
                data = wave_data(session.folder / f'{track}.wav')
                self.assertEqual(len(data), duration)
                self.assertTrue(np.all(data == expected))
        text = '\n'.join(logs.output)
        self.assertRegex(text, r'пропущено [0-9]+\.[0-9]{3} с')
        self.assertIn('распознавания', text)
        self.assertNotIn('слово', text)

    def test_diarization_gap_advances_with_silence(self):
        calls = []

        class Engine:
            def push(self, pcm, final=False):
                calls.append((np.array(pcm), final))
                return ()

        with workspace_temp() as folder, patch.object(Session, 'run'), \
                patch('session.RECOGNITION_BACKLOG_S', 2 * BLOCK / RATE), \
                self.assertLogs('session', level='WARNING') as logs:
            session = Session({'recordings': folder}, {}, diar_factory=Engine)
            session.worker.join()
            blocks = [np.full(BLOCK, i + 1, dtype=np.int16) for i in range(5)]
            for block in blocks:
                session.feed_diarization(block)
            session.feed_diarization(None)
            session.diarize()
            self.assertEqual(session.diar_state, 'done')
            self.assertTrue(session.diar_audio.empty())
        self.assertEqual([final for _, final in calls], [False, False, False, True])
        self.assertEqual([len(pcm) for pcm, _ in calls], [3 * BLOCK, BLOCK, BLOCK, 0])
        self.assertTrue(np.all(calls[0][0] == 0))
        np.testing.assert_array_equal(calls[1][0], blocks[3])
        np.testing.assert_array_equal(calls[2][0], blocks[4])
        self.assertIn('диаризации', '\n'.join(logs.output))
        self.assertRegex('\n'.join(logs.output), r'пропущено [0-9]+\.[0-9]{3} с')


if __name__ == '__main__':
    unittest.main()
