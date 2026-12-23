"""A ready recording gets another text: heard again from its start, or the one it had before.

Speakers and references of the minutes are carried over by time, because utterances are numbered anew.
The text that has been replaced stays in the folder of the recording.
"""

from bisect import bisect_left
from contextlib import suppress
import hashlib
from itertools import groupby
import json
import os

from diarization import default_speaker
from session import load_utterances, write_transcript


FRESH = 'session.again.json'  # Heard again and not in use yet.
PREVIOUS = 'session.previous.json'
SPEAKER = ('speaker', 'speaker_id', 'speaker_confidence', 'speaker_level', 'speaker_reason', 'speaker_manual', 'overlap')
NEAR_S = 1.0  # Farther than this from any known speech nobody can be named.


def write_json(path, data):
    part = path.with_name(f'{path.name}.part')
    with part.open('w', encoding='utf-8') as file:
        json.dump(data, file, ensure_ascii=False)
        file.flush()
        os.fsync(file.fileno())
    part.replace(path)


def read_json(path):
    return json.loads(path.read_text(encoding='utf-8'))


def digest(rows):
    return hashlib.sha256(json.dumps(rows, ensure_ascii=False, sort_keys=True).encode()).hexdigest()


def previous(folder):
    """Which text can be taken back: 'earlier' than the present one, 'later', or None."""
    try:
        return 'later' if read_json(folder / PREVIOUS)['later'] else 'earlier'
    except (OSError, ValueError, KeyError, TypeError):
        return None


def numbered(rows):
    """Rows with their number and the index of their first word inside the utterance."""
    offsets, result = {}, []
    for number, row in enumerate(rows):
        key = row.get('utterance_id', number)
        offset = offsets.get(key, 0)
        offsets[key] = offset + max(1, len(row['words']))
        result.append({**row, 'utterance_id': key, 'word_offset': offset})
    return result


def said(rows):
    """What was heard and when, without speakers and numbers."""
    return sorted([(round(word['start'], 2), word['text']) for row in rows for word in row['words']]
                  + [(round(row['start'], 2), '') for row in rows if not row['words']])


class Moments:
    """Finds what sounds nearest to a moment."""

    def __init__(self, items):
        self.items = sorted(items, key=lambda item: (item[0], item[1]))
        self.starts = [item[0] for item in self.items]
        # Long spans may cover a moment although others begin after them.
        self.reach = max((end - start for start, end, _ in self.items), default=0)

    def nearest(self, moment, within=float('inf')):
        best, distance = None, within
        place = bisect_left(self.starts, moment)
        for index in range(place - 1, -1, -1):
            start, end, value = self.items[index]
            if moment - start > self.reach + distance:
                break
            away = max(0, moment - end)
            if away < distance or best is None and away <= distance:
                best, distance = value, away
                if not away:
                    return best
        if place < len(self.items) and (self.starts[place] - moment < distance or best is None and self.starts[place] - moment <= distance):
            best = self.items[place][2]
        return best


def span(row):
    return row['start'], row['end'] if row['end'] is not None else row['start']


def middle(item):
    return (item['start'] + (item['end'] if item['end'] is not None else item['start'])) / 2


def with_speakers(rows, known):
    """These words, said by the people who are known to speak at those moments."""
    people = Moments([(*span(word), row) for row in known for word in row['words']]
                     + [(*span(row), row) for row in known if not row['words']])
    result = []
    for number, row in enumerate(numbered(rows)):
        row = default_speaker({key: value for key, value in row.items() if key != 'word_offset'})
        owners = [people.nearest(middle(item), NEAR_S) for item in row['words'] or [row]]
        for _, group in groupby(range(len(owners)), lambda i: owners[i] and (owners[i]['speaker_id'], owners[i]['speaker_manual'])):
            indices = list(group)
            owner = owners[indices[0]]
            part = {**row, **({name: owner[name] for name in SPEAKER} if owner else {})}
            if row['words']:
                words = row['words'][indices[0]:indices[-1] + 1]
                part.update(words=words, start=words[0]['start'], end=words[-1]['end'],
                            text=' '.join(word['text'] for word in words))
            result.append(part)
    return result


def move_references(items, old, new):
    """Minutes point to utterances. Point them to what sounds at the same time in the new text."""
    places = Moments([(*span(word), [row['utterance_id'], row['word_offset']]) for row in numbered(new) for word in row['words']])
    moments = {}
    for row in numbered(old):
        for index, item in enumerate(row['words'] or [row]):
            moments[row['utterance_id'], row['word_offset'] + index] = middle(item)

    def moved(place):
        if not place or not place.get('ref'):
            return place
        key, offset = place['ref']
        moment = moments.get((key, offset), moments.get((key, 0)))
        ref = places.nearest(moment) if moment is not None else None
        return {**place, 'ref': list(ref)} if ref else place

    return [{**moved(item), **{name: moved(item[name]) for name in ('answer', 'cancelled', 'owner')}} for item in items]


def exchange(folder, rows, *, later, move_minutes=lambda old, new: None):
    """Put these rows in place of the present text and keep that one. False when they say the same."""
    current = load_utterances(folder / 'session.json')
    kept = None
    with suppress(OSError):
        kept = (folder / PREVIOUS).read_bytes()
    if said(rows) == said(current):
        (folder / FRESH).unlink(missing_ok=True)
        return False
    if not any(row['words'] for row in rows) and any(row['words'] for row in current):
        raise ValueError('no words')
    # If nobody has touched the speakers since, the earlier text returns exactly as it was.
    untouched = later and kept is not None and json.loads(kept).get('after') == digest(current)
    fresh = rows if untouched else with_speakers(rows, current)
    write_json(folder / FRESH, rows)  # Whatever happens below, both texts are on the disk.
    try:
        write_json(folder / PREVIOUS, dict(version=1, later=later, after=digest(fresh), utterances=current))
        write_transcript(folder, fresh)
        try:
            move_minutes(current, fresh)
        except BaseException:
            write_transcript(folder, current)
            raise
    except BaseException:
        with suppress(OSError):
            if kept is None:
                (folder / PREVIOUS).unlink(missing_ok=True)
            else:
                (folder / PREVIOUS).write_bytes(kept)
        raise
    (folder / FRESH).unlink(missing_ok=True)
    return True
