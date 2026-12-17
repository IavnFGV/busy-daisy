"""What the user has chosen for the minutes, and what the clouds have cost this month. No texts, keys or names of calls.

One file for all copies of the program. It is read again every time: another copy may have changed it.
"""

from contextlib import contextmanager, suppress
import json
import os
import threading
import time
from uuid import uuid4


EVERY = (60, 120, 300)
DETAILS = ('short', 'usual', 'full')
LIMIT_MAX = 10_000
COUNT_MAX = 10 ** 9  # The window keeps it in 32 bits.


def amount(value):
    return isinstance(value, (int, float)) and not isinstance(value, bool) and 0 <= value <= 1e12


def this_month():
    return time.strftime('%Y-%m')


class Options:
    """`load` and `change` raise OSError or ValueError. Unreadable numbers never pass for "nothing spent" or "no limit"."""

    def __init__(self, path=None, month=this_month):
        self.path, self.month = path, month
        self.lock = threading.RLock()
        self.memory = {}
        self.unsaved = [0.0, 0]  # Spent, but the disk did not take it yet.
        self.unsaved_month = month()

    def load(self):
        with self.lock:
            if self.path is None:
                return dict(self.memory)
            try:
                data = json.loads(self.path.read_text(encoding='utf-8'))
            except FileNotFoundError:
                return {}
            if (not isinstance(data, dict) or not amount(data.get('spent_usd', 0)) or type(data.get('unpriced', 0)) is not int or not 0 <= data.get('unpriced', 0) <= COUNT_MAX
                    or not (data.get('limit_usd') is None or amount(data['limit_usd'])) or not isinstance(data.get('month', ''), str)):
                raise ValueError('minutes options')
            return data

    @contextmanager
    def alone(self):
        """Other copies of the program wait, or one of two expenses would be lost."""
        with self.lock:
            if self.path is None or os.name != 'nt':
                yield
                return
            import msvcrt
            self.path.parent.mkdir(parents=True, exist_ok=True)
            with self.path.with_name(f'{self.path.name}.lock').open('a+b') as handle:
                for left in range(40, -1, -1):
                    handle.seek(0)
                    try:
                        msvcrt.locking(handle.fileno(), msvcrt.LK_NBLCK, 1)
                        break
                    except OSError:
                        if not left:
                            raise
                        time.sleep(0.05)
                try:
                    yield
                finally:
                    handle.seek(0)
                    msvcrt.locking(handle.fileno(), msvcrt.LK_UNLCK, 1)

    def write(self, data):
        if self.path is None:
            self.memory = data
            return
        self.path.parent.mkdir(parents=True, exist_ok=True)
        part = self.path.with_name(f'{self.path.name}.{uuid4().hex}.part')
        try:
            with part.open('w', encoding='utf-8') as file:
                json.dump(data, file, ensure_ascii=False, indent=2)
                file.flush()
                os.fsync(file.fileno())
            for left in range(5, -1, -1):
                try:
                    part.replace(self.path)
                    return
                except PermissionError:  # Another copy is reading it just now.
                    if not left:
                        raise
                    time.sleep(0.02)
        finally:
            with suppress(OSError):
                part.unlink(missing_ok=True)

    def change(self, fresh=False, edit=None, **fields):
        """`fresh` starts over when the file cannot be understood. `edit(data)` returns fields that depend on the present ones."""
        with self.alone():
            try:
                data = self.load()
            except ValueError:
                if not fresh:
                    raise
                data = {}
            self.write({**data, **fields, **(edit(data) if edit else {})})

    # Money

    def counted(self, data, month=None):
        """Dollars of this month and the number of requests whose price is unknown."""
        month = month or self.month()
        usd, unpriced = (data.get('spent_usd', 0), data.get('unpriced', 0)) if data.get('month') == month else (0, 0)
        if self.unsaved_month == month:
            usd, unpriced = usd + self.unsaved[0], unpriced + self.unsaved[1]
        return usd, min(unpriced, COUNT_MAX)

    def spend(self, usd):
        """None: the price is unknown. After a failed write the amount stays in memory and goes with the next one."""
        with self.lock:
            month = self.month()
            if self.unsaved_month != month:
                self.unsaved, self.unsaved_month = [0.0, 0], month
            self.unsaved[0 if usd is not None else 1] += 1 if usd is None else usd
            with self.alone():
                data = self.load()
                # The month may have ended during the wait. The new one takes the expense, or it would be in neither.
                month = self.unsaved_month = self.month()
                total, unpriced = self.counted(data, month)
                self.write({**data, 'month': month, 'spent_usd': round(total, 6), 'unpriced': unpriced})
                self.unsaved = [0.0, 0]

    def state(self):
        """For the interface. `spent_usd` is None when the file cannot be read."""
        try:
            data = self.load()
        except (OSError, ValueError):
            return dict(every_s=EVERY[1], detail=DETAILS[1], limit_usd=None, spent_usd=None, unpriced=0)
        usd, unpriced = self.counted(data)
        every, detail = data.get('every_s'), data.get('detail')
        return dict(every_s=EVERY[EVERY.index(every)] if every in EVERY else EVERY[1], detail=detail if detail in DETAILS else DETAILS[1],
                    limit_usd=data.get('limit_usd'), spent_usd=round(usd, 6), unpriced=unpriced)
