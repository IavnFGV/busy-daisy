import ast
import os
from pathlib import Path
import re
import subprocess
import sys
import unittest

HERE = Path(__file__).parent
RUSSIAN = re.compile('[А-Яа-яЁё]')


class WordsTests(unittest.TestCase):
    def test_every_text_has_both_languages(self):
        for path in HERE.glob('*.py'):
            if path.name.startswith('test'):
                continue
            for node in ast.walk(ast.parse(path.read_text(encoding='utf-8-sig'))):
                if isinstance(node, ast.Call) and getattr(node.func, 'id', '') == 'say':
                    self.assertEqual(2, len(node.args), path.name)
                    self.assertTrue(RUSSIAN.search(ast.unparse(node.args[0])), ast.unparse(node))
                    self.assertFalse(RUSSIAN.search(ast.unparse(node.args[1])), ast.unparse(node))

    def test_the_window_chooses_the_language(self):
        for language, words in (('en', 'Me Others'), ('ru', 'Я Собеседники'), ('', 'Я Собеседники')):
            told = subprocess.run([sys.executable, '-B', '-X', 'utf8', '-c', "from audio import shown; print(shown('mic'), shown('system'))"],
                                  cwd=HERE, env={**os.environ, 'HANDY_STENO_LANG': language}, capture_output=True, encoding='utf-8')
            self.assertEqual(words, told.stdout.strip(), told.stderr)


if __name__ == '__main__':
    unittest.main()
