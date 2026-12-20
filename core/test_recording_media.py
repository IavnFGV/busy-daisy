from pathlib import Path
from queue import SimpleQueue
import threading
import unittest
from unittest.mock import Mock, patch
import wave

import av

from archive import describe, PastSession, no_speech
from file_audio import identify
from file_transcription import create_import, checkpoint, imported, store
from media_jobs import MediaJobs
from recording_info import write_info
from recording_media import build_media, envelope, read_media, refresh_parts, speaker_parts, video_frames
from segment import RATE
from session import recording_lock, write_transcript
from test_file_audio import write_media
from test_session import workspace_temp


def row(start, end, speaker=1, track='system'):
    return dict(start=start, end=end, speaker_id=speaker, track=track)


class PartsTests(unittest.TestCase):
    def test_silence_unknown_and_microphone(self):
        parts = speaker_parts([row(1, 3), row(3, 5), row(6, 8, None), row(8, 10, None, 'mic')], 10)
        self.assertEqual([speaker for speaker, _ in parts], [None, 1, None, 0])
        for (_, width), expected in zip(parts, [.1, .4, .3, .2]):
            self.assertAlmostEqual(width, expected)

    def test_overlapping_people_are_unknown_but_same_person_is_not(self):
        self.assertEqual(speaker_parts([row(0, 5), row(2, 4), row(4, 8, 2)], 10),
                         [[1, .4], [None, .1], [2, .3], [None, .2]])

    def test_short_parts_merge_and_normalize(self):
        parts = speaker_parts([row(0, 50), row(50, 50.5, 2), row(50.5, 100)], 100)
        self.assertEqual(parts, [[1, 1]])
        self.assertEqual(speaker_parts([], 100), [[None, 1]])
        self.assertEqual(speaker_parts([], 0), [])

    def test_outside_duration_is_clipped(self):
        self.assertEqual(speaker_parts([row(-10, 20)], 10), [[1, 1]])

    def test_unrecognized_speech_uses_segment_end(self):
        self.assertEqual(speaker_parts([{**row(0, None, 2), 'speech_end': 5}], 10), [[2, .5], [None, .5]])


class NoSpeechTests(unittest.TestCase):
    def setUp(self):
        self.root = self.enterContext(workspace_temp())
        self.folder = self.root / '20261218-120000-123456789'
        self.folder.mkdir()

    def silence_wav(self):
        with wave.open(str(self.folder / 'mic.wav'), 'wb') as wav:
            wav.setparams((1, 2, RATE, 0, 'NONE', 'not compressed'))
            wav.writeframes(bytes(RATE * 2 * 2))

    def test_silence_sound_unknown_and_speech(self):
        write_transcript(self.folder, [])
        self.assertEqual(describe(self.folder)['no_speech'], 'unknown')
        write_media(self.folder / 'mic.wav', seconds=2, rate=16000)
        self.assertEqual(build_media(self.folder), 0)
        self.assertEqual(describe(self.folder)['no_speech'], 'sound')
        self.silence_wav()
        self.assertEqual(build_media(self.folder), 0)
        self.assertEqual(describe(self.folder)['no_speech'], 'silence')
        write_transcript(self.folder, [dict(start=0, speaker='Я', overlap=False, text='Привет')])
        self.assertIsNone(describe(self.folder)['no_speech'])

    def test_unfinished_file_has_no_reason(self):
        source = self.root / 'unfinished.wav'
        write_media(source, seconds=1, rate=16000)
        create_import(self.folder, identify(str(source)))
        write_transcript(self.folder, [])
        self.assertIsNone(describe(self.folder)['no_speech'])
        self.assertIsNone(no_speech(self.folder))

    def test_media_ready_refines_no_speech_in_session_and_update(self):
        from service import CallService
        from settings import Recordings
        from test_service import Mirror

        write_transcript(self.folder, [])
        self.silence_wav()
        mirror = Mirror()
        with patch.object(MediaJobs, 'watch'):
            service = CallService(Mock(), Mock(), mirror, recordings=Recordings(self.root, self.root / 'settings.json'))
        try:
            service.snapshot()
            service.open_call(self.folder.name)
            self.assertEqual(mirror.state['session']['no_speech'], 'unknown')
            self.assertEqual(build_media(self.folder), 0)
            service.media_ready(self.folder)
            self.assertEqual(mirror.state['session']['no_speech'], 'silence')
            self.assertEqual(mirror.call_updates[-1]['no_speech'], 'silence')
        finally:
            service.close()


