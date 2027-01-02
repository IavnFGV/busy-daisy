"""One damaged file hides nothing else, and sound that is the only copy of the words waits for a person (#303)."""

import json
import os
from pathlib import Path
import unittest
from unittest.mock import patch
from uuid import UUID

from archive import choose_sound, describe, drop_sound, erase, list_calls, no_speech, old_calls, sound_question, unread
from segment import RATE
from session import JOURNAL, load_utterances, recording_lock, recover_recordings
from settings import Recordings, load_settings
from service import CallService, CommandError
from test_foreign_folders import line, phrase, picture
from test_service import Mirror
from test_session import workspace_temp


OLD = '20200101-120000-000000001'
PLAIN = '20200101-120001-000000002'
CUT = b'[[{"utterance_id": 1, "track": "mi'
DAMAGED = {'empty': b'', 'zeros': bytes(64), 'cut off': b'{"recordings": "D:/ca', 'not an object': b'[]', 'null': b'null',
           'number': b'7', 'not text': b'\xff\xfe\x00', 'deep': b'[' * 200_000}


class Damaged(unittest.TestCase):
    def setUp(self):
        temp = workspace_temp()
        self.folder = temp.__enter__()
        self.addCleanup(temp.__exit__, None, None, None)
        self.root = self.folder / 'calls'
        self.root.mkdir()
        self.bin = []

    def remove(self, path):
        """Instead of the recycle bin of Windows."""
        self.bin.append((path.parent.name, path.name, path.read_bytes()))
        path.unlink()

    def call(self, name=OLD, seconds=60, **names):
        folder = self.root / name
        folder.mkdir(exist_ok=True)
        if seconds is not None:
            (folder / 'mic.wav').write_bytes(bytes(44) + bytes(2 * RATE * seconds))
        for key, value in names.items():
            path = folder / (JOURNAL if key == 'journal' else f'{key}.json')
            path.write_bytes(value if isinstance(value, bytes) else json.dumps(value, ensure_ascii=False).encode())
        return folder

    def recover(self):
        return list(recover_recordings(self.root))

    def texts(self, folder):
        return [row['text'] for row in load_utterances(folder / 'session.json')]

    def clean(self, days=30):
        """What the service does on every start and once a day."""
        asked = []
        for folder in old_calls(self.root, days):
            if sound_question(folder):
                asked.append(folder.name)
            else:
                drop_sound(folder, self.remove)
        return asked


