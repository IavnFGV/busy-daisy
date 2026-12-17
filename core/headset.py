"""Read-only HID diagnostics for the microphone selected for the call."""

from collections import deque
from contextlib import suppress
import ctypes
from ctypes import wintypes
import re
import threading
import time
from uuid import UUID
import winreg


CAPTURE = r'SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture'
DEVICE_PATH = '{b3f8fa53-0004-438e-9003-51a46e139bfc},2'
KNOWN = {('047f', 'c056'): (0xFFA0, 0x1B, 0xB5)}  # Plantronics Blackwire 3220
MUTE_BUTTONS = {(0x0B, 0x2F), (0x0B, 0xE1), (0x01, 0xA9)}
REPORTS = ('input', 'output', 'feature')
SUCCESS = 0x00110000
GET_FEATURE = 0x000B0192


class Guid(ctypes.Structure):
    _fields_ = [('data', ctypes.c_ubyte * 16)]


class Interface(ctypes.Structure):
    _fields_ = [('size', wintypes.DWORD), ('guid', Guid), ('flags', wintypes.DWORD), ('reserved', ctypes.c_void_p)]


class DeviceInfo(ctypes.Structure):
    _fields_ = [('size', wintypes.DWORD), ('guid', Guid), ('node', wintypes.DWORD), ('reserved', ctypes.c_void_p)]


class PropertyKey(ctypes.Structure):
    _fields_ = [('guid', Guid), ('id', wintypes.DWORD)]


class Caps(ctypes.Structure):
    _fields_ = [(name, wintypes.USHORT) for name in ('usage', 'page', *REPORTS)] + [
        ('reserved', wintypes.USHORT * 17)] + [(name, wintypes.USHORT) for name in (
            'nodes', 'input_buttons', 'input_values', 'input_indices', 'output_buttons', 'output_values',
            'output_indices', 'feature_buttons', 'feature_values', 'feature_indices')]


class FieldCaps(ctypes.Structure):
    # Button and value caps share these offsets, including the range union.
    _fields_ = [('page', wintypes.USHORT), ('report', ctypes.c_ubyte), ('skip', ctypes.c_ubyte * 9),
                ('is_range', ctypes.c_ubyte), ('flags', ctypes.c_ubyte * 2), ('absolute', ctypes.c_ubyte),
                ('rest', ctypes.c_ubyte * 40), ('usages', wintypes.USHORT * 8)]


class Attributes(ctypes.Structure):
    _fields_ = [('size', wintypes.ULONG), ('vendor', wintypes.USHORT), ('product', wintypes.USHORT),
                ('version', wintypes.USHORT)]


class Overlapped(ctypes.Structure):
    _fields_ = [('internal', ctypes.c_size_t), ('high', ctypes.c_size_t), ('offset', wintypes.DWORD),
                ('offset_high', wintypes.DWORD), ('event', wintypes.HANDLE)]


def ancestors(config, node):
    while True:
        name = ctypes.create_unicode_buffer(512)
        if config.CM_Get_Device_IDW(node, name, len(name), 0):
            return
        yield node, name.value.lower()
        parent = wintypes.DWORD()
        if config.CM_Get_Parent(ctypes.byref(parent), node, 0):
            return
        node = parent.value


def identity(chain):
    """Match the physical device, including its private instance ID."""
    bluetooth = False
    for node, name in chain:
        part = name.split('\\')
        if len(part) < 3:
            continue
        bluetooth |= part[0].startswith('bth')
        if part[0] in ('bthenum', 'bthle') and part[1].startswith('dev_'):
            return node, name, 'bluetooth'
        if not bluetooth and part[0] == 'usb' and part[1].startswith('vid_') and '&mi_' not in part[1]:
            return node, name, 'usb'
    if chain:
        node, name = chain[0]
        return node, name, 'bluetooth' if bluetooth else 'other'
    return None, None, 'other'


def instance_id(path):
    """Windows writes it as '{1}.USB\\VID_047F&PID_C056&MI_00\\6&1&0&0'."""
    parts = re.sub(r'^\{\d+\}\.', '', path).split('\\')
    return '\\'.join(parts) if len(parts) == 3 else None


