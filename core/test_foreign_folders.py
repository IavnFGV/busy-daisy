"""A start of the program and a walk over the folder of recordings never touch what is not ours (#310)."""

import json
import os
from pathlib import Path
import unittest
from unittest.mock import patch

import _winapi

from archive import erase, find_call, list_calls, old_calls
from demo import DemoSession
from file_audio import identify
from file_jobs import FileJobs
from file_transcription import create_import
from service import CallService
from session import JOURNAL, TRACKS, append_transcript, load_utterances, own_beginning, recording_lock, recover_recordings
from settings import Recordings
from test_service import Mirror
from test_session import workspace_temp
from vd_import import MARK, marked


OURS = '20260101-100000-000000001'
OTHER = '20260101-100001-000000002'
LOCK = '.transcript.lock'
TORN = b'[[{"utterance_id":'
FOREIGN_TAILS = (b'[[{"foreign":"notes"}]]', b'[[{"foreign": "notes"}]]', b'[[{"foreign": "no', b'[[{"fo', b'[[{"text": {"a', b'[[{"track": "video',
                 b'[[{"track": "mic", "mine": 1', b'[[{"words": [{"mine"', b'[[{"start": "0', b'[[{"overlap": 1, ', b'[[[', b'[[], ', b'[{"id"',
                 b'my notes', b' ', b'{"id": 1}', b'[]', b'[[]]', b'null', b'[[{"text": "\xff',
                 # Closed objects without their required fields, two utterances in one group.
                 b'[[{"text": "notes"}]', b'[[{"text": "notes"}, ', b'[[{"words": [{"text": "a"}', b'[[{"words": [{"text": "a", "start": 0.0}, ', b'[[{}',
                 b'[[{"utterance_id": 1, "track": "mic", "start": 0.0, "end": null, "text": "a", "speaker": "b"}',
                 b'[[{"utterance_id": 1, "track": "mic", "start": 0.0, "end": null, "text": "a", "speaker": "b", "overlap": false}, {"utterance_id": 2, ',
                 # Null where the program never writes it, a wrong type.
                 b'[[{"track": null, ', b'[[{"text": n', b'[[{"start": null', b'[[{"overlap": null', b'[[{"words": null', b'[[{"utterance_id": nu',
                 b'[[{"words": [{"text": null', b'[[{"words": [{"other": [null', b'[[{"utterance_id": 1.', b'[[{"end": "', b'[[{"speaker": tr',
                 # Escapes that JSON does not have or the program does not write.
                 br'[[{"text": "bad\q', br'[[{"text": "\q", ', br'[[{"text": "\u00g', br'[[{"text": "\x', b'[[{"text": "a\x01', b'[[{"text": "a\tb',
                 # A letter may be cut only inside a string.
                 bytes([208]), b'[[{' + bytes([208]), b'[[{"' + bytes([208]), b'[[{"start": 1' + bytes([208]), b'[[{"track": "' + bytes([208]),
                 b'[[{"text": "a"' + bytes([208]), b'[[{"text": "\\' + bytes([208]), b'[[{"text": "\xd0a', b'[[{"text": "\xed\xa0',
                 # Numbers.
                 b'[[{"start": 01', b'[[{"start": 1.e', b'[[{"start": +', b'[[{"start": .5', b'[[{"start": NaN, ', b'[[{"end": N', b'[[{"end": -I',
                 b'[[{"start": 1e999', b'[[{"start": 1e999, ', b'[[{"start": --', '[[{"start": ١'.encode(), b'[[{"start": 1 ',
                 # The same field twice.
                 b'[[{"text": "a", "text": "b', b'[[{"text": "a", "te', b'[[{"words": [{"text": "a", "text"')


def phrase(key=0, text='Привет', **fields):
    return {**dict(utterance_id=key, track='mic', start=float(key), end=key + 1.0, speech_start=float(key), speech_end=key + 1.0,
                   text=text, words=[dict(text=text, start=float(key), end=key + 1.0)], delay_s=0.1, status='ok', failed_chunks=0,
                   empty_chunks=0, incomplete=False, speaker='Я', speaker_id=None, speaker_confidence=1.0, speaker_level=None,
                   speaker_reason=None, speaker_manual=False, overlap=False, speaker_pending=False), **fields}


def line(*groups):
    return json.dumps(groups, ensure_ascii=False).encode() + b'\n'


