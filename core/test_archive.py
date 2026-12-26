from copy import deepcopy
import json
from pathlib import Path
import time
import unittest
from unittest.mock import patch
import wave

import archive
from archive import PastSession, describe, erase, find_call, list_calls, recycle
from corrections import shown_text
from demo import DEVICES, DemoConnections, DemoSession
from segment import RATE
from service import CallService, CommandError
from settings import Recordings
from test_service import Mirror
from test_session import workspace_temp


class ArchiveTests(unittest.TestCase):
    def test_read_call_leaves_current_session_alone(self):
        first = self.call(minutes=False)
        second = self.call(minutes=False)
        before = deepcopy(self.session)
        result = self.service.command('read_call', dict(call=first))
        self.assertFalse(result['changed'])
        self.assertEqual(result['session']['id'], first)
        self.assertTrue(result['session']['utterances'])
        self.assertEqual(self.session['id'], second)
        self.assertEqual(self.session, before)
        self.assertTrue(self.service.edit_read_call(first, 'rename_speaker', dict(speaker=1, name='Марта')))
        renamed = self.service.read_call(first)['session']
        self.assertTrue(any(person['name'] == 'Марта' for person in renamed['speakers']))
        self.assertTrue(self.service.edit_read_call(first, 'undo_speaker', {}))
        self.assertEqual(self.session, before)
        self.refuse('busy', 'delete_call', call=first)
        self.service.close_read_call(first)
        self.assertTrue(self.service.delete_call(first))

    def words_of(self, call):
        rows = self.service.read_call(call)['session']['utterances']
        return {(row['id'], part['offset']): part for row in rows for part in row['parts']}

    def test_words_are_corrected_saved_undone_and_exported(self):
        call = self.call(minutes=False)
        for source in ('shown', 'saved'):  # Right after the call, and opened from the disk.
            if source == 'saved':
                self.service.leave()
                self.service.open_call(call)
            for track in ('mic', 'system'):
                with self.subTest(source=source, track=track):
                    row = next(row for row in self.mirror.state['session']['utterances'].values()
                               if row['track'] == track and len(row['parts'][0]['text'].split()) > 2)
                    offset, heard = row['parts'][0]['offset'], row['parts'][0]['text']
                    wanted = 'Совсем ' + heard.rsplit(' ', 1)[0]
                    path = self.recordings.folder / call / 'session.json'
                    before = json.loads(path.read_text(encoding='utf-8'))
                    self.assertTrue(self.service.command('fix_text', dict(utterance=row['id'], offset=offset, text=f'  {wanted}\n')))
                    self.assertFalse(self.service.command('fix_text', dict(utterance=row['id'], offset=offset, text=wanted)))
                    shown = self.mirror.state['session']['utterances'][row['id']]['parts'][0]
                    self.assertEqual((shown['text'], shown['heard']), (wanted, heard))
                    self.assertIn(wanted, (path.parent / 'session.txt').read_text(encoding='utf-8'))
                    self.assertIn(wanted, self.service.command('export_text', dict(call=call, kind='md'))['text'])
                    opened = PastSession(path.parent).rows()
                    self.assertIn(wanted, [shown_text(part) for _, parts in opened for part in parts])
                    self.assertTrue(self.session['can_undo'])
                    self.assertTrue(self.service.command('undo_speaker', {}))
                    self.assertEqual(json.loads(path.read_text(encoding='utf-8')), before)
                    self.assertIsNone(self.mirror.state['session']['utterances'][row['id']]['parts'][0]['heard'])

    def test_a_correction_survives_another_speaker_and_returns_to_the_model(self):
        call = self.call(minutes=False)
        self.service.read_call(call)
        key, part = next((key, part) for key, part in self.words_of(call).items() if part['speaker'] is not None and ' ' in part['text'])
        place = dict(utterance=key[0], offset=key[1])
        self.assertTrue(self.service.edit_read_call(call, 'fix_text', dict(place, text='Новые слова')))
        self.assertTrue(self.service.edit_read_call(call, 'assign_speaker', dict(place, new=True)))
        self.assertEqual(self.words_of(call)[key]['text'], 'Новые слова')
        self.assertTrue(self.service.edit_read_call(call, 'fix_text', dict(place, text=None)))
        after = self.words_of(call)[key]
        self.assertEqual((after['text'], after['heard'], after['manual']), (part['text'], None, True))
        for text in ('', '   ', 'я' * 5001):
            self.refuse('bad_text', 'fix_text', **place, text=text)
        self.refuse('bad_arguments', 'export_text', call=call, kind='pdf')

    def doubts(self):
        return [(row['id'], doubt, part) for row in self.mirror.state['session']['utterances'].values()
                for part in row['parts'] for doubt in part['doubts']]

    def test_a_doubtful_word_is_settled_during_the_call_and_later(self):
        self.service.start(mic='1', system='2')
        self.assertTrue(self.mirror.wait(lambda m: m.state['session'] and self.doubts()))
        self.assertTrue(self.session['second_model'])
        key, doubt, part = self.doubts()[0]
        place = dict(utterance=key, word=doubt['word'])
        self.assertTrue(self.service.command('settle_doubt', dict(place, other=True)))
        self.assertTrue(self.mirror.wait(lambda m: key not in [item[0] for item in self.doubts()]))
        shown = self.mirror.state['session']['utterances'][key]['parts'][0]
        self.assertIn(doubt['text'], shown['text'])
        self.assertEqual(shown['heard'], part['text'])
        self.assertFalse(self.service.command('settle_doubt', dict(place, other=True)))
        self.refuse('bad_arguments', 'settle_doubt', utterance=key, word=0, other='да')

    def test_a_confirmed_word_is_not_doubtful_any_more(self):
        call = self.call(minutes=False)
        self.service.leave()
        self.service.open_call(call)
        key, doubt, part = self.doubts()[0]
        self.assertTrue(self.service.command('settle_doubt', dict(utterance=key, word=doubt['word'], other=False)))
        for _ in range(2):  # Now, and opened from the disk.
            self.assertNotIn(key, [item[0] for item in self.doubts()])
            shown = self.mirror.state['session']['utterances'][key]['parts'][0]
            self.assertEqual((shown['text'], shown['heard']), (part['text'], None))
            self.service.leave()
            self.service.open_call(call)
        self.assertTrue(self.service.command('fix_text', dict(utterance=key, offset=part['offset'], text=part['text'] + ' И ещё.')))
        self.assertNotIn(key, [item[0] for item in self.doubts()])
        self.assertTrue(self.service.command('undo_speaker', {}))
        self.assertTrue(self.service.command('fix_text', dict(utterance=key, offset=part['offset'], text=None)))
        self.assertIn(key, [item[0] for item in self.doubts()])

    def test_words_wait_for_the_end_of_the_call(self):
        self.service.start(mic='1', system='2')
        self.assertTrue(self.mirror.wait(lambda m: len(m.state['session']['utterances']) > 1))
        self.refuse('busy', 'fix_text', utterance=0, offset=0, text='слова')
        self.refuse('busy', 'export_text', call=self.session['id'], kind='srt')

    def test_separate_recording_can_be_edited_during_a_live_call(self):
        first = self.call()
        self.saved(first, lambda data: any(item['id'] == 'A1' for item in data['items']))
        self.service.start(mic='1', system='2')
        self.assertTrue(self.mirror.wait(lambda m: m.state['session']['phase'] == 'live'))
        live = self.session['id']
        self.service.read_call(first)
        self.assertTrue(self.service.edit_read_call(first, 'edit_minutes', dict(item='A1', text='Новая задача')))
        items = self.service.read_call(first)['session']['minutes_items']
        self.assertEqual(next(item['text'] for item in items if item['id'] == 'A1'), 'Новая задача')
        self.assertEqual(self.session['id'], live)
        self.assertTrue(self.service.active)
        self.service.close_read_call(first)

    def test_native_call_metadata_defaults_and_rename_survive_reopening(self):
        call = self.call(minutes=False)
        self.assertEqual((self.session['title'], self.session['kind'], self.session['marked']), (None, 'call', False))
        self.service.rename_call(call, 'Встреча')
        self.refuse('not_file', 'mark_call', call=call, marked=True)
        self.service.leave()
        self.service.open_call(call)
        self.assertEqual(self.session['title'], 'Встреча')
        self.service.list_calls()
        self.assertEqual(self.mirror.state['calls'][0]['title'], 'Встреча')

    def setUp(self):
        self.folder = self.enterContext(workspace_temp())
        self.mirror = Mirror()
        connections = DemoConnections(pace=0.02)
        connections.keys.set('gemini', 'invented-key', remember=False)
        self.recordings = Recordings(self.folder / 'calls', self.folder / 'settings.json')
        self.service = CallService(lambda _: DemoSession(self.recordings.folder, pace=0.02), lambda: DEVICES, self.mirror,
                                   recordings=self.recordings, connections=connections, remove=erase)
        self.addCleanup(self.service.close)
        self.service.snapshot()
        self.service.refresh_devices()

    def refuse(self, code, name, **arguments):
        with self.assertRaises(CommandError) as refusal:
            self.service.command(name, arguments)
        self.assertEqual(refusal.exception.code, code)

    @property
    def session(self):
        return self.mirror.state['session']

    def call(self, minutes=True):
        """Record one invented call to its end and return its id."""
        self.service.command('start', dict(mic='1', system='2', minutes=dict(provider='gemini', consent=True) if minutes else None))
        self.assertTrue(self.mirror.wait(lambda m: len(m.state['session']['utterances']) == 11))
        self.service.command('stop', {})
        self.assertTrue(self.mirror.wait(lambda m: m.state['session']['phase'] == 'done' and
                                         (not minutes or m.state['session']['minutes']['state'] == 'done')))
        return self.session['id']

    def saved(self, call, check):
        """The minutes are written a moment later."""
        path = self.recordings.folder / call / 'minutes.json'
        until = time.monotonic() + 10
        while not (path.is_file() and check(json.loads(path.read_text(encoding='utf-8')))):
            self.assertLess(time.monotonic(), until)
            time.sleep(0.05)

    def test_a_saved_call_opens_as_it_was_and_can_be_corrected(self):
        first = self.call()
        self.service.command('rename_speaker', dict(speaker=1, name='Марта'))
        self.service.command('assign_speaker', dict(utterance=1, offset=0, into=3))
        self.service.command('assign_speaker', dict(utterance=5, offset=0, new=True))
        self.service.command('edit_minutes', dict(item='A1', text='Встретить машину', owner=dict(speaker='me')))
        self.service.command('edit_minutes', dict(item='A2', deleted=True))
        self.assertTrue(self.mirror.wait(lambda m: any(p['label'] == 'Марта' for u in m.state['session']['utterances'].values() for p in u['parts'])))
        self.saved(first, lambda data: len(data['items']) < len(data['source']['items']))
        before = deepcopy(self.session)
        second = self.call(minutes=False)
        self.service.command('list_calls', {})
        calls = self.mirror.state['calls']
        self.assertEqual([(c['id'], c['minutes'], c['away']) for c in calls], [(second, False, False), (first, True, False)])
        self.assertEqual(calls[1]['topic'], 'Подготовка стенда к выставке')
        self.assertTrue(calls[0]['words'].startswith('Давайте начнём с выставки.'))

        files = {p.name: p.read_bytes() for p in (self.recordings.folder / first).iterdir()}
        self.assertTrue(self.service.command('open_call', dict(call=first)))
        self.assertFalse(self.service.command('open_call', dict(call=first)))
        self.assertTrue(self.session['past'])
        for field in ('utterances', 'speakers', 'minutes_items', 'phase'):
            if field == 'speakers':
                self.assertEqual({s['name']: s['count'] for s in self.session[field] if s['count']},
                                 {s['name']: s['count'] for s in before[field] if s['count']})
            else:
                self.assertEqual(self.session[field], before[field], field)
        self.assertEqual(self.session['minutes']['state'], 'off')

        # Looking changes nothing on the disk.
        self.service.command('open_call', dict(call=second))
        self.assertIsNone(self.session['minutes'])
        self.service.settle(self.recordings.folder / first)
        self.assertEqual({p.name: p.read_bytes() for p in (self.recordings.folder / first).iterdir()}, files)

        self.service.command('open_call', dict(call=first))
        self.service.command('rename_speaker', dict(speaker=3, name='Олег'))
        self.assertIn('Олег', self.mirror.labels())
        self.assertIn('Олег', (self.recordings.folder / first / 'session.txt').read_text(encoding='utf-8'))
        self.assertTrue(self.service.command('undo_speaker', {}))
        self.assertNotIn('Олег', self.mirror.labels())
        self.service.command('assign_speaker', dict(utterance=0, offset=0, new=True))
        numbers = [s['id'] for s in self.session['speakers']]
        self.assertEqual(len(numbers), len(set(numbers)))

        # A repeated final pass keeps what the user did.
        self.refuse('no_consent', 'start_minutes', provider='gemini', earlier=True)
        self.service.command('start_minutes', dict(provider='gemini', consent=True, earlier=True))
        self.assertTrue(self.mirror.wait(lambda m: m.state['session']['minutes']['state'] == 'done'))
        items = {x['id']: x for x in self.session['minutes_items']}
        self.assertEqual((items['A1']['text'], items['A1']['owner']['label']), ('Встретить машину', 'Я'))
        self.assertNotIn('A2', items)

    def test_minutes_of_a_ready_recording(self):
        first, second = self.call(minutes=False), self.call(minutes=False)
        folder = self.recordings.folder / first
        self.service.command('open_call', dict(call=first))
        self.assertEqual((self.session['minutes'], self.session['minutes_items']), (None, []))
        self.refuse('no_consent', 'start_minutes', provider='gemini', earlier=True, call=first)
        # What was agreed for one recording is of no use for another.
        self.refuse('no_session', 'start_minutes', provider='gemini', consent=True, earlier=True, call=second)
        self.assertIsNone(self.session['minutes'])
        self.assertFalse((folder / 'minutes.json').exists() or (folder / 'minutes-log.jsonl').exists())

        self.service.command('start_minutes', dict(provider='gemini', consent=True, earlier=True, call=first))
        self.assertTrue(self.mirror.wait(lambda m: m.state['session']['minutes']['state'] == 'done'))
        items = self.session['minutes_items']
        self.assertTrue(items)
        self.saved(first, lambda data: data['complete'])

        self.service.command('open_call', dict(call=second))
        self.assertIsNone(self.session['minutes'])
        self.refuse('no_consent', 'start_minutes', provider='gemini', earlier=True, call=second)
        self.service.command('open_call', dict(call=first))
        self.assertEqual((self.session['minutes_items'], self.session['minutes']['state']), (items, 'off'))
        self.service.command('list_calls', {})
        self.assertEqual({c['id']: c['minutes'] for c in self.mirror.state['calls']}, {first: True, second: False})

    def test_minutes_of_a_ready_recording_can_be_stopped(self):
        call = self.call(minutes=False)
        self.service.connections.pace = 100
        self.service.command('start_minutes', dict(provider='ollama', earlier=True, call=call))
        self.assertTrue(self.mirror.wait(lambda m: m.state['session']['minutes']['state'] in ('updating', 'finishing')))
        self.assertTrue(self.service.command('stop_minutes', {}))
        self.assertTrue(self.mirror.wait(lambda m: m.state['session']['minutes']['state'] == 'off'))
        self.assertEqual(self.session['minutes_items'], [])
        self.assertFalse((self.recordings.folder / call / 'minutes.json').exists())

    def test_a_call_is_deleted_whole_and_nothing_else_is(self):
        first, second = self.call(), self.call()
        beside = self.recordings.folder / 'notes'
        beside.mkdir()
        for name in ('notes', '..', '', None, f'../calls/{first}', '20200101-000000-000000000'):
            self.refuse('unknown_call', 'delete_call', call=name)
        self.service.command('delete_call', dict(call=first))
        self.assertEqual(self.session['id'], second)
        self.service.command('delete_call', dict(call=second))
        self.assertIsNone(self.mirror.state['session'])
        self.assertEqual([p.name for p in self.recordings.folder.iterdir()], ['notes'])
        self.service.command('start', dict(mic='1'))
        self.refuse('busy', 'delete_call', call=self.session['id'])
        self.refuse('busy', 'open_call', call=self.session['id'])
        self.service.command('list_calls', {})
        self.assertEqual(self.mirror.state['calls'], [])

    def test_deleted_call_can_be_restored_and_failed_restore_can_be_retried(self):
        call = self.call(minutes=False)
        folder = self.recordings.folder / call
        trash = self.folder / 'trash'
        self.service.remove = lambda path: path.rename(trash)
        self.service.restore = lambda path, _: trash.rename(path)
        self.assertTrue(self.service.delete_call(call))
        self.assertFalse(folder.exists())
        self.refuse('unknown_call', 'restore_call', call='other')
        with patch.object(self.service, 'restore', side_effect=OSError):
            self.refuse('storage', 'restore_call', call=call)
        self.assertTrue(self.service.command('restore_call', dict(call=call)))
        self.assertTrue(folder.is_dir())
        self.service.list_calls()
        self.assertEqual(self.mirror.state['calls'][0]['id'], call)
        self.refuse('unknown_call', 'restore_call', call=call)

    def test_minutes_that_cannot_be_read_do_not_hide_the_call(self):
        first = self.call()
        self.saved(first, lambda data: data['complete'])
        path = self.recordings.folder / first / 'minutes.json'
        data = json.loads(path.read_text(encoding='utf-8'))
        shown = [(x['id'], x['text'], x['owner'] and x['owner']['label']) for x in self.session['minutes_items']]
        self.call(minutes=False)
        second = self.session['id']

        del data['source']  # As version 0.3.0 wrote it.
        path.write_text(json.dumps(data), encoding='utf-8')
        self.service.command('open_call', dict(call=first))
        self.assertEqual([(x['id'], x['text'], x['owner'] and x['owner']['label']) for x in self.session['minutes_items']], shown)

        self.service.command('open_call', dict(call=second))
        path.write_text('{"items":[{"id":"Z"}]}', encoding='utf-8')
        self.service.command('open_call', dict(call=first))
        self.assertEqual(len(self.session['utterances']), 11)
        self.assertEqual([n['code'] for n in self.mirror.state['notices']], ['minutes_read'])
        self.assertEqual(path.read_text(encoding='utf-8'), '{"items":[{"id":"Z"}]}')

    def test_a_file_that_is_only_in_the_cloud_is_not_read(self):
        call = self.recordings.folder / '20260102-030405-000000001'
        call.mkdir(parents=True)
        (call / 'session.txt').write_text('[00000.00] Я: Привет', encoding='utf-8')
        with wave.open(str(call / 'mic.wav'), 'wb') as wav:
            wav.setparams((1, 2, RATE, 0, 'NONE', 'not compressed'))
            wav.writeframes(bytes(RATE * 2 * 3))
        here = describe(call)
        self.assertEqual((here['started'], here['length_s'], here['words'], here['away']), ('2026-01-02T03:04:05', 3, 'Привет', False))
        with patch.object(archive, 'is_away', return_value=True), patch.object(Path, 'open', side_effect=AssertionError):
            away = describe(call)
        self.assertEqual((away['words'], away['away']), (None, True))
        self.assertEqual(PastSession(call).rows(), [])

    def test_old_sound_goes_and_the_words_stay(self):
        root = self.recordings.folder
        names = [f'20200101-00000{n}-000000000' for n in range(5)]
        for n, name in enumerate(names):
            (root / name).mkdir(parents=True)
            for track in ('mic', 'system'):
                (root / name / f'{track}.wav').write_bytes(bytes(44 + RATE * 2 * 3))
            if n != 1:
                (root / name / 'session.json').write_text('{"utterances": []}', encoding='utf-8')
            (root / name / 'session.txt').write_text('[00000.00] Я: Привет', encoding='utf-8')
        (root / names[2] / archive.JOURNAL).write_bytes(b'')
        (root / 'notes').mkdir()
        (root / 'notes' / 'mic.wav').write_bytes(b'mine')
        fresh = self.call(minutes=False)
        self.service.command('open_call', dict(call=names[3]))

        def with_sound():
            return {p.parent.name for p in root.glob('*/mic.wav')}

        everything = with_sound()
        self.assertTrue(self.service.tidy())
        self.assertEqual(with_sound(), everything)  # Forever, until the user decides otherwise.
        for bad in (0, -1, True, 1.5, '30', 4000):
            self.refuse('bad_arguments', 'keep_sound', days=bad)
        self.assertEqual(with_sound(), everything)
        self.assertTrue(self.service.command('keep_sound', dict(days=30)))
        self.assertEqual(self.mirror.state['recordings']['sound_days'], 30)
        self.assertTrue(self.service.tidy())
        # No finished text, an unfinished journal, the call shown now, a new call, somebody's own folder.
        self.assertEqual(with_sound(), {names[1], names[2], names[3], fresh, 'notes'})
        call = describe(root / names[0])
        self.assertEqual((call['length_s'], call['sound'], call['words']), (3, 0, 'Привет'))
        self.assertEqual(PastSession(root / names[0]).clock.target()[0], RATE * 3)
        self.assertEqual(json.loads((self.folder / 'settings.json').read_text(encoding='utf-8')), {'keep_sound_days': 30})
        self.service.command('keep_sound', {})
        self.assertIsNone(self.mirror.state['recordings']['sound_days'])

    def test_old_sound_waits_for_the_end_of_a_call_and_says_when_it_stays(self):
        old = self.recordings.folder / '20200101-000000-000000000'
        old.mkdir(parents=True)
        (old / 'mic.wav').write_bytes(bytes(100))
        (old / 'session.json').write_text('{"utterances": []}', encoding='utf-8')
        self.service.command('start', dict(mic='1'))
        self.service.command('keep_sound', dict(days=1))
        self.assertFalse(self.service.tidy())
        self.assertTrue((old / 'mic.wav').is_file())
        self.service.command('stop', {})
        self.assertTrue(self.mirror.wait(lambda m: m.state['session']['phase'] == 'done'))
        with patch.object(self.service, 'remove', side_effect=PermissionError):
            self.service.tidy()
        self.assertIn('old_sound', [n['code'] for n in self.mirror.state['notices']])
        self.assertTrue((old / 'mic.wav').is_file())

    def test_unclear_days_keep_the_sound(self):
        for text in ('"30"', '0', '-5', 'true', 'null', '1.5', '[]'):
            (self.folder / 'settings.json').write_text(f'{{"keep_sound_days": {text}}}', encoding='utf-8')
            self.assertIsNone(self.recordings.sound_days, text)

    def test_speech_model_is_a_personal_choice_and_nothing_unknown_is_saved(self):
        self.assertEqual(self.recordings.speech_model, 'gigaam')
        self.assertTrue(self.service.command('choose_model', dict(model='parakeet')))
        self.assertEqual(self.mirror.state['recordings']['speech_model'], 'parakeet')
        self.assertEqual(json.loads((self.folder / 'settings.json').read_text(encoding='utf-8')), {'speech_model': 'parakeet'})
        self.refuse('bad_arguments', 'choose_model', model='whisper')
        self.assertTrue(self.service.command('choose_model', dict(model='gigaam')))
        self.assertEqual(self.mirror.state['recordings']['speech_model'], 'gigaam')

    def test_list_of_a_missing_folder_is_empty(self):
        self.assertEqual(list_calls(self.folder / 'absent'), [])
        self.assertIsNone(find_call(self.folder / 'absent', '20200101-000000-000000000'))

    def test_recycle_reports_a_folder_that_stayed(self):
        with self.assertRaises(OSError):
            recycle(self.folder / 'absent')


if __name__ == '__main__':
    unittest.main()
