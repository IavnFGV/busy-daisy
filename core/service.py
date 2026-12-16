"""Call state, events and commands for any interface. No window, channel or design here.

The contract is described in ARCHITECTURE.md. Everything published is plain JSON.
"""

from contextlib import suppress
from inspect import signature
from pathlib import Path
from queue import Empty
import threading
import time

import psutil

from audio import LABEL, TRACKS
from segment import RATE
from session import recover_recordings


PROTOCOL = 1
BUSY = ('loading', 'live', 'saving')
METER_S = 0.1


class CommandError(Exception):
    def __init__(self, code, message):
        super().__init__(message)
        self.code = code


def wire_part(row):
    return dict(offset=row.get('word_offset', 0), start=row['start'], end=row['end'], text=row['text'],
                speaker=row['speaker_id'], label=row['speaker'], certainty=row['speaker_level'],
                reason=row['speaker_reason'] or ('Говорят двое одновременно' if row['overlap'] else None),
                overlap=row['overlap'], manual=row['speaker_manual'], pending=row['speaker_pending'],
                incomplete=bool(row.get('incomplete') or row['failed_chunks'] or row['empty_chunks']))


def whole(value):
    return isinstance(value, int) and not isinstance(value, bool)


HINT = dict(mic='Я: речи пока не слышно. Если вы уже говорили, наденьте гарнитуру и проверьте, тот ли микрофон выбран и не выключен ли он.',
            system='Собеседники: на выбранном устройстве ничего не играет. Если вы слышите звук, выберите то, где он слышен.')
HINT_AFTER = dict(mic=60, system=30)
HINT_FOR = 60


class Hearing:
    """Decides when to hint that a connected track carries nothing. Only until the first sound or word of a call."""

    def __init__(self, track):
        self.track = track
        self.started = None
        self.settled = False

    def look(self, level, spoke, now):
        self.started = self.started or now
        self.settled |= spoke or (self.track == 'system' and level > 0)
        waited = now - self.started - HINT_AFTER[self.track]
        self.settled |= waited >= HINT_FOR
        return not self.settled and waited >= 0


