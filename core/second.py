"""A second model hears every finished phrase after the first one (#275).

Where the two heard different words, the word of the first model gets `other`: how many words the variant stands for and
its text. The words themselves stay, because the first model is right more often. Only a phrase in Ukrainian, which the first
model does not know, is taken from the second one whole.
"""

from collections import deque
from difflib import SequenceMatcher
import logging
import re
import threading

import psutil

from recognition import Recognizer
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


class Phrase:
    def __init__(self):
        self.key = None
        self.pieces = deque()
        self.lost = False

    def size(self):
        return sum(len(piece.samples) for piece in self.pieces)


class SecondListener:
    """Its own thread: the first text never waits for it. Any trouble leaves the call with one model.

    It keeps no more than `limit` samples, the phrases still being said included. Above it the oldest phrases go without
    a check: `missed` gets their keys. When the model fails or hangs, `stopped` is called and no sound is kept any more.
    """

    def __init__(self, load, done, missed, stopped, limit):
        self.load, self.done, self.missed, self.stopped, self.limit = load, done, missed, stopped, limit
        self.ready = threading.Condition()
        self.phrases = deque()
        self.open = {}  # {track: the phrase still being said}
        self.current = Phrase()
        self.held = 0  # In samples.
        self.beats = self.seen = self.quiet = 0
        self.busy = True  # Loads or hears: otherwise its silence means nothing.
        self.loaded = self.closed = self.failed = False
        self.thread = threading.Thread(target=self.run, name='second-listener', daemon=True)
        self.thread.start()

    def progress(self, *_):
        if self.failed:
            raise TimeoutError  # Left behind: a late model must not go on.
        self.beats += 1

    def hold(self, track, piece):
        """One more piece of the phrase that is being said."""
        with self.ready:
            if self.failed:
                return
            phrase = self.open.setdefault(track, Phrase())
            if phrase.lost:
                return
            phrase.pieces.append(piece)
            self.held += len(piece.samples)
            missed = self.trim()
        if missed:
            self.missed(missed)

    def trim(self):
        missed = []
        while self.held > self.limit:
            if self.phrases:
                victim = self.phrases.popleft()
                missed.append(victim.key)
            else:
                victim = max(self.open.values(), key=Phrase.size)
                if not victim.pieces:
                    break
            self.drop(victim)
        return missed

    def drop(self, phrase):
        self.held -= phrase.size()
        phrase.pieces.clear()
        phrase.lost = True

    def put(self, key, track):
        """The phrase is said. False when it will not be checked. Without a key there is nothing to check in it."""
        with self.ready:
            phrase = self.open.pop(track, None)
            if phrase is None or not phrase.pieces:
                return False
            if key is None:
                self.drop(phrase)
                return False
            phrase.key = key
            self.phrases.append(phrase)
            self.ready.notify_all()
            return True

    def take(self):
        with self.ready:
            self.busy = False
            self.ready.wait_for(lambda: self.phrases or self.closed or self.failed)
            if not self.phrases:
                return None
            self.current = self.phrases.popleft()
            self.beats += 1
            self.busy = True
            return self.current

    def pieces(self, phrase):
        """Each piece is let go as soon as it is heard."""
        while True:
            with self.ready:
                if not phrase.pieces:
                    return
                piece = phrase.pieces.popleft()
            yield piece
            with self.ready:
                if not self.failed:
                    self.held -= len(piece.samples)
            del piece

    def hear(self, model, phrase):
        kwargs = {'progress': self.progress} if isinstance(model, Recognizer) else {}

        def decode(sound, origin):
            self.progress()
            return model.decode(sound, origin, **kwargs)

        words = []
        for piece in self.pieces(phrase):
            heard, _ = hear_holes(decode, piece, decode(piece.samples, piece.origin))
            words = stitch(words, heard, piece.seam)
            self.progress()
        return words

    def run(self):
        try:
            model = self.load(self.progress)
            self.progress()
            self.loaded = True
            while (phrase := self.take()) is not None:
                self.done(phrase.key, self.hear(model, phrase))
        except Exception as error:
            self.fail(type(error).__name__)
        finally:
            self.busy = False

    def fail(self, reason):
        with self.ready:
            if self.failed:
                return
            self.failed = True
            for phrase in (self.current, *self.phrases, *self.open.values()):
                phrase.pieces.clear()
            self.phrases.clear()
            self.open.clear()
            self.held = 0
            self.ready.notify_all()
        log.warning('The second model has stopped: %s', reason)
        self.stopped()

    def watch(self, waited, idle):
        """Called every `waited` seconds. Calls are counted, not time: a computer that has slept is not a hung model."""
        if not self.busy or self.seen != self.beats:
            self.seen, self.quiet = self.beats, 0
            return
        self.quiet += waited
        if self.quiet >= idle:
            self.fail('silent')

    def finish(self, idle, poll=0.25):
        """Hears what is left. A silent model is left behind."""
        with self.ready:
            self.closed = True
            for phrase in self.open.values():
                self.drop(phrase)
            self.open.clear()
            self.ready.notify_all()
        while self.thread.is_alive() and not self.failed:
            self.thread.join(poll)
            self.watch(poll, idle)
