"""Both languages of a text side by side, so that none is ever forgotten.

The window starts the core with its own language. What is kept in the files of a call, such as 'Собеседник 2',
stays Russian for every language: the window shows it in its own words.
"""

import os

RUSSIAN = os.environ.get('HANDY_STENO_LANG') != 'en'


def say(russian, english):
    return russian if RUSSIAN else english
