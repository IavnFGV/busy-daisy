"""Streaming speech boundaries and overlap reconciliation in sample time."""

from dataclasses import dataclass
import re

import numpy as np


RATE = 16_000
LIMIT = 15 * RATE
SHIFT = 5_120
OVERLAP = 10_240  # 640 ms on either side of a forced boundary.
PAD = 3_200
PAUSE = 8_960
MIN_SPEECH = 1_600
HOP = 7_680
LEFT = 12_800
RIGHT = 3_840
DRAFT_EVERY = 25_600
DRAFT_WINDOW = 64_000
BEFORE_WORD = 4_800
HOLE = RATE  # Speech without words shorter than this is a breath or a long vowel.
HOLE_PAUSE = 8_000  # A longer silence divides two holes.


@dataclass(frozen=True)
class Word:
    text: str
    start: int
    end: int | None


@dataclass(frozen=True)
class Piece:
    kind: str
    origin: int
    samples: np.ndarray
    speech_start: int
    speech_end: int
    seam: int | None
    confirmed_at: float | None = None
    speech: tuple = ()  # Spans of the sound where the detector heard speech.


def overlapping(a, b):
    return a.start == b.start or (a.start < (b.end or b.start) and b.start < (a.end or a.start))


def stitch(left, right, seam, *, edge_slack=0):
    if not left or not right or seam is None:
        return left + right

    def key(word):
        return re.sub(r'[^\w]+', '', word.text.casefold().replace('ё', 'е'))

    def near(words):
        return [i for i, word in enumerate(words) if abs(word.start - seam) <= OVERLAP]

    # The same word may shift a little between chunks. Pair each reading once, so a spoken repeat survives.
    lefts, rights = near(left), near(right)
    shifted = [i for i, word in enumerate(left) if seam - OVERLAP - edge_slack <= word.start < seam - OVERLAP]
    pairs = sorted((abs(left[i].start - right[j].start), i, j) for i in shifted + lefts for j in rights
                   if key(left[i]) and key(left[i]) == key(right[j]) and abs(left[i].start - right[j].start) <= SHIFT)
    unmatched = set(shifted + lefts)
    for _, i, j in pairs:
        if i in unmatched and j in rights:
            unmatched.remove(i)
            rights.remove(j)
            right = right[:j] + [None] + right[j + 1:]
    # Two different readings of the same moment: the chunk that holds it farther from its edge is right.
    # A word that only one chunk heard has no rival and stays.
    for i in lefts:
        if i not in unmatched:
            continue
        for j in rights:
            a, b = left[i], right[j]
            if a is None or b is None or not overlapping(a, b) or a.start < seam <= b.start:
                continue
            if a.start < seam:
                right = right[:j] + [None] + right[j + 1:]
            else:
                left = left[:i] + [None] + left[i + 1:]
    return sorted((word for word in left + right if word is not None), key=lambda word: word.start)


def spoken_until(word):
    """The models give no exact ends. A number is short in the text and long in speech: 1889."""
    digits = sum(letter.isdigit() for letter in word.text)
    return word.start + round(max(0.6, 0.08 * len(word.text), 0.7 * digits) * RATE)


def holes(piece, words):
    """Spans of a piece where somebody speaks and the model has left no word."""
    result, start, last, heard = [], None, None, 0
    covered = sorted((word.start - BEFORE_WORD, spoken_until(word)) for word in words)
    for begin, end in piece.speech:
        free = [(begin, end)]
        for a, b in covered:
            free = [part for lo, hi in free for part in ((lo, min(hi, a)), (max(lo, b), hi)) if part[0] < part[1]]
        for lo, hi in free:
            if start is not None and lo - last > HOLE_PAUSE:
                if heard >= HOLE:
                    result.append((start, last))
                start = None
            if start is None:
                start, heard = lo, 0
            last = hi
            heard += hi - lo
    if start is not None and heard >= HOLE:
        result.append((start, last))
    return result


def hear_holes(decode, piece, words):
    """The words with what a second hearing gives, and how many holes are still silent. When the language changes inside
    a piece, a model may skip a whole phrase; alone the same phrase is heard well. The words already there stay. A single new word is mostly a sigh or a laugh:
    it is not added, the hole counts as silent."""
    if not words:  # The same sound again gives the same nothing.
        return words, 0
    end, added, silent = piece.origin + len(piece.samples), [], 0
    for start, stop in holes(piece, words):
        lo, hi = max(piece.origin, start - PAD), min(end, stop + PAD)
        more = [word for word in decode(piece.samples[lo - piece.origin:hi - piece.origin], lo)
                if start - PAD <= word.start < stop + PAD]
        if len(more) > 1:
            added += more
        else:
            silent += 1
    return (sorted([*words, *added], key=lambda word: word.start) if added else words), silent