class CallService:
    """Owns one call at a time.

    `open_session(devices)` gets {track: device or None} and returns a running Session, so the
    place where audio comes from stays outside. `list_devices()` returns {track: [device]}.
    `publish(message)` delivers one JSON-ready dictionary to the interface.
    """

    def __init__(self, open_session, list_devices, publish, processing='local', recordings=None, microphone=None):
        self.open_session = open_session
        self.list_devices = list_devices
        self.recordings = recordings
        self.microphone = microphone
        self.switching = threading.Lock()
        self.publish = publish
        self.lock = threading.RLock()
        self.refreshing = threading.Lock()
        self.reading_events = threading.Lock()
        self.devices = {track: {} for track in TRACKS}
        self.session = None
        self.pump_thread = None
        self.utterances = {}
        self.hearing = {}
        recovery_errors = set(recover_recordings(recordings.folder)) if recordings is not None else set()
        notices = [dict(code=f'recovery_{error}', level='error', message=f'Не удалось восстановить расшифровку ({error})')
                   for error in sorted(recovery_errors)]
        self.state = dict(protocol=PROTOCOL, processing=processing, devices={track: [] for track in TRACKS},
                          session=None, notices=notices, recordings=recordings and recordings.state(),
                          microphone=microphone and microphone.state())
        self.commands = dict(start=self.start, set_recordings=self.set_recordings, stop=self.stop, refresh_devices=self.refresh_devices,
                             rename_speaker=self.rename_speaker, merge_speakers=self.merge_speakers,
                             assign_speaker=self.assign_speaker, undo_speaker=self.undo_speaker, mute_mic=self.mute_mic)

    # Publishing: state changes and their messages share one lock, so a snapshot never misses a change.

    def send(self, **message):
        self.publish(message)

    def snapshot(self):
        """Give a newly connected interface everything it needs."""
        with self.lock:
            session = self.state['session']
            self.send(type='snapshot', state={
                **self.state, 'session': session and {**session, 'utterances': list(self.utterances.values())}})

    def update(self, session, **fields):
        with self.lock:
            if self.session is not session:
                return
            current = self.state['session']
            fields = {key: value for key, value in fields.items() if current.get(key) != value}
            if fields:
                current.update(fields)
                self.send(type='session', session=fields)

    def notice(self, code, message, level='error'):
        with self.lock:
            notices = [n for n in self.state['notices'] if n['code'] != code]
            if message:
                notices.append(dict(code=code, level=level, message=message))
            if notices != self.state['notices']:
                self.state['notices'] = notices
                self.send(type='notices', notices=notices)

    def publish_utterance(self, key, rows):
        item = dict(id=key, track=rows[0]['track'], parts=[wire_part(row) for row in rows])
        with self.lock:
            self.utterances[key] = item
            self.send(type='utterance', utterance=item)

    def publish_speakers(self, session):
        # The session has its own lock. Never take it while holding ours.
        with self.refreshing:
            people, can_undo = session.speakers()
            self.update(session, speakers=[dict(id=i, name=name, count=count) for i, (name, count) in people.items()],
                        can_undo=can_undo)

    def look_at_microphone(self, choose=False, device=None):
        if self.microphone is None:
            return
        # Read and publish together, or an older reading could be published last.
        with self.switching:
            if choose:
                self.microphone.choose(device)
            state = self.microphone.state()
            with self.lock:
                if state != self.state['microphone']:
                    self.state['microphone'] = state
                    self.send(type='microphone', microphone=state)

    # Commands

    def command(self, name, arguments):
        action = self.commands.get(name)
        if action is None:
            raise CommandError('unknown_command', 'Неизвестная команда.')
        try:
            signature(action).bind(**arguments)
        except TypeError as error:
            raise CommandError('bad_arguments', 'Неверные параметры команды.') from error
        return action(**arguments)

    @property
    def active(self):
        return self.active_for()

    def active_for(self, session=None):
        with self.lock:
            return ((session is None or self.session is session) and self.state['session'] is not None
                    and self.state['session']['phase'] in BUSY)

    def refresh_devices(self):
        try:
            found = self.list_devices()
        except Exception as error:
            self.notice('devices', f'Устройства звука недоступны ({type(error).__name__}).')
            return False
        self.notice('devices', None)
        with self.lock:
            self.devices = {track: {str(d['index']): d for d in found[track]} for track in TRACKS}
            self.state['devices'] = {track: [dict(id=key, name=d['name']) for key, d in items.items()]
                                     for track, items in self.devices.items()}
            self.send(type='devices', devices=self.state['devices'])
        return True

    def mute_mic(self, muted):
        """Switch the microphone of the call for every program, not only for this one."""
        if not isinstance(muted, bool):
            raise CommandError('bad_arguments', 'Неверные параметры команды.')
        if self.microphone is None:
            raise CommandError('unavailable', 'Здесь микрофон выключить нельзя.')
        before = self.state['microphone']
        try:
            with self.switching:
                self.microphone.mute(muted)
        except OSError as error:
            raise CommandError('microphone', f"Не удалось {'выключить' if muted else 'включить'} микрофон "
                               f'({type(error).__name__}).') from error
        finally:
            self.look_at_microphone()
        return before != self.state['microphone']

    def set_recordings(self, folder=None):
        """Where the next calls go. None means next to the program."""
        if self.recordings is None:
            raise CommandError('unavailable', 'Здесь папку записей сменить нельзя.')
        if folder is not None and (not isinstance(folder, str) or not Path(folder).is_absolute()):
            raise CommandError('bad_arguments', 'Нужен полный путь к папке.')
        try:
            self.recordings.choose(Path(folder).resolve() if folder is not None else None)
            state = self.recordings.state()
        except (OSError, ValueError) as error:
            raise CommandError('storage', f'Эта папка не подходит: записать в неё не удалось ({type(error).__name__}).') from error
        with self.lock:
            changed = state != self.state['recordings']
            self.state['recordings'] = state
            self.send(type='recordings', recordings=state)
        return changed

    def start(self, mic=None, system=None):
        if self.active:
            raise CommandError('busy', 'Запись уже идёт.')
        chosen = {}
        for track, key in zip(TRACKS, (mic, system)):
            if key is not None and key not in self.devices[track]:
                raise CommandError('device_missing', 'Устройство пропало. Обновите список.')
            chosen[track] = self.devices[track].get(key)
        if not any(chosen.values()):
            raise CommandError('no_device', 'Выберите хотя бы одно устройство.')
        try:
            session = self.open_session(chosen)
        except OSError as error:
            raise CommandError('storage', f'Не удалось создать папку записи ({type(error).__name__}).') from error
        with self.lock:
            self.session = session
            self.utterances = {}
            self.hearing = {track: Hearing(track) for track in TRACKS if chosen[track]}
            self.state['notices'] = []
            self.state['session'] = dict(id=session.folder.name, folder=self.local_folder(session), phase='loading', elapsed_s=0, lag_s=0, queue=0,
                                         speakers_state=session.diar_state, speakers=[], can_undo=False,
                                         drafts=dict.fromkeys(TRACKS, ''), stages=self.stages(session),
                                         written_bytes=0, memory=None, device=None)
            self.send(type='notices', notices=[])
            self.send(type='session_started', session={**self.state['session'], 'utterances': []})
            self.look_at_microphone(True, chosen['mic'])
            self.pump_thread = threading.Thread(target=self.pump, args=(session,), name='service', daemon=True)
            self.pump_thread.start()
        return True

    def stages(self, session):
        return [dict(id=name, **stage) for name, stage in session.stages.items()]

    def memory(self):
        machine = psutil.virtual_memory()
        return dict(core=psutil.Process().memory_info().rss, used=machine.total - machine.available, total=machine.total)

    def local_folder(self, session):
        return str(session.folder) if self.state['processing'] == 'local' else None

    def stop(self):
        with self.lock:
            if not self.active:
                return False
            session = self.session
            self.update(session, phase='saving')
        session.stop()
        return True

    def edit(self, **change):
        session = self.session
        if session is None:
            raise CommandError('no_session', 'Записи ещё нет.')
        try:
            changed = session.edit_speaker(**change) if change else session.undo_speaker()
        except OSError as error:
            raise CommandError('storage', f'Не удалось сохранить правку ({type(error).__name__})') from error
        if changed:
            if not self.active_for(session):
                with self.reading_events:
                    self.drain(session)
            self.publish_speakers(session)
        return changed

    def known(self, speaker):
        if not whole(speaker) or self.session is None or speaker not in self.session.speakers()[0]:
            raise CommandError('unknown_speaker', 'Такого собеседника уже нет.')
        return speaker

    def rename_speaker(self, speaker, name):
        if not isinstance(name, str) or not name.strip() or len(name) > 100:
            raise CommandError('bad_name', 'Введите имя до 100 символов.')
        return self.edit(speaker=self.known(speaker), name=name)

    def merge_speakers(self, speaker, into):
        return self.edit(speaker=self.known(speaker), into=self.known(into))

    def assign_speaker(self, utterance, offset, into=None, new=False):
        if not whole(utterance) or not whole(offset) or not isinstance(new, bool):
            raise CommandError('bad_arguments', 'Неверные параметры команды.')
        return self.edit(anchor=(utterance, offset), into=None if into is None else self.known(into), new=new)

    def undo_speaker(self):
        return self.edit()

    # Session events

    def handle(self, session, kind, item):
        """Apply one event. Returns True when speaker totals may have changed."""
        if kind == 'done':
            self.finish(session)
            return False
        with self.lock:
            if self.session is not session:
                return False
            return self.handle_event(session, kind, item)

    def handle_event(self, session, kind, item):
        if kind == 'stage':
            self.update(session, stages=self.stages(session))
        elif kind == 'models':
            fields = dict(models_ready=item, device=session.device)
            if self.state['session']['phase'] == 'loading':
                fields['phase'] = 'live'
            self.update(session, **fields)
        elif kind == 'device':
            track, why = item
            self.notice(f'device_{track}', f'{LABEL[track]}: {why}. Эта дорожка сейчас пишет тишину.')
        elif kind == 'lost':
            track, why = item
            self.notice(f'device_{track}', why and f'{LABEL[track]}: {why}. Пока пишется тишина, запись продолжится, '
                        'когда устройство вернётся.')
        elif kind == 'source':
            track, why, retrying = item
            state = 'пока пишется тишина, подключаюсь снова' if retrying else 'звук так и не подключился, дорожка пустая'
            self.notice(f'source_{track}', why and f'{LABEL[track]}: {state}. Причина: {why}')
        elif kind == 'wave_error':
            track, message = item
            self.notice(f'wave_{track}', message)
        elif kind == 'error':
            self.notice('processing', item)
        elif kind in ('save_error', 'journal_error', 'speaker_error', 'metrics_error'):
            self.notice(kind, item)
        elif kind == 'draft':
            self.draft(*item)
        elif kind == 'final':
            self.draft(item['track'], '')
            self.publish_utterance(item['utterance_id'], [item])
            return item['track'] == 'system'
        elif kind == 'speaker_update':
            self.publish_utterance(*item)
            return True
        elif kind == 'speaker_failure':
            self.update(session, speakers_state='failed')
        elif kind == 'speaker_finalize':
            self.update(session, speakers_state='refining')
        return False

    def draft(self, track, text):
        with self.lock:
            current = self.state['session']
            current['drafts'] = {**current['drafts'], track: text}
            self.send(type='draft', track=track, text=text)

    def drain(self, session):
        changed = False
        with suppress(Empty):
            while True:
                changed |= self.handle(session, *session.events.get_nowait())
        return changed

    def finish(self, session):
        with self.lock:
            if self.session is not session:
                return
            for track in TRACKS:
                self.draft(track, '')
        self.publish_speakers(session)
        self.look_at_microphone(True)
        self.update(session, phase='done', speakers_state=session.diar_state, lag_s=0, queue=0, memory=None,
                    written_bytes=sum(session.written.values()))

    def pump(self, session):
        meter_at = slow_at = 0
        while self.active_for(session):
            alive = session.worker.is_alive()
            changed = False
            with self.reading_events:
                try:
                    changed = self.handle(session, *session.events.get(timeout=METER_S))
                    changed |= self.drain(session)
                except Empty:
                    with self.lock:
                        stopped = not alive and self.active_for(session)
                        if stopped:
                            self.notice('processing', 'Обработка остановилась раньше времени. Проверьте папку записи.')
                    if stopped:
                        self.finish(session)
            if changed:
                self.publish_speakers(session)
            now = time.perf_counter()
            if now >= meter_at:
                meter_at = now + METER_S
                self.look_at_microphone()
                with self.lock:
                    if self.active_for(session):
                        levels = session.take_levels()
                        self.send(type='meter', levels=levels)
                        self.hint(levels, now)
            if self.active_for(session) and now >= slow_at:
                slow_at = now + 0.5
                age, pending, lag = session.status()
                end, _ = session.clock.target()
                meters = dict(elapsed_s=end // RATE, lag_s=round(max(age, lag), 1), queue=pending,
                              written_bytes=sum(session.written.values()), memory=self.memory())
                with self.lock:
                    if self.active_for(session):
                        self.update(session, **meters)

    def hint(self, levels, now):
        if self.state['session']['phase'] != 'live':
            return
        spoke = {u['track'] for u in self.utterances.values()}
        for track, hearing in self.hearing.items():
            if track == 'mic' and (self.state['microphone'] or {}).get('muted'):
                hearing.started = now  # Nothing to hear while it is off.
                self.notice('quiet_mic', None)
                continue
            show = hearing.look(levels[track], track in spoke or bool(self.state['session']['drafts'][track]), now)
            # A track without a source already has its own message.
            broken = any(n['code'] in (f'device_{track}', f'source_{track}') for n in self.state['notices'])
            self.notice(f'quiet_{track}', HINT[track] if show and not broken else None, level='info')

    def close(self):
        """Stop recording and wait until it is saved."""
        try:
            self.stop()
            if self.session is not None:
                self.session.worker.join()
                self.pump_thread.join()
        finally:
            if self.microphone is not None:
                self.microphone.release()
