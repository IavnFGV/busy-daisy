"""JSON Lines channel between the call service and the interface process, over stdin and stdout."""

from collections import deque
from concurrent.futures import Future
import json
from queue import SimpleQueue
import threading

from pipes import private_stdin, private_stdout, write_all
from service import CommandError
from words import say


# What a person must get at once: the recording ends, the microphone is off. None of these works with the saved recordings.
# All commands of the microphone are here, so that they keep their order among themselves.
AT_ONCE = frozenset(('stop', 'mute_mic', 'sync_mic', 'skip_mic_check', 'start_mic_check', 'answer_mic_check', 'cancel_mic_check'))
CLOSING_S = 5  # For the commands that came before the end of the channel.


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

    def __init__(self, run):
        self.run = run
        self.changed = threading.Condition()
        self.waiting = deque()
        self.current = None  # (name, request), the same as in `waiting`.
        self.closed = False
        threading.Thread(target=self.work, name='commands', daemon=True).start()

    def take(self, request):
        name = request.get('command') if isinstance(request, dict) else None
        name = name if isinstance(name, str) else None
        with self.changed:
            # A stop must not overtake its start, and the microphone must not be switched on before it is switched off.
            ahead = [self.current, *self.waiting] if self.current else self.waiting
            direct = name in AT_ONCE and not any(other == 'start' or other in AT_ONCE for other, _ in ahead)
            if not direct:
                self.waiting.append((name, request))
                self.changed.notify_all()
        if direct:
            self.run(request)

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

    def finish(self):
        """What has come is done, but a long command does not hold the program: after a while the rest is dropped."""
        with self.changed:
            self.closed = True
            self.changed.notify_all()
            self.changed.wait_for(lambda: not self.waiting and self.current is None, CLOSING_S)
            self.waiting.clear()
            # A call that is just being opened has to be closed by the service.
            self.changed.wait_for(lambda: self.current is None or self.current[0] != 'start')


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
        commands = Commands(lambda request: answer(service, output, request))
        for line in lines:
            commands.take(parsed(line))
    finally:
        try:
            service.stop_work()
            if commands is not None:
                commands.finish()
        finally:
            service.close()
