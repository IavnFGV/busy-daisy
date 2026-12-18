import json
from pathlib import Path
from queue import Empty
import threading
import time
from types import SimpleNamespace
import unittest
from unittest.mock import patch
import weakref

import numpy as np

from audio import EMPTY_PCM, LABEL
from clustering import average_clusters
from diarization import Fragment, Observation, OnlineDiarization, Span, SpeakerTimeline, UNKNOWN, default_speaker
from diarization_models import DiarizationModels
from file_transcription import ahead, label
from segment import RATE, Word
from session import Session, load_utterances
from test_session import Signal, TestVAD, workspace_temp


class SyntheticDiarization:
    window = 10 * RATE
    frame_center = 80
    frame_step = 160

    def segment(self, pcm):
        samples = pcm[self.frame_center::self.frame_step]
        # Flip the model's local speaker slots between windows.
        activity = np.stack(((samples == 1) | (samples == 3), (samples == 2) | (samples == 3)), axis=1)
        if pcm.sum() % 3:
            activity = activity[:, ::-1]
        return activity, np.ones(len(samples))

    def embed(self, pcm):
        assert not np.any(pcm == 3)
        voice = np.bincount(pcm, minlength=3)[1:].argmax()
        return np.eye(2)[voice]


def timeline_for(clips):
    classifier = OnlineDiarization(SyntheticDiarization())
    timeline = SpeakerTimeline()
    pcm = np.concatenate([np.full(round(seconds * RATE), voice, dtype=np.int16) for seconds, voice in clips])
    for i in range(0, len(pcm), RATE // 5):
        for _, spans in classifier.push(pcm[i:i+RATE//5]):
            if classifier.revision_due:
                timeline.replace(classifier.recluster())
            else:
                timeline.extend(spans)
    for _, spans in classifier.push(EMPTY_PCM, final=True):
        timeline.extend(spans)
    timeline.replace(classifier.recluster())
    return timeline


def row(words):
    return dict(track='system', start=words[0]['start'], end=words[-1]['end'], speech_start=0,
                speech_end=4, text=' '.join(word['text'] for word in words), words=words)


class ClusteringTests(unittest.TestCase):
    def test_groups_match_scipy(self):
        from scipy.cluster.hierarchy import fcluster, linkage

        random = np.random.default_rng(7)
        for count, voices, noise in ((2, 1, 0.2), (3, 2, 0.9), (60, 4, 0.8), (400, 9, 1.1), (400, 5, 1.6)):
            centers = random.normal(size=(voices, 32))
            vectors = centers[random.integers(voices, size=count)] + noise * random.normal(size=(count, 32))
            for limit in (0.2, 0.45, 0.61, 0.9):
                expected = fcluster(linkage(vectors, 'average', metric='cosine'), limit, 'distance')
                found = average_clusters(vectors, limit)
                pairs = set(zip(expected.tolist(), found.tolist()))
                self.assertEqual(len(pairs), len(set(expected.tolist())))
                self.assertEqual(len(pairs), len(set(found.tolist())))

    def test_equal_voices_end_in_one_group(self):
        self.assertEqual(set(average_clusters(np.ones((50, 8)), 0.5)), {1})


class DiarizationTests(unittest.TestCase):
    def test_change_without_pause_and_words_owned_by_start(self):
        timeline = timeline_for([(3, 1), (3, 2)])
        words = [dict(text='первое', start=1.5, end=3.5), dict(text='да', start=2.99, end=None),
                 dict(text='да', start=3.0, end=3.0), dict(text='последнее', start=4.0, end=4.1)]
        parts = timeline.partition(row(words))
        self.assertEqual([p['speaker_id'] for p in parts], [1, 2])
        self.assertEqual([p['words'] for p in parts], [words[:2], words[2:]])
        self.assertIsNone(parts[0]['end'])
        self.assertTrue(all(saved is original for saved, original in zip(
            [word for part in parts for word in part['words']], words)))

    def test_one_speaker_and_returns_after_minutes(self):
        timeline = timeline_for([(3, 1), (145, 0), (3, 1), (3, 2), (125, 0), (3, 1)])
        self.assertEqual([timeline.at(x * RATE).speaker for x in (1, 149, 152, 280)], [1, 1, 2, 1])
        single = timeline_for([(3, 1), (2, 0), (4, 1)])
        self.assertEqual({s.speaker for s in single.spans}, {1})

    def test_short_turn_and_overlap(self):
        timeline = timeline_for([(0.25, 2), (1, 0), (3.25, 1), (1, 3), (3, 2)])
        short = timeline.at(round(0.13 * RATE))
        self.assertEqual(timeline.label(short.speaker), UNKNOWN)
        self.assertFalse(short.overlap)
        overlap = timeline.at(5 * RATE)
        self.assertTrue(overlap.overlap)
        self.assertIsNone(overlap.speaker)
        neighbors = timeline_for([(3, 1), (0.25, 0), (0.3, 1)])
        hint = neighbors.at(round(3.35 * RATE))
        self.assertEqual(hint.speaker, 1)
        self.assertTrue(hint.weak)
        self.assertEqual(hint.reason, 'short')

    def test_accumulation_and_retroactive_number(self):
        classifier = OnlineDiarization(SyntheticDiarization())
        block = np.ones(2 * RATE, dtype=np.int16)
        first = list(classifier.push(np.tile(block, 2)))[0][1]
        self.assertTrue(first)
        self.assertTrue(all(span.speaker is None for span in first))
        self.assertEqual({span.speaker for span in classifier.recluster()}, {None})
        list(classifier.push(block))
        revised = classifier.recluster()
        self.assertEqual(revised[0].start, first[0].start)
        self.assertEqual({span.speaker for span in revised}, {1})

    def test_speaker_feed_keeps_the_entire_backlog(self):
        with workspace_temp() as folder, patch.object(Session, 'run'):
            session = Session({'recordings': folder}, {}, diar_factory=SyntheticDiarization)
            session.worker.join()
            blocks = [np.full(RATE // 5, i, dtype=np.int16) for i in range(120)]
            for block in blocks:
                session.feed_diarization(block)
            session.feed_diarization(None)
            for block in blocks:
                self.assertIs(session.diar_audio.get_nowait(), block)
            self.assertIsNone(session.diar_audio.get_nowait())

    def test_recluster_merges_duplicates_and_does_not_recycle_numbers(self):
        classifier = OnlineDiarization(SyntheticDiarization(), cluster_similarity=0.65)

        def add(*vectors):
            classifier.observations.extend(Observation(np.array(v), RATE) for v in vectors)

        add(*([(1., 0., 0.)] * 4), *([(0.5, 0.8660254, 0.)] * 3), *([(0., 0., 1.)] * 3))
        classifier.recluster()
        self.assertEqual(classifier.members, [1] * 4 + [2] * 3 + [3] * 3)
        add(*([(0.8660254, 0.5, 0.)] * 9))
        classifier.recluster()
        self.assertEqual(classifier.members[:10], [1] * 7 + [3] * 3)
        add(*([(-1., 0., 0.)] * 3))
        classifier.recluster()
        self.assertEqual(classifier.members[-3:], [4, 4, 4])

    def test_final_recluster_in_background_and_voiceprints_never_saved(self):
        entered, release = threading.Event(), threading.Event()
        vectors = []

        class Models(SyntheticDiarization):
            def embed(self, pcm):
                vector = np.array([0.123456789, 0.987654321])
                vectors.append(weakref.ref(vector))
                return vector

        class Engine(OnlineDiarization):
            def recluster(self, preferred=()):
                entered.set()
                if not release.wait(5):
                    raise TimeoutError
                return super().recluster(preferred)

        class ASR:
            def decode(self, pcm, origin):
                return [Word('Проверка', origin, None)]

        with workspace_temp() as folder:
            session = Session({'recordings': Path(folder)},
                              {'system': lambda _: Signal(1), 'mic': lambda _: Signal(0)},
                              duration=3 * RATE, models=(TestVAD(), ASR()),
                              diar_factory=lambda: Engine(Models()),
                              reference=folder / 'missing-reference.json')
            try:
                self.assertTrue(entered.wait(5))
                self.assertEqual(session.diar_state, 'refining')
                kinds = []
                while 'final' not in kinds:
                    kind, _ = session.events.get(timeout=2)
                    kinds.append(kind)
                self.assertTrue(session.worker.is_alive())
                self.assertTrue(vectors)
            finally:
                release.set()
                session.worker.join(5)
            self.assertFalse(session.worker.is_alive())
            self.assertEqual(session.diar_errors, 0)
            self.assertTrue(all(ref() is None for ref in vectors))
            self.assertEqual({path.name for path in session.folder.iterdir()},
                             {'system.wav', 'mic.wav', 'session.json', 'session.txt', 'metrics.json',
                              'diarization-timing.json', '.transcript.lock', 'recording.json'})
            info = json.loads((session.folder / 'recording.json').read_text(encoding='utf-8'))
            self.assertEqual(set(info), {'title', 'kind', 'marked', 'length_s'})
            self.assertEqual(info['length_s'], session.clock.target()[0] / RATE)
            for path in session.folder.iterdir():
                data = path.read_bytes()
                self.assertNotIn(b'0.123456789', data)
                self.assertNotIn(b'0.987654321', data)
                self.assertNotIn(np.array([0.123456789, 0.987654321]).tobytes(), data)
                if path.suffix == '.json':
                    self.assertNotIn(b'embedding', data.lower())
                    pending = [json.loads(data)]
                    while pending:
                        value = pending.pop()
                        if isinstance(value, dict):
                            pending.extend(value.values())
                        elif isinstance(value, list):
                            self.assertFalse(value and all(isinstance(item, (int, float)) for item in value))
                            pending.extend(value)

    def test_manual_name_and_merges(self):
        timeline = SpeakerTimeline()
        timeline.extend([Span(0, RATE, 1, 0.9), Span(RATE, 2 * RATE, 2, 0.8), Span(2 * RATE, 3 * RATE, 3, 0.8)])
        timeline.rename(2, 'Имя')
        self.assertFalse(timeline.merge(2, 1, manual=False))
        self.assertFalse(timeline.merge(3, 2, manual=False))
        self.assertTrue(timeline.merge(2, 1))
        self.assertFalse(timeline.merge(3, 1, manual=False))
        self.assertEqual(timeline.resolve(2), 1)
        parts = timeline.partition(row([dict(text='да', start=0.1, end=0.2),
                                        dict(text='да', start=1.1, end=1.2)]))
        self.assertEqual(len(parts), 1)
        self.assertEqual(parts[0]['speaker'], 'Имя')
        self.assertTrue(parts[0]['speaker_manual'])

    def speaker_session(self, spans):
        folder = self.enterContext(workspace_temp())
        with patch.object(Session, 'run_recording'):
            session = Session({'recordings': folder}, {}, diar_factory=SyntheticDiarization)
            session.worker.join()
        words = [dict(text=word, start=start, end=start + 0.1)
                 for word, start in zip(('раз', 'два', 'три', 'четыре'), (0.1, 0.4, 1.1, 1.4))]
        utterance = dict(row(words), utterance_id=0)
        session.results.append(utterance)
        session.labels[0] = [default_speaker(utterance, pending=True)]
        session.apply_revision(spans)
        return session

    def test_assign_displayed_part_after_automatic_merge(self):
        for selected in (0, 1):
            with self.subTest(selected=selected):
                session = self.speaker_session([Span(0, RATE, 1), Span(RATE, 4 * RATE, 2)])
                kind, (_, displayed) = session.events.get_nowait()
                self.assertEqual(kind, 'speaker_update')
                part = displayed[selected]
                session.apply_revision([Span(0, 4 * RATE, 1)])
                self.assertEqual(len(session.speaker_parts(0)), 1)

                self.assertTrue(session.edit_speaker(anchor=(0, part['word_offset']), new=True))
                manual, = [p for p in session.speaker_parts(0) if p['speaker_manual']]
                self.assertEqual(manual['words'], part['words'])
                self.assertTrue(session.undo_speaker())
                self.assertEqual(len(session.speaker_parts(0)), 1)

    def test_named_part_stays_together_through_split_and_undo(self):
        session = self.speaker_session([Span(0, 4 * RATE, 1)])
        automatic = session.speaker_parts(0)
        self.assertTrue(session.edit_speaker(1, name='Имя'))
        split = [Span(0, RATE, 1), Span(RATE, 4 * RATE, 2)]
        session.apply_revision(split)

        named = session.speaker_parts(0)
        self.assertEqual(list(session.speakers()[0]), [1])
        self.assertTrue(session.undo_speaker())
        self.assertEqual(session.speaker_parts(0), automatic)
        self.assertEqual(len(named), 1)
        part, = named
        self.assertEqual(part['words'], session.results[0]['words'])
        self.assertEqual(part['speaker'], 'Имя')

    def test_rename_protects_already_labeled_sound_when_asr_finishes_late(self):
        session = self.speaker_session([Span(0, 4 * RATE, 1)])
        row = dict(session.results.pop(), utterance_id=1)
        session.labels.clear()
        self.assertTrue(session.edit_speaker(1, name='Имя'))
        session.apply_revision([Span(0, RATE, 1), Span(RATE, 4 * RATE, 2)])
        session.results.append(row)
        session.labels[1] = [default_speaker(row, pending=True)]
        session.revise(row)
        part, = session.speaker_parts(1)
        self.assertEqual(part['speaker'], 'Имя')
        self.assertEqual(part['words'], row['words'])
        self.assertTrue(session.undo_speaker())
        self.assertEqual([part['speaker_id'] for part in session.speaker_parts(1)], [1, 2])

    def test_undo_while_diarization_was_pending_keeps_the_automatic_result(self):
        session = self.speaker_session([])
        row = session.results[0]
        row['delay_s'] = 0
        session.labels[0] = [default_speaker(row, pending=True)]
        session.pending_labels[0] = row
        self.assertTrue(session.edit_speaker(anchor=(0, 0), new=True))
        session.apply_revision([Span(0, 4 * RATE, 1)], final=True)
        self.assertTrue(session.undo_speaker())
        part, = session.speaker_parts(0)
        self.assertEqual(part['speaker_id'], 1)
        self.assertFalse(part['speaker_pending'])

    def test_hung_diarization_does_not_hold_saved_text(self):
        entered, release = threading.Event(), threading.Event()

        def engine():
            entered.set()
            release.wait(5)
            return OnlineDiarization(SyntheticDiarization())

        with workspace_temp() as folder, patch('session.MODEL_LOAD_S', .15):
            model = SimpleNamespace(decode=lambda pcm, origin: [Word('текст', origin, None)])
            session = Session({'recordings': folder}, {'mic': lambda _: Signal(0), 'system': lambda _: Signal()},
                              duration=RATE // 4, models=(TestVAD(), model), diar_factory=engine)
            try:
                self.assertTrue(entered.wait(2))
                session.worker.join(3)
                self.assertFalse(session.worker.is_alive())
                self.assertEqual(session.diar_state, 'failed')
                self.assertIn('текст', (session.folder / 'session.txt').read_text(encoding='utf-8'))
                self.assertTrue(session.diar_audio.empty())
            finally:
                release.set()
                session.worker.join(6)

    def test_name_follows_the_voice_when_groups_merge(self):
        engine = OnlineDiarization(SyntheticDiarization(), cluster_similarity=0.65)
        engine.observations.extend(Observation(np.array(v), RATE) for v in [(1., 0.)] * 4 + [(0.5, 0.8660254)] * 3)
        engine.fragments = [Fragment(0, RATE, 0), Fragment(RATE, 4 * RATE, 4)]
        session = self.speaker_session(engine.recluster())
        self.assertTrue(session.edit_speaker(2, name='Имя'))
        engine.observations.extend(Observation(np.array([0.8660254, 0.5]), RATE) for _ in range(9))
        self.assertEqual({span.speaker for span in session.recluster(engine)}, {2})

    def test_final_arrives_before_diarization_and_survives_failure(self):
        class ASR:
            def decode(self, pcm, origin):
                return [Word('да', origin + 160, None)]

        with workspace_temp() as folder:
            for fail in (True, False):
                entered, release = threading.Event(), threading.Event()

                class Engine:
                    def push(self, pcm, final=False):
                        entered.set()
                        release.wait(5)
                        if fail:
                            raise ValueError('inference failed')
                        if final:
                            yield RATE, [Span(0, RATE, 1, 0.8)]

                session = Session({'recordings': Path(folder)},
                                  {'system': lambda _: Signal(1), 'mic': lambda _: Signal(1)},
                                  duration=RATE, models=(TestVAD(), ASR()), diar_factory=Engine)
                try:
                    self.assertTrue(entered.wait(2))
                    deadline = time.perf_counter() + 3
                    while time.perf_counter() < deadline:
                        try:
                            kind, item = session.events.get_nowait()
                        except Empty:
                            time.sleep(0.01)
                            continue
                        if kind == 'final' and item['track'] == 'system':
                            break
                    else:
                        self.fail('ASR did not publish final independently')
                    self.assertEqual(item['speaker'], LABEL['system'])
                    self.assertTrue(item['speaker_pending'])
                    journal = session.folder / 'transcript.jsonl'
                    self.assertIn('да', journal.read_text(encoding='utf-8'))
                    while not (session.folder / 'session.txt').is_file() and time.perf_counter() < deadline:
                        time.sleep(0.01)
                    self.assertIn('да', (session.folder / 'session.txt').read_text(encoding='utf-8'))
                    self.assertTrue(journal.exists())
                finally:
                    release.set()
                    session.worker.join(5)
                data = load_utterances(session.folder / 'session.json')
                system = next(r for r in data if r['track'] == 'system')
                mic = next(r for r in data if r['track'] == 'mic')
                self.assertEqual(system['words'], item['words'])
                self.assertEqual(system['speaker'], LABEL['system'] if fail else 'Собеседник 1')
                self.assertEqual(mic['speaker'], LABEL['mic'])
                self.assertEqual(session.diar_errors, int(fail))
                self.assertEqual(session.errors, 0)
                self.assertIsNone(session.online_spans)
                self.assertFalse(journal.exists())
                events = []
                while not session.events.empty():
                    events.append(session.events.get_nowait())
                self.assertEqual(events[-1][0], 'done')
                self.assertEqual(('speaker_error', 'Диаризация остановилась (ValueError)') in events, fail)

    def test_old_session(self):
        with workspace_temp() as folder:
            path = folder / 'legacy.json'
            path.write_text(json.dumps({'utterances': [row([dict(text='да', start=0, end=None)])]}),
                            encoding='utf-8')
            self.assertEqual(load_utterances(path)[0]['speaker'], LABEL['system'])


class AheadTests(unittest.TestCase):
    """Files prepare sound and windows on other threads. The result must not notice."""

    class Parallel(SyntheticDiarization):
        parallel = 2

        def segment(self, pcm):
            # The first window of every pair is ready last.
            time.sleep(0.01 * (pcm.sum() % 2))
            return super().segment(pcm)

    @staticmethod
    def label(models, blocks):
        engine = OnlineDiarization(models)
        words = [dict(text=str(i), start=i / 2, end=i / 2 + 0.4) for i in range(50)]
        return label([dict(row(words), speech_end=25)], blocks, engine)

    def blocks(self):
        pcm = np.concatenate([np.full(seconds * RATE + extra, voice, dtype=np.int16)
                              for seconds, extra, voice in ((5, 160, 1), (6, 480, 2), (2, 0, 3), (4, 320, 1), (8, 160, 2))])
        return [pcm[i:i + 7777] for i in range(0, len(pcm), 7777)]

    def test_windows_prepared_ahead_give_the_same_labels(self):
        expected = self.label(SyntheticDiarization(), self.blocks())
        self.assertGreater(len({part['speaker_id'] for part in expected}), 1)
        self.assertEqual(self.label(self.Parallel(), self.blocks()), expected)

    def test_a_failed_window_or_source_reaches_the_caller(self):
        class Broken(self.Parallel):
            def segment(self, pcm):
                raise ValueError('window')

        def source():
            yield self.blocks()[0]
            raise OSError('source')

        with self.assertRaisesRegex(ValueError, 'window'):
            self.label(Broken(), self.blocks())
        with self.assertRaisesRegex(OSError, 'source'):
            self.label(self.Parallel(), source())
        self.assertNotIn('file sound', [thread.name for thread in threading.enumerate()])

    def test_preparation_stops_when_the_reader_leaves(self):
        seen = []
        with self.assertRaises(KeyError), ahead((seen.append(i) or i for i in range(10_000)), size=2) as items:
            self.assertEqual([next(items), next(items)], [0, 1])
            raise KeyError
        self.assertLess(len(seen), 10)
        self.assertNotIn('file sound', [thread.name for thread in threading.enumerate()])

    def test_a_failing_card_gives_way_to_the_processor(self):
        calls = []

        def card(features):
            calls.append(features.shape)
            if len(calls) > 1:
                raise RuntimeError('device lost')
            return [np.array([[0, 2.0]])]

        models = DiarizationModels.__new__(DiarizationModels)
        models.full, models.fast, models.embedding = 48_000, card, lambda features: [np.array([[3.0, 0]])]
        voice = np.arange(48_000, dtype=np.int16)
        self.assertEqual(models.embed(voice[:32_000]).tolist(), [1, 0])  # Other lengths never go to the card.
        self.assertEqual(calls, [])
        self.assertEqual([models.embed(voice).tolist() for _ in range(3)], [[0, 1], [1, 0], [1, 0]])
        self.assertEqual(len(calls), 2)


if __name__ == '__main__':
    unittest.main()