class MediaTests(unittest.TestCase):
    def setUp(self):
        self.root = self.enterContext(workspace_temp())
        self.folder = self.root / '20261218-120000-123456789'
        self.folder.mkdir()

    def test_two_wavs_use_common_clock_and_peaks(self):
        one, two = self.folder / 'mic.wav', self.folder / 'system.wav'
        write_media(one, seconds=1, rate=16000)
        write_media(two, seconds=2, rate=16000)
        values = envelope([one, two], 2)
        self.assertEqual(len(values), 1000)
        self.assertTrue(all(0 <= value <= 1 for value in values))
        self.assertGreater(min(values), .5)
        self.assertEqual(values, envelope([two], 2))

    def test_envelope_reports_completed_prefix_on_both_tracks(self):
        one, two = self.folder / 'mic.wav', self.folder / 'system.wav'
        write_media(one, seconds=1, rate=16000)
        write_media(two, seconds=2, rate=16000)
        updates = []
        with patch('recording_media.time.monotonic', side_effect=range(100)):
            result = envelope([one, two], 2, lambda values, ready: updates.append((values, ready)))
        self.assertEqual(result, envelope([one, two], 2))
        self.assertEqual(result, envelope([two], 2))
        self.assertGreater(len(updates), 1)
        self.assertEqual(updates[-1], (result, 1))
        previous = 0
        for values, ready in updates:
            self.assertGreaterEqual(ready, previous)
            count = round(ready * len(result))
            self.assertEqual(values[:count], result[:count])
            self.assertEqual(values[count:], [0.0] * (len(result) - count))
            previous = ready

    def test_video_frames_are_relative_small_jpegs_with_cover_and_times(self):
        path = self.root / 'Пример.mp4'
        write_media(path, 'aac', 'mpeg4', seconds=2)
        frames = video_frames(self.folder, path, 2)
        self.assertTrue(1 <= len(frames) <= 60)
        self.assertEqual(sum(frame['cover'] for frame in frames), 1)
        self.assertAlmostEqual(next(frame['at_s'] for frame in frames if frame['cover']), .2, delta=.05)
        for frame in frames:
            self.assertEqual(Path(frame['file']).name, frame['file'])
            self.assertTrue((self.folder / frame['file']).read_bytes().startswith(b'\xff\xd8'))
            with av.open(str(self.folder / frame['file'])) as image:
                self.assertLessEqual(next(image.decode(video=0)).width, 320)

    def test_old_call_builds_cache_without_models_and_list_omits_loudness(self):
        write_media(self.folder / 'mic.wav', seconds=2, rate=16000)
        write_transcript(self.folder, [])
        self.assertEqual(read_media(self.folder), dict(parts=[], loudness=[], frames=[]))
        self.assertIsNotNone(PastSession(self.folder))
        self.assertEqual(build_media(self.folder), 0)
        cached = read_media(self.folder)
        self.assertEqual(cached['parts'], [[None, 1]])
        self.assertEqual(len(cached['loudness']), 1000)
        self.assertEqual(cached['frames'], [])
        summary = describe(self.folder)
        self.assertEqual(summary['parts'], cached['parts'])
        self.assertNotIn('loudness', summary)

    def test_work_chunks_match_media_cache(self):
        from work import Work

        source = self.root / 'video.mp4'
        write_media(source, 'aac', 'mpeg4', seconds=2)
        create_import(self.folder, identify(str(source)))
        write_info(self.folder, dict(kind='video', title='Video', marked=False))
        data = imported(self.folder)
        data.update(stage='done', total=2, position=32000)
        with store(self.folder) as db:
            checkpoint(db, data)
        write_transcript(self.folder, [])
        messages = []
        work = Work(lambda **message: messages.append(message['work']), clock=lambda: 0)
        for job in ('loudness', 'frames'):
            work.queued(self.folder.name, job, 1, 2)
            work.started(self.folder.name, job)
        snapshots = []

        def publish(job, **pieces):
            work.add(self.folder.name, job, **pieces)
            if not snapshots:
                snapshots.extend(work.snapshot())
                messages.clear()

        self.assertEqual(build_media(self.folder, work=publish), 0)
        for job in ('loudness', 'frames'):
            work.finish(self.folder.name, job, 'done')
        loudness, frames = [], []
        for message in snapshots + messages:
            add = message.get('add', {})
            if 'loudness' in add:
                self.assertEqual(add['loudness']['from'], len(loudness))
                loudness.extend(add['loudness']['values'])
            frames.extend(add.get('frames', []))
        cached = read_media(self.folder)
        self.assertEqual(loudness, cached['loudness'])
        self.assertTrue(frames[0]['cover'])
        self.assertEqual(sorted(frames, key=lambda frame: frame['file']), cached['frames'])

    def test_import_video_cache_survives_speaker_edit(self):
        source = self.root / 'video.mp4'
        write_media(source, 'aac', 'mpeg4', seconds=2)
        create_import(self.folder, identify(str(source)))
        write_info(self.folder, dict(kind='video', title='Пример', marked=False))
        data = imported(self.folder)
        data.update(stage='done', total=2, position=32000)
        with store(self.folder) as db:
            checkpoint(db, data)
        write_transcript(self.folder, [])
        self.assertEqual(build_media(self.folder), 0)
        before = read_media(self.folder)
        self.assertTrue(before['frames'])
        after = refresh_parts(self.folder, [row(0, 2, 5)], 2)
        self.assertEqual(after['parts'], [[5, 1]])
        self.assertEqual(before['frames'], after['frames'])
        self.assertEqual(before['loudness'], after['loudness'])
        self.assertEqual(describe(self.folder)['frames'], before['frames'])

    def test_corrupt_cache_is_optional(self):
        (self.folder / 'media.json').write_text('{', encoding='utf-8')
        self.assertEqual(read_media(self.folder)['parts'], [])

    def test_missing_import_keeps_text_and_parts(self):
        source = self.root / 'gone.wav'
        write_media(source, seconds=2)
        create_import(self.folder, identify(str(source)))
        data = imported(self.folder)
        data.update(stage='done', total=2, position=32000)
        with store(self.folder) as db:
            checkpoint(db, data)
        write_transcript(self.folder, [])
        source.unlink()
        with self.assertRaises(OSError):
            build_media(self.folder)
        self.assertEqual(read_media(self.folder)['parts'], [[None, 1]])
        self.assertEqual(read_media(self.folder)['loudness'], [])
        self.assertIsNotNone(PastSession(self.folder))

    def test_real_background_worker_updates_service_and_reuses_cache(self):
        from service import CallService
        from settings import Recordings
        from test_service import Mirror

        write_media(self.folder / 'mic.wav', seconds=1, rate=16000)
        write_transcript(self.folder, [])
        mirror = Mirror()
        service = CallService(Mock(), Mock(), mirror, recordings=Recordings(self.root, self.root / 'settings.json'))
        try:
            service.snapshot()
            service.open_call(self.folder.name)
            self.assertTrue(mirror.wait(lambda m: m.call_updates and m.state['session'].get('loudness_ready') == 1, timeout=10))
            self.assertEqual(len(mirror.state['session']['loudness']), 1000)
            self.assertEqual(mirror.call_updates[-1]['call'], self.folder.name)
            before = (self.folder / 'media.json').stat().st_mtime_ns
            service.open_call(self.folder.name)
            service.media_jobs.tick()
            self.assertEqual((self.folder / 'media.json').stat().st_mtime_ns, before)
        finally:
            service.close()

    def test_startup_builds_video_preview_without_opening_recording(self):
        from service import CallService
        from settings import Recordings
        from test_service import Mirror

        source = self.root / 'video.mp4'
        write_media(source, 'aac', 'mpeg4', seconds=2)
        create_import(self.folder, identify(str(source)))
        data = imported(self.folder)
        data.update(stage='done', total=2, position=32000)
        with store(self.folder) as db:
            checkpoint(db, data)
        write_info(self.folder, dict(kind='video', title='Video', marked=False))
        write_transcript(self.folder, [])
        mirror = Mirror()
        service = CallService(Mock(), Mock(), mirror, recordings=Recordings(self.root, self.root / 'settings.json'))
        try:
            self.assertTrue(mirror.wait(lambda m: m.call_updates, timeout=10))
            self.assertEqual(mirror.call_updates[-1]['call'], self.folder.name)
            self.assertTrue(mirror.call_updates[-1]['frames'])
            self.assertTrue(read_media(self.folder)['loudness'])
        finally:
            service.close()

    def test_startup_and_folder_change_queue_only_eligible_calls_newest_first(self):
        from service import CallService
        from settings import Recordings
        from projects import Projects

        def call(day, parent=self.root):
            folder = parent / f'202612{day}-120000-123456789'
            folder.mkdir()
            write_media(folder / 'mic.wav', seconds=1, rate=16000)
            write_transcript(folder, [])
            return folder

        older, newer, cached, cloud = [call(day) for day in (10, 11, 12, 13)]
        self.assertEqual(build_media(cached), 0)
        silent = call(14)
        (silent / 'mic.wav').unlink()
        source = self.root / 'unfinished.wav'
        write_media(source)
        create_import(self.folder, identify(str(source)))
        projects = Projects(self.root)
        with projects.change() as data:
            projects.create(data, [older.name, newer.name], 'Project')
        other = self.root / 'other'
        other.mkdir()
        switched = call(15, other)
        from archive import files
        from file_audio import AWAY

        # Simulate a cloud placeholder by its metadata, without touching OneDrive.
        def cloud_files(folder):
            info = files(folder)
            if folder == cloud:
                info['mic.wav'] = Mock(st_size=info['mic.wav'].st_size, st_file_attributes=AWAY)
            return info

        with patch.object(MediaJobs, 'watch'), patch('archive.files', cloud_files), patch('media_jobs.files', cloud_files):
            service = CallService(Mock(), Mock(), Mock(), recordings=Recordings(self.root, self.root / 'settings.json'))
            try:
                self.assertEqual(service.media_jobs.pending, [newer, older])
                service.enqueue_missing_media()
                service.media_jobs.enqueue(cloud)
                self.assertEqual(service.media_jobs.pending, [newer, older])
                service.set_recordings(str(other))
                self.assertIn(switched, service.media_jobs.pending)
            finally:
                service.close()

    def test_cloud_import_source_is_skipped_until_locally_available(self):
        from file_audio import MediaError
        from service import CallService
        from settings import Recordings

        source = self.root / 'cloud.mp4'
        write_media(source, 'aac', 'mpeg4', seconds=1)
        create_import(self.folder, identify(str(source)))
        data = imported(self.folder)
        data.update(stage='done', total=1, position=16000)
        with store(self.folder) as db:
            checkpoint(db, data)
        write_transcript(self.folder, [])
        with patch.object(MediaJobs, 'watch'), patch('file_transcription.identify',
                side_effect=MediaError('offline', 'Cloud only')):
            service = CallService(Mock(), Mock(), Mock(), recordings=Recordings(self.root, self.root / 'settings.json'))
            try:
                jobs = service.media_jobs
                jobs.start = Mock()
                service.enqueue_missing_media()
                jobs.enqueue(self.folder)
                jobs.tick()
                self.assertEqual(jobs.pending, [])
                jobs.start.assert_not_called()
                with patch('file_transcription.identify', wraps=identify):
                    service.enqueue_missing_media()
                    self.assertEqual(jobs.pending, [self.folder])
                # The file can become cloud-only again between enqueue and processing.
                jobs.tick()
                jobs.start.assert_not_called()
                self.assertEqual(jobs.pending, [])
            finally:
                service.close()

    def test_partial_import_never_starts_decode(self):
        source = self.root / 'unfinished.wav'
        write_media(source)
        create_import(self.folder, identify(str(source)))
        with patch('recording_media.open_sound') as decode:
            self.assertEqual(build_media(self.folder), 0)
            decode.assert_not_called()
        self.assertFalse((self.folder / 'media.json').exists())

    def test_running_worker_updates_only_the_open_recording(self):
        from service import CallService
        from settings import Recordings
        from test_service import Mirror

        write_transcript(self.folder, [])
        mirror = Mirror()
        with patch.object(MediaJobs, 'watch'):
            service = CallService(Mock(), Mock(), mirror, recordings=Recordings(self.root, self.root / 'settings.json'))
        try:
            service.snapshot()
            service.open_call(self.folder.name)
            process = Mock()
            process.poll.return_value = None
            process.progress = dict(loudness=[.5] * 500 + [0.] * 500, loudness_ready=.5)
            service.media_jobs.start = Mock(return_value=process)
            service.media_jobs.tick()
            service.media_jobs.tick()
            self.assertEqual(mirror.state['session']['loudness_ready'], .5)
            self.assertEqual(mirror.state['session']['loudness'], process.progress['loudness'])
            service.media_progress(self.root / 'other', loudness=[], loudness_ready=0)
            self.assertEqual(mirror.state['session']['loudness_ready'], .5)
            self.assertFalse((self.folder / 'media.json').exists())
        finally:
            service.close()


