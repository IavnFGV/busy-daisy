import json
from pathlib import Path
import unittest
import threading
import time
from unittest.mock import patch

from archive import erase
from demo import DEVICES, DemoSession
from diarization import default_speaker
from file_transcription import checkpoint, create_import, state_of, store
from minutes_models import ModelError, Stopped
from projects import Projects
from recording_info import write_info
from recording_media import write_media
from segment import RATE
from service import CallService, CommandError
from session import recording_lock, write_transcript
from settings import Recordings
from test_service import Mirror
from test_session import workspace_temp
import words


class ProjectTests(unittest.TestCase):
    def setUp(self):
        self.root = self.enterContext(workspace_temp())
        self.recordings = Recordings(self.root / 'calls', self.root / 'settings.json')
        self.mirror = Mirror()
        self.service = CallService(lambda _: self.fail('Живой звук не нужен'), lambda: {}, self.mirror,
                                   recordings=self.recordings, remove=erase)
        self.addCleanup(self.service.close)
        self.service.snapshot()
        self.serial = 0

    def call(self, title='Курс 1', duration=10.25, people=((1, 'Марта'), (2, 'Собеседник 2'))):
        self.serial += 1
        name = f'20261218-120000-{self.serial:09d}'
        folder = self.recordings.folder / name
        folder.mkdir(parents=True)
        rows = []
        for key, (speaker, label) in enumerate(people):
            row = default_speaker(dict(utterance_id=key, track='system', start=key + .5, end=key + 1.,
                                       speech_start=key + .5, speech_end=key + 1., text=f'Выдумано {key}',
                                       words=[dict(text=f'Выдумано {key}', start=key + .5, end=key + 1.)],
                                       failed_chunks=0, empty_chunks=0))
            row.update(speaker_id=speaker, speaker=label, speaker_level='certain')
            rows.append(row)
        write_transcript(folder, rows)
        write_info(folder, dict(title=title, kind='call', marked=False, length_s=duration))
        write_media(folder, dict(parts=[[speaker, 1 / len(people)] for speaker, _ in people], loudness=[], frames=[]))
        return name

    def create(self, calls, title=None):
        self.service.command('create_project', dict(calls=calls, title=title))
        return next(c['id'] for c in self.mirror.state['calls'] if c['kind'] == 'project')

    def view(self, project):
        self.service.list_calls()
        return next(c for c in self.mirror.state['calls'] if c['id'] == project)

    def refuse(self, code, command, **args):
        with self.assertRaises(CommandError) as error:
            self.service.command(command, args)
        self.assertEqual(error.exception.code, code)

    def queue_model(self, answers):
        asked = []
        info = dict(id='ollama', name='Ollama', provider='ollama', model='fake', place='local', address='127.0.0.1', key=None)
        class Model:
            address = info['address']
            def ask(self, rules, text, request):
                asked.append(text)
                answer = answers.pop(0)
                if isinstance(answer, Exception):
                    raise answer
                if callable(answer):
                    answer = answer(request)
                return answer, 0, 0
            def cost(self, *_):
                return 0
        self.enterContext(patch.object(self.service.connections, 'describe', return_value=info))
        self.enterContext(patch.object(self.service.connections, 'open', return_value=Model()))
        self.enterContext(patch.object(self.service.connections, 'allow'))
        self.enterContext(patch.object(self.service, 'paid'))
        return asked, dict(provider='ollama', model='fake', address='127.0.0.1', place='local')

    def queue_states(self):
        return [item['state'] for item in self.service.state['minutes_queue']]

    def join_queue(self):
        self.service.queue_thread.join(8)
        self.assertFalse(self.service.queue_thread.is_alive())

    def test_minutes_queue_skips_saved_and_continues_after_failure(self):
        empty = dict(topics=[], questions=[], decisions=[], actions=[])
        asked, model = self.queue_model([empty, ModelError('internal', 'Сбой', retry=False), empty])
        calls = [self.call() for _ in range(4)]
        saved = self.recordings.folder / calls[0] / 'minutes.json'
        saved.write_text('{}', encoding='utf-8')
        self.service.start_minutes_queue(calls, **model)
        self.join_queue()
        self.assertEqual(self.queue_states(), ['skipped', 'done', 'failed', 'done'])
        self.assertEqual(len(asked), 3)
        self.assertEqual(saved.read_text(encoding='utf-8'), '{}')
        self.assertTrue((self.recordings.folder / calls[3] / 'minutes.json').exists())

    def test_language_changes_the_reasons_of_the_queue_while_it_works(self):
        self.addCleanup(words.choose, words.language)
        words.choose('ru')
        entered, gate = threading.Event(), threading.Event()
        def slow(request):
            entered.set()
            gate.wait(8)
            return dict(topics=[], questions=[], decisions=[], actions=[])
        _, model = self.queue_model([slow])
        calls = [self.call() for _ in range(2)]
        (self.recordings.folder / calls[0] / 'minutes.json').write_text('{}', encoding='utf-8')
        def reason():
            return self.mirror.state['minutes_queue'][0]['reason']
        try:
            self.service.start_minutes_queue(calls, **model)
            self.assertTrue(entered.wait(8))
            self.assertEqual(words.phrases('ru')['core.queue.minutes-exist'], reason())
            self.service.command('language', dict(language='en'))
            self.assertEqual(words.phrases('en')['core.queue.minutes-exist'], reason())
            self.assertEqual(self.queue_states(), ['skipped', 'running'])
        finally:
            gate.set()
        self.join_queue()
        self.assertEqual(self.queue_states(), ['skipped', 'done'])

    def test_language_changes_a_missing_recording_of_a_project(self):
        self.addCleanup(words.choose, words.language)
        words.choose('ru')
        calls = [self.call(), self.call()]
        project = self.create(calls)
        erase(self.recordings.folder / calls[0])
        self.service.command('open_project', dict(project=project))
        self.service.command('list_calls', {})
        for language in ('en', 'ru'):
            self.service.command('language', dict(language=language))
            listed = next(c for c in self.mirror.state['calls'] if c['id'] == project)
            for items in (self.mirror.state['session']['items'], listed['items']):
                self.assertEqual(words.phrases(language)['core.record.unavailable'], items[0]['error'])

    def test_minutes_queue_preserves_protocol_created_during_request(self):
        call = self.call()
        saved = self.recordings.folder / call / 'minutes.json'
        def answered(request):
            saved.write_text('{}', encoding='utf-8')
            return dict(topics=[], questions=[], decisions=[], actions=[])
        asked, model = self.queue_model([answered])
        self.service.start_minutes_queue([call], **model)
        self.join_queue()
        self.assertEqual(self.queue_states(), ['skipped'])
        self.assertEqual(len(asked), 1)
        self.assertEqual(saved.read_text(encoding='utf-8'), '{}')

    def test_minutes_queue_consent_required_for_cloud(self):
        calls = [self.call(), self.call()]
        empty = dict(topics=[], questions=[], decisions=[], actions=[])
        asked, model = self.queue_model([empty])
        model.update(provider='gemini', place='cloud')
        self.service.connections.describe.return_value.update(place='cloud', id='gemini', key='none')
        self.refuse('no_consent', 'start_minutes_queue', calls=calls, **model)
        self.refuse('no_key', 'start_minutes_queue', calls=calls, consent=True, **model)
        self.assertEqual(self.queue_states(), [])
        self.service.connections.open.assert_not_called()
        self.service.connections.describe.return_value.update(key='saved')
        self.service.start_minutes_queue(calls[:1], consent=True, **model)
        self.join_queue()
        self.assertEqual(self.queue_states(), ['done'])
        self.refuse('no_consent', 'start_minutes_queue', calls=calls[1:], **model)
        self.assertEqual(len(asked), 1)

    def test_minutes_queue_waits_for_call_and_stop(self):
        asked, model = self.queue_model([])
        calls = [self.call(), self.call()]
        with patch.object(self.service, 'list_calls'), patch.object(CallService, 'active', new_callable=unittest.mock.PropertyMock, return_value=True):
            self.service.start_minutes_queue(calls, **model)
            self.service.stop_minutes_queue(calls[0])
            self.assertEqual(self.queue_states(), ['stopped', 'waiting'])
            self.service.stop_minutes_queue()
            self.join_queue()
        self.assertEqual(self.queue_states(), ['stopped', 'stopped'])
        self.assertEqual(asked, [])

    def test_minutes_queue_removes_running_record_and_continues(self):
        empty = dict(topics=[], questions=[], decisions=[], actions=[])
        started = threading.Event()
        def interrupted(request):
            started.set()
            until = time.monotonic() + 5
            while time.monotonic() < until:
                if self.service.queue_keeper.closed:
                    raise Stopped
                time.sleep(.01)
            raise AssertionError('Request was not stopped')
        asked, model = self.queue_model([interrupted, empty])
        calls = [self.call(), self.call()]
        self.service.start_minutes_queue(calls, **model)
        self.assertTrue(started.wait(5))
        self.service.stop_minutes_queue(calls[0])
        self.join_queue()
        self.assertEqual(self.queue_states(), ['stopped', 'done'])
        self.assertEqual(len(asked), 2)
        self.assertFalse((self.recordings.folder / calls[0] / 'minutes.json').exists())

    def test_minutes_queue_resumes_after_live_call(self):
        empty = dict(topics=[], questions=[], decisions=[], actions=[])
        started = threading.Event()
        def interrupted(request):
            started.set()
            until = time.monotonic() + 5
            while time.monotonic() < until:
                if self.service.queue_keeper.closed:
                    raise Stopped
                time.sleep(.01)
            raise AssertionError('Request was not stopped')
        asked, model = self.queue_model([interrupted, empty, empty])
        calls = [self.call(), self.call()]
        self.service.open_session = lambda _: DemoSession(self.recordings.folder, pace=1)
        self.service.list_devices = lambda: DEVICES
        self.service.refresh_devices()
        self.service.start_minutes_queue(calls, **model)
        self.assertTrue(started.wait(5))
        self.service.start(mic='1', system='2')
        self.assertTrue(self.mirror.wait(lambda mirror: mirror.state['minutes_queue'][0]['state'] == 'waiting'))
        self.assertEqual(len(asked), 1)
        self.service.stop()
        self.assertTrue(self.mirror.wait(lambda mirror: mirror.state['session']['phase'] == 'done'))
        self.join_queue()
        self.assertEqual(self.queue_states(), ['done', 'done'])
        self.assertEqual(len(asked), 3)

    def test_create_natural_order_common_title_and_reload(self):
        ten, two, one = [self.call(f'Курс {n}') for n in (10, 2, 1)]
        project = self.create([ten, two, one])
        view = self.view(project)
        self.assertEqual(view['title'], 'Курс')
        self.assertEqual([i['id'] for i in view['items']], [one, two, ten])
        self.assertEqual(view['duration_s'], 30.75)
        self.assertEqual(view['length_s'], 30)
        self.assertIs(type(view['items'][0]['length_s']), int)
        self.assertEqual(len(self.mirror.state['calls']), 1)
        saved = Projects(self.recordings.folder).read()[0]
        self.assertEqual(saved['calls'], [one, two, ten])
        self.assertFalse((self.recordings.folder / 'projects.json.part').exists())

    def test_no_common_title_and_date_tie_break(self):
        first, second = self.call('Альфа'), self.call('Бета')
        project = self.create([second, first])
        self.assertEqual(self.view(project)['title'], 'Альфа')
        self.assertEqual([i['id'] for i in self.view(project)['items']], [first, second])

    def test_membership_is_exclusive_and_validation_is_atomic(self):
        one, two = self.call(), self.call('Курс 2')
        self.create([one])
        self.refuse('call_in_project', 'create_project', calls=[two, one])
        self.refuse('bad_arguments', 'create_project', calls=[two, two])
        self.refuse('unknown_call', 'create_project', calls=['../outside'])
        self.assertEqual(len(Projects(self.recordings.folder).read()), 1)
        self.assertIn(two, [c['id'] for c in self.mirror.state['calls']])

    def test_rename_append_remove_reorder_and_dissolve(self):
        one, two, three = [self.call(f'Курс {n}') for n in (1, 2, 3)]
        project = self.create([two, one])
        self.service.command('rename_project', dict(project=project, title=' Лекция '))
        self.service.command('add_to_project', dict(project=project, calls=[three]))
        self.service.command('move_in_project', dict(project=project, call=three, index=0))
        self.assertEqual([i['id'] for i in self.view(project)['items']], [three, one, two])
        self.assertEqual(self.view(project)['title'], 'Лекция')
        self.service.command('remove_from_project', dict(project=project, call=one))
        self.assertTrue((self.recordings.folder / one / 'session.json').exists())
        self.assertIn(one, [c['id'] for c in self.mirror.state['calls']])
        self.service.command('dissolve_project', dict(project=project))
        self.assertEqual({c['id'] for c in self.mirror.state['calls']}, {one, two, three})

    def test_bad_arguments_leave_project_unchanged(self):
        one = self.call()
        project = self.create([one])
        for index in (-1, 1, True, 1.5):
            self.refuse('bad_arguments', 'move_in_project', project=project, call=one, index=index)
        self.refuse('bad_title', 'rename_project', project=project, title=' ')
        self.refuse('unknown_call', 'remove_from_project', project=project, call='absent')
        self.refuse('unknown_project', 'open_project', project='../outside')
        self.assertEqual([i['id'] for i in self.view(project)['items']], [one])

    def test_open_keeps_local_timestamps_and_stable_links_after_reorder(self):
        one, two = self.call(duration=10.25), self.call('Курс 2', duration=20.5)
        project = self.create([one, two])
        self.service.open_project(project)
        session = self.mirror.state['session']
        rows = list(session['utterances'].values())
        self.assertEqual(session['elapsed_s'], 30.75)
        self.assertEqual([i['start_s'] for i in session['items']], [0, 10.25])
        self.assertEqual(rows[2]['call'], two)
        self.assertEqual(rows[2]['utterance'], 0)
        self.assertEqual(rows[2]['parts'][0]['start'], .5)
        link = rows[2]['id']
        self.service.move_in_project(project, two, 0)
        row = self.mirror.state['session']['utterances'][link]
        self.assertEqual((row['call'], row['utterance'], row['start_s'], row['parts'][0]['start']), (two, 0, 0, .5))
        self.service.snapshot()
        self.assertIn(link, self.mirror.state['session']['utterances'])

    def test_people_names_merge_but_unnamed_people_do_not(self):
        one = self.call()
        two = self.call('Курс 2', people=((7, 'Марта'), (2, 'Собеседник 2')))
        project = self.create([one, two])
        listed = self.view(project)
        self.assertEqual(listed['parts'][0]['parts'][0][0], listed['parts'][1]['parts'][0][0])
        self.assertEqual(len(listed['speakers']), 3)
        self.service.open_project(project)
        session = self.mirror.state['session']
        parts = [u['parts'][0] for u in session['utterances'].values()]
        self.assertEqual(parts[0]['speaker'], parts[2]['speaker'])
        self.assertNotEqual(parts[1]['speaker'], parts[3]['speaker'])
        self.assertEqual([p['label'] for p in parts], ['Марта', 'Собеседник 2, запись 1', 'Марта', 'Собеседник 2, запись 2'])
        self.assertEqual(len(session['speakers']), 3)
        self.assertEqual(session['parts'][0]['parts'][0][0], session['parts'][1]['parts'][0][0])
        before = {u['id']: u['parts'][0]['speaker'] for u in session['utterances'].values()}
        self.service.move_in_project(project, two, 0)
        after = {u['id']: u['parts'][0]['speaker'] for u in self.mirror.state['session']['utterances'].values()}
        self.assertEqual(before, after)

    def test_microphone_and_manually_named_me_are_one_person(self):
        one = self.call(people=((0, 'Я'),))
        two = self.call('Курс 2', people=((None, 'Я'),))
        folder = self.recordings.folder / two
        data = json.loads((folder / 'session.json').read_text(encoding='utf-8'))
        data['utterances'][0]['track'] = 'mic'
        (folder / 'session.json').write_text(json.dumps(data), encoding='utf-8')
        project = self.create([one, two])
        self.service.open_project(project)
        self.assertEqual(len(self.mirror.state['session']['speakers']), 1)

    def test_missing_recording_retains_its_duration_and_transcript_errors_are_local(self):
        one, two = self.call(duration=15.5), self.call('Курс 2')
        project = self.create([one, two])
        erase(self.recordings.folder / one)
        self.service.open_project(project)
        session = self.mirror.state['session']
        self.assertTrue(session['items'][0]['missing'])
        self.assertEqual(session['items'][1]['start_s'], 15.5)
        self.assertEqual(len(session['utterances']), 2)
        (self.recordings.folder / two / 'session.json').write_text('{', encoding='utf-8')
        self.service.open_project(project)
        self.assertIn('error', self.mirror.state['session']['items'][1])

    def test_deleted_member_detaches_and_original_file_is_untouched(self):
        one, two = self.call(), self.call('Курс 2')
        original = self.root / 'original.wav'
        original.write_bytes(b'invented')
        project = self.create([one, two])
        self.service.open_project(project)
        self.service.delete_call(one)
        self.assertEqual([i['id'] for i in self.view(project)['items']], [two])
        self.assertEqual(self.mirror.state['session']['duration_s'], 10.25)
        self.assertTrue(original.exists())

    def test_delete_with_calls_recycles_only_members_and_closes_project(self):
        one, two, outside = self.call(), self.call('Курс 2'), self.call('Другое')
        project = self.create([one, two])
        self.service.open_project(project)
        removed = []
        def recycle(folder):
            removed.append(folder.name)
            erase(folder)
        self.service.remove = recycle
        self.service.command('delete_project_with_calls', dict(project=project))
        self.assertEqual(removed, [one, two])
        self.assertEqual([c['id'] for c in self.mirror.state['calls']], [outside])
        self.assertIsNone(self.mirror.state['session'])

    def test_delete_preflights_busy_member(self):
        one, two = self.call(), self.call('Курс 2')
        project = self.create([one, two])
        with recording_lock(self.recordings.folder / two):
            self.refuse('busy', 'delete_project_with_calls', project=project)
        self.assertTrue((self.recordings.folder / one).exists())
        self.assertTrue((self.recordings.folder / two).exists())

    def test_partial_delete_failure_keeps_remaining_members(self):
        one, two = self.call(), self.call('Курс 2')
        project = self.create([one, two])
        def remove(folder):
            if folder.name == two:
                raise OSError('invented')
            erase(folder)
        self.service.remove = remove
        self.refuse('storage', 'delete_project_with_calls', project=project)
        self.assertEqual([i['id'] for i in self.view(project)['items']], [two])

    def test_corrupt_projects_are_not_overwritten(self):
        one = self.call()
        path = self.recordings.folder / 'projects.json'
        path.write_text('{broken', encoding='utf-8')
        self.refuse('storage', 'create_project', calls=[one])
        self.assertTrue(self.service.command('list_calls', {}))  # Every recording by itself (#303).
        self.refuse('storage', 'delete_call', call=one)
        self.assertEqual(path.read_text(encoding='utf-8'), '{broken')
        self.assertTrue((self.recordings.folder / one).exists())

    def test_atomic_replace_failure_preserves_previous_project(self):
        one = self.call()
        project = self.create([one])
        path = self.recordings.folder / 'projects.json'
        before = path.read_bytes()
        with patch.object(Path, 'replace', side_effect=OSError('invented')):
            self.refuse('storage', 'rename_project', project=project, title='Новое')
        self.assertEqual(path.read_bytes(), before)
        self.assertEqual(self.view(project)['title'], 'Курс 1')

    def test_empty_project_stays_available_until_dissolved(self):
        one = self.call()
        project = self.create([one])
        self.service.remove_from_project(project, one)
        self.service.open_project(project)
        self.assertEqual(self.mirror.state['session']['length_s'], 0)
        self.assertEqual(self.mirror.state['session']['items'], [])
        self.service.dissolve_project(project)
        self.assertIsNone(self.mirror.state['session'])

    def test_project_read_only_blocks_speaker_edits_and_cloud_minutes(self):
        project = self.create([self.call()])
        self.service.open_project(project)
        self.refuse('project_read_only', 'rename_speaker', speaker=1, name='Олег')
        self.refuse('project_read_only', 'assign_speaker', utterance=0, offset=0, new=True)
        self.refuse('project_read_only', 'start_minutes', provider='gemini', consent=True)
        self.assertIsNone(self.service.keeper)
        self.service.refresh_file()

    def test_unfinished_import_opens_without_stopping_or_changing_queue(self):
        one = self.call()
        folder = self.recordings.folder / one
        source = dict(path=str(self.root / 'invented-missing.mp4'), size=42, mtime_ns=1)
        create_import(folder, source)
        with store(folder) as db:
            state = state_of(db)
            state.update(stage='speech', done=3 * RATE, total=20)
            row = json.loads((folder / 'session.json').read_text(encoding='utf-8'))['utterances'][0]
            checkpoint(db, state, [row])
        project = self.create([one])
        before = list(self.service.state['file_jobs'])
        self.service.open_project(project)
        session = self.mirror.state['session']
        self.assertEqual(len(session['utterances']), 1)
        self.assertEqual(session['length_s'], 20)
        self.assertEqual(session['items'][0]['file']['stage'], 'speech')
        self.assertEqual(before, self.service.state['file_jobs'])

    def test_project_refreshes_at_import_checkpoint_without_duplicate_links(self):
        one = self.call()
        folder = self.recordings.folder / one
        create_import(folder, dict(path=str(self.root / 'invented-missing.mp4'), size=42, mtime_ns=1))
        rows = json.loads((folder / 'session.json').read_text(encoding='utf-8'))['utterances']
        with store(folder) as db:
            state = state_of(db)
            state.update(stage='speech', done=3 * RATE, total=20)
            checkpoint(db, state, rows[:1])
        project = self.create([one])
        self.service.state['file_jobs'] = [dict(call=one, state='running', stage='speech', processed_s=3)]
        self.service.open_project(project)
        self.assertEqual(len(self.mirror.state['session']['utterances']), 1)
        self.assertEqual(self.mirror.state['session']['items'][0]['file']['state'], 'running')
        with store(folder) as db:
            state.update(done=4 * RATE)
            checkpoint(db, state, rows[1:])
        self.service.state['file_jobs'][0]['processed_s'] = 4
        self.service.refresh_file()
        self.assertEqual(len(self.mirror.state['session']['utterances']), 2)
        shown = self.service.session
        self.service.refresh_file()
        self.assertIs(self.service.session, shown)

    def test_project_open_does_not_replace_a_call_started_during_disk_read(self):
        from projects import ProjectSession

        project = self.create([self.call()])
        def opening(root, view):
            session = ProjectSession(root, view)
            self.service.state['session'] = dict(id='invented-live', phase='live')
            return session
        try:
            with patch('service.ProjectSession', side_effect=opening):
                self.refuse('busy', 'open_project', project=project)
            self.assertEqual(self.service.state['session']['id'], 'invented-live')
        finally:
            self.service.state['session'] = None

    def test_unavailable_recording_does_not_open_cloud_files(self):
        one = self.call()
        project = self.create([one])
        import projects

        with patch.object(projects, 'PastSession', side_effect=AssertionError('Облако не читаем')):
            with patch('service.list_calls', return_value=[]):
                self.service.open_project(project)
        self.assertTrue(self.mirror.state['session']['items'][0]['missing'])

    def test_cloud_recording_is_not_read(self):
        import archive

        one = self.call()
        project = self.create([one])
        call = archive.describe(self.recordings.folder / one)
        call['away'] = True
        with patch('projects.PastSession', side_effect=AssertionError('Облако не читаем')):
            with patch('service.list_calls', return_value=[call]):
                self.service.open_project(project)
        self.assertTrue(self.mirror.state['session']['items'][0]['away'])
        self.assertEqual(self.mirror.state['session']['utterances'], {})

    def test_media_ready_updates_project_with_local_envelope_and_global_speaker(self):
        one = self.call(people=((4, 'Марта'),))
        project = self.create([one])
        with patch.object(self.service.media_jobs, 'enqueue'):
            self.service.open_project(project)
        write_media(self.recordings.folder / one, dict(parts=[[4, 1]], frames=[], loudness=[.5] * 1000))
        self.service.media_ready(self.recordings.folder / one)
        session = self.mirror.state['session']
        self.assertEqual(session['items'][0]['loudness'], [.5] * 1000)
        speaker = session['speakers'][0]['id']
        self.assertEqual(session['parts'][0]['parts'], [[speaker, 1]])

    def test_project_open_cannot_replace_live_session(self):
        project = self.create([self.call()])
        self.service.state['session'] = dict(id='invented-live', phase='live')
        self.refuse('busy', 'open_project', project=project)
        self.service.state['session'] = None

    def test_project_lock_serializes_other_copies(self):
        project = self.create([self.call()])
        with recording_lock(self.recordings.folder):
            self.refuse('busy', 'rename_project', project=project, title='Новое')
        self.assertEqual(self.view(project)['title'], 'Курс 1')


if __name__ == '__main__':
    unittest.main()
