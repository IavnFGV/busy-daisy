import ast
import io
import json
from pathlib import Path
import subprocess
import sys
import threading
import time
import unittest
from unittest.mock import patch

from channel import serve
from demo import DEVICES, DemoSession
from segment import RATE, Word
from service import CallService, CommandError, Hearing
from session import Session, load_utterances
from settings import Recordings
from test_session import Signal, TestVAD, workspace_temp


ROOT = Path(__file__).resolve().parent


class Mirror:
    """What an interface knows: built only from messages."""

    def __init__(self):
        self.ready = threading.Condition()
        self.state = None
        self.replies = {}
        self.meters = []
        self.microphone_logs = []
        self.outside_logs = []
        self.call_updates = []
        self.work_updates = []

    def __call__(self, message):
        message = json.loads(json.dumps(message))
        with self.ready:
            kind = message.pop('type')
            if kind == 'snapshot':
                self.state = message['state']
                if self.state['session']:
                    self.open(self.state['session'])
            elif kind == 'session_started':
                self.open(message['session'])
            elif kind == 'session':
                self.state['session'].update(message['session'])
            elif kind == 'utterance':
                self.state['session']['utterances'][message['utterance']['id']] = message['utterance']
            elif kind == 'draft':
                self.state['session']['drafts'][message['track']] = message['text']
            elif kind == 'meter':
                self.meters.append(message['levels'])
            elif kind == 'outside_log':
                self.outside_logs.append(message)
            elif kind == 'microphone_log':
                self.microphone_logs.append(message)
            elif kind == 'work':
                self.work_updates.append(message['work'])
            elif kind == 'call_updated':
                self.call_updates.append(message['call_updated'])
            elif kind == 'session_closed':
                self.state['session'] = None
            elif kind == 'reply':
                self.replies[message['id']] = message
            else:
                self.state[kind] = message[kind]
            self.ready.notify_all()

    def open(self, session):
        self.state['session'] = {**session, 'utterances': {u['id']: u for u in session['utterances']}}

    def wait(self, check, timeout=60):  # A busy computer starts a process of low priority in 15 seconds.
        with self.ready:
            return self.ready.wait_for(lambda: check(self), timeout)

    def labels(self):
        rows = self.state['session']['utterances']
        return [part['label'] for key in sorted(rows) for part in rows[key]['parts']]


class HearingTests(unittest.TestCase):
    def test_hint_comes_late_leaves_by_itself_and_never_returns(self):
        mic, system = Hearing('mic'), Hearing('system')
        # Knocks are not words, so a loud microphone still gets the hint.
        self.assertEqual([mic.look(.9, False, 100 + t) for t in (0, 59, 61, 119, 121, 500)],
                         [False, False, True, True, False, False])
        self.assertEqual([system.look(level, False, 100 + t) for t, level in ((0, 0), (31, 0), (32, .01), (33, 0))],
                         [False, True, False, False])
        early = Hearing('mic')
        self.assertFalse(early.look(.1, True, 100) or early.look(0, False, 170))


