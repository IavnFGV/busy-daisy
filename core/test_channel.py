"""Commands that must work at once do not wait for the long ones. Everything here is invented."""

import json
from pathlib import Path
from queue import SimpleQueue
import threading
import time
import unittest
from unittest.mock import patch

from archive import list_calls
import channel
from demo import DEVICES, DemoSession, demo_microphone, invent_vd
from service import CallService
from settings import Recordings
from test_service import Mirror
from test_session import workspace_temp
import vd_import

AT_ONCE = 2  # Seconds. The slow command here never ends by itself, so only waiting for it can take longer.


class Wire:
    """The interface side: sends lines, closes the channel."""

    def __init__(self, service, mirror):
        self.mirror, self.lines, self.last = mirror, SimpleQueue(), 0
        self.thread = threading.Thread(target=channel.serve, args=(service, mirror, iter(self.lines.get, None)), daemon=True)
        self.thread.start()

    def send(self, command, **args):
        self.last += 1
        self.lines.put(json.dumps(dict(id=self.last, command=command, args=args)))
        return self.last

    def reply(self, number, timeout=AT_ONCE):
        self.mirror.wait(lambda m: number in m.replies, timeout)
        return self.mirror.replies.get(number)

    def ask(self, command, timeout=30, **args):
        return self.reply(self.send(command, **args), timeout)

    def close(self, timeout=60):
        self.lines.put(None)
        self.thread.join(timeout)
        return not self.thread.is_alive()


