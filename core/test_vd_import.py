import json
import unittest
from unittest.mock import patch

from archive import list_calls
from demo import invent_vd
from file_audio import MediaError
from projects import Projects
from service import CallService, CommandError
from settings import Recordings
from test_service import Mirror
from session import load_utterances
from test_session import workspace_temp
import vd_import


class VdImportTests(unittest.TestCase):
    """Every record here is invented."""

    def setUp(self):
        self.root = self.enterContext(workspace_temp())
        self.vd = invent_vd(self.root / 'vd')
        self.recordings = self.root / 'recordings'
        self.before = self.files()

    def files(self):
        return {str(path): (path.stat().st_mtime_ns, path.read_bytes()) for path in self.vd.rglob('*') if path.is_file()}

    def service(self, vd=True):
        mirror = Mirror()
        recordings = Recordings(self.recordings, self.root / 'personal.json')
        service = CallService(None, None, mirror, recordings=recordings, vd_workspace=self.vd if vd else None)
        self.addCleanup(service.close)
        service.snapshot()
        return service, mirror

    def test_moves_text_speakers_source_notes_and_project(self):
        report = vd_import.run(self.vd, self.recordings)
        self.assertEqual((report['moved'], report['before'], report['projects']), (2, 0, 1))
        self.assertEqual(report['folder'], str(self.vd))
        self.assertEqual([item['title'] for item in report['failed']], ['speech-broken'])
        self.assertEqual([item['title'] for item in report['notes']], ['Разбор маршрута'])
        calls = {call['title']: call for call in list_calls(self.recordings)}
        lecture = calls['Лекция про карты']
        self.assertEqual((lecture['kind'], lecture['duration_s']), ('audio', 40))
        self.assertTrue(lecture['from_file'])
        self.assertEqual(lecture['file']['state'], 'done')
        self.assertIsNone(lecture['file']['source']['error'])  # Plays as our own import.
        self.assertEqual(calls['Разбор маршрута']['file']['source']['error']['code'], 'missing')
        folder = self.recordings / lecture['id']
        rows = load_utterances(folder / 'session.json')
        self.assertEqual([(r['speaker_id'], r['speaker']) for r in rows], [(1, 'Лектор'), (2, 'Собеседник 2'), (1, 'Лектор')])
        self.assertIsNone(rows[2]['end'])  # -1 in VD: the end is unknown, it is not invented.
        self.assertEqual((folder / vd_import.NOTES).read_text(encoding='utf-8'), '# Горизонтали\n')
        projects = Projects(self.recordings).read()
        self.assertEqual(projects[0]['title'], 'Курс по картам')
        self.assertEqual(projects[0]['calls'], [calls['Разбор маршрута']['id'], lecture['id']])  # VD order.
        self.assertEqual(self.files(), self.before)

    def test_records_keep_their_day(self):
        vd_import.run(self.vd, self.recordings)
        days = sorted(call['started'][:10] for call in list_calls(self.recordings))
        self.assertEqual(len(set(days)), 2)

    def test_second_run_adds_only_new_records(self):
        vd_import.run(self.vd, self.recordings)
        again = vd_import.run(self.vd, self.recordings)
        self.assertEqual((again['moved'], again['before'], again['projects']), (0, 2, 0))
        self.assertEqual(len(list_calls(self.recordings)), 2)
        (self.vd / 'output' / 'speech-new').mkdir()
        (self.vd / 'output' / 'speech-new' / 'manifest.json').write_text(
            json.dumps({'video': str(self.vd / 'new.mp3'), 'processed_duration': 5}), encoding='utf-8')
        (self.vd / 'output' / 'speech-new' / 'transcript.json').write_text(
            json.dumps([{'start': 0, 'end': 2, 'text': 'Новая выдуманная запись.'}]), encoding='utf-8')
        third = vd_import.run(self.vd, self.recordings)
        self.assertEqual((third['moved'], third['before']), (1, 2))
        self.assertEqual(len(list_calls(self.recordings)), 3)
        self.assertEqual(len(Projects(self.recordings).read()), 1)

    def test_cloud_only_file_is_not_moved_and_said_so(self):
        real = vd_import.vd_library.local_attributes

        def cloud(path, **kwargs):
            if path.name == 'speech.json':
                raise MediaError('offline', 'only in the cloud')
            return real(path, **kwargs)

        with patch('vd_library.local_attributes', side_effect=cloud):
            report = vd_import.run(self.vd, self.recordings)
        failed = {item['title']: item['reason'] for item in report['failed']}
        self.assertEqual(failed['Лекция про карты'], 'Файл только в облаке: speech.json')
        self.assertEqual(report['moved'], 1)
        self.assertEqual(report['projects'], 0)  # It waits for all its records.
        self.assertIn('Курс по картам', failed)
        later = vd_import.run(self.vd, self.recordings)
        self.assertEqual((later['moved'], later['projects']), (1, 1))  # Once it is downloaded, it is moved.
        self.assertEqual(len(Projects(self.recordings).read()[0]['calls']), 2)

    def test_lost_ledger_does_not_double_records(self):
        vd_import.run(self.vd, self.recordings)
        (self.recordings / vd_import.LEDGER).write_text('{broken', encoding='utf-8')
        again = vd_import.run(self.vd, self.recordings)
        self.assertEqual((again['moved'], again['before'], again['projects']), (0, 2, 0))
        self.assertEqual(len(list_calls(self.recordings)), 2)
        self.assertEqual(len(Projects(self.recordings).read()), 1)

    def test_record_without_transcript_waits(self):
        folder = self.vd / 'output' / 'speech-running'
        folder.mkdir()
        (folder / 'manifest.json').write_text(json.dumps({'video': str(self.vd / 'x.mp4')}), encoding='utf-8')
        report = vd_import.run(self.vd, self.recordings)
        failed = {item['title']: item['reason'] for item in report['failed']}
        self.assertEqual(failed['x.mp4'], 'Расшифровки ещё нет.')

    def test_recordings_inside_vd_are_refused(self):
        with self.assertRaises(ValueError):
            vd_import.run(self.vd, self.vd / 'output' / 'mine')
        self.assertEqual(self.files(), self.before)

    def test_moved_file_without_known_size_can_be_found(self):
        from file_audio import match
        found = dict(path='C:\\a.mp4', size=5, mtime_ns=7)
        self.assertEqual(match(dict(path='C:\\old.mp4', size=None, mtime_ns=None), found), found)
        with self.assertRaises(MediaError):
            match(dict(path='C:\\a.mp4', size=4, mtime_ns=7), found)

    def test_failed_write_leaves_no_half_record(self):
        real = vd_import.write_new

        def fail(path, data):
            if path.name == 'session.json':
                raise OSError('disk')
            real(path, data)

        with patch('vd_import.write_new', fail):
            report = vd_import.run(self.vd, self.recordings)
        self.assertEqual(report['moved'], 0)
        self.assertEqual(list_calls(self.recordings), [])
        self.assertEqual(vd_import.read_ledger(self.recordings)['records'], {})

    def test_default_workspace_from_local_appdata_and_config(self):
        self.assertIsNone(vd_import.default_workspace({}, lambda: None))
        appdata = self.root / 'appdata'
        app = appdata / 'Programs' / 'VideoDescriptor' / 'windows-app'
        (app / 'runtime' / 'workspace').mkdir(parents=True)
        self.assertEqual(vd_import.default_workspace({'LOCALAPPDATA': str(appdata)}, lambda: None), app / 'runtime' / 'workspace')
        config = self.root / 'other.json'
        config.write_text(json.dumps({'records_directory': str(self.vd)}), encoding='utf-8')
        self.assertEqual(vd_import.default_workspace({'LOCALAPPDATA': str(appdata), 'VIDEO_DESCRIPTOR_CONFIG': str(config)}, lambda: None), self.vd)

    def test_default_workspace_where_the_installer_put_it(self):
        # Installed to another drive: LOCALAPPDATA has nothing, the uninstall entry knows the folder.
        chosen = self.root / 'D' / 'Programs' / 'VideoDescriptor'
        workspace = chosen / 'windows-app' / 'runtime' / 'workspace'
        workspace.mkdir(parents=True)
        appdata = self.root / 'empty-appdata'
        appdata.mkdir()
        self.assertEqual(vd_import.default_workspace({'LOCALAPPDATA': str(appdata)}, lambda: chosen), workspace)
        self.assertIsNone(vd_import.default_workspace({'LOCALAPPDATA': str(appdata)}, lambda: None))

    def test_service_offers_once_imports_and_opens(self):
        service, mirror = self.service()
        self.assertEqual(mirror.state['vd_import'], {'found': True, 'offered': False})
        result = service.import_vd().result(30)
        self.assertTrue(result['changed'])
        self.assertEqual(result['report']['moved'], 2)
        self.assertEqual(mirror.state['vd_import'], {'found': True, 'offered': True})
        service.list_calls()
        project = next(call for call in mirror.state['calls'] if call['kind'] == 'project')
        lecture = next(item for item in project['items'] if item['title'] == 'Лекция про карты')
        service.open_call(lecture['id'])
        session = mirror.state['session']
        self.assertEqual([(s['id'], s['name']) for s in session['speakers']], [(1, 'Лектор'), (2, 'Собеседник 2')])
        self.assertFalse(session['read_only'])
        self.assertTrue(service.rename_speaker(2, 'Студент'))  # Our own record now: it can be corrected.
        self.assertEqual(self.files(), self.before)

    def test_import_queues_available_record_and_waits_during_live_call(self):
        with patch('media_jobs.MediaJobs.watch'):
            service, mirror = self.service()
        jobs = service.media_jobs
        with jobs.live_start():
            result = service.import_vd().result(30)
            self.assertEqual(result['report']['moved'], 2)
            expected = set(vd_import.read_ledger(self.recordings)['records'].values())
            skipped = {item['call'] for item in mirror.work_updates
                       if item['state'] == 'skipped' and item['reason'] == 'missing'}
            self.assertEqual(len(skipped), 1)
            self.assertEqual({folder.name for folder in jobs.pending}, expected - skipped)
            self.assertEqual(len(jobs.pending), 1)
            jobs.tick()
            self.assertIsNone(jobs.process)
            self.assertEqual(len(jobs.pending), 1)
            service.import_vd().result(30)
            self.assertEqual(len(jobs.pending), 1)

    def test_decline_and_no_vd(self):
        service, mirror = self.service()
        service.decline_vd()
        self.assertEqual(mirror.state['vd_import'], {'found': True, 'offered': True})
        self.assertEqual(list_calls(self.recordings), [])
        other, quiet = self.service(vd=False)
        self.assertIsNone(quiet.state['vd_import'])
        with self.assertRaises(CommandError):
            other.import_vd()


if __name__ == '__main__':
    unittest.main()
