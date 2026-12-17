"""The mute state kept by the headset itself.

Windows tells the headset when a program mutes it, but the headset does not tell Windows about its own button.
After a press Windows goes on reporting the old state, so a headset that can be asked is asked directly.
Nothing is ever written to the device here.
"""

import ctypes
from ctypes import wintypes
import re
import threading
import time
import winreg


CAPTURE = r'SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture'
DEVICE_PATH = '{b3f8fa53-0004-438e-9003-51a46e139bfc},2'
# Only what was checked with the headset in hand: usage page, feature report and usage of the mute state.
KNOWN = {('047f', 'c056'): (0xFFA0, 0x1B, 0xB5)}  # Plantronics Blackwire 3220
RETRY_S = 2
SUCCESS = 0x00110000


class Guid(ctypes.Structure):
    _fields_ = [('data', ctypes.c_ubyte * 16)]


class Interface(ctypes.Structure):
    _fields_ = [('size', wintypes.DWORD), ('guid', Guid), ('flags', wintypes.DWORD), ('reserved', ctypes.c_void_p)]


class Caps(ctypes.Structure):
    _fields_ = [(name, wintypes.USHORT) for name in ('usage', 'page', 'input', 'output', 'feature')] + [
        ('rest', wintypes.USHORT * 27)]


def hid_paths(vendor, product):
    hid, setup = ctypes.windll.hid, ctypes.WinDLL('setupapi')
    setup.SetupDiGetClassDevsW.restype = ctypes.c_void_p
    guid = Guid()
    hid.HidD_GetHidGuid(ctypes.byref(guid))
    present = ctypes.c_void_p(setup.SetupDiGetClassDevsW(ctypes.byref(guid), None, None, 0x12))
    found = []
    try:
        item = Interface(size=ctypes.sizeof(Interface))
        while setup.SetupDiEnumDeviceInterfaces(present, None, ctypes.byref(guid), len(found), ctypes.byref(item)):
            buffer = ctypes.create_string_buffer(2048)
            ctypes.cast(buffer, ctypes.POINTER(wintypes.DWORD))[0] = 8
            done = setup.SetupDiGetDeviceInterfaceDetailW(present, ctypes.byref(item), buffer, len(buffer), None, None)
            found.append(ctypes.wstring_at(ctypes.addressof(buffer) + 4).lower() if done else '')
    finally:
        setup.SetupDiDestroyDeviceInfoList(present)
    return [path for path in found if f'vid_{vendor}&pid_{product}' in path]


class Channel:
    """One open HID collection. Opened without read or write access, which is enough to ask for its state."""

    def __init__(self, path, report, usage):
        self.kernel, self.hid = ctypes.WinDLL('kernel32', use_last_error=True), ctypes.windll.hid
        self.kernel.CreateFileW.restype = ctypes.c_void_p
        self.kernel.CreateFileW.argtypes = (wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p,
                                            wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p)
        handle = self.kernel.CreateFileW(path, 0, 3, None, 3, 0, None)
        if handle == ctypes.c_void_p(-1).value:
            raise ctypes.WinError(ctypes.get_last_error())
        self.handle, self.parsed, self.caps = ctypes.c_void_p(handle), ctypes.c_void_p(), Caps()
        self.report, self.usage = report, usage
        self.hid.HidD_GetPreparsedData(self.handle, ctypes.byref(self.parsed))
        self.hid.HidP_GetCaps(self.parsed, ctypes.byref(self.caps))

    def muted(self):
        data = ctypes.create_string_buffer(self.caps.feature)
        data[0] = self.report
        if not self.hid.HidD_GetFeature(self.handle, data, len(data)):
            raise OSError('the headset does not answer')
        usages, count = (wintypes.USHORT * 64)(), wintypes.ULONG(64)
        status = self.hid.HidP_GetUsages(2, self.caps.page, 0, usages, ctypes.byref(count), self.parsed, data, len(data))
        if status & 0xFFFFFFFF != SUCCESS:
            raise OSError('unknown report')
        return self.usage in usages[:count.value]

    def close(self):
        self.hid.HidD_FreePreparsedData(self.parsed)
        self.kernel.CloseHandle(self.handle)


def open_channel(endpoint):
    """The state channel of the headset with this microphone, or None if it is not a known one."""
    key = CAPTURE + '\\' + endpoint.rsplit('.', 1)[1] + r'\Properties'
    with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, key) as properties:
        name = re.search(r'vid_(\w{4})&pid_(\w{4})', str(winreg.QueryValueEx(properties, DEVICE_PATH)[0]).lower())
    if not name or name.groups() not in KNOWN:
        return None
    page, report, usage = KNOWN[name.groups()]
    fitting = []
    for path in hid_paths(*name.groups()):
        channel = Channel(path, report, usage)
        if channel.caps.page == page and channel.caps.feature:
            fitting.append(channel)
        else:
            channel.close()
    if len(fitting) == 1:
        return fitting[0]
    for channel in fitting:  # Two equal headsets: it is not known which one is in the call.
        channel.close()
    return None


class Headsets:
    def __init__(self, find=open_channel, clock=time.monotonic):
        self.find, self.clock = find, clock
        self.lock = threading.Lock()
        self.channels = {}  # Endpoint: its channel or None, and when to look again.

    def muted(self, endpoint):
        """True or False from the headset, None when it cannot be asked."""
        with self.lock:
            channel, again = self.channels.get(endpoint, (None, 0))
            if channel is None:
                if self.clock() < again:
                    return None
                try:
                    channel = self.find(endpoint)
                except OSError:
                    channel = None
                self.channels[endpoint] = channel, self.clock() + RETRY_S
                if channel is None:
                    return None
            try:
                return channel.muted()
            except OSError:
                channel.close()
                self.channels[endpoint] = None, self.clock() + RETRY_S
                return None