class ServiceTests(unittest.TestCase):
    def setUp(self):
        self.folder = self.enterContext(workspace_temp())
        self.mirror = Mirror()

    def demo(self):
        service = CallService(lambda _: DemoSession(self.folder, pace=0.02), lambda: DEVICES, self.mirror)
        self.addCleanup(service.close)
        service.snapshot()
        service.refresh_devices()
        return service

    def phase(self, name):
        self.assertTrue(self.mirror.wait(lambda m: m.state['session'] and m.state['session']['phase'] == name))

    def test_call_edits_and_files_match_the_published_state(self):
        service, mirror = self.demo(), self.mirror
        self.assertEqual(mirror.state['devices']['mic'], [dict(id='1', name='Учебный микрофон')])
        service.command('start', dict(mic='1', system='2'))
        with self.assertRaises(CommandError) as busy:
            service.command('start', dict(mic='1'))
        self.assertEqual(busy.exception.code, 'busy')
        self.assertTrue(mirror.wait(lambda m: len(m.state['session']['utterances']) == 11))
        service.command('rename_speaker', dict(speaker=1, name=' Марта '))
        self.assertTrue(mirror.wait(lambda m: m.labels()[0] == 'Марта'))
        service.command('stop', {})
        self.phase('done')
        self.assertEqual(mirror.state['session']['speakers_state'], 'done')
        self.assertEqual([(s['id'], s['state']) for s in mirror.state['session']['stages']],
                         [('speech', 'ready'), ('text', 'ready'), ('speakers', 'ready')])
        # After the call the pump has ended; edits must still reach the interface and the file.
        service.command('assign_speaker', dict(utterance=4, offset=0, into=2))
        service.command('merge_speakers', dict(speaker=3, into=1))
        self.assertEqual(mirror.labels()[4:6], ['Собеседник 2', 'Марта'])
        saved = load_utterances(service.session.folder / 'session.json')
        self.assertEqual(sorted(mirror.labels()), sorted(row['speaker'] for row in saved))
        self.assertEqual([s['name'] for s in mirror.state['session']['speakers']], ['Марта', 'Собеседник 2'])
        service.command('undo_speaker', {})
        self.assertEqual(mirror.labels()[5], 'Собеседник 3')
        live = mirror.state
        service.snapshot()
        self.assertEqual(mirror.state, live)
        service.command('start', dict(mic='1', system='2'))
        self.assertLess(len(mirror.state['session']['utterances']), 11)

    def test_chosen_folder_is_used_by_every_copy(self):
        personal, shared = self.folder / 'personal.json', self.folder / 'Общие звонки'
        personal.write_text('{"encoder_device": "CPU"}', encoding='utf-8')
        copies = [Recordings(self.folder / name, personal) for name in ('installed', 'source')]
        service = CallService(lambda _: DemoSession(copies[0].folder, pace=0.02), lambda: DEVICES, self.mirror, recordings=copies[0])
        self.addCleanup(service.close)
        service.snapshot()
        service.refresh_devices()
        self.assertEqual(self.mirror.state['recordings'], dict(folder=str(self.folder / 'installed'), default=True, cloud=False, sound_days=None,
                                                                   speech_model='gigaam'))
        for bad in ('calls', 5, ''):
            with self.assertRaises(CommandError):
                service.command('set_recordings', dict(folder=bad))
        (self.folder / 'file').touch()
        with self.assertRaises(CommandError) as refused:
            service.command('set_recordings', dict(folder=str(self.folder / 'file')))
        self.assertEqual(refused.exception.code, 'storage')
        self.assertTrue(service.command('set_recordings', dict(folder=str(shared))))
        self.assertEqual(self.mirror.state['recordings'], dict(folder=str(shared), default=False, cloud=False, sound_days=None,
                                                                   speech_model='gigaam'))
        self.assertEqual(copies[1].folder, shared)
        self.assertEqual(list(shared.iterdir()), [])
        service.command('start', dict(mic='1', system='2'))
        self.assertEqual(service.session.folder.parent, shared)
        with patch.dict('os.environ', {'OneDrive': str(self.folder)}):
            self.assertTrue(copies[1].state()['cloud'])
        copies[1].choose(None)
        self.assertEqual(copies[0].folder, self.folder / 'installed')
        self.assertEqual(json.loads(personal.read_text(encoding='utf-8')), dict(encoder_device='CPU'))

    def test_bad_commands_are_refused(self):
        service = self.demo()
        for name, args, code in [('delete_all', {}, 'unknown_command'), ('stop', dict(now=1), 'bad_arguments'),
                                 ('start', [], 'bad_arguments'), ('start', {}, 'no_device'),
                                 ('start', dict(mic='99'), 'device_missing'), ('undo_speaker', {}, 'no_session')]:
            with self.subTest(name=name, args=args), self.assertRaises(CommandError) as refused:
                service.command(name, args)
            self.assertEqual(refused.exception.code, code)
        self.assertFalse(service.command('stop', {}))
        service.command('start', dict(mic='1', system='2'))
        for speaker in (77, True, '1', None):
            with self.assertRaises(CommandError):
                service.command('rename_speaker', dict(speaker=speaker, name='Имя'))

    def test_device_removed_before_start_requires_a_new_choice(self):
        service = self.demo()
        service.list_devices = lambda: dict(mic=[], system=DEVICES['system'])
        with self.assertRaises(CommandError) as removed:
            service.start(mic='1', system='2')
        self.assertEqual(removed.exception.code, 'device_missing')
        self.assertEqual(self.mirror.state['devices']['mic'], [])
        self.assertTrue(service.start(system='2'))

    def test_device_loss_and_recovery_notices(self):
        service = self.demo()
        service.start(mic='1', system='2')
        service.handle(service.session, 'lost', ('system', 'устройство отключено'))
        self.assertTrue(any(n['code'] == 'device_system' for n in self.mirror.state['notices']))
        service.handle(service.session, 'lost', ('system', None))
        self.assertFalse(any(n['code'] == 'device_system' for n in self.mirror.state['notices']))

    def test_closed_channel_saves_a_real_session(self):
        class ASR:
            device = 'CPU'

            def decode(self, _pcm, origin):
                return [Word('Проверка', origin, None)]

        opened = []

        def open_session(devices):
            opened.append(devices)
            return Session({'recordings': self.folder}, {t: lambda _: Signal(3000) for t in ('mic', 'system')},
                           duration=3 * RATE, models=(TestVAD(), ASR()))

        service = CallService(open_session, lambda: DEVICES, self.mirror)

        def lines():
            yield json.dumps(dict(id=1, command='start', args=dict(mic='1')))
            yield 'not json'
            yield json.dumps(dict(id=2, command='nope'))
            time.sleep(0.8)

        serve(service, self.mirror, lines())
        self.assertIsNone(opened[0]['system'])
        self.assertTrue(self.mirror.replies[1]['ok'])
        self.assertEqual(self.mirror.replies[None]['error']['code'], 'bad_request')
        self.assertEqual(self.mirror.replies[2]['error']['code'], 'unknown_command')
        self.assertEqual(self.mirror.state['session']['phase'], 'done')
        self.assertEqual(self.mirror.state['session']['device'], 'CPU')
        self.assertTrue((service.session.folder / 'session.json').exists())
        # What the interface calls saved is what is in the files, without their headers.
        files = [service.session.folder / f'{track}.wav' for track in ('mic', 'system')]
        self.assertEqual(self.mirror.state['session']['written_bytes'], sum(f.stat().st_size - 44 for f in files))
        self.assertTrue(any(levels['mic'] > 0 for levels in self.mirror.meters))

    def test_recovers_flushed_text_and_edit_after_process_death(self):
        child = """
import os, sys
from pathlib import Path
from demo import DemoSession

try:
    session = DemoSession(Path(sys.argv[1]), pace=0.01)
    while session.events.get(timeout=5)[0] != 'speaker_update':
        pass
    assert session.edit_speaker(speaker=1, name='Марта')
    print(session.folder.name, flush=True)
    sys.stdin.buffer.read(1)
finally:
    os._exit(0)
"""
        with subprocess.Popen([sys.executable, '-B', '-c', child, str(self.folder)], cwd=ROOT, stdin=subprocess.PIPE,
                              stdout=subprocess.PIPE) as process:
            timer = threading.Timer(10, process.kill)
            timer.start()
            try:
                name = process.stdout.readline().strip().decode()
                self.assertTrue(name)
                folder = self.folder / name
                journal = folder / 'transcript.jsonl'
                self.assertIn('Марта', journal.read_text(encoding='utf-8'))
                loader = dict(open_session=None, list_devices=None, publish=self.mirror,
                              recordings=Recordings(self.folder, self.folder / 'personal.json'))
                CallService(**loader)
                self.assertTrue(journal.exists())
                self.assertFalse((folder / 'session.json').exists())
            finally:
                process.stdin.close()
                process.wait(timeout=10)
                timer.cancel()
        with journal.open('ab') as file:
            file.write(b'[[{"utterance_id":')
        audio = folder / 'system.wav'
        audio.write_bytes(b'leave audio alone')
        CallService(**loader).snapshot()
        rows = load_utterances(folder / 'session.json')
        self.assertEqual(rows[0]['speaker'], 'Марта')
        self.assertFalse(rows[0]['speaker_pending'])
        self.assertIn('Марта', (folder / 'session.txt').read_text(encoding='utf-8'))
        self.assertFalse(journal.exists())
        self.assertEqual(audio.read_bytes(), b'leave audio alone')
        self.assertEqual(self.mirror.state['notices'], [])

    def test_recovered_calls_are_published_and_dismissed(self):
        named, plain = self.folder / '20261219-100000-000000001', self.folder / '20261219-100001-000000002'
        for folder in (named, plain):
            folder.mkdir()
            part = dict(utterance_id=0, start=0.0, end=1.0, track='mic', speaker='Я', text='Привет', overlap=False,
                        speaker_level='certain', speaker_manual=False, speaker_reason=None, speaker_id=1, status='ok',
                        failed_chunks=0, empty_chunks=0)
            (folder / 'transcript.jsonl').write_text(json.dumps([[part]]) + '\n', encoding='utf-8')
        (named / 'recording.json').write_text('{"title":"Первый звонок"}', encoding='utf-8')
        service = CallService(open_session=None, list_devices=None, publish=self.mirror,
                              recordings=Recordings(self.folder, self.folder / 'personal.json'))
        self.addCleanup(service.close)
        service.snapshot()
        self.assertEqual(self.mirror.state['recovered'],
                         [dict(id=named.name, title='Первый звонок'), dict(id=plain.name, title=None)])
        self.assertEqual(self.mirror.state['notices'], [])
        self.assertFalse((named / 'transcript.jsonl').exists())
        self.assertTrue((plain / 'session.json').exists())
        self.assertTrue(service.command('dismiss_recovered', {}))
        self.assertEqual(self.mirror.state['recovered'], [])
        self.assertFalse(service.command('dismiss_recovered', {}))

    def test_a_later_error_does_not_hide_that_there_will_be_no_text(self):
        service = self.demo()
        service.start(mic='1')
        for event in (('text_lost', 'Текста не будет'), ('error', 'Сбой обработки (ValueError)')):
            service.session.events.put(event)
        self.assertTrue(self.mirror.wait(lambda m: {'text_lost', 'processing'} <= {n['code'] for n in m.state['notices']}))
        self.assertIn(self.mirror.state['session']['phase'], ('loading', 'live'))
        service.session.events.put(('text_late', 'Ждём'))
        self.assertTrue(self.mirror.wait(lambda m: dict(code='text_late', level='info', message='Ждём') in m.state['notices']))
        service.session.events.put(('text_late', None))
        self.assertTrue(self.mirror.wait(lambda m: {n['code'] for n in m.state['notices']} == {'text_lost', 'processing'}))
        service.stop()
        self.phase('done')

    def test_failed_final_save_keeps_journal_and_separate_notice(self):
        service = self.demo()
        service.start(mic='1')
        self.assertTrue(self.mirror.wait(lambda m: len(m.state['session']['utterances']) > 0))
        folder = service.session.folder
        service.session.events.put(('error', 'Сбой обработки (ValueError)'))
        with patch('session.write_transcript', side_effect=OSError('private')):
            service.stop()
            self.phase('save_failed')
            self.assertFalse(service.retry_save())
            self.assertEqual(self.mirror.state['session']['phase'], 'save_failed')
        notices = {n['code']: n['message'] for n in self.mirror.state['notices']}
        self.assertEqual(notices['processing'], 'Сбой обработки (ValueError)')
        self.assertEqual(notices['save_error'], 'Не удалось сохранить расшифровку (OSError)')
        self.assertTrue((folder / 'transcript.jsonl').is_file())
        self.assertTrue(service.retry_save())
        self.phase('done')
        self.assertTrue(load_utterances(folder / 'session.json'))
        self.assertFalse((folder / 'transcript.jsonl').exists())

    def test_stop_does_not_replace_done(self):
        service = self.demo()
        service.start(mic='1')
        stop = service.session.stop

        def finish_before_returning():
            stop()
            self.phase('done')

        with patch.object(service.session, 'stop', new=finish_before_returning):
            service.stop()
        self.assertEqual(self.mirror.state['session']['phase'], 'done')

    def test_old_pump_cannot_update_or_follow_new_call(self):
        entered, release = threading.Event(), threading.Event()
        sessions = []

        class OldDemo(DemoSession):
            def status(self):
                entered.set()
                release.wait(5)
                return 99, 99, 99

        def open_session(_):
            session = (DemoSession if sessions else OldDemo)(self.folder, pace=0.02)
            sessions.append(session)
            return session

        service = CallService(open_session, lambda: DEVICES, self.mirror)
        self.addCleanup(service.close)
        self.addCleanup(lambda: service.session and service.session.stop())
        service.snapshot()
        service.refresh_devices()
        service.start(mic='1')
        old, pump = service.session, service.pump_thread
        try:
            self.assertTrue(entered.wait(3))
            old.stop()
            old.worker.join(3)
            service.drain(old)
            self.phase('done')
            service.start(mic='1')
            service.handle(old, 'error', 'старая ошибка')
            service.handle(old, 'draft', ('mic', 'старый черновик'))
        finally:
            release.set()
            pump.join(2)
        self.assertFalse(pump.is_alive())
        self.assertNotEqual(self.mirror.state['session']['queue'], 99)
        self.assertNotEqual(self.mirror.state['session']['drafts']['mic'], 'старый черновик')
        self.assertEqual(self.mirror.state['notices'], [])

    def test_eof_saves_when_stdout_pipe_is_full(self):
        child = """
import sys
from pathlib import Path
import main
import recorder
from session import Session
from test_recorder import FAKE_RECORDER
from test_session import TestVAD

main.wasapi_devices = lambda: {'mic': [{'index': 1, 'name': 'x' * 262144, 'isLoopbackDevice': False}], 'system': []}
recorder.COMMAND = [sys.executable, '-B', '-c', FAKE_RECORDER]
main.Session = lambda settings, sources, recorder: Session(settings, sources, recorder=recorder, models=(TestVAD(), None))
main.personal_settings = lambda: Path(sys.argv[1]) / 'personal.json'
main.run_core({'own_recordings': Path(sys.argv[1])})
"""
        with subprocess.Popen([sys.executable, '-B', '-c', child, str(self.folder)], cwd=ROOT, stdin=subprocess.PIPE,
                              stdout=subprocess.PIPE, stderr=subprocess.PIPE) as process:
            process.stdin.write(b'{"id":1,"command":"start","args":{"mic":"1"}}\n')
            process.stdin.close()
            try:
                self.assertEqual(process.wait(timeout=60), 0)
            finally:
                if process.poll() is None:
                    process.kill()
                    process.wait()
            self.assertEqual(process.stderr.read(), b'')
        self.assertEqual(len(list(self.folder.glob('*/session.json'))), 1)
        self.assertEqual(len(list(self.folder.glob('*/session.txt'))), 1)

    def test_process_speaks_only_json(self):
        commands = [dict(id=1, command='start', args=dict(mic='1', system='2')), dict(id=2, command='stop')]
        child = """
from contextlib import nullcontext
import sys
import main
main.TemporaryDirectory = lambda **_: nullcontext(sys.argv[1])
main.run_core({}, demo=True)
"""
        done = subprocess.run([sys.executable, '-B', '-c', child, str(self.folder)], cwd=ROOT, timeout=60,
                              input='\n'.join(map(json.dumps, commands)).encode(), capture_output=True)
        self.assertEqual(done.returncode, 0, done.stderr.decode(errors='replace'))
        messages = [json.loads(line) for line in io.BytesIO(done.stdout)]
        self.assertEqual(messages[0]['type'], 'snapshot')
        self.assertEqual([m['id'] for m in messages if m['type'] == 'reply'], [1, 2])
        self.assertIn(dict(phase='done'), [{k: v for k, v in m['session'].items() if k == 'phase'}
                                           for m in messages if m['type'] == 'session'])


    @unittest.skipUnless(sys.platform == 'win32', 'Windows pipes')
    def test_waiting_for_a_command_does_not_block_library_loading(self):
        # The speech detector needs this library. Its Fortran runtime queries the standard input.
        child = """
import os, threading, time
from channel import private_stdin
commands = private_stdin()
threading.Thread(target=commands.readline, daemon=True).start()
time.sleep(0.3)
import scipy.linalg
print('loaded', flush=True)
os._exit(0)
"""
        with subprocess.Popen([sys.executable, '-B', '-c', child], cwd=ROOT, stdin=subprocess.PIPE,
                              stdout=subprocess.PIPE) as process:
            timer = threading.Timer(20, process.kill)
            timer.start()
            try:
                self.assertEqual(process.stdout.readline().strip(), b'loaded')
            finally:
                timer.cancel()


class Boundaries(unittest.TestCase):
    def test_engine_and_service_do_not_know_the_interface(self):
        engine = ('audio', 'clustering', 'pipes', 'recorder', 'segment', 'recognition', 'diarization', 'diarization_models', 'microphone', 'headset', 'session',
                  'keys', 'minutes', 'minutes_models', 'minutes_keeper', 'file_audio', 'file_transcription')
        for name in (*engine, 'service'):
            tree = ast.parse((ROOT / f'{name}.py').read_text(encoding='utf-8-sig'))
            used = {alias.name.split('.')[0] for node in ast.walk(tree) if isinstance(node, ast.Import)
                    for alias in node.names}
            used |= {node.module.split('.')[0] for node in ast.walk(tree) if isinstance(node, ast.ImportFrom)}
            banned = {'tkinter', 'main', 'channel', 'demo'} | ({'service'} if name in engine else set())
            self.assertFalse(used & banned, name)


if __name__ == '__main__':
    unittest.main()