class JournalTests(Damaged):
    def test_a_damaged_line_between_whole_ones_hides_nothing_else(self):
        whole = line([phrase(1, 'Потерянная')])
        for name, bad in {'cut off': CUT, 'zeros': bytes(80), 'zeros inside': whole[:50] + bytes(40) + whole[90:-1], 'empty': b'',
                          'broken': b'{broken', 'letters': whole[:60] + b'\xff\xfe' + whole[62:-1],
                          'another value': whole[:-1].replace(b'"mic"', b'"mib"')}.items():
            with self.subTest(bad=name):
                journal = line([phrase(0, 'Раз')]) + bad + b'\n' + line([phrase(2, 'Три')])
                folder = self.call(journal=journal)
                self.assertEqual(self.recover(), [('recovered', OLD, None)])
                self.assertEqual(self.texts(folder), ['Раз', 'Три'])
                self.assertFalse((folder / JOURNAL).exists())
                self.assertEqual([path.read_bytes() for path in folder.glob('transcript-torn-*.jsonl')], [journal])
                state = unread(folder)
                self.assertEqual((state['state'], state['lost_after_s'], state['text_until_s'], state['sound_s']), ('partial', [1.0], 3.0, 60.0))
                self.assertEqual(self.recover(), [])  # The next start.
                self.assertEqual(unread(folder), state)
                erase(folder)

    def test_the_first_and_the_last_line_may_be_damaged_too(self):
        whole = line([phrase(0, 'Раз')])
        last = line([phrase(1, 'Два')])
        for name, journal in {'first': CUT + b'\n' + whole, 'zeros at the beginning': bytes(100) + whole[100:] + whole,
                              'last': whole + last.replace(b'"text": ', b'"text"# ', 1), 'last, zeros': whole + last[:70] + bytes(30) + b'\n',
                              'last, only zeros': whole + bytes(30) + b'\n',
                              'last, another value': whole + last.replace(b'"overlap": false', b'"overlap": folse')}.items():
            with self.subTest(name=name):
                folder = self.call(journal=journal)
                self.assertEqual(self.recover(), [('recovered', OLD, None)])
                self.assertEqual(self.texts(folder), ['Раз'])
                self.assertEqual(len(unread(folder)['lost_after_s']), 1)
                self.assertEqual([path.read_bytes() for path in folder.glob('transcript-torn-*.jsonl')], [journal])
                erase(folder)

    def test_a_foreign_line_after_ours_is_not_damage(self):
        for bad in (b'my notes', b'{"id": 1}', b'[[{"foreign": "no', b'[]'):
            with self.subTest(bad=bad):
                folder = self.call(journal=line([phrase()]) + bad + b'\n')
                before = picture(folder)
                self.assertEqual([event[0] for event in self.recover()], ['error'])
                self.assertEqual(picture(folder), before)
                self.assertEqual(unread(folder)['state'], 'unread')
                erase(folder)

    def test_a_journal_with_nothing_to_read_keeps_everything_and_is_seen(self):
        for name, journal in {'empty': b'', 'zeros': bytes(64), 'cut off': CUT}.items():
            with self.subTest(journal=name):
                folder = self.call(journal=journal)
                before = picture(folder)
                self.assertEqual([event[0] for event in self.recover()], ['error'])
                self.assertEqual(picture(folder), before)
                call = describe(folder)
                self.assertEqual((call['unread']['state'], call['unread']['sound_s'], call['no_speech']), ('unread', 60.0, None))
                self.assertEqual(self.clean(), [OLD])
                self.assertEqual((picture(folder), self.bin), (before, []))
                erase(folder)

    def test_sound_without_text_at_the_end_is_noted(self):
        for seconds, known in ((60, True), (12, True), (10, False), (None, False)):
            with self.subTest(seconds=seconds):
                folder = self.call(seconds=seconds, journal=line([phrase(0, end=10.0, speech_end=10.0)]))
                self.assertEqual(self.recover(), [('recovered', OLD, None)])
                state = unread(folder)
                self.assertEqual(state and (state['text_until_s'], state['sound_s'], state['lost_after_s']), (10.0, float(seconds), []) if known else None)
                self.assertEqual(list(folder.glob('transcript-torn-*.jsonl')), [])
                erase(folder)

    def test_a_finished_call_with_a_torn_edit_has_no_sound_without_text(self):
        journal = line([phrase(0, 'Привет', speaker='Марта')])
        for proof in (dict(recording=dict(length_s=60)), dict(metrics={})):
            with self.subTest(proof=list(proof)):
                folder = self.call(journal=journal, session=dict(utterances=[phrase()]), **proof)
                self.assertEqual(self.recover(), [('recovered', OLD, None)])
                self.assertIsNone(unread(folder))
                erase(folder)

    def test_a_start_that_was_cut_off_in_the_middle_counts_nothing_twice(self):
        journal = line([phrase()]) + CUT + b'\n' + line([phrase(2)])
        for step in ('write_transcript', 'Path.replace'):
            with self.subTest(step=step):
                folder = self.call(journal=journal)
                place = patch('session.write_transcript', side_effect=OSError) if step == 'write_transcript' else \
                    patch('session.keep_journal', side_effect=OSError)
                with place:
                    self.assertEqual([event[0] for event in self.recover()], ['error'])
                self.assertEqual((folder / JOURNAL).read_bytes(), journal)
                self.assertFalse(drop_sound(folder, self.remove))
                self.recover()
                self.assertEqual(unread(folder)['lost_after_s'], [1.0])
                erase(folder)

    def test_the_status_outlives_an_edit_of_the_call_and_its_own_damage(self):
        folder = self.call(journal=line([phrase()]) + CUT)
        self.recover()
        before = unread(folder)
        (folder / JOURNAL).write_bytes(line([phrase(0, speaker='Марта')]))  # An edit that was cut off after its line.
        (folder / 'recording.json').write_text('{"length_s": 60}', encoding='utf-8')
        self.assertEqual(self.recover(), [('recovered', OLD, None)])
        self.assertEqual(unread(folder), before)
        for name, data in DAMAGED.items():
            with self.subTest(status=name):
                (folder / 'recovery.json').write_bytes(data)
                self.assertEqual(unread(folder)['state'], 'partial')
                self.assertFalse(drop_sound(folder, self.remove))
        (folder / 'recovery.json').unlink()
        self.assertEqual(unread(folder)['state'], 'partial')  # The kept journal says it too.

    def test_a_call_being_written_is_not_called_incomplete(self):
        folder = self.call(journal=b'')
        with recording_lock(folder) as free:
            self.assertTrue(free)
            self.assertIsNone(describe(folder)['unread'])
        self.assertEqual(describe(folder)['unread']['state'], 'unread')
        with patch('archive.recording_lock', side_effect=PermissionError):  # A folder that only can be read.
            self.assertEqual(describe(folder)['unread']['state'], 'unread')

    def test_an_incomplete_call_differs_from_a_ready_one_without_speech(self):
        folder = self.call(session=dict(utterances=[]))
        self.assertEqual((describe(folder)['unread'], describe(folder)['no_speech']), (None, 'unknown'))
        (folder / 'recovery.json').write_text('{}', encoding='utf-8')
        self.assertEqual((describe(folder)['unread']['state'], describe(folder)['no_speech'], no_speech(folder)), ('partial', None, None))


