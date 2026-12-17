"""Notices that the microphone icon is wrong and helps to put it right.

Rules only: no threads, devices or clock here. The service tells what Windows, the headset and the sound say, and the
time. Nothing here switches the microphone, only the icon changes. Everything lives until the end of the call.
"""

LOUD_MIC, LOUD_FOR = 0.1, 0.5
HEARD_FOR = 5  # People pause between phrases, the warning must not blink.
ASKS = FAILS = 2
STEPS = 4
SETTLE, SETTLE_MAX = 0.7, 2  # The headset tells about a press half a second later.
ABANDONED = 120


class Step:
    def __init__(self):
        self.presses, self.windows, self.changes = 0, False, {}
        self.lamp = self.answered = self.raw = None

    @property
    def seen(self):
        return 'field' if self.changes else 'windows' if self.windows else 'press' if self.presses else 'nothing'


class Run:
    """The short check: the user presses the button four times and says whether the lamp of a muted microphone is lit."""

    def __init__(self, now, asked):
        self.steps, self.asked, self.outcome, self.touched = [Step()], asked, None, now

    def field(self):
        """The one that changes together with the lamp, and whether it is lit the other way round."""
        lamps = [step.lamp for step in self.steps]
        for key in sorted({key for step in self.steps for key in step.changes}):
            value = next(step.changes[key][0] for step in self.steps if key in step.changes)
            values = [value := step.changes[key][1] if key in step.changes else value for step in self.steps]
            for inverted in (False, True):
                if values == [lamp != inverted for lamp in lamps]:
                    return key, inverted
        return None

    def conclude(self):
        lamps = [step.lamp for step in self.steps]
        both = len(set(lamps)) == 2
        if both and all(step.raw == step.lamp for step in self.steps):
            return 'works', None
        if both and (field := self.field()):
            return 'field', field
        if all(step.presses == 1 for step in self.steps) and all(a != b for a, b in zip(lamps, lamps[1:])):
            return 'presses', None
        return 'nothing' if all(step.seen == 'nothing' for step in self.steps) else 'unclear', None

    def state(self):
        last = self.steps[-1]
        return dict(step=len(self.steps), steps=STEPS, seen=[step.seen for step in self.steps],
                    reading=self.outcome is None and last.lamp is not None, outcome=self.outcome)