def endpoint_node(config, endpoint):
    key = CAPTURE + '\\' + endpoint.rsplit('.', 1)[-1] + r'\Properties'
    with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, key) as properties:
        path = str(winreg.QueryValueEx(properties, DEVICE_PATH)[0])
    instance = instance_id(path)
    if instance is None:
        return None
    node = wintypes.DWORD()
    if not config.CM_Locate_DevNodeW(ctypes.byref(node), ctypes.c_wchar_p(instance), 0):
        return node.value
    return None


def usb_product(config, node, instance):
    key = PropertyKey(Guid.from_buffer_copy(UUID('540b947e-8b40-45bc-a8a2-6a0b894cbda2').bytes_le), 4)
    name = ctypes.create_unicode_buffer(256)
    kind, size = wintypes.ULONG(), wintypes.ULONG(ctypes.sizeof(name))
    if config.CM_Get_DevNode_PropertyW(node, ctypes.byref(key), ctypes.byref(kind), name, ctypes.byref(size), 0):
        return None
    value = name.value.strip()
    serial = instance.rsplit('\\', 1)[-1]
    if (kind.value == 0x12 and value and not any(ch in value for ch in '\\/:\r\n')
            and value.casefold() != serial and not (len(serial) >= 6 and serial in value.casefold())):
        return value
    return None


def hid_paths(hid, config, device):
    setup = ctypes.WinDLL('setupapi')
    setup.SetupDiGetClassDevsW.restype = ctypes.c_void_p
    guid = Guid()
    hid.HidD_GetHidGuid(ctypes.byref(guid))
    present = ctypes.c_void_p(setup.SetupDiGetClassDevsW(ctypes.byref(guid), None, None, 0x12))
    if present.value == ctypes.c_void_p(-1).value:
        return
    try:
        index = 0
        item = Interface(size=ctypes.sizeof(Interface))
        while setup.SetupDiEnumDeviceInterfaces(present, None, ctypes.byref(guid), index, ctypes.byref(item)):
            index += 1
            buffer = ctypes.create_string_buffer(4096)
            ctypes.cast(buffer, ctypes.POINTER(wintypes.DWORD))[0] = 8
            info = DeviceInfo(size=ctypes.sizeof(DeviceInfo))
            if setup.SetupDiGetDeviceInterfaceDetailW(present, ctypes.byref(item), buffer, len(buffer), None,
                                                       ctypes.byref(info)):
                if any(name == device for _, name in ancestors(config, info.node)):
                    yield ctypes.wstring_at(ctypes.addressof(buffer) + 4)
    finally:
        setup.SetupDiDestroyDeviceInfoList(present)


class Read:
    """Keep the buffer alive until Windows completes or cancels the I/O."""

    def __init__(self, kernel, handle, size, report=None):
        self.kernel, self.handle = kernel, handle
        self.data = ctypes.create_string_buffer(size)
        self.overlap = Overlapped(event=kernel.CreateEventW(None, True, False, None))
        if not self.overlap.event:
            raise OSError('HID event')
        self.event = ctypes.c_void_p(self.overlap.event)
        if report is None:
            ok = kernel.ReadFile(handle, self.data, size, None, ctypes.byref(self.overlap))
        else:
            self.data[0] = report
            ok = kernel.DeviceIoControl(handle, GET_FEATURE, self.data, size, self.data, size, None,
                                        ctypes.byref(self.overlap))
        self.pending = not ok and ctypes.get_last_error() == 997  # ERROR_IO_PENDING
        self.failed = not ok and not self.pending

    def result(self):
        if self.pending:
            count = wintypes.DWORD()
            ok = self.kernel.GetOverlappedResult(self.handle, ctypes.byref(self.overlap), ctypes.byref(count), False)
            if not ok and ctypes.get_last_error() == 996:  # ERROR_IO_INCOMPLETE
                return None
            self.pending = False
            self.failed = not ok
        if self.failed:
            raise OSError('HID read')
        return self.data

    def cancel(self):
        if self.pending:
            self.kernel.CancelIoEx(self.handle, ctypes.byref(self.overlap))

    def close(self):
        if self.pending:
            self.kernel.WaitForSingleObject(self.event, 0xFFFFFFFF)
        self.kernel.CloseHandle(self.event)


