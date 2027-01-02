"""JSON Lines channel between the call service and the interface process, over stdin and stdout."""

from collections import deque
from concurrent.futures import Future
import json
from queue import SimpleQueue
import threading
import time

from pipes import private_stdin, private_stdout, write_all
from service import CommandError
from words import say


# What a person must get at once: the recording ends, the microphone is off. None of these works with the saved recordings.
# All commands of the microphone are here, so that they keep their order among themselves.
AT_ONCE = frozenset(('stop', 'mute_mic', 'sync_mic', 'skip_mic_check', 'start_mic_check', 'answer_mic_check', 'cancel_mic_check'))
STOP_S = 1  # A stop lets the microphone be switched first, as it was asked, but no longer than that.
CLOSING_S = 5  # For everything that came before the end of the channel, a start that hangs included.
# What a person has written or chosen is still saved after the end. Nothing else begins then: no deletion, no import, no request.
KEPT = frozenset(('rename_call', 'mark_call', 'rename_speaker', 'merge_speakers', 'assign_speaker', 'undo_speaker', 'mark_file_me',
                  'fix_text', 'settle_doubt', 'edit_minutes', 'edit_read_call', 'rename_project', 'create_project', 'add_to_project',
                  'remove_from_project', 'move_in_project', 'retry_save', 'dismiss_recovered', 'decline_vd', 'choose_model',
                  'tune_minutes', 'limit_spending', 'import_file', 'import_files'))


# What the core sends. Only these names go to the journal: any other may be damaged itself, or hold words of a call.
TYPES = frozenset(('snapshot', 'session_started', 'session', 'session_closed', 'calls', 'call_updated', 'file_job', 'file_jobs', 'file_linked',
                   'vd_import', 'utterance', 'draft', 'meter', 'devices', 'recordings', 'recovered', 'sound_waiting', 'microphone', 'microphone_log',
                   'outside_log', 'notices', 'minutes_models', 'minutes_options', 'minutes_queue', 'work', 'reply'))


def encoded(message, plain=False):
    return json.dumps(message, ensure_ascii=plain).encode() + b'\n'


def written(message):
    """The lines for one message. One that cannot be written, as with half of an emoji in it, must not end the thread:
    it is left out, and only the kind of the error is told. A command still gets its answer."""
    try:
        return [encoded(message)]
    except Exception as error:
        trouble = type(error).__name__
    kind = message.get('type') if isinstance(message, dict) else None
    kind = kind if isinstance(kind, str) and kind in TYPES else 'unknown'
    lines = []
    if kind == 'reply':
        number = message.get('id')
        number = number if isinstance(number, (int, float, str)) else None  # The window numbers its commands, anything else is a mistake.
        fields = dict(ok=False, error=dict(code='internal', message=say('core.command.internal-error', error=trouble)))
        lines.append(encoded(dict(type='reply', id=number, **fields), plain=True))  # Halves in it are as they came.
    return [*lines, encoded(dict(type='outside_log', operation='core_output', who=kind, outcome=trouble, ms=0, size=None))]


class Output:
    def __init__(self, channel):
        self.channel = channel
        self.messages = SimpleQueue()
        self.worker = threading.Thread(target=self.write, name='stdout', daemon=True)
        self.worker.start()

    def __call__(self, message):
        self.messages.put(message)

    def write(self):
        connected = True
        while (message := self.messages.get()) is not None:
            if not connected:
                continue
            lines = written(message)  # Apart from the writing: a message that is wrong does not mean a closed channel.
            try:
                for line in lines:
                    write_all(self.channel, line)
            except (OSError, ValueError):  # ValueError: the file is closed already.
                connected = False

    def close(self):
        self.messages.put(None)
        self.worker.join(5)  # A reader that has stopped reading must not keep us.


class Item:
    def __init__(self, name, request):
        self.name, self.request = name, request
        self.lane = 'stop' if name == 'stop' else 'microphone' if name in AT_ONCE else 'rest'
        self.since = None  # A stop: when it was first seen that there is something to end.


