"""JSON Lines channel between the call service and the interface process, over stdin and stdout."""

import json
import os
from queue import SimpleQueue
import sys
import threading

from service import CommandError


def private_stdout():
    """Keep the real stdout for messages. Anything a library prints goes to stderr instead."""
    channel = os.fdopen(os.dup(1), 'wb', buffering=0)
    os.dup2(2, 1)
    sys.stdout = sys.stderr
    return channel


def private_stdin():
    """Take the command pipe away from everything else in the process.

    On Windows a pending read locks the pipe, and libraries query the standard input while they
    load. With the pipe left in place the models would wait for the next command, so they get NUL.
    """
    channel = os.fdopen(os.dup(0), 'rb')
    empty = os.open(os.devnull, os.O_RDONLY)
    os.dup2(empty, 0)
    os.close(empty)
    if sys.platform == 'win32':
        import ctypes
        import msvcrt
        kernel = ctypes.WinDLL('kernel32')
        kernel.SetStdHandle(ctypes.c_ulong(-10 & 0xFFFFFFFF), ctypes.c_void_p(msvcrt.get_osfhandle(0)))
    return channel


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
                line = json.dumps(message, ensure_ascii=False).encode() + b'\n'
                while line:
                    written = self.channel.write(line)
                    if not written:
                        raise OSError('stdout closed')
                    line = line[written:]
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
                reply = dict(ok=True, changed=service.command(request['command'], request.get('args', {})))
            except CommandError as error:
                reply = dict(ok=False, error=dict(code=error.code, message=str(error)))
            except (ValueError, KeyError, TypeError):
                reply = dict(ok=False, error=dict(code='bad_request', message='Неверный запрос.'))
            except Exception as error:
                reply = dict(ok=False, error=dict(code='internal', message=f'Внутренняя ошибка ({type(error).__name__}).'))
            output(dict(type='reply', id=number, **reply))
    finally:
        service.close()
