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

from segment import hear_holes, stitch

log = logging.getLogger(__name__)


def bare(text):
    return re.sub(r'[\W_]', '', text.casefold().replace('ё', 'е'))


def variants(words, other):
    """{index of a word: (how many words, what the second model heard)}. What differs only in looks is not a variant."""
    mine, theirs = [bare(word) for word in words], [bare(word) for word in other]
    result = {}
    for kind, a, b, c, d in SequenceMatcher(None, mine, theirs, autojunk=False).get_opcodes():
        if kind != 'replace':
            continue
        here, there = ''.join(mine[a:b]), ''.join(theirs[c:d])
        # 2 and two, don't and do nt: the same words written in another way.
        if not here or not there or here == there or any(letter.isdigit() for letter in here + there):
            continue
        if b - a == d - c:
            result.update((a + n, (1, other[c + n])) for n in range(b - a) if mine[a + n] != theirs[c + n])
        else:
            result[a] = (b - a, ' '.join(other[c:d]))
    return result


def ukrainian(words):
    found = sum(bool(re.search('[іїєґ]', word.casefold())) for word in words)
    return found >= 2 and found >= 0.1 * len(words)


def marks(row, shown):
    """Where in the shown text of a part the doubtful words stand: [{at, length, text}]."""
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
                result.append(dict(at=at, length=len(' '.join(item['text'] for item in group)), text=text))
                until = index + count
        at += len(said) + 1 if said else 0
    return result


class SecondListener:
    """Its own thread: the first text never waits for it. Any trouble leaves the call with one model."""

    def __init__(self, load, done):
        self.load, self.done = load, done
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
                self.done(key, words)
        except Exception as error:
            self.failed = True
            log.warning('The second model has stopped: %s', type(error).__name__)

    def finish(self, idle, poll=0.25):
        """Hears what is left. A silent model is left behind."""
        self.phrases.put(None)
        quiet, beats = 0, self.beats
        while self.thread.is_alive() and quiet < idle:
            self.thread.join(poll)
            quiet = quiet + poll if beats == self.beats else 0
            beats = self.beats
        self.failed = self.failed or self.thread.is_alive()
