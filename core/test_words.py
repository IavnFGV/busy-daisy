import ast
import json
import os
from pathlib import Path
import re
from string import Formatter
from copy import deepcopy
import subprocess
import sys
import tempfile
import unittest

import words

HERE = Path(__file__).parent
KEY = re.compile(r'core\.[a-z]+\.[a-z0-9-]+')


def places(text):
    return {name for _, name, _, _ in Formatter().parse(text) if name is not None}


def no_repeats(pairs):
    found = dict(pairs)
    if len(found) != len(pairs):
        raise ValueError('a key is written twice')
    return found


class WordsTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.ru, cls.en = (json.loads((HERE / 'texts' / f'{language}.json').read_text(encoding='utf-8'), object_pairs_hook=no_repeats)
                          for language in ('ru', 'en'))
        cls.code = {path.name: ast.parse(path.read_text(encoding='utf-8-sig'))
                    for path in HERE.glob('*.py') if not path.name.startswith('test')}

    def test_both_languages_have_the_same_keys_and_places(self):
        self.assertEqual(self.ru.keys(), self.en.keys())
        for key, text in self.ru.items():
            with self.subTest(key):
                self.assertRegex(key, KEY)
                self.assertTrue(text.strip() and self.en[key].strip())
                self.assertEqual(places(text), places(self.en[key]))
                self.assertNotRegex(self.en[key], '[А-Яа-яЁё]')

    def test_the_code_and_the_dictionaries_have_the_same_keys(self):
        used = {node.value for tree in self.code.values() for node in ast.walk(tree)
                if isinstance(node, ast.Constant) and isinstance(node.value, str) and KEY.fullmatch(node.value)}
        self.assertEqual(used, self.ru.keys())

    def test_every_call_has_a_key_and_all_its_values(self):
        for name, tree in self.code.items():
            if not any(isinstance(node, ast.ImportFrom) and node.module == 'words' for node in tree.body):
                continue  # Its `say` is another one.
            told = set()
            for node in ast.walk(tree):
                if not isinstance(node, ast.Call) or getattr(node.func, 'id', '') != 'say':
                    continue
                with self.subTest(f'{name}:{node.lineno}'):
                    self.assertEqual(1, len(node.args), 'one key, not a pair of phrases')
                    key = node.args[0]
                    for choice in (key.body, key.orelse) if isinstance(key, ast.IfExp) else (key,):
                        if isinstance(choice, ast.Constant):
                            told.add(choice)
                            self.assertIn(choice.value, self.ru)
                            self.assertEqual(places(self.ru[choice.value]), {value.arg for value in node.keywords})
                        else:
                            self.assertIsInstance(choice, ast.Name | ast.Subscript, 'a key from a table')
                            self.assertFalse(node.keywords)
            for node in ast.walk(tree):
                if isinstance(node, ast.Constant) and node not in told and node.value in self.ru:
                    self.assertFalse(places(self.ru[node.value]), f'{node.value} in a table needs values')

    def test_values_are_put_as_they_are(self):
        self.assertEqual(words.phrases('ru')['core.gap.seconds'].format(seconds=2.25), '2.2 с')
        self.assertIn('{who}', words.say('core.model.not-found', who='{who}'))
        self.assertEqual('core.no.such', words.say('core.no.such'))

    def test_a_kept_phrase_is_told_in_the_language_of_now(self):
        self.addCleanup(words.choose, words.language)
        words.choose('ru')
        why = words.say('core.track.device-lost', track=words.say('core.track.mic'), why=str(OSError(words.say('core.audio.not-chosen'))))
        kept = dict(notices=[deepcopy(why)], pair=(words.joined(why, ' (OSError)'), 'Собеседник 2'), seconds=2)
        russian = json.dumps(kept, ensure_ascii=False)
        self.assertTrue(words.has_phrase(kept))
        self.assertTrue(words.choose('en'))
        self.assertFalse(words.choose('en'))
        self.assertEqual('en', os.environ['HANDY_STENO_LANG'])
        expected = words.say('core.track.device-lost', track=words.say('core.track.mic'), why=words.say('core.audio.not-chosen'))
        self.assertNotRegex(expected, '[А-Яа-яЁё]')
        for now in (words.told(kept), words.unpacked(json.loads(json.dumps(words.packed(kept))))):
            self.assertEqual([expected], now['notices'])
            self.assertEqual([f'{expected} (OSError)', 'Собеседник 2'], list(now['pair']))
        self.assertEqual(russian, json.dumps(kept, ensure_ascii=False))  # What has been written does not change.
        with self.assertRaises(ValueError):
            words.choose('de')

    def test_the_window_chooses_the_language(self):
        code = f"import sys; sys.path.insert(0, {str(HERE)!r}); from audio import shown; print(shown('mic'), shown('system'))"
        for language, told in (('en', 'Me Others'), ('ru', 'Я Собеседники'), ('', 'Я Собеседники')):
            # From another folder: the dictionaries lie beside the core.
            result = subprocess.run([sys.executable, '-B', '-X', 'utf8', '-c', code], cwd=tempfile.gettempdir(),
                                    env={**os.environ, 'HANDY_STENO_LANG': language}, capture_output=True, encoding='utf-8')
            self.assertEqual(told, result.stdout.strip(), result.stderr)


if __name__ == '__main__':
    unittest.main()
