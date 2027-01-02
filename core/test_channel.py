"""Commands that must work at once do not wait for the long ones. Everything here is invented."""

from inspect import signature
import json
from pathlib import Path
from queue import SimpleQueue
import threading
import time
import unittest
from unittest.mock import patch

from archive import list_calls
import channel
from demo import DEVICES, DemoConnections, DemoSession, demo_microphone, invent_vd
import file_audio
import file_jobs
from keys import Keys
from service import CallService, CommandError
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
                                   connections=DemoConnections(keys=Keys(self.root / 'keys.json')),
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

    def test_slow_command_between_start_and_stop_does_not_hold_the_stop(self):
        opening, opened = self.service.open_session, threading.Event()

        def slow_start(devices):
            opened.wait(30)
            return opening(devices)

        self.service.open_session = slow_start
        self.slow()
        wire = self.serve()
        started, slow = wire.send('start', mic='1'), wire.send('list_calls')
        muted, loud, stopped = wire.send('mute_mic', muted=True), wire.send('mute_mic', muted=False), wire.send('stop')
        time.sleep(.2)
        self.assertNotIn(stopped, self.mirror.replies)
        opened.set()
        reply = wire.reply(stopped)
        self.assertIsNotNone(reply, 'stop waited for the slow command')
        self.assertTrue(reply['changed'])
        self.assertTrue(all(self.mirror.replies[number]['ok'] for number in (started, muted, loud)))
        self.assertFalse(self.mirror.state['microphone']['muted'])
        self.assertNotIn(slow, self.mirror.replies)

    def test_second_start_neither_holds_the_urgent_ones_nor_records_later(self):
        opened, real = [], self.service.open_session
        self.service.open_session = lambda devices: opened.append(devices) or real(devices)
        self.slow()
        wire = self.record()
        wire.send('list_calls')
        self.assertTrue(self.entered.wait(10))
        again, muted, stopped = wire.send('start', mic='1'), wire.send('mute_mic', muted=True), wire.send('stop')
        for number in (again, muted, stopped):
            self.assertIsNotNone(wire.reply(number), 'an urgent command waited behind the second start')
        self.assertEqual(self.mirror.replies[again]['error']['code'], 'busy')
        self.assertTrue(self.mirror.replies[muted]['ok'])
        self.assertTrue(self.mirror.replies[stopped]['changed'])
        self.assertTrue(self.mirror.wait(lambda m: self.phase() == 'done', 30))
        self.release.set()
        self.assertTrue(wire.ask('dismiss_recovered')['ok'])  # Everything before it has been done.
        self.assertEqual(len(opened), 1)
        self.assertTrue(wire.ask('start', mic='1')['ok'])  # A new one, after the call, works.

    def test_second_start_behind_the_first_does_not_hold_the_stop(self):
        opening, opened = self.service.open_session, []

        def slow_start(devices):
            opened.append(devices)
            self.entered.set()
            go.wait(30)
            return opening(devices)

        go = threading.Event()
        self.addCleanup(go.set)
        self.service.open_session = slow_start
        self.slow()
        wire = self.serve()
        wire.send('start', mic='1')
        self.assertTrue(self.entered.wait(10))
        wire.send('list_calls')
        again, stopped = wire.send('start', mic='1'), wire.send('stop')
        self.assertEqual((wire.reply(again) or dict(error=dict(code=None)))['error']['code'], 'busy')
        go.set()
        self.assertTrue((wire.reply(stopped) or dict(changed=None))['changed'])
        self.release.set()
        self.assertTrue(self.mirror.wait(lambda m: self.phase() == 'done', 30))
        self.assertTrue(wire.ask('dismiss_recovered')['ok'])
        self.assertEqual(len(opened), 1)

    def test_hanging_start_does_not_hold_the_end_and_never_records(self):
        opening, late, done = self.service.open_session, [], threading.Event()

        def hangs(devices):
            self.entered.set()
            self.release.wait(60)
            late.append(opening(devices))
            return late[0]

        start = self.service.commands['start']

        def watched(**args):
            try:
                return start(**args)
            finally:
                done.set()

        self.service.open_session = hangs
        with patch.dict(self.service.commands, start=watched):
            self.service.commands['start'].__signature__ = signature(start)
            wire = self.serve()
            wire.send('start', mic='1')
            self.assertTrue(self.entered.wait(10))
            self.assertTrue(wire.close(6), 'the end waited for the start that hangs')
            self.release.set()
            self.assertTrue(done.wait(20))
        late[0].worker.join(20)
        self.assertFalse(late[0].worker.is_alive())
        self.assertIsNone(self.service.session)
        self.assertIsNone(self.mirror.state['session'])

    def test_call_that_has_begun_is_saved_though_its_start_hangs(self):
        choose = self.service.microphone.choose

        def hangs(device, *emit):
            with self.service.microphone.lock:  # As a headset that does not answer.
                self.entered.set()
                self.release.wait(60)
                return choose(device, *emit)

        self.service.microphone.choose = hangs
        wire = self.serve()
        wire.send('start', mic='1')
        self.assertTrue(self.entered.wait(10))
        with patch('service.RELEASE_S', 1, create=True):
            self.assertTrue(wire.close(10), 'the end waited for the start that hangs')
        folder = self.service.session.folder
        self.assertFalse(self.service.session.worker.is_alive())
        self.assertTrue((folder / 'session.json').is_file())

    def test_headset_that_hangs_does_not_hold_the_stop(self):
        choose, chosen = self.service.microphone.choose, []

        def hangs(device, *emit):
            if device is not None:
                self.entered.set()
                self.release.wait(60)
            chosen.append(device and device['name'])
            return choose(device, *emit)

        self.service.microphone.choose = hangs
        wire = self.serve()
        started = wire.send('start', mic='1')
        self.assertTrue(self.entered.wait(10))
        muted, stopped = wire.send('mute_mic', muted=True), wire.send('stop')
        reply = wire.reply(stopped)
        self.assertIsNotNone(reply, 'stop waited for the headset')
        self.assertTrue(reply['changed'])
        self.assertTrue(self.mirror.wait(lambda m: self.phase() == 'done', 10), 'the call was not saved')
        self.assertTrue((self.service.session.folder / 'session.json').is_file())
        self.assertNotIn(started, self.mirror.replies)
        self.release.set()
        self.assertIsNotNone(wire.reply(started, 10))
        self.assertIsNotNone(wire.reply(muted, 10))
        self.assertTrue(wire.ask('dismiss_recovered')['ok'])
        self.assertIsNone(chosen[-1])  # Whatever was late, the microphone of the ended call is let go.
        self.assertEqual(self.service.microphone.current, [])
        self.assertIsNone(self.mirror.state['microphone']['muted'])
        self.assertEqual(self.phase(), 'done')
        self.assertTrue(wire.ask('start', mic='1')['ok'])  # The next call has its microphone.
        self.assertTrue(wire.ask('mute_mic', muted=True)['ok'])

    def test_switch_that_hangs_does_not_hold_the_stop_or_the_end(self):
        for end in (False, True):
            with self.subTest(end=end):
                self.release.clear(), self.entered.clear()
                service, mirror = self.another()
                wire = Wire(service, mirror)
                try:
                    self.assertTrue(wire.ask('start', mic='1')['ok'])
                    mute, switched = service.microphone.mute, threading.Event()

                    def hangs(*args):
                        self.entered.set()
                        self.release.wait(60)
                        try:
                            return mute(*args)
                        finally:
                            switched.set()

                    service.microphone.mute = hangs
                    wire.send('mute_mic', muted=True)
                    self.assertTrue(self.entered.wait(10))
                    if end:
                        with patch('service.RELEASE_S', 1):
                            self.assertTrue(wire.close(10), 'the end waited for the switch')
                        self.assertFalse(service.session.worker.is_alive())
                    else:
                        stopped = wire.reply(wire.send('stop'))
                        self.assertIsNotNone(stopped, 'stop waited for the switch')
                        self.assertTrue(stopped['changed'])
                        self.assertTrue(mirror.wait(lambda m: m.state['session']['phase'] == 'done', 10))
                finally:
                    self.release.set()
                    self.assertTrue(switched.wait(10))  # It writes into the folder of the test.
                    if not end:
                        self.assertTrue(wire.close())

    def test_usual_look_at_the_microphone_that_hangs_holds_nothing(self):
        for end in (False, True):
            with self.subTest(end=end):
                self.release.clear(), self.entered.clear()
                service, mirror = self.another()
                wire = Wire(service, mirror)
                try:
                    self.assertTrue(wire.ask('start', mic='1')['ok'])
                    self.assertTrue(mirror.wait(lambda m: m.state['session']['phase'] == 'live', 30))
                    read = service.microphone.read

                    def hangs(name):
                        self.entered.set()
                        self.release.wait(60)
                        return read(name)

                    service.microphone.read = hangs
                    self.assertTrue(self.entered.wait(10))
                    if end:
                        with patch('service.RELEASE_S', 1):
                            self.assertTrue(wire.close(10), 'the end waited for the microphone')
                        self.assertFalse(service.session.worker.is_alive())
                        self.assertTrue((service.session.folder / 'session.json').is_file())
                    else:
                        self.assertTrue((wire.reply(wire.send('stop')) or dict(changed=None))['changed'])
                        self.assertTrue(mirror.wait(lambda m: m.state['session']['phase'] == 'done', 10), 'the call was not ended')
                        self.release.set()
                        # It is let go, and the next call has it again.
                        self.assertTrue(mirror.wait(lambda m: not service.microphone.current, 10))
                        self.assertTrue(wire.ask('start', mic='1')['ok'])
                        self.assertTrue(wire.ask('mute_mic', muted=True)['ok'])
                finally:
                    self.release.set()
                    if not end:
                        self.assertTrue(wire.close())

    def test_list_of_devices_that_hangs_does_not_hold_the_end(self):
        opened = []
        self.service.open_session = opened.append

        def hangs():
            self.entered.set()
            self.release.wait(60)
            return DEVICES

        self.service.list_devices = hangs
        wire = self.serve()
        self.assertTrue(self.entered.wait(10))
        wire.send('start', mic='1')
        self.assertTrue(wire.close(10), 'the end waited for the devices')
        self.release.set()
        self.assertEqual(opened, [])

    def test_start_waiting_at_the_end_never_records(self):
        calls, real = [], self.service.open_session
        self.service.open_session = lambda devices: calls.append(devices) or real(devices)
        self.slow()
        wire = self.serve()
        wire.send('list_calls')
        self.assertTrue(self.entered.wait(10))
        wire.send('start', mic='1')
        threading.Timer(.3, self.release.set).start()
        self.assertTrue(wire.close(20))
        self.assertEqual(self.ran, ['list_calls'])
        self.assertEqual(calls, [])
        self.assertIsNone(self.mirror.state['session'])
        with self.assertRaises(CommandError):
            self.service.start(mic='1')
        self.assertEqual(calls, [])

    def test_nothing_dangerous_begins_after_the_end(self):
        for name in ('delete_items', 'delete_call', 'import_vd', 'start_minutes', 'set_recordings', 'rename_call', 'fix_text'):
            self.service.commands[name] = lambda name=name: self.ran.append(name) or True
        self.slow()
        wire = self.serve()
        wire.send('list_calls')
        self.assertTrue(self.entered.wait(10))
        for name in ('delete_items', 'rename_call', 'delete_call', 'import_vd', 'start_minutes', 'set_recordings', 'fix_text'):
            wire.send(name)
        threading.Timer(.3, self.release.set).start()
        self.assertTrue(wire.close(20))
        self.assertEqual(self.ran, ['list_calls', 'rename_call', 'fix_text'])  # What a person has written is not lost.

    def test_closing_ends_a_long_deletion_between_two_recordings(self):
        vd_import.run(self.vd, self.recordings)
        calls = [call['id'] for call in list_calls(self.recordings)]
        self.service.restore = None

        def remove(folder):
            self.entered.set()
            self.release.wait(60)
            folder.rename(self.root / folder.name)

        for project in (False, True):
            with self.subTest(project=project):
                self.service.remove = remove
                storage = vd_import.Projects(self.recordings)
                project_id = storage.read()[0]['id']
                # One thread of ours deletes, the program is closed meanwhile.
                found = []

                def delete():
                    try:
                        found.append(self.service.command('delete_project_with_calls', dict(project=project_id)) if project else
                                     self.service.command('delete_items', dict(calls=calls, projects=[])))
                    except CommandError as error:
                        found.append(error)

                thread = threading.Thread(target=delete)
                thread.start()
                self.assertTrue(self.entered.wait(10))
                self.service.closing.set()
                self.release.set()
                thread.join(20)
                left = [call for call in calls if (self.recordings / call).is_dir()]
                self.assertEqual(len(left), 1)
                self.assertEqual(storage.read()[0]['calls'], left)
                # As it was, for the second way.
                self.service.closing.clear(), self.entered.clear(), self.release.clear()
                for call in calls:
                    if call not in left:
                        (self.root / call).rename(self.recordings / call)
                with storage.change() as data:
                    data.clear()
                    storage.create(data, calls, 'Курс')

    def test_slow_state_of_a_file_does_not_hold_the_stop(self):
        """Every reading of the database in turn, not only the first."""
        vd_import.run(self.vd, self.recordings)
        call = next(call['id'] for call in list_calls(self.recordings) if call['file']['source']['error'] is None)
        real = file_jobs.imported
        for action in ('find_text', 'find_speakers', 'recognize_again'):
            for slow_one in (1, 2):
                with self.subTest(action, reading=slow_one):
                    self.release.clear(), self.entered.clear()
                    service, mirror = self.another()
                    wire, times = Wire(service, mirror), []
                    try:
                        self.assertTrue(wire.ask('start', mic='1')['ok'])

                        def slow(folder):
                            times.append(folder)
                            if len(times) == slow_one:
                                self.entered.set()
                                self.release.wait(60)
                            return real(folder)

                        with patch('file_jobs.imported', slow):
                            number = wire.send(action, call=call)
                            self.assertTrue(self.entered.wait(10))
                            stopped = wire.reply(wire.send('stop'))
                            self.assertIsNotNone(stopped, 'stop waited for the database of the file')
                            self.assertTrue(stopped['changed'])
                            # Nobody else takes the recording meanwhile.
                            self.assertTrue(service.file_jobs.busy(self.recordings / call))
                            self.release.set()
                            self.assertTrue(wire.reply(number, 10)['ok'])
                    finally:
                        self.release.set()
                        self.assertTrue(wire.close())

    def test_slow_source_of_a_file_does_not_hold_the_stop(self):
        vd_import.run(self.vd, self.recordings)
        call = next(call['id'] for call in list_calls(self.recordings) if call['file']['source']['error'] is None)
        folder = self.recordings / call
        for action in ('find_text', 'find_speakers', 'recognize_again', 'enqueue', 'file_done'):
            with self.subTest(action):
                self.release.clear(), self.entered.clear()
                service, mirror = self.another()
                service.media_jobs.pending.clear()  # It has found the recording at the start.
                wire = Wire(service, mirror)
                try:
                    self.assertTrue(wire.ask('start', mic='1')['ok'])
                    real = file_audio.identify

                    def slow(path):
                        self.entered.set()
                        self.release.wait(60)
                        return real(path)

                    with patch('file_jobs.identify', slow), patch('file_transcription.identify', slow):
                        if action == 'enqueue':
                            other = threading.Thread(target=service.media_jobs.enqueue, args=(folder,), daemon=True)
                            other.start()
                        elif action == 'file_done':  # The worker of the files tells it under the common lock.
                            def done():
                                with service.lock:
                                    service.file_progress(dict(call=call, state='done', stage='done', processed_s=1))
                                service.media_jobs.tick()
                            other = threading.Thread(target=done, daemon=True)
                            other.start()
                        else:
                            wire.send(action, call=call)
                        self.assertTrue(self.entered.wait(10))
                        stopped = wire.reply(wire.send('stop'))
                        self.assertIsNotNone(stopped, 'stop waited for the disk of the file')
                        self.assertTrue(stopped['changed'])
                        self.release.set()
                        if action in ('enqueue', 'file_done'):
                            other.join(10)
                            self.assertFalse(other.is_alive())
                finally:
                    self.release.set()
                    self.assertTrue(wire.close())

    def another(self):
        """A service that works with files, too. Nothing recognizes them here."""
        mirror = Mirror()
        with patch('file_jobs.FileJobs.watch'):
            service = CallService(lambda _: DemoSession(self.recordings, pace=0.05), lambda: DEVICES, mirror,
                                  recordings=Recordings(self.recordings, self.root / 'personal.json'),
                                  connections=DemoConnections(keys=Keys(self.root / 'keys.json')),
                                   microphone=demo_microphone(self.root, None), vd_workspace=self.vd, file_settings=dict)
        return service, mirror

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
        real, times = vd_import.write_new, []

        def held(path, data):
            if path.name == 'session.json':
                times.append(path)
                if len(times) == self.hold_at:
                    self.entered.set()
                    self.release.wait(60)
            real(path, data)

        self.hold_at = 2
        self.enterContext(patch('vd_import.write_new', held))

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

    def test_folder_of_recordings_does_not_change_under_the_import(self):
        other = self.root / 'other'
        wire = self.serve()
        moving = wire.send('import_vd')
        self.assertTrue(self.entered.wait(10))
        refused = wire.ask('set_recordings', AT_ONCE, folder=str(other))
        self.assertEqual(refused['error']['code'], 'busy')
        # Another copy of the program may still change it: the whole move goes where it began.
        self.service.recordings.choose(other)
        self.release.set()
        self.assertEqual(wire.reply(moving, 30)['report']['moved'], 2)
        self.assertEqual(len(list_calls(self.recordings)), 2)
        self.assertEqual(len(vd_import.Projects(self.recordings).read()), 1)
        self.assertEqual(list(other.iterdir()) if other.exists() else [], [])
        self.assertEqual(self.mirror.state['vd_import'], dict(found=True, offered=False))  # Nothing is in the new folder.
        self.assertTrue(wire.ask('set_recordings', folder=str(self.recordings))['ok'])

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
