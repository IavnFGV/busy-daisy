"""The text of a saved recording as a file for other programs: subtitles SRT and VTT, Markdown."""

from corrections import shown_text
from diarization import default_speaker
from recognition_status import is_incomplete, is_unheard
from words import say

KINDS = ('srt', 'vtt', 'md')
LINE = 42  # Letters: the usual width of subtitles.
CUE = 2 * LINE
LONGEST_S = 6.0
PAUSE_S = 0.8
SHORTEST_S = 1.0
SENTENCE = '.!?…'


def pieces(row):
    """(text, start, end) of every shown word. Only the times of the model are exact; inside a correction they are shared out."""
    start, end = row['start'], row['end'] if row['end'] is not None else row['start'] + SHORTEST_S
    words = row['words'] or [dict(text=row['text'], start=start, end=end, **({'fixed': row['fixed']} if row.get('fixed') else {}))]
    if not shown_text({**row, 'words': words}):
        return [(unheard(row), start, min(end, start + LONGEST_S) if is_unheard(row) else end)]  # Not on the screen for the whole place.
    result = []
    crossed_out = not any(word.get('fixed', word['text']) for word in words)
    for number, word in enumerate(words):
        said = (word['text'] if crossed_out else word.get('fixed', word['text'])).split()
        begin = word['start']
        finish = word['end'] if word['end'] is not None else words[number + 1]['start'] if number + 1 < len(words) else end
        finish = max(begin, finish)
        letters, passed = sum(map(len, said)) or 1, 0
        for part in said:
            at = begin + (finish - begin) * passed / letters
            passed += len(part)
            result.append((part, at, begin + (finish - begin) * passed / letters))
    return result


def unheard(row):
    return str(say('core.export.unheard-until', end=clock(row['end'])) if is_unheard(row) else say('core.export.unheard'))


def partial_note(row):
    return str(say('core.export.incomplete')) if is_incomplete(row) and shown_text(row) else ''


def cues(rows):
    """Short lines on the screen: dict(start, end, text, speaker), by time."""
    result = []
    for row in rows:
        first = len(result)
        line = []

        def close():
            if line:
                result.append(dict(start=line[0][1], end=line[-1][2], text=' '.join(part[0] for part in line), speaker=row['speaker']))
                line.clear()

        for part in pieces(row):
            if line:
                length = sum(len(said[0]) + 1 for said in line)
                if (length + len(part[0]) > CUE or part[2] - line[0][1] > LONGEST_S or part[1] - line[-1][2] > PAUSE_S
                        or line[-1][0][-1] in SENTENCE and length > LINE):
                    close()
            line.append(part)
        close()
        # Attach the note before sorting, without changing word groups or times.
        if len(result) > first:
            result[-1]['note'] = partial_note(row)
    result.sort(key=lambda cue: (cue['start'], cue['end']))
    for cue, following in zip(result, [*result[1:], None]):
        if cue['end'] - cue['start'] < SHORTEST_S:  # Long enough to be read, unless somebody speaks already.
            until = cue['start'] + SHORTEST_S
            cue['end'] = max(cue['end'], min(until, following['start']) if following else until)
    return result


def wrapped(text):
    """Two lines of similar length, the way subtitles are read."""
    if len(text) <= LINE:
        return text
    spaces = [index for index, letter in enumerate(text) if letter == ' ']
    if not spaces:
        return text
    middle = min(spaces, key=lambda index: abs(index - len(text) / 2))
    return f'{text[:middle]}\n{text[middle + 1:]}'


def stamp(seconds, dot):
    thousandths = round(max(0, seconds) * 1000)
    return (f'{thousandths // 3_600_000:02}:{thousandths // 60_000 % 60:02}:{thousandths // 1000 % 60:02}'
            f'{dot}{thousandths % 1000:03}')


def clock(seconds):
    seconds = int(seconds)
    return f'{seconds // 3600}:{seconds // 60 % 60:02}:{seconds % 60:02}' if seconds >= 3600 else f'{seconds // 60}:{seconds % 60:02}'


def export(rows, kind, title, lacks=None):
    """`lacks` is what is known to be missing from the whole text."""
    rows = [{**default_speaker(row), **row} for row in rows]
    several = len({row['speaker'] for row in rows}) > 1
    if kind == 'md':
        lines = [f'# {title}', '']
        if lacks:
            lines += [f'*{lacks}*', '']
        for number, row in enumerate(rows):
            if not number or rows[number - 1]['speaker'] != row['speaker']:
                lines += [f"**{row['speaker']}** · {clock(row['start'])}", '']
            text = shown_text(row) or f'*{unheard(row)}*'
            if note := partial_note(row):
                text += f' {note}'
            lines += [text, '']
        return '\n'.join(lines)
    lines, before = ['WEBVTT', ''] if kind == 'vtt' else [], None
    for number, cue in enumerate(cues(rows), 1):
        dot = '.' if kind == 'vtt' else ','
        text = cue['text']
        if kind == 'vtt':
            text = wrapped(text).replace('&', '&amp;').replace('<', '&lt;').replace('>', '&gt;')
            if several:
                name = cue['speaker'].replace('&', '&amp;').replace('<', '').replace('>', '')
                text = f'<v {name}>{text}'
        else:
            text = wrapped(f"{cue['speaker']}: {text}" if several and cue['speaker'] != before else text)
        if note := cue.get('note'):
            text += f'\n{note}'
        before = cue['speaker']
        lines += [str(number), f"{stamp(cue['start'], dot)} --> {stamp(cue['end'], dot)}", text, '']
    return '\n'.join(lines)