class Segmenter:
    def __init__(self, vad, emit, probabilities=None, final_clock=None):
        self.emit = emit
        self.final_clock = final_clock
        self.probabilities = probabilities or vad.probabilities
        self.step = round(vad.step * RATE)
        self.audio = np.empty(0, dtype=np.int16)
        self.offset = self.edge = self.base = 0
        self.speech_start = self.low = None
        self.origin = self.last_draft = 0
        self.seam = None
        self.speech = []

    def push(self, samples, final=False):
        self.audio = np.concatenate((self.audio, samples))
        end = self.offset + len(self.audio)
        while self.edge < end and (final or self.edge + HOP + RIGHT <= end):
            first = max(self.base, self.edge - LEFT)
            last = min(end, self.edge + HOP)
            window = self.slice(first, min(end, last + RIGHT))
            window = np.pad(window, (0, max(0, last + RIGHT - end)))
            skip = (self.edge - first) // self.step
            count = (last - self.edge + self.step - 1) // self.step
            probs = self.probabilities(window)[skip:skip + count]
            for offset, probability in enumerate(probs):
                stamp = self.edge + offset * self.step
                self.frame(stamp, min(stamp + self.step, end), probability)
            self.edge = last
        if final and self.speech_start is not None:
            self.finish(self.low if self.low is not None else end, end)
        keep = max(self.base, self.edge - LEFT - PAD)
        if self.speech_start is not None:
            keep = min(keep, self.origin)
        self.audio = self.slice(keep, end)
        self.offset = keep

    def skip(self, end):
        """Flush speech before a skipped span and continue after it."""
        self.push(np.empty(0, dtype=np.int16), final=True)
        self.audio = np.empty(0, dtype=np.int16)
        self.offset = self.edge = self.base = self.origin = self.last_draft = end
        self.speech_start = self.low = self.seam = None
        self.speech = []

    def give_up(self):
        """The detector has failed. What it has heard goes on as a phrase. Returns where the sound nobody has listened to begins."""
        if self.speech_start is None:
            return self.edge
        start, end = self.speech_start, self.low if self.low is not None else self.edge
        self.finish(end, self.offset + len(self.audio))
        return self.edge if end - start >= MIN_SPEECH else start

    def slice(self, begin, end):
        return self.audio[begin - self.offset:end - self.offset]

    def frame(self, stamp, end, prob):
        if prob >= 0.5:
            if self.speech_start is None:
                self.speech_start = stamp
                self.origin = max(self.base, stamp - PAD)
                self.last_draft = stamp
            self.low = None
        if self.speech_start is None:
            return
        if prob >= 0.5:
            if self.speech and self.speech[-1][1] == stamp:
                self.speech[-1] = (self.speech[-1][0], end)
            else:
                self.speech.append((stamp, end))
        if prob < 0.35 and self.low is None:
            self.low = stamp
        if self.low is not None and end - self.low >= PAUSE:
            self.finish(self.low, end)
            return
        if end - self.origin >= LIMIT:
            cut = self.origin + LIMIT - OVERLAP
            self.send('split', self.origin + LIMIT, cut)
            self.origin = cut - OVERLAP
            self.seam = cut
            self.last_draft = end
        if self.low is None and end - self.last_draft >= DRAFT_EVERY:
            self.send('draft', end, end)
            self.last_draft = end

    def send(self, kind, end, speech_end, confirmed_at=None):
        origin = max(self.origin, end - DRAFT_WINDOW) if kind == 'draft' else self.origin
        self.emit(Piece(kind, origin, self.slice(origin, end).copy(),
                        self.speech_start, speech_end, self.seam, confirmed_at, self.spoken(origin, end)))

    def spoken(self, origin, end):
        return tuple((max(origin, a), min(end, b)) for a, b in self.speech if a < end and b > origin)

    def candidate(self):
        if self.low is None or self.low - self.speech_start < MIN_SPEECH:
            return None
        end = self.low + PAD
        if end > self.offset + len(self.audio) or end > self.origin + LIMIT:
            return None
        return Piece('final', self.origin, self.slice(self.origin, end).copy(),
                     self.speech_start, self.low, self.seam, speech=self.spoken(self.origin, end))

    def finish(self, speech_end, available):
        if speech_end - self.speech_start >= MIN_SPEECH:
            confirmed_at = self.final_clock() if self.final_clock is not None else None
            self.send('final', min(available, speech_end + PAD, self.origin + LIMIT), speech_end, confirmed_at)
        self.speech_start = self.low = self.seam = None
        self.speech = []
