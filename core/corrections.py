"""What a person has corrected in the text. The words of the model are never changed: a correction lies beside its word.

A word of session.json may carry `fixed`: what to show instead of it, '' when it was crossed out. A phrase without words
carries `fixed` itself. So a correction survives any new division between speakers, and the heard text can always return.
"""

from difflib import SequenceMatcher


def shown_text(row):
    """The text of a part for a person."""
    if not row.get('words'):
        return row.get('fixed') or row['text']
    if not any('fixed' in word for word in row['words']):
        return row['text']
    # A part whose words are all crossed out shows what was heard: speech never vanishes silently.
    return ' '.join(filter(None, (word.get('fixed', word['text']) for word in row['words']))) or row['text']


def is_fixed(row):
    # A heard word that a person has confirmed carries itself.
    return 'fixed' in row or any(word.get('fixed', word['text']) != word['text'] for word in row.get('words') or ())


def corrections(words, text):
    """{index of a word: what to show there} for a phrase that was heard as `words` and must read as `text`."""
    heard, wanted, result = [word['text'] for word in words], text.split(), {}
    for kind, a, b, c, d in SequenceMatcher(None, heard, wanted, autojunk=False).get_opcodes():
        if kind == 'equal':
            continue
        if kind == 'insert':  # New words stay with the one before them, at the very beginning with the one after.
            near = a - 1 if a else 0
            said = result.get(near, heard[near])
            result[near] = ' '.join([said, *wanted[c:d]] if a else [*wanted[c:d], said])
            continue
        for index in range(a, b):
            last = index == b - 1
            result[index] = ' '.join(wanted[c + index - a:d if last else c + index - a + 1])
    return result


def taken(parts):
    """The corrections of saved parts, by the word index inside their utterance."""
    result, offset = {}, 0
    for part in parts:
        if part['words']:
            result.update((offset + index, word['fixed']) for index, word in enumerate(part['words']) if 'fixed' in word)
        elif part.get('fixed'):
            result[offset] = part['fixed']
        offset += max(1, len(part['words']))
    return result


def bare(part):
    """The part as the model gave it."""
    part = {key: value for key, value in part.items() if key != 'fixed'}
    if any('fixed' in word for word in part['words']):
        part['words'] = [{key: value for key, value in word.items() if key != 'fixed'} for word in part['words']]
    return part


def applied(parts, fixes):
    """The same parts with the corrections of their utterance."""
    if not fixes:
        return parts
    result, offset = [], 0
    for part in parts:
        size = max(1, len(part['words']))
        mine = {index - offset: fixes[index] for index in range(offset, offset + size) if index in fixes}
        offset += size
        if mine and part['words']:
            part = {**part, 'words': [{**word, 'fixed': mine[index]} if index in mine else word
                                      for index, word in enumerate(part['words'])]}
        elif mine:
            part = {**part, 'fixed': mine[0]}
        result.append(part)
    return result
