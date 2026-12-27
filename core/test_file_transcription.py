from concurrent.futures import ThreadPoolExecutor
from contextlib import nullcontext
import json
import os
from pathlib import Path
from queue import SimpleQueue
import subprocess
import sys
import threading
import time
import unittest
from unittest.mock import Mock, patch

import numpy as np
import psutil
import soundfile

from archive import PastSession, describe, drop_sound, erase, list_calls
from diarization import Span
from file_audio import AWAY, identify
from file_jobs import FileJobs, KILLED
from file_process import Worker, Workers
from file_transcription import (DATABASE, Loaded, Numbers, checkpoint, fill_gaps, find_speakers, imported, label, rows_of, serve_files, status, store,
                                transcribe)
from segment import OVERLAP, RATE, Word
from service import CallService, CommandError
from session import load_utterances, recording_lock, write_transcript
from settings import Recordings
from test_service import Mirror
from test_session import workspace_temp
import words


class Speech:
    step = 0.01

    def probabilities(self, samples):
        return np.ones(len(samples) // 160 + 1)


class Words:
    def __init__(self, fail_at=None, interruption=None):
        self.fail_at = fail_at
        self.interruption = interruption
        self.origins = []

    def decode(self, samples, origin):
        self.origins.append(origin)
        if self.fail_at == len(self.origins):
            raise self.interruption
        starts = [at * RATE for at in range(1, 39)]
        # This word is only recognized in the left reading of the first join.
        if not origin:
            starts.append(15 * RATE - OVERLAP + 320)
        return [Word(f'слово{start}', start, start + 300) for start in sorted(starts)
                if origin <= start < origin + len(samples)]


class Speakers:
    def __init__(self):
        self.offset = 0

    def push(self, block, final=False):
        end = self.offset + len(block)
        if len(block):
            yield end, [Span(self.offset, end, 1 + (self.offset >= 20 * RATE))]
        self.offset = end


class Interrupted(BaseException):
    pass


class FileTranscriptionTests(unittest.TestCase):
    def setUp(self):
        self.folder = self.enterContext(workspace_temp())
        self.root = self.folder / 'archive'
        self.path = self.folder / 'Тест.wav'
        # Above the silence peak, or a new file is finished without recognition.
        soundfile.write(self.path, np.full(39 * RATE, 1000, dtype=np.int16), RATE)
        self.settings = dict(diarization_models=True)
        self.events = Mirror()
        self.calls = Recordings(self.root, self.folder / 'settings.json')
        self.call_number = 0

    def service(self, live=None):
        from demo import DemoConnections

        service = CallService(live or Mock(side_effect=AssertionError('live capture')), lambda: {}, self.events,
                              recordings=self.calls, file_settings=lambda: {}, remove=erase,
                              connections=DemoConnections(pace=0.01))
        self.addCleanup(service.close)
        service.snapshot()
        return service

    def work(self, folder, model):
        return transcribe(folder, self.settings, models=lambda _: (Speech(), model), diarizer=lambda _: Speakers())

    def make_import(self):
        from file_transcription import create_import
        folder = self.call_folder(self.root)
        create_import(folder, identify(str(self.path)))
        return folder

    def call_folder(self, root):
        self.call_number += 1
        folder = root / f'20261217-120000-{self.call_number:09d}'
        folder.mkdir(parents=True)
        return folder

    def test_pieces_encoded_ahead_stay_with_their_sound(self):
        """Also after a resume in the middle of speech, and when one early piece fails."""
        class Early(Words):
            def __init__(self, broken=None, **kwargs):
                super().__init__(**kwargs)
                self.broken, self.early, self.plain = broken, 0, 0

            def encode(self, samples):
                self.early += 1
                if self.early == self.broken:
                    raise RuntimeError('NPU')
                return samples.copy()

            def decode(self, samples, origin, encoded=None):
                if encoded is None:
                    self.plain += 1
                elif not np.array_equal(encoded, samples):
                    raise AssertionError('someone else\'s piece')
                return super().decode(samples, origin)

        noise = np.random.default_rng(0).integers(-3000, 3000, 39 * RATE, dtype=np.int16)
        soundfile.write(self.path, noise, RATE)
        reference, early, broken, resumed = (self.make_import() for _ in range(4))
        self.assertEqual(self.work(reference, Words()), 0)
        model = Early()
        self.assertEqual(self.work(early, model), 0)
        self.assertEqual((model.early, model.plain), (3, 0))
        model = Early(broken=2)
        self.assertEqual(self.work(broken, model), 0)
        self.assertEqual(model.plain, 1)
        with self.assertRaises(Interrupted):
            self.work(resumed, Early(fail_at=2, interruption=Interrupted()))
        self.assertGreater(imported(resumed)['done'], 0)
        model = Early()
        self.assertEqual(self.work(resumed, model), 0)
        self.assertEqual((model.early, model.plain), (2, 0))
        expected = load_utterances(reference / 'session.json')
        for folder in (early, broken, resumed):
            self.assertEqual(load_utterances(folder / 'session.json'), expected)

    def test_interruption_restores_split_and_final_diarization(self):
        folder = self.make_import()
        reference = self.make_import()
        before = self.path.read_bytes()
        child = """
import os
from pathlib import Path
import sys
from file_transcription import transcribe
from test_file_transcription import Speech, Words

class BreakOnSecondPiece(Words):
    def decode(self, samples, origin):
        if self.origins:
            os._exit(27)
        return super().decode(samples, origin)

transcribe(Path(sys.argv[1]), {}, models=lambda _: (Speech(), BreakOnSecondPiece()))
"""
        result = subprocess.run([sys.executable, '-B', '-c', child, str(folder)], cwd=Path(__file__).parent, timeout=15)
        self.assertEqual(result.returncode, 27)
        partial = PastSession(folder)
        checkpoint = imported(folder)
        self.assertGreater(checkpoint['done'], 0)
        self.assertEqual(partial.file['state'], 'paused')
        self.assertGreater(len(partial.rows()), 0)
        resumed = Words()
        self.assertEqual(self.work(folder, resumed), 0)
        self.assertNotIn(0, resumed.origins)
        self.assertEqual(self.work(reference, Words()), 0)
        rows = load_utterances(folder / 'session.json')
        self.assertEqual(rows, load_utterances(reference / 'session.json'))
        words = [word['text'] for row in rows for word in row['words']]
        self.assertEqual(len(words), 39)
        self.assertEqual(len(words), len(set(words)))
        self.assertIn(f'слово{15 * RATE - OVERLAP + 320}', words)
        self.assertEqual({row['track'] for row in rows}, {'system'})
        self.assertEqual({row['speaker_id'] for row in rows}, {1, 2})
        self.assertTrue((folder / 'session.txt').is_file())
        self.assertFalse((folder / 'mic.wav').exists())
        self.assertFalse((folder / 'system.wav').exists())
        self.assertEqual(self.path.read_bytes(), before)

    def test_recognition_retries_once_without_losing_speech(self):
        folder = self.make_import()
        reference = self.make_import()
        model = Words(fail_at=1, interruption=ValueError())
        self.assertEqual(self.work(folder, model), 0)
        self.assertEqual(model.origins[:2], [0, 0])
        self.assertEqual(self.work(reference, Words()), 0)
        self.assertEqual(load_utterances(folder / 'session.json'), load_utterances(reference / 'session.json'))

    def test_repeated_model_failure_preserves_the_checkpoint_for_resume(self):
        class Broken(Words):
            def decode(self, samples, origin):
                if origin:
                    self.origins.append(origin)
                    raise ValueError()
                return super().decode(samples, origin)

        folder, reference = self.make_import(), self.make_import()
        model = Broken()
        self.assertEqual(self.work(folder, model), 1)
        self.assertEqual(len(model.origins), 3)
        self.assertEqual(model.origins[-2], model.origins[-1])
        saved = imported(folder)
        self.assertEqual(saved['error']['code'], 'processing')
        self.assertEqual(saved['stage'], 'speech')
        self.assertGreater(saved['done'], 0)
        self.assertFalse((folder / 'session.json').exists())
        self.assertEqual(PastSession(folder).file['state'], 'failed')
        resumed = Words()
        self.assertEqual(self.work(folder, resumed), 0)
        self.assertEqual(resumed.origins[0], model.origins[-1])
        self.assertEqual(self.work(reference, Words()), 0)
        self.assertEqual(load_utterances(folder / 'session.json'), load_utterances(reference / 'session.json'))

    def test_empty_model_output_stays_visible_as_unrecognized_speech(self):
        folder = self.make_import()
        model = Mock()
        model.decode.return_value = []
        self.assertEqual(self.work(folder, model), 0)
        self.assertTrue(any(row['status'] == 'unrecognized' and row['empty_chunks']
                            for row in load_utterances(folder / 'session.json')))

    def test_shifted_word_at_left_edge_of_overlap_survives_without_duplication(self):
        left = Word('стык', round(13.60 * RATE), round(13.68 * RATE))
        right = Word(left.text, round(13.74 * RATE), round(13.82 * RATE))

        class Shifted(Words):
            def decode(self, samples, origin):
                words = super().decode(samples, origin)
                edge = {0: left, 15 * RATE - 2 * OVERLAP: right}.get(origin)
                return sorted(words + ([edge] if edge else []), key=lambda word: word.start)

        for mode in ('continuous', 'resumed', 'old_checkpoint'):
            with self.subTest(mode=mode):
                folder = self.make_import()
                if mode != 'continuous':
                    old_cut = patch('file_transcription.SHIFT', 0) if mode == 'old_checkpoint' else nullcontext()
                    with old_cut, self.assertRaises(Interrupted):
                        self.work(folder, Shifted(fail_at=2, interruption=Interrupted()))
                    if mode == 'resumed':
                        self.assertIn([left.text, left.start, left.end], imported(folder)['pending'])
                self.assertEqual(self.work(folder, Shifted()), 0)
                words = [word for row in load_utterances(folder / 'session.json') for word in row['words']
                         if word['text'] == left.text]
                self.assertEqual(words, [dict(text=left.text, start=left.start / RATE, end=left.end / RATE)])

    def test_archive_relink_and_mark_me_without_a_mic_track(self):
        service = self.service()
        folder = self.make_import()
        self.assertEqual(self.work(folder, Words()), 0)
        metadata = self.path.stat()
        moved = self.path.rename(self.folder / 'Перенесён.wav')
        self.assertTrue(service.command('list_calls', {}))
        source = self.events.state['calls'][0]['file']['source']
        self.assertEqual(source['error']['code'], 'missing')
        self.assertEqual((source['size'], source['mtime_ns']), (metadata.st_size, metadata.st_mtime_ns))
        self.assertTrue(service.command('open_call', dict(call=folder.name)))
        self.assertIsNone(self.events.state['session']['file']['source']['path'])
        other = self.folder / 'Другой.wav'
        other.touch()
        os.utime(other, ns=(metadata.st_atime_ns, metadata.st_mtime_ns))
        with self.assertRaises(CommandError) as error:
            service.command('relink_file', dict(call=folder.name, path=str(other)))
        self.assertEqual(error.exception.code, 'different_file')
        self.assertTrue(service.command('relink_file', dict(call=folder.name, path=str(moved))))
        source = self.events.state['session']['file']['source']
        self.assertEqual((source['path'], source['size'], source['mtime_ns']), (str(moved), metadata.st_size, metadata.st_mtime_ns))
        self.assertEqual(self.events.state['file_linked']['file']['source'], source)
        self.assertTrue(service.command('mark_file_me', dict(speaker=1)))
        self.assertTrue(any(p['speaker_id'] == 0 and p['speaker'] == 'Я' and p['track'] == 'system'
                            for _, parts in PastSession(folder).rows() for p in parts))
        self.assertTrue(service.command('undo_speaker', {}))
        self.assertNotIn('Я', self.events.labels())
        self.assertTrue(service.command('mark_file_me', dict(speaker=1)))
        self.assertFalse(drop_sound(folder, erase))
        self.assertTrue(service.command('delete_call', dict(call=folder.name)))
        self.assertTrue(moved.is_file())
        self.assertEqual(list_calls(self.root), [])

    def test_cloud_database_is_described_as_an_import_without_reading_it(self):
        folder = self.make_import()
        database = Mock(st_size=123, st_file_attributes=AWAY)
        with patch('archive.files', return_value={DATABASE: database}), patch('archive.file_details') as details:
            row = describe(folder)
        details.assert_not_called()
        self.assertTrue(row['from_file'])
        self.assertTrue(row['away'])
        self.assertNotIn('file', row)

    def test_completed_file_uses_the_normal_minutes_commands(self):
        service = self.service()
        folder = self.make_import()
        self.assertEqual(self.work(folder, Words()), 0)
        service.command('open_call', dict(call=folder.name))
        service.command('mark_file_me', dict(speaker=1))
        self.assertTrue(service.command('start_minutes', dict(provider='ollama', earlier=True)))
        self.assertTrue(self.events.wait(lambda m: (m.state['session']['minutes'] or {}).get('complete')))
        service.keeper.save()
        self.assertTrue((folder / 'minutes.json').is_file())
        self.assertTrue(self.events.state['session']['minutes_items'])

    def test_rejects_audio_in_a_managed_call_folder(self):
        service = self.service()
        folder = self.call_folder(self.root)
        internal = self.path.rename(folder / 'system.wav')
        with self.assertRaises(CommandError) as error:
            service.command('import_file', dict(path=str(internal)))
        self.assertEqual(error.exception.code, 'managed_file')

    def test_import_and_relink_reject_sources_in_an_old_archive(self):
        service = self.service()
        imported_call = self.make_import()
        for marker in ('session.json', 'mic.wav', 'file-import.sqlite3'):
            with self.subTest(marker=marker):
                old_call = self.call_folder(self.folder / 'old archive')
                (old_call / marker).touch()
                nested = old_call / 'media'
                nested.mkdir()
                internal = nested / self.path.name
                internal.write_bytes(self.path.read_bytes())
                stamp = self.path.stat().st_mtime_ns
                os.utime(internal, ns=(stamp, stamp))
                for command, args in (('import_file', {}), ('relink_file', {'call': imported_call.name})):
                    with self.assertRaises(CommandError) as error:
                        service.command(command, dict(path=str(internal), **args))
                    self.assertEqual(error.exception.code, 'managed_file')
        self.assertEqual(imported(imported_call)['source']['path'], str(self.path))

    def test_timestamp_like_folder_without_call_files_is_allowed(self):
        service = self.service()
        folder = self.call_folder(self.root)
        ordinary = self.path.rename(folder / 'ordinary.wav')
        self.assertTrue(service.command('import_file', dict(path=str(ordinary))))

    def test_live_start_terminates_file_before_opening_live_session_and_queues_it(self):
        from demo import DEVICES, DemoSession

        process = Mock()
        process.poll.return_value = None
        process.kill.side_effect = lambda: setattr(process.poll, 'return_value', KILLED)

        def live(_):
            process.kill.assert_called_once()
            process.wait.assert_called_once()
            return DemoSession(self.root, pace=0.1)

        service = self.service(live)
        service.list_devices = lambda: DEVICES
        service.refresh_devices()
        launched = threading.Event()
        process.send.side_effect = launched.set

        def launch_file(*_):
            return process

        start = Mock(side_effect=launch_file)
        service.file_jobs.start = start
        self.assertTrue(service.command('import_file', dict(path=str(self.path))))
        self.assertTrue(launched.wait(5))
        self.assertEqual(self.events.state['file_job']['name'], self.path.name)
        job = self.events.state['file_job']['call']
        self.assertTrue(service.command('start', dict(mic='1')))
        self.assertTrue(self.events.wait(lambda m: m.state['file_job']['state'] == 'waiting'))
        self.assertTrue(service.command('pause_file', dict(call=job)))
        self.assertEqual(self.events.state['file_job']['state'], 'paused')
        self.assertTrue(service.command('resume_file', dict(call=job)))
        self.assertEqual(start.call_count, 1)
        self.assertEqual(self.events.state['file_job']['state'], 'waiting')
        service.stop()
        self.assertTrue(self.events.wait(lambda m: m.state['file_job']['state'] == 'running'))
        self.assertEqual(start.call_count, 2)

    def test_live_start_does_not_wait_for_import_checkpoint_read(self):
        from demo import DEVICES, DemoSession

        entered, release = threading.Event(), threading.Event()

        def read_checkpoint(folder):
            if threading.current_thread() is service.file_jobs.thread:
                entered.set()
                release.wait(5)
            return imported(folder)

        service = self.service(lambda _: DemoSession(self.root, pace=0.1))
        service.list_devices = lambda: DEVICES
        service.refresh_devices()
        service.file_jobs.start = Mock()
        with patch('file_jobs.imported', side_effect=read_checkpoint), ThreadPoolExecutor() as pool:
            try:
                self.assertTrue(service.command('import_file', dict(path=str(self.path))))
                self.assertTrue(entered.wait(5))
                self.assertTrue(pool.submit(service.command, 'start', dict(mic='1')).result(timeout=1))
                service.file_jobs.start.assert_not_called()
            finally:
                release.set()

    def test_live_start_interrupts_a_worker_whose_stdin_write_is_blocked(self):
        from demo import DEVICES, DemoSession

        sending, release, killed = (threading.Event() for _ in range(3))
        process = Mock(poll=lambda: None)

        def send():
            sending.set()
            release.wait(5)

        process.send.side_effect = send
        process.kill.side_effect = killed.set
        service = self.service(lambda _: DemoSession(self.root, pace=0.1))
        service.list_devices = lambda: DEVICES
        service.refresh_devices()
        service.file_jobs.start = Mock(return_value=process)
        with ThreadPoolExecutor() as pool:
            try:
                self.assertTrue(service.command('import_file', dict(path=str(self.path))))
                self.assertTrue(sending.wait(5))
                self.assertTrue(pool.submit(service.command, 'start', dict(mic='1')).result(timeout=1))
                self.assertTrue(killed.wait(1))
            finally:
                release.set()

    def test_live_start_continues_when_the_file_process_has_not_exited(self):
        from demo import DEVICES, DemoSession

        process = Mock()
        stopping, allow_exit, sent, restarted = (threading.Event() for _ in range(4))
        process.poll.side_effect = lambda: KILLED if allow_exit.is_set() else None
        process.send.side_effect = sent.set

        def wait(**_):
            stopping.set()
            allow_exit.wait(5)

        process.wait.side_effect = wait
        service = self.service(lambda _: DemoSession(self.root, pace=0.1))
        service.list_devices = lambda: DEVICES
        service.refresh_devices()
        successor = Mock(poll=lambda: None)
        successor.send.side_effect = restarted.set
        service.file_jobs.start = Mock(side_effect=[process, successor])
        try:
            self.assertTrue(service.command('import_file', dict(path=str(self.path))))
            self.assertTrue(sent.wait(5))
            started = threading.Event()
            with ThreadPoolExecutor() as pool:
                try:
                    task = pool.submit(service.command, 'start', dict(mic='1'))
                    self.assertTrue(stopping.wait(1))
                    self.assertTrue(task.result(timeout=1))
                    started.set()
                finally:
                    if not started.is_set():
                        allow_exit.set()
            service.stop()
            self.assertTrue(self.events.wait(lambda m: m.state['session']['phase'] == 'done'))
            for _ in range(2):
                self.assertIsNone(process.poll())
                self.assertEqual(service.file_jobs.start.call_count, 1)
                time.sleep(0.25)
        finally:
            allow_exit.set()
        self.assertTrue(restarted.wait(5))
        self.assertEqual(service.file_jobs.start.call_count, 2)

    def test_paused_import_is_discoverable_after_a_new_service_starts(self):
        folder = self.make_import()
        with self.assertRaises(Interrupted):
            self.work(folder, Words(fail_at=2, interruption=Interrupted()))
        service = self.service()
        service.file_jobs.start = Mock(return_value=Mock(poll=lambda: None))
        self.assertTrue(service.command('list_calls', {}))
        item = self.events.state['calls'][0]
        self.assertEqual(item['id'], folder.name)
        self.assertEqual(item['file']['state'], 'paused')
        self.assertTrue(service.command('open_call', dict(call=folder.name)))
        self.assertTrue(self.events.state['session']['utterances'])
        self.assertTrue(service.command('resume_file', dict(call=folder.name)))
        self.assertEqual(self.events.state['session']['id'], folder.name)
        self.assertTrue(self.events.state['session']['read_only'])
        self.assertTrue(service.command('pause_file', dict(call=folder.name)))

    def test_open_paused_file_is_read_again_only_when_it_has_changed(self):
        folder = self.make_import()
        with self.assertRaises(Interrupted):
            self.work(folder, Words(fail_at=2, interruption=Interrupted()))
        service, jobs = self.manual_queue()
        self.assertTrue(service.command('open_call', dict(call=folder.name)))
        jobs.tick()
        with patch('service.PastSession', wraps=PastSession) as read:
            for _ in range(5):
                jobs.tick()
            read.assert_not_called()
            os.utime(folder / DATABASE, (1, 1))  # Another copy of the program has worked on it.
            jobs.tick()
            jobs.tick()
            read.assert_called_once()

    def test_subprocess_failure_is_reported_without_models(self):
        service = self.service()
        self.assertTrue(service.command('import_file', dict(path=str(self.path))))
        self.assertTrue(self.events.wait(lambda m: m.state['file_job']['state'] == 'failed'))
        self.assertEqual(self.events.state['file_job']['error']['code'], 'processing')
        folder = self.root / self.events.state['file_job']['call']
        data = imported(folder)
        self.assertEqual(data['error']['code'], 'processing')
        self.assertEqual(data['total'], 39)
        self.assertTrue(self.path.is_file())

    def manual_queue(self):
        service = self.service()
        jobs = service.file_jobs
        jobs.closed.set()
        jobs.thread.join(5)
        jobs.closed.clear()
        # These tests drive recognition ticks directly, with media preparation already complete.
        jobs.before_start = lambda folder: service.media_jobs.defer() or True
        return service, jobs

    def batch_paths(self):
        paths = [self.folder / f'Часть {number}.wav' for number in (10, 2, 1)]
        for path in paths:
            path.write_bytes(self.path.read_bytes())
        return paths

    def test_batch_is_sorted_and_failure_does_not_stop_next_file(self):
        service, jobs = self.manual_queue()
        launched = []
        def start(folder, _):
            launched.append(folder.name)
            if len(launched) == 2:
                raise OSError('invented failure')
            return Mock(send=lambda: self.work(folder, Words()), poll=lambda: 0)
        jobs.start = start
        result = service.command('import_files', dict(paths=list(map(str, self.batch_paths()))))
        self.assertTrue(result['changed'])
        expected = [item['call'] for item in result['files']]
        self.assertEqual([Path(item['path']).stem for item in result['files']], ['Часть 1', 'Часть 2', 'Часть 10'])
        for _ in range(6):
            jobs.tick()
        self.assertEqual(launched, expected)
        self.assertEqual([job['state'] for job in service.state['file_jobs']], ['done', 'failed', 'done'])
        service.command('list_calls', {})
        self.assertEqual({row['id']: row['file']['state'] for row in self.events.state['calls']},
                         dict(zip(expected, ('done', 'failed', 'done'))))
        service.snapshot()
        self.assertEqual(len(self.events.state['file_jobs']), 3)

    def test_queued_file_pause_relink_resume_and_delete_are_independent(self):
        service, jobs = self.manual_queue()
        items = service.import_files(list(map(str, self.batch_paths())))['files']
        first, second, third = [item['call'] for item in items]
        self.assertTrue(service.pause_file(second))
        self.assertEqual(jobs.pending, [self.root / third])
        self.assertEqual(service.state['file_job']['call'], first)
        moved = Path(items[1]['path']).rename(self.folder / 'Переехал.wav')
        self.assertTrue(service.relink_file(second, str(moved)))
        self.assertTrue(service.resume_file(second))
        self.assertEqual(jobs.pending, [self.root / third, self.root / second])
        self.assertFalse(service.resume_file(second))
        self.assertTrue(service.pause_file(third))
        service.delete_call(third)
        self.assertNotIn(third, [job['call'] for job in service.state['file_jobs']])

    def test_live_call_holds_entire_queue_then_resumes_in_order(self):
        service, jobs = self.manual_queue()
        jobs.start = Mock(return_value=Mock(poll=lambda: None))
        items = service.import_files(list(map(str, self.batch_paths())))['files']
        with jobs.live_start():
            for _ in range(3):
                jobs.tick()
        jobs.start.assert_not_called()
        self.assertEqual(len(jobs.pending), 2)
        jobs.live = False
        jobs.tick()
        self.assertEqual(jobs.start.call_args.args[0].name, items[0]['call'])

    def test_duplicate_matches_path_size_and_time_and_survives_restart(self):
        service, jobs = self.manual_queue()
        first = service.import_file(str(self.path))['call']
        self.assertEqual(service.import_file(str(self.path)), dict(changed=False, same=first))
        jobs.pause(self.root / first)
        other = self.service()
        self.assertEqual(other.import_file(str(self.path)), dict(changed=False, same=first))
        stamp = self.path.stat().st_mtime_ns
        os.utime(self.path, ns=(stamp, stamp + 1000000000))
        self.assertNotEqual(service.import_file(str(self.path))['call'], first)
        self.assertEqual(len(list_calls(self.root)), 2)

    def test_batch_reports_bad_source_and_duplicate_without_losing_valid_files(self):
        service, jobs = self.manual_queue()
        first = service.import_file(str(self.path))['call']
        bad = self.folder / 'bad.mp4'
        bad.write_bytes(b'not a video')
        result = service.import_files([str(bad), str(self.path), str(self.folder / 'missing.wav')])
        self.assertFalse(result['changed'])
        self.assertEqual({item.get('same') for item in result['files']} - {None}, {first})
        self.assertEqual({item['error']['code'] for item in result['files'] if 'error' in item}, {'codec', 'missing'})
        self.assertEqual(len(list_calls(self.root)), 1)

    def test_title_and_mark_are_persisted_and_do_not_change_media_kind(self):
        service, jobs = self.manual_queue()
        with patch('file_jobs.media_kind', return_value='video'):
            call = service.import_file(str(self.path))['call']
        service.pause_file(call)
        service.open_call(call)
        self.assertEqual(self.events.state['session']['title'], self.path.stem)
        self.assertTrue(service.rename_call(call, ' Новое название '))
        self.assertTrue(service.mark_call(call, True))
        self.assertFalse(service.mark_call(call, True))
        self.assertEqual(self.events.state['session']['kind'], 'video')
        other = self.service()
        other.open_call(call)
        self.assertEqual(other.state['session']['title'], 'Новое название')
        self.assertTrue(other.state['session']['marked'])
        other.list_calls()
        row = self.events.state['calls'][0]
        self.assertEqual((row['title'], row['kind'], row['marked']), ('Новое название', 'video', True))
        self.assertTrue(other.mark_call(call, False))

    def test_old_import_metadata_defaults_and_invalid_commands(self):
        service = self.service()
        folder = self.make_import()
        service.open_call(folder.name)
        self.assertEqual({key: service.state['session'][key] for key in ('title', 'kind', 'marked')},
                         dict(title=self.path.stem, kind='audio', marked=False))
        for command, args in [('rename_call', dict(call=folder.name, title=' ')),
                              ('mark_call', dict(call=folder.name, marked=1)),
                              ('import_files', dict(paths='wrong'))]:
            with self.assertRaises(CommandError) as error:
                service.command(command, args)
            self.assertEqual(error.exception.code, 'bad_arguments')

    def test_old_video_import_is_known_by_extension(self):
        from recording_info import read_info
        self.path = self.path.rename(self.folder / 'Лекция.mp4')
        self.assertEqual(read_info(self.make_import())['kind'], 'video')

    def test_video_kind_uses_tracks_instead_of_extension(self):
        import av

        service, jobs = self.manual_queue()
        disguised = self.path.rename(self.folder / 'Звук.mp4')
        audio = service.import_file(str(disguised))['call']
        self.assertEqual(describe(self.root / audio)['kind'], 'audio')
        video = self.folder / 'Видео.mkv'
        with av.open(str(video), mode='w') as container:
            stream = container.add_stream('ffv1', rate=1)
            stream.codec_context.width = stream.codec_context.height = 16
            stream.codec_context.pix_fmt = 'yuv420p'
            frame = av.VideoFrame.from_ndarray(np.zeros((16, 16, 3), dtype=np.uint8), format='rgb24')
            for packet in stream.encode(frame):
                container.mux(packet)
            for packet in stream.encode():
                container.mux(packet)
        call = service.import_file(str(video))['call']
        self.assertEqual(describe(self.root / call)['kind'], 'video')

    def test_interrupted_current_file_keeps_place_before_other_files(self):
        service, jobs = self.manual_queue()
        process = Mock()
        process.poll.return_value = None
        process.kill.side_effect = lambda: setattr(process.poll, 'return_value', KILLED)
        jobs.start = Mock(side_effect=[process, Mock(poll=lambda: None)])
        items = service.import_files(list(map(str, self.batch_paths())))['files']
        jobs.tick()
        with jobs.live_start():
            jobs.tick()
        self.assertEqual(jobs.last['state'], 'waiting')
        self.assertEqual(jobs.folder.name, items[0]['call'])
        self.assertEqual(len(jobs.pending), 2)
        interrupted = [item for item in self.events.work_updates
                       if item['job'] == 'text' and item['call'] == items[0]['call'] and item['state'] == 'skipped']
        self.assertEqual([item['reason'] for item in interrupted], ['busy'])
        jobs.live = False
        jobs.tick()
        self.assertEqual([entry.args[0].name for entry in jobs.start.call_args_list], [items[0]['call']] * 2)
        restarted = [item for item in self.events.work_updates
                     if item['job'] == 'text' and item['call'] == items[0]['call'] and item['state'] == 'working']
        self.assertEqual([item['seq'] for item in restarted], [2, 2])

    def test_corrupt_checkpoint_does_not_block_queue_or_new_imports(self):
        service, jobs = self.manual_queue()
        items = service.import_files(list(map(str, self.batch_paths())))['files']
        (self.root / items[0]['call'] / DATABASE).write_bytes(b'broken database')
        jobs.start = Mock(return_value=Mock(poll=lambda: None))
        jobs.tick()
        self.assertEqual(jobs.last['state'], 'failed')
        jobs.tick()
        self.assertEqual(jobs.folder.name, items[1]['call'])
        self.assertTrue(service.import_file(str(self.path))['changed'])

    def test_import_reply_keeps_changed_boolean_and_exposes_call_and_same(self):
        from channel import serve
        import json

        service, jobs = self.manual_queue()
        messages = []
        service.list_devices = lambda: dict(mic=[], system=[])
        serve(service, messages.append, [json.dumps(dict(id=number, command='import_file', args=dict(path=str(self.path))))
                                        for number in (1, 2)])
        first, second = [message for message in messages if message['type'] == 'reply']
        self.assertIs(first['changed'], True)
        self.assertIs(second['changed'], False)
        self.assertEqual(first['call'], second['same'])

    def test_native_worker_exit_is_saved_and_visible_in_the_archive(self):
        folder = self.make_import()
        with self.assertRaises(Interrupted):
            self.work(folder, Words(fail_at=2, interruption=Interrupted()))
        before = imported(folder)
        service = self.service()
        service.file_jobs.start = Mock(return_value=Mock(poll=lambda: 27))
        self.assertTrue(service.command('resume_file', dict(call=folder.name)))
        self.assertTrue(self.events.wait(lambda m: m.state['file_job']['state'] == 'failed'))
        after = imported(folder)
        self.assertEqual(after['error'], self.events.state['file_job']['error'])
        self.assertIn('27', after['error']['message'])
        self.assertEqual({**after, 'error': None}, before)
        text_work = [item for item in self.events.work_updates if item['job'] == 'text' and item['call'] == folder.name]
        self.assertEqual((text_work[-1]['state'], text_work[-1]['reason']), ('failed', 'error'))
        self.assertTrue(service.command('list_calls', {}))
        self.assertEqual(self.events.state['calls'][0]['file']['state'], 'failed')
        self.assertEqual(self.events.state['calls'][0]['file']['error'], after['error'])

    def test_open_call_rejects_an_import_locked_by_another_worker(self):
        folder = self.make_import()
        service = self.service()
        with recording_lock(folder) as free:
            self.assertTrue(free)
            with self.assertRaises(CommandError) as error:
                service.command('open_call', dict(call=folder.name))
            self.assertEqual(error.exception.code, 'busy')
        self.assertTrue(service.command('open_call', dict(call=folder.name)))

    def test_running_file_streams_rows_once_and_becomes_editable_when_done(self):
        service, jobs = self.manual_queue()
        folder = self.make_import()
        jobs.start = Mock(return_value=Mock(poll=lambda: None))
        jobs.enqueue(folder, imported(folder))
        jobs.tick()
        with recording_lock(folder):
            self.assertTrue(service.open_call(folder.name))
            self.assertTrue(self.events.state['session']['read_only'])
            self.assertEqual(self.events.state['session']['file']['state'], 'running')
            with self.assertRaises(Interrupted):
                # The worker already owns the recording lock.
                with patch('file_transcription.recording_lock', return_value=nullcontext(True)):
                    self.work(folder, Words(fail_at=2, interruption=Interrupted()))
            with patch.object(service, 'send', wraps=service.send) as send:
                jobs.tick()
                utterances = [call.kwargs['utterance'] for call in send.call_args_list
                              if call.kwargs.get('type') == 'utterance']
                self.assertTrue(utterances)
                send.reset_mock()
                jobs.tick()
                self.assertFalse(any(call.kwargs.get('type') == 'utterance' for call in send.call_args_list))
            for command, args in [('rename_speaker', dict(speaker=1, name='Марта')),
                                  ('merge_speakers', dict(speaker=1, into=2)),
                                  ('assign_speaker', dict(utterance=0, offset=0, new=True)),
                                  ('mark_file_me', dict(speaker=1)), ('undo_speaker', {})]:
                with self.subTest(command=command), self.assertRaises(CommandError) as error:
                    service.command(command, args)
                self.assertEqual(error.exception.code, 'busy')
                self.assertIn('только для чтения', str(error.exception))
        self.assertEqual(self.work(folder, Words()), 0)
        jobs.process.poll.return_value = 0
        jobs.tick()
        shown = self.events.state['session']
        self.assertFalse(shown['read_only'])
        self.assertEqual(shown['file']['stage'], 'done')
        self.assertEqual(shown['utterances'], service.utterances)
        self.assertEqual(len(shown['utterances']), len(PastSession(folder).rows()))
        self.assertEqual({part['speaker'] for item in shown['utterances'].values() for part in item['parts']}, {1, 2})
        self.assertTrue(service.rename_speaker(1, 'Марта'))

    def test_slow_partial_read_does_not_delay_or_replace_live_call(self):
        from demo import DEVICES, DemoSession

        service, jobs = self.manual_queue()
        folder = self.make_import()
        service.open_call(folder.name)
        service.open_session = lambda _: DemoSession(self.root, pace=0.1)
        service.list_devices = lambda: DEVICES
        service.refresh_devices()
        entered, release = threading.Event(), threading.Event()

        def delayed(folder):
            entered.set()
            release.wait(5)
            return PastSession(folder)

        with patch('service.PastSession', side_effect=delayed), ThreadPoolExecutor() as pool:
            task = pool.submit(jobs.tick)
            try:
                self.assertTrue(entered.wait(5))
                self.assertTrue(pool.submit(service.command, 'start', dict(mic='1')).result(timeout=1))
                live = service.session
            finally:
                release.set()
            task.result(timeout=5)
        self.assertIs(service.session, live)
        self.assertFalse(self.events.state['session']['past'])

    def test_partial_text_survives_pause_failure_and_resume_without_closing(self):
        for failed in (False, True):
            with self.subTest(failed=failed):
                service, jobs = self.manual_queue()
                folder = self.make_import()
                with self.assertRaises(Interrupted):
                    self.work(folder, Words(fail_at=2, interruption=Interrupted()))
                process = Mock()
                process.poll.return_value = None
                process.kill.side_effect = lambda: setattr(process.poll, 'return_value', KILLED)
                jobs.start = Mock(return_value=process)
                jobs.enqueue(folder, imported(folder))
                jobs.tick()
                service.open_call(folder.name)
                before = dict(service.utterances)
                if failed:
                    process.poll.return_value = 27
                else:
                    service.pause_file(folder.name)
                    process.poll.return_value = KILLED
                jobs.tick()
                self.assertEqual(self.events.state['session']['file']['state'], 'failed' if failed else 'paused')
                self.assertEqual(service.utterances, before)
                self.assertTrue(service.utterances)
                self.assertTrue(service.resume_file(folder.name))
                self.assertEqual(service.utterances, before)
                self.assertTrue(self.events.state['session']['read_only'])

    def test_models_report_their_stages_while_loading_only(self):
        import file_transcription

        folder = self.make_import()
        seen = []

        def models(_):
            for name in ('speech', 'text'):
                file_transcription.report(name, 'loading', 0, 0)
                seen.append(status(imported(folder))['stages'])
                file_transcription.report(name, 'ready')
            file_transcription.report('text', 'loading', 2, 5)  # Inside the throttle: not written yet, the state is kept.
            return Speech(), Words()

        self.assertEqual(transcribe(folder, self.settings, models=models, diarizer=lambda _: Speakers()), 0)
        self.assertEqual(seen[0], [dict(id='speech', state='loading', done=0, total=0), dict(id='text', state='waiting', done=0, total=0)])
        self.assertEqual(seen[1][0]['state'], 'ready')
        self.assertEqual(seen[1][1]['state'], 'loading')
        self.assertIsNone(status(imported(folder))['stages'])
        self.assertNotIn('stages', imported(folder))
        file_transcription.report('speech', 'loading')  # Nobody listens: nothing happens.

    def test_loaded_models_do_not_publish_loading_stages(self):
        first, second = self.make_import(), self.make_import()
        loaded = Loaded(lambda _: (Speech(), Words()))
        self.assertEqual(transcribe(first, self.settings, models=loaded.models, speech_only=True), 0)
        data = imported(second)
        data['stages'] = [dict(id='speech', state='loading', done=1, total=2)]
        with store(second) as db:
            checkpoint(db, data)
        seen = []

        def capture(db, state, rows=()):
            seen.append('stages' in state)
            checkpoint(db, state, rows)

        with patch('file_transcription.checkpoint', side_effect=capture):
            self.assertEqual(transcribe(second, self.settings, models=loaded.models, speech_only=True), 0)
        self.assertTrue(seen)
        self.assertFalse(any(seen))

    def test_file_queue_reports_model_stages_from_first_cold_running_only(self):
        _, jobs = self.manual_queue()
        jobs.start = Workers(spawn=FakeWorker)
        reports = Mock()
        jobs.report = reports
        first, second = self.make_import(), self.make_import()
        jobs.enqueue(first, imported(first))
        expected = [dict(id=name, state='waiting', done=0, total=0) for name in ('speech', 'text')]
        self.assertEqual(reports.call_args.args[0]['stages'], expected)
        jobs.tick()
        jobs.tick()  # The worker has not written its first checkpoint yet.
        self.assertEqual(jobs.last['stages'], expected)
        data = imported(first)
        progress = [dict(expected[0], state='loading', done=1, total=2), expected[1]]
        data['stages'] = progress
        with store(first) as db:
            checkpoint(db, data)
        jobs.tick()
        self.assertEqual(jobs.last['stages'], progress)
        self.set_stage(first, 'speech')
        jobs.tick()
        self.assertIsNone(jobs.last['stages'])
        self.complete(first, jobs.process)
        jobs.tick()

        reports.reset_mock()
        data = imported(second)
        data['stages'] = expected
        with store(second) as db:
            checkpoint(db, data)
        jobs.enqueue(second, imported(second))
        jobs.tick()
        jobs.tick()
        self.assertEqual(jobs.start.started, 1)
        self.complete(second, jobs.process)
        jobs.tick()
        self.assertTrue(reports.call_args_list)
        self.assertTrue(all(call.args[0]['stages'] is None for call in reports.call_args_list))

    def test_loading_speech_speakers_and_progress_are_durable_and_ordered(self):
        folder = self.make_import()
        seen = []

        def capture(stage):
            state = imported(folder)
            self.assertEqual(state['stage'], stage)
            seen.append(status(state))

        class CheckedWords(Words):
            def decode(inner, samples, origin):
                capture('speech')
                return super().decode(samples, origin)

        def models(_):
            capture('loading')
            return Speech(), CheckedWords()

        def diarizer(_):
            capture('speakers')
            return Speakers()

        self.assertEqual(transcribe(folder, self.settings, models=models, diarizer=diarizer, second_pass=True), 0)
        self.assertEqual(list(dict.fromkeys(item['stage'] for item in seen)), ['loading', 'speech', 'speakers'])
        for item in seen:
            if item['stage'] == 'speech':
                self.assertIsNotNone(item['progress'])
            else:
                self.assertIsNone(item['progress'])
        self.assertIsNone(status(imported(folder))['progress'])

    def test_progress_requires_known_positive_duration_and_speech_stage(self):
        state = dict(done=10 * RATE, total=None, stage='speech', error=None)
        for duration in (None, 0):
            self.assertIsNone(status({**state, 'total': duration})['progress'])
        self.assertEqual(status({**state, 'total': 40})['progress'], 25)
        self.assertEqual(status({**state, 'total': 5})['progress'], 100)
        for stage in ('loading', 'speakers', 'done'):
            self.assertIsNone(status({**state, 'total': 40, 'stage': stage})['progress'])
        voices = {**state, 'total': 40, 'stage': 'speakers', 'voices': 4 * RATE}
        self.assertEqual(status(voices)['progress'], 10)
        self.assertIsNone(status({**voices, 'stage': 'done'})['progress'])

    def test_voices_report_their_own_progress_and_start_over(self):
        folder = self.make_import()
        seen = []

        class Watched(Speakers):
            def push(inner, pcm, final=False):
                for item in super().push(pcm, final):
                    yield item
                    seen.append(status(imported(folder))['progress'])

        def diarizer(_):
            self.assertIsNone(status(imported(folder))['progress'])
            return Watched()

        with patch('file_transcription.VOICES_REPORT_S', 0):
            self.assertEqual(transcribe(folder, self.settings, models=lambda _: (Speech(), Words()), diarizer=diarizer, second_pass=True), 0)
        self.assertTrue(seen)
        self.assertEqual(seen, sorted(seen))
        self.assertGreater(seen[-1], 0)
        self.assertNotIn('voices', imported(folder))

        self.set_stage(folder, 'speakers')
        with store(folder) as db:
            checkpoint(db, {**imported(folder), 'voices': RATE})
        self.assertIsNotNone(status(imported(folder))['progress'])
        self.assertEqual(transcribe(folder, self.settings, diarizer=diarizer), 0)

    def test_find_speakers_preserves_rows_and_revises_stream(self):
        folder = self.make_import()
        self.assertEqual(self.work(folder, Words()), 0)
        rows = load_utterances(folder / 'session.json')
        rows[0]['speaker_manual'] = True
        rows[0]['speaker_id'] = 0
        rows[0]['speaker'] = 'Manual'
        rows[-1]['words'] = []  # Imported VD rows have no word timings.
        write_transcript(folder, rows)
        pieces = []

        class Revised(Speakers):
            def recluster(self):
                return [Span(0, 39 * RATE, 7)]

        loaded = Loaded()
        loaded.models = Mock(side_effect=AssertionError('speech recognition'))
        loaded.diarizer = lambda _: Revised()
        replies = []
        serve_files([json.dumps(dict(id=1, folder=str(folder), settings={}, find_speakers=True))],
                    replies.append, loaded=loaded)
        self.assertEqual(replies[-1], dict(id=1, code=0))
        pieces = [reply['work'] for reply in replies[:-1]]
        loaded.models.assert_not_called()
        result = load_utterances(folder / 'session.json')
        self.assertEqual(result[0], rows[0])
        fields = ('text', 'words', 'start', 'end', 'speech_start', 'speech_end', 'utterance_id')
        self.assertEqual([[row[key] for key in fields] for row in result],
                         [[row[key] for key in fields] for row in rows])
        self.assertTrue(any(piece.get('speakers') for piece in pieces[:-1]))
        self.assertEqual(pieces[-1]['revise']['speakers'][0]['sign'], 'manual')
        # The revised voice is one person, numbered by first appearance.
        revised = {piece['speaker'] for piece in pieces[-1]['revise']['speakers'][1:]}
        self.assertEqual(len(revised), 1)
        self.assertIsNotNone(revised.pop())
        before = (folder / 'session.json').read_bytes()
        self.assertEqual(find_speakers(folder, self.settings, diarizer=Mock(side_effect=RuntimeError)), 1)
        self.assertEqual((folder / 'session.json').read_bytes(), before)
        self.assertEqual(imported(folder)['error']['code'], 'speakers')

    def with_gap(self):
        """A ready recording whose second reply has not been understood."""
        folder = self.make_import()
        self.assertEqual(self.work(folder, Words()), 0)
        base = load_utterances(folder / 'session.json')[0]

        def row(key, start, end, words):
            return {**base, 'utterance_id': key, 'start': start, 'end': end, 'speech_start': start, 'speech_end': end,
                    'text': ' '.join(word for word, _ in words), 'status': 'ok' if words else 'unrecognized',
                    'empty_chunks': int(not words), 'incomplete': not words, 'speaker_id': key, 'speaker_manual': key == 1,
                    'words': [dict(text=word, start=at, end=at + .5) for word, at in words]}
        write_transcript(folder, [row(0, 4, 8, [('раньше', 4), ('рядом', 7)]), row(1, 9.5, 12.2, []), row(2, 13, 20, [('дальше', 13)])])
        return folder, load_utterances(folder / 'session.json')

    def test_gaps_are_heard_again_and_other_words_stay(self):
        folder, before = self.with_gap()
        loaded = Loaded()
        model = Words()
        loaded.models = lambda _: (Speech(), model)
        loaded.diarizer = Mock(side_effect=AssertionError('voices'))
        replies = []
        serve_files([json.dumps(dict(id=1, folder=str(folder), settings={'diarization_models': 'x'}, find_text=True))],
                    replies.append, loaded=loaded)
        self.assertEqual(replies[-1], dict(id=1, code=0))
        after = load_utterances(folder / 'session.json')
        self.assertEqual((after[0], after[2]), (before[0], before[2]))
        self.assertEqual([word['start'] for word in after[1]['words']], [10, 11, 12])
        self.assertEqual((after[1]['start'], after[1]['status'], after[1]['incomplete']), (10, 'ok', False))
        for key in ('utterance_id', 'speech_start', 'speech_end', 'speaker_id', 'speaker_manual'):
            self.assertEqual(after[1][key], before[1][key])
        self.assertEqual(len(model.origins), 1)
        pieces = [reply['work'] for reply in replies[:-1]]
        self.assertEqual([(piece['job'], piece['at_s']) for piece in pieces], [('text', 0), ('text', 12.2)])
        self.assertEqual(imported(folder)['stage'], 'done')

    def test_gap_nobody_understands_or_a_failure_changes_nothing(self):
        class Deaf(Words):
            def decode(self, samples, origin):
                self.origins.append((origin, len(samples)))
                return []
        folder, _ = self.with_gap()
        before = (folder / 'session.json').read_bytes()
        deaf = Deaf()
        self.assertEqual(fill_gaps(folder, {}, models=lambda _: (Speech(), deaf)), 0)
        self.assertEqual(len(set(deaf.origins)), 3)
        self.assertEqual((folder / 'session.json').read_bytes(), before)
        with self.assertRaises(RuntimeError):
            fill_gaps(folder, {}, models=lambda _: (Speech(), Words(1, RuntimeError())))
        self.assertEqual((folder / 'session.json').read_bytes(), before)

    def test_gap_at_the_end_of_the_file_is_heard(self):
        folder, rows = self.with_gap()
        rows[2].update(start=36.5, end=39, speech_start=36.5, speech_end=39, text='', words=[])
        write_transcript(folder, rows)
        self.assertEqual(fill_gaps(folder, {}, models=lambda _: (Speech(), Words())), 0)
        after = load_utterances(folder / 'session.json')
        self.assertEqual([[word['start'] for word in row['words']] for row in after[1:]], [[10, 11, 12], [37, 38]])

    def test_people_are_numbered_by_first_appearance(self):
        numbers = Numbers()
        row = dict(speaker_id=7, speaker='Собеседник 7?', speaker_level='weak')
        self.assertEqual(numbers(row), dict(row, speaker_id=1, speaker='Собеседник 1?'))
        self.assertEqual(numbers(dict(row, speaker_id=3, speaker_level='certain'))['speaker'], 'Собеседник 2')
        self.assertEqual(numbers(row)['speaker_id'], 1)
        nobody = dict(speaker_id=None, speaker='Не знаю', speaker_level='unknown')
        self.assertIs(numbers(nobody), nobody)

    def test_label_revises_on_the_way_only_when_pieces_are_shown(self):
        class Revising(Speakers):
            revision_due = True
            calls = 0

            def recluster(self):
                Revising.calls += 1
                return [Span(0, self.offset, 5)]

        blocks = [np.ones(RATE, dtype=np.int16)] * 4
        rows = [dict(start=0.0, end=4.0, words=[], track='file')]
        with patch('file_transcription.REVISE_EVERY_S', 0):
            seen = []
            label(rows, iter(blocks), Revising(), pieces=lambda edge, timeline: seen.append(
                {span.speaker for span in timeline.spans}), complete=lambda timeline: [])
            self.assertGreater(Revising.calls, 1)
            self.assertEqual(seen[0], {5})
            Revising.calls = 0
            label(rows, iter(blocks), Revising(), complete=lambda timeline: [])
            self.assertEqual(Revising.calls, 1)

    def test_new_file_streams_speakers_behind_text(self):
        service, jobs = self.manual_queue()
        process = Mock()
        process.worker = process
        process.work = SimpleQueue()
        process.poll.return_value = None
        jobs.start = Mock(return_value=process)
        call = service.import_file(str(self.path))['call']
        folder = self.root / call
        jobs.tick()
        self.assertEqual([item['state'] for item in self.events.work_updates
                          if item['job'] == 'speakers' and item['call'] == call], ['queued'])
        replies = []
        first_voice = threading.Event()

        class WaitingWords(Words):
            def decode(inner, samples, origin):
                if inner.origins:
                    self.assertTrue(first_voice.wait(5))
                return super().decode(samples, origin)

        def reply(item):
            replies.append(item)
            if item.get('work', {}).get('speakers'):
                first_voice.set()

        with patch('file_transcription.OnlineDiarization', side_effect=lambda *_, **__: Speakers()):
            serve_files([json.dumps(dict(id=1, folder=str(folder), settings=dict(diarization_models='fake')))],
                        reply, loaded=Loaded(lambda _: (Speech(), WaitingWords()), lambda _: object()))
        self.assertEqual(replies[-1], dict(id=1, code=0))
        for reply in replies[:-1]:
            process.work.put(dict(reply['work']))
        process.poll.return_value = 0
        jobs.tick()
        messages = [item for item in self.events.work_updates if item['call'] == call]
        voices = [item for item in messages if item['job'] == 'speakers']
        self.assertEqual([item['state'] for item in voices[:2]], ['queued', 'working'])
        self.assertEqual(voices[1]['duration_s'], 39)
        text_edge = 0
        text_done = False
        early = False
        for reply in replies[:-1]:
            item = reply['work']
            if item['job'] == 'text':
                text_edge = item.get('at_s', text_edge)
                text_done |= item.get('state') == 'done'
            elif 'at_s' in item:
                self.assertLessEqual(item['at_s'], text_edge)
                early |= bool(item.get('speakers')) and not text_done
        self.assertTrue(early)
        self.assertTrue(any(item.get('add', {}).get('speakers') for item in voices[2:-1]))
        self.assertEqual(voices[-1]['state'], 'done')
        self.assertEqual(voices[-1]['revise']['speakers'], [
            dict(start_s=row['start'], end_s=row['end'], speaker=row['speaker_id'],
                 sign='unknown' if row['speaker_id'] is None else 'weak' if row['speaker_level'] == 'weak' else 'sure')
            for row in load_utterances(folder / 'session.json')])

    def test_following_reader_waits_for_durable_edge_and_matches_second_pass(self):
        from file_audio import BLOCK
        reference, folder = self.make_import(), self.make_import()
        first = threading.Event()
        pcm = np.full(BLOCK, 1000, dtype=np.int16)
        blocks = 39 * RATE // BLOCK

        def reader(_):
            return nullcontext((39, (pcm for _ in range(blocks))))

        class Checked(Speakers):
            def push(inner, block, final=False):
                self.assertLessEqual(inner.offset + len(block), imported(folder)['done'])
                yield from super().push(block, final)
                if inner.offset:
                    first.set()

        class Slow(Words):
            def decode(inner, samples, origin):
                if inner.origins:
                    self.assertTrue(first.wait(5))
                return super().decode(samples, origin)

        self.assertEqual(transcribe(reference, self.settings, reader=reader, models=lambda _: (Speech(), Words()),
                                    diarizer=lambda _: Speakers(), second_pass=True), 0)
        self.assertEqual(transcribe(folder, self.settings, reader=reader, models=lambda _: (Speech(), Slow()),
                                    diarizer=lambda _: Checked()), 0)
        self.assertIsNone(imported(folder)['error'])
        self.assertEqual(load_utterances(folder / 'session.json'), load_utterances(reference / 'session.json'))

    def test_following_silence_does_not_load_voices(self):
        folder = self.make_import()
        diarizer = Mock(side_effect=AssertionError('no speech'))

        class Quiet(Speech):
            def probabilities(self, samples):
                return np.zeros(len(samples) // 160 + 1)

        self.assertEqual(transcribe(folder, self.settings, models=lambda _: (Quiet(), Words()), diarizer=diarizer), 0)
        diarizer.assert_not_called()
        self.assertEqual(load_utterances(folder / 'session.json'), [])

    def test_following_parallel_windows_match_second_pass(self):
        from diarization import OnlineDiarization
        from file_audio import BLOCK
        from test_diarization import AheadTests

        reference, folder = self.make_import(), self.make_import()
        pcm = np.concatenate([np.full(seconds * RATE, voice, dtype=np.int16)
                              for seconds, voice in ((10, 1), (12, 2), (7, 1), (10, 2))])

        def reader(_):
            return nullcontext((39, (pcm[i:i + BLOCK] for i in range(0, len(pcm), BLOCK))))

        for target, second_pass in ((reference, True), (folder, False)):
            self.assertEqual(transcribe(target, self.settings, reader=reader, models=lambda _: (Speech(), Words()),
                                        diarizer=lambda _: OnlineDiarization(AheadTests.Parallel()),
                                        second_pass=second_pass), 0)
            self.assertIsNone(imported(target)['error'])
        expected = load_utterances(reference / 'session.json')
        self.assertGreater(len({row['speaker_id'] for row in expected} - {None}), 1)
        self.assertEqual(load_utterances(folder / 'session.json'), expected)

    def test_following_interruption_after_voices_started_resumes_committed_text(self):
        folder, reference = self.make_import(), self.make_import()
        working = threading.Event()

        def emit(piece):
            if piece['job'] == 'speakers' and 'at_s' in piece:
                working.set()

        class StopWords(Words):
            def decode(inner, samples, origin):
                if inner.origins:
                    self.assertTrue(working.wait(5))
                    raise Interrupted()
                return super().decode(samples, origin)

        with self.assertRaises(Interrupted):
            transcribe(folder, self.settings, models=lambda _: (Speech(), StopWords()),
                       diarizer=lambda _: Speakers(), emit=emit)
        self.assertTrue(working.is_set())
        self.assertGreater(imported(folder)['done'], 0)
        resumed = Words()
        self.assertEqual(self.work(folder, resumed), 0)
        self.assertNotIn(0, resumed.origins)
        self.assertEqual(transcribe(reference, self.settings, models=lambda _: (Speech(), Words()),
                                    diarizer=lambda _: Speakers(), second_pass=True), 0)
        self.assertEqual(load_utterances(folder / 'session.json'), load_utterances(reference / 'session.json'))

    def test_following_voice_model_loading_does_not_hold_text(self):
        folder = self.make_import()
        loading, finished = threading.Event(), threading.Event()

        def diarizer(_):
            loading.set()
            self.assertTrue(finished.wait(5))
            return Speakers()

        class CheckedWords(Words):
            def decode(inner, samples, origin):
                if inner.origins:
                    self.assertTrue(loading.wait(5))
                return super().decode(samples, origin)

        def emit(piece):
            if piece['job'] == 'text' and piece['at_s'] == 39:
                self.assertEqual(imported(folder)['stage'], 'speakers')
                finished.set()

        self.assertEqual(transcribe(folder, self.settings, models=lambda _: (Speech(), CheckedWords()),
                                    diarizer=diarizer, emit=emit), 0)
        self.assertTrue(finished.is_set())
        self.assertIsNone(imported(folder)['error'])

    def test_new_silent_file_skips_speakers(self):
        service, jobs = self.manual_queue()
        call = service.import_file(str(self.path))['call']
        jobs.start = Mock(side_effect=AssertionError('silent file started'))
        with patch('file_jobs.no_speech', return_value='silence'):
            jobs.tick()
        messages = [item for item in self.events.work_updates if item['call'] == call and item['job'] == 'speakers']
        self.assertEqual([item['state'] for item in messages], ['queued', 'skipped'])
        self.assertEqual(messages[-1]['reason'], 'silence')
        jobs.start.assert_not_called()

    def test_new_file_speakers_retry_then_fail(self):
        service, jobs = self.manual_queue()
        first, second = Mock(), Mock()
        for process in (first, second):
            process.worker = process
            process.work = SimpleQueue()
            process.poll.return_value = None
        first.kill.side_effect = lambda: setattr(first.poll, 'return_value', KILLED)
        jobs.start = Mock(side_effect=[first, second])
        call = service.import_file(str(self.path))['call']
        folder = self.root / call
        jobs.tick()
        self.assertEqual(transcribe(folder, self.settings, models=lambda _: (Speech(), Words()), speech_only=True), 0)
        first.work.put(dict(call=call, job='text', state='done'))
        first.work.put(dict(call=call, job='speakers', state='working', duration_s=39))
        jobs.tick()
        with jobs.live_start():
            jobs.tick()
        jobs.live = False
        jobs.tick()
        second.work.put(dict(call=call, job='speakers', state='working', duration_s=39))
        self.assertEqual(transcribe(folder, self.settings, diarizer=Mock(side_effect=RuntimeError)), 0)
        second.poll.return_value = 0
        jobs.tick()
        voices = [item for item in self.events.work_updates if item['call'] == call and item['job'] == 'speakers']
        self.assertEqual([(item['state'], item.get('reason'), item['seq']) for item in voices],
                         [('queued', None, 1), ('working', None, 2), ('skipped', 'busy', 3),
                          ('queued', None, 1), ('working', None, 2), ('failed', 'error', 3)])
        self.assertEqual(imported(folder)['stage'], 'done')
        self.assertEqual(imported(folder)['error']['code'], 'speakers')

    def test_find_speakers_command_and_live_retry(self):
        service, jobs = self.manual_queue()
        service.media_jobs.closed.set()
        service.media_jobs.thread.join(5)
        folder = self.make_import()
        self.assertEqual(self.work(folder, Words()), 0)
        self.assertTrue(service.open_call(folder.name))
        first, second = Mock(), Mock()
        for process in (first, second):
            process.worker = process
            process.work = SimpleQueue()
            process.poll.return_value = None
        first.kill.side_effect = lambda: setattr(first.poll, 'return_value', KILLED)
        jobs.start = Mock(side_effect=[first, second])
        self.assertTrue(service.command('find_speakers', dict(call=folder.name)))
        with self.assertRaises(CommandError) as error:
            service.find_speakers(folder.name)
        self.assertEqual(error.exception.code, 'busy')
        jobs.tick()
        with jobs.live_start():
            jobs.tick()
        self.assertTrue(any(item['state'] == 'skipped' and item['reason'] == 'busy'
                            for item in self.events.work_updates))
        jobs.live = False
        jobs.tick()
        self.assertEqual(jobs.start.call_count, 2)
        piece = dict(start_s=0, end_s=1, speaker=1, sign='sure')
        second.work.put(dict(call=folder.name, job='speakers', at_s=1, speakers=[piece]))
        second.work.put(dict(call=folder.name, job='speakers', revise={'speakers': [piece]}))
        second.poll.return_value = 0
        jobs.tick()
        last = [item for item in self.events.work_updates if item['job'] == 'speakers'][-1]
        self.assertEqual(last['state'], 'done')
        self.assertEqual(last['revise'], {'speakers': [piece]})
        self.assertTrue(any(item['call'] == folder.name and 'parts' in item for item in self.events.call_updates))
        self.path.unlink()
        with self.assertRaises(CommandError) as error:
            service.find_speakers(folder.name)
        self.assertEqual(error.exception.code, 'unavailable')

    def test_gaps_command_refreshes_the_shown_text_and_can_be_stopped(self):
        service, jobs = self.manual_queue()
        service.media_jobs.closed.set()
        service.media_jobs.thread.join(5)
        folder, _ = self.with_gap()
        self.assertTrue(service.open_call(folder.name))
        process = Mock()
        process.worker = process
        process.work = SimpleQueue()
        process.kill.side_effect = lambda: setattr(process.poll, 'return_value', KILLED)
        jobs.start = Mock(return_value=process)

        def last():
            return [item for item in self.events.work_updates if item['call'] == folder.name][-1]
        for running in (False, True):
            with self.subTest(running=running):
                process.poll.return_value = None
                self.assertTrue(service.command('find_text', dict(call=folder.name)))
                self.assertEqual((last()['job'], last()['state']), ('text', 'queued'))
                if running:
                    jobs.tick()
                    self.assertEqual(last()['state'], 'working')
                    self.assertEqual(jobs.start.call_args.args[1], {'find_text': True})
                self.assertTrue(service.command('pause_file', dict(call=folder.name)))
                jobs.tick()
                self.assertEqual((last()['state'], last()['reason']), ('skipped', 'stopped'))
                # The recording is ready as before: nothing to continue.
                self.assertEqual((jobs.jobs[folder]['state'], jobs.jobs[folder]['stage']), ('done', 'done'))
        for code, state in ((1, 'failed'), (0, 'done')):
            process.poll.return_value = None
            self.assertTrue(service.command('find_text', dict(call=folder.name)))
            jobs.tick()
            if not code:
                self.assertEqual(fill_gaps(folder, {}, models=lambda _: (Speech(), Words())), 0)
            process.poll.return_value = code
            jobs.tick()
            self.assertEqual(last()['state'], state)
            self.assertEqual(jobs.jobs[folder]['state'], 'done')
            self.assertIsNone(imported(folder)['error'])
        self.assertEqual([part['text'] for part in service.utterances[1]['parts']], ['слово160000 слово176000 слово192000'])
        self.assertFalse(any(item['job'] == 'speakers' for item in self.events.work_updates))

    def test_whole_text_is_heard_again_and_can_be_taken_back(self):
        service, jobs = self.manual_queue()
        service.media_jobs.closed.set()
        service.media_jobs.thread.join(5)
        folder, before = self.with_gap()
        place = dict(utterance=2, offset=0, speaker=2, label='Собеседник 2')
        item = dict(id='D1', kind='decision', text='Решили', heard='Решили', ref=[2, 0], owner=None, due=None, answer=None,
                    cancelled=None, edited=[], deleted=False)
        (folder / 'minutes.json').write_text(json.dumps(dict(
            version=1, complete=True, items=[{**item, **place}],
            source=dict(items=[item], counts=dict(topic=0, question=0, decision=1, action=0)))), 'utf-8')
        self.assertTrue(service.open_call(folder.name))
        self.assertIsNone(service.state['session']['previous_text'])
        process = Mock()
        process.worker = process
        process.work = SimpleQueue()
        jobs.start = Mock(return_value=process)

        def run(model):
            process.poll.return_value = None
            self.assertTrue(service.command('recognize_again', dict(call=folder.name)))
            with self.assertRaises(CommandError):
                service.restore_text(folder.name)
            jobs.tick()
            self.assertEqual(jobs.start.call_args.args[1], {'recognize_again': True})
            self.assertEqual(jobs.jobs[folder]['stage'], 'again')
            replies = []
            serve_files([json.dumps(dict(id=1, folder=str(folder), settings={}, recognize_again=True))], replies.append,
                        loaded=Loaded(lambda _: (Speech(), model)))
            process.poll.return_value = replies[-1]['code']
            jobs.tick()
            return [item for item in self.events.work_updates if item['call'] == folder.name][-1]['state'], replies

        self.assertEqual(run(Words(1, RuntimeError()))[0], 'done')  # One failure of the model is tried again.
        session = service.state['session']
        self.assertEqual((session['id'], session['previous_text']), (folder.name, 'earlier'))
        shown = [part for turn in service.utterances.values() for part in turn['parts']]
        usual = self.make_import()
        self.assertEqual(self.work(usual, Words()), 0)
        self.assertEqual(' '.join(part['text'] for part in shown),
                         ' '.join(row['text'] for row in load_utterances(usual / 'session.json')))
        self.assertEqual([next(part['speaker'] for part in shown if part['start'] <= at <= part['end']) for at in (4, 13)], [0, 2])
        moved = session['minutes_items'][0]
        said = next(part for part in service.utterances[moved['utterance']]['parts'] if part['offset'] == moved['offset'])
        self.assertTrue(said['start'] <= 13 <= said['end'])
        self.assertEqual((imported(folder)['stage'], imported(folder)['error']), ('done', None))

        fresh = (folder / 'session.json').read_bytes()
        state, replies = run(Words())
        self.assertEqual((state, (folder / 'session.json').read_bytes()), ('done', fresh))
        self.assertFalse(any('text' in reply['work'] for reply in replies[:-1]))

        self.assertTrue(service.command('restore_text', dict(call=folder.name)))
        self.assertEqual(load_utterances(folder / 'session.json'), before)
        self.assertEqual(service.state['session']['previous_text'], 'later')
        self.assertEqual(service.state['session']['minutes_items'][0]['utterance'], 2)
        self.assertEqual(service.read_call(folder.name)['session']['previous_text'], 'later')

        class Broken(Words):
            def decode(self, samples, origin):
                raise RuntimeError
        self.assertEqual(run(Broken())[0], 'failed')
        self.assertEqual(load_utterances(folder / 'session.json'), before)

    def test_stopped_voice_job_says_so_and_starts_again(self):
        service, jobs = self.manual_queue()
        service.media_jobs.closed.set()
        service.media_jobs.thread.join(5)
        folder = self.make_import()
        self.assertEqual(self.work(folder, Words()), 0)
        self.assertTrue(service.open_call(folder.name))
        before = PastSession(folder).rows()
        process = Mock()
        process.worker = process
        process.work = SimpleQueue()
        process.poll.return_value = None
        process.kill.side_effect = lambda: setattr(process.poll, 'return_value', KILLED)
        jobs.start = Mock(return_value=process)
        for running in (False, True):
            with self.subTest(running=running):
                process.poll.return_value = None
                self.assertTrue(service.command('find_speakers', dict(call=folder.name)))
                if running:
                    jobs.tick()
                self.assertTrue(service.command('pause_file', dict(call=folder.name)))
                jobs.tick()
                last = [item for item in self.events.work_updates if item['job'] == 'speakers'][-1]
                self.assertEqual((last['state'], last['reason']), ('skipped', 'stopped'))
                self.assertFalse(jobs.busy(folder))
        self.assertEqual(PastSession(folder).rows(), before)

    def test_interrupted_model_loading_can_resume_old_and_new_checkpoints(self):
        for stage in ('loading', 'speech'):
            with self.subTest(stage=stage):
                folder = self.make_import()
                with store(folder) as db:
                    checkpoint(db, {**imported(folder), 'stage': stage})
                def interrupted(_):
                    self.assertEqual(imported(folder)['stage'], 'loading')
                    raise Interrupted()
                with self.assertRaises(Interrupted):
                    transcribe(folder, self.settings, models=interrupted)
                self.assertEqual(self.work(folder, Words()), 0)
                self.assertTrue(PastSession(folder).rows())

    def test_partial_session_reads_stage_and_rows_from_the_same_snapshot(self):
        folder = self.make_import()
        with self.assertRaises(Interrupted):
            self.work(folder, Words(fail_at=2, interruption=Interrupted()))
        with store(folder) as db:
            self.assertEqual(db.execute('PRAGMA journal_mode=WAL').fetchone()[0], 'wal')
            partial = rows_of(db)
        state = imported(folder)
        state['stage'] = 'speakers'
        with store(folder) as db:
            checkpoint(db, state)

        def read_during_completion(db):
            write_transcript(folder, partial)
            with store(folder) as writer, writer:
                writer.execute('DELETE FROM transcript')
                checkpoint(writer, {**state, 'stage': 'done'})
            return rows_of(db)

        with patch('archive.rows_of', side_effect=read_during_completion):
            session = PastSession(folder)
        self.assertEqual(session.file['stage'], 'speakers')
        self.assertTrue(session.rows())
        self.assertEqual(PastSession(folder).file['stage'], 'done')

    @unittest.skipUnless(os.name == 'nt', 'Windows Job Objects required')
    def test_windows_reaps_worker_on_parent_exit_before_worker_reads_stdin(self):
        script = self.folder / 'blocked_worker.py'
        ready = script.with_suffix('.ready')
        (self.folder / 'local_helper.py').write_text('READY = True\n', encoding='utf-8')
        script.write_text(
            "from pathlib import Path\nimport time\nfrom local_helper import READY\n"
            "if READY:\n    Path(__file__).with_suffix('.ready').touch()\ntime.sleep(30)\n",
            encoding='utf-8')
        harness = """
import os
from pathlib import Path
import sys
import time
from file_process import Worker

script = Path(sys.argv[1])
worker = Worker(script.parent, {}, script)
ready = script.with_suffix('.ready')
assert not ready.exists()
worker.send()
deadline = time.monotonic() + 5
while not ready.exists() and time.monotonic() < deadline:
    time.sleep(0.02)
assert ready.exists()
print(worker.pid, flush=True)
os._exit(0)
"""
        parent = subprocess.run([sys.executable, '-B', '-c', harness, str(script)], cwd=Path(__file__).parent,
                                capture_output=True, timeout=15, check=True)
        pid = int(parent.stdout)
        try:
            worker = psutil.Process(pid)
            try:
                worker.wait(timeout=3)
            except psutil.TimeoutExpired:
                worker.kill()
                worker.wait(timeout=3)
                self.fail('worker survived the core')
        except psutil.NoSuchProcess:
            pass


    def test_worker_loads_models_once_for_several_files_with_the_same_words(self):
        folders = [self.make_import() for _ in range(3)]
        reference = self.make_import()
        self.assertEqual(transcribe(reference, {}, models=lambda _: (Speech(), Words())), 0)
        loads = []

        def models(_):
            loads.append(1)
            return Speech(), Words()
        replies = []
        serve_files([json.dumps(dict(id=i, folder=str(folder), settings={})) for i, folder in enumerate(folders)], replies.append,
                    loaded=Loaded(models, lambda _: None))
        self.assertEqual([reply for reply in replies if 'id' in reply], [dict(id=i, code=0) for i in range(3)])
        self.assertEqual(len(loads), 1)
        expected = load_utterances(reference / 'session.json')
        for folder in folders:
            self.assertEqual(load_utterances(folder / 'session.json'), expected)

    def test_failed_speaker_pass_reloads_only_the_speaker_model(self):
        folders = [self.make_import() for _ in range(2)]
        made = []

        class Broken:
            def push(self, block, final=False):
                raise RuntimeError('invented failure')

        def speakers(_):
            made.append(1)
            return object()
        loaded = Loaded(lambda _: (Speech(), Words()), speakers)
        replies = []
        with patch('file_transcription.OnlineDiarization', side_effect=lambda *_, **__: Broken()):
            serve_files([json.dumps(dict(id=i, folder=str(folder), settings=dict(diarization_models='x')))
                         for i, folder in enumerate(folders)], replies.append, loaded=loaded)
        self.assertEqual([reply for reply in replies if 'id' in reply], [dict(id=i, code=0) for i in range(2)])
        self.assertEqual(len(made), 2)
        self.assertEqual(imported(folders[1])['error']['code'], 'speakers')

    def test_pipeline_overlaps_stages_and_keeps_each_files_words(self):
        from file_transcription import create_import

        folders, references = [], []
        for number in (1, 2, 3):
            path = self.folder / f'{number}.wav'
            soundfile.write(path, np.full((30 + 3 * number) * RATE, number * 100, dtype=np.int16), RATE)
            for group in (folders, references):
                folder = self.call_folder(self.root)
                create_import(folder, identify(str(path)))
                group.append(folder)

        class ContentWords(Words):
            def decode(self, samples, origin):
                return [Word(f'{int(samples[0])}:{word.text}', word.start, word.end)
                        for word in super().decode(samples, origin)]

        class ContentSpeakers(Speakers):
            def push(self, block, final=False):
                for end, spans in super().push(block, final):
                    yield end, [Span(span.start, span.end, span.speaker + int(block[0]) // 100)
                                for span in spans]

        for folder in references:
            self.assertEqual(transcribe(folder, self.settings, models=lambda _: (Speech(), ContentWords()),
                                       diarizer=lambda _: ContentSpeakers(), second_pass=True), 0)
        labeling, recognizing, release = (threading.Event() for _ in range(3))
        active = set()
        guard = threading.Lock()
        seen = []

        class PipelineWords(ContentWords):
            def decode(self, samples, origin):
                value = int(samples[0])
                with guard:
                    self_test.assertNotIn('speech', active)
                    active.add('speech')
                    seen.append(value)
                try:
                    if value == 200:
                        self_test.assertTrue(labeling.wait(5))
                        recognizing.set()
                        self_test.assertTrue(release.wait(5))
                    return super().decode(samples, origin)
                finally:
                    with guard:
                        active.remove('speech')

        class PipelineSpeakers(ContentSpeakers):
            def push(self, block, final=False):
                with guard:
                    self_test.assertNotIn('speakers', active)
                    active.add('speakers')
                try:
                    if len(block) and int(block[0]) == 100:
                        labeling.set()
                        self_test.assertTrue(recognizing.wait(5))
                        self_test.assertTrue(release.wait(5))
                    yield from super().push(block, final)
                finally:
                    with guard:
                        active.remove('speakers')

        self_test = self
        requests = [json.dumps(dict(id=i, folder=str(folder), settings=dict(diarization_models='x')))
                    for i, folder in enumerate(folders)]
        replies = []
        loaded = Loaded(lambda _: (Speech(), PipelineWords()), lambda _: object())
        with patch('file_transcription.OnlineDiarization', side_effect=lambda *_, **__: PipelineSpeakers()):
            with ThreadPoolExecutor() as pool:
                task = pool.submit(serve_files, requests, replies.append, loaded=loaded)
                try:
                    self.assertTrue(recognizing.wait(5))
                    with guard:
                        self.assertEqual(active, {'speech', 'speakers'})
                        self.assertNotIn(300, seen)
                finally:
                    release.set()
                task.result(timeout=10)
        self.assertEqual(sorted((reply for reply in replies if 'id' in reply), key=lambda reply: reply['id']),
                         [dict(id=i, code=0) for i in range(3)])
        for folder in folders:
            self.assertTrue(any(reply.get('work', {}).get('call') == folder.name and
                                reply['work'].get('speakers') for reply in replies))
        for folder, reference in zip(folders, references):
            self.assertEqual(load_utterances(folder / 'session.json'),
                             load_utterances(reference / 'session.json'))

    def test_pipeline_speaker_stage_exception_is_file_local(self):
        first, second = [self.make_import() for _ in range(2)]
        replies = []

        def work(folder, settings, *, speech_only=False, **models):
            if folder == first and not speech_only:
                raise RuntimeError('invented speaker stage failure')
            return transcribe(folder, settings, speech_only=speech_only, **models)

        requests = [json.dumps(dict(id=i, folder=str(folder), settings={}))
                    for i, folder in enumerate((first, second), 1)]
        serve_files(requests, replies.append, work=work, loaded=Loaded(lambda _: (Speech(), Words())))
        self.assertEqual([reply for reply in replies if 'id' in reply], [dict(id=1, code=1), dict(id=2, code=0)])
        self.assertEqual(imported(first)['stage'], 'speakers')
        self.assertEqual(imported(second)['stage'], 'done')

    def test_pipeline_speaker_model_is_dropped_after_failed_code(self):
        first, second = [self.make_import() for _ in range(2)]
        replies = []
        loaded = Loaded(lambda _: (Speech(), Words()))
        model = object()

        def work(folder, settings, *, speech_only=False, **models):
            if not speech_only:
                self.assertIsNone(loaded.speakers)
                loaded.speakers = model
                if folder == first:
                    return 1
            return transcribe(folder, settings, speech_only=speech_only, **models)

        requests = [json.dumps(dict(id=i, folder=str(folder), settings={}))
                    for i, folder in enumerate((first, second), 1)]
        serve_files(requests, replies.append, work=work, loaded=loaded)
        self.assertEqual([reply for reply in replies if 'id' in reply], [dict(id=1, code=1), dict(id=2, code=0)])

    def test_pipeline_replies_out_of_order_when_speech_fails(self):
        first, second = [self.make_import() for _ in range(2)]
        speaking, failure, release = (threading.Event() for _ in range(3))
        replies = []

        def work(folder, settings, *, speech_only=False, **models):
            if folder == first and not speech_only:
                speaking.set()
                if not release.wait(5):
                    raise RuntimeError('timed out waiting for failure')
            elif folder == second:
                if not speaking.wait(5):
                    raise RuntimeError('speaker thread did not start')
                raise RuntimeError('invented speech failure')
            return transcribe(folder, settings, speech_only=speech_only, **models)

        def reply(result):
            if 'id' not in result:
                return
            replies.append(result)
            if result['id'] == 2:
                failure.set()

        requests = [json.dumps(dict(id=i, folder=str(folder), settings={}))
                    for i, folder in enumerate((first, second), 1)]
        with ThreadPoolExecutor() as pool:
            task = pool.submit(serve_files, requests, reply, work=work,
                               loaded=Loaded(lambda _: (Speech(), Words())))
            try:
                self.assertTrue(failure.wait(5))
                self.assertEqual(replies, [dict(id=2, code=1)])
                self.assertEqual(imported(first)['stage'], 'speakers')
            finally:
                release.set()
            task.result(timeout=10)
        self.assertEqual(replies, [dict(id=2, code=1), dict(id=1, code=0)])
        self.assertEqual(imported(first)['stage'], 'done')

    def pipeline_queue(self, before_second=None):
        service, jobs = self.manual_queue()
        workers = Workers(spawn=FakeWorker)
        jobs.start = workers
        folders = [self.root / item['call'] for item in
                   service.import_files(list(map(str, self.batch_paths())))['files']]
        jobs.tick()
        front = jobs.process
        self.set_stage(folders[0], 'speakers')
        jobs.tick()
        if before_second is not None:
            before_second(front.worker)
        jobs.tick()
        second = jobs.slots[1].process
        self.assertIs(front.worker, second.worker)
        self.assertEqual(jobs.pending, folders[2:])
        return service, jobs, workers, folders, front, second

    def set_stage(self, folder, stage):
        data = imported(folder)
        data['stage'] = stage
        with store(folder) as db:
            checkpoint(db, data)

    def complete(self, folder, job):
        self.set_stage(folder, 'done')
        job.worker.results[job.request[0]] = 0

    def test_pipeline_contract_and_stage_failure(self):
        service, jobs, workers, folders, front, second = self.pipeline_queue()
        self.set_stage(folders[1], 'speech')
        jobs.tick()
        self.assertEqual([(job['state'], job['stage']) for job in service.state['file_jobs']],
                         [('running', 'speakers'), ('running', 'speech'), ('waiting', 'loading')])
        self.assertEqual(service.state['file_job']['call'], folders[0].name)
        self.assertTrue(jobs.owns(folders[1]))
        front.worker.results[front.request[0]] = 1
        jobs.tick()
        self.assertEqual(service.state['file_job']['call'], folders[1].name)
        self.assertFalse(front.worker.closed)
        self.set_stage(folders[1], 'speakers')
        jobs.tick()
        jobs.tick()
        self.assertEqual(workers.started, 1)
        self.complete(folders[1], second)
        jobs.tick()
        jobs.tick()
        self.assertEqual(workers.started, 2)
        self.assertTrue(front.worker.closed)

    def test_pipeline_keeps_the_lock_while_a_file_waits_for_speakers(self):
        first, second = [self.make_import() for _ in range(2)]
        waiting, release = threading.Event(), threading.Event()

        def work(folder, settings, *, speech_only=False, **options):
            if folder == first and not speech_only:
                release.wait(10)
            return transcribe(folder, settings, speech_only=speech_only, **options)

        def requests():
            for number, folder in enumerate((first, second), 1):
                yield json.dumps(dict(id=number, folder=str(folder), settings={}))
            waiting.set()  # Asked for more only after the second file was handed over.

        replies = []
        with ThreadPoolExecutor() as pool:
            task = pool.submit(serve_files, requests(), replies.append, work=work,
                               loaded=Loaded(lambda _: (Speech(), Words())))
            try:
                self.assertTrue(waiting.wait(10))
                self.assertEqual(imported(second)['stage'], 'speakers')
                for folder in (first, second):
                    with recording_lock(folder) as free:
                        self.assertFalse(free)
            finally:
                release.set()
            task.result(timeout=10)
        self.assertEqual([reply for reply in replies if 'id' in reply], [dict(id=1, code=0), dict(id=2, code=0)])
        with recording_lock(second) as free:
            self.assertTrue(free)

    def test_pipeline_pause_while_second_file_starts_spares_the_first(self):
        service, jobs, workers, folders, front, second = self.pipeline_queue()
        self.complete(folders[0], front)
        self.set_stage(folders[1], 'speakers')
        jobs.settings = lambda: dict(device='CPU')

        def start(folder, settings):
            self.assertTrue(service.pause_file(folder.name))
            return workers(folder, settings)
        jobs.start = start
        for _ in range(3):
            jobs.tick()
        self.assertEqual(jobs.jobs[folders[2]]['state'], 'paused')
        self.assertFalse(jobs.busy(folders[2]))
        self.assertIsNone(second.poll())
        self.assertIsNone(jobs.slots[0].stopping)

    def test_pipeline_late_pause_does_not_kill_running_peer(self):
        service, jobs, workers, folders, front, second = self.pipeline_queue()
        self.complete(folders[0], front)
        self.assertFalse(service.pause_file(folders[0].name))
        self.assertIsNone(second.poll())
        jobs.tick()
        self.assertEqual(jobs.folder, folders[1])
        self.assertFalse(second.worker.closed)
        self.complete(folders[1], second)
        jobs.tick()
        self.assertEqual(jobs.jobs[folders[1]]['state'], 'done')

    def test_pipeline_second_file_storage_failure_does_not_stop_front(self):
        service, jobs, workers, folders, front, second = self.pipeline_queue()
        (folders[1] / DATABASE).write_bytes(b'broken database')
        second.worker.results[second.request[0]] = 1
        jobs.tick()
        self.assertEqual(jobs.jobs[folders[1]]['state'], 'failed')
        self.assertEqual(jobs.jobs[folders[1]]['error']['code'], 'storage')
        self.assertEqual(service.state['file_job']['call'], folders[0].name)
        self.assertFalse(front.worker.closed)
        self.complete(folders[0], front)
        jobs.tick()
        jobs.tick()
        self.assertEqual(jobs.jobs[folders[0]]['state'], 'done')
        self.assertEqual(workers.started, 2)

    def test_pipeline_native_exit_is_retried_without_overlap(self):
        _, jobs, workers, folders, front, second = self.pipeline_queue()
        front.worker.exit = 27
        jobs.tick()
        self.assertEqual([jobs.jobs[folder]['state'] for folder in folders[:2]], ['waiting', 'waiting'])
        jobs.tick()
        retry = jobs.process
        self.assertNotEqual(retry.worker, front.worker)
        jobs.tick()
        self.assertIsNone(jobs.slots[1].process)
        retry.worker.exit = 27
        jobs.tick()
        jobs.tick()
        self.assertEqual(jobs.jobs[folders[0]]['state'], 'failed')
        self.assertEqual(jobs.folder, folders[1])
        self.complete(folders[1], jobs.process)
        jobs.tick()
        self.assertEqual(jobs.jobs[folders[1]]['state'], 'done')

    def test_pipeline_send_failure_after_native_exit_retries_both(self):
        def break_send(worker):
            def send(_):
                worker.exit = 27
                raise OSError('broken pipe')
            worker.send = send

        _, jobs, workers, folders, front, second = self.pipeline_queue(break_send)
        jobs.tick()
        self.assertEqual([jobs.jobs[folder]['state'] for folder in folders[:2]], ['waiting', 'waiting'])
        jobs.tick()
        self.assertIsNone(jobs.slots[1].process)
        self.assertIsNot(jobs.process.worker, front.worker)
        self.complete(folders[0], jobs.process)
        jobs.tick()
        self.assertEqual(jobs.folder, folders[1])
        self.complete(folders[1], jobs.process)
        jobs.tick()
        self.assertEqual([jobs.jobs[folder]['state'] for folder in folders[:2]], ['done', 'done'])

    def test_pipeline_native_exit_during_pause_retries_peer(self):
        _, jobs, workers, folders, front, second = self.pipeline_queue()
        front.worker.exit = 27
        self.assertTrue(jobs.pause(folders[0]))
        jobs.slots[0].stopping.wait(2)
        jobs.tick()
        self.assertEqual(jobs.jobs[folders[0]]['state'], 'paused')
        self.assertEqual(jobs.jobs[folders[1]]['state'], 'waiting')
        jobs.tick()
        self.assertIsNot(jobs.process.worker, second.worker)
        self.complete(folders[1], jobs.process)
        jobs.tick()
        self.assertEqual(jobs.jobs[folders[1]]['state'], 'done')

    def test_pipeline_missing_running_and_queued_imports_fail(self):
        service, jobs, workers, folders, front, second = self.pipeline_queue()
        (folders[0] / DATABASE).unlink()
        (folders[2] / DATABASE).unlink()
        with patch.object(service.media_jobs, 'enqueue') as media:
            jobs.tick()
            jobs.slots[0].stopping.wait(2)
            jobs.tick()
            self.assertEqual(jobs.jobs[folders[0]]['state'], 'failed')
            self.assertEqual(jobs.jobs[folders[0]]['error']['code'], 'storage')
            jobs.tick()
            self.complete(folders[1], jobs.process)
            jobs.tick()
            jobs.tick()
            self.assertEqual(jobs.jobs[folders[2]]['state'], 'failed')
            self.assertEqual(jobs.jobs[folders[2]]['error']['code'], 'storage')
            self.assertFalse(jobs.slots)
            media.assert_called_once_with(folders[1])

    def test_pipeline_settings_change_waits_for_running_second_file(self):
        _, jobs, workers, folders, front, second = self.pipeline_queue()
        jobs.settings = lambda: dict(device='CPU')
        self.complete(folders[0], front)
        self.set_stage(folders[1], 'speakers')
        jobs.tick()
        jobs.tick()
        self.assertEqual(workers.started, 1)
        self.assertIsNone(jobs.slots[1].process)
        self.assertFalse(second.worker.closed)
        self.complete(folders[1], second)
        jobs.tick()
        self.assertEqual(workers.started, 2)
        self.assertTrue(second.worker.closed)
        self.assertEqual(jobs.folder, folders[2])

    def test_pipeline_live_start_restarts_both_in_order(self):
        _, jobs, workers, folders, front, second = self.pipeline_queue()
        with jobs.live_start():
            jobs.tick()
            self.assertEqual([jobs.jobs[folder]['state'] for folder in folders[:2]], ['waiting', 'waiting'])
            self.assertEqual(workers.started, 1)
        jobs.live = False
        jobs.tick()
        self.assertEqual(jobs.folder, folders[0])
        self.assertEqual(workers.started, 2)
        jobs.tick()
        self.assertIs(jobs.process.worker, jobs.slots[1].process.worker)

    def test_pipeline_pause_resume_delete_either_slot(self):
        for index in (0, 1):
            with self.subTest(index=index):
                # Each run has its own archive to avoid duplicate imports.
                self.root = self.folder / f'archive-{index}'
                self.calls = Recordings(self.root, self.folder / f'settings-{index}.json')
                service, jobs, workers, folders, front, second = self.pipeline_queue()
                paused, other = folders[index], folders[1-index]
                self.assertTrue(service.pause_file(paused.name))
                jobs.slots[index].stopping.wait(2)
                jobs.tick()
                self.assertFalse(jobs.busy(paused))
                self.assertEqual(jobs.jobs[paused]['state'], 'paused')
                self.assertEqual(jobs.folder, other)
                self.assertTrue(service.resume_file(paused.name))
                jobs.tick()
                self.assertTrue(jobs.busy(paused))
                self.assertTrue(service.pause_file(paused.name))
                service.delete_call(paused.name)
                self.assertFalse(paused.exists())
                self.complete(other, jobs.process)
                jobs.tick()
                self.assertEqual(jobs.jobs[other]['state'], 'done')

    def test_real_pipeline_overlap_and_close(self):
        script = self.folder / 'pipeline_worker.py'
        script.write_text(
            """import os
from pathlib import Path
import time
import file_transcription as ft
from test_file_transcription import Speech, Words, Speakers

root = Path(__file__).parent
def signal(name):
    (root / name).touch()

def wait(name):
    deadline = time.monotonic() + 15
    while not (root / name).exists():
        if time.monotonic() > deadline:
            raise RuntimeError(name)
        time.sleep(.01)

class Model(Words):
    def decode(self, samples, origin):
        if int(samples[0]) == 200:
            wait('speaker-entered')
            signal('speech-entered')
            wait('release')
        return super().decode(samples, origin)

class Engine(Speakers):
    def push(self, block, final=False):
        if len(block) and int(block[0]) == 100:
            signal('speaker-entered')
            wait('speech-entered')
            wait('release')
        yield from super().push(block, final)

ft.models_for = lambda _: (Speech(), Model())
ft.DiarizationModels = lambda *_args, **_kwargs: object()
ft.OnlineDiarization = lambda *_args, **_kwargs: Engine()
os._exit(ft.run_worker())
""", encoding='utf-8')
        service, jobs = self.manual_queue()
        workers = Workers(spawn=lambda folder, settings: Worker(folder, settings, script))
        jobs.start = workers
        jobs.settings = lambda: dict(diarization_models='fake')
        paths = []
        for number in (1, 2, 3):
            path = self.folder / f'{number}.wav'
            soundfile.write(path, np.full(39 * RATE, number * 100, dtype=np.int16), RATE)
            paths.append(str(path))
        service.import_files(paths)
        deadline = time.monotonic() + 15
        try:
            while not (self.folder / 'speech-entered').exists() and time.monotonic() < deadline:
                jobs.tick()
                time.sleep(.02)
            self.assertTrue((self.folder / 'speech-entered').exists())
            self.assertEqual(len(jobs.slots), 2)
            self.assertEqual(len(jobs.pending), 1)
            self.assertIs(jobs.process.worker, jobs.slots[1].process.worker)
            worker = jobs.process.worker
            started = time.monotonic()
            jobs.close()
            self.assertLess(time.monotonic() - started, 1)
            self.assertIsNotNone(worker.wait(timeout=5))
        finally:
            (self.folder / 'release').touch()
            if workers.worker is not None:
                workers.worker.close()
                workers.worker.wait(timeout=5)

    def test_real_worker_process_serves_the_whole_queue_then_leaves(self):
        script = self.folder / 'shared_worker.py'
        script.write_text(
            "import os\nfrom pathlib import Path\nimport file_transcription as ft\n"
            "from test_file_transcription import Speech, Words\n"
            "def models(_):\n"
            "    with Path(__file__).with_suffix('.loads').open('a') as log:\n"
            "        log.write(f'{os.getpid()}\\n')\n"
            "    return Speech(), Words()\n"
            "ft.models_for = models\n"
            "os._exit(ft.run_worker())\n", encoding='utf-8')
        workers = Workers(spawn=lambda folder, settings: Worker(folder, settings, script))
        service, jobs = self.manual_queue()
        jobs.start = workers
        items = service.import_files(list(map(str, self.batch_paths())))['files']
        deadline = time.monotonic() + 60
        while time.monotonic() < deadline and [job['state'] for job in service.state['file_jobs']] != ['done'] * 3:
            jobs.tick()
            time.sleep(0.05)
        self.assertEqual([job['state'] for job in service.state['file_jobs']], ['done'] * 3)
        pids = script.with_suffix('.loads').read_text(encoding='utf-8').split()
        self.assertEqual(len(pids), 1)
        self.assertEqual(workers.started, 1)
        rows = [load_utterances(self.root / item['call'] / 'session.json') for item in items]
        self.assertEqual(rows[0], rows[1])
        self.assertEqual(rows[0], rows[2])
        for item, transcript in zip(items, rows):
            messages = [work for work in self.events.work_updates
                        if work['call'] == item['call'] and work['job'] == 'text']
            self.assertTrue(any(message['state'] == 'working' for message in messages))
            self.assertEqual(messages[-1]['state'], 'done')
            self.assertEqual([piece for message in messages for piece in message.get('add', {}).get('text', [])],
                             [dict(start_s=row['start'], end_s=row['end']) for row in transcript])
            for message in messages:
                if 'add' in message:
                    self.assertEqual(set(message['add']), {'text'})
        worker = workers.parked
        self.assertEqual(worker.pid, int(pids[0]))
        workers.idle_s = 0
        jobs.unload(False)
        self.assertIsNone(workers.parked)
        self.assertIsNotNone(worker.wait(timeout=5))

    def test_language_reaches_a_worker_in_the_middle_of_a_file(self):
        self.addCleanup(words.choose, words.language)
        words.choose('ru')
        script = self.folder / 'speaking_worker.py'
        script.write_text(
            "import os\nfrom pathlib import Path\nimport time\nimport file_transcription as ft\nimport words\n"
            "def transcribe(*_, **__):\n"
            "    log = Path(__file__).with_suffix('.log')\n"
            "    before = words.language\n"
            "    log.with_suffix('.ready').touch()\n"
            "    until = time.monotonic() + 10\n"
            "    while words.language == before and time.monotonic() < until:\n"
            "        time.sleep(.01)\n"
            "    log.write_text(f'{before} {words.language}')\n"
            "    return 0\n"
            "ft.serve_files.__defaults__ = transcribe, None\n"
            "os._exit(ft.run_worker())\n", encoding='utf-8')
        folder = self.folder / 'no-recording'
        folder.mkdir()
        workers = Workers()
        workers.spawn = lambda folder, settings: Worker(folder, settings, script)
        job = workers(folder, {})
        try:
            job.send()
            deadline = time.monotonic() + 20
            while not script.with_suffix('.ready').exists() and time.monotonic() < deadline:
                time.sleep(.02)
            job.speak()
            words.choose('en')
            job.speak()
            job.speak()
            while job.poll() is None and time.monotonic() < deadline:
                time.sleep(.02)
            self.assertEqual((0, 'ru en'), (job.poll(), script.with_suffix('.log').read_text()))
        finally:
            job.worker.close()
            job.worker.wait(timeout=5)

class FakeWorker:
    def __init__(self, folder, settings):
        self.settings = json.dumps(settings, default=os.fspath, sort_keys=True)
        self.results = {}
        self.exit = None
        self.folders = []
        self.request = self.ask(folder, settings)
        self.closed = False

    def ask(self, folder, settings):
        self.folders.append(folder)
        return len(self.folders), b''

    def poll(self):
        return self.exit

    def send(self, request):
        pass

    def speak(self):
        pass

    def wait(self, timeout=None):
        return self.exit

    def exit_after_replies(self):
        return self.exit

    def kill(self):
        self.exit = KILLED

    def close(self):
        self.closed = True
        self.exit = KILLED if self.exit is None else self.exit


class WorkerPoolTests(unittest.TestCase):
    def pool(self):
        self.now = 0.0
        self.spawned = []

        def spawn(folder, settings):
            self.spawned.append(FakeWorker(folder, settings))
            return self.spawned[-1]
        return Workers(idle_s=60, spawn=spawn, clock=lambda: self.now)

    def test_queue_loads_models_once_and_unloads_after_idle(self):
        workers = self.pool()
        for folder in ('a', 'b', 'c'):
            job = workers(folder, dict(device='NPU'))
            self.assertEqual(job.cold, folder == 'a')
            job.worker.results[job.request[0]] = 0
            self.assertEqual(job.poll(), 0)
            job.close()
            self.now += 59
            workers.trim()
        self.assertEqual(len(self.spawned), 1)
        self.assertEqual(self.spawned[0].folders, ['a', 'b', 'c'])
        self.assertFalse(self.spawned[0].closed)
        self.now += 1
        workers.trim()
        self.assertTrue(self.spawned[0].closed)
        self.assertIsNone(workers.parked)
        workers('d', dict(device='NPU')).close()
        self.assertEqual(len(self.spawned), 2)

    def test_failure_pause_and_new_settings_start_fresh_models(self):
        workers = self.pool()
        job = workers('a', {})
        job.worker.results[job.request[0]] = 1
        job.close()
        self.assertTrue(self.spawned[0].closed)
        job = workers('b', {})
        self.assertTrue(job.cold)
        job.stop_group()
        job.kill()
        self.assertEqual(job.poll(), KILLED)
        job.close()
        self.assertTrue(self.spawned[1].closed)
        job = workers('c', {})
        job.worker.results[job.request[0]] = 0
        job.close()
        self.assertTrue(workers('d', dict(device='CPU')).cold)
        self.assertTrue(self.spawned[2].closed)
        self.assertEqual(len(self.spawned), 4)

    def test_overlap_settings_failure_and_late_stop(self):
        workers = self.pool()
        front = workers('a', {})
        self.assertIsNone(workers('b', {'device': 'CPU'}))
        second = workers('b', {})
        self.assertIs(front.worker, second.worker)
        self.assertIsNone(workers('c', {}))
        front.worker.results[front.request[0]] = 1
        front.kill()
        self.assertIsNone(second.poll())
        front.close()
        self.assertIsNone(workers('c', {}))
        self.assertFalse(second.worker.closed)
        second.worker.results[second.request[0]] = 0
        second.close()
        self.assertTrue(second.worker.closed)
        third = workers('c', {'device': 'CPU'})
        self.assertEqual(workers.started, 2)
        front.kill()
        self.assertIsNone(third.poll())

    def test_late_stop_does_not_reach_the_next_file(self):
        workers = self.pool()
        job = workers('a', {})
        job.stop_group()
        job.worker.results[job.request[0]] = 0
        job.close()
        following = workers('b', {})
        job.kill()
        self.assertIsNot(following.worker, self.spawned[0])
        self.assertIsNone(following.poll())

    def test_live_call_releases_idle_models_at_once(self):
        workers = self.pool()
        jobs = FileJobs(lambda: {}, threading.RLock(), Mock(), start=workers)
        self.addCleanup(jobs.close)
        job = workers('a', {})
        job.worker.results[job.request[0]] = 0
        job.close()
        with jobs.live_start():
            self.assertTrue(self.spawned[0].closed)
            self.assertIsNone(workers.parked)

