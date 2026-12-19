import json
import re
import threading
import time
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import numpy as np

from audio import BLOCK, EMPTY_PCM
from segment import Piece, RATE, Word
from session import BoundedAudio, Gap, Jobs, RECOGNITION_BACKLOG_S, Session
from test_session import Signal, TestVAD, wave_data, workspace_temp


class BoundedAudioTests(unittest.TestCase):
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


class JobsBoundTests(unittest.TestCase):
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
