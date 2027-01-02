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
from file_audio import AWAY
from session import JOURNAL, KEPT, RECOVERY, keep_journal, load_utterances, merge_lanes, write_transcript


FRESH = 'session.again.json'  # Heard again and not in use yet.
PREVIOUS = 'session.previous.json'
SPEAKER = ('speaker', 'speaker_id', 'speaker_confidence', 'speaker_level', 'speaker_reason', 'speaker_manual', 'overlap')
NEAR_S = 1.0  # Farther than this from any known speech nobody can be named.
FIX_NEAR_S = 0.3  # Farther than this it is another word than the corrected one.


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
        kept = read_json(folder / PREVIOUS)
        if not kept['utterances']:  # There was only the sound.
            return None
        return 'later' if kept['later'] else 'earlier'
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
    """These words, said by the people who are known to speak at those moments, with what a person has corrected there.

    Each track by itself: in a call two people may speak at once, and the microphone is always the user.
    """
    people = {track: Moments([(*span(word), row) for row in known if row['track'] == track for word in row['words']]
                             + [(*span(row), row) for row in known if row['track'] == track and not row['words']])
              for track in {row['track'] for row in rows}}
    rows, lost = with_corrections(rows, known)
    result = []
    for number, row in enumerate(numbered(rows)):
        row = default_speaker({key: value for key, value in row.items() if key != 'word_offset'})
        owners = [people[row['track']].nearest(middle(item), NEAR_S) for item in row['words'] or [row]]
        for _, group in groupby(range(len(owners)), lambda i: owners[i] and (owners[i]['speaker_id'], owners[i]['speaker_manual'])):
            indices = list(group)
            owner = owners[indices[0]]
            part = {**row, **({name: owner[name] for name in SPEAKER} if owner else {})}
            if row['words']:
                words = row['words'][indices[0]:indices[-1] + 1]
                part.update(words=words, start=words[0]['start'], end=words[-1]['end'],
                            text=' '.join(word['text'] for word in words))
            result.append(part)
    return merge_lanes(sorted([*result, *lost], key=lambda row: row['start'])) if lost else result


def with_corrections(rows, known):
    """These rows with the corrections of the known ones, and rows for the corrections whose sound has no words now."""
    rows = [{**row, 'words': [dict(word) for word in row['words']]} for row in rows]
    runs = []  # Corrected words that stand together, as [[word, its correction], ...] with their row.
    for row in known:
        run = None
        for item in row['words'] or [row]:
            if 'fixed' not in item:
                run = None
            elif run is None:
                runs.append((row, run := [item]))
            else:
                run.append(item)
    if not runs:
        return rows, []
    places = {track: Moments([(*span(item), (id(item), 'fixed' in item)) for row in known if row['track'] == track for item in row['words'] or [row]])
              for track in {row['track'] for row in known}}
    found = {}
    for row in rows:
        for item in row['words'] or [row]:
            near = places[row['track']].nearest(middle(item), FIX_NEAR_S) if row['track'] in places else None
            if near and near[1]:
                found.setdefault(near[0], []).append(item)
    lost, key = [], max((row.get('utterance_id', number) for number, row in enumerate(rows)), default=-1)
    for row, run in runs:
        said = [(item['fixed'], found.get(id(item), [])) for item in run]
        heard = [item for _, items in said for item in items]
        if not heard:
            if shown := ' '.join(filter(None, (item['fixed'] for item in run))):
                key += 1
                end = run[-1]['end'] if run[-1]['end'] is not None else run[-1]['start']
                lost.append({**row, 'utterance_id': key, 'start': run[0]['start'], 'end': end, 'speech_start': run[0]['start'], 'speech_end': end,
                             'text': '', 'words': [], 'fixed': shown, 'status': 'unrecognized'})
            continue
        target, shown = heard[0], {id(item): [] for item in heard}
        for fixed, items in said:  # A correction whose own word is not heard any more stays with its neighbour.
            target = items[0] if items else target
            shown[id(target)].append(fixed)
        for item in heard:
            text = ' '.join(filter(None, shown[id(item)]))
            if text or 'words' not in item:  # A place without words has nothing to cross out.
                item['fixed'] = text
    return rows, lost


LINKS = ('answer', 'cancelled', 'owner')  # Parts of an item of the minutes that point to an utterance too.


def places_in(item):
    """Every place an item points to, by its name."""
    return {name: place['ref'] for name, place in (('item', item), *((name, item[name]) for name in LINKS)) if place and place.get('ref')}


