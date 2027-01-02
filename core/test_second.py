import gc
import json
import threading
import time
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import numpy as np

from archive import PastSession
from audio import BLOCK
from corrections import applied, shown_text
from diarization import default_speaker
from file_transcription import Pieces
from second import SecondListener, marks, ukrainian, variants
from segment import RATE, Piece, Word
from service import wire_part
import session as session_module
from session import Session, load_utterances, recover_recordings
from test_session import Signal, TestVAD, wave_data, workspace_temp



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


def sound():
    """Seconds of sound in all the pieces that are alive, whoever keeps them."""
    gc.collect()
    return sum(len(item.samples) for item in gc.get_objects() if isinstance(item, Piece) and item.kind in ('split', 'final')) / RATE


def until(check, wait=5):
    deadline = time.perf_counter() + wait
    while not check() and time.perf_counter() < deadline:
        time.sleep(.005)
    return check()


def phrase(seconds=1, kind='final'):
    return Piece(kind, 0, np.ones(round(seconds * RATE), np.int16), 0, round(seconds * RATE), None)


class ListenerTests(unittest.TestCase):
    def setUp(self):
        self.before = sound()
        self.said, self.missed, self.stops = [], [], []

    def listener(self, load, limit=10):
        return SecondListener(load, lambda key, words: self.said.append((key, [word.text for word in words])),
                              self.missed.extend, lambda: self.stops.append(1), limit=limit * RATE)

    def say(self, listener, key, *pieces, track='mic'):
        for piece in pieces or [phrase()]:
            listener.hold(track, piece)
        return listener.put(key, track)

    def held(self):
        return sound() - self.before

    def model(self, decode=lambda sound, origin: [Word('да', origin, None)]):
        return SimpleNamespace(decode=decode)

    def test_what_is_left_is_heard_at_the_end(self):
        ready = threading.Event()

        def load(progress):
            ready.wait(5)
            return self.model()

        listener = self.listener(load)
        self.say(listener, 1)
        self.say(listener, 2)
        ready.set()
        listener.finish(5, poll=.01)
        self.assertEqual(self.said, [(1, ['да']), (2, ['да'])])
        self.assertEqual((listener.failed, self.missed, self.stops, listener.held), (False, [], [], 0))

    def test_a_slow_load_keeps_only_the_newest_sound(self):
        ready = threading.Event()

        def load(progress):
            ready.wait(20)
            return self.model()

        listener = self.listener(load)
        for key in range(240):
            self.assertTrue(self.say(listener, key))
        self.assertEqual((self.held(), listener.held), (10, 10 * RATE))
        self.assertEqual(self.missed, list(range(230)))
        ready.set()
        listener.finish(5, poll=.01)
        self.assertEqual([key for key, _ in self.said], list(range(230, 240)))
        self.assertEqual(self.held(), 0)

    def test_the_bound_is_sound_and_not_phrases(self):
        ready = threading.Event()
        listener = self.listener(lambda progress: ready.wait(20) and self.model())
        for key in range(50):
            self.say(listener, key, phrase(.1))
        self.assertEqual(self.missed, [])
        self.say(listener, 50, phrase(9.5))
        self.assertEqual(self.missed, list(range(45)))
        ready.set()
        listener.finish(5, poll=.01)

    def test_a_phrase_without_end_is_bounded_too(self):
        ready = threading.Event()
        listener = self.listener(lambda progress: ready.wait(20) and self.model())
        for _ in range(240):
            listener.hold('mic', phrase(kind='split'))
            listener.hold('system', phrase(.01, kind='split'))
        self.assertLessEqual(self.held(), 10)
        self.assertFalse(listener.put(1, 'mic'))  # A part of it must not pass for the whole.
        self.assertTrue(listener.put(2, 'system'))
        self.assertTrue(self.say(listener, 3))
        ready.set()
        listener.finish(5, poll=.01)
        self.assertEqual([key for key, _ in self.said], [2, 3])

    def test_a_phrase_without_words_is_let_go(self):
        listener = self.listener(lambda progress: self.model())
        listener.hold('mic', phrase())
        self.assertFalse(listener.put(None, 'mic'))
        self.assertEqual((self.held(), listener.held), (0, 0))
        listener.finish(5, poll=.01)
        self.assertEqual(self.said, [])

    def test_a_failed_load_lets_go_of_the_sound_and_takes_no_more(self):
        ready = threading.Event()

        def load(progress):
            ready.wait(20)
            raise RuntimeError('no file')

        listener = self.listener(load)
        for key in range(8):
            self.say(listener, key)
        listener.hold('system', phrase(kind='split'))
        ready.set()
        self.assertTrue(until(lambda: self.stops))
        self.assertEqual((self.held(), listener.held), (0, 0))
        listener.hold('system', phrase())
        self.assertFalse(listener.put(9, 'system'))
        self.assertFalse(self.say(listener, 10))
        self.assertEqual(self.held(), 0)
        listener.finish(5, poll=.01)
        self.assertEqual((listener.failed, self.stops, self.said), (True, [1], []))

    def test_a_failure_in_the_middle_lets_go_too(self):
        calls, go = [], threading.Event()

        def decode(sound, origin):
            calls.append(1)
            if len(calls) == 2:
                go.wait(20)
                raise OSError('gone')
            return [Word('да', origin, None)]

        listener = self.listener(lambda progress: self.model(decode))
        for key in range(6):
            self.say(listener, key)
        self.assertTrue(until(lambda: len(calls) == 2))
        go.set()
        self.assertTrue(until(lambda: self.stops))
        self.assertEqual((self.held(), listener.held), (0, 0))
        self.assertEqual([key for key, _ in self.said], [0])
        listener.finish(5, poll=.01)

    def test_a_hung_model_lets_go_during_the_call_and_its_late_answer_is_ignored(self):
        entered, release = threading.Event(), threading.Event()

        def decode(sound, origin):
            entered.set()
            release.wait(20)
            return [Word('поздно', origin, None)]

        listener = self.listener(lambda progress: self.model(decode))
        self.say(listener, 0, phrase(kind='split'), phrase(kind='split'), phrase())
        self.assertTrue(entered.wait(5))
        for key in range(1, 5):
            self.say(listener, key)
        for _ in range(9):
            listener.watch(1, 10)
        self.assertEqual(self.stops, [])
        listener.watch(1, 10)
        listener.watch(1, 10)
        self.assertEqual(self.stops, [1])
        self.assertEqual(listener.held, 0)
        self.assertLessEqual(self.held(), 1)  # Only what the native call itself is reading.
        self.assertFalse(self.say(listener, 9))
        release.set()
        listener.thread.join(5)
        self.assertEqual((self.said, self.stops, self.held()), ([], [1], 0))

    def test_an_idle_model_is_not_a_hung_one(self):
        listener = self.listener(lambda progress: self.model())
        self.say(listener, 0)
        self.assertTrue(until(lambda: self.said and not listener.busy))
        for _ in range(100):
            listener.watch(1, 10)
        self.assertEqual((listener.failed, self.stops), (False, []))
        self.assertTrue(self.say(listener, 1))
        listener.finish(5, poll=.01)
        self.assertEqual(len(self.said), 2)

    def test_signs_of_life_of_a_slow_load_count(self):
        ready = threading.Event()
        steps = []

        def load(progress):
            steps.append(progress)
            ready.wait(20)
            return self.model()

        listener = self.listener(load)
        self.assertTrue(until(lambda: steps))
        for _ in range(30):
            listener.watch(9, 10)
            steps[0](1, 2)
        self.assertFalse(listener.failed)
        ready.set()
        listener.finish(5, poll=.01)

    def test_a_broken_or_silent_model_is_left_behind(self):
        def broken(progress):
            raise OSError('no file')

        listener = self.listener(broken)
        listener.finish(5, poll=.01)
        self.assertTrue(listener.failed)
        stuck = threading.Event()
        listener = self.listener(lambda progress: stuck.wait(20))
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

    def unchecked(self, events):
        """What the window shows about every phrase in the end."""
        shown = {}
        for kind, item in events:
            if kind in ('final', 'speaker_update'):
                key, parts = (item['utterance_id'], [item]) if kind == 'final' else item
                shown[key] = [wire_part(part) for part in parts]
        return [(part['checking'], part['unchecked']) for parts in shown.values() for part in parts]

    def test_a_phrase_that_was_not_checked_says_so(self):
        for track in ('mic', 'system'):
            (row,), events = self.call('пришёл ворнинг', None, track=track)
            self.assertEqual((row['text'], row['unchecked']), ('пришёл ворнинг', True))
            self.assertEqual(self.unchecked(events), [(False, True)])
            (row,), events = self.call('пришёл ворнинг', 'пришёл ворнинг', track=track)
            self.assertNotIn('unchecked', row)
            self.assertEqual(self.unchecked(events), [(False, False)])

    def long_call(self, model, *, phrases=4, during=lambda session: None, **patches):
        """Short phrases with pauses between them, in real time. The rows, the events and the session."""
        size = phrases * 6 * BLOCK

        class Talk(Signal):
            def read(self, start, end):
                return (np.arange(start, end) % (6 * BLOCK) < 2 * BLOCK).astype(np.int16), end - start

        def first(sound, origin):
            return [Word('слово', origin, origin + 100)]

        with workspace_temp() as folder, patch.object(session_module, 'load_recognizer', lambda settings, progress: model(progress)), \
                patch.object(session_module.psutil, 'virtual_memory', lambda: SimpleNamespace(available=8e9, total=16e9, percent=50, used=8e9)), \
                patch.multiple(session_module, **{'MODEL_IDLE_S': 30, **patches}):
            session = Session(dict(recordings=folder, second_model='parakeet'), {'mic': lambda _: Talk(), 'system': lambda _: Signal(0)},
                              duration=size, models=(TestVAD(), SimpleNamespace(device='CPU', decode=first)))
            try:
                during(session)
                session.worker.join(30)
                self.assertFalse(session.worker.is_alive())
            finally:
                session.stop()
                session.worker.join(30)
            events = []
            while not session.events.empty():
                events.append(session.events.get())
            sound = wave_data(session.folder / 'mic.wav')
            np.testing.assert_array_equal(sound, Talk().read(0, size)[0])
            rows = load_utterances(session.folder / 'session.json')
            self.assertEqual([row['text'] for row in rows], ['слово'] * phrases)
            self.assertEqual(session.errors, 0)
            return rows, events

    def test_a_model_that_hangs_during_the_call_is_left_behind_at_once(self):
        stuck, hung = threading.Event(), []

        def decode(sound, origin):
            stuck.wait(30)
            return [Word('поздно', origin, origin + 100)]

        def during(session):
            until(lambda: session.second is not None and session.second.failed, 20)
            hung.append((session.second.failed, session.clock.target()[1]))

        try:
            rows, events = self.long_call(lambda progress: SimpleNamespace(decode=decode), during=during, MODEL_IDLE_S=.5)
        finally:
            stuck.set()
        self.assertEqual(hung, [(True, False)])  # The call was still going on.
        self.assertEqual([row.get('unchecked') for row in rows], [True] * 4)
        self.assertEqual(self.unchecked(events), [(False, True)] * 4)

    def test_a_comparison_that_fails_leaves_no_phrase_looking_checked(self):
        replace = Session.replace_words

        def broken(session, row, heard):
            replace(session, row, heard)
            raise RuntimeError('replacement')

        for said, what in (('abc', patch.object(session_module, 'variants', side_effect=RuntimeError('comparison'))),
                           ('привіт її', patch.object(Session, 'replace_words', broken))):
            with self.subTest(said), what:
                rows, events = self.long_call(lambda progress: SimpleNamespace(
                    decode=lambda sound, origin: [Word(word, origin, origin + 100) for word in said.split()]))
                self.assertEqual([row.get('unchecked') for row in rows], [True] * 4)
                self.assertEqual(self.unchecked(events), [(False, True)] * 4)
                self.assertEqual([[word['text'] for word in row['words']] for row in rows], [['слово']] * 4)

    def test_a_phrase_is_as_it_was_after_a_failed_comparison(self):
        heard = dict(words=[Word(word, 0, 100) for word in ('привіт', 'її')], variant=[Word('слова', 0, 100)])
        for track in ('mic', 'system'):
            for name, target in (('words', 'shown_parts'), ('variant', 'shown_parts'), ('words', 'partition')):
                if (track, target) == ('mic', 'partition'):
                    continue
                with self.subTest(track=track, name=name, target=target), workspace_temp() as folder, patch.object(Session, 'run'):
                    session = Session(dict(recordings=folder), {})
                    session.worker.join()
                    row = dict(track=track, start=1.0, end=1.5, speech_start=1.0, speech_end=1.5, text='слово',
                               words=[dict(text='слово', start=1.0, end=1.5)], delay_s=0.0, status='ok', failed_chunks=0,
                               empty_chunks=0, incomplete=False, utterance_id=0)
                    session.results.append(row)
                    session.checking.add(0)
                    if track == 'system':
                        session.diar_state = 'done'
                        session.labels[0] = [default_speaker(row)]
                    session.emit_utterance('final', 0, session.shown_parts(0))
                    before = json.dumps([session.results, session.labels, session.part_ends, session.shown_parts(0)])
                    with patch.object(session.timeline if target == 'partition' else session, target, side_effect=RuntimeError), \
                            self.assertRaises(RuntimeError):
                        session.compare(0, heard[name])
                    self.assertEqual(session.checking, {0})
                    self.assertEqual(json.dumps([session.results, session.labels, session.part_ends, session.shown_parts(0)]), before)
                    session.stop_checking()
                    self.assertEqual((session.checking, session.unchecked), (set(), {0}))
                    self.assertEqual([(part['text'], part['unchecked']) for part in session.shown_parts(0)], [('слово', True)])

    def test_a_failed_load_is_never_followed_by_a_start(self):
        class AtOnce(SecondListener):
            def __init__(self, *args):
                super().__init__(*args)
                self.thread.join(5)  # The load has failed before anybody goes on.

        with patch.object(session_module, 'SecondListener', AtOnce):
            (row,), events = self.call('abc', None)
        states = [item for kind, item in events if kind == 'second_model']
        self.assertEqual((states[0], set(states[1:])), (True, {False}))
        self.assertTrue(row['unchecked'])

    def test_a_failure_in_the_middle_of_the_call_keeps_what_was_checked(self):
        calls = []

        def decode(sound, origin):
            calls.append(1)
            if len(calls) > 2:
                raise OSError('gone')
            return [Word('слова', origin, origin + 100)]

        rows, events = self.long_call(lambda progress: SimpleNamespace(decode=decode))
        self.assertEqual([row.get('unchecked', False) for row in rows], [False, False] + [True] * 2)
        self.assertEqual([row['words'][0].get('other') for row in rows], [[1, 'слова']] * 2 + [None] * 2)
        self.assertEqual(self.unchecked(events), [(False, False)] * 2 + [(False, True)] * 2)

    def test_phrases_dropped_while_the_model_loads_are_marked(self):
        ready = threading.Event()

        def model(progress):
            ready.wait(30)
            return SimpleNamespace(decode=lambda sound, origin: [Word('слово', origin, origin + 100)])

        def during(session):
            until(lambda: len(session.results) == 4, 20)
            ready.set()

        rows, _ = self.long_call(model, during=during, SECOND_BACKLOG_S=1.8)
        marks = [row.get('unchecked', False) for row in rows]
        self.assertIn(False, marks)
        self.assertEqual(marks, sorted(marks, reverse=True))  # The oldest ones go first.
        self.assertTrue(marks[0])

    def test_a_call_cut_off_before_the_check_does_not_look_checked(self):
        with workspace_temp() as folder, patch.object(Session, 'run'):
            session = Session(dict(recordings=folder), {})
            session.worker.join()
            for key, track in enumerate(('mic', 'system', 'mic')):
                row = dict(track=track, start=float(key), end=key + .5, speech_start=float(key), speech_end=key + .5, text='слово',
                           words=[dict(text='слово', start=float(key), end=key + .5)], delay_s=0.0, status='ok', failed_chunks=0,
                           empty_chunks=0, incomplete=False, utterance_id=key)
                session.results.append(row)
                session.checking.add(key)
                if track == 'system':
                    session.labels[key] = [default_speaker(row)]
                session.emit_utterance('final', key, session.shown_parts(key))
            session.compare(2, [SimpleNamespace(text='слово')])
            self.assertNotIn('error', [event[0] for event in recover_recordings(folder)])
            rows = load_utterances(session.folder / 'session.json')
            self.assertEqual([row.get('unchecked', False) for row in rows], [True, True, False])
            opened = PastSession(session.folder)
            self.assertEqual([wire_part(part)['unchecked'] for _, parts in opened.rows() for part in parts], [True, True, False])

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