class ChannelTests(unittest.TestCase):
    def setUp(self):
        self.root = self.enterContext(workspace_temp())
        self.recordings = self.root / 'recordings'
        self.vd = invent_vd(self.root / 'vd')
        self.mirror = Mirror()
        self.enterContext(patch('media_jobs.MediaJobs.watch'))  # No processes of its own here.
        self.enterContext(patch('channel.CLOSING_S', 1, create=True))
        self.service = CallService(lambda _: DemoSession(self.recordings, pace=0.05), lambda: DEVICES, self.mirror,
                                   recordings=Recordings(self.recordings, self.root / 'personal.json'),
                                   microphone=demo_microphone(self.root, None), vd_workspace=self.vd)
        self.release, self.entered = threading.Event(), threading.Event()
        self.ran = []
        self.addCleanup(self.finish)

    def finish(self):
        self.release.set()
        if hasattr(self, 'wire'):
            self.assertTrue(self.wire.close())
        else:
            self.service.close()

    def serve(self):
        self.wire = Wire(self.service, self.mirror)
        return self.wire

    def slow(self, name='list_calls'):
        def wait():
            self.entered.set()
            self.release.wait(60)
            self.ran.append(name)
            return True
        self.service.commands[name] = wait

    def record(self):
        wire = self.serve()
        self.assertTrue(wire.ask('start', mic='1', system='2')['ok'])
        self.assertTrue(self.mirror.wait(lambda m: m.state['session']['phase'] == 'live', 30))
        return wire

    def phase(self):
        return self.mirror.state['session']['phase']

    def test_stop_and_microphone_do_not_wait_for_a_slow_command(self):
        self.slow()
        wire = self.record()
        slow = wire.send('list_calls')
        self.assertTrue(self.entered.wait(10))
        muted = wire.reply(wire.send('mute_mic', muted=True))
        self.assertIsNotNone(muted, 'mute_mic waited for the slow command')
        self.assertTrue(muted['ok'])
        self.assertTrue(self.mirror.state['microphone']['muted'])
        stopped = wire.reply(wire.send('stop'))
        self.assertIsNotNone(stopped, 'stop waited for the slow command')
        self.assertTrue(stopped['changed'])
        self.assertTrue(self.mirror.wait(lambda m: self.phase() == 'done', 30))  # Saved, too.
        self.assertNotIn(slow, self.mirror.replies)
        self.release.set()
        self.assertTrue(wire.reply(slow, 30)['ok'])

    def test_reading_a_new_folder_does_not_hold_the_stop(self):
        def slow(_root):
            self.entered.set()
            self.release.wait(60)
            return []

        wire = self.record()
        with patch('service.list_calls', slow):
            chosen = wire.send('set_recordings', folder=str(self.root / 'other'))
            self.assertTrue(self.entered.wait(10))
            stopped = wire.reply(wire.send('stop'))
            self.assertIsNotNone(stopped, 'stop waited for the list of the new folder')
            self.assertTrue(stopped['changed'])
            self.release.set()
            self.assertTrue(wire.reply(chosen, 30)['changed'])

    def test_consent_for_the_queue_does_not_hold_the_stop(self):
        def slow(*_):
            self.entered.set()
            self.release.wait(60)

        wire = self.record()
        with patch.object(self.service, 'open_model', slow), patch.object(self.service, 'run_minutes_queue'):
            queued = wire.send('start_minutes_queue', calls=['x'], provider='ollama', model='m', address='a', place='local')
            self.assertTrue(self.entered.wait(10))
            self.assertIsNotNone(wire.reply(wire.send('stop')), 'stop waited for the connection')
            self.release.set()
            self.assertTrue(wire.reply(queued, 30)['ok'])

    def test_closed_channel_stops_and_saves_without_waiting(self):
        self.slow()
        wire = self.record()
        wire.send('list_calls')
        self.assertTrue(self.entered.wait(10))
        wire.lines.put(None)
        self.assertTrue(self.mirror.wait(lambda m: self.phase() in ('saving', 'done'), AT_ONCE), 'the recording went on')
        self.assertTrue(self.mirror.wait(lambda m: self.phase() == 'done', 30))
        self.assertTrue(wire.close(20), 'the program waited for the slow command')
        self.assertFalse(self.ran)

    def test_short_commands_before_the_end_are_still_done(self):
        wire = self.serve()
        numbers = [wire.send('dismiss_recovered') for _ in range(50)]
        self.assertTrue(wire.close())
        self.assertTrue(all(self.mirror.replies[number]['ok'] for number in numbers))

    def test_others_keep_their_order_and_numbers(self):
        for name in 'abc':
            self.service.commands[name] = lambda value, name=name: self.ran.append((name, value)) or dict(changed=True, was=value)
        self.slow()
        wire = self.serve()
        answered = []
        receive = self.mirror.__class__.__call__

        def note(mirror, message):
            if message['type'] == 'reply':
                answered.append(message['id'])
            receive(mirror, message)

        with patch.object(Mirror, '__call__', note):
            first = wire.send('list_calls')
            self.assertTrue(self.entered.wait(10))
            sent = {wire.send(name, value=value): value for value, name in enumerate('abcabcba')}
            wire.lines.put('not json')
            wrong = wire.send('nope')
            self.release.set()
            self.assertIsNotNone(wire.reply(wrong, 30))
        self.assertEqual(self.ran, ['list_calls', *((name, value) for value, name in enumerate('abcabcba'))])
        self.assertEqual(answered, [first, *sent, None, wrong])
        self.assertEqual({number: self.mirror.replies[number]['was'] for number in sent}, sent)
        self.assertEqual(self.mirror.replies[wrong]['error']['code'], 'unknown_command')

    def test_stop_never_overtakes_its_start(self):
        self.slow()
        wire = self.serve()
        wire.send('list_calls')
        self.assertTrue(self.entered.wait(10))
        started, muted, loud, stopped = (wire.send('start', mic='1'), wire.send('mute_mic', muted=True),
                                         wire.send('mute_mic', muted=False), wire.send('stop'))
        time.sleep(.2)
        self.assertNotIn(stopped, self.mirror.replies)  # Nothing is being recorded yet: it would stop nothing.
        self.release.set()
        self.assertTrue(wire.reply(stopped, 30)['changed'])
        self.assertTrue(all(self.mirror.replies[number]['ok'] for number in (started, muted, loud)))
        self.assertFalse(self.mirror.state['microphone']['muted'])
        self.assertTrue(self.mirror.wait(lambda m: self.phase() == 'done', 30))