class SchedulingTests(unittest.TestCase):
    def test_silent_import_finishes_without_recognition(self):
        from file_jobs import FileJobs
        from service import CallService
        from settings import Recordings
        from test_service import Mirror

        with workspace_temp() as root, patch.object(FileJobs, 'watch'):
            source = root / 'silence.wav'
            with wave.open(str(source), 'wb') as wav:
                wav.setparams((1, 2, RATE, 0, 'NONE', 'not compressed'))
                wav.writeframes(bytes(RATE * 2 * 2))
            mirror = Mirror()
            service = CallService(Mock(), Mock(), mirror, recordings=Recordings(root, root / 'settings.json'),
                                  file_settings=Mock(return_value={'diarization_models': True}))
            try:
                service.snapshot()
                folder = root / service.import_file(str(source))['call']
                service.file_jobs.start = Mock()
                service.file_jobs.tick()
                service.file_jobs.start.assert_not_called()
                self.assertTrue(mirror.wait(lambda m: bool(m.call_updates), timeout=10))
                service.file_jobs.tick()
                service.file_jobs.start.assert_not_called()
                self.assertEqual(service.file_jobs.last['state'], 'done')
                self.assertEqual(imported(folder)['stage'], 'done')
                self.assertEqual(imported(folder)['total'], 2)
                self.assertEqual(imported(folder)['done'], 2 * RATE)
                self.assertEqual(no_speech(folder), 'silence')
                self.assertEqual(describe(folder)['no_speech'], 'silence')
                self.assertTrue(mirror.wait(lambda m: m.call_updates[-1]['no_speech'] == 'silence', timeout=10))
            finally:
                service.close()

    def test_video_loudness_is_reported_before_recognition_and_frames_after(self):
        from file_jobs import FileJobs
        from service import CallService
        from settings import Recordings
        from test_service import Mirror

        with workspace_temp() as root, patch.object(FileJobs, 'watch'):
            source = root / 'video.mp4'
            write_media(source, 'aac', 'mpeg4', seconds=2)
            mirror = Mirror()
            service = CallService(Mock(), Mock(), mirror, recordings=Recordings(root, root / 'settings.json'),
                                  file_settings=Mock())
            try:
                service.snapshot()
                result = service.import_file(str(source))
                folder = root / result['call']
                process = Mock()
                process.poll.return_value = None
                service.file_jobs.start = Mock(return_value=process)
                service.media_jobs.work = Mock(wraps=service.work)
                service.file_jobs.tick()
                service.file_jobs.start.assert_not_called()
                self.assertTrue(mirror.wait(lambda m: bool(m.call_updates), timeout=10))
                cached = read_media(folder)
                self.assertEqual(len(cached['loudness']), 1000)
                self.assertEqual(cached['frames'], [])
                service.media_jobs.work.finish.assert_any_call(folder.name, 'loudness', 'done', None)
                values = []
                for update in service.media_jobs.work.add.call_args_list:
                    self.assertEqual(update.args, (folder.name, 'loudness'))
                    chunk = update.kwargs['loudness']
                    self.assertEqual(chunk['from'], len(values))
                    values.extend(chunk['values'])
                self.assertEqual(values, cached['loudness'])
                service.file_jobs.tick()
                service.file_jobs.start.assert_called_once()
                data = imported(folder)
                data.update(stage='done', total=2, position=32000)
                with store(folder) as db:
                    checkpoint(db, data)
                write_transcript(folder, [])
                process.poll.return_value = 0
                service.file_jobs.tick()
                self.assertTrue(mirror.wait(lambda m: bool(m.call_updates[-1]['frames']), timeout=10))
                self.assertEqual(read_media(folder)['loudness'], cached['loudness'])
                self.assertTrue(read_media(folder)['frames'])
            finally:
                service.close()

    def test_file_processing_preempts_media_and_defers_restart(self):
        from file_jobs import FileJobs
        from service import CallService
        from settings import Recordings

        with workspace_temp() as root, patch.object(MediaJobs, 'watch'), patch.object(FileJobs, 'watch'):
            folder = root / '20261218-120000-123456789'
            folder.mkdir()
            write_media(folder / 'mic.wav', seconds=1, rate=16000)
            write_transcript(folder, [])
            source = root / 'file.wav'
            write_media(source)
            service = CallService(Mock(), Mock(), Mock(), recordings=Recordings(root, root / 'settings.json'),
                                  file_settings=Mock())
            try:
                jobs = service.media_jobs
                process = Mock()
                process.poll.return_value = None
                jobs.start = Mock(return_value=process)
                jobs.tick()
                jobs.start.assert_called_once_with(folder)
                result = service.import_file(str(source))
                file_process = Mock()
                file_process.poll.return_value = None
                service.file_jobs.start = Mock(return_value=file_process)
                service.file_jobs.tick()
                process.kill.assert_called_once()
                file_process.send.assert_not_called()
                self.assertEqual(jobs.pending, [folder])
                imported_folder = root / result['call']
                jobs.start.assert_called_with(imported_folder)
                process.work = SimpleQueue()
                process.work.put(dict(job='loudness', at_s=.1, duration_s=2,
                                      loudness={'from': 0, 'values': [0., .001]}))
                service.file_jobs.tick()
                file_process.send.assert_not_called()
                process.work.put(dict(job='loudness', at_s=.2, duration_s=2,
                                      loudness={'from': 2, 'values': [.1]}))
                service.file_jobs.tick()
                file_process.send.assert_called_once()
                self.assertIs(jobs.process, process)
                process.kill.assert_called_once()
                self.assertEqual(read_media(imported_folder)['loudness'], [])

                def check_lock(job, **pieces):
                    with recording_lock(imported_folder) as free:
                        self.assertTrue(free)

                self.assertEqual(build_media(imported_folder, work=check_lock, before_transcription=True), 0)
                self.assertEqual(len(read_media(imported_folder)['loudness']), 1000)
                self.assertEqual(read_media(imported_folder)['frames'], [])
                process.poll.return_value = 0
                jobs.tick()
                service.file_jobs.tick()
                file_process.send.assert_called_once()
                jobs.tick()
                self.assertEqual(jobs.start.call_count, 2)
                data = imported(imported_folder)
                data['stage'] = 'done'
                with store(imported_folder) as db:
                    checkpoint(db, data)
                file_process.poll.return_value = 0
                service.file_jobs.tick()
                jobs.tick()
                self.assertEqual(jobs.start.call_count, 3)
            finally:
                service.close()

    def test_live_call_kills_work_and_defers_restart_until_saved(self):
        with workspace_temp() as folder, patch.object(MediaJobs, 'watch'):
            process = Mock()
            process.poll.return_value = None
            start = Mock(return_value=process)
            jobs = MediaJobs(threading.RLock(), Mock(), start=start)
            try:
                jobs.enqueue(folder)
                jobs.tick()
                start.assert_called_once()
                with jobs.live_start():
                    process.kill.assert_called_once()
                jobs.tick()
                self.assertEqual(start.call_count, 1)
                jobs.live = False
                jobs.tick()
                self.assertEqual(start.call_count, 2)
            finally:
                jobs.close()

    def test_edit_interrupts_cache_write_and_requeues(self):
        with workspace_temp() as folder, patch.object(MediaJobs, 'watch'):
            process = Mock()
            process.poll.return_value = None
            jobs = MediaJobs(threading.RLock(), Mock(), start=Mock(return_value=process))
            try:
                jobs.enqueue(folder)
                jobs.tick()
                with jobs.edit(folder):
                    jobs.tick()
                    self.assertIsNone(jobs.process)
                jobs.tick()
                self.assertIs(jobs.process, process)
            finally:
                jobs.close()

    def test_busy_recording_is_retried_after_lock_released(self):
        with workspace_temp() as folder, patch.object(MediaJobs, 'watch'):
            process = Mock()
            process.poll.return_value = None
            report = Mock()
            jobs = MediaJobs(threading.RLock(), report, start=Mock(return_value=process))
            try:
                jobs.enqueue(folder)
                jobs.tick()
                process.poll.return_value = 2
                jobs.tick()
                self.assertEqual(jobs.pending, [folder])
                report.assert_not_called()
                process.poll.return_value = None
                jobs.tick()
                self.assertEqual(jobs.start.call_count, 2)
            finally:
                jobs.close()
