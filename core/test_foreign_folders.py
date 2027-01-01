"""A start of the program and a walk over the folder of recordings never touch what is not ours (#310)."""

import json
import os
from pathlib import Path
import unittest
from unittest.mock import patch

import _winapi

from archive import erase, find_call, list_calls, old_calls
from service import CallService
from session import JOURNAL, TRACKS, append_transcript, load_utterances, recording_lock, recover_recordings
from settings import Recordings
from test_service import Mirror
from test_session import workspace_temp


OURS = '20260101-100000-000000001'
OTHER = '20260101-100001-000000002'
LOCK = '.transcript.lock'
TORN = b'[[{"utterance_id":'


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
        self.addCleanup(lambda: os.path.lexists(link) and os.rmdir(link))
        return link

    def symlink(self, link, target, directory=False):
        try:
            os.symlink(target, link, target_is_directory=directory)
        except OSError as error:
            if error.winerror != 1314 or os.environ.get('CI'):
                raise
            self.skipTest('Windows gives no right to make symbolic links here')
        self.addCleanup(lambda: os.path.lexists(link) and (os.rmdir if directory else os.unlink)(link))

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

    def test_a_torn_edit_of_a_saved_call_keeps_the_saved_text(self):
        saved = json.dumps(dict(sample_rate=16000, utterances=[phrase()])).encode()
        for tail in (b'', b'[', b'[[{', TORN):
            with self.subTest(tail=tail):
                folder = self.make(self.root / OURS, tail, session=saved)
                self.assertEqual(list(recover_recordings(self.root)), [('recovered', OURS, None)])
                self.assertEqual([row['text'] for row in load_utterances(folder / 'session.json')], ['Привет'])
                self.assertFalse((folder / JOURNAL).exists())
        for tail in (b'my notes', b'\0' * 50):
            with self.subTest(tail=tail):
                self.make(self.root / OURS, tail, session=saved)
                self.untouched(('error', 'ValueError'))
        self.make(self.root / OURS, TORN, session=b'{"utterances": []}')
        self.untouched(('error', 'ValueError'))

    def test_a_call_of_another_copy_is_not_reported_as_broken(self):
        folder = self.make(self.root / OURS, b'')
        with recording_lock(folder) as free:
            self.assertTrue(free)
            self.assertEqual(list(recover_recordings(self.root)), [])
        self.assertEqual((folder / JOURNAL).read_bytes(), b'')


if __name__ == '__main__':
    unittest.main()