class Collection:
    def __init__(self, kernel, hid, path):
        self.kernel, self.hid = kernel, hid
        self.handle = self.open(path, 0)
        self.reader = self.input = self.feature = None
        self.parsed, self.caps = ctypes.c_void_p(), Caps()
        self.held = {}
        try:
            if not hid.HidD_GetPreparsedData(self.handle, ctypes.byref(self.parsed)):
                raise OSError('HID descriptor')
            if hid.HidP_GetCaps(self.parsed, ctypes.byref(self.caps)) != SUCCESS:
                raise OSError('HID caps')
            self.fields = list(self.read_fields())
            self.reports = {}
            self.buttons = []
            for field in self.fields:
                if field['kind'] == 'button' and field['absolute'] and field['type'] == 'feature':
                    self.reports.setdefault(field['report'], []).append(field)
                if field['type'] == 'input' and any(self.matches(field, page, usage) for page, usage in MUTE_BUTTONS):
                    self.buttons.append(field)
            attrs = Attributes(size=ctypes.sizeof(Attributes))
            self.ids = (f'{attrs.vendor:04x}', f'{attrs.product:04x}') if hid.HidD_GetAttributes(
                self.handle, ctypes.byref(attrs)) else None
            if self.caps.input and (self.buttons or self.vendor_event):
                with suppress(OSError):
                    self.reader = self.open(path, 0x80000000)
        except Exception:
            self.close()
            raise

    def open(self, path, access):
        handle = self.kernel.CreateFileW(ctypes.c_wchar_p(path), wintypes.DWORD(access), 3, None, 3, 0x40000000, None)
        if handle == ctypes.c_void_p(-1).value:
            raise OSError('HID collection')
        return ctypes.c_void_p(handle)

    @property
    def vendor_event(self):
        return self.caps.page == 0xFFA0 and self.ids is not None and self.ids[0] == '047f'

    def read_fields(self):
        for kind, report_type in enumerate(REPORTS):
            for field_type, get in (('button', self.hid.HidP_GetButtonCaps), ('value', self.hid.HidP_GetValueCaps)):
                n = getattr(self.caps, f'{report_type}_{field_type}s')
                if not n:
                    continue
                fields, count = (FieldCaps * n)(), wintypes.USHORT(n)
                if get(kind, fields, ctypes.byref(count), self.parsed) == SUCCESS:
                    for field in fields[:count.value]:
                        first = field.usages[0]
                        yield dict(type=report_type, kind=field_type, report=field.report, page=field.page,
                                   usage=first, usage_max=field.usages[1] if field.is_range else first,
                                   absolute=bool(field.absolute))

    def description(self):
        return dict(page=self.caps.page, usage=self.caps.usage, fields=self.fields,
                    **{name: getattr(self.caps, name) for name in REPORTS})

    @staticmethod
    def matches(field, page, usage):
        return field['page'] == page and field['usage'] <= usage <= field['usage_max']

    def usages(self, kind, page, data):
        length = self.hid.HidP_MaxUsageListLength(kind, page, self.parsed)
        if not length:
            return set()
        values, count = (wintypes.USHORT * length)(), wintypes.ULONG(length)
        status = self.hid.HidP_GetUsages(kind, page, 0, values, ctypes.byref(count), self.parsed, data, len(data))
        return set(values[:count.value]) if status == SUCCESS else None

    def pressed(self):
        if self.reader is None:
            return False
        if self.input is None:
            self.input = Read(self.kernel, self.reader, self.caps.input)
        try:
            data = self.input.result()
            if data is None:
                return False
        except OSError:
            self.kernel.CloseHandle(self.reader)
            self.reader = None
            return False
        finally:
            if not self.input.pending:
                self.input.close()
                self.input = None
        if self.vendor_event:
            return True
        report = data[0][0]
        down, relative = set(), False
        for page, usage in MUTE_BUTTONS:
            for field in self.buttons:
                if field['report'] != report or not self.matches(field, page, usage):
                    continue
                if field['kind'] == 'button':
                    active = usage in (self.usages(0, page, data) or ())
                else:
                    value = wintypes.ULONG()
                    active = self.hid.HidP_GetUsageValue(0, page, 0, usage, ctypes.byref(value),
                                                         self.parsed, data, len(data)) == SUCCESS and bool(value.value)
                if active and field['absolute']:
                    down.add((page, usage))
                relative |= active and not field['absolute']
        previous = self.held.get(report, set())
        self.held[report] = down
        return relative or bool(down - previous)

    def feature_state(self, report, stop):
        if self.feature is not None:  # The previous request timed out and is being cancelled.
            try:
                if self.feature.result() is None:
                    return {}
            except OSError:
                pass
            self.feature.close()
        self.feature = Read(self.kernel, self.handle, self.caps.feature, report)
        deadline = time.monotonic() + 0.12
        try:
            while not stop.is_set():
                data = self.feature.result()
                if data is not None:
                    return self.feature_buttons(report, data)
                if time.monotonic() >= deadline:
                    break
                stop.wait(0.01)
        except OSError:
            pass
        finally:
            self.feature.cancel()
            if not self.feature.pending:
                self.feature.close()
                self.feature = None
        return {}

    def feature_buttons(self, report, data):
        fields = self.reports[report]
        pages = {page: self.usages(2, page, data) for page in {f['page'] for f in fields}}
        return {(page, report, usage): usage in pages[page]
                for field in fields if pages[page := field['page']] is not None
                for usage in range(field['usage'], field['usage_max'] + 1)}

    def close(self):
        pending = [read for read in (self.input, self.feature) if read is not None]
        for read in pending:
            read.cancel()
        if self.reader is not None:
            self.kernel.CloseHandle(self.reader)
        if self.parsed:
            self.hid.HidD_FreePreparsedData(self.parsed)
        self.kernel.CloseHandle(self.handle)
        return pending