class ImportTests(ChannelTests):
    """Moving the records of Video Descriptor while the program works."""

    def setUp(self):
        super().setUp()
        real, times = vd_import.write_transcript, []

        def held(folder, rows):
            times.append(folder)
            if len(times) == self.hold_at:
                self.entered.set()
                self.release.wait(60)
            real(folder, rows)

        self.hold_at = 2
        self.enterContext(patch('vd_import.write_transcript', held))

    def test_call_goes_on_and_ends_during_the_import(self):
        wire = self.record()
        moving = wire.send('import_vd')
        self.assertTrue(self.entered.wait(10))
        self.assertTrue(self.mirror.state['vd_import']['offered'])
        self.assertEqual(self.mirror.state['vd_import'].get('progress'), dict(done=1, total=3))
        again = wire.reply(wire.send('import_vd'))
        self.assertIsNotNone(again, 'the second import waited')
        self.assertEqual(again['error']['code'], 'busy')
        self.assertTrue(wire.ask('list_calls', AT_ONCE)['ok'])  # And it has no unfinished folder.
        self.assertEqual(len([call for call in self.mirror.state['calls'] if call['from_file']]), 1)
        self.assertTrue(wire.reply(wire.send('mute_mic', muted=True))['ok'])
        self.assertTrue(wire.reply(wire.send('stop'))['changed'])
        self.release.set()
        report = wire.reply(moving, 30)['report']
        self.assertEqual((report['moved'], report['projects'], report['stopped']), (2, 1, False))
        self.assertEqual(self.mirror.state['vd_import'], dict(found=True, offered=True))
        third = wire.ask('import_vd')
        self.assertEqual((third['report']['moved'], third['report']['before']), (0, 2))

    def test_closing_breaks_the_import_off_and_it_can_go_on_later(self):
        wire = self.record()
        moving = wire.send('import_vd')
        self.assertTrue(self.entered.wait(10))
        wire.lines.put(None)
        self.assertTrue(self.mirror.wait(lambda m: self.phase() in ('saving', 'done'), AT_ONCE), 'the recording went on')
        self.release.set()
        self.assertTrue(wire.close())
        report = self.mirror.replies[moving]['report']
        self.assertEqual((report['moved'], report['projects'], report['stopped']), (1, 0, True))
        moved = [call for call in list_calls(self.recordings) if call['from_file']]
        self.assertEqual(len(moved), 1)
        self.assertEqual(moved[0]['file']['state'], 'done')
        self.assertEqual(self.left(), [])
        self.assertFalse(self.service.vd_state()['offered'])  # Not all of them yet: the next start offers again.
        self.hold_at = 0
        self.assertEqual(vd_import.run(self.vd, self.recordings)['moved'], 1)
        self.assertTrue(self.service.vd_state()['offered'])
        self.assertEqual(len([call for call in list_calls(self.recordings) if call['from_file']]), 2)

    def test_killed_import_leaves_nothing_in_the_list(self):
        class Killed(BaseException):
            pass

        with patch('vd_import.write_info', side_effect=Killed), patch('vd_import.shutil.rmtree'), self.assertRaises(Killed):
            vd_import.run(self.vd, self.recordings)
        self.assertEqual(list_calls(self.recordings), [])
        self.assertEqual([path for path in self.recordings.iterdir() if path.name != vd_import.LOCK], [])
        self.assertEqual(len(self.left()), 1)
        keep = self.recordings / vd_import.LOCK / 'mine'
        keep.mkdir()
        CallService(None, None, Mirror(), recordings=Recordings(self.recordings, self.root / 'personal.json'),
                    vd_workspace=self.vd).close()
        self.assertEqual(self.left(), [keep])  # Only what the import made is swept.

    def left(self):
        return [path for path in (self.recordings / vd_import.LOCK).iterdir() if path.is_dir()]

    def test_import_and_commands_take_turns_with_the_projects(self):
        self.hold_at = 0
        create, seen = vd_import.Projects.create, []

        def slow_create(projects, *args):
            self.entered.set()
            seen.append(self.release.wait(1))
            return create(projects, *args)

        wire = self.serve()
        with patch.object(vd_import.Projects, 'create', slow_create):
            moving = wire.send('import_vd')
            self.assertTrue(self.entered.wait(10))
            listed = wire.send('list_calls')
            self.assertTrue(wire.reply(listed, 30)['ok'])  # Not "another copy of the program is busy".
            self.assertEqual(wire.reply(moving, 30)['report']['projects'], 1)
        self.assertEqual(seen, [False])


def load_tests(loader, _tests, _pattern):
    suite = loader.loadTestsFromTestCase(ChannelTests)
    suite.addTests(ImportTests(name) for name in vars(ImportTests) if name.startswith('test_'))
    return suite


if __name__ == '__main__':
    unittest.main()
