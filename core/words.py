"""What the core says to a person: phrases by their keys, from texts/ru.json and texts/en.json.

The window starts the core with its own language and may change it later. A phrase remembers its key, so what is still
in memory is told in the new language: `told` at the border does it. What is kept in the files of a call, such as 'Собеседник 2',
stays Russian for every language: the window shows it in its own words.
"""

from functools import cache
import json
import os
from pathlib import Path
import threading

TEXTS = Path(__file__).parent / 'texts'  # The current folder may be any.

LANGUAGES = ('ru', 'en')
language = 'en' if os.environ.get('HANDY_STENO_LANG') == 'en' else 'ru'
choosing = threading.Lock()


@cache
def phrases(language):
    return json.loads((TEXTS / f'{language}.json').read_text(encoding='utf-8'))


def choose(new):
    """For every thread at once, and for the processes started from now on. False when it is the same language."""
    global language
    if new not in LANGUAGES:
        raise ValueError(new)
    with choosing:
        if new == language:
            return False
        language = os.environ['HANDY_STENO_LANG'] = new
        return True


class Phrase(str):
    """An ordinary string in the language of its moment. Without a key `values` are the parts of a joined phrase."""

    key = None
    values = ()

    def __str__(self):
        return self  # str(error) must not lose the key.


def phrase(text, key, values):
    result = Phrase(text)
    result.key, result.values = key, values
    return result


def say(key, /, **values):
    """A forgotten key is seen as it is, but the program goes on."""
    text = phrases(language).get(key, key)
    return phrase(text.format(**values) if values else text, key, values)


def joined(*parts):
    return phrase(''.join(parts), None, parts)


def changed(value, change):
    """The same dictionaries and lists with every phrase changed."""
    if isinstance(value, Phrase):
        return change(value)
    if isinstance(value, dict):
        return {key: changed(item, change) for key, item in value.items()}
    if isinstance(value, (list, tuple)):
        return type(value)(changed(item, change) for item in value)
    return value


def told(value):
    """Ready to be sent: every phrase is in the language of now."""
    return changed(value, lambda old: say(old.key, **told(old.values)) if old.key else joined(*told(old.values)))


def has_phrase(value):
    if isinstance(value, dict):
        value = value.values()
    elif not isinstance(value, (list, tuple)):
        return isinstance(value, Phrase)
    return any(map(has_phrase, value))


# A child process sends the key, and its parent, who knows the language of now, tells the phrase.

def packed(value):
    return changed(value, lambda old: {'phrase': old.key, 'values': packed(old.values)})


def unpacked(value):
    if isinstance(value, list):
        return [unpacked(item) for item in value]
    if not isinstance(value, dict):
        return value
    if value.keys() == {'phrase', 'values'}:
        values = unpacked(value['values'])
        return say(value['phrase'], **values) if value['phrase'] else joined(*values)
    return {key: unpacked(item) for key, item in value.items()}


for each in LANGUAGES:
    phrases(each)  # A broken copy must fail at the start, not in the middle of a call.
