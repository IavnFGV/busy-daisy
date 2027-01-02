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


class LinkTests(CallAgain):
    """The minutes point to the same moment of the same track, or to a mark there, and never to what the others said."""

    def item(self, ref, number=1, **more):
        return {**dict(id=f'D{number}', kind='decision', text='Решили', heard='Решили', ref=ref, owner=None, due=None, answer=None,
                       cancelled=None, edited=[], deleted=False), **more}

    def nested(self, one, other):
        return [self.item(one, 1, answer=dict(text='да', ref=other), cancelled=dict(ref=one), owner=dict(ref=other)),
                self.item(other, 2, answer=dict(text='да', ref=one), cancelled=dict(ref=other), owner=dict(ref=one))]

    def refs(self, items):
        return [[item['ref'], *(item[name]['ref'] for name in ('answer', 'cancelled', 'owner'))] for item in items]

    def test_a_mark_of_the_same_track_is_better_than_words_of_the_other(self):
        for mine, other in (('mic', 'system'), ('system', 'mic')):
            with self.subTest(lost=mine):
                old = [row(7, mine, 1, 1.3, [('mine', 1)]), row(8, other, 1, 1.3, [('other', 1)])]
                new = [row(0, other, 1, 1.3, [('other', 1)]), row(1, mine, 1, 1.3)]
                self.assertEqual(self.refs(move_references(self.nested([7, 0], [8, 0]), old, new)),
                                 [[[1, 0], [0, 0], [1, 0], [0, 0]], [[0, 0], [1, 0], [0, 0], [1, 0]]])

    def with_links(self, old, items):
        folder = self.call(old, name=f'20200101-12000{len(list(self.root.iterdir()))}-000000001')
        path = folder / 'minutes.json'
        path.write_text(json.dumps(dict(version=1, complete=True, items=[], source=dict(
            items=items, counts=dict(topic=0, question=0, decision=len(items), action=0)))), 'utf-8')
        return folder, lambda: self.refs(json.loads(path.read_text('utf-8'))['source']['items'])

    def places(self, folder, refs):
        """(track, second, words) of every reference."""
        rows = {x['utterance_id']: x for x in self.rows(folder)}
        return [[(rows[key]['track'], rows[key]['start'], rows[key]['text']) for key, _ in item] for item in refs]

    def test_a_track_without_a_single_row_in_the_new_text(self):
        for mine, other in (('mic', 'system'), ('system', 'mic')):
            with self.subTest(lost=mine):
                old = [row(7, mine, 1, 1.3, [('mine', 1)]), row(8, other, 1, 1.3, [('other', 1)]), row(9, mine, 40, 40.3, [('tail', 40)])]
                folder, refs = self.with_links(old, self.nested([7, 0], [8, 0]))
                before, service = self.rows(folder), self.service()[0]
                new = [row(0, other, 1, 1.3, [('another', 1)])]
                self.assertTrue(service.replace_text(folder, new, later=False))
                self.assertEqual(self.places(folder, refs()), [
                    [(mine, 1, ''), (other, 1, 'another'), (mine, 1, ''), (other, 1, 'another')],
                    [(other, 1, 'another'), (mine, 1, ''), (other, 1, 'another'), (mine, 1, '')]])
                after, moved = self.rows(folder), refs()
                mark = next(x for x in after if x['track'] == mine)
                self.assertEqual((mark['status'], mark['words'], mark['incomplete'], mark['end']), ('unrecognized', [], True, 1.3))
                self.assertEqual(len(after), 2)  # Only what is pointed to needs a mark.
                # Heard again with the same result, the earlier text is still the first one.
                self.assertFalse(service.replace_text(folder, new, later=False))
                for rows, links in ((before, [[[7, 0], [8, 0], [7, 0], [8, 0]], [[8, 0], [7, 0], [8, 0], [7, 0]]]), (after, moved)) * 2:
                    self.assertTrue(service.command('restore_text', dict(call=folder.name)))
                    self.assertEqual((self.rows(folder), refs()), (rows, links))

    def test_a_phrase_that_is_gone_does_not_become_another_phrase(self):
        """The same track has words, but they were said later, or by somebody else just after."""
        old = [row(0, 'system', 1, 1.3, [('да', 1)], speaker='Вера', speaker_id=1),
               row(1, 'system', 1.5, 1.8, [('нет', 1.5)], speaker='Глеб', speaker_id=2), row(2, 'mic', 5, 5.3, [('я', 5)]), row(3, 'mic', 50, 50.3, [('пока', 50)])]
        folder, refs = self.with_links(old, self.nested([0, 0], [2, 0]))
        service, before = self.service()[0], self.rows(folder)
        service.replace_text(folder, [row(0, 'system', 1.5, 1.8, [('нет', 1.5)]), row(1, 'mic', 50, 50.3, [('пока', 50)])], later=False)
        gone, mine = ('system', 1, ''), ('mic', 5, '')
        self.assertEqual(self.places(folder, refs()), [[gone, mine, gone, mine], [mine, gone, mine, gone]])
        self.assertEqual([x['speaker'] for x in self.rows(folder)], ['Вера', 'Глеб', 'Я', 'Я'])
        self.assertTrue(service.command('restore_text', dict(call=folder.name)))
        self.assertEqual((self.rows(folder), refs()[0]), (before, [[0, 0], [2, 0], [0, 0], [2, 0]]))

    def test_the_way_back_through_a_long_mark_is_exact(self):
        words = [(f'слово{n}', 20 + 4 * n) for n in range(10)]
        folder, refs = self.with_links([row(0, 'mic', 20, 56.3, words), row(1, 'system', 1, 1.3, [('да', 1)])], self.nested([0, 1], [0, 8]))
        service, links = self.service()[0], refs()
        service.replace_text(folder, [row(0, 'system', 1, 1.3, [('да', 1)]), row(1, 'mic', 20, 60)], later=False)
        self.assertEqual(refs(), [[[1, 0]] * 4] * 2)
        moved = refs()
        for expected in (links, moved, links):
            service.command('restore_text', dict(call=folder.name))
            self.assertEqual(refs(), expected)

    def test_minutes_made_for_the_new_text_survive_the_earlier_one(self):
        folder, refs = self.with_links([row(0, 'mic', 1, 1.3, [('я', 1)])], [])
        service = self.service()[0]
        service.replace_text(folder, [row(0, 'mic', 1, 1.3, [('я', 1)]), row(1, 'system', 30, 30.3, [('да', 30)])], later=False)
        path = folder / 'minutes.json'
        path.write_text(json.dumps(dict(version=1, complete=True, items=[], source=dict(
            items=self.nested([0, 0], [1, 0]), counts=dict(topic=0, question=0, decision=2, action=0)))), 'utf-8')
        service.command('restore_text', dict(call=folder.name))
        mine, other = ('mic', 1, 'я'), ('system', 30, '')
        self.assertEqual(self.places(folder, refs()), [[mine, other, mine, other], [other, mine, other, mine]])

    def test_minutes_that_cannot_be_saved_leave_everything(self):
        old = [row(7, 'mic', 1, 1.3, [('mine', 1)]), row(8, 'system', 1, 1.3, [('other', 1)])]
        folder, _ = self.with_links(old, self.nested([7, 0], [8, 0]))
        service = self.service()[0]
        names = ('session.json', 'minutes.json')
        before = [(folder / name).read_bytes() for name in names]
        with patch('service.Keeper.save', side_effect=OSError), self.assertRaises(OSError):
            service.replace_text(folder, [row(0, 'system', 1, 1.3, [('another', 1)])], later=False)
        self.assertEqual([(folder / name).read_bytes() for name in names], before)
        self.assertIsNone(previous(folder))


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

    def hear(self, service, jobs, folder, command, deaf=(), ears=None):
        """One run; the detector of speech does not notice the `deaf` words. The sound is as it was."""
        levels = [100 * (1 + SAID.index(word)) for word in deaf]
        notice = Speech.probabilities

        def probabilities(speech, samples):
            samples = samples.copy()
            samples[np.isin(samples, levels)] = 0
            return notice(speech, samples)
        self.process.kill.reset_mock()
        with patch.object(Speech, 'probabilities', probabilities):
            self.assertEqual(self.run_job(service, jobs, folder, command, ears)['state'], 'done')
        service.tidy()

    def assertWaits(self, folder):
        self.assertIn(folder.name, [item['call'] for item in (self.events.state['sound_waiting'] or {}).get('items', [])])
        self.assertEqual(self.bin, [])

    def missed(self, folder):
        return [(x['track'], round(x['speech_start'], 1), round(x['speech_end'], 1), x['text']) for x in self.rows(folder) if x['incomplete']]

    def test_one_word_found_is_not_the_whole_place(self):
        for command in ('find_text', 'recognize_again'):
            with self.subTest(command=command):
                folder = self.lost_call(name=f'20200101-120000-00000000{2 + (command == "find_text")}')
                service, jobs = self.start()
                rows = self.rows(folder)
                rows[0]['words'][0]['fixed'] = 'Здравствуй'
                write_transcript(folder, rows)
                WholeTests.minutes(self, folder, 0, 3)
                before = self.rows(folder)
                service.tidy()
                self.assertWaits(folder)
                self.hear(service, jobs, folder, command, ['пять'])
                self.assertEqual(self.missed(folder), [('system', 45, 45.3, '')])
                self.assertIn('договорились завтра', [x['text'] for x in self.rows(folder)])
                self.assertWaits(folder)
                if command == 'recognize_again':
                    after = self.rows(folder)
                    self.hear(service, jobs, folder, command, ['пять'])  # The same again is not a proof either.
                    self.assertEqual(self.rows(folder), after)
                    self.assertWaits(folder)
                    for expected in (before, after):
                        service.command('restore_text', dict(call=folder.name))
                        service.tidy()
                        self.assertEqual(self.rows(folder), expected)
                        self.assertWaits(folder)
                self.hear(service, jobs, folder, command)
                self.assertEqual(self.missed(folder), [])
                self.assertEqual(self.rows(folder)[0]['words'][0]['fixed'], 'Здравствуй')
                items = json.loads((folder / 'minutes.json').read_text('utf-8'))['source']['items']
                tracks = {x['utterance_id']: x['track'] for x in self.rows(folder)}
                self.assertEqual([tracks[item['ref'][0]] for item in items], ['mic', 'system'])
                self.assertIsNone(self.events.state['sound_waiting'])
                self.assertEqual([name for _, name in self.bin], ['mic.wav', 'system.wav'])
                self.bin.clear()

    def test_a_short_place_understood_in_part(self):
        for command in ('find_text', 'recognize_again'):
            with self.subTest(command=command):
                folder = self.call([row(0, 'mic', 1, 2.3), row(1, 'system', 1.2, 2, SYSTEM[:2])], mic=MIC[:3], system=SYSTEM[:2],
                                   name=f'20200101-120000-00000000{2 + (command == "find_text")}')
                service, jobs = self.start()
                for _ in range(2):
                    self.hear(service, jobs, folder, command, ears=Ears(deaf=['это', 'я']))
                    self.assertEqual([(track, text) for track, _, _, text in self.missed(folder)], [('mic', 'привет')])
                    self.assertWaits(folder)
                self.hear(service, jobs, folder, 'recognize_again')
                self.assertEqual((self.missed(folder), self.events.state['sound_waiting']), ([], None))
                self.bin.clear()

    def words(self, folder):
        """As they are read, the microphone first: the order is never put right here."""
        rows = self.rows(folder)
        return [(word['text'], round(word['start'], 1)) for track in ('mic', 'system') for x in rows if x['track'] == track for word in x['words']]

    def test_the_rest_of_a_phrase_is_heard_by_the_same_command(self):
        folder = self.call([row(0, 'mic', 1, 2.3)], mic=MIC[:3], system=[])
        fill_gaps(folder, {}, models=models(Ears(deaf=['это', 'я'])))
        self.assertEqual((self.words(folder), len(self.missed(folder))), ([('привет', 1)], 1))
        fill_gaps(folder, {}, models=models())
        self.assertEqual((self.words(folder), self.missed(folder)), (MIC[:3], []))

    def test_the_rest_is_heard_after_either_command(self):
        for command in ('find_text', 'recognize_again'):
            with self.subTest(command=command):
                folder = self.call([row(0, 'mic', 1, 2.3)], mic=MIC[:3], system=[], name=f'20200101-120000-00000000{2 + (command == "find_text")}')
                service, jobs = self.start()
                self.hear(service, jobs, folder, command, ears=Ears(deaf=['это', 'я']))
                self.assertEqual((self.words(folder), len(self.missed(folder))), ([('привет', 1)], 1))
                self.assertWaits(folder)
                self.hear(service, jobs, folder, 'find_text')
                self.assertEqual((self.words(folder), self.missed(folder)), (MIC[:3], []))
                self.assertIsNone(self.events.state['sound_waiting'])
                self.assertEqual([name for _, name in self.bin], ['mic.wav', 'system.wav'])
                self.bin.clear()

    def test_the_rest_is_found_piece_by_piece_and_nothing_known_changes(self):
        """Through the service: a correction and a link stay with their word, the sound stays until all is heard."""
        folder = self.call([row(0, 'mic', 1, 2.3), row(1, 'system', 1.2, 2, SYSTEM[:2])], mic=MIC[:3], system=SYSTEM[:2])
        service, jobs = self.start()
        self.hear(service, jobs, folder, 'find_text', ears=Ears(deaf=['привет', 'это']))  # The last word first.
        self.assertEqual(self.words(folder), [MIC[2], *SYSTEM[:2]])
        rows = self.rows(folder)
        mine = next(x for x in rows if x['utterance_id'] == 0)
        mine['words'][0]['fixed'] = 'Яков'
        write_transcript(folder, rows)
        WholeTests.minutes(self, folder, 0, 1)
        known = mine['words'][0]
        for deaf, heard in ((['привет', 'это'], MIC[2:3]), (['это'], [MIC[0], MIC[2]]), (['это'], [MIC[0], MIC[2]]), ([], MIC[:3])):
            self.assertWaits(folder)
            self.hear(service, jobs, folder, 'find_text', ears=Ears(deaf=deaf))
            self.assertEqual(self.words(folder), [*heard, *SYSTEM[:2]])
            words = next(x for x in self.rows(folder) if x['utterance_id'] == 0)['words']
            self.assertIn(known, words)
            refs = [item['ref'] for item in json.loads((folder / 'minutes.json').read_text('utf-8'))['source']['items']]
            self.assertEqual(refs, [[0, words.index(known)], [1, 0]])
        self.assertEqual(self.missed(folder), [])
        self.assertIsNone(self.events.state['sound_waiting'])
        self.assertEqual([name for _, name in self.bin], ['mic.wav', 'system.wav'])

    def test_sound_between_two_words_is_not_written_off(self):
        """A quarter of a second with no silence around it: the edges of both words may not take it for themselves."""
        for command in ('find_text', 'recognize_again'):
            with self.subTest(command=command):
                folder = self.call([row(0, 'mic', 1, 1.85), row(1, 'system', 1.2, 2, SYSTEM[:2])], system=SYSTEM[:2],
                                   name=f'20200101-120000-00000000{2 + (command == "find_text")}')
                pcm = np.zeros(60 * RATE, dtype='<i2')
                for level, first, last in ((100, 1, 1.3), (200, 1.3, 1.55), (300, 1.55, 1.85)):
                    pcm[round(first * RATE):round(last * RATE)] = level
                self.track(folder, 'mic', pcm)
                service, jobs = self.start()
                for _ in range(2):
                    self.hear(service, jobs, folder, command, ears=Ears(deaf=['это']))
                    self.assertEqual([x['text'] for x in self.rows(folder) if x['track'] == 'mic'], ['привет я'])
                    self.assertEqual(len(self.missed(folder)), 1)
                    self.assertWaits(folder)
                self.hear(service, jobs, folder, 'find_text')
                self.assertEqual([x['text'] for x in self.rows(folder) if x['track'] == 'mic'], ['привет это я'])
                self.assertEqual(self.missed(folder), [])
                self.assertEqual([name for _, name in self.bin], ['mic.wav', 'system.wav'])
                self.bin.clear()

    def test_a_word_is_put_where_it_was_said(self):
        """In the text, in the window, in every export; corrections and links of both neighbours stay with their words."""
        for lane, other in (('mic', 'system'), ('system', 'mic')):
            for command in ('find_text', 'recognize_again'):
                with self.subTest(lane=lane, command=command):
                    for old in self.root.iterdir():
                        drop_sound(old, self.remove)
                    self.bin.clear()
                    folder = self.call([row(0, lane, 1, 2.3), row(1, other, 1.2, 2, SYSTEM[:2])], name=f'2020010{1 + (lane == "mic")}-12000{int(command == "find_text")}-000000001',
                                       **{lane: MIC[:3], other: SYSTEM[:2]})
                    service, jobs = self.start()
                    self.hear(service, jobs, folder, command, ears=Ears(deaf=['это']))
                    rows = self.rows(folder)
                    mine = next(x for x in rows if x['track'] == lane)
                    key, theirs = mine['utterance_id'], next(x['utterance_id'] for x in rows if x['track'] == other)
                    self.assertEqual([(word['text'], round(word['start'], 1)) for word in mine['words']], [MIC[0], MIC[2]])
                    mine['words'][1]['fixed'] = 'Яков'
                    write_transcript(folder, rows)
                    before = [dict(word) for word in mine['words']]
                    item = dict(kind='decision', text='Решили', heard='Решили', due=None, edited=[], deleted=False)
                    items = [dict(item, id='D1', ref=[key, 0], owner=dict(ref=[key, 1]), answer=dict(text='да', ref=[key, 1]), cancelled=dict(ref=[theirs, 1])),
                             dict(item, id='D2', ref=[key, 1], owner=dict(ref=[theirs, 0]), answer=dict(text='да', ref=[key, 0]), cancelled=dict(ref=[key, 1]))]
                    (folder / 'minutes.json').write_text(json.dumps(dict(version=1, complete=True, items=[], source=dict(
                        items=items, counts=dict(topic=0, point=0, question=0, decision=2, action=0)))), 'utf-8')

                    def refs():
                        found = json.loads((folder / 'minutes.json').read_text('utf-8'))['source']['items']
                        return [[x['ref'], *(x[name]['ref'] for name in ('owner', 'answer', 'cancelled'))] for x in found]
                    was = refs()
                    service.open_call(folder.name)
                    self.assertEqual(self.run_job(service, jobs, folder, 'find_text')['state'], 'done')

                    after = next(x for x in self.rows(folder) if x['utterance_id'] == key)
                    self.assertEqual([word['text'] for word in after['words']], ['привет', 'это', 'я'])
                    self.assertEqual([after['words'][0], after['words'][2]], before)
                    self.assertEqual(after['text'], 'привет это я')
                    self.assertEqual(self.missed(folder), [])
                    move = lambda ref: [key, 2] if ref == [key, 1] else ref
                    self.assertEqual(refs(), [[move(ref) for ref in item] for item in was])
                    # In the window, also after the text has been saved by it once more.
                    for text in ('Ладно', 'Хорошо'):
                        self.assertEqual([part['text'] for part in service.utterances[key]['parts']], ['привет это Яков'])
                        shown = service.state['session']['minutes_items']
                        self.assertEqual([x['utterance'] for x in shown], [key, key])
                        self.assertTrue(service.command('fix_text', dict(utterance=theirs, offset=0, text=text)))
                    for kind in ('md', 'srt', 'vtt'):
                        self.assertIn('привет это Яков', service.export_text(folder.name, kind)['text'])
                    self.assertIn('привет это Яков', (folder / 'session.txt').read_text('utf-8'))
                    self.assertEqual(refs(), [[move(ref) for ref in item] for item in was])

    def test_a_word_put_in_and_the_minutes_change_together_or_not_at_all(self):
        folder = self.call([row(0, 'mic', 1, 2.3)], mic=MIC[:3], system=[])
        service, jobs = self.start()
        self.hear(service, jobs, folder, 'find_text', ears=Ears(deaf=['привет']))
        WholeTests.minutes(self, folder, 0)
        names = ('session.json', 'minutes.json')
        before = [(folder / name).read_bytes() for name in names]
        with patch('service.Keeper.save', side_effect=OSError):
            self.assertEqual(self.run_job(service, jobs, folder, 'find_text')['state'], 'failed')
        self.assertEqual([(folder / name).read_bytes() for name in names], before)
        service.tidy()
        self.assertWaits(folder)

    def test_a_word_put_in_before_what_another_person_said(self):
        """One phrase of two people: the link to the second of them follows their words."""
        first = row(0, 'system', 1, 1.8, [('привет', 1)], incomplete=True, speaker='Вера', speaker_id=1)
        folder = self.call([first, row(0, 'system', 2, 2.3, [('я', 2)], speaker='Глеб', speaker_id=2)], mic=[], system=MIC[:3])
        WholeTests.minutes(self, folder, 0)
        path = folder / 'minutes.json'
        data = json.loads(path.read_text('utf-8'))
        data['source']['items'][0].update(ref=[0, 1], owner=dict(ref=[0, 1]))
        path.write_text(json.dumps(data), 'utf-8')
        service, jobs = self.start()
        service.open_call(folder.name)
        self.hear(service, jobs, folder, 'find_text')
        self.assertEqual([(x['speaker'], x['text']) for x in self.rows(folder)], [('Вера', 'привет это'), ('Глеб', 'я')])
        item = service.state['session']['minutes_items'][0]
        self.assertEqual((item['offset'], item['label'], item['owner']['label']), (2, 'Глеб', 'Глеб'))

    def test_a_text_changed_meanwhile_is_not_overwritten(self):
        folder = self.call([row(0, 'mic', 1, 2.3)], mic=MIC[:3], system=[])
        service, jobs = self.start()
        self.assertTrue(service.command('find_text', dict(call=folder.name)))
        self.process.poll.return_value = None
        jobs.tick()
        code = self.work(folder, 'find_text')[0]
        write_transcript(folder, [{**self.rows(folder)[0], 'fixed': 'Вписано'}])
        before = (folder / 'session.json').read_bytes()
        self.process.poll.return_value = code
        jobs.tick()
        self.assertEqual((self.last(folder)['state'], (folder / 'session.json').read_bytes()), ('failed', before))

    def test_links_still_return_exactly_after_a_word_was_put_in(self):
        folder = self.call([row(0, 'mic', 1, 2.3, [('привет', 1), ('я', 2)], incomplete=True), row(1, 'mic', 29, 51)], system=[])
        service, jobs = self.start()
        WholeTests.minutes(self, folder, 0, 1)
        path = folder / 'minutes.json'
        data = json.loads(path.read_text('utf-8'))
        data['source']['items'][0]['ref'] = [0, 1]
        path.write_text(json.dumps(data), 'utf-8')
        refs = lambda: [x['ref'] for x in json.loads(path.read_text('utf-8'))['source']['items']]
        self.hear(service, jobs, folder, 'recognize_again', ears=Ears(deaf=['привет', 'пока', 'хорошо']))
        self.assertEqual(refs()[0], [0, 0])
        self.hear(service, jobs, folder, 'find_text')
        self.assertEqual(refs()[0], [0, 1])
        self.assertTrue(service.command('restore_text', dict(call=folder.name)))
        self.assertEqual(refs(), [[0, 1], [1, 0]])

    def test_the_rest_beside_a_phrase_is_not_forgotten(self):
        """Inside a long place the detector may miss a word just after a phrase, outside of its edges."""
        said = [('договорились', 25), ('завтра', 25.5), ('пять', 26.5), ('добрый', 27.3)]
        for command in ('find_text', 'recognize_again'):
            with self.subTest(command=command):
                folder = self.call([row(0, 'mic', 1, 2.3, MIC[:3]), row(1, 'system', 20, 60, speech_end=60)], mic=MIC[:3], system=said,
                                   name=f'20200101-120000-00000000{2 + (command == "find_text")}')
                service, jobs = self.start()
                for _ in range(2):
                    self.hear(service, jobs, folder, command, ['пять'],
                              Ears(deaf=['пять']))
                    self.assertEqual(len(self.missed(folder)), 1)
                    self.assertWaits(folder)
                self.hear(service, jobs, folder, 'find_text')
                self.assertEqual((self.words(folder), self.missed(folder)), ([*MIC[:3], *said], []))
                self.bin.clear()

    def test_a_phrase_the_call_has_left_incomplete(self):
        folder = self.call([row(0, 'mic', 1, 2.3, MIC[:1], incomplete=True, failed_chunks=1, speech_end=2.3)], mic=MIC[:3], system=[])
        fill_gaps(folder, {}, models=models())
        self.assertEqual((self.words(folder), self.missed(folder)), (MIC[:3], []))
        # All its sound has words, so nobody knows what was missed there: that is not for this command to decide.
        folder = self.call([row(0, 'mic', 1, 2.3, MIC[:3], incomplete=True)], mic=MIC[:3], system=[], name='20200101-120000-000000002')
        before = (folder / 'session.json').read_bytes()
        fill_gaps(folder, {}, models=models())
        self.assertEqual((folder / 'session.json').read_bytes(), before)

    def test_noise_is_not_taken_for_silence(self):
        """Nobody can tell a whisper from noise here, so the place stays marked and no words are invented."""
        for command in ('find_text', 'recognize_again'):
            with self.subTest(command=command):
                folder = self.lost_call(name=f'20200101-120000-00000000{2 + (command == "find_text")}')
                pcm = sound(60, SYSTEM)
                pcm[pcm == 0] = 3
                self.track(folder, 'system', pcm)
                service, jobs = self.start()
                notice = Speech.probabilities
                ears = Ears()
                ears.decode = lambda samples, origin, heard=ears.decode: heard(np.where(samples == 3, 0, samples), origin)
                with patch.object(Speech, 'probabilities', lambda speech, samples: notice(speech, np.where(samples == 3, 0, samples))):
                    self.hear(service, jobs, folder, command, ears=ears)
                marks = [x for x in self.missed(folder) if not x[3]]
                self.assertEqual([(round(a), round(b)) for _, a, b, _ in marks], [(20, 25), (26, 45), (45, 60)])
                self.assertEqual({word['text'] for x in self.rows(folder) for word in x['words']}, {word for word, _ in MIC + SYSTEM}
                                 - ({'пока'} if command == 'find_text' else set()))
                self.assertWaits(folder)

    def test_sound_the_disk_did_not_take_is_not_silence(self):
        folder = self.lost_call(audio_gaps=dict(system=dict(disk_ranges_s=[[50, 55]])), system=SYSTEM)
        service, jobs = self.start()
        for command in ('find_text', 'recognize_again'):
            self.hear(service, jobs, folder, command)
            self.assertEqual(self.missed(folder), [('system', 50, 55, '')])
            self.assertWaits(folder)

    def test_a_call_without_text_and_a_torn_one_are_not_whole_by_one_word(self):
        bare = self.call(None, name='20200101-120000-000000002')
        torn = self.call([row(0, 'mic', 1, 2.3, MIC[:3])], name='20200101-120000-000000003')
        store_json(torn / 'recovery.json', dict(version=1, journals={'transcript-torn-1.jsonl': [2.3]}, text_until_s=2.3, sound_s=60))
        for folder in (bare, torn):
            service, jobs = self.start()
            self.hear(service, jobs, folder, 'recognize_again', ['пять'])
            self.assertEqual(self.missed(folder), [('system', 45, 45.3, '')])
            self.assertIsNotNone(sound_question(folder))
            self.assertEqual(self.bin, [])

    def test_the_term_of_a_call_without_known_gaps_is_as_before(self):
        folder = self.call([row(0, 'mic', 1, 2.3, MIC[:3]), row(1, 'system', 1.2, 2, SYSTEM[:2])])
        service, jobs = self.start()
        self.hear(service, jobs, folder, 'recognize_again', ['пять'])
        self.assertEqual((self.missed(folder), self.events.state['sound_waiting']), ([], None))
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