class HidDevice:
    def __init__(self):
        self.model = dict(vid=None, pid=None, bus='other', product=None)
        self.collections = []

    def discover(self, endpoint, stop):
        kernel = ctypes.WinDLL('kernel32', use_last_error=True)
        kernel.CreateFileW.restype = kernel.CreateEventW.restype = ctypes.c_void_p
        hid, config = ctypes.windll.hid, ctypes.WinDLL('cfgmgr32')
        hid.HidD_GetPreparsedData.restype = hid.HidD_GetAttributes.restype = ctypes.c_ubyte
        node = endpoint_node(config, endpoint)
        if node is None or stop.is_set():
            return
        chain = list(ancestors(config, node))
        node, device, bus = identity(chain)
        self.model['bus'] = bus
        # Bluetooth VID/PID can be on the service node below the remote device.
        source = ' '.join(name.split('\\')[1] for _, name in chain
                          if name.startswith(('bth', 'hid\\')) and '\\' in name) if bus == 'bluetooth' else (device or '')
        ids = re.search(r'vid[_&](?:[0-9a-f]{4})?([0-9a-f]{4})[&_]+pid[_&]([0-9a-f]{4})', source)
        if ids:
            self.model['vid'], self.model['pid'] = ids.groups()
        if bus == 'usb':
            self.model['product'] = usb_product(config, node, device)
        if device is None:
            return
        for path in hid_paths(hid, config, device):
            if stop.is_set():
                break
            with suppress(OSError):
                self.collections.append(Collection(kernel, hid, path))
        if self.model['vid'] is None:
            ids = {item.ids for item in self.collections if item.ids is not None}
            if len(ids) == 1:
                self.model['vid'], self.model['pid'] = ids.pop()

    def description(self):
        model = {**self.model, 'collections': [item.description() for item in self.collections]}
        if model['bus'] != 'usb':
            model['product'] = None
        return model

    def pressed(self):
        pressed = False
        for item in self.collections:
            with suppress(OSError):
                pressed |= item.pressed()
        return pressed

    def features(self, stop, known_only=False):
        result = {}
        known = KNOWN.get((self.model['vid'], self.model['pid']))
        for index, item in enumerate(self.collections):
            for report, fields in item.reports.items():
                if stop.is_set():
                    return result
                if known_only and (known is None or known[1] != report
                                   or not any(item.matches(f, known[0], known[2]) for f in fields)):
                    continue
                with suppress(OSError):
                    values = item.feature_state(report, stop)
                    result.update({(index, *key): value for key, value in values.items()})
        return result

    def muted(self, features):
        known = KNOWN.get((self.model['vid'], self.model['pid']))
        states = [value for key, value in features.items() if key[1:] == known]
        return states[0] if len(states) == 1 else None

    def close(self):
        reads = [read for item in self.collections for read in item.close()]
        self.collections.clear()
        for read in reads:
            read.close()