class SoundTests(Damaged):
    def test_the_whole_way_from_a_torn_journal_to_the_bin(self):
        torn = {OLD: CUT, '20200101-120002-000000003': line([phrase()]) + CUT, '20200101-120003-000000004': line([phrase()]) + b'{broken\n' + line([phrase(2)])}
        for name, journal in torn.items():
            self.call(name, journal=journal)
        plain = self.call(PLAIN, session=dict(utterances=[phrase()]))
        sound = {name: (self.root / name / 'mic.wav').read_bytes() for name in torn}
        for start in range(3):  # Nothing changes with the next starts.
            self.recover()
            self.assertEqual(self.clean(), sorted(torn))
        self.assertEqual([(call, name) for call, name, _ in self.bin], [(PLAIN, 'mic.wav')])
        self.assertEqual((plain / 'session.json').is_file(), True)
        for name, journal in torn.items():
            folder = self.root / name
            self.assertEqual((folder / 'mic.wav').read_bytes(), sound[name])
            self.assertIn(journal, [path.read_bytes() for path in folder.glob('transcript*.jsonl')])
            self.assertIsNotNone(describe(folder)['unread'])
        self.assertEqual(len(list_calls(self.root)), 4)

        # Only the answer of a person decides, and only for that call.
        first, second, third = (self.root / name for name in sorted(torn))
        choose_sound(first, keep=False)
        choose_sound(second, keep=True)
        self.assertEqual(self.clean(), [third.name])
        self.assertEqual([(call, name) for call, name, _ in self.bin], [(PLAIN, 'mic.wav'), (first.name, 'mic.wav')])
        self.assertTrue((second / 'mic.wav').is_file())
        call = describe(first)  # The call does not vanish with its sound, and is still called incomplete.
        self.assertEqual((call['unread']['state'], call['length_s'], call['sound']), ('unread', 60, 0))

    def test_speech_that_was_not_recognized_waits_for_an_answer(self):
        rows = {'phrase': phrase(1, '', words=[], status='unrecognized'), 'old phrase': dict(track='mic', start=1, end=2, text=''),
                'part': phrase(1, failed_chunks=1), 'hole': phrase(1, empty_chunks=1), 'flag': phrase(1, incomplete=True)}
        for name, row in rows.items():
            with self.subTest(row=name):
                folder = self.call(session=dict(utterances=[phrase(), row]))
                question = sound_question(folder)
                self.assertEqual((question['state'], question['phrases']), ('phrases', 1))
                self.assertFalse(drop_sound(folder, self.remove))
                self.assertIsNone(describe(folder)['unread'])
                choose_sound(folder, keep=False)
                self.assertIsNone(sound_question(folder))
                self.assertTrue(drop_sound(folder, self.remove))
                erase(folder)

    def test_an_answer_is_about_what_was_asked(self):
        folder = self.call(session=dict(utterances=[phrase(1, '')]))
        choose_sound(folder, keep=False)
        (folder / 'session.json').write_text(json.dumps(dict(utterances=[phrase(1, ''), phrase(2, '')])), encoding='utf-8')
        self.assertEqual(sound_question(folder)['phrases'], 2)
        self.assertFalse(drop_sound(folder, self.remove))
        choose_sound(folder, keep=True)
        (folder / 'session.json').write_text(json.dumps(dict(utterances=[phrase(1)])), encoding='utf-8')
        self.assertIsNone(sound_question(folder))
        self.assertFalse(drop_sound(folder, self.remove))  # To keep is to keep.
        for name, data in DAMAGED.items():
            with self.subTest(answer=name):
                (folder / 'sound-choice.json').write_bytes(data)
                (folder / 'session.json').write_text(json.dumps(dict(utterances=[phrase(1, '')])), encoding='utf-8')
                self.assertIsNotNone(sound_question(folder))
                self.assertFalse(drop_sound(folder, self.remove))

    def test_a_damaged_transcript_is_not_a_success(self):
        for name, data in {**DAMAGED, 'no list': b'{"utterances": {}}', 'not rows': b'{"utterances": [1]}', 'no text': b'{"utterances": [{"track": "mic"}]}'}.items():
            with self.subTest(saved=name):
                folder = self.call(session=data)
                before = picture(folder)
                self.assertEqual(sound_question(folder)['state'], 'damaged')
                self.assertFalse(drop_sound(folder, self.remove))
                self.assertEqual({key: value for key, value in picture(folder).items() if key != '.transcript.lock'}, before)
                erase(folder)
        self.assertEqual(self.bin, [])

    def test_a_transcript_only_in_the_cloud_is_not_opened(self):
        folder = self.call(session=dict(utterances=[phrase()]))
        with patch('archive.is_away', lambda info: info.st_size == (folder / 'session.json').stat().st_size), \
                patch('archive.load_utterances', side_effect=AssertionError('downloaded')):
            self.assertEqual(sound_question(folder)['state'], 'away')
            self.assertFalse(drop_sound(folder, self.remove))

    def test_no_note_is_written_into_a_file_that_is_there_already(self):
        """A file of the same name may be another name of somebody's data."""
        notes = self.folder / 'notes.txt'
        notes.write_bytes(b'notes')
        known = UUID(int=1)
        for name, act in (('sound.json', lambda folder: self.assertTrue(drop_sound(folder, self.remove))),
                          ('sound-choice.json', lambda folder: choose_sound(folder, keep=True)),
                          ('recovery.json', lambda folder: self.recover())):
            for taken in (f'{name}.part', f'{name}.{known.hex}.part'):
                with self.subTest(taken=taken):
                    folder = self.call(seconds=1, session=dict(utterances=[phrase()]))
                    if name == 'recovery.json':
                        (folder / JOURNAL).write_bytes(line([phrase()]) + CUT)
                    os.link(notes, folder / taken)
                    if taken == f'{name}.part':
                        act(folder)
                        self.assertTrue((folder / name).is_file())
                    else:  # Even the name that is made up may be taken.
                        before = (folder / 'mic.wav').read_bytes()
                        with patch('session.uuid4', return_value=known):
                            if name == 'recovery.json':
                                self.assertEqual(self.recover(), [('error', 'FileExistsError')])
                                self.assertTrue((folder / JOURNAL).is_file())
                            else:
                                with self.assertRaises(FileExistsError):
                                    act(folder)
                        self.assertEqual((folder / 'mic.wav').read_bytes(), before)
                        self.assertFalse((folder / name).exists())
                    self.assertEqual((notes.read_bytes(), (folder / taken).read_bytes()), (b'notes', b'notes'))
                    erase(folder)

    def test_a_note_that_was_not_written_leaves_nothing_of_ours(self):
        folder = self.call(seconds=1, session=dict(utterances=[phrase()]))
        foreign = []

        def taken(part, target):  # Somebody puts a file under the name of ours at the worst moment.
            part.unlink()
            part.write_bytes(b'notes')
            foreign.append(part)
            raise PermissionError

        before = {name for name in picture(folder)}
        with patch.object(Path, 'replace', side_effect=PermissionError), self.assertRaises(PermissionError):
            drop_sound(folder, self.remove)
        self.assertEqual(set(picture(folder)) - {'.transcript.lock'}, before)
        with patch.object(Path, 'replace', taken), self.assertRaises(PermissionError):
            drop_sound(folder, self.remove)
        self.assertEqual(foreign[0].read_bytes(), b'notes')
        self.assertEqual(self.bin, [])


