import json
import threading
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import numpy as np

from audio import BLOCK
from corrections import applied, shown_text
from file_transcription import Pieces
from second import SecondListener, marks, ukrainian, variants
from segment import RATE, Piece, Word
import session as session_module
from session import Session
from test_session import Signal, TestVAD, workspace_temp



class VariantTests(unittest.TestCase):
    def check(self, mine, theirs, expected):
        self.assertEqual(variants(mine.split(), theirs.split()), expected)

    def test_another_word_is_a_variant(self):
        self.check('пришёл ворнинг утром', 'пришёл warning утром', {1: (1, 'warning')})
        self.check('наш пул реквест готов', 'наш pull request готов', {1: (1, 'pull'), 2: (1, 'request')})
        self.check('это код ревью завтра', 'это codereview завтра', {1: (2, 'codereview')})

    def test_words_that_do_not_match_one_by_one_stay_together(self):
        self.check('у нас ворнинг мониторинг и всё', 'у нас warning в мониторинге всё', {2: (3, 'warning в мониторинге')})

    def test_english_in_russian_letters_and_another_phrase_are_not_variants(self):
        self.check('we are happy', 'ви а хэппи', {})
        self.check('а раз два три четыре пять б', 'а совсем другие слова тут стоят б', {})

    def test_the_punctuation_stays_with_the_first_model(self):
        self.check('Нажми реквест, потом', 'Нажми Request. потом', {1: (1, 'Request,')})
        self.check('всё. ворнинг тут', 'всё. Warning тут', {1: (1, 'warning')})
        self.check('Ворнинг тут', 'warning тут', {0: (1, 'Warning')})

    def test_looks_are_not_a_variant(self):
        self.check("Да, ещё 2 don't.", 'да еще two dont', {})
        self.check('code review', 'codereview', {})

    def test_a_word_only_one_model_heard_is_not_a_variant(self):
        self.check('ну вот так', 'вот так', {})
        self.check('вот так', 'ну вот так', {})

    def test_ukrainian_is_known_by_its_letters(self):
        self.assertTrue(ukrainian('Привіт, як її справи'.split()))
        self.assertFalse(ukrainian('Привет как дела'.split()))
        self.assertFalse(ukrainian('One і letter'.split()))
        self.assertFalse(ukrainian([]))


class MarkTests(unittest.TestCase):
    def row(self, *words):
        words = [dict(text=word) if isinstance(word, str) else word for word in words]
        return dict(text=' '.join(word['text'] for word in words), words=words)

    def test_place_in_the_shown_text(self):
        row = self.row('наш', dict(text='код', other=[2, 'code review']), 'ревью', 'готов')
        self.assertEqual(marks(row, shown_text(row)), [dict(at=4, length=9, text='code review', word=1, start=None)])

    def test_a_corrected_word_is_not_doubtful_and_the_next_one_moves(self):
        row = self.row(dict(text='ворнинг', other=[1, 'warning']), dict(text='ту', other=[1, 'тут']))
        fixed, = applied([row], {0: 'a warning'})
        self.assertEqual(marks(fixed, shown_text(fixed)), [dict(at=10, length=2, text='тут', word=1, start=None)])

    def test_a_variant_cut_by_another_speaker_is_not_shown(self):
        row = self.row('да', dict(text='код', other=[2, 'code review']))
        self.assertEqual(marks(row, shown_text(row)), [])
        self.assertEqual(marks(dict(text='', words=[]), ''), [])


class ListenerTests(unittest.TestCase):
    piece = Piece('final', 0, np.ones(RATE, np.int16), 0, RATE, None)

    def test_what_is_left_is_heard_at_the_end(self):
        said, ready = [], threading.Event()

        def load(progress):
            ready.wait(5)
            return SimpleNamespace(decode=lambda sound, origin: [Word('да', origin, None)])

        listener = SecondListener(load, lambda key, words: said.append((key, [word.text for word in words])))
        listener.put(1, [self.piece])
        listener.put(2, [self.piece])
        ready.set()
        listener.finish(5, poll=.01)
        self.assertEqual(said, [(1, ['да']), (2, ['да'])])
        self.assertFalse(listener.failed)

    def test_a_broken_or_silent_model_is_left_behind(self):
        def broken(progress):
            raise OSError('no file')

        listener = SecondListener(broken, self.fail)
        listener.finish(5, poll=.01)
        self.assertTrue(listener.failed)
        stuck = threading.Event()
        listener = SecondListener(lambda progress: stuck.wait(20), self.fail)
        listener.finish(.05, poll=.01)
        self.assertTrue(listener.failed)
        stuck.set()