class Commands:
    """Three lanes, each with a thread of its own: the stop, the microphone, all the rest. In a lane the order is kept.

    A start and what is asked about its call keep their order, too. But nothing holds a stop once the recording goes on.
    """

    def __init__(self, run, recording, refuse):
        """`recording()`: a call is going on. `refuse(request)` answers a start that comes while there is one already."""
        self.run, self.recording, self.refuse = run, recording, refuse
        self.changed = threading.Condition()
        self.items = []  # In the order they came: those that wait and those at work.
        self.working = {}  # Lane: its item.
        self.closed = False
        for lane in ('stop', 'microphone', 'rest'):
            threading.Thread(target=self.work, args=(lane,), name=f'commands, {lane}', daemon=True).start()

    def take(self, request):
        name = request.get('command') if isinstance(request, dict) else None
        item = Item(name if isinstance(name, str) else None, request)
        if item.name == 'start' and self.second():
            # Left in the queue it would begin a new recording after the stop that follows it.
            return self.refuse(request)
        with self.changed:
            self.items.append(item)
            self.changed.notify_all()

    def begin(self, action):
        """Work of our own, before the commands. A device may not answer, and the channel must be read meanwhile."""
        with self.changed:
            self.items.append(Item(None, action))
            self.changed.notify_all()

    def second(self):
        with self.changed:
            if any(item.name == 'start' for item in self.items):
                return True
        return self.recording()

    def next(self, lane):
        """The first of the lane, or None while it has to wait."""
        place = next((place for place, item in enumerate(self.items) if item.lane == lane), None)
        if place is None:
            return None
        item = self.items[place]
        if item.name != 'start' and lane == 'rest':
            return item
        # A stop must not overtake its start, and the microphone must not be switched on before it is switched off.
        if not any(other.name == 'start' or other.lane != 'rest' for other in self.items[:place]):
            return item
        if lane == 'stop' and self.recording():  # The start or the microphone may hang: the call ends without them.
            item.since = item.since or time.monotonic()
            if time.monotonic() - item.since >= STOP_S:
                return item
        return None

    def work(self, lane):
        while True:
            with self.changed:
                while (item := self.next(lane)) is None:
                    waiting = any(other.lane == lane for other in self.items)
                    if self.closed and not waiting:
                        return
                    self.changed.wait(.05 if waiting and lane == 'stop' else None)  # Nobody tells us that the call has begun.
                self.working[lane] = item
            item.request() if callable(item.request) else self.run(item.request)
            with self.changed:
                del self.working[lane]
                if item in self.items:
                    self.items.remove(item)
                self.changed.notify_all()

    def finish(self, stop_work):
        """The end of the channel. A start that is at work or next has been accepted: its call is opened, then `stop_work`
        ends and saves it. One that waits behind another command is dropped. Nothing that is slow or hangs holds the program:
        a start that has not opened its call in time will find the service closed."""
        end = time.monotonic() + CLOSING_S
        with self.changed:
            self.closed = True
            accepted = next((item for item in self.items if item.lane == 'rest' and not callable(item.request)), None)
            accepted = accepted if accepted and accepted.name == 'start' else None
            # The stop and the microphone that came after it still belong to it.
            self.items = [item for item in self.items if item is accepted or item in self.working.values()
                          or item.name in KEPT or item.name in AT_ONCE or callable(item.request)]
            self.changed.notify_all()
            while accepted in self.items and not self.recording() and time.monotonic() < end:
                self.changed.wait(.05)
        stop_work()
        with self.changed:
            self.changed.wait_for(lambda: not self.items, max(0, end - time.monotonic()))
            self.items = list(self.working.values())
            self.changed.notify_all()


def outcome(get):
    """The fields of a reply."""
    try:
        result = get()
        return dict(ok=True, **result) if isinstance(result, dict) else dict(ok=True, changed=result)
    except CommandError as error:
        return dict(ok=False, error=dict(code=error.code, message=str(error)))
    except (ValueError, KeyError, TypeError):
        return dict(ok=False, error=dict(code='bad_request', message=say('core.command.wrong-request')))
    except Exception as error:
        return dict(ok=False, error=dict(code='internal', message=say('core.command.internal-error', error=type(error).__name__)))


def answer(service, output, request):
    """A command that works on in its own thread gives a Future: the reply with its number comes when it is over."""
    number = request.get('id') if isinstance(request, dict) else None
    later = None

    def run():
        nonlocal later
        request['id']  # Required.
        result = service.command(request['command'], request.get('args', {}))
        later = result if isinstance(result, Future) else None
        return None if later else result

    fields = outcome(run)
    if later is None:
        output(dict(type='reply', id=number, **fields))
    else:
        later.add_done_callback(lambda done: output(dict(type='reply', id=number, **outcome(done.result))))


def refuse_start(output, request):
    def refused():
        raise CommandError('busy', say('core.record.already-going'))
    output(dict(type='reply', id=request.get('id'), **outcome(refused)))


def parsed(line):
    try:
        return json.loads(line)
    except (ValueError, RecursionError):
        return None  # Answered as a wrong request, in its turn.


def serve(service, output, lines):
    """Run commands until the interface closes the channel, then save the call."""
    commands = None
    try:
        service.snapshot()
        commands = Commands(lambda request: answer(service, output, request), lambda: service.active,
                            lambda request: refuse_start(output, request))
        commands.begin(service.refresh_devices)
        for line in lines:
            commands.take(parsed(line))
    finally:
        try:
            if commands is not None:
                commands.finish(service.stop_work)
        finally:
            service.close()
