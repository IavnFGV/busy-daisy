"""JSON Lines channel between the call service and the interface process, over stdin and stdout."""

import json
from queue import SimpleQueue
import threading

from pipes import private_stdin, private_stdout, write_all
from service import CommandError
from words import say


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


def serve(service, output, lines):
    """Run commands until the interface closes the channel, then save the call."""
    try:
        service.snapshot()
        service.refresh_devices()
        for line in lines:
            number = None
            try:
                request = json.loads(line)
                number = request['id']
                result = service.command(request['command'], request.get('args', {}))
                reply = dict(ok=True, **result) if isinstance(result, dict) else dict(ok=True, changed=result)
            except CommandError as error:
                reply = dict(ok=False, error=dict(code=error.code, message=str(error)))
            except (ValueError, KeyError, TypeError):
                reply = dict(ok=False, error=dict(code='bad_request', message=say('Неверный запрос.', 'Wrong request.')))
            except Exception as error:
                reply = dict(ok=False, error=dict(code='internal', message=say(f'Внутренняя ошибка ({type(error).__name__}).', f'Internal error ({type(error).__name__}).')))
            output(dict(type='reply', id=number, **reply))
    finally:
        service.close()