class Links:
    """Where the minutes of one text point to in another: to the same phrase of the same track, and nowhere else."""

    def __init__(self, old, new):
        self.old, lanes = {}, {}
        for row in numbered(old):
            for index, item in enumerate(row['words'] or [row]):
                self.old[row['utterance_id'], row['word_offset'] + index] = row, middle(item)
        self.keys = {(row['utterance_id'], row['word_offset'] + index) for row in numbered(new) for index in range(max(1, len(row['words'])))}
        for row in numbered(new):
            for index, item in enumerate(row['words'] or [row]):
                place = (*span(item), (*span(item), [row['utterance_id'], row['word_offset'] if row['words'] else row['word_offset'] + index]))
                for lane in ((row['track'],), (row['track'], row['speaker_id'])):
                    lanes.setdefault(lane, []).append(place)
        self.lanes = {lane: Moments(places) for lane, places in lanes.items()}

    def phrase(self, ref):
        """(the row of the old text, the moment)."""
        return self.old.get(tuple(ref)) or self.old[ref[0], 0]

    def find(self, ref):
        """None when nothing is heard now where this was said."""
        row, moment = self.phrase(ref)
        first, last = span(row)
        for lane, near in (((row['track'], row['speaker_id']), FIX_NEAR_S), ((row['track'],), 0)):
            found = self.lanes[lane].nearest(moment) if lane in self.lanes else None
            # Words of somebody else only when they are the same sound.
            if found and (found[0] <= last + near and first - near <= found[1] if near else found[0] < last and first < found[1]):
                return found[2]
        return None

    def move(self, item, back=None):
        """`back`: where the same item pointed to in this text when it was exchanged for the old one."""
        result = {}
        for name, ref in places_in(item).items():
            now, then = (back or {}).get(item.get('id'), {}).get(name, (None, None))
            result[name] = then if now == ref and tuple(then) in self.keys else self.find(ref)
        return result


def with_marks(items, old, new, back=None):
    """The new text, with a mark "not recognized" for each phrase the minutes point to and nobody hears any more.

    So nothing said on one track is ever taken for the other, and the place can still be found.
    """
    links, marks = Links(old, new), {}
    key = max((row.get('utterance_id', number) for number, row in enumerate(new)), default=-1)
    for item in items:
        for name, ref in links.move(item, back).items():
            if ref is None:
                row, _ = links.phrase(places_in(item)[name])
                marks.setdefault((row['utterance_id'], row['word_offset']), row)
    rows = []
    for row in marks.values():
        key += 1
        start, end = span(row)
        rows.append({**{name: value for name, value in row.items() if name not in ('word_offset', 'fixed', 'unfinished')},
                     'utterance_id': key, 'start': start, 'end': end, 'speech_start': start, 'speech_end': end,
                     'text': '', 'words': [], 'status': 'unrecognized', 'failed_chunks': 1, 'incomplete': True})
    return merge_lanes(sorted([*new, *rows], key=lambda row: row['start'])) if rows else new


def move_references(items, old, new, back=None):
    """Minutes point to utterances. Point them to what sounds at the same time on the same track of the new text."""
    links, result = Links(old, new), []
    for item in items:
        moved = links.move(item, back)
        if None in moved.values():
            raise LookupError('no place for a reference')  # `with_marks` makes one.
        result.append({**item, **{name: {**item[name], 'ref': list(ref)} for name, ref in moved.items() if name != 'item'},
                       **({'ref': list(moved['item'])} if 'item' in moved else {})})
    return result


def moves(before, after):
    """{item: {name: [where it points to now, where it did]}}, for the way back."""
    return {old['id']: {name: [places_in(new)[name], ref] for name, ref in places_in(old).items()} for old, new in zip(before, after)}


def shifted(old, new):
    """{(utterance, word): its place now} after words were put between the known ones, whose order is the same."""
    places = {}
    for row in numbered(new):
        for index, item in enumerate(row['words'] or [row]):
            places.setdefault(row['utterance_id'], []).append((row['word_offset'] + index, (item['start'], item['text']) if row['words'] else None))
    result, reached = {}, {}
    for row in numbered(old):
        key = row['utterance_id']
        for index, item in enumerate(row['words'] or [row]):
            at, known = reached.get(key, 0), (item['start'], item['text'])
            while row['words'] and places[key][at][1] != known:  # IndexError: a known word is gone.
                at += 1
            result[key, row['word_offset'] + index] = key, places[key][at][0]
            reached[key] = at + 1
    return result


