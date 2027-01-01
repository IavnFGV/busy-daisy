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
CLOSING_S = 5  # For everything that came before the end of the channel, a start that hangs included.
# What a person has written or chosen is still saved after the end. Nothing else begins then: no deletion, no import, no request.
KEPT = frozenset(('rename_call', 'mark_call', 'rename_speaker', 'merge_speakers', 'assign_speaker', 'undo_speaker', 'mark_file_me',
                  'fix_text', 'settle_doubt', 'edit_minutes', 'edit_read_call', 'rename_project', 'create_project', 'add_to_project',
                  'remove_from_project', 'move_in_project', 'retry_save', 'dismiss_recovered', 'decline_vd', 'choose_model',
                  'tune_minutes', 'limit_spending', 'import_file', 'import_files'))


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
            try:
                write_all(self.channel, json.dumps(message, ensure_ascii=False).encode() + b'\n')
            except OSError:
                connected = False

    def close(self):
        self.messages.put(None)
        self.worker.join(5)  # A reader that has stopped reading must not keep us.


class Commands:
    """Runs commands one by one in their order, in a thread of its own. Those of AT_ONCE do not wait for the others."""

    def __init__(self, run, recording, refuse):
        """`recording()`: a call is going on. `refuse(request)` answers a start that comes while there is one already."""
        self.run, self.recording, self.refuse = run, recording, refuse
        self.changed = threading.Condition()
        self.waiting = deque()
        self.current = None  # (name, request), the same as in `waiting`.
        self.closed = False
        threading.Thread(target=self.work, name='commands', daemon=True).start()

    def take(self, request):
        name = request.get('command') if isinstance(request, dict) else None
        name = name if isinstance(name, str) else None
        if name == 'start' and self.second():
            # Left in the queue it would hold the stop behind it, or begin a new recording after that stop.
            return self.refuse(request)
        with self.changed:
            # A stop must not overtake its start, and the microphone must not be switched on before it is switched off.
            # So it goes right behind them, before anything slow that stands there.
            ahead = [place for place, (other, _) in enumerate(self.waiting, 1) if self.first(other)]
            direct = name in AT_ONCE and not ahead and not (self.current and self.first(self.current[0]))
            if not direct:
                place = (ahead[-1] if ahead else 0) if name in AT_ONCE else len(self.waiting)
                self.waiting.insert(place, (name, request))
                self.changed.notify_all()
        if direct:
            self.run(request)

    def second(self):
        with self.changed:
            if any(item and item[0] == 'start' for item in (self.current, *self.waiting)):
                return True
        return self.recording()

    @staticmethod
    def first(name):
        return name == 'start' or name in AT_ONCE

    def work(self):
        while True:
            with self.changed:
                self.current = None
                self.changed.notify_all()
                self.changed.wait_for(lambda: self.waiting or self.closed)
                if not self.waiting:
                    return
                self.current = self.waiting.popleft()
            self.run(self.current[1])

    def finish(self, stop_work):
        """The end of the channel. A start that is at work or next has been accepted: its call is opened, then `stop_work`
        ends and saves it. One that waits behind another command is dropped. Nothing that is slow or hangs holds the program:
        a start that has not opened its call in time will find the service closed."""
        end = time.monotonic() + CLOSING_S
        with self.changed:
            self.closed = True
            accepted = self.current or (self.waiting[0] if self.waiting else None)
            if accepted and accepted[0] == 'start':
                # The stop and the microphone that came after it still belong to it.
                tail = [item for item in self.waiting if item is not accepted]
                self.waiting = deque(([] if self.current else [accepted]) + self.saved(tail))
                self.changed.notify_all()
                while (accepted is self.current or accepted in self.waiting) and not self.recording() and time.monotonic() < end:
                    self.changed.wait(.05)  # Nobody tells us here that the call has begun.
            else:
                self.waiting = deque(self.saved(self.waiting))
                self.changed.notify_all()
        stop_work()
        with self.changed:
            self.changed.wait_for(lambda: not self.waiting and self.current is None, max(0, end - time.monotonic()))
            self.waiting.clear()

    @staticmethod
    def saved(items):
        return [item for item in items if item[0] in KEPT or item[0] in AT_ONCE]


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
        service.refresh_devices()
        commands = Commands(lambda request: answer(service, output, request), lambda: service.active,
                            lambda request: refuse_start(output, request))
        for line in lines:
            commands.take(parsed(line))
    finally:
        try:
            if commands is not None:
                commands.finish(service.stop_work)
        finally:
            service.close()
