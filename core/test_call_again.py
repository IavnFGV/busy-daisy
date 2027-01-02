"""A saved call is heard once more from its two tracks (#302). All the sound is invented, the models are stand-ins."""

import json
import os
from queue import SimpleQueue
import time
import unittest
from unittest.mock import Mock, patch

import numpy as np

from archive import PastSession, choice_of, describe, drop_sound, files, sound_question, unread
from audio import WaveOutput
from diarization import default_speaker
from file_audio import AWAY, MediaError
from file_jobs import KILLED
from file_process import Worker
from file_transcription import Loaded, fill_gaps, hear_again, serve_files
from segment import RATE, Word
from session import JOURNAL, Session, load_utterances, recording_lock, store_json, write_transcript
from service import CallService, CommandError
from settings import Recordings
from test_service import Mirror
from test_session import Recorded, workspace_temp
from text_versions import FRESH, PREVIOUS, exchange, move_references, previous, with_speakers


OLD = '20200101-120000-000000001'
SAID = ['привет', 'это', 'я', 'добрый', 'день', 'договорились', 'завтра', 'в', 'пять', 'хорошо', 'пока', 'ещё']


class Speech:
    """Hears speech wherever there is any sound."""
    step = 0.01

    def probabilities(self, samples):
        padded = np.pad(samples, (0, 160 - len(samples) % 160))
        return (padded.reshape(-1, 160) != 0).any(axis=1).astype(float)