def changes(before, after):
    changed = []
    for key in sorted(before.keys() & after.keys()):
        if before[key] != after[key]:
            collection, page, report, usage = key
            changed.append(dict(collection=collection, page=page, report=report, usage=usage,
                                before=before[key], after=after[key]))
    return changed


class Headsets:
    """One worker per selection. Call code reads its cache and never waits for HID."""

    def __init__(self, endpoint, read, hardware, emit, device=HidDevice):
        self.endpoint, self.read, self.hardware, self.emit = endpoint, read, hardware, emit
        self.device = device()
        self.stop = threading.Event()
        self.answer = None
        self.writes = 0
        self.pressing = False
        self.thread = threading.Thread(target=self.run, name='headset', daemon=True)

    def tell(self, event, **details):
        if not self.stop.is_set():
            self.emit(event, details)

    def windows(self):
        with suppress(OSError):
            return self.read(self.endpoint)
        return None

    def run(self):
        while not self.stop.is_set():
            try:
                if not self.watch():
                    return
            except Exception:
                return
            finally:
                self.answer = None
                self.pressing = False
                self.device.close()

    def watch(self):
        if self.endpoint is not None:
            with suppress(OSError):
                self.device.discover(self.endpoint, self.stop)
        if self.stop.is_set():
            return
        revision = self.writes
        windows = support = None
        if self.endpoint is not None:
            windows = self.windows()
            with suppress(OSError):
                support = self.hardware(self.endpoint)
        fields = self.device.features(self.stop)
        self.answer = self.device.muted(fields)
        self.tell('chosen', **self.device.description(), windows=windows, headset=self.answer, hardware_mute=support)
        if self.endpoint is None:
            return
        pending, external = deque(), None
        last_press = -1.0
        retry_at = time.monotonic() + 2 if self.answer is not None else None
        while not self.stop.is_set():
            now = time.monotonic()
            pressed = self.device.pressed()
            after = self.windows()
            if windows is None and after is not None:
                return True
            current_revision = self.writes
            wrote = current_revision != revision
            own = wrote or current_revision % 2
            revision = current_revision
            changed = windows is not None and after is not None and windows != after
            if changed and not own and not pressed:
                pressed = self.device.pressed()
            if pressed and now - last_press >= 0.1 and not own:
                before = external[1] if external is not None else windows
                pending.append((now + 0.5, before, self.answer, fields, revision))
                last_press = now
                external = None
                self.pressing = True
            elif own:
                external = None
            elif changed and not pending and external is None:
                # Windows can report the change just before HID delivers the button.
                external = now + 0.1, windows
            if pending and now >= pending[0][0]:
                _, before, headset, baseline, start_revision = pending.popleft()
                fields = self.device.features(self.stop)
                self.answer = self.device.muted(fields)
                followed = before != after if None not in (before, after) and start_revision == self.writes else None
                self.tell('pressed', windows_before=before, windows_after=after,
                          headset_before=headset, headset_after=self.answer, windows_followed=followed,
                          changes=changes(baseline, fields))
                self.pressing = bool(pending)
            elif not pending and external is not None and now >= external[0]:
                _, before = external
                fields = self.device.features(self.stop)
                self.answer = self.device.muted(fields)
                if after is not None and before != after and revision == self.writes:
                    self.tell('changed', windows_before=before, windows_after=after, headset=self.answer)
                external = None
            elif not pending and wrote and revision % 2 == 0:
                fields = self.device.features(self.stop)
                self.answer = self.device.muted(fields)
            else:
                known = self.device.features(self.stop, known_only=True)
                self.answer = self.device.muted(known)
            if self.answer is not None:
                retry_at = now + 2
            elif retry_at is not None and now >= retry_at and not pending:
                return True
            windows = after
            self.stop.wait(0.05)
