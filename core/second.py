"""A second model hears every finished phrase after the first one (#275).

Where the two heard different words, the word of the first model gets `other`: how many words the variant stands for and
its text. The words themselves stay, because the first model is right more often. Only a phrase in Ukrainian, which the first
model does not know, is taken from the second one whole.
"""

from difflib import SequenceMatcher
import logging
from queue import SimpleQueue
import re
import threading

import psutil

from segment import hear_holes, stitch

log = logging.getLogger(__name__)
FREE_BYTES = 2_500_000_000  # Without so much free memory the second model is not started.
LONGEST = 4  # Words in one variant. Where more differ, it is another phrase, not another word.


def second_settings(settings):
    """How to load the model that checks, or nothing when there is none or the memory is short."""
    if settings.get('second_model') and psutil.virtual_memory().available >= FREE_BYTES:
        return {**settings, 'speech_model': settings['second_model']}


def bare(text):
    return re.sub(r'[\W_]', '', text.casefold().replace('ё', 'е'))


def alike(a, b):
    """One word heard in two ways: warning and ворнинг have no common letters, so another alphabet counts as alike."""
    return latin(a) != latin(b) or SequenceMatcher(None, a, b, autojunk=False).ratio() >= 0.4


def latin(text):
    return bool(re.search('[a-z]', text))


def variants(words, other):
    """{index of a word: (how many words, what the second model heard)}. What differs only in looks is not a variant."""
    mine, theirs = [bare(word) for word in words], [bare(word) for word in other]
    result = {}
    for kind, a, b, c, d in SequenceMatcher(None, mine, theirs, autojunk=False).get_opcodes():
        if kind != 'replace':
            continue
        same_size = b - a == d - c
        if same_size and all(x == y or alike(x, y) for x, y in zip(mine[a:b], theirs[c:d])):
            groups = [(a + n, a + n + 1, c + n, c + n + 1) for n in range(b - a)]
        else:
            groups = [(a, b, c, d)]
        for a, b, c, d in groups:
            here, there = ''.join(mine[a:b]), ''.join(theirs[c:d])
            # 2 and two, don't and do nt: the same words written in another way. English in Russian letters helps nobody.
            if (not here or not there or here == there or any(letter.isdigit() for letter in here + there)
                    or latin(here) and not latin(there) or max(b - a, d - c) > LONGEST):
                continue
            starts = not c or other[c - 1][-1:] in '.!?…'
            result[a] = (b - a, dressed(' '.join(words[a:b]), ' '.join(other[c:d]), starts))
    return result


def dressed(mine, other, starts):
    """The words of the second model with the punctuation of the first one, which is right more often (#270)."""
    head, tail = re.match(r'[^\w]*', mine).group(), re.search(r'[^\w]*$', mine).group()
    core = re.sub(r'^[^\w]+|[^\w]+$', '', other)
    first = mine[len(head):len(head) + 1]
    if first.isupper():
        core = core[:1].upper() + core[1:]
    elif starts:  # The capital letter only began a sentence of the second model.
        core = core[:1].lower() + core[1:]
    return head + core + tail


def ukrainian(words):
    found = sum(bool(re.search('[іїєґ]', word.casefold())) for word in words)
    return found >= 2 and found >= 0.1 * len(words)


def checked(row, other):
    """A saved row after the second model has heard the same sound as the row `other`."""
    if ukrainian([word['text'] for word in other['words']]):
        return other
    for index, found in variants([word['text'] for word in row['words']], [word['text'] for word in other['words']]).items():
        row['words'][index]['other'] = list(found)
    return row


def marks(row, shown):
    """Where in the shown text of a part the doubtful words stand: [{at, length, text, word, start}]."""
    result, at, words = [], 0, row.get('words') or []
    if shown != ' '.join(filter(None, (word.get('fixed', word['text']) for word in words))):
        return result
    until = 0
    for index, word in enumerate(words):
        said = word.get('fixed', word['text'])
        if 'other' in word and index >= until:
            count, text = word['other']
            group = words[index:index + count]
            if len(group) == count and not any('fixed' in item for item in group):
                result.append(dict(at=at, length=len(' '.join(item['text'] for item in group)), text=text,
                                   word=row.get('word_offset', 0) + index, start=word.get('start')))
                until = index + count
        at += len(said) + 1 if said else 0
    return result


class SecondListener:
    """Its own thread: the first text never waits for it. Any trouble leaves the call with one model."""

    def __init__(self, load, done, stopped=lambda: None):
        self.load, self.done, self.stopped = load, done, stopped
        self.phrases = SimpleQueue()
        self.beats = 0
        self.failed = False
        self.thread = threading.Thread(target=self.run, name='second-listener', daemon=True)
        self.thread.start()

    def progress(self, *_):
        self.beats += 1

    def put(self, key, pieces):
        if not self.failed:
            self.phrases.put((key, pieces))

    def run(self):
        try:
            model = self.load(self.progress)
            while (phrase := self.phrases.get()) is not None:
                key, pieces = phrase
                words = []
                for piece in pieces:
                    heard, _ = hear_holes(model.decode, piece, model.decode(piece.samples, piece.origin))
                    words = stitch(words, heard, piece.seam)
                    self.progress()
                if self.failed:
                    return
                self.done(key, words)
        except Exception as error:
            self.failed = True
            log.warning('The second model has stopped: %s', type(error).__name__)
            self.stopped()

    def finish(self, idle, poll=0.25):
        """Hears what is left. A silent model is left behind."""
        self.phrases.put(None)
        quiet, beats = 0, self.beats
        while self.thread.is_alive() and quiet < idle:
            self.thread.join(poll)
            quiet = quiet + poll if beats == self.beats else 0
            beats = self.beats
        self.failed = self.failed or self.thread.is_alive()
