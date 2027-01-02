import copy
import unittest

import words
from corrections import applied
from diarization import default_speaker
from export import LINE, export, pieces
from service import wire_part
from test_corrections import row


class IncompleteExport(unittest.TestCase):
    def setUp(self):
        self.addCleanup(words.choose, words.language)
        words.choose('ru')

    def test_partial_and_unheard_follow_the_window(self):
        for lang, partial, unheard in [('ru', '[часть не распознана]', '[не распознано]'),
                                       ('en', '[part not recognized]', '[not recognized]')]:
            words.choose(lang)
            for flag in ('incomplete', 'failed_chunks', 'empty_chunks'):
                part = {**default_speaker(row('hello world')), 'failed_chunks': 0, 'empty_chunks': 0, flag: 1}
                for item in (part, applied([part], {1: 'there'})[0], dict(part, text='', words=[]),
                             dict(part, text='', words=[], fixed='by hand'), dict(part, **{flag: 0})):
                    window = wire_part(item)
                    for kind in ('srt', 'vtt', 'md'):
                        with self.subTest(lang=lang, flag=flag, kind=kind, text=window['text']):
                            result = export([item], kind, '')
                            self.assertIn(window['text'] or unheard, result)
                            self.assertEqual(result.count(partial), int(window['incomplete'] and bool(window['text'])))
                            self.assertEqual(result.count(unheard), int(not window['text']))

    def test_a_long_place_without_text_says_where_it_ends(self):
        for lang, text in ('ru', '[не распознано до 50:05]'), ('en', '[not recognized until 50:05]'):
            words.choose(lang)
            gap = dict(row('', 5.0), words=[], text='', end=3005.0, incomplete=True)
            self.assertIn(f'*{text}*', export([gap], 'md', ''))
            self.assertIn(f'00:00:05,000 --> 00:00:11,000\n{text}\n', export([gap], 'srt', ''))
            self.assertIn('by hand', export([dict(gap, fixed='by hand')], 'md', ''))
            for end in (19.9, None):
                self.assertNotIn(' 0:19', export([dict(gap, end=end)], 'md', ''))

    def test_marker_keeps_word_times_and_cue_boundaries(self):
        part = row(' '.join(f'word{i}' for i in range(50)), 1.25)
        marked = dict(part, incomplete=True)
        original = copy.deepcopy(marked)
        self.assertEqual(pieces(part), pieces(marked))
        for kind in ('srt', 'vtt'):
            with self.subTest(kind=kind):
                tail = row('end', 25, 'mic', 'Я')
                plain = export([part, tail], kind, '').splitlines()
                result = export([marked, tail], kind, '').splitlines()
                self.assertEqual([s for s in plain if '-->' in s], [s for s in result if '-->' in s])
                self.assertEqual(result.count('[часть не распознана]'), 1)
                result.remove('[часть не распознана]')
                self.assertEqual(result, plain)
                self.assertLessEqual(len('[часть не распознана]'), LINE)
        self.assertEqual(marked, original)
