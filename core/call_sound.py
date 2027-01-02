"""The two tracks of a saved call, to be heard once more (#302). Nothing is changed or downloaded here."""

from contextlib import contextmanager
import os

import numpy as np

from audio import TRACKS
from file_audio import AWAY, BLOCK, MediaError, hold_source, identify
from segment import RATE
from session import JOURNAL, load_utterances, track_length, unfinished
from words import say


HEADER = 44  # Of our own WAV files.
GONE = 'sound.json'  # Left in place of the sound that was let go by its age.
SLACK_S = 1.0  # A word may end a little later than the sound: models are not exact.


class Track:
    """One WAV of this program, read by place. Its header may say less than there is, so only the size counts."""

    def __init__(self, name, file, length):
        self.name, self.file, self.length = name, file, length

    def read(self, first, last):
        first, last = max(0, first), min(self.length, last)
        self.file.seek(HEADER + 2 * first)
        data = self.file.read(2 * max(0, last - first))
        if len(data) != 2 * max(0, last - first):
            raise MediaError('codec', say('core.file.sound-cut'))
        return np.frombuffer(data, dtype='<i2')

    def blocks(self, first=0, last=None):
        last = self.length if last is None else min(self.length, last)
        for at in range(first, last, BLOCK):
            yield self.read(at, min(last, at + BLOCK))


def until(row):
    return max(row['end'] or row['start'], row.get('speech_end') or 0)


def own_sound(folder, whole):
    """{track: seconds} of a saved call, or MediaError with the reason why it cannot be heard again.

    `whole`: all the text will be replaced, so every word of it must have its sound.
    """
    with os.scandir(folder) as entries:
        info = {entry.name: entry.stat() for entry in entries}
    # First of all: opening any of these files would download it.
    if any(getattr(item, 'st_file_attributes', 0) & AWAY for item in info.values()):
        raise MediaError('offline', say('core.sound.only-in-cloud'))
    tracks = [track for track in TRACKS if f'{track}.wav' in info]
    if not tracks:
        raise MediaError('no_audio', say('core.sound.none'))
    if JOURNAL in info and ('session.json' in info or readable(folder)):
        raise MediaError('unfinished', say('core.sound.text-not-saved'))
    try:
        rows = load_utterances(folder / 'session.json') if 'session.json' in info else []
        if not rows and not whole:
            raise MediaError('no_transcript', say('core.file.no-transcript'))
        lengths = {track: track_length(folder / f'{track}.wav') for track in tracks}
        from recording_info import read_info  # It imports the transcription, which needs this module.
        about = read_info(folder, from_file=False)
        if (GONE in info or None in lengths.values() or not {row['track'] for row in rows} <= set(tracks)
                or any(length + SLACK_S < about.get('length_s', 0) for length in lengths.values())
                or any(lengths[row['track']] + SLACK_S < until(row) for row in rows)):
            raise MediaError('incomplete', say('core.sound.incomplete'))
        if whole and any(unwritten(about.get('audio_gaps', {}).get(row['track'], {}), word) for row in rows for word in row['words'] or [row]):
            raise MediaError('incomplete', say('core.sound.not-written'))
    except (ValueError, KeyError, TypeError, AttributeError) as error:
        raise MediaError('unreadable', say('core.record.unreadable-this')) from error
    if not any(lengths.values()):
        raise MediaError('no_audio', say('core.sound.none'))
    return lengths


def readable(folder):
    """Would the next start of the program restore this journal?"""
    try:
        unfinished(folder)
        return True
    except ValueError:
        return False


def unwritten(gaps, word):
    """The model heard this during the call, but the disk did not take the sound: the file has silence there."""
    end = word['end'] if word['end'] is not None else word['start']
    return any(word['start'] < b and a < end for a, b in gaps.get('disk_ranges_s') or ())


@contextmanager
def open_track(folder, name):
    """Held, so that nothing changes it while it is heard."""
    source = identify(str(folder / f'{name}.wav'))
    with hold_source(source), open(source['path'], 'rb') as file:
        yield Track(name, file, max(0, source['size'] - HEADER) // 2)
