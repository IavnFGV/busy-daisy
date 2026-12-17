import json
import unittest

import psutil

from demo import DEVICES, DemoSession
from headset import Headsets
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

    def microphone(self, folder, headset=lambda name: None):
        return Microphone(folder, find=lambda device: [device['name']], read=self.read, write=self.write, headset=headset)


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

    def test_a_headset_is_looked_for_again_after_it_was_unplugged(self):
        now, found = [0.0], []

        class Channel:
            answer = True

            def muted(self):
                if self.answer is None:
                    raise OSError('gone')
                return self.answer

            def close(self):
                self.closed = True

        def find(endpoint):
            found.append(Channel())
            return found[-1]

        headsets = Headsets(find, lambda: now[0])
        self.assertTrue(headsets.muted('a'))
        found[0].answer = None
        self.assertIsNone(headsets.muted('a'))
        self.assertTrue(found[0].closed)
        self.assertIsNone(headsets.muted('a'))
        now[0] = 3
        self.assertTrue(headsets.muted('a'))
        self.assertEqual(len(found), 2)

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
        self.assertEqual(mirror.state['microphone'], dict(muted=None, left_off=True))
        self.assertTrue(self.windows.muted[name])
        service.close()
        self.assertFalse(self.windows.muted[name])


if __name__ == '__main__':
    unittest.main()