def shift_references(items, places):
    def moved(place):
        if not place or not place.get('ref'):
            return place
        return {**place, 'ref': list(places.get(tuple(place['ref']), place['ref']))}
    return [{**moved(item), **{name: moved(item[name]) for name in LINKS}} for item in items]


def extend(folder, current, rows, places, save_minutes):
    """The same text with more words in it, and the minutes that point to them: both or neither."""
    kept = note = None
    with suppress(OSError, ValueError, RecursionError):
        kept = (folder / PREVIOUS).read_bytes()
        note = json.loads(kept)
    links = note.get('links') if isinstance(note, dict) else None
    try:
        if links:  # The way back begins at the new numbers.
            write_json(folder / PREVIOUS, {**note, 'links': {item: {name: [list(places.get(tuple(now), now)), then] for name, (now, then) in moved.items()}
                                                            for item, moved in links.items()}})
        write_transcript(folder, rows)
        try:
            save_minutes()
        except BaseException:
            write_transcript(folder, current)
            raise
    except BaseException:
        if links:
            with suppress(OSError):
                (folder / PREVIOUS).write_bytes(kept)
        raise
    (folder / FRESH).unlink(missing_ok=True)


def exchange(folder, rows, *, later, move_minutes=lambda old, new, back: (new, None, lambda: None)):
    """Put these rows in place of the present text and keep that one. False when they say the same.

    `move_minutes` gives the rows with a place for every reference, the moves of references and what saves them.
    """
    current = load_utterances(folder / 'session.json') if (folder / 'session.json').exists() else []
    kept = was = None
    with suppress(OSError):
        kept = (folder / PREVIOUS).read_bytes()
    with suppress(ValueError, RecursionError):
        was = json.loads(kept) if kept is not None else None
    was = was if isinstance(was, dict) else {}
    if said(rows) == said(current):
        (folder / FRESH).unlink(missing_ok=True)
        return False
    if not later and (not rows or not any(row['words'] for row in rows) and any(row['words'] for row in current)):
        raise ValueError('no words')
    # If nobody has touched the speakers since, the earlier text returns exactly as it was.
    untouched = later and was.get('after') == digest(current)
    fresh = rows if untouched else with_speakers(rows, current)
    fresh, links, save_minutes = move_minutes(current, fresh, was.get('links') if rows == was.get('utterances') else None)
    if said(fresh) == said(current):  # Only what people have added was not heard again.
        (folder / FRESH).unlink(missing_ok=True)
        return False
    write_json(folder / FRESH, rows)  # Whatever happens below, both texts are on the disk.
    note = dict(version=1, later=later, after=digest(fresh), utterances=current, **({'links': links} if links else {}))
    try:
        write_json(folder / PREVIOUS, note)
        write_transcript(folder, fresh)
        try:
            save_minutes()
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
    if not later:
        settle_recovery(folder, note, unread=not current)
    (folder / FRESH).unlink(missing_ok=True)
    return True


def loss(folder):
    """What recovery could not read, in one line, or None when there was nothing like that."""
    names = {path.name for path in folder.glob(f'{KEPT}*')}
    with suppress(FileNotFoundError):
        names.add(hashlib.sha256((folder / RECOVERY).read_bytes()).hexdigest())
    return ' '.join(sorted(names)) or None


def settle_recovery(folder, kept, unread):
    """All the sound has been heard and the new text is on the disk: what recovery has lost before is in it again.

    Only now, as the last step: until then the sound may be the only copy of these words.
    """
    if unread and (folder / JOURNAL).exists():  # Nothing could be read in it. It stays, but it is not waited for.
        keep_journal(folder / JOURNAL, f"{KEPT}{hashlib.sha256((folder / JOURNAL).read_bytes()).hexdigest()[:32]}.jsonl")
    if found := loss(folder):
        write_json(folder / PREVIOUS, dict(kept, heard=found))


def is_heard(folder):
    """Was the present text made from all the sound after everything that recovery could not read?"""
    try:
        if getattr((folder / PREVIOUS).lstat(), 'st_file_attributes', 0) & AWAY:
            return False
        kept = read_json(folder / PREVIOUS)
        return not kept['later'] and 'heard' in kept and kept['heard'] == loss(folder)
    except (OSError, ValueError, KeyError, TypeError, RecursionError):
        return False
