import json
import unittest

from corrections import applied, bare, corrections, is_fixed, shown_text, taken
from export import CUE, cues, export


def word(text, start, end=None):
    return dict(text=text, start=start, end=start + 0.3 if end is None else end)


def row(text, start=0.0, track='system', speaker='Анна', **more):
    words = [word(part, start + index * 0.4) for index, part in enumerate(text.split())]
    return {**dict(utterance_id=0, track=track, speaker=speaker, speaker_id=1, start=start, end=words[-1]['end'] if words else start + 1,
                   text=text, words=words, overlap=False), **more}


class Corrections(unittest.TestCase):
    def fixed(self, heard, wanted):
        part = row(heard)
        return applied([part], corrections(part['words'], wanted))[0]

    def test_any_wanted_text_is_shown_and_the_model_words_stay(self):
        for heard, wanted in [('мы едем в лес', 'мы едем в Псков'), ('раз два три', 'два три'), ('раз два три', 'раз три'),
                              ('раз два', 'ноль раз два'), ('раз два', 'раз и ещё два'), ('раз два', 'раз два три'),
                              ('а б в г', 'х у'), ('а б', 'х у з'), ('один', 'совсем другое дело')]:
            with self.subTest(heard=heard, wanted=wanted):
                part = self.fixed(heard, wanted)
                self.assertEqual(shown_text(part), wanted)
                self.assertTrue(is_fixed(part))
                self.assertEqual([item['text'] for item in part['words']], heard.split())
                self.assertEqual(bare(part), row(heard))

    def test_same_text_is_no_correction(self):
        self.assertEqual(corrections(row('раз два')['words'], 'раз два'), {})

    def test_corrections_follow_words_into_other_parts(self):
        fixes = corrections(row('раз два три четыре')['words'], 'раз 2 три 4')
        parts = applied([row('раз два'), row('три четыре', 0.8)], fixes)
        self.assertEqual([shown_text(part) for part in parts], ['раз 2', 'три 4'])
        self.assertEqual(taken(parts), fixes)

    def test_a_part_without_its_words_shows_what_was_heard(self):
        self.assertEqual(shown_text(applied([row('раз')], {0: ''})[0]), 'раз')

    def test_a_phrase_without_words_is_written_by_hand(self):
        part = applied([row('')], {0: 'сказано тихо'})[0]
        self.assertEqual((shown_text(part), taken([part])), ('сказано тихо', {0: 'сказано тихо'}))


class Export(unittest.TestCase):
    def test_subtitles_keep_every_word_and_the_order_of_time(self):
        long = ' '.join(f'слово{index}' for index in range(120))
        rows = [row(long), row('Да, верно.', 10, 'mic', 'Я')]
        lines = cues(rows)
        self.assertEqual(sorted(' '.join(cue['text'] for cue in lines).split()), sorted((long + ' Да, верно.').split()))
        self.assertTrue(all(len(cue['text']) <= CUE and 0 < cue['end'] - cue['start'] <= 6.5 for cue in lines))
        self.assertEqual([cue['start'] for cue in lines], sorted(cue['start'] for cue in lines))

    def test_srt(self):
        text = export([row('Добрый день.'), row('И вам.', 3661.5, 'mic', 'Я')], 'srt', 'Встреча')
        self.assertEqual(text, '1\n00:00:00,000 --> 00:00:01,000\nАнна: Добрый день.\n\n'
                               '2\n01:01:01,500 --> 01:01:02,500\nЯ: И вам.\n')

    def test_vtt_is_safe_for_markup(self):
        text = export([row('a < b & c'), row('да', 5, speaker='<Б>')], 'vtt', '')
        self.assertTrue(text.startswith('WEBVTT\n\n1\n00:00:00.000 --> '))
        self.assertIn('<v Анна>a &lt; b &amp; c', text)
        self.assertIn('<v Б>да', text)

    def test_one_speaker_is_not_named(self):
        self.assertNotIn('Анна', export([row('раз'), row('два', 5)], 'srt', ''))

    def test_markdown_joins_a_speaker_and_shows_gaps(self):
        text = export([row('раз'), row('', 5), row('два', 65, 'mic', 'Я')], 'md', 'Встреча')
        self.assertEqual(text, '# Встреча\n\n**Анна** · 0:00\n\nраз\n\n*[не распознано]*\n\n**Я** · 1:05\n\nдва\n')

    def test_a_correction_is_exported(self):
        part = applied([row('раз два')], {1: 'двадцать пять'})[0]
        for kind in ('srt', 'vtt', 'md'):
            self.assertIn('раз двадцать пять', export([json.loads(json.dumps(part))], kind, ''))


if __name__ == '__main__':
    unittest.main()