class SettingsTests(Damaged):
    def setUp(self):
        super().setUp()
        self.program, self.personal = self.folder / 'settings.json', self.folder / 'personal' / 'settings.json'
        self.program.write_text(json.dumps(dict(models='models', recordings='calls')), encoding='utf-8')
        self.personal.parent.mkdir()

    def asides(self):
        return [path.read_bytes() for path in self.personal.parent.iterdir() if path != self.personal]

    def test_damaged_settings_give_the_usual_values_and_stay_as_they_are(self):
        cases = {**DAMAGED, 'folder is a number': b'{"recordings": 5, "keep_sound_days": 30}', 'folder is a list': b'{"models": []}',
                 'folder with a zero': b'{"recordings": "a\\u0000b"}'}
        for name, data in cases.items():
            with self.subTest(settings=name):
                self.personal.write_bytes(data)
                settings = load_settings(self.program, self.personal)
                self.assertEqual((settings['recordings'], settings['models']), (self.folder / 'calls', self.folder / 'models'))
                recordings = Recordings(settings['own_recordings'], self.personal)
                state = recordings.state()
                self.assertTrue(state['damaged'])
                self.assertEqual((recordings.folder, state['default']), (self.folder / 'calls', True))
                self.assertIsNone(recordings.sound_days)  # An unknown term deletes nothing.
                self.assertEqual(self.personal.read_bytes(), data)
                self.assertEqual(self.asides(), [])

    def test_a_new_choice_puts_the_damaged_file_aside_and_the_warning_stays_until_answered(self):
        for name, data in DAMAGED.items():
            with self.subTest(settings=name):
                self.personal.write_bytes(data)
                recordings = Recordings(self.root, self.personal)
                recordings.keep_sound(30)
                self.assertEqual(self.asides(), [data])
                self.assertEqual(recordings.sound_days, 30)
                again = Recordings(self.root, self.personal)  # The next start.
                self.assertTrue(again.state()['damaged'])  # The folder may still be the wrong one.
                again.accept_damage()
                self.assertNotIn('damaged', again.state())
                self.assertEqual((again.sound_days, self.asides()), (30, [data]))
                for path in self.personal.parent.iterdir():
                    path.unlink()

    def test_choosing_the_folder_or_agreeing_answers_the_warning(self):
        for answer in (lambda recordings: recordings.choose(self.folder / 'other'), lambda recordings: recordings.choose(None), Recordings.accept_damage):
            self.personal.write_bytes(bytes(10))
            recordings = Recordings(self.root, self.personal)
            self.assertTrue(recordings.state()['damaged'])
            answer(recordings)
            self.assertNotIn('damaged', Recordings(self.root, self.personal).state())
            self.assertEqual(self.asides(), [bytes(10)])
            for path in self.personal.parent.iterdir():
                path.unlink()

    def test_a_file_that_cannot_be_opened_is_not_replaced(self):
        self.personal.write_text('{"keep_sound_days": 30}', encoding='utf-8')
        recordings = Recordings(self.root, self.personal)
        with patch('settings.Path.read_bytes', side_effect=PermissionError):
            self.assertTrue(load_settings(self.program, self.personal)['recordings'])
            self.assertTrue(recordings.state()['damaged'])
            self.assertIsNone(recordings.sound_days)
            with self.assertRaises(OSError):
                recordings.choose_model('parakeet')
        self.assertEqual((recordings.damaged, recordings.sound_days, self.asides()), (False, 30, []))

    def test_settings_are_not_written_into_a_file_that_is_there_already(self):
        notes, known = self.folder / 'notes.txt', UUID(int=1)
        notes.write_bytes(b'notes')
        for taken, data in ((f'settings.json.{known.hex}.part', b'{}'), (f'settings-damaged-{known.hex}.json', bytes(10))):
            with self.subTest(taken=taken):
                self.personal.write_bytes(data)
                link = self.personal.with_name(taken)
                os.link(notes, link)
                with patch('settings.uuid4', return_value=known), self.assertRaises(FileExistsError):
                    Recordings(self.root, self.personal).keep_sound(30)
                self.assertEqual((notes.read_bytes(), link.read_bytes(), self.personal.read_bytes()), (b'notes', b'notes', data))
                link.unlink()

    def test_whole_settings_are_as_before(self):
        self.personal.write_text(json.dumps(dict(recordings=str(self.root), keep_sound_days=3)), encoding='utf-8-sig')
        recordings = Recordings(self.folder, self.personal)
        recordings.choose_model('parakeet')
        self.assertEqual(json.loads(self.personal.read_text(encoding='utf-8')), dict(recordings=str(self.root), keep_sound_days=3, speech_model='parakeet'))
        self.assertEqual((recordings.damaged, self.asides()), (False, []))
        self.assertNotIn('damaged', Recordings(self.root, self.folder / 'absent.json').state())

    def test_the_log_has_the_kind_of_the_error_and_no_content(self):
        self.personal.write_bytes(b'{"recordings": "D:/secret')
        with self.assertLogs('settings', 'WARNING') as logged:
            load_settings(self.program, self.personal)
        self.assertIn('JSONDecodeError', logged.output[0])
        self.assertNotIn('secret', ''.join(logged.output))


