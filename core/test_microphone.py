import ctypes
import json
from queue import Queue
import threading
import unittest
from unittest.mock import Mock, patch

import psutil

from demo import DEVICES, DemoSession
from headset import Collection, Headsets, HidDevice, Read, identity, instance_id
from microphone import Microphone
from service import CallService, CommandError
from test_service import Mirror
from test_session import workspace_temp


class Windows:
    """Stands in for the mute switches of Windows."""

    def __init__(self, **muted):
        self.muted = muted
        self.gone = set()
        self.on_write = lambda: None

    def check(self, name):
        if name in self.gone:
            raise OSError('unplugged')

    def read(self, name):
        self.check(name)
        return self.muted[name]

    def write(self, name, muted):
        self.check(name)
        self.on_write()
        self.muted[name] = muted

    def microphone(self, folder, headset=lambda name: None, **options):
        return Microphone(folder, find=lambda device: [device['name']], read=self.read, write=self.write,
                          headset=headset, **options)


class Button(Windows):
    """A headset that follows changes in Windows, while Windows does not notice its button."""

    def __init__(self):
        super().__init__(headset=False)
        self.real = False

    def write(self, name, muted):
        changed = self.muted[name] != muted
        super().write(name, muted)
        if changed:
            self.real = muted

    def press(self):
        self.real = not self.real


