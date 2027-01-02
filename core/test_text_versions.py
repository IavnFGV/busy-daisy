"""The text of a recording is replaced, and speakers and minutes follow it by time."""

import json
import time
import unittest
from unittest.mock import patch

from diarization import default_speaker
from session import load_utterances, write_transcript
from test_session import workspace_temp
from text_versions import FRESH, PREVIOUS, exchange, move_references, previous, said, with_speakers


def row(key, words, speaker=None, manual=False, name=None):
    words = [dict(text=word, start=at, end=at + .4) for word, at in words]
    result = default_speaker(dict(
        utterance_id=key, track='system', start=words[0]['start'], end=words[-1]['end'], speech_start=words[0]['start'],
        speech_end=words[-1]['end'], text=' '.join(word['text'] for word in words), words=words, delay_s=0, status='ok',
        failed_chunks=0, empty_chunks=0, incomplete=False))
    if speaker is not None:
        result.update(speaker_id=speaker, speaker=name or f'Собеседник {speaker}', speaker_level='certain', speaker_manual=manual)
    return result


def empty(key, start, end):
    return {**row(key, [('', start)]), 'end': end, 'speech_end': end, 'text': '', 'words': [], 'status': 'unrecognized',
            'empty_chunks': 1, 'incomplete': True}


OLD = [row(0, [('раз', 1), ('два', 2)], 1, name='Вера'), row(1, [('три', 4), ('четыре', 5)], 2, manual=True), row(2, [('пять', 60)])]
NEW = [row(0, [('раз', 1.1), ('два,', 2), ('три', 4.1), ('четыре', 5)]), row(1, [('новое', 30)]), row(2, [('пять', 60)])]


class TextVersionsTests(unittest.TestCase):
    def folder(self, rows):
        folder = self.enterContext(workspace_temp())
        write_transcript(folder, rows)
        return folder

    def test_speakers_follow_the_time(self):
        rows = with_speakers(NEW, OLD)
        self.assertEqual([(x['utterance_id'], x['text'], x['speaker'], x['speaker_id'], x['speaker_manual']) for x in rows], [
            (0, 'раз два,', 'Вера', 1, False), (0, 'три четыре', 'Собеседник 2', 2, True),
            (1, 'новое', 'Собеседники', None, False), (2, 'пять', 'Собеседники', None, False)])
        self.assertEqual((rows[1]['start'], rows[1]['end']), (4.1, 5.4))
        self.assertEqual(said(rows), said(NEW))

    def test_place_without_words_keeps_its_speaker_both_ways(self):
        gap = {**empty(0, 1, 6), 'speaker_id': 3, 'speaker': 'Глеб'}
        self.assertEqual({x['speaker'] for x in with_speakers([row(0, [('раз', 2), ('два', 5)])], [gap])}, {'Глеб'})
        self.assertEqual(with_speakers([empty(0, 1, 2.4)], OLD)[0]['speaker'], 'Вера')

    def test_minutes_point_to_the_same_moment(self):
        def item(ref, **more):
            return dict(ref=ref, answer=None, cancelled=None, owner=None, **more)
        items = [item([1, 0]), {**item([0, 1]), 'answer': dict(text='да', ref=[2, 0]), 'owner': dict(name='Вера'), 'cancelled': dict(ref=None)}]
        moved = move_references(items, OLD, with_speakers(NEW, OLD))
        self.assertEqual([x['ref'] for x in moved], [[0, 2], [0, 0]])
        self.assertEqual((moved[1]['answer'], moved[1]['owner'], moved[1]['cancelled']), (dict(text='да', ref=[2, 0]), dict(name='Вера'), dict(ref=None)))
        self.assertEqual(items[0]['ref'], [1, 0])

    def test_texts_change_places_and_return_exactly(self):
        folder = self.folder(OLD)
        before = load_utterances(folder / 'session.json')
        self.assertIsNone(previous(folder))
        self.assertTrue(exchange(folder, NEW, later=False))
        self.assertEqual(previous(folder), 'earlier')
        self.assertFalse((folder / FRESH).exists())
        fresh = load_utterances(folder / 'session.json')
        self.assertTrue(exchange(folder, json.loads((folder / PREVIOUS).read_text('utf-8'))['utterances'], later=True))
        self.assertEqual((load_utterances(folder / 'session.json'), previous(folder)), (before, 'later'))
        self.assertTrue(exchange(folder, json.loads((folder / PREVIOUS).read_text('utf-8'))['utterances'], later=False))
        self.assertEqual(said(load_utterances(folder / 'session.json')), said(fresh))

    def test_a_name_given_after_the_change_stays_when_the_text_returns(self):
        folder = self.folder(OLD)
        exchange(folder, NEW, later=False)
        rows = load_utterances(folder / 'session.json')
        write_transcript(folder, [{**x, 'speaker': 'Марта'} if x['speaker_id'] == 1 else x for x in rows])
        exchange(folder, json.loads((folder / PREVIOUS).read_text('utf-8'))['utterances'], later=True)
        self.assertEqual([x['speaker'] for x in load_utterances(folder / 'session.json')], ['Марта', 'Собеседник 2', 'Собеседники'])

    def test_same_text_or_a_failure_changes_nothing(self):
        folder = self.folder(OLD)
        before = (folder / 'session.json').read_bytes()
        self.assertFalse(exchange(folder, [default_speaker(x) for x in OLD], later=False))
        with self.assertRaises(ValueError):
            exchange(folder, [], later=False)
        with self.assertRaises(OSError):
            exchange(folder, NEW, later=False, move_minutes=lambda old, new, back: (_ for _ in ()).throw(OSError()))
        with patch('text_versions.write_transcript', side_effect=OSError), self.assertRaises(OSError):
            exchange(folder, NEW, later=False)
        self.assertEqual(((folder / 'session.json').read_bytes(), previous(folder)), (before, None))

    def test_long_recording_is_quick(self):
        rows = [row(i, [(f'слово{i}', i * 2), ('ещё', i * 2 + .7)], i % 4) for i in range(12_000)]
        started = time.perf_counter()
        move_references([dict(ref=[5, 0], answer=None, cancelled=None, owner=None)], rows, with_speakers(rows, rows))
        self.assertLess(time.perf_counter() - started, 10)


if __name__ == '__main__':
    unittest.main()