class ServiceTests(Damaged):
    """The same as a person meets it: a start of the program, the list, the questions and the answers."""

    def setUp(self):
        super().setUp()
        self.personal = self.folder / 'personal.json'

    def start(self):
        mirror = Mirror()
        service = CallService(open_session=None, list_devices=None, publish=mirror, remove=self.remove,
                              recordings=Recordings(self.root, self.personal))
        self.addCleanup(service.close)
        service.snapshot()
        return service, mirror

    def listed(self, service):
        sent = []
        with patch.object(service, 'publish', lambda message: sent.append(message)):
            service.command('list_calls', {})
        return next(message for message in sent if message['type'] == 'calls')

    def test_the_whole_way_with_restarts_and_answers(self):
        self.personal.write_text('{"keep_sound_days": 30}', encoding='utf-8')
        partial, missed = '20200101-120002-000000003', '20200101-120003-000000004'
        self.call(OLD, journal=CUT)
        self.call(partial, journal=line([phrase(0, 'Раз')]) + b'{broken\n' + line([phrase(2, 'Три')]))
        self.call(missed, session=dict(utterances=[phrase(0, '')]), recording=dict(title='Обед'))
        self.call(PLAIN, session=dict(utterances=[phrase()]))
        for start in range(2):
            service, mirror = self.start()
            self.assertTrue(service.tidy())
            self.assertEqual([item['id'] for item in mirror.state['sound_waiting']], [OLD, partial, missed])
            self.assertEqual([item['why']['state'] for item in mirror.state['sound_waiting']], ['unread', 'partial', 'phrases'])
            self.assertEqual(mirror.state['sound_waiting'][2]['title'], 'Обед')
            self.assertEqual([(call, name) for call, name, _ in self.bin], [(PLAIN, 'mic.wav')])
            if not start:
                service.close()
        calls = {call['id']: call['unread'] for call in self.listed(service)['calls']}
        self.assertEqual({key: value and value['state'] for key, value in calls.items()},
                         {OLD: 'unread', partial: 'partial', missed: None, PLAIN: None})

        for bad in (dict(calls=[], keep=True), dict(calls=OLD, keep=True), dict(calls=[1], keep=True), dict(calls=[OLD], keep=1)):
            with self.assertRaises(CommandError):
                service.command('choose_sound', bad)
        self.assertFalse(service.command('choose_sound', dict(calls=[PLAIN, '../notes'], keep=False)))  # Nobody asked about them.
        self.assertTrue(service.command('choose_sound', dict(calls=[partial], keep=True)))
        self.assertTrue(service.command('choose_sound', dict(calls=[OLD], keep=False)))
        self.assertTrue(service.tidy())
        self.assertEqual([item['id'] for item in mirror.state['sound_waiting']], [missed])
        self.assertEqual([(call, name) for call, name, _ in self.bin], [(PLAIN, 'mic.wav'), (OLD, 'mic.wav')])
        self.assertTrue((self.root / partial / 'mic.wav').is_file())

        # The reason has changed since it was shown: the answer is not taken.
        (self.root / missed / 'session.json').write_text(json.dumps(dict(utterances=[phrase(0, ''), phrase(1, '')])), encoding='utf-8')
        self.assertFalse(service.command('choose_sound', dict(calls=[missed], keep=False)))
        self.assertTrue(service.tidy())
        self.assertEqual(mirror.state['sound_waiting'][0]['why']['phrases'], 2)
        self.assertTrue((self.root / missed / 'mic.wav').is_file())
        service.command('keep_sound', {})
        self.assertTrue(service.tidy())
        self.assertEqual(mirror.state['sound_waiting'], [])  # Without a term nothing goes, so there is nothing to ask.

    def test_one_folder_that_cannot_be_read_does_not_stop_the_others(self):
        self.call(OLD, session=dict(utterances=[phrase()]))
        self.call(PLAIN, session=dict(utterances=[phrase()]))
        self.personal.write_text('{"keep_sound_days": 30}', encoding='utf-8')
        real = sound_question

        def ask(folder):
            if folder.name == OLD:
                raise PermissionError
            return real(folder)
        with patch('service.sound_question', ask):
            service, mirror = self.start()
            self.assertTrue(service.tidy())
            self.assertIn('old_sound', [notice['code'] for notice in mirror.state['notices']])
        self.assertEqual([call for call, _, _ in self.bin], [PLAIN])

    def test_an_opened_call_says_what_is_missing(self):
        folder = self.call(journal=line([phrase(0, 'Раз')]) + CUT + b'\n' + line([phrase(2, 'Три')]))
        service, mirror = self.start()
        self.assertEqual([item['id'] for item in mirror.state['recovered']], [OLD])
        words = 'Восстановлено не всё. Не прочитано строк расшифровки: 1 (после 0:01). Повреждённый файл сохранён в папке записи. ' \
                'С 0:03 до 1:00 текста нет, остался только звук.'
        read = service.command('read_call', dict(call=OLD))
        self.assertEqual([(notice['code'], notice['message']) for notice in read['notices']], [('unread', words)])
        self.assertEqual((read['session']['unread']['state'], read['session']['no_speech']), ('partial', None))
        service.command('close_read_call', dict(call=OLD))
        self.assertTrue(service.command('open_call', dict(call=OLD)))
        self.assertEqual([notice['message'] for notice in mirror.state['notices'] if notice['code'] == 'unread'], [words])
        self.assertIn(f'*{words}*', service.command('export_text', dict(call=OLD, kind='md'))['text'])
        self.assertEqual(self.texts(folder), ['Раз', 'Три'])

    def test_a_call_without_any_text_opens_too(self):
        self.call(journal=CUT)
        service, mirror = self.start()
        self.assertTrue(service.command('open_call', dict(call=OLD)))
        self.assertIn('Текст этой записи не восстановлен, остался только звук.', [notice['message'] for notice in mirror.state['notices']])

    def test_damaged_projects_leave_every_recording_in_the_list(self):
        self.call(OLD, session=dict(utterances=[phrase()]))
        self.call(PLAIN, session=dict(utterances=[phrase()]))
        path = self.root / 'projects.json'
        for name, data in DAMAGED.items():
            with self.subTest(projects=name):
                path.write_bytes(data)
                service, _ = self.start()
                message = self.listed(service)
                self.assertEqual([call['id'] for call in message['calls']], [PLAIN, OLD])
                self.assertTrue(message['projects_damaged'])
                for command, arguments in (('create_project', dict(calls=[OLD])), ('delete_call', dict(call=OLD))):
                    with self.assertRaises(CommandError) as refused:
                        service.command(command, arguments)
                    self.assertEqual(refused.exception.code, 'storage')
                self.assertEqual(path.read_bytes(), data)
                self.assertTrue(service.command('open_call', dict(call=OLD)))

                self.assertTrue(service.command('reset_projects', {}))  # The word of a person.
                asides = list(self.root.glob('projects-damaged-*.json'))
                self.assertEqual([aside.read_bytes() for aside in asides], [data])
                self.assertFalse(self.listed(service)['projects_damaged'])
                service.command('create_project', dict(calls=[OLD], title='Курс'))
                self.assertFalse(service.command('reset_projects', {}))  # A whole list is never put aside.
                self.assertEqual([call['kind'] for call in self.listed(service)['calls']], ['call', 'project'])
                service.close()
                path.unlink()
                asides[0].unlink()

    def test_damaged_settings_are_told_and_answered(self):
        for name, data in DAMAGED.items():
            with self.subTest(settings=name):
                self.personal.write_bytes(data)
                service, mirror = self.start()
                self.assertTrue(mirror.state['recordings']['damaged'])
                self.assertEqual(self.personal.read_bytes(), data)
                self.assertTrue(service.command('accept_settings', {}))
                self.assertNotIn('damaged', mirror.state['recordings'])
                self.assertFalse(service.command('accept_settings', {}))
                asides = list(self.folder.glob('personal-damaged-*.json'))
                self.assertEqual([aside.read_bytes() for aside in asides], [data])
                asides[0].unlink()
                service.close()


if __name__ == '__main__':
    unittest.main()