class MicrophoneTests(unittest.TestCase):
    def setUp(self):
        self.folder = self.enterContext(workspace_temp())
        self.windows = Windows(headset=False, laptop=False)

    def notes(self):
        return list(self.folder.glob('muted-*'))

    def test_switches_back_only_what_it_switched_off(self):
        self.windows.muted['laptop'] = True
        mic = self.windows.microphone(self.folder)
        self.assertEqual(mic.state(), dict(muted=None, left_off=False))
        mic.choose(dict(name='headset'))
        self.windows.on_write = lambda: self.assertEqual(len(self.notes()), 1)  # Noted before it happens.
        mic.mute(True)
        self.assertEqual(mic.state(), dict(muted=True, left_off=False))
        mic.choose(None)
        self.assertEqual(mic.state(), dict(muted=None, left_off=True))
        mic.choose(dict(name='laptop'))
        mic.mute(True)
        mic.release()
        self.assertEqual(self.windows.muted, dict(headset=False, laptop=True))
        self.assertEqual(self.notes(), [])

    def test_follows_a_switch_made_elsewhere(self):
        mic = self.windows.microphone(self.folder)
        mic.choose(dict(name='headset'))
        mic.mute(True)
        self.windows.muted['headset'] = False
        self.assertFalse(mic.state()['muted'])
        self.windows.muted['headset'] = True
        self.assertTrue(mic.state()['muted'])
        mic.release()
        self.assertTrue(self.windows.muted['headset'])
        mic.mute(False)
        self.assertFalse(self.windows.muted['headset'])

    def test_the_button_of_the_headset_has_the_last_word(self):
        windows = Button()
        mic = windows.microphone(self.folder, lambda name: windows.real)
        mic.choose(dict(name='headset'))
        seen = []
        for _ in range(4):
            windows.press()
            seen.append(mic.state()['muted'])
        self.assertEqual(seen, [True, False, True, False])
        self.assertFalse(windows.muted['headset'])

    def test_switching_here_and_on_the_headset_never_drifts_apart(self):
        windows = Button()
        mic = windows.microphone(self.folder, lambda name: windows.real)
        mic.choose(dict(name='headset'))
        mic.mute(True)
        self.assertTrue(windows.real)
        windows.press()
        self.assertEqual(mic.state(), dict(muted=False, left_off=False))
        self.assertFalse(windows.muted['headset'])  # Or it would come back with the next connection.
        self.assertEqual(self.notes(), [])
        windows.press()
        mic.mute(False)
        self.assertFalse(windows.real)
        windows.muted['headset'] = True  # Left over from before the program started.
        self.assertFalse(mic.state()['muted'])
        mic.mute(True)
        self.assertTrue(windows.real)
        mic.release()
        self.assertFalse(windows.real)

    def test_a_headset_that_does_not_follow_is_not_called_muted(self):
        mic = self.windows.microphone(self.folder, lambda name: False)
        mic.choose(dict(name='headset'))
        with self.assertRaises(OSError):
            mic.mute(True)
        self.assertFalse(mic.state()['muted'])

    def test_next_start_repairs_a_crash_but_not_a_running_copy(self):
        me = psutil.Process()
        for pid, started, name in ((me.pid, me.create_time(), 'laptop'), (me.pid, 1.0, 'headset')):
            self.windows.muted[name] = True
            (self.folder / f'muted-{name}.json').write_text(json.dumps(dict(pid=pid, started=started, endpoints=[name])))
        self.windows.gone = {'headset'}
        self.windows.microphone(self.folder)
        self.assertEqual(len(self.notes()), 2)
        self.windows.gone = set()
        self.windows.microphone(self.folder)
        self.assertEqual(self.windows.muted, dict(headset=False, laptop=True))
        self.assertEqual([note.name for note in self.notes()], ['muted-laptop.json'])

    def test_unplugged_microphone_keeps_its_note(self):
        mic = self.windows.microphone(self.folder)
        mic.choose(dict(name='headset'))
        mic.mute(True)
        self.windows.gone = {'headset'}
        self.assertIsNone(mic.state()['muted'])
        mic.release()
        self.assertEqual(len(self.notes()), 1)

    def test_service_publishes_the_switch_and_restores_it_on_close(self):
        mirror = Mirror()
        name = DEVICES['mic'][0]['name']
        self.windows.muted[name] = False
        service = CallService(lambda _: DemoSession(self.folder, pace=0.02), lambda: DEVICES, mirror,
                              microphone=self.windows.microphone(self.folder))
        self.addCleanup(service.close)
        service.snapshot()
        service.refresh_devices()
        with self.assertRaises(CommandError):
            service.command('mute_mic', dict(muted=True))
        service.command('start', dict(mic='1', system='2'))
        self.assertIs(mirror.state['microphone']['muted'], False)
        for bad in (None, 1, 'да'):
            with self.assertRaises(CommandError):
                service.command('mute_mic', dict(muted=bad))
        self.assertTrue(service.command('mute_mic', dict(muted=True)))
        self.assertTrue(mirror.state['microphone']['muted'])
        self.windows.muted[name] = False
        self.assertTrue(mirror.wait(lambda m: m.state['microphone']['muted'] is False))
        service.command('mute_mic', dict(muted=True))
        service.command('stop', {})
        self.assertTrue(mirror.wait(lambda m: m.state['session']['phase'] == 'done'))
        self.assertEqual(mirror.state['microphone'], dict(muted=None, left_off=True, doubt=None, unreliable=False,
                                                          ask=None, check=None))
        self.assertTrue(self.windows.muted[name])
        service.close()
        self.assertFalse(self.windows.muted[name])


class FakeHid(HidDevice):
    def __init__(self, windows, bus='usb'):
        super().__init__()
        self.windows = windows
        self.buttons = Queue()
        self.model = dict(vid='047f', pid='c056', bus=bus, product='Blackwire 3220')

    def discover(self, endpoint, stop):
        self.endpoint = endpoint

    def pressed(self):
        if self.buttons.empty():
            return False
        followed = self.buttons.get_nowait()
        self.windows.press()
        if followed:
            self.windows.muted['headset'] = self.windows.real
        return True

    def features(self, stop, known_only=False):
        return {(0, 0xFFA0, 0x1B, 0xB5): self.windows.real}


