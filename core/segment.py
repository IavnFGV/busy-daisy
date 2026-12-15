"""Streaming speech boundaries and overlap reconciliation in sample time."""

from dataclasses import dataclass
import re

import numpy as np


RATE = 16_000
LIMIT = 15 * RATE
OVERLAP = 10_240  # 640 ms on either side of a forced boundary.
PAD = 3_200
PAUSE = 8_960
MIN_SPEECH = 1_600
HOP = 7_680
LEFT = 12_800
RIGHT = 3_840
DRAFT_EVERY = 25_600
DRAFT_WINDOW = 64_000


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


def stitch(left, right, seam):
    if not left or not right or seam is None:
        return left + right

    def key(word):
        return re.sub(r'[^\w]+', '', word.text.casefold().replace('ё', 'е'))

    # A matched word can cross the seam in either direction when the model's
    # timing shifts. Join on that shared word before using time ownership.
    pairs = []
    for i, a in enumerate(left):
        if abs(a.start - seam) > OVERLAP or not key(a):
            continue
        for j, b in enumerate(right):
            if abs(b.start - seam) <= OVERLAP and key(a) == key(b) and abs(a.start - b.start) <= 5_120:
                pairs.append((abs((a.start + b.start) / 2 - seam) + abs(a.start - b.start), i, j))
    if pairs:
        _, i, j = min(pairs)
        return left[:i + 1] + right[j + 1:]
    return [word for word in left if word.start < seam] + [word for word in right if word.start >= seam]


class Segmenter:
    def __init__(self, vad, emit):
        self.vad = vad
        self.emit = emit
        self.step = round(vad.step * RATE)
        self.audio = np.empty(0, dtype=np.int16)
        self.offset = self.edge = 0
        self.speech_start = self.low = None
        self.origin = self.last_draft = 0
        self.seam = None

    def push(self, samples, final=False):
        self.audio = np.concatenate((self.audio, samples))
        end = self.offset + len(self.audio)
        while self.edge < end and (final or self.edge + HOP + RIGHT <= end):
            first = max(0, self.edge - LEFT)
            last = min(end, self.edge + HOP)
            window = self.slice(first, min(end, last + RIGHT))
            window = np.pad(window, (0, max(0, last + RIGHT - end)))
            skip = (self.edge - first) // self.step
            count = (last - self.edge + self.step - 1) // self.step
            probs = self.vad.probabilities(window)[skip:skip + count]
            for offset, probability in enumerate(probs):
                stamp = self.edge + offset * self.step
                self.frame(stamp, min(stamp + self.step, end), probability)
            self.edge = last
        if final and self.speech_start is not None:
            self.finish(self.low if self.low is not None else end, end)
        keep = max(0, self.edge - LEFT - PAD)
        if self.speech_start is not None:
            keep = min(keep, self.origin)
        self.audio = self.slice(keep, end)
        self.offset = keep

    def slice(self, begin, end):
        return self.audio[begin - self.offset:end - self.offset]

    def frame(self, stamp, end, prob):
        if prob >= 0.5:
            if self.speech_start is None:
                self.speech_start = stamp
                self.origin = max(0, stamp - PAD)
                self.last_draft = stamp
            self.low = None
        if self.speech_start is None:
            return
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

    def send(self, kind, end, speech_end):
        origin = max(self.origin, end - DRAFT_WINDOW) if kind == 'draft' else self.origin
        self.emit(Piece(kind, origin, self.slice(origin, end).copy(),
                        self.speech_start, speech_end, self.seam))

    def finish(self, speech_end, available):
        if speech_end - self.speech_start >= MIN_SPEECH:
            self.send('final', min(available, speech_end + PAD, self.origin + LIMIT), speech_end)
        self.speech_start = self.low = self.seam = None
