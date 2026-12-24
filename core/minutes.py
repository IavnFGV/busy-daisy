"""Minutes of a call: items, checking of what a model proposes, and edits by the user. No network or models here.

A model sees turns as lines "12 S1 | text". A turn is an utterance, or a part of it when two people share it.
An item never stores who spoke, only a reference [utterance, word offset], so corrected names show up by themselves.
"""

from contextlib import suppress
import re
from words import say


KINDS = dict(topic='T', point='P', question='Q', decision='D', action='A')
PLURALS = dict(topic='topics', point='points', question='questions', decision='decisions', action='actions')
EDITABLE = dict(topic=('text',), point=('text',), question=('text', 'answer'), decision=('text', 'cancelled'),
                action=('text', 'owner', 'due', 'cancelled'))
TEXT_MAX, NAME_MAX, SUMMARY_MAX = 500, 100, 1000
CODE = re.compile(r'\b[SN\u0421]\d{1,4}\b')  # In a Russian text a model may write S as the Cyrillic letter Es.
TURN = re.compile(r'(\d{1,9})(?::(\d{1,9}))?')


class Rejected(Exception):
    pass


def line(value, limit=TEXT_MAX):
    """One line of text or None. Line breaks would let a text pass for a part of the request."""
    if not isinstance(value, str):
        return None
    value = ' '.join(value.split())
    return value if len(value) <= limit else value[:limit - 1] + '…'


# Small models write "no value" as a word.
NOTHING = {'none', 'null', 'nil', 'n/a', 'na', '-', '?', 'unknown', 's?', '\u0441?'}


def given(value, limit=NAME_MAX):
    """An owner or a deadline as the model wrote it, or None when it means that there is none."""
    value = line(value, limit)
    return None if not value or value.lower() in NOTHING else value


def words(text):
    return set(re.findall(r'\w+', text.lower()))


def overlap(a, b):
    a, b = words(a), words(b)
    return len(a & b) / len(a | b) if a and b else 0


def spoken(utterance):
    return ' '.join(part['text'] for part in utterance['parts'] if part['text'])


def part_at(utterances, ref):
    """The part of a turn that now contains the word an item refers to."""
    parts = utterances[ref[0]]['parts']
    return next((part for part in reversed(parts) if part['offset'] <= ref[1]), parts[0])


def speaker_code(speaker):
    return f'S{speaker}' if speaker >= 0 else f'N{-speaker}'  # Negative numbers are people added by hand.


def codes(text):
    return [code.replace('\u0421', 'S') for code in CODE.findall(text)]


def voice(utterance, part):
    """A code for the speaker. Names entered by the user stay out of requests."""
    if utterance['track'] == 'mic':
        return 'S0'
    return 'S?' if part['speaker'] is None else speaker_code(part['speaker'])


def turn_name(ref):
    return f'{ref[0]}:{ref[1]}' if ref[1] else str(ref[0])


def turn_lines(key, utterance):
    return [f"{turn_name((key, part['offset']))} {voice(utterance, part)} | {line(part['text'], 100_000)}"
            for part in utterance['parts'] if part['text']]


class Voices:
    """Who said what at the moment of a request. Codes in the answer are read with these, even if labels changed since."""

    def __init__(self, utterances):
        self.said = {}
        for key in sorted(utterances, key=lambda k: (utterances[k]['parts'][0]['start'], k)):
            for part in utterances[key]['parts']:
                if part['text']:
                    self.said.setdefault(voice(utterances[key], part), []).append((part['start'], [key, part['offset']]))

    def nearest(self, code, start):
        """A turn of this speaker, better after the given moment: people accept a task after it is named."""
        turns = self.said.get(code)
        if not turns or code == 'S?':
            return None
        return min(turns, key=lambda turn: (turn[0] < start, abs(turn[0] - start)))[1]


def flat(result):
    """The answer to STORY as `Minutes.replace` takes it."""
    lists = {plural: [] for plural in PLURALS.values()}
    if not isinstance(result.get('topics'), list):
        raise Rejected('answer')
    for topic in result['topics']:
        rows = [row for row in topic['items'] if isinstance(row, dict)] if isinstance(topic, dict) and isinstance(topic.get('items'), list) else None
        if rows is None:
            raise Rejected('answer')
        lists['topics'].append(dict(text=topic.get('title'), summary=topic.get('summary'), turn=topic.get('turn')))
        for row in rows:
            if row.get('kind') in ('point', 'question', 'decision', 'action'):
                lists[PLURALS[row['kind']]].append(row)
    return lists


