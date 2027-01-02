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
SILENCE = 1  # Louder than this is not proven silence: a whisper cannot be told from noise.
WORD_S = 0.05  # A shorter sound is not a word. It is the only allowance: the edges of known words are not stretched.
PAUSE_S = 2.0  # A rest at least this long gets a mark of its own, a shorter one belongs to the phrase beside it.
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
        if whole and any(unwritten(about.get('audio_gaps', {}).get(row['track'], {}), word) for row in rows for word in row['words'] or ([row] if row.get('fixed') else [])):
            raise MediaError('incomplete', say('core.sound.not-written'))
    except (ValueError, KeyError, TypeError, AttributeError) as error:
        raise MediaError('unreadable', say('core.record.unreadable-this')) from error
    if not any(lengths.values()):
        raise MediaError('no_audio', say('core.sound.none'))
    return lengths


def span(item):
    """Where a word is known to sound. If the model has not said where it ends, nothing after its start is known."""
    return item['start'], item['end'] if item['end'] is not None else item['start']


def place_of(row):
    """Where the speech of a reply is, in samples."""
    start = row['speech_start'] if row.get('speech_start') is not None else row['start']
    end = row['speech_end'] if row.get('speech_end') is not None else row['end']
    return round(start * RATE), round((end if end is not None else start) * RATE)


def not_written(folder, track):
    """Where the disk did not take the sound of a track, in samples. There is silence in the file."""
    from recording_info import read_info

    gaps = read_info(folder, from_file=False).get('audio_gaps', {}).get(track, {})
    return [(round(a * RATE), round(b * RATE)) for a, b in gaps.get('disk_ranges_s') or ()]


def sounding(sound, first, last, missing):
    """From where to where there is anything but silence, or None."""
    found = [(max(first, a), min(last, b)) for a, b in missing if a < last and first < b]
    at = first
    for block in sound.blocks(first, last):
        loud = np.flatnonzero(np.abs(block.astype(np.int32)) > SILENCE)
        if len(loud):
            found.append((at + int(loud[0]), at + int(loud[-1]) + 1))
        at += len(block)
    return (min(a for a, _ in found), max(b for _, b in found)) if found else None


def unexplained(rows, lo, hi, sound, missing=()):
    """Parts of this place with sound and no words of these rows of its track: (first, last, from and to where it sounds)."""
    known = []
    for row in rows:
        known += [(round(a * RATE), round(b * RATE)) for a, b in map(span, row['words'])]
        if not row['words']:
            known.append(place_of(row))
    rests, at = [], lo
    for a, b in sorted(known):
        if a >= hi:
            break
        if a > at:
            rests.append((at, a))
        at = max(at, b)
    if at < hi:
        rests.append((at, hi))
    return [(*rest, *found) for rest in rests if (found := sounding(sound, *rest, missing)) and found[1] - found[0] >= WORD_S * RATE]


def still_unclear(rows, places, sound, missing=(), around=()):
    """These rows of one track, with what is still not understood in the places that were not understood before.

    Words found there do not prove that there were no others, and neither does the detector of speech: only silence does.
    `around`: other rows of the track, whose words are known too.
    """
    rows, marks = list(rows), []
    spans = [(round(row['words'][0]['start'] * RATE), round((row['words'][-1]['end'] or row['words'][-1]['start']) * RATE)) if row['words'] else None
             for row in rows]
    for lo, hi in places:
        beside = [index for index, span in enumerate(spans) if span and span[0] < hi and lo < span[1]]
        for first, last, start, end in unexplained([*rows, *around], lo, hi, sound, missing):
            start, end = start / RATE, end / RATE
            near = min(beside, default=None, key=lambda index: max(spans[index][0] - last, first - spans[index][1], 0))
            if last - first < PAUSE_S * RATE and near is not None:
                speech = place_of(rows[near])
                # Its speech reaches as far as the missed sound, so that the sound can be found again.
                rows[near] = {**rows[near], 'incomplete': True, 'speech_start': min(speech[0] / RATE, start), 'speech_end': max(speech[1] / RATE, end)}
            else:
                marks.append(dict(track=sound.name, start=start, end=end, speech_start=start, speech_end=end, text='', words=[],
                                  delay_s=0, status='unrecognized', failed_chunks=1, empty_chunks=0, incomplete=True))
    return sorted([*rows, *marks], key=lambda row: row['start'])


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
