"""Take stdin and stdout away from the libraries, so that they carry only our messages."""

import os
import sys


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


def write_all(channel, data):
    while data:
        written = channel.write(data)
        if not written:
            raise OSError('pipe closed')
        data = data[written:]