class HeadsetLogTests(unittest.TestCase):
    def test_reads_the_address_as_windows_stores_it(self):
        address = r'USB\VID_047F&PID_C056&MI_00\6&1&0&0'
        self.assertEqual(instance_id('{1}.' + address), address)
        self.assertEqual(instance_id(address), address)
        self.assertIsNone(instance_id('{2}.something'))

    def setUp(self):
        self.folder = self.enterContext(workspace_temp())
        self.windows = Button()
        self.hid = FakeHid(self.windows)
        self.events = Queue()

    def watch(self, bus='usb', endpoint='headset'):
        self.hid.model['bus'] = bus
        self.monitor = Headsets(endpoint, lambda _: self.windows.read('headset'), lambda _: True,
                                lambda event, details: self.events.put((event, details)), device=lambda: self.hid)
        self.monitor.thread.start()
        self.addCleanup(self.stop_watch)
        return self.event('chosen')

    def stop_watch(self):
        self.monitor.stop.set()
        self.monitor.thread.join(2)
        self.assertFalse(self.monitor.thread.is_alive())

    def event(self, expected):
        event, details = self.events.get(timeout=3)
        self.assertEqual(event, expected)
        return details

    def test_button_with_and_without_windows_following(self):
        chosen = self.watch()
        self.assertEqual((chosen['vid'], chosen['pid'], chosen['product']), ('047f', 'c056', 'Blackwire 3220'))
        self.assertIs(chosen['hardware_mute'], True)
        self.assertIs(chosen['headset'], False)
        self.hid.buttons.put(True)
        press = self.event('pressed')
        self.assertIs(press['windows_followed'], True)
        self.assertEqual((press['windows_before'], press['windows_after']), (False, True))
        self.assertEqual(press['changes'], [dict(collection=0, report=0x1B, page=0xFFA0, usage=0xB5,
                                                before=False, after=True)])
        self.hid.buttons.put(False)
        press = self.event('pressed')
        self.assertIs(press['windows_followed'], False)
        self.assertEqual((press['windows_before'], press['windows_after']), (True, True))
        self.assertEqual((press['headset_before'], press['headset_after']), (True, False))
        self.assertEqual(press['changes'][0]['after'], False)
        self.windows.muted['headset'] = False
        self.assertEqual(self.event('changed'), dict(windows_before=True, windows_after=False, headset=False))

    def test_bluetooth_hides_the_name_and_endpoint(self):
        self.hid.model['product'] = r'Ann\Private Bluetooth'
        chosen = self.watch(bus='bluetooth', endpoint=r'private\endpoint')
        self.assertEqual(chosen['bus'], 'bluetooth')
        self.assertIsNone(chosen['product'])
        self.assertNotIn('Ann', json.dumps(chosen))
        self.assertNotIn('endpoint', chosen)
        self.assertNotIn(self.hid.endpoint, json.dumps(chosen))
        radio = [(1, r'bthhfenum\bthhfpaudio\private'), (2, r'usb\vid_1111&pid_2222\radio')]
        self.assertEqual(identity(radio), (*radio[0], 'bluetooth'))

    def test_feature_reads_are_limited_to_reports_with_absolute_buttons(self):
        kernel = Mock()
        kernel.CreateFileW.return_value = 1
        hid = Mock()
        hid.HidP_GetCaps.return_value = 0x00110000
        hid.HidD_GetAttributes.return_value = False
        button = dict(type='feature', kind='button', report=1, page=2, usage=3, usage_max=3, absolute=True)
        fields = [button, dict(button, report=2, absolute=False), dict(button, report=3, kind='value'),
                  dict(button, report=4, type='input')]
        with patch.object(Collection, 'read_fields', return_value=fields):
            item = Collection(kernel, hid, 'private path')
        self.addCleanup(item.close)
        device = HidDevice()
        device.collections.append(item)
        item.feature_state = Mock(return_value={(2, 1, 3): True})
        stop = threading.Event()
        self.assertEqual(device.features(stop), {(0, 2, 1, 3): True})
        item.feature_state.assert_called_once_with(1, stop)

    def test_software_switch_is_logged_with_before_and_after(self):
        mic = self.windows.microphone(self.folder, hardware=lambda _: False, watch=lambda *args: Headsets(
            *args, device=lambda: self.hid))
        mic.choose(dict(name='headset'), lambda event, details: self.events.put((event, details)))
        self.monitor = mic.monitor
        self.addCleanup(self.stop_watch)
        self.addCleanup(mic.release)
        self.event('chosen')
        mic.mute(True)
        self.assertEqual(self.event('switched'), dict(requested=True, windows_before=False, windows_after=True,
                                                      headset_before=False, headset_after=True, succeeded=True))
        mic.mute(False)
        self.assertEqual(self.event('switched'), dict(requested=False, windows_before=True, windows_after=False,
                                                      headset_before=True, headset_after=False, succeeded=True))
        self.windows.gone.add('headset')
        with self.assertRaises(OSError):
            mic.mute(True)
        self.assertIs(self.event('switched')['succeeded'], False)

    def test_service_caps_the_log_and_logs_loud_sound_once(self):
        sent = []
        service = CallService(None, None, sent.append)
        service.state.update(session=dict(phase='live'))
        service.mic_check.look(True, 0)
        for now, level in ((0, .3), (0.4, .3), (0.5, 0), (1, .3), (1.5, .3)):
            service.hint(dict(mic=level), now)
        self.assertFalse(sent)
        for now, level in ((1.6, .3), (2, 0), (3, .3), (4, .3)):
            service.hint(dict(mic=level), now)
        self.assertEqual(sent, [dict(type='microphone_log', event='heard_while_off', details={})])
        for _ in range(50):
            service.microphone_log('changed', {})
        self.assertEqual(len(sent), 40)
        self.assertEqual(sent[-1], dict(type='microphone_log', event='limit', details={}))

    def test_close_cancels_pending_read_without_waiting_for_driver(self):
        waiting, cancelled, cleaning, complete = (threading.Event() for _ in range(4))
        self.addCleanup(complete.set)
        closed = []

        class Kernel:
            def CreateEventW(self, *args):
                return 3

            def ReadFile(self, *args):
                ctypes.set_last_error(997)
                waiting.set()
                return False

            def GetOverlappedResult(self, *args):
                ctypes.set_last_error(996)
                return False

            def CancelIoEx(self, handle, overlap):
                cancelled.set()

            def WaitForSingleObject(self, *args):
                cleaning.set()
                complete.wait(8)

            def CloseHandle(self, handle):
                closed.append(handle.value)

        collection = Collection.__new__(Collection)
        collection.kernel = Kernel()
        collection.handle, collection.reader, collection.parsed = ctypes.c_void_p(1), ctypes.c_void_p(2), None
        collection.input = collection.feature = None
        collection.caps = type('Caps', (), {'input': 2})()
        collection.description = lambda: {}
        self.hid.collections.append(collection)
        self.hid.pressed = lambda: HidDevice.pressed(self.hid)
        name = DEVICES['mic'][0]['name']
        windows = Windows(**{name: False})
        mic = windows.microphone(self.folder, hardware=lambda _: False, watch=lambda *args: Headsets(
            *args, device=lambda: self.hid))
        mirror = Mirror()
        service = CallService(lambda _: DemoSession(self.folder), lambda: DEVICES, mirror, microphone=mic)
        service.snapshot()
        service.refresh_devices()
        service.start(mic='1')
        monitor = mic.monitor
        try:
            self.assertTrue(waiting.wait(2))
            service.look_at_microphone()
            closer = threading.Thread(target=service.close, daemon=True)
            closer.start()
            self.assertTrue(cancelled.wait(2))
            self.assertTrue(cleaning.wait(2))
            self.assertEqual(closed, [2, 1])
            closer.join(3)
            self.assertFalse(closer.is_alive())
            self.assertTrue(monitor.thread.is_alive())
        finally:
            monitor.stop.set()
            complete.set()
            monitor.thread.join(2)
        self.assertFalse(monitor.thread.is_alive())
        self.assertEqual(closed, [2, 1, 3])


if __name__ == '__main__':
    unittest.main()
