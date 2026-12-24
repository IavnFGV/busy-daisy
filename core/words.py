"""What the core says to a person: phrases by their keys, from texts/ru.json and texts/en.json.

The window starts the core with its own language. What is kept in the files of a call, such as 'Собеседник 2',
stays Russian for every language: the window shows it in its own words.
"""

from functools import cache
import json
import os
from pathlib import Path

TEXTS = Path(__file__).parent / 'texts'  # The current folder may be any.

language = 'en' if os.environ.get('HANDY_STENO_LANG') == 'en' else 'ru'


@cache
def phrases(language):
    return json.loads((TEXTS / f'{language}.json').read_text(encoding='utf-8'))


def say(key, /, **values):
    """A forgotten key is seen as it is, but the program goes on."""
    text = phrases(language).get(key, key)
    return text.format(**values) if values else text


phrases(language)  # A broken copy must fail at the start, not in the middle of a call.