class Minutes:
    """`utterances` is the live {id: utterance} of the call, in the form the interface gets it."""

    def __init__(self, utterances):
        self.utterances = utterances
        self.items = []
        self.counts = dict.fromkeys(KINDS, 0)
        self.verdicts = []  # For the log: 'ok' or the reason, for each change of the last answer.

    # Files

    def stored(self):
        return dict(items=self.items, counts=self.counts)

    def restore(self, data):
        """Take the minutes from minutes.json. Raises Rejected if they cannot be understood."""
        try:
            source = data.get('source')
            items = [self.kept(x) for x in source['items']] if source else [self.shown(x) for x in data['items']]
            items = [x for x in items if x['ref'][0] in self.utterances]
            for x in items:
                kind, number = KINDS[x['kind']], int(x['id'][1:])
                if x['id'] != f'{kind}{number}':
                    raise ValueError
                self.counts[x['kind']] = max(self.counts[x['kind']], number, *(source['counts'][x['kind']],) if source else ())
            self.items = items
            self.view()
        except (KeyError, TypeError, ValueError, AttributeError, IndexError):
            self.items = []
            raise Rejected('file') from None

    def kept(self, item):
        """References to speech that is not there any more are dropped."""
        item = dict(item)
        for name in ('answer', 'cancelled', 'owner'):
            place = item[name]
            if place and place.get('ref') and place['ref'][0] not in self.utterances:
                item[name] = None if name == 'owner' else {**place, 'ref': None}
        return item

    def shown(self, x):
        """Version 0.3.0 saved only what it showed."""
        def ref(place):
            return None if place['utterance'] is None else [place['utterance'], place['offset']]

        owner = x['owner']
        if owner:
            spoke = owner['speaker'] is not None and Voices(self.utterances).nearest(speaker_code(owner['speaker']), 0)
            owner = dict(ref=spoke) if spoke else dict(name=owner['label'])
            if not spoke and x['owner']['speaker'] is not None:
                x = {**x, 'edited': sorted({*x['edited'], 'owner'})}  # The label of a person may be a name the user entered.
        return self.kept(dict(id=x['id'], kind=x['kind'], text=x['text'], heard=x['text'], ref=ref(x), owner=owner, due=x['due'],
                              answer=x['answer'] and dict(text=x['answer']['text'], ref=ref(x['answer'])),
                              cancelled=x['cancelled'] and dict(ref=ref(x['cancelled'])), edited=list(x['edited']), deleted=False))

    # Changes from a model

    def ref(self, value, shown):
        match = TURN.fullmatch(str(value)) if isinstance(value, (int, str)) and not isinstance(value, bool) else None
        if not match or int(match[1]) not in shown:
            raise Rejected('turn')
        return [int(match[1]), int(match[2] or 0)]

    def start(self, ref):
        return part_at(self.utterances, ref)['start']

    def owner(self, value, ref, voices):
        value = given(value)
        if not value:
            return None
        if CODE.fullmatch(value):
            found = voices.nearest(*codes(value), self.start(ref))
            return found and dict(ref=found)
        return dict(name=value)

    def same(self, item, kind, text, ref):
        """The same thing said again. An edited item is recognized by the model's own wording too."""
        if item['kind'] != kind:
            return False
        for known in (item['text'], item['heard']):
            if words(known) == words(text) and not item['cancelled']:
                return True
            if item['ref'][0] == ref[0] and overlap(known, text) >= 0.6:
                return True
        return False

    def removed(self, kind, text, ref):
        return any(item['deleted'] and item['kind'] == kind and (
            item['ref'][0] == ref[0] or max(overlap(item['text'], text), overlap(item['heard'], text)) >= 0.6)
            for item in self.items)

    def draft(self, kind, change, shown, voices):
        """A checked item without a number."""
        text = line(change.get('text'))
        if not isinstance(kind, str) or kind not in KINDS or not text:
            raise Rejected('item')
        ref = self.ref(change.get('turn'), shown)
        if self.removed(kind, text, ref):
            raise Rejected('removed')
        action = kind == 'action'
        return dict(id=None, kind=kind, text=text, heard=text, ref=ref, answer=None, cancelled=None,
                    summary=line(change.get('summary'), SUMMARY_MAX) or None if kind == 'topic' else None,
                    owner=self.owner(change.get('owner'), ref, voices) if action else None,
                    due=given(change.get('due')) if action else None, edited=[], deleted=False)

    def number(self, item):
        self.counts[item['kind']] += 1
        item['id'] = f"{KINDS[item['kind']]}{self.counts[item['kind']]}"

    def apply(self, changes, shown, voices):
        """Apply each valid change and return the reasons for the others. `shown` are the turns the model has seen."""
        rejected, asked = [], {}
        self.verdicts = []
        for change in changes:
            try:
                if not isinstance(change, dict):
                    raise Rejected('change')
                self.verdicts.append(self.change(change, shown, voices, asked) or 'ok')
            except Rejected as reason:
                rejected.append(str(reason))
                self.verdicts.append(str(reason))
        return rejected

    def change(self, change, shown, voices, asked):
        action = change.get('do')
        if isinstance(action, str) and action in KINDS:  # Models shorten "add a question" to "question".
            change, action = {**change, 'kind': action}, 'add'
        if action == 'add':
            item = self.draft(change.get('kind'), change, shown, voices)
            twin = next((x for x in self.items if not x['deleted'] and self.same(x, item['kind'], item['text'], item['ref'])), None)
            if item['kind'] == 'question':
                asked[tuple(item['ref'])] = twin or item
            if twin:
                raise Rejected('repeat')
            self.number(item)
            self.items.append(item)
            return
        if action not in ('answer', 'cancel', 'update'):
            raise Rejected('do')
        added = False
        item = next((x for x in self.items if x['id'] == change.get('id')), None)
        if action == 'answer' and item is None and (change.get('id') == 'new' or change.get('question_turn') is not None):
            asked_at = self.ref(change.get('question_turn'), shown)
            item = asked.get(tuple(asked_at))
            if item is None:
                # Small models often give the answer and forget to add its question first.
                self.ref(change.get('turn'), shown)
                if not line(change.get('text')):
                    raise Rejected('item')
                item, added = self.implied(change, asked_at, shown, voices)
                asked[tuple(asked_at)] = item
        if item is None or item['deleted']:
            raise Rejected('id')
        ref = self.ref(change.get('turn'), shown)
        if action == 'answer':
            fields = dict(answer=dict(text=line(change.get('text')), ref=ref))
            if not fields['answer']['text']:
                raise Rejected('item')
        elif action == 'cancel':
            fields = dict(cancelled=dict(ref=ref))
        else:
            fields = dict(text=line(change.get('text')), due=given(change.get('due')),
                          owner=self.owner(change.get('owner'), ref, voices))
            fields = {name: value for name, value in fields.items() if value}
        fields = {name: value for name, value in fields.items() if name in EDITABLE[item['kind']]}
        if not fields:
            raise Rejected('do')
        free = {name: value for name, value in fields.items() if name not in item['edited']}
        if not free:
            raise Rejected('edited')
        item.update(free)
        if 'text' in free:
            item['heard'] = fields['text']
        return 'ok, question added' if added else None

    def implied(self, change, ref, shown, voices):
        """The question of an answer that came alone: the model's words for it, or the turn where it was asked."""
        text = line(change.get('question')) or line(part_at(self.utterances, ref)['text'])
        item = self.draft('question', dict(text=text, turn=turn_name(ref)), shown, voices)
        twin = next((x for x in self.items if not x['deleted'] and self.same(x, 'question', item['text'], item['ref'])), None)
        if twin:
            return twin, False
        self.number(item)
        self.items.append(item)
        return item, True

    def replace(self, result, shown, voices, kinds=()):
        """Take the minutes made from the whole call. What the user did stays, and so does what the model could not see.
        With `kinds` the model was asked for these only, and the other items stay."""
        fresh, used, rejected = [], set(), []
        self.verdicts = []
        for kind, plural in PLURALS.items():
            if kinds and kind not in kinds:
                continue
            rows = result.get(plural, [] if kind == 'point' and not kinds else None)
            if not isinstance(rows, list):
                raise Rejected('answer')
            for row in rows:
                try:
                    if not isinstance(row, dict):
                        raise Rejected('change')
                    item = self.draft(kind, row, shown, voices)
                    self.complete(item, row, shown)
                    if any(self.same(x, kind, item['text'], item['ref']) for x in fresh):
                        raise Rejected('repeat')
                    old = self.counterpart(item, row.get('id'), used)
                    if old is not None:
                        used.add(old['id'])
                        item['id'] = old['id']
                        item.update({name: old[name] for name in ('edited', *old['edited'])})
                    fresh.append(item)
                    self.verdicts.append('ok')
                except Rejected as reason:
                    rejected.append(str(reason))
                    self.verdicts.append(str(reason))
        kept = [x for x in self.items if x['id'] not in used and (x['edited'] or x['deleted'] or x['ref'][0] not in shown
                                                              or kinds and x['kind'] not in kinds)]
        # An answer that lost most of the minutes is broken, not better.
        if 2 * len(self.vital(fresh + kept)) < len(self.vital(self.items)):
            raise Rejected('answer')
        for item in fresh:
            if item['id'] is None:
                self.number(item)
        self.items = fresh + kept
        return rejected

    def vital(self, items):
        return [x for x in items if x['kind'] not in ('topic', 'point') and not x['deleted']]

    def complete(self, item, row, shown):
        if item['kind'] == 'question' and isinstance(row.get('answer'), dict):
            text = line(row['answer'].get('text'))
            with suppress(Rejected):  # A question stays open if its answer points nowhere.
                item['answer'] = dict(text=text, ref=self.ref(row['answer'].get('turn'), shown)) if text else None
        if 'cancelled' in EDITABLE[item['kind']] and row.get('cancelled_at') is not None:
            item['cancelled'] = dict(ref=self.ref(row['cancelled_at'], shown))

    def counterpart(self, item, key, used):
        rest = [x for x in self.items if x['kind'] == item['kind'] and x['id'] not in used and not x['deleted']]
        return (next((x for x in rest if x['id'] == key), None)
                or next((x for x in rest if self.same(x, item['kind'], item['text'], item['ref'])), None))

    # Changes from the user

    def edit(self, key, fields):
        """The model never overwrites these fields again. Raises Rejected, returns whether anything changed."""
        item = next((x for x in self.items if x['id'] == key), None)
        if item is None:
            raise Rejected('id')
        fields = dict(fields)
        deleted = fields.pop('deleted', item['deleted'])
        if not isinstance(deleted, bool) or set(fields) - set(EDITABLE[item['kind']]):
            raise Rejected('field')
        values = {name: self.typed(name, value) for name, value in fields.items()}
        before = {name: item[name] for name in (*values, 'deleted')}
        values['deleted'] = deleted
        if values == before:
            return False
        item.update(values)
        item['edited'] = sorted({*item['edited'], *fields})
        return True

    def typed(self, name, value):
        """Check a value from the interface and bring it to the stored form."""
        if name == 'cancelled':
            if not isinstance(value, bool):
                raise Rejected('field')
            return dict(ref=None) if value else None
        if value is None and name != 'text':
            return None
        if name == 'owner':
            if not isinstance(value, dict) or set(value) not in ({'speaker'}, {'name'}):
                raise Rejected('field')
            if 'speaker' in value:
                speaker = value['speaker']
                known = speaker == 'me' or type(speaker) is int
                ref = Voices(self.utterances).nearest('S0' if speaker == 'me' else speaker_code(speaker), 0) if known else None
                if ref is None:
                    raise Rejected('speaker')
                return dict(ref=ref)
            value = value['name']
        text = ' '.join(value.split()) if isinstance(value, str) else ''
        if not text or len(text) > (TEXT_MAX if name in ('text', 'answer') else NAME_MAX):
            raise Rejected('field')
        return dict(text=text, ref=None) if name == 'answer' else dict(name=text) if name == 'owner' else text

    # Reading

    def code(self, ref):
        return voice(self.utterances[ref[0]], part_at(self.utterances, ref))

    def ordered(self):
        return sorted(self.items, key=lambda x: (self.start(x['ref']), x['ref'], x['kind'] != 'topic', x['id']))

    def prompt(self):
        """The minutes as a model sees them."""
        rows, gone = [], []
        for x in self.items:
            row = f"{x['id']} (turn {turn_name(x['ref'])}) {x['text']}"
            if x['deleted']:
                gone.append(f"- {x['kind']}: {x['text']}")
                continue
            if x['kind'] == 'action':
                # A name from the model was said aloud. One from the user stays here, and the model cannot change it.
                owner = x['owner'] and (self.code(x['owner']['ref']) if 'ref' in x['owner'] else 'owner' not in x['edited'] and x['owner']['name'])
                row += f" | owner {owner or '?'}, due {x['due']}"
            if x['cancelled']:
                row += ' | CANCELLED'
            elif x['kind'] == 'question':
                row += f" | ANSWERED: {x['answer']['text']}" if x['answer'] else ' | OPEN'
            rows.append(row)
        text = '\n'.join(rows) or '(empty)'
        return text + ('\n\nREMOVED BY THE USER, never add these again:\n' + '\n'.join(gone) if gone else '')

    def place(self, ref):
        if ref is None:
            return dict(utterance=None, offset=None, speaker=None, label=None)
        part = part_at(self.utterances, ref)
        return dict(utterance=ref[0], offset=ref[1], speaker=part['speaker'], label=part['label'])

    def names(self):
        """Present names for the speaker codes that a model has left in its texts, though it is told not to."""
        used = {code for x in self.items for text in (x['text'], x.get('summary'), x['due'], x['answer'] and x['answer']['text']) if text
                for code in codes(text)}
        names = {}
        if used:
            for utterance in self.utterances.values():
                for part in utterance['parts']:
                    names[voice(utterance, part)] = part['label']
            # The same letters may really have been said: then they are not a code.
            used -= {code for utterance in self.utterances.values() for code in codes(spoken(utterance))}
        return {code: names[code] for code in used if code in names}

    def view(self):
        """What the interface shows, with the present names."""
        result, names = [], self.names()

        def clear(text):
            return CODE.sub(lambda match: names.get(*codes(match[0]), match[0]), text) if text and names else text

        for x in self.ordered():
            if x['deleted']:
                continue
            owner = x['owner']
            if owner:
                place = self.place(owner.get('ref'))
                owner = dict(speaker=place['speaker'], label=owner.get('name') or place['label'])
            result.append(dict(id=x['id'], kind=x['kind'], text=clear(x['text']), summary=clear(x.get('summary')), **self.place(x['ref']), owner=owner, due=clear(x['due']),
                               answer=x['answer'] and dict(text=clear(x['answer']['text']), **self.place(x['answer']['ref'])),
                               cancelled=x['cancelled'] and self.place(x['cancelled']['ref']), edited=list(x['edited'])))
        return result


TITLES = (('topic', say('Темы', 'Topics')), ('point', say('Основные моменты', 'Main points')), ('question', say('Вопросы', 'Questions')), ('decision', say('Решения', 'Decisions')), ('action', say('Поручения', 'Tasks')))


def as_text(view, start):
    """A readable file. `start(utterance, offset)` gives the moment in seconds."""
    blocks = []
    for kind, title in TITLES:
        rows = []
        for x in view:
            if x['kind'] != kind:
                continue
            at = int(start(x['utterance'], x['offset']))
            row = f"- [{at // 60:02}:{at % 60:02}] {x['text']}"
            if kind == 'question':
                row += f" — {x['answer']['text']}" if x['answer'] else say(' — ответа нет', ' — no answer')
            if x['owner']:
                row += f" — {x['owner']['label']}"
            if x['due']:
                row += say(f", срок: {x['due']}", f', due: {x["due"]}')
            rows.append(row + (say(' (отменено)', ' (cancelled)') if x['cancelled'] else '') + (f"\n  {x['summary']}" if x['summary'] else ''))
        if rows:
            blocks.append(f'{title}\n' + '\n'.join(rows) + '\n')
    return '\n'.join(blocks) or say('Протокол пуст.\n', 'The minutes are empty.\n')