class FileTests(unittest.TestCase):
    def heard(self, first, second, kinds=('final',)):
        def model(said):
            def decode(sound, origin):
                if said is None:
                    raise OSError('gone')
                return [Word(word, origin + n * RATE, origin + n * RATE + RATE // 2) for n, word in enumerate(said.split())]
            return SimpleNamespace(decode=decode)

        pieces = Pieces(model(first), [], [], model(second))
        for index, kind in enumerate(kinds):
            start = 20 * RATE * index
            size = RATE * len(first.split())
            pieces(Piece(kind, start, np.ones(size, np.int16), start, start + size, None))
        return pieces.rows

    def test_a_file_gets_the_same_variants(self):
        rows = self.heard('пришёл ворнинг', 'пришёл warning', ('final', 'final'))
        self.assertEqual([[word.get('other') for word in row['words']] for row in rows], [[None, [1, 'warning']]] * 2)
        self.assertEqual(rows[0]['text'], 'пришёл ворнинг')

    def test_a_ukrainian_phrase_of_a_file(self):
        row, = self.heard('правит як справы', 'привіт як справи її')
        self.assertEqual(row['text'], 'привіт як справи її')

    def test_a_broken_second_model_does_not_stop_the_file(self):
        rows = self.heard('раз два', None, ('final', 'final'))
        self.assertEqual([row['text'] for row in rows], ['раз два'] * 2)


class SessionTests(unittest.TestCase):
    def call(self, first, second, memory=8e9, track='mic'):
        """A short call where one model writes and another one checks. The saved rows and the events."""
        def model(said):
            if said is None:
                raise OSError('no file')
            return SimpleNamespace(device='CPU', decode=lambda sound, origin: [
                Word(word, origin + n * RATE // 10, origin + (n + 1) * RATE // 10) for n, word in enumerate(said.split())])

        with workspace_temp() as folder, patch.object(session_module, 'load_recognizer', lambda settings, progress: model(second)), \
                patch.object(session_module.psutil, 'virtual_memory', lambda: SimpleNamespace(available=memory, total=16e9, percent=50, used=8e9)):
            session = Session(dict(recordings=folder, second_model='parakeet'),
                              {name: lambda _, on=name == track: Signal(int(on)) for name in ('mic', 'system')},
                              duration=6 * BLOCK, models=(TestVAD(), model(first)))
            session.worker.join(20)
            self.assertFalse(session.worker.is_alive())
            events = []
            while not session.events.empty():
                events.append(session.events.get())
            return json.loads((session.folder / 'session.json').read_text(encoding='utf-8'))['utterances'], events

    def test_the_words_stay_and_the_variant_lies_beside(self):
        for track in ('mic', 'system'):
            (row,), events = self.call('пришёл ворнинг', 'пришёл warning', track=track)
            self.assertEqual(row['text'], 'пришёл ворнинг')
            self.assertEqual([word.get('other') for word in row['words']], [None, [1, 'warning']])
            kinds = [kind for kind, _ in events]
            self.assertLess(kinds.index('final'), kinds.index('speaker_update'))
            self.assertEqual(self.checking(events), [True, False])
            self.assertNotIn('checking', row)

    def checking(self, events):
        return [part.get('checking', False) for kind, item in events if kind in ('final', 'speaker_update')
                for part in ([item] if kind == 'final' else item[1])]

    def test_the_check_ends_without_variants_and_with_a_broken_model(self):
        for second in ('пришёл ворнинг', None):
            (row,), events = self.call('пришёл ворнинг', second)
            self.assertEqual(row['text'], 'пришёл ворнинг')
            self.assertFalse(self.checking(events)[-1])

    def test_a_ukrainian_phrase_comes_from_the_second_model(self):
        for track in ('mic', 'system'):
            (row,), _ = self.call('правит як справы', 'привіт як її справи', track=track)
            self.assertEqual((row['text'], len(row['words'])), ('привіт як її справи', 4))

    def test_little_memory_leaves_one_model(self):
        (row,), events = self.call('пришёл ворнинг', 'пришёл warning', memory=1e9)
        self.assertNotIn('other', row['words'][1])
        self.assertNotIn('speaker_update', [kind for kind, _ in events])


if __name__ == '__main__':
    unittest.main()