def picture(root):
    """Everything below the folder: names, bytes and times of change. Links are not followed."""
    result = {}
    for place, folders, names in os.walk(root):
        for name in folders + names:
            path = Path(place, name)
            info = path.lstat()
            linked = bool(getattr(info, 'st_reparse_tag', 0))
            result[str(path.relative_to(root))] = (info.st_mtime_ns, linked or path.is_dir() or path.read_bytes())
        folders[:] = [name for name in folders if not getattr(Path(place, name).lstat(), 'st_reparse_tag', 0)]
    return result


class ForeignFolders(unittest.TestCase):
    def setUp(self):
        temp = workspace_temp()
        self.folder = temp.__enter__()
        self.addCleanup(temp.__exit__, None, None, None)
        self.root, self.outside = self.folder / 'calls', self.folder / 'outside'
        self.root.mkdir()
        self.outside.mkdir()

    def make(self, folder, journal=TORN, **names):
        folder.mkdir(exist_ok=True)
        (folder / JOURNAL).write_bytes(journal)
        (folder / 'session.txt').write_text('Мои заметки', encoding='utf-8')
        for name, value in names.items():
            (folder / f'{name}.json').write_bytes(value)
        return folder

    def junction(self, name, target):
        link = self.root / name
        _winapi.CreateJunction(str(target), str(link))
        self.addCleanup(lambda: os.path.isjunction(link) and os.rmdir(link))
        return link

    def symlink(self, link, target, directory=False):
        try:
            os.symlink(target, link, target_is_directory=directory)
        except OSError as error:
            if error.winerror != 1314 or os.environ.get('CI'):
                raise
            self.skipTest('Windows gives no right to make symbolic links here')
        self.addCleanup(lambda: os.path.islink(link) and (os.rmdir if directory else os.unlink)(link))

    def untouched(self, *expected):
        """Recovery reports exactly this and changes nothing at all."""
        before = picture(self.folder)
        events = list(recover_recordings(self.root))
        self.assertEqual(picture(self.folder), before)
        self.assertEqual(events, list(expected))

    def test_a_foreign_name_is_left_alone(self):
        for name in ('notes', OURS + '-copy', 'x' + OURS, OURS[:-1], '٢٠٢٦٠١٠١-١٠٠٠٠٠-٠٠٠٠٠٠٠٠١'):
            for number, journal in enumerate((TORN, line([phrase()]))):
                with self.subTest(name=name, journal=number):
                    self.make(self.root / name, journal, session=b'{"utterances": []}', recording=b'{"title": "mine"}')
                    self.untouched()
                    self.assertIsNone(find_call(self.root, name))

    def test_the_start_of_the_service_leaves_a_foreign_name_alone(self):
        self.make(self.root / 'notes')
        before, mirror = picture(self.root), Mirror()
        service = CallService(open_session=None, list_devices=None, publish=mirror,
                              recordings=Recordings(self.root, self.folder / 'personal.json'))
        self.addCleanup(service.close)
        service.snapshot()
        self.assertEqual(picture(self.root), before)
        self.assertEqual((mirror.state['recovered'], mirror.state['notices']), ([], []))

    def test_a_junction_is_not_followed(self):
        self.make(self.outside, line([phrase()]))
        self.junction(OURS, self.outside)
        self.untouched()

    def test_a_symbolic_link_is_not_followed(self):
        self.make(self.outside, line([phrase()]))
        self.symlink(self.root / OURS, self.outside, directory=True)
        self.untouched()

    def test_other_walks_do_not_follow_a_junction(self):
        self.make(self.outside, line([phrase()]))
        (self.outside / JOURNAL).unlink()
        (self.outside / 'session.json').write_text(json.dumps(dict(utterances=[phrase()])), encoding='utf-8')
        for track in TRACKS:
            (self.outside / f'{track}.wav').write_bytes(bytes(1000))
        self.junction(OURS, self.outside)
        before = picture(self.folder)
        self.assertEqual(list_calls(self.root), [])
        self.assertEqual(list(old_calls(self.root, 1)), [])
        self.assertIsNone(find_call(self.root, OURS))
        # The start of the service prepares the sound picture of every listed call, in its folder.
        with patch('media_jobs.MediaJobs.enqueue') as enqueue:
            service = CallService(open_session=None, list_devices=None, publish=Mirror(), remove=erase,
                                  recordings=Recordings(self.root, self.folder / 'personal.json'))
            self.addCleanup(service.close)
            service.recordings.keep_sound(1)
            self.assertTrue(service.tidy())
        enqueue.assert_not_called()
        (self.folder / 'personal.json').unlink()
        self.assertEqual(picture(self.folder), before)

    def test_walks_that_look_for_a_known_source_do_not_follow_links(self):
        sound = self.folder / 'lecture.wav'
        sound.write_bytes(bytes(100))
        source = identify(str(sound.resolve()))
        create_import(self.outside, source)
        (self.outside / MARK).write_text('{"id": "record"}', encoding='utf-8')
        jobs = FileJobs.__new__(FileJobs)  # Only the walk is checked: nothing is started.
        for kind in ('junction', 'symbolic link', 'folder'):
            with self.subTest(kind=kind):
                link = self.root / OURS
                if kind == 'junction':
                    self.junction(OURS, self.outside)
                elif kind == 'symbolic link':
                    self.symlink(link, self.outside, directory=True)
                else:
                    self.outside.rename(link)  # The same data in a real folder is found as before.
                ours, place = kind == 'folder', link if kind == 'folder' else self.outside
                before = picture(place)
                try:
                    with patch.object(FileJobs, 'enqueue') as enqueue, patch('file_jobs.media_kind', return_value='audio'):
                        result = jobs.add(self.root, source['path'])
                    self.assertEqual(result.get('same'), OURS if ours else None)
                    self.assertEqual((result['changed'], enqueue.called), (not ours, not ours))
                    self.assertEqual(marked(self.root), {'record': OURS} if ours else {})
                    self.assertEqual(picture(place), before)
                finally:
                    if not ours:
                        os.rmdir(link)
                    for made in self.root.iterdir():
                        if made != link:
                            erase(made)

    def test_our_name_with_a_foreign_journal_is_left_alone_and_reported(self):
        bad = {
            'torn': TORN, 'empty': b'', 'words': b'just text\n', 'number': b'1\n', 'object': b'{"id": 1}\n', 'nothing': b'[]\n',
            'no groups': b'[[]]\n', 'strings': b'[["a"]]\n', 'not utf-8': b'\xff\xfe\n', 'other fields': b'[[{"utterance_id": 1}]]\n',
            'deep': b'[' * 200_000 + b'\n',
            'track': line([phrase(track='video')]), 'text': line([phrase(text='a') | dict(text=1)]),
            'time': line([phrase(start='0')]), 'not a number': line([phrase(start=float('nan'))]),
            'id': line([phrase(utterance_id='0')]), 'words of text': line([phrase(words=['a'])]),
            'two phrases in one': line([phrase(0), phrase(1)]), 'foreign after ours': line([phrase()]) + b'{"id": 1}\n',
        }
        for name, journal in bad.items():
            with self.subTest(journal=name):
                self.make(self.root / OURS, journal)
                before = picture(self.folder)
                events = list(recover_recordings(self.root))
                self.assertEqual(picture(self.folder), before)
                self.assertEqual([event[0] for event in events], ['error'])

    def test_a_foreign_session_beside_our_journal_is_left_alone(self):
        for saved in (b'{"mine": 1}', b'[]', b'{"utterances": [{"a": 1}]}', b'{"utterances": {}}', b'', b'\0' * 50):
            with self.subTest(saved=saved):
                self.make(self.root / OURS, line([phrase()]), session=saved)
                before = picture(self.folder)
                self.assertEqual([event[0] for event in recover_recordings(self.root)], ['error'])
                self.assertEqual(picture(self.folder), before)

    def test_linked_files_inside_our_folder_are_not_followed(self):
        for name in (JOURNAL, 'session.json', LOCK):
            with self.subTest(name=name):
                folder = self.make(self.root / OURS, line([phrase()]))
                target = self.outside / 'target'
                target.write_bytes(line([phrase()]) if name == JOURNAL else json.dumps(dict(utterances=[phrase()])).encode())
                (folder / name).unlink(missing_ok=True)
                self.symlink(folder / name, target)
                self.untouched(('error', 'ValueError'))
                target.unlink()  # A lock opened through a link to nowhere would make a file outside.
                before = picture(self.folder)
                list(recover_recordings(self.root))
                self.assertEqual(picture(self.folder), before)
                (folder / name).unlink()

    def test_a_foreign_folder_does_not_stop_a_real_call(self):
        self.make(self.root / 'notes')
        self.make(self.root / OURS)
        before = picture(self.root)
        real = self.root / OTHER
        real.mkdir()
        append_transcript(real, [[phrase(0)]])
        append_transcript(real, [[phrase(1, 'Пока')]])
        append_transcript(real, [[phrase(0, speaker='Марта')]])
        with (real / JOURNAL).open('ab') as file:
            file.write(TORN)
        (real / 'mic.wav').write_bytes(b'sound')
        self.assertEqual(sorted(recover_recordings(self.root)), [('error', 'ValueError'), ('recovered', OTHER, None)])
        self.assertEqual([(row['speaker'], row['text']) for row in load_utterances(real / 'session.json')],
                         [('Марта', 'Привет'), ('Я', 'Пока')])
        self.assertIn('Марта: Привет', (real / 'session.txt').read_text(encoding='utf-8'))
        self.assertFalse((real / JOURNAL).exists())
        self.assertEqual((real / 'mic.wav').read_bytes(), b'sound')
        after = picture(self.root)
        self.assertEqual({name: after[name] for name in before if name != OTHER}, before)

    def test_a_foreign_tail_is_left_alone_with_a_saved_call_and_after_a_whole_line(self):
        saved = json.dumps(dict(utterances=[phrase()])).encode()
        for tail in FOREIGN_TAILS:
            for whole, names in ((b'', dict(session=saved)), (line([phrase()]), dict(session=saved)), (line([phrase()]), {})):
                for lock in (False, True) if tail is FOREIGN_TAILS[0] else (False,):
                    with self.subTest(tail=tail, whole=bool(whole), saved=bool(names), lock=lock):
                        folder = self.root / OURS
                        for name in (LOCK, 'session.json'):
                            (folder / name).unlink(missing_ok=True)
                        self.make(folder, whole + tail, **names)
                        if lock:
                            (folder / LOCK).touch()
                        before = picture(self.folder)
                        self.assertEqual([event[0] for event in recover_recordings(self.root)], ['error'])
                        self.assertEqual(picture(self.folder), before)

    def test_a_torn_part_has_the_number_of_its_group(self):
        """The number may be cut off too: what is left of it must begin the number of the first part."""
        saved = json.dumps(dict(utterances=[phrase()])).encode()
        for first, ours, foreign in ((1, ('', '1', '1, ', '1, "track": "mi'), ('2', '12', '10, ', '-', '0', '1.', '1e', '1 ', 'n')),
                                     (120, ('', '1', '12', '120', '120, '), ('2', '13', '121', '1200', '12, ', '12}', '-1', '120.', '0')),
                                     (0, ('', '0', '0, '), ('1', '00', '01', '-0', '0.'))):
            begin = line([phrase(first)])[:-3] + b', {"utterance_id": '
            for known, rests in ((True, ours), (False, foreign)):
                for rest in rests:
                    for whole, names in ((b'', dict(session=saved)), (line([phrase()]), {})):
                        for lock in (False, True):
                            with self.subTest(first=first, rest=rest, whole=bool(whole), lock=lock):
                                folder = self.root / OURS
                                for name in (LOCK, 'session.json'):
                                    (folder / name).unlink(missing_ok=True)
                                self.make(folder, whole + begin + rest.encode(), **names)
                                if lock:
                                    (folder / LOCK).touch()
                                before = picture(self.folder)
                                events = [event[0] for event in recover_recordings(self.root)]
                                self.assertEqual(events, ['recovered' if known else 'error'])
                                if known:
                                    self.assertEqual(self.kept(folder), [whole + begin + rest.encode()])
                                else:
                                    self.assertEqual(picture(self.folder), before)

    def test_a_field_written_twice_is_not_ours(self):
        """Only the last of the two would be left after recovery."""
        twice = line([phrase()]).replace(b'"text": ', b'"text": "notes", "text": ', 1)
        saved = json.dumps(dict(utterances=[phrase()]))
        cases = ((twice, {}), (twice[:-1], {}),
                 (line([phrase()]), dict(session=saved.replace('"text": ', '"text": "notes", "text": ', 1).encode())))
        for journal, names in cases:
            with self.subTest(names=list(names), end=journal[-1:]):
                self.make(self.root / OURS, journal, **names)
                self.untouched(('error', 'ValueError'))

    def kept(self, folder):
        """What recovery put aside. It is removed, so that the next case starts anew."""
        found = list(folder.glob('transcript-torn-*.jsonl'))
        data = [path.read_bytes() for path in found]
        for path in found:
            path.unlink()
        return data

    def test_a_torn_edit_of_a_saved_call_changes_no_text_and_is_kept(self):
        saved = json.dumps(dict(sample_rate=16000, utterances=[phrase()])).encode()
        edit = line([phrase(text='Привет, «Марта» "\n\t\\/\x01😀', speaker='Марта', speaker_id=-1, speaker_level='weak', speaker_manual=True,
                            word_offset=0, delay_s=1e-05, start=12.5, end=None,
                            words=[dict(text='Привет', start=0.0, end=None, other=[1, 'привет'], fixed=''),
                                   dict(text='два', start=1, end=1e+16)]),
                     phrase(text='', words=[], status='unrecognized', incomplete=True, fixed='три')],
                    [phrase(120, speaker='Марта'), phrase(120, 'Пока')])[:-1]
        for cut in range(len(edit)):
            with self.subTest(cut=cut):
                folder = self.make(self.root / OURS, edit[:cut], session=saved)
                self.assertEqual(list(recover_recordings(self.root)), [('recovered', OURS, None)])
                self.assertEqual((folder / 'session.json').read_bytes(), saved)
                self.assertEqual((folder / 'session.txt').read_text(encoding='utf-8'), 'Мои заметки')
                self.assertFalse((folder / JOURNAL).exists())
                self.assertEqual(self.kept(folder), [edit[:cut]] if cut else [])
        # Only the end of the line is missing: the edit is whole and is not lost.
        self.make(self.root / OURS, edit, session=saved)
        self.assertEqual(list(recover_recordings(self.root)), [('recovered', OURS, None)])
        self.assertEqual([row['speaker'] for row in load_utterances(folder / 'session.json')], ['Марта', 'Я', 'Марта', 'Я'])
        self.assertEqual(self.kept(folder), [])

    def test_a_torn_phrase_after_whole_lines_is_kept(self):
        last = line([phrase(1, 'Пока')])[:-1]
        for tail in (b'[', last[:60], last[:-1], last[:60] + bytes(50), bytes(50)):  # Windows may leave zeros after a power cut.
            with self.subTest(tail=tail):
                folder = self.make(self.root / OURS, line([phrase()]) + tail)
                self.assertEqual(list(recover_recordings(self.root)), [('recovered', OURS, None)])
                self.assertEqual([row['text'] for row in load_utterances(folder / 'session.json')], ['Привет'])
                self.assertEqual(self.kept(folder), [line([phrase()]) + tail])
                (folder / 'session.json').unlink()
        self.make(self.root / OURS, line([phrase()]) + last)
        self.assertEqual(list(recover_recordings(self.root)), [('recovered', OURS, None)])
        self.assertEqual([row['text'] for row in load_utterances(folder / 'session.json')], ['Привет', 'Пока'])

    def test_every_line_the_program_writes_is_known_at_any_cut(self):
        """A new field must be added to PART or WORD, or a torn journal of a real call would not be recovered."""
        written, append = [], append_transcript

        def remember(folder, groups):
            written.append(json.dumps(groups, ensure_ascii=False).encode())
            append(folder, groups)

        with patch('session.append_transcript', remember), patch('demo.append_transcript', remember, create=True):
            session = DemoSession(self.root, pace=0.01)
            while session.events.get(timeout=10)[0] != 'speaker_update':
                pass
            self.assertTrue(session.edit_speaker(speaker=1, name='Марта'))
            session.stop()
            while session.events.get(timeout=30)[0] != 'done':
                pass
        self.assertTrue(written)
        for data in written[:3] + written[-1:]:
            for cut in range(len(data)):
                self.assertTrue(own_beginning(data[:cut]), data[:cut])

    def test_a_call_of_another_copy_is_not_reported_as_broken(self):
        folder = self.make(self.root / OURS, b'')
        with recording_lock(folder) as free:
            self.assertTrue(free)
            self.assertEqual(list(recover_recordings(self.root)), [])
        self.assertEqual((folder / JOURNAL).read_bytes(), b'')


if __name__ == '__main__':
    unittest.main()