class Ears:
    """Every word is its own constant level, so a word tells which sound it was heard in, and when."""

    def __init__(self, deaf=(), fail=None):
        self.deaf, self.fail, self.longest = deaf, fail, 0

    def decode(self, samples, origin):
        if self.fail:
            raise self.fail
        self.longest = max(self.longest, len(samples))
        edges = np.flatnonzero(np.diff(np.r_[0, samples.astype(int), 0]))
        return [Word(SAID[samples[a] // 100 - 1], origin + int(a), origin + int(b)) for a, b in zip(edges, edges[1:])
                if samples[a] and b - a >= RATE // 5 and SAID[samples[a] // 100 - 1] not in self.deaf]


def models(ears=None):
    return lambda _: (Speech(), ears or Ears())


def sound(seconds, words):
    """Words as (word, second); each lasts 0.3 s."""
    pcm = np.zeros(round(seconds * RATE), dtype='<i2')
    for word, at in words:
        pcm[round(at * RATE):round((at + .3) * RATE)] = 100 * (SAID.index(word) + 1)
    return pcm


def row(key, track, start, end, words=(), **more):
    return {**default_speaker(dict(
        utterance_id=key, track=track, start=start, end=end, speech_start=start, speech_end=end,
        text=' '.join(word for word, _ in words), words=[dict(text=word, start=at, end=at + .3) for word, at in words],
        delay_s=0, status='ok' if words else 'unrecognized', failed_chunks=int(not words), empty_chunks=0, incomplete=not words)), **more}


MIC = [('привет', 1), ('это', 1.5), ('я', 2), ('хорошо', 30), ('пока', 50)]
SYSTEM = [('добрый', 1.2), ('день', 1.7), ('договорились', 25), ('завтра', 25.5), ('пять', 45)]


class CallAgain(unittest.TestCase):
    def setUp(self):
        self.folder = self.enterContext(workspace_temp())
        self.root = self.folder / 'calls'
        self.root.mkdir()
        self.bin = []
        self.events = Mirror()

    def remove(self, path):
        """Instead of the recycle bin of Windows."""
        self.bin.append((path.parent.name, path.name))
        path.unlink()

    def track(self, folder, name, pcm):
        output = WaveOutput(folder / f'{name}.wav', resume=False)
        output.open()
        output.write(pcm.tobytes())
        output.close()

    def call(self, rows, *, name=OLD, seconds=60, mic=MIC, system=SYSTEM, **info):
        folder = self.root / name
        folder.mkdir()
        for track, words in (('mic', mic), ('system', system)):
            if words is not None:
                self.track(folder, track, sound(seconds, words))
        if rows is not None:
            write_transcript(folder, rows)
        store_json(folder / 'recording.json', dict(title='Выдуманный', kind='call', marked=False, length_s=seconds, **info))
        return folder

    def lost_call(self, **more):
        """One phrase of mine was not recognized, and after the 20th second nobody listened to the others."""
        return self.call([row(0, 'mic', 1, 2.3, MIC[:3]), row(1, 'system', 1.2, 2, SYSTEM[:2], speaker='Вера', speaker_id=1),
                          row(3, 'system', 20, 60, speech_end=60), row(2, 'mic', 30, 30.3)], **more)

    def rows(self, folder):
        return load_utterances(folder / 'session.json')

    def told(self, rows):
        return [(x['track'], x['text'], round(x['start'], 1), x['speaker']) for x in rows]

    def service(self, settings=None):
        quiet = patch.object(CallService, 'tidy_loop', lambda service: None)
        quiet.start()
        self.addCleanup(quiet.stop)
        from demo import DemoConnections
        service = CallService(Mock(side_effect=AssertionError('live capture')), lambda: {}, self.events,
                              recordings=Recordings(self.root, settings or self.folder / 'settings.json'), file_settings=lambda: {},
                              remove=self.remove, connections=DemoConnections(pace=0.01))
        self.addCleanup(service.close)
        service.snapshot()
        jobs = service.file_jobs
        for work in (jobs, service.media_jobs):
            work.closed.set()
            work.thread.join(5)
        jobs.closed.clear()
        jobs.before_start = lambda folder: True
        process = self.process = Mock()
        process.worker = process
        process.work = SimpleQueue()
        process.kill.side_effect = lambda: setattr(process.poll, 'return_value', KILLED)
        jobs.start = Mock(return_value=process)
        return service, jobs

    def work(self, folder, command, ears=None):
        """What the worker process does with the request. Its code and its messages."""
        replies = []
        serve_files([json.dumps(dict(id=1, folder=str(folder), settings={}, **{command: True}))], replies.append,
                    loaded=Loaded(models(ears)))
        return replies[-1]['code'], replies[:-1]

    def run_job(self, service, jobs, folder, command, ears=None):
        self.process.poll.return_value = None
        self.assertTrue(service.command(command, dict(call=folder.name)))
        jobs.tick()
        self.assertEqual(jobs.start.call_args.args[1], {command: True})
        jobs.tick()  # The worker is busy: the call has no state of a file to look at, and that is not a reason to stop.
        self.assertFalse(self.process.kill.called)
        self.process.poll.return_value = self.work(folder, command, ears)[0]
        jobs.tick()
        return self.last(folder)

    def last(self, folder):
        return [item for item in self.events.work_updates if item['call'] == folder.name and item['job'] == 'text'][-1]


class PlacesTests(CallAgain):
    def test_lost_places_of_both_tracks_are_heard_in_their_time(self):
        folder = self.lost_call()
        before = self.rows(folder)
        ears = Ears()
        said = []
        self.assertEqual(fill_gaps(folder, {}, models=models(ears), emit=said.append), 0)
        after = self.rows(folder)
        self.assertEqual(self.told(after), [
            ('mic', 'привет это я', 1.0, 'Я'), ('system', 'добрый день', 1.2, 'Вера'),
            ('system', 'договорились завтра', 25.0, 'Собеседники'), ('mic', 'хорошо', 30.0, 'Я'), ('system', 'пять', 45.0, 'Собеседники')])
        self.assertEqual(after[:2], before[:2])
        # The mark keeps its number: the minutes may point to it. What else was said there gets numbers of its own.
        self.assertEqual([x['utterance_id'] for x in after], [0, 1, 3, 2, 4])
        self.assertFalse(any(x['incomplete'] for x in after))
        self.assertLessEqual(ears.longest, 15 * RATE)
        shares = [piece['at_s'] / piece['duration_s'] for piece in said]
        self.assertEqual((shares[0], shares[-1], shares), (0, 1, sorted(shares)))

    def test_a_place_that_stays_silent_stays_marked(self):
        folder = self.lost_call(mic=MIC[:3], system=SYSTEM[:2])
        before = (folder / 'session.json').read_bytes()
        self.assertEqual(fill_gaps(folder, {}, models=models()), 0)
        self.assertEqual((folder / 'session.json').read_bytes(), before)

    def test_a_piece_the_model_cannot_hear_inside_a_long_place_is_marked(self):
        folder = self.lost_call()
        fill_gaps(folder, {}, models=models(Ears(deaf=['пять'])))
        self.assertEqual([(x['text'], round(x['start']), x['status']) for x in self.rows(folder)[2:]],
                         [('договорились завтра', 25, 'ok'), ('хорошо', 30, 'ok'), ('', 45, 'unrecognized')])

    def test_a_long_phrase_of_a_silent_model_is_cut_into_pieces(self):
        long = [('ещё', 10 + n * .5) for n in range(60)]
        folder = self.call([row(0, 'mic', 10, None, speech_end=39.8)], mic=long)
        ears = Ears()
        fill_gaps(folder, {}, models=models(ears))
        said = [word for x in self.rows(folder) for word in x['words']]
        self.assertEqual([round(word['start'], 1) for word in said], [at for _, at in long])
        self.assertLessEqual(ears.longest, 15 * RATE)

    def test_a_mark_without_a_known_end_goes_to_the_end_of_its_track(self):
        folder = self.call([row(0, 'mic', 1, 2.3, MIC[:3]), row(1, 'mic', 20, 25, unfinished=True)])
        fill_gaps(folder, {}, models=models())
        self.assertEqual([x['text'] for x in self.rows(folder)], ['привет это я', 'хорошо', 'пока'])
        self.assertFalse(any('unfinished' in x for x in self.rows(folder)))

    def test_what_a_person_has_written_there_stays(self):
        folder = self.call([row(0, 'mic', 30, 30.3, fixed='Ладно')])
        before = (folder / 'session.json').read_bytes()
        self.assertEqual(fill_gaps(folder, {}, models=models()), 0)
        self.assertEqual((folder / 'session.json').read_bytes(), before)

    def test_a_failure_leaves_everything(self):
        folder = self.lost_call()
        before = (folder / 'session.json').read_bytes()
        with self.assertRaises(Exception):
            fill_gaps(folder, {}, models=models(Ears(fail=RuntimeError())))
        self.assertEqual((folder / 'session.json').read_bytes(), before)


class WholeTests(CallAgain):
    def minutes(self, folder, *places):
        """Minutes whose decisions point to these utterances."""
        items = [dict(id=f'D{n}', kind='decision', text='Решили', heard='Решили', ref=[key, 0], owner=None, due=None, answer=None,
                      cancelled=None, edited=[], deleted=False) for n, key in enumerate(places, 1)]
        (folder / 'minutes.json').write_text(json.dumps(dict(
            version=1, complete=True, items=[{**item, 'utterance': item['ref'][0], 'offset': 0, 'speaker': None, 'label': 'Я'} for item in items],
            source=dict(items=items, counts=dict(topic=0, question=0, decision=len(items), action=0)))), 'utf-8')

    def test_the_whole_call_with_names_corrections_minutes_and_the_way_back(self):
        folder = self.call([
            row(0, 'mic', 1, 2.3, [('превед', 1), ('это', 1.5), ('я', 2)]),
            row(1, 'system', 1.2, 2, [('добрый', 1.2), ('тень', 1.7)], speaker='Вера', speaker_id=1, speaker_manual=True),
            row(2, 'system', 20, 60, speech_end=60), row(3, 'mic', 30, 30.3)])
        rows = self.rows(folder)
        rows[0]['words'][0]['fixed'] = 'Приветствую'
        rows[1]['words'][1]['fixed'] = 'вечер'
        write_transcript(folder, rows)
        before = self.rows(folder)
        self.minutes(folder, 0, 1)
        service, jobs = self.service()
        self.assertTrue(service.open_call(folder.name))
        self.assertEqual(self.run_job(service, jobs, folder, 'recognize_again')['state'], 'done')
        after = self.rows(folder)
        self.assertEqual(self.told(after), [
            ('mic', 'привет это я', 1.0, 'Я'), ('system', 'добрый день', 1.2, 'Вера'), ('system', 'договорились завтра', 25.0, 'Собеседники'),
            ('mic', 'хорошо', 30.0, 'Я'), ('system', 'пять', 45.0, 'Собеседники'), ('mic', 'пока', 50.0, 'Я')])
        self.assertTrue(after[1]['speaker_manual'])
        self.assertTrue(all(x['speaker_id'] is None for x in after if x['track'] == 'mic'))
        shown = [[part['text'] for part in turn['parts']] for turn in service.utterances.values()]
        self.assertEqual(shown[:2], [['Приветствую это я'], ['добрый вечер']])
        # Both speak at once; each decision still points to the track where it was said.
        at = {turn['id']: turn['track'] for turn in service.utterances.values()}
        self.assertEqual([at[item['utterance']] for item in service.state['session']['minutes_items']], ['mic', 'system'])
        self.assertEqual(service.state['session']['previous_text'], 'earlier')
        self.assertTrue(service.command('restore_text', dict(call=folder.name)))
        self.assertEqual(self.rows(folder), before)
        self.assertEqual([item['utterance'] for item in service.state['session']['minutes_items']], [0, 1])
        self.assertTrue(service.command('restore_text', dict(call=folder.name)))
        self.assertEqual(self.rows(folder), after)

    def test_a_text_without_a_single_word_can_be_taken_back_too(self):
        folder = self.call([row(0, 'mic', 0, 60), row(1, 'system', 0, 60)])
        before = self.rows(folder)
        service, jobs = self.service()
        self.assertEqual(self.run_job(service, jobs, folder, 'recognize_again')['state'], 'done')
        self.assertEqual(len([word for x in self.rows(folder) for word in x['words']]), len(MIC + SYSTEM))
        self.assertTrue(service.command('restore_text', dict(call=folder.name)))
        self.assertEqual(self.rows(folder), before)

    def test_nothing_heard_at_all_changes_nothing(self):
        folder = self.lost_call(mic=[], system=[])
        before = (folder / 'session.json').read_bytes()
        service, jobs = self.service()
        self.assertEqual(self.run_job(service, jobs, folder, 'recognize_again')['state'], 'failed')
        self.assertEqual((folder / 'session.json').read_bytes(), before)

    def test_a_call_of_one_track(self):
        folder = self.call([row(0, 'mic', 30, 30.3)], system=None)
        service, jobs = self.service()
        self.run_job(service, jobs, folder, 'recognize_again')
        self.assertEqual({x['track'] for x in self.rows(folder)}, {'mic'})

    def test_sound_left_without_any_text(self):
        """The program was ended before the first phrase, or the journal cannot be read: the sound is all there is."""
        for journal in (None, b'[[{"utterance_id": 1, "track": "mi'):
            with self.subTest(journal=journal):
                folder = self.call(None, name=f'20200101-120000-00000000{2 + bool(journal)}')
                if journal:
                    (folder / JOURNAL).write_bytes(journal)
                service, jobs = self.service()
                self.assertEqual(unread(folder)['state'], 'unread')
                self.assertEqual(self.run_job(service, jobs, folder, 'recognize_again')['state'], 'done')
                self.assertEqual(len(self.rows(folder)), 6)
                self.assertEqual((unread(folder), previous(folder), (folder / JOURNAL).exists()), (None, None, False))
                kept = [path.read_bytes() for path in folder.glob('transcript-torn-*')]
                self.assertEqual(kept, [journal] if journal else [])
                with self.assertRaises(CommandError):
                    service.restore_text(folder.name)

    def test_the_second_model_checks_this_text_too(self):
        folder = self.lost_call()
        other = Ears()
        other.decode = lambda samples, origin, heard=other.decode: [
            Word('договорилась' if word.text == 'договорились' else word.text, word.start, word.end) for word in heard(samples, origin)]
        self.assertEqual(hear_again(folder, {}, models=lambda _: (Speech(), Ears(), other)), 0)
        fresh = json.loads((folder / FRESH).read_text('utf-8'))
        self.assertEqual([word['other'] for x in fresh for word in x['words'] if 'other' in word], [[1, 'договорилась']])

    def test_a_call_that_has_just_ended_is_corrected_where_it_is_shown(self):
        folder = self.lost_call()
        service, jobs = self.service()
        self.assertTrue(service.open_call(folder.name))
        live = service.session = Mock(spec=['folder', 'speakers'], folder=folder)  # What a finished call is before it is opened again.
        self.run_job(service, jobs, folder, 'find_text')
        self.assertIsNot(service.session, live)
        self.assertIsInstance(service.session, PastSession)
        self.assertIn('договорились завтра', [part['text'] for turn in service.utterances.values() for part in turn['parts']])
        self.assertTrue(service.command('fix_text', dict(utterance=2, offset=0, text='Отлично')))
        self.assertEqual(next(x for x in self.rows(folder) if x['utterance_id'] == 2)['words'][0]['fixed'], 'Отлично')


class CarryTests(unittest.TestCase):
    """Corrections follow the sound into another text."""

    def shown(self, new, old):
        from corrections import shown_text
        return [(x['track'], shown_text(x)) for x in with_speakers(new, old)]

    def fixed(self, row, **fixes):
        return {**row, 'words': [{**word, **({'fixed': fixes[word['text']]} if word['text'] in fixes else {})} for word in row['words']]}

    def test_words_heard_in_another_number(self):
        old = [self.fixed(row(0, 'mic', 1, 3, [('алё', 1), ('гараж', 1.4), ('да', 2.5)]), алё='Добрый', гараж='день')]
        self.assertEqual(self.shown([row(0, 'mic', 1, 3, [('алёгараж', 1.1), ('да', 2.5)])], old), [('mic', 'Добрый день да')])
        old = [self.fixed(row(0, 'mic', 1, 3, [('алёгараж', 1.2), ('да', 2.5)]), алёгараж='Добрый день')]
        self.assertEqual(self.shown([row(0, 'mic', 1, 3, [('алё', 1), ('гараж', 1.3), ('да', 2.5)])], old), [('mic', 'Добрый день да')])

    def test_a_crossed_out_word_stays_crossed_out_and_new_words_are_seen(self):
        old = [self.fixed(row(0, 'mic', 1, 3, [('эм', 1), ('да', 2)]), эм='')]
        self.assertEqual(self.shown([row(0, 'mic', 1, 4, [('эм', 1), ('да', 2), ('конечно', 2.8)])], old), [('mic', 'да конечно')])

    def test_a_correction_with_no_sound_left_stays_by_itself(self):
        old = [row(0, 'mic', 1, 2, [('да', 1)]), row(1, 'mic', 5, 6, fixed='Вписано'), self.fixed(row(2, 'system', 9, 10, [('шум', 9)]), шум='Стук')]
        fresh = with_speakers([row(0, 'mic', 1, 2, [('да', 1)]), row(1, 'system', 20, 21, [('нет', 20)])], old)
        self.assertEqual([(x['track'], x.get('fixed'), x['start']) for x in fresh],
                         [('mic', None, 1), ('mic', 'Вписано', 5), ('system', 'Стук', 9), ('system', None, 20)])
        self.assertEqual(len({x['utterance_id'] for x in fresh}), 4)

    def test_what_was_written_by_hand_takes_the_place_of_the_words_found_there(self):
        old = [row(0, 'mic', 5, 6, fixed='Ладно, давай')]
        self.assertEqual(self.shown([row(0, 'mic', 5, 6, [('ладно', 5), ('дай', 5.4)])], old), [('mic', 'Ладно, давай')])

    def test_two_people_at_once_do_not_change_places(self):
        old = [self.fixed(row(0, 'mic', 1, 2, [('да', 1)]), да='Ага'), row(1, 'system', 1, 2, [('нет', 1)], speaker='Вера', speaker_id=1)]
        fresh = with_speakers([row(0, 'system', 1, 2, [('нет', 1)]), row(1, 'mic', 1, 2, [('да', 1)])], old)
        self.assertEqual({x['track']: (x['speaker'], [word.get('fixed') for word in x['words']]) for x in fresh},
                         {'mic': ('Я', ['Ага']), 'system': ('Вера', [None])})
        item = dict(ref=[0, 0], answer=None, cancelled=None, owner=None)
        self.assertEqual(move_references([item], old, fresh)[0]['ref'], [1, 0])


class QueueTests(CallAgain):
    def test_stop_and_failure_leave_the_text(self):
        for command in ('find_text', 'recognize_again'):
            folder = self.lost_call(name=f'20200101-120000-0000000{10 + len(command)}')
            before = (folder / 'session.json').read_bytes()
            service, jobs = self.service()
            self.assertTrue(service.open_call(folder.name))
            for running in (False, True):
                with self.subTest(command=command, running=running):
                    self.process.poll.return_value = None
                    self.assertTrue(service.command(command, dict(call=folder.name)))
                    with self.assertRaisesRegex(CommandError, 'уже обрабатывается'):
                        service.command(command, dict(call=folder.name))
                    with self.assertRaises(CommandError):  # Nobody corrects what is being replaced.
                        service.fix_text(0, 0, 'Другое')
                    if running:
                        jobs.tick()
                    self.assertTrue(service.command('pause_file', dict(call=folder.name)))
                    jobs.tick()
                    self.assertEqual((self.last(folder)['state'], self.last(folder)['reason']), ('skipped', 'stopped'))
                    self.assertEqual((jobs.jobs[folder]['state'], jobs.busy(folder)), ('done', False))
            self.process.kill.reset_mock()
            self.assertEqual(self.run_job(service, jobs, folder, command, Ears(fail=RuntimeError()))['state'], 'failed')
            self.assertEqual(((folder / 'session.json').read_bytes(), previous(folder)), (before, None))

    def test_closing_the_program_leaves_the_text(self):
        folder = self.lost_call()
        before = (folder / 'session.json').read_bytes()
        service, jobs = self.service()
        self.process.poll.return_value = None
        service.command('recognize_again', dict(call=folder.name))
        jobs.tick()
        service.close()
        self.assertTrue(self.process.kill.called)
        self.assertEqual((folder / 'session.json').read_bytes(), before)
        with recording_lock(folder) as free:
            self.assertTrue(free)

    def test_a_live_call_goes_first(self):
        folder = self.lost_call()
        service, jobs = self.service()
        self.process.poll.return_value = None
        service.command('recognize_again', dict(call=folder.name))
        jobs.tick()
        with jobs.live_start():
            pass
        self.assertEqual(self.process.poll(), KILLED)
        jobs.tick()
        jobs.tick()
        self.assertEqual((jobs.jobs[folder]['state'], jobs.start.call_count), ('waiting', 1))
        other = self.lost_call(name='20200101-120000-000000002')
        service.command('find_text', dict(call=other.name))
        jobs.tick()
        self.assertEqual(jobs.start.call_count, 1)
        jobs.live = False
        self.process.poll.return_value = None
        jobs.tick()
        self.assertEqual((jobs.start.call_count, self.last(folder)['state']), (2, 'working'))
        self.process.poll.return_value = self.work(folder, 'recognize_again')[0]
        jobs.tick()
        self.assertEqual((self.last(folder)['state'], len(self.rows(folder))), ('done', 6))

    def test_the_queue_names_the_call(self):
        folder = self.lost_call()
        service, jobs = self.service()
        service.command('find_text', dict(call=folder.name))
        self.assertEqual((jobs.jobs[folder]['name'], jobs.jobs[folder]['duration_s']), ('Выдуманный', 60))


class SoundTests(CallAgain):
    def refused(self, folder, *words, commands=('find_text', 'recognize_again')):
        before = {path.name: path.read_bytes() for path in folder.iterdir()}
        for command in commands:
            service, jobs = self.service()
            with self.assertRaises(CommandError) as told:
                service.command(command, dict(call=folder.name))
            for word in words:
                self.assertIn(word, str(told.exception))
            self.assertEqual((told.exception.code, jobs.busy(folder)), ('unavailable', False))
        left = {path.name: path.read_bytes() for path in folder.iterdir()}
        left.pop('.transcript.lock', None), before.pop('.transcript.lock', None)
        self.assertEqual(left, before)

    def test_no_sound(self):
        folder = self.lost_call()
        for name in ('mic.wav', 'system.wav'):
            (folder / name).unlink()
        self.refused(folder, 'Звука этого звонка нет')

    def test_a_track_is_missing_or_shorter_or_damaged(self):
        def without(folder):
            (folder / 'system.wav').unlink()

        def shorter(folder):
            self.track(folder, 'mic', sound(40, MIC[:3]))

        def cut(folder):
            with (folder / 'mic.wav').open('r+b') as file:
                file.truncate(44 + 20 * 2 * RATE)

        def foreign(folder):
            (folder / 'mic.wav').write_bytes(b'not a sound' * 1000)

        def empty(folder):
            (folder / 'system.wav').write_bytes(b'')

        def swept(folder):
            (folder / 'mic.wav').unlink()
            store_json(folder / 'sound.json', dict(length_s=60))
        for number, harm in enumerate((without, shorter, cut, foreign, empty, swept)):
            with self.subTest(harm=harm.__name__):
                folder = self.lost_call(name=f'20200101-120000-00000010{number}')
                harm(folder)
                self.refused(folder, 'неполный')

    def test_sound_only_in_the_cloud_is_not_touched(self):
        folder = self.lost_call()
        scandir = os.scandir

        class Entry:
            def __init__(self, entry):
                self.entry = entry

            def __getattr__(self, name):
                return getattr(self.entry, name)

            def stat(self, **more):
                info = self.entry.stat(**more)
                away = AWAY if self.entry.name == 'system.wav' else 0
                return Mock(wraps=info, st_size=info.st_size, st_mtime_ns=info.st_mtime_ns, st_file_attributes=info.st_file_attributes | away,
                            st_reparse_tag=0)

        class Listing:
            def __init__(self, path):
                self.inner = scandir(path)

            def __enter__(self):
                return (Entry(entry) for entry in self.inner)

            def __exit__(self, *_):
                self.inner.close()
        service, jobs = self.service()
        opened, usual = [], type(folder).open
        with patch('call_sound.os.scandir', Listing), patch.object(type(folder), 'open', lambda path, *a, **k: opened.append(path.name) or usual(path, *a, **k)):
            for command in ('find_text', 'recognize_again'):
                with self.assertRaisesRegex(CommandError, 'в облаке'):
                    service.command(command, dict(call=folder.name))
            with self.assertRaises(MediaError):  # It may have gone there while the call waited for its turn.
                fill_gaps(folder, {}, models=models())
        self.assertEqual([name for name in opened if name != 'settings.json'], [])

    def test_words_whose_sound_was_not_written_are_not_lost(self):
        folder = self.lost_call(audio_gaps=dict(mic=dict(source_s=0, disk_s=3, source_ranges_s=[], disk_ranges_s=[[0, 3]])))
        self.refused(folder, 'не записалась', commands=['recognize_again'])
        service, jobs = self.service()
        self.assertEqual(self.run_job(service, jobs, folder, 'find_text')['state'], 'done')

    def test_a_text_that_is_not_saved_yet(self):
        folder = self.lost_call()
        service, jobs = self.service()
        (folder / JOURNAL).write_text(json.dumps([[row(0, 'mic', 1, 2, MIC[:1])]]) + '\n', 'utf-8')  # The disk was full at the end.
        for command in ('find_text', 'recognize_again'):
            with self.assertRaisesRegex(CommandError, 'не сохранён'):
                service.command(command, dict(call=folder.name))

    def test_speakers_are_looked_for_in_files_only(self):
        self.refused(self.lost_call(), 'из файла', commands=['find_speakers'])


class TermTests(CallAgain):
    """The sound of old calls, with an invented recycle bin (#303)."""

    def start(self):
        settings = self.folder / 'settings.json'
        settings.write_text(json.dumps(dict(keep_sound_days=30)), 'utf-8')
        service, jobs = self.service(settings)
        return service, jobs

    def test_sound_waits_for_its_turn_to_be_heard(self):
        whole = self.call([row(0, 'mic', 1, 2.3, MIC[:3])], mic=MIC[:3], system=[])
        service, jobs = self.start()
        self.process.poll.return_value = None
        service.command('recognize_again', dict(call=whole.name))
        service.tidy()
        self.assertEqual(self.bin, [])
        service.command('pause_file', dict(call=whole.name))
        service.tidy()
        self.assertEqual([name for _, name in self.bin], ['mic.wav', 'system.wav'])

    def test_the_question_stays_until_the_words_are_found(self):
        folder = self.lost_call()
        service, jobs = self.start()
        service.tidy()
        self.assertEqual([item['call'] for item in self.events.state['sound_waiting']['items']], [OLD])
        self.assertEqual(self.run_job(service, jobs, folder, 'find_text', Ears(deaf=['пять']))['state'], 'done')
        service.tidy()
        self.assertEqual((self.events.state['sound_waiting']['items'][0]['why']['phrases'], self.bin, choice_of(folder, files(folder))), (1, [], None))
        self.process.kill.reset_mock()
        self.assertEqual(self.run_job(service, jobs, folder, 'find_text')['state'], 'done')
        self.assertTrue(service.tidying.is_set())  # The question is looked at again at once, not in a day.
        service.tidy()
        self.assertIsNone(self.events.state['sound_waiting'])
        self.assertEqual([name for _, name in self.bin], ['mic.wav', 'system.wav'])

    def test_a_call_restored_in_part_is_whole_after_all_of_it_is_heard(self):
        folder = self.call([row(0, 'mic', 1, 2.3, MIC[:3])])
        store_json(folder / 'recovery.json', dict(version=1, journals={'transcript-torn-1.jsonl': [2.3]}, text_until_s=2.3, sound_s=60))
        service, jobs = self.start()
        self.assertEqual(unread(folder)['state'], 'partial')
        self.run_job(service, jobs, folder, 'recognize_again')
        self.assertEqual((unread(folder), sound_question(folder), describe(folder)['unread']), (None, None, None))
        # The text from before is as incomplete as it was.
        self.assertTrue(service.command('restore_text', dict(call=OLD)))
        self.assertEqual(unread(folder)['state'], 'partial')
        self.assertFalse(drop_sound(folder, self.remove))
        self.assertTrue(service.command('restore_text', dict(call=OLD)))
        self.assertIsNone(unread(folder))
        # Something was lost after that: it is another loss.
        store_json(folder / 'recovery.json', dict(version=1, journals={'transcript-torn-2.jsonl': [50]}, text_until_s=None, sound_s=None))
        self.assertEqual(unread(folder)['state'], 'partial')

    def test_an_exchange_cut_off_in_the_middle_does_not_open_the_way_to_the_bin(self):
        folder = self.call([row(0, 'mic', 1, 2.3, MIC[:3])])
        store_json(folder / 'recovery.json', dict(version=1, journals={'transcript-torn-1.jsonl': [2.3]}, text_until_s=2.3, sound_s=60))
        hear_again(folder, {}, models=models())
        kept = {}

        def stop(*_):
            kept.update({path.name: path.read_bytes() for path in folder.iterdir() if path.name in (PREVIOUS, 'session.json')})
            raise OSError
        with patch('text_versions.write_transcript', side_effect=stop), self.assertRaises(OSError):
            exchange(folder, json.loads((folder / FRESH).read_text('utf-8')), later=False)
        for name, data in kept.items():
            (folder / name).write_bytes(data)  # As the end of the program would leave it.
        self.assertEqual(unread(folder)['state'], 'partial')
        self.assertFalse(drop_sound(folder, self.remove))


class RecordedTests(CallAgain):
    """A call recorded by the program itself, whose detector of speech does not work at all (#300)."""

    def record(self, vad):
        sounds = dict(mic=sound(60, MIC), system=sound(60, SYSTEM))
        session = Session({'recordings': self.root}, {track: lambda _, track=track: Recorded(sounds[track]) for track in sounds},
                          duration=60 * RATE, models=(vad, Ears()))
        session.clock.started -= 600
        self.addCleanup(session.worker.join, 5)
        self.addCleanup(session.stop)
        session.worker.join(30)
        self.assertFalse(session.worker.is_alive())
        return session.folder

    def test_heard_again_it_is_the_same_as_heard_well_at_once(self):
        class Broken(Speech):
            def probabilities(self, samples):
                raise RuntimeError

        def said(folder):
            return [(x['track'], x['text'], x['start'], x['speaker']) for x in self.rows(folder)]
        well = said(self.record(Speech()))
        self.assertEqual(sum(len(text.split()) for _, text, _, _ in well), len(MIC + SYSTEM))
        for command in ('find_text', 'recognize_again'):
            with self.subTest(command=command):
                folder = self.record(Broken())
                self.assertEqual([text for _, text, _, _ in said(folder)], ['', ''])
                service, jobs = self.service()
                self.assertEqual(self.run_job(service, jobs, folder, command)['state'], 'done')
                self.assertEqual(said(folder), well)


class WorkerTests(CallAgain):
    def test_a_real_process_without_models_leaves_the_call_as_it_was(self):
        folder = self.lost_call()
        before = (folder / 'session.json').read_bytes()
        worker = Worker(folder, dict(recognize_again=True))
        try:
            worker.send()
            until = time.monotonic() + 120  # A busy computer starts a process slowly.
            while worker.request[0] not in worker.results and worker.exit_after_replies() is None and time.monotonic() < until:
                time.sleep(.05)
            self.assertEqual(worker.results.get(worker.request[0]), 1)
        finally:
            worker.close()
            worker.wait(5)
        self.assertEqual((folder / 'session.json').read_bytes(), before)


if __name__ == '__main__':
    unittest.main()