class MicCheck:
    """`log(event, details)` gets what is worth keeping in the journal."""

    def __init__(self, log=lambda event, details: None):
        self.log = log
        self.raw = None  # What the program would show without this check.
        self.own = None  # What the user or a found signal says instead.
        self.follow = None  # ('presses', None) or ('field', (key, inverted)), found by the check.
        self.doubt = self.ask = self.run = None
        self.loud_since, self.heard_at = None, 0
        self.pressing = self.chosen = self.logged = False
        self.declined = self.unreliable = self.trusted = False
        self.asked = self.failed = 0

    @property
    def muted(self):
        if self.raw is None or self.doubt:
            return None
        return self.raw if self.own is None else self.own

    @property
    def checking(self):
        return self.run is not None and self.run.outcome is None

    @property
    def apart(self):
        """Windows may already say what the user asks for, while the microphone does not."""
        return self.doubt is not None or self.muted != self.raw

    def state(self):
        return dict(muted=self.muted, doubt=self.doubt, unreliable=self.unreliable, ask=self.ask,
                    check=self.run and self.run.state())

    def calm(self):
        self.doubt = self.ask = self.loud_since = None

    # What happens by itself

    def look(self, raw, now, pressing=False):
        """Called about ten times a second."""
        before, self.raw, self.pressing = self.raw, raw, pressing
        if raw is None:
            if before is not None:
                self.lose()
        elif before is not None and raw != before:
            self.loud_since = None
            if self.checking:
                self.run.steps[-1].windows = True
            if self.follow is None:
                self.own = None
                if not self.unreliable:
                    self.calm()
        if self.checking:
            self.go_on(now)

    def lose(self):
        """The headset is gone or has come back, so what was found about it means nothing."""
        self.cancel('unplugged')
        self.calm()
        self.own = self.follow = None

    def tell(self, event, details):
        """An event of the headset."""
        if event == 'chosen':
            if self.chosen:
                self.lose()
            self.chosen = True
        elif event == 'changed' and self.follow is not None:
            self.own = details['windows_after']
            self.calm()
        elif event == 'pressed':
            changes = {(c['collection'], c['page'], c['report'], c['usage']): (c['before'], c['after'])
                       for c in details['changes']}
            if self.checking:
                step = self.run.steps[-1]
                step.presses += 1
                step.changes.update({key: (step.changes.get(key, pair)[0], pair[1]) for key, pair in changes.items()})
            if self.follow is None:
                return
            kind, field = self.follow
            windows = details['windows_before'], details['windows_after']
            if kind == 'field' and field[0] in changes:
                self.own = changes[field[0]][1] != field[1]
                self.calm()
            elif kind == 'presses' and (details['windows_followed'] is not None or None in windows):
                # Otherwise the ring was clicked meanwhile, and it has the last word.
                self.own = not self.own
                self.calm()

    def switched(self, muted):
        """The user has switched the microphone in the program. That is certain in any state."""
        if self.checking:
            self.cancel('switched')
        self.own = muted if self.follow is not None else None
        self.calm()

    def hear(self, level, now):
        if level < LOUD_MIC or self.pressing:
            self.loud_since = None
        elif self.loud_since is None:
            self.loud_since = now
        loud = self.loud_since is not None and now - self.loud_since > LOUD_FOR
        if loud and (self.doubt or self.muted):
            self.heard_at = now
            if not self.doubt:
                self.mismatch()
        if self.doubt:
            self.doubt = 'heard' if now - self.heard_at < HEARD_FOR else 'unknown'

    def mismatch(self):
        if not self.logged:
            self.logged = True
            self.log('heard_while_off', {})
        self.doubt, self.own = 'heard', None if self.follow is None else False
        if self.checking:
            return
        self.run = None
        self.failed += self.trusted
        if self.follow is not None or self.failed >= FAILS or self.asked >= ASKS:
            self.give_up()
        elif not self.declined:
            self.ask = 'again' if self.asked else 'first'
            self.asked += 1
        self.trusted = False

    def give_up(self):
        if not self.unreliable:
            self.log('check', dict(outcome='gave_up'))
        self.unreliable, self.follow = True, None

    # What the user says. False: there was nothing to answer any more.

    def sync(self):
        """The microphone is on."""
        if self.ask is None:
            return False
        self.calm()
        self.own, self.trusted = False, True
        self.log('check', dict(outcome='answered'))
        return True

    def decline(self):
        if self.ask is None:
            return False
        self.ask, self.declined = None, True
        self.log('check', dict(outcome='declined'))
        return True

    def start(self, now):
        if self.checking:
            return False
        self.run, self.ask = Run(now, asked=self.ask is not None), None
        return True

    def answer(self, lamp, now):
        step = self.run.steps[-1]
        if step.lamp is not None:
            return False
        step.lamp, step.answered, self.run.touched = lamp, now, now
        return True

    def cancel(self, reason='user'):
        """Also puts away a shown result."""
        if self.run is None:
            return False
        if self.checking:
            self.log('check', self.report('cancelled', reason=reason))
        self.run = None
        return True

    def go_on(self, now):
        step = self.run.steps[-1]
        if step.lamp is None:
            if now - self.run.touched > ABANDONED:
                self.cancel('abandoned')
            return
        waited = now - step.answered
        if waited < SETTLE or self.pressing and waited < SETTLE_MAX:
            return
        step.raw = self.raw
        if len(self.run.steps) < STEPS:
            self.run.steps.append(Step())
            return
        outcome, field = self.run.conclude()
        self.run.outcome = outcome
        self.log('check', self.report(outcome, field))
        self.calm()
        self.own = self.follow = None
        self.unreliable = outcome in ('nothing', 'unclear')
        self.trusted = not self.unreliable
        if self.unreliable:
            self.doubt, self.heard_at = 'unknown', now - HEARD_FOR
        elif outcome != 'works':
            self.follow, self.own = (outcome, field), step.lamp

    def report(self, outcome, field=None, **more):
        """Only what the headset did and the answers: no sound, names or paths."""
        result = dict(outcome=outcome, asked=self.run.asked, **more, steps=[
            dict(lamp=step.lamp, shown=step.raw, presses=step.presses, windows=step.windows, fields=len(step.changes))
            for step in self.run.steps if step.lamp is not None])
        if field:
            (collection, page, report, usage), inverted = field
            result['field'] = dict(collection=collection, page=page, report=report, usage=usage, inverted=inverted)
        return result
