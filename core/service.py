"""Call state, events and commands for any interface. No window, channel or design here.

The contract is described in docs/architecture.md. Everything published is plain JSON.
"""

from concurrent.futures import Future
from contextlib import contextmanager, nullcontext, suppress
from copy import deepcopy
from inspect import signature
from pathlib import Path
import json
import re
from queue import Empty, Full, Queue
import threading
import time
from uuid import uuid4

import psutil

from archive import Busy, PastSession, answer_sounds, files, is_away, discard, drop_sound, file_details, file_view, find_call, list_calls, no_speech, old_calls, recycle, restore_all_recycled, restore_recycled, sound_mark, sound_question, unread
from audio import TRACKS, shown
from corrections import is_fixed, shown_text
from export import KINDS, clock, export
from file_audio import MediaError
from file_jobs import FileJobs, STORAGE as FILE_STORAGE
from file_transcription import DATABASE, has_import
from mic_check import MicCheck
from minutes import Minutes, Rejected
from minutes_keeper import Desk, Keeper
from minutes_models import Connections, Request, own_address
from minutes_options import DETAILS, EVERY, LIMIT_MAX, amount
from outside import told as watched
from recognition_status import is_incomplete
from second import marks
from segment import RATE
from recording_info import read_info, write_info
from recording_media import read_media, refresh_parts
from media_jobs import MediaJobs
from work import Work
from projects import DamagedProjects, Projects, ProjectError, ProjectSession
from session import SILENT_END_S, load_utterances, recording_lock, recover_recordings
from text_versions import (FRESH, PREVIOUS, digest, exchange, extend, move_references, moves, numbered, previous, read_json, shift_references,
                           shifted, with_marks)
import vd_import
from words import LANGUAGES, choose, has_phrase, joined, say, told


PROTOCOL = 1
BUSY = ('loading', 'live', 'saving', 'save_failed')
METER_S = 0.1
MIC_LOG_LIMIT, CHECK_LOG_LIMIT = 40, 10
DAY, RETRY_TIDY = 24 * 3600, 600
LET_GO_S = 1  # For the microphone of an ended call, when it is being switched just now.
RELEASE_S = 5  # For the microphone to be switched on again at the end.
FIX_MAX = 5000  # Letters in one corrected phrase.


class CommandError(Exception):
    def __init__(self, code, message):
        super().__init__(message)
        self.code = code


def wire_part(row):
    shown = shown_text(row)
    return dict(offset=row.get('word_offset', 0), start=row['start'], end=row['end'], text=shown, doubts=marks(row, shown),
                checking=row.get('checking', False), unchecked=row.get('unchecked', False) and not row.get('checking', False),
                heard=row['text'] if is_fixed(row) else None,
                speaker=row['speaker_id'], label=row['speaker'], certainty=row['speaker_level'],
                reason=row['speaker_reason'] or (say('core.voice.overlap') if row['overlap'] else None),
                overlap=row['overlap'], manual=row['speaker_manual'], pending=row['speaker_pending'],
                incomplete=is_incomplete(row))


def whole(value):
    return isinstance(value, int) and not isinstance(value, bool)


HINT = dict(mic='core.hint.mic', system='core.hint.system')
HINT_AFTER = dict(mic=60, system=30)
HINT_FOR = 60


def stamp(path):
    with suppress(OSError):
        info = path.stat()
        return info.st_mtime_ns, info.st_size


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


def missing(lacks, folder=None):
    """What a person is told about a recording whose text is not whole."""
    sound = folder is None or any((folder / f'{track}.wav').is_file() for track in TRACKS)
    if lacks['state'] == 'unread':
        return say('core.recovery.no-text' if sound else 'core.recovery.no-text-no-sound')
    parts = [say('core.recovery.partial')]
    if lost := lacks['lost_after_s']:
        places = ', '.join(dict.fromkeys(map(clock, lost[:MISSING_MAX]))) + ('…' if len(lost) > MISSING_MAX else '')
        parts += [' ', say('core.recovery.lost-lines', count=len(lost), places=places)]
    if lacks['text_until_s'] is not None and lacks['sound_s'] - lacks['text_until_s'] >= SILENT_END_S:
        parts += [' ', say('core.recovery.sound-only' if sound else 'core.recovery.end-without-text',
                           begin=clock(lacks['text_until_s']), end=clock(lacks['sound_s']))]
    return joined(*parts)


MISSING_MAX = 5  # Places named one by one.
PLACES = ('local', 'network', 'cloud')  # From the nearest to the farthest.


class CallService:
    """Owns one call at a time.

    `open_session(devices)` gets {track: device or None} and returns a running Session, so the
    place where audio comes from stays outside. `list_devices()` returns {track: [device]}.
    `publish(message)` delivers one JSON-ready dictionary to the interface. `connections` are the models
    for the minutes. Nothing is sent to them until the interface turns the minutes on for a call.
    """

    def __init__(self, open_session, list_devices, publish, processing='local', recordings=None, connections=None,
                 microphone=None, remove=recycle, file_settings=None, vd_workspace=None, restore=None):
        self.open_session = open_session
        self.list_devices = list_devices
        self.recordings = recordings
        self.vd_workspace = vd_workspace  # Video Descriptor, only read by the import.
        self.importing = threading.Lock()
        self.import_thread = None
        self.moving = None  # How far the import is: {done, total}.
        self.project_turn = threading.RLock()  # One thread of ours changes the projects at a time. Taken before `lock`, never after it.
        self.closing = threading.Event()
        self.calls_have_phrases = False
        self.remove = remove
        self.restore = restore or (restore_recycled if remove is recycle else None)
        self.deleted_call = self.deleted_items = None
        self.reading_calls = set()
        self.read_sessions = {}
        self.microphone = microphone
        self.mic_events = Queue(MIC_LOG_LIMIT)
        self.mic_logged = self.checks_logged = 0
        self.mic_check = MicCheck(self.microphone_log)
        self.mic_wanted = self.mic_used = None  # (device, events) of the call. `used` changes under `switching`.
        self.switching = threading.Lock()
        self.publish = publish
        self.work = Work(self.send)
        self.lock = threading.RLock()
        self.asking = threading.RLock()  # The question about old sound, its folder and term. Taken before `lock`, never after.
        self.asked, self.sweep = None, 0
        self.connections = connections or Connections()
        self.desk = Desk(self.lock)
        self.keeper = None
        self.keepers = []
        self.queue_keeper = None
        self.queue_thread = None
        self.queue_starting = False
        self.checking = {}
        self.refreshing = threading.Lock()
        self.reading_events = threading.Lock()
        self.reading_options = threading.Lock()  # Taken before `lock`, never after it.
        self.devices = {track: {} for track in TRACKS}
        self.session = None
        self.pump_thread = None
        self.utterances = {}
        self.hearing = {}
        recovered, recovery_errors = [], set()
        if recordings is not None:
            with suppress(OSError):
                vd_import.sweep(recordings.folder)
            for event in recover_recordings(recordings.folder):
                if event[0] == 'recovered':
                    recovered.append(dict(id=event[1], title=event[2]))
                else:
                    recovery_errors.add(event[1])
        notices = [dict(code=f'recovery_{error}', level='error', message=say('core.record.not-restored', error=error))
                   for error in sorted(recovery_errors)]
        recovered.sort(key=lambda item: item['id'])
        self.state = dict(protocol=PROTOCOL, processing=processing, devices={track: [] for track in TRACKS},
                          session=None, notices=notices, recovered=recovered, sound_waiting=None, recordings=recordings and recordings.state(),
                          minutes_models=self.connections.state(), file_job=None, file_jobs=[], minutes_queue=[],
                          minutes_options=self.connections.options.state(),
                          microphone=microphone and {**microphone.state(), **self.mic_check.state()},
                          vd_import=self.vd_state())
        self.commands = dict(language=self.language, work_snapshot=self.work_snapshot, start=self.start, set_recordings=self.set_recordings,
                             keep_sound=self.keep_sound, choose_sound=self.choose_sound, accept_settings=self.accept_settings,
                             dismiss_recovered=self.dismiss_recovered, choose_model=self.choose_model,
                             stop=self.stop, retry_save=self.retry_save, refresh_devices=self.refresh_devices,
                             rename_speaker=self.rename_speaker, merge_speakers=self.merge_speakers,
                             assign_speaker=self.assign_speaker, undo_speaker=self.undo_speaker,
                             fix_text=self.fix_text, settle_doubt=self.settle_doubt, export_text=self.export_text, mute_mic=self.mute_mic,
                             sync_mic=self.sync_mic, skip_mic_check=self.skip_mic_check,
                             start_mic_check=self.start_mic_check, answer_mic_check=self.answer_mic_check,
                             cancel_mic_check=self.cancel_mic_check,
                             start_minutes_queue=self.start_minutes_queue, stop_minutes_queue=self.stop_minutes_queue,
                             start_minutes=self.start_minutes, stop_minutes=self.stop_minutes, pause_minutes=self.pause_minutes,
                             resume_minutes=self.resume_minutes, update_minutes=self.update_minutes,
                             list_calls=self.list_calls, open_call=self.open_call, read_call=self.read_call, close_read_call=self.close_read_call, edit_read_call=self.edit_read_call, delete_call=self.delete_call, restore_call=self.restore_call,
                             delete_items=self.delete_items, restore_items=self.restore_items,
                             edit_minutes=self.edit_minutes, set_model_key=self.set_model_key,
                             set_model=self.set_model, check_model=self.check_model, tune_minutes=self.tune_minutes,
                             limit_spending=self.limit_spending, import_file=self.import_file, import_files=self.import_files,
                             rename_call=self.rename_call, mark_call=self.mark_call, pause_file=self.pause_file,
                             resume_file=self.resume_file, find_speakers=self.find_speakers, find_text=self.find_text,
                             recognize_again=self.recognize_again, restore_text=self.restore_text, relink_file=self.relink_file, mark_file_me=self.mark_file_me,
                             reset_projects=self.reset_projects,
                             create_project=self.create_project, rename_project=self.rename_project,
                             add_to_project=self.add_to_project, remove_from_project=self.remove_from_project,
                             move_in_project=self.move_in_project, dissolve_project=self.dissolve_project,
                             delete_project_with_calls=self.delete_project_with_calls, open_project=self.open_project,
                             import_vd=self.import_vd, decline_vd=self.decline_vd)
        with self.lock:
            self.file_jobs = None
            self.media_jobs = MediaJobs(self.lock, self.media_ready, progress=self.media_progress,
                                        blocked=self.file_processing, work=self.work) if recordings else None
            self.file_jobs = FileJobs(file_settings, self.lock, self.file_progress, observe=self.refresh_file,
                                      before_start=self.media_jobs.prepare, work=self.work,
                                      speakers_ready=self.speakers_ready, text_ready=self.text_ready) if file_settings and recordings else None
            if self.file_jobs is not None:
                self.file_jobs.may_repeat = self.may_repeat
            if self.media_jobs is not None:
                self.enqueue_missing_media()
        self.tidying, self.closed = threading.Event(), False
        self.tidy_thread = None
        threading.Thread(target=self.learn_models, name='codex models', daemon=True).start()
        if recordings is not None:
            self.tidy_thread = threading.Thread(target=self.tidy_loop, name='old sound', daemon=True)
            self.tidy_thread.start()

    # Publishing: state changes and their messages share one lock, so a snapshot never misses a change.

    def send(self, **message):
        self.publish(told(message))

    def snapshot(self):
        """Give a newly connected interface everything it needs."""
        with self.lock, self.work.lock:
            session = self.state['session']
            self.send(type='snapshot', state={
                **self.state, 'work': self.work.snapshot(), 'session': session and {**session, 'utterances': list(self.utterances.values())}})

    def work_snapshot(self, call=None):
        with self.lock, self.work.lock:
            for item in self.work.snapshot(call):
                self.send(type='work', work=item)
        return True

    def language(self, language):
        """Nothing stops: only what holds phrases is sent again, in the new language."""
        if language not in LANGUAGES:
            raise CommandError('bad_request', say('core.command.wrong-arguments'))
        with self.lock:
            if not choose(language):
                return False
            for name, value in self.state.items():
                if name != 'session' and has_phrase(value):
                    self.send(type=name, **{name: value})
            fields = {name: value for name, value in (self.state['session'] or {}).items() if has_phrase(value)}
            if fields:
                self.send(type='session', session=fields)
            for item in self.utterances.values():
                if has_phrase(item):
                    self.send(type='utterance', utterance=item)
        if self.calls_have_phrases:
            with suppress(CommandError):
                self.list_calls()
        return True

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
            if self.keeper is not None:
                self.keeper.feed(key)

    def publish_speakers(self, session):
        # The session has its own lock. Never take it while holding ours.
        with self.refreshing:
            people, can_undo = session.speakers()
            self.update(session, speakers=[dict(id=i, name=name, count=count) for i, (name, count) in people.items()],
                        can_undo=can_undo)

    def look_at_microphone(self, choose=False, wait=0):
        """Only the start of a call takes its microphone, `choose`. It may hang, so nobody else does that, but everyone lets it go."""
        if self.microphone is None:
            return
        # Read and publish together, or an older reading could be published last.
        while self.switching.acquire(timeout=wait):
            try:
                with self.lock:
                    wanted = self.mic_wanted
                    if wanted is not self.mic_used and (choose or wanted is None):
                        self.mic_used = wanted
                        self.mic_check.cancel('ended')
                        self.mic_check = MicCheck(self.microphone_log)
                    else:
                        wanted = False
                if wanted is not False:
                    self.microphone.choose(*self.listened(wanted))
                state = self.microphone.state()
                monitor = self.microphone.monitor
                with self.lock:
                    self.read_mic_events()
                    self.mic_check.look(state['muted'], time.perf_counter(), monitor is not None and monitor.pressing)
                    self.publish_microphone(state['left_off'])
            finally:
                self.switching.release()
            # The call has ended while it was being switched, and its end did not wait.
            if self.mic_wanted is not None or self.mic_used is None:
                return
            choose, wait = False, 0

    @staticmethod
    def listened(wanted):
        device, events = wanted or (None, None)

        def emit(event, details):
            with suppress(Full):
                events.put_nowait((event, details))
        return device, emit

    def read_mic_events(self):
        with suppress(Empty):
            while True:
                event, details = self.mic_events.get_nowait()
                self.mic_check.tell(event, details)
                self.microphone_log(event, details)

    def publish_microphone(self, left_off=None):
        before = self.state['microphone']
        if before is None:
            return
        state = dict(left_off=before['left_off'] if left_off is None else left_off, **self.mic_check.state())
        if state != before:
            self.state['microphone'] = state
            self.send(type='microphone', microphone=state)

    def microphone_log(self, event, details):
        if event == 'check':  # Counted apart: the result matters most after many presses.
            self.checks_logged += 1
            if self.checks_logged <= CHECK_LOG_LIMIT:
                self.send(type='microphone_log', event=event, details=details)
        elif self.mic_logged < MIC_LOG_LIMIT:
            self.mic_logged += 1
            if self.mic_logged == MIC_LOG_LIMIT:
                event, details = 'limit', {}
            self.send(type='microphone_log', event=event, details=details)

    # Commands

    def command(self, name, arguments):
        action = self.commands.get(name)
        if action is None:
            raise CommandError('unknown_command', say('core.command.unknown'))
        try:
            if 'session' in arguments:
                raise TypeError
            signature(action).bind(**arguments)
        except TypeError as error:
            raise CommandError('bad_arguments', say('core.command.wrong-arguments')) from error
        return told(action(**arguments))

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
            self.notice('devices', say('core.devices.unavailable', error=type(error).__name__))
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
            raise CommandError('bad_arguments', say('core.command.wrong-arguments'))
        if self.microphone is None:
            raise CommandError('unavailable', say('core.mic.no-mute-here'))
        before = self.state['microphone']
        try:
            with self.switching:
                with self.lock:
                    self.read_mic_events()  # Presses before this command must not count after it.
                    again = self.mic_check.apart
                self.microphone.mute(muted, again)
                with self.lock:
                    self.mic_check.switched(muted)
        except OSError as error:
            raise CommandError('microphone', say('core.mic.not-muted' if muted else 'core.mic.not-unmuted', error=type(error).__name__)) from error
        finally:
            self.look_at_microphone()
        return before != self.state['microphone']

    # The icon and the microphone differ. The rules are in mic_check.py, nothing here switches the microphone.

    def about_mic(self, action):
        if self.microphone is None:
            raise CommandError('unavailable', say('core.mic.no-check-here'))
        with self.lock:
            if self.state['session'] is None or self.state['session']['phase'] not in ('loading', 'live'):
                raise CommandError('no_session', say('core.mic.check-while-recording'))
            changed = action(self.mic_check)
            self.publish_microphone()
        return changed

    def sync_mic(self):
        return self.about_mic(lambda check: check.sync())

    def skip_mic_check(self):
        return self.about_mic(lambda check: check.decline())

    def start_mic_check(self):
        def start(check):
            if check.raw is None:
                raise CommandError('microphone', say('core.mic.not-found'))
            return check.start(time.perf_counter())
        return self.about_mic(start)

    def answer_mic_check(self, lamp):
        if not isinstance(lamp, bool):
            raise CommandError('bad_arguments', say('core.command.wrong-arguments'))

        def answer(check):
            if not check.checking:
                raise CommandError('no_check', say('core.mic.check-over'))
            return check.answer(lamp, time.perf_counter())
        return self.about_mic(answer)

    def cancel_mic_check(self):
        return self.about_mic(lambda check: check.cancel())

    def set_recordings(self, folder=None):
        """Where the next calls go. None means next to the program."""
        if self.recordings is None:
            raise CommandError('unavailable', say('core.folder.not-changed-here'))
        if folder is not None and (not isinstance(folder, str) or not Path(folder).is_absolute()):
            raise CommandError('bad_arguments', say('core.folder.need-full-path'))
        if not self.importing.acquire(blocking=False):
            raise CommandError('busy', say('core.vd.moving'))  # Its recordings would be left in the folder before.
        try:
            with self.asking:
                self.recordings.choose(Path(folder).resolve() if folder is not None else None)
                self.sweep += 1  # A sweep that is at work now has seen the old state.
                self.check_question()
            state = self.recordings.state()
        except (OSError, ValueError) as error:
            raise CommandError('storage', say('core.folder.not-writable', error=type(error).__name__)) from error
        finally:
            self.importing.release()
        with self.lock:
            changed = state != self.state['recordings']
            self.state['recordings'] = state
            self.send(type='recordings', recordings=state)
        if changed:
            self.enqueue_missing_media()  # Reads every recording: under `lock` the end of a call would wait for it.
        self.tidying.set()  # The questions about old sound belong to the folder.
        return changed

    def accept_settings(self):
        """The person knows that the settings were damaged and stays with the usual ones."""
        if self.recordings is None:
            raise CommandError('unavailable', say('core.storage.not-changed-here'))
        try:
            changed = self.recordings.damaged
            if changed:
                self.recordings.accept_damage()
            state = self.recordings.state()
        except (OSError, ValueError) as error:
            raise CommandError('storage', say('core.settings.not-saved', error=type(error).__name__)) from error
        with self.lock:
            self.state['recordings'] = state
            self.send(type='recordings', recordings=state)
        return changed

    def choose_model(self, model=None):
        """Which model writes the next calls and files. The words already written stay."""
        if self.recordings is None:
            raise CommandError('unavailable', say('core.storage.not-changed-here'))
        if model not in ('parakeet', 'gigaam'):
            raise CommandError('bad_arguments', say('core.model.unknown'))
        try:
            self.recordings.choose_model(model)
            state = self.recordings.state()
        except (OSError, ValueError) as error:
            raise CommandError('storage', say('core.storage.not-saved', error=type(error).__name__)) from error
        with self.lock:
            changed = state != self.state['recordings']
            self.state['recordings'] = state
            self.send(type='recordings', recordings=state)
        return changed

    def keep_sound(self, days=None):
        """How long the sound of a call is kept. None is forever. The text and the minutes always stay."""
        if self.recordings is None:
            raise CommandError('unavailable', say('core.storage.not-changed-here'))
        if days is not None and (type(days) is not int or not 1 <= days <= 3650):
            raise CommandError('bad_arguments', say('core.storage.need-days'))
        try:
            with self.asking:
                self.recordings.keep_sound(days)
                self.sweep += 1  # A sweep that is at work now has seen the old state.
                self.check_question()
            state = self.recordings.state()
        except (OSError, ValueError) as error:
            raise CommandError('storage', say('core.storage.not-saved', error=type(error).__name__)) from error
        with self.lock:
            changed = state != self.state['recordings']
            self.state['recordings'] = state
            self.send(type='recordings', recordings=state)
        self.tidying.set()
        return changed

    def dismiss_recovered(self):
        with self.lock:
            changed = bool(self.state['recovered'])
            if changed:
                self.state['recovered'] = []
                self.send(type='recovered', recovered=[])
            return changed

    def tidy_loop(self):
        while not self.closed:
            self.tidying.clear()
            self.tidying.wait(DAY if self.tidy() else RETRY_TIDY)

    def tidy(self):
        """Throw away the sound that is too old. False when a call is going on: not now."""
        failed, waiting = None, []
        try:
            with self.asking:
                root, days, sweep = self.recordings.folder, self.recordings.sound_days, self.sweep
            for folder in old_calls(root, days) if days else ():
                with self.asking:  # So neither the folder nor the term changes, and no answer is in the middle.
                    if sweep != self.sweep or not self.asks_now(root, days):
                        break
                    try:
                        item = None if self.active else self.sound_item(folder)  # Reads the text, so not under `lock`.
                    except OSError as error:
                        failed = error
                        continue
                    with self.lock:  # So the call cannot be opened in the middle.
                        if self.closing.is_set() or self.active:
                            return self.closing.is_set()
                        if sweep != self.sweep:
                            break
                        if item is not None:  # The only copy of some words: a person is asked first.
                            waiting.append(item)
                            continue
                        if self.file_jobs is not None and self.file_jobs.busy(folder):
                            continue  # It will be heard again.
                        if folder in self.reading_calls or self.session is not None and self.session.folder == folder:
                            continue  # It may be playing now.
                        try:
                            drop_sound(folder, self.remove)
                        except OSError as error:
                            failed = error
            with self.asking:
                if sweep != self.sweep or not self.asks_now(root, days):
                    self.check_question()
                    return False  # Once more, with what is true now.
                self.ask_sound(root, days, waiting)
        except (OSError, ValueError) as error:
            failed = error
        self.notice('old_sound', failed and say('core.storage.not-cleaned', error=type(failed).__name__))
        return True

    @staticmethod
    def about_sound(folder, why):
        try:
            title = read_info(folder)['title']
        except (*FILE_STORAGE, ValueError, KeyError, TypeError, AttributeError):
            title = None
        return dict(call=folder.name, title=title, why=why)

    def asks_now(self, root, days):
        """Are the folder and the term still these? Another copy of the program may have changed them."""
        return self.recordings.folder == root and self.recordings.sound_days == days

    def ask_sound(self, root, days, found):
        """Under `asking`. Another folder, term, set of recordings or reason is another question with another id."""
        about = (root, days, [(folder, item['why'], mark) for folder, item, mark in found])
        if not found:
            self.asked, question = None, None
        else:
            if self.asked is None or self.asked['about'] != about:
                self.asked = dict(id=uuid4().hex, about=about)
            question = dict(id=self.asked['id'], items=[item for _, item, _ in found])
        with self.lock:
            if question != self.state['sound_waiting']:
                self.state['sound_waiting'] = question
                self.send(type='sound_waiting', sound_waiting=question)

    def check_question(self):
        """Under `asking`. What was asked may be over: the question goes, or another one comes in its place."""
        if self.asked is None:
            return
        root, days, shown = self.asked['about']
        found = []
        if self.asks_now(root, days):
            for folder, _, _ in shown:
                with suppress(OSError):
                    if find_call(root, folder.name) and (item := self.sound_item(folder)):
                        found.append(item)
        self.ask_sound(root, days, found)

    def look_at_sound(self, folder):
        """The text of a call is another one: what was asked about its sound may be over."""
        asked = self.asked
        if asked is not None and any(shown == folder for shown, _, _ in asked['about'][2]):
            self.tidying.set()

    def sound_item(self, folder):
        mark = sound_mark(folder)  # First: what changes after it makes the answer stale.
        why = sound_question(folder)
        return why and (folder, self.about_sound(folder, why), mark)

    def choose_sound(self, question, keep):
        """The answer to this very question about old sound that is the only copy of some words: keep it, or let it go by its age."""
        if not isinstance(question, str) or not isinstance(keep, bool):
            raise CommandError('bad_arguments', say('core.command.wrong-arguments'))
        try:
            with self.asking:
                taken = False
                if self.asked is not None and self.asked['id'] == question:
                    root, days, shown = self.asked['about']
                    taken = (self.asks_now(root, days) and all(find_call(root, folder.name) for folder, _, _ in shown)
                             and answer_sounds(shown, keep))
                self.sweep += 1  # A sweep that is at work now has seen the old state.
                self.check_question()
        except Busy:  # Then, and after a failure of the disk, the question stays as it is: the person may answer again.
            raise CommandError('busy', say('core.record.written-elsewhere')) from None
        except OSError as error:
            raise CommandError('storage', say('core.settings.not-saved', error=type(error).__name__)) from error
        self.tidying.set()
        if not taken:
            raise CommandError('stale', say('core.sound.changed'))
        return True

    def start(self, mic=None, system=None, minutes=None):
        if self.active:
            raise CommandError('busy', say('core.record.already-going'))
        self.check_closing()
        previously_chosen = {track: self.devices[track].get(key) for track, key in zip(TRACKS, (mic, system))}
        if not self.refresh_devices():
            raise CommandError('device_missing', say('core.devices.not-checked'))
        chosen = {}
        for track, key in zip(TRACKS, (mic, system)):
            if key is not None and (key not in self.devices[track] or previously_chosen[track] is None
                                    or previously_chosen[track]['name'] != self.devices[track][key]['name']):
                raise CommandError('device_missing', say('core.devices.gone'))
            chosen[track] = self.devices[track].get(key)
        if not any(chosen.values()):
            raise CommandError('no_device', say('core.devices.choose-one'))
        if minutes is not None and (not isinstance(minutes, dict) or not set(minutes) <= {'provider', 'model', 'consent', 'address', 'place'}):
            raise CommandError('bad_arguments', say('core.command.wrong-arguments'))
        model = self.open_model(**{'provider': None, **minutes}) if minutes is not None else None
        self.publish_options()
        self.check_closing()  # The devices may have answered slowly.
        with self.lock:
            self.queue_starting = True
            if self.queue_keeper is not None:
                self.queue_keeper.close()
        try:
            with self.media_jobs.live_start() if self.media_jobs else nullcontext():
                with self.file_jobs.live_start() if self.file_jobs else nullcontext():
                    session = self.open_session(chosen)
        except Exception as error:
            with self.lock:
                self.queue_starting = False
            if isinstance(error, OSError):
                raise CommandError('storage', say('core.record.folder-not-created', error=type(error).__name__)) from error
            raise
        with self.lock:
            self.queue_starting = False
            if self.closing.is_set():  # The program was closed while the devices were being opened.
                session.stop()
                self.check_closing()
            self.session = session
            self.utterances = {}
            if self.keeper is not None:
                self.keeper.retire()
                self.keeper = None
            self.hearing = {track: Hearing(track) for track in TRACKS if chosen[track]}
            self.mic_events = Queue(MIC_LOG_LIMIT)
            self.mic_wanted = chosen['mic'], self.mic_events
            self.mic_logged = self.checks_logged = 0
            self.state['notices'] = []
            self.state['session'] = dict(id=session.folder.name, title=None, kind='call', marked=False, folder=self.local_folder(session), past=False, phase='loading', elapsed_s=0, lag_s=0, queue=0,
                                         parts=[], loudness=[], frames=[], no_speech=None,
                                         speakers_state=session.diar_state, speakers=[], can_undo=False, second_model=False,
                                         drafts=dict.fromkeys(TRACKS, ''), stages=self.stages(session),
                                         written_bytes=0, memory=None, device=None, minutes=None, minutes_items=[])
            self.send(type='notices', notices=[])
            self.send(type='session_started', session={**self.state['session'], 'utterances': []})
            if model is not None:
                self.turn_on(session, *model, earlier=True)
            self.pump_thread = threading.Thread(target=self.pump, args=(session,), name='service', daemon=True)
            self.pump_thread.start()
            if self.microphone is not None:
                threading.Thread(target=self.watch_microphone, args=(session,), name='microphone', daemon=True).start()
        if self.closing.is_set():
            self.stop()
        # The last: a headset may not answer, and the call must go on, end and be saved without it.
        self.look_at_microphone(choose=True, wait=-1)
        return True

    def check_closing(self, what='core.session.stopped'):
        if self.closing.is_set():
            raise CommandError('busy', say(what))

    # Saved calls

    def file_processing(self):
        return bool(self.file_jobs and (self.file_jobs.slots or self.file_jobs.pending))

    def enqueue_missing_media(self):
        root = self.recordings.folder
        running = self.session.folder if self.active else None
        # Projects reference recordings in the same root; the ungrouped list includes their members.
        with suppress(OSError):
            for call in list_calls(root):
                folder = root / call['id']
                if folder == running:
                    continue
                if call['away']:
                    self.media_jobs.enqueue(folder)
                    continue
                file = call.get('file')
                if call['from_file']:
                    if not file or file['stage'] != 'done':
                        continue
                elif not call['sound']:
                    continue
                self.media_jobs.enqueue(folder)

    def media_progress(self, folder, **data):
        with self.lock:
            if self.session is not None and self.session.folder == folder and not self.active:
                self.update(self.session, **data)

    def media_ready(self, folder):
        data = read_media(folder)
        reason = no_speech(folder, media=data)
        with self.lock:
            if self.session is not None and self.session.folder == folder and not self.active:
                self.update(self.session, **data, loudness_ready=1 if data['loudness'] else 0, no_speech=reason)
            self.send(type='call_updated', call_updated=dict(call=folder.name, parts=data['parts'], frames=data['frames'], no_speech=reason))
            shown = self.session
        if isinstance(shown, ProjectSession) and any(item['id'] == folder.name for item in shown.view['items']):
            with suppress(CommandError):
                self.open_project(shown.project, expected=shown)

    def file_progress(self, job):
        if job is not None and self.media_jobs is not None:
            folder = self.recordings.folder / job['call']
            if job['state'] == 'done':
                # We are under `lock`, and the disk of the file may be slow: a stop must not wait for it.
                (self.media_jobs.hand if self.media_jobs.live else self.media_jobs.enqueue)(folder)
            elif job['state'] == 'paused' and self.media_jobs.preparing and self.media_jobs.folder == folder:
                self.media_jobs.defer()
        current = getattr(getattr(self, 'file_jobs', None), 'folder', None)
        front = job if job is None or current is None else self.file_jobs.last
        if front != self.state['file_job']:
            self.state['file_job'] = front
            self.send(type='file_job', file_job=front)
        jobs = {item['call']: item for item in self.state['file_jobs']}
        if job is not None:
            jobs[job['call']] = job
        self.state['file_jobs'] = list(jobs.values())
        self.send(type='file_jobs', file_jobs=self.state['file_jobs'])

    def forget_file(self, folder):
        if self.file_jobs is not None:
            self.file_jobs.forget(folder)
        self.state['file_jobs'] = [job for job in self.state['file_jobs'] if job['call'] != folder.name]
        if (self.state['file_job'] or {}).get('call') == folder.name:
            self.file_progress(None)
        else:
            self.send(type='file_jobs', file_jobs=self.state['file_jobs'])

    def refresh_file(self):
        with self.lock:
            shown = self.session
            if shown is None or not self.state['session'].get('read_only'):
                return
            if isinstance(shown, ProjectSession):
                calls = {item['id'] for item in shown.view['items']}
                seen = [(job['call'], job['state'], job['stage'], job['processed_s'])
                        for job in self.state['file_jobs'] if job['call'] in calls]
                if seen == getattr(shown, 'file_checkpoints', []):
                    return
                shown.file_checkpoints = seen
        if isinstance(shown, ProjectSession):
            with suppress(CommandError):
                self.open_project(shown.project, expected=shown)
            return
        with self.lock:
            # Reread the whole transcript only after the worker saved a new checkpoint.
            job = next((job for job in self.state['file_jobs'] if job['call'] == shown.folder.name), None)
            # Nobody here works on a paused file, but another copy may: then only the time and size of the file are asked.
            seen = (shown.folder, (job['state'], job['stage'], job['processed_s']) if job else stamp(shown.folder / DATABASE))
            if seen == getattr(self, 'refreshed', None):
                return
            self.refreshed = seen
        latest = PastSession(shown.folder)
        if latest.file['stage'] == 'done':
            with suppress(CommandError):
                self.show_call(shown.folder.name, expected=shown)
            return
        with self.lock:
            if self.session is not shown or self.active:
                return
            job = next((job for job in self.state['file_jobs'] if job['call'] == shown.folder.name), None)
            if job:
                latest.file['state'] = job['state']
            shown.file, shown.clock = latest.file, latest.clock
            for key, rows in latest.rows():
                item = dict(id=key, track=rows[0]['track'], parts=[wire_part(row) for row in rows])
                if self.utterances.get(key) != item:
                    shown.groups[key] = rows
                    if key not in self.utterances:
                        shown.results.append(rows[0])
                    if rows[0]['track'] == 'system':
                        shown.take_speakers(key, rows)
                    self.publish_utterance(key, rows)
            self.update(shown, file=shown.file, elapsed_s=shown.clock.target()[0] // RATE)
        self.publish_speakers(shown)

    def file_action(self, action, callback):
        if self.file_jobs is None:
            raise CommandError('unavailable', say('core.file.not-here'))
        try:
            return callback(getattr(self.file_jobs, action))
        except MediaError as error:
            raise CommandError(error.code, str(error)) from error
        except FILE_STORAGE as error:
            raise CommandError('storage', say('core.file.data-failed')) from error

    def import_file(self, path):
        return self.file_action('add', lambda add: add(self.recordings.folder, path))

    def import_files(self, paths):
        return self.file_action('add_many', lambda add: add(self.recordings.folder, paths))

    def rename_call(self, call, title):
        if not isinstance(title, str) or not title.strip() or len(title) > 500:
            raise CommandError('bad_arguments', say('core.record.need-title'))
        return self.change_info(call, title=title.strip())

    def mark_call(self, call, marked):
        if not isinstance(marked, bool):
            raise CommandError('bad_arguments', say('core.record.need-is-call'))
        return self.change_info(call, marked=marked)

    def change_info(self, call, **fields):
        folder = self.call_folder(call)
        with self.lock:
            try:
                data = read_info(folder)
                if 'marked' in fields and data['kind'] == 'call':
                    raise CommandError('not_file', say('core.record.already-call'))
                changed = any(data[key] != value for key, value in fields.items())
                if changed:
                    data.update(fields)
                    write_info(folder, data)
                if self.session is not None and self.session.folder == folder:
                    self.update(self.session, **data)
                self.send(type='call_updated', call_updated=dict(call=call, **data))
                return changed
            except (*FILE_STORAGE, ValueError, TypeError) as error:
                raise CommandError('storage', say('core.record.data-not-saved')) from error

    def find_text(self, call):
        return self.repeat_file('find_text', call)

    def recognize_again(self, call):
        return self.repeat_file('recognize_again', call)

    def check_minutes_rest(self, folder):
        """Minutes point to utterances of the present text, so nobody may be writing them while it is replaced."""
        keepers = [*self.keepers, *([self.queue_keeper] if self.queue_keeper else [])]
        if any(k.folder == folder and (k.wanted() or k.job) for k in keepers):
            raise CommandError('busy', say('core.minutes.wait-or-stop'))

    def text_ready(self, folder):
        fresh = read_json(folder / FRESH)
        if isinstance(fresh, dict):
            self.extend_text(folder, fresh)
        else:
            self.replace_text(folder, fresh, later=False)

    def extend_text(self, folder, fresh):
        """Words found in the unclear places of a call. What the minutes point to moves with its words."""
        def read():
            current = load_utterances(folder / 'session.json')
            if digest(current) != fresh['known']:
                raise ValueError('another text')
            return current, shifted(current, fresh['utterances'])
        current, places = read()
        if fresh['utterances'] == current:
            (folder / FRESH).unlink(missing_ok=True)
            return
        moves_links = any(now != then for then, now in places.items()) and (folder / 'minutes.json').is_file()
        if moves_links:
            self.settle(folder)
        shown = False
        try:
            with self.lock:
                with recording_lock(folder) as free:
                    if not free:
                        raise CommandError('busy', say('core.record.busy-elsewhere'))
                    if moves_links and self.session is not None and self.session.folder == folder and not self.active:
                        shown = True
                        self.leave()  # Its minutes still point to the old numbers.
                    self.read_sessions.pop(folder, None)
                    current, places = read()
                    rows, _, save = self.move_minutes(folder, current, fresh['utterances'], lambda items, old, new: (
                        new, shift_references(items, places))) if moves_links else (fresh['utterances'], None, lambda: None)
                    extend(folder, current, rows, places, save)
        finally:
            if shown:
                self.show_call(folder.name)

    def restore_text(self, call):
        """Exchange the present text and the one before it."""
        folder = self.call_folder(call)
        with self.lock:
            if self.active and self.session.folder == folder:
                raise CommandError('busy', say('core.record.still-going'))
            if self.file_jobs is not None and self.file_jobs.busy(folder):
                raise CommandError('busy', say('core.record.processing'))
            self.check_minutes_rest(folder)
        try:
            kept = read_json(folder / PREVIOUS)
            if not kept['utterances']:  # There was only the sound.
                raise FileNotFoundError
            return self.replace_text(folder, kept['utterances'], later=not kept['later'])
        except FileNotFoundError as error:
            raise CommandError('unavailable', say('core.record.no-previous-text')) from error
        except (*FILE_STORAGE, ValueError, KeyError, TypeError) as error:
            raise CommandError('storage', say('core.record.previous-text-failed')) from error

    def replace_text(self, folder, rows, *, later):
        """Call without the lock: it waits for the thread that writes the minutes."""
        self.settle(folder)
        shown = False
        try:
            with self.lock:
                with recording_lock(folder) as free:
                    if not free:
                        raise CommandError('busy', say('core.record.busy-elsewhere'))
                    if self.session is not None and self.session.folder == folder and not self.active:
                        shown = True
                        self.leave()  # Nothing may save the old rows over the new ones.
                    self.read_sessions.pop(folder, None)
                    def move(items, old, new, back):
                        new = with_marks(items, old, new, back)
                        return new, move_references(items, old, new, back)
                    changed = exchange(folder, rows, later=later, move_minutes=lambda old, new, back: self.move_minutes(
                        folder, old, new, lambda items, old, new: move(items, old, new, back)))
        finally:
            if shown:
                self.show_call(folder.name)
        if changed:
            self.look_at_sound(folder)
            latest = PastSession(folder)
            data = refresh_parts(folder, [part for _, parts in latest.rows() for part in parts], latest.clock.target()[0] / RATE)
            with self.lock:
                if self.session is not None and self.session.folder == folder and not self.active:
                    self.update(self.session, parts=data['parts'])
            self.send(type='call_updated', call_updated=dict(call=folder.name, parts=data['parts']))
        return changed

    def move_minutes(self, folder, old, new, move):
        """`move` gives the rows and the items for them. Nothing is written here: the new text with a place for every reference, where they moved, and what saves it."""
        path = folder / 'minutes.json'
        if not path.is_file():
            return new, None, lambda: None
        def turns(rows):
            result = {}
            for row in numbered(rows):
                turn = result.setdefault(row['utterance_id'], dict(id=row['utterance_id'], track=row['track'], parts=[]))
                turn['parts'].append(wire_part({**row, 'speaker_pending': False}))
            return result
        data = json.loads(path.read_text(encoding='utf-8'))
        minutes = Minutes(turns(old))
        try:
            minutes.restore(data)
        except Rejected:
            return new, None, lambda: None  # It could not be read before either.
        before = minutes.items
        new, minutes.items = move(before, old, new)
        def notice(_, message):
            if message:
                raise OSError(message)
        desk = Desk(threading.RLock())
        with desk.ready:
            keeper = Keeper(turns(new), lambda: 0, lambda *_: None, notice, folder, desk)
            keeper.reopen({**data, 'source': minutes.stored()})
            keeper.refresh()
        return new, moves(before, minutes.items), keeper.save

    def find_speakers(self, call):
        return self.repeat_file('find_speakers', call)

    def repeat_file(self, command, call):
        def enqueue(action):
            folder = self.call_folder(call)
            with self.lock:
                self.may_repeat(folder, command)
                if self.media_jobs and self.media_jobs.folder == folder:
                    self.media_jobs.defer()
            return action(folder)  # Asks the disk of the file, so not under `lock`. It calls `may_repeat` again under it.
        return self.file_action(command, enqueue)

    def may_repeat(self, folder, command):
        """Under `lock`."""
        if self.active and self.session.folder == folder:
            raise CommandError('busy', say('core.record.still-going'))
        if command == 'recognize_again' or command == 'find_text' and not has_import(folder):
            self.check_minutes_rest(folder)

    def speakers_ready(self, folder):
        latest = PastSession(folder)
        rows = [part for _, parts in latest.rows() for part in parts]
        data = refresh_parts(folder, rows, latest.clock.target()[0] / RATE)
        self.read_sessions.pop(folder, None)
        self.look_at_sound(folder)
        if self.session is not None and self.session.folder == folder and not self.active:
            if not isinstance(self.session, PastSession):  # It has just ended: from now on it is a saved one.
                self.session = latest
            shown = self.session
            for name in ('groups', 'results', 'labels', 'timeline', 'pins', 'assignments', 'part_ends',
                         'named_spans', 'fixes', 'pending_labels', 'speaker_history', 'first_manual_id', 'next_manual_id', 'diar_state', 'file'):
                setattr(shown, name, getattr(latest, name))
            for key, parts in shown.rows():
                self.publish_utterance(key, parts)
            people, can_undo = shown.speakers()
            self.update(shown, file=shown.file, parts=data['parts'], speakers_state=shown.diar_state,
                        speakers=[dict(id=i, name=name, count=count) for i, (name, count) in people.items()],
                        can_undo=can_undo)
        self.send(type='call_updated', call_updated=dict(call=folder.name, parts=data['parts']))

    def pause_file(self, call):
        return self.file_action('pause', lambda pause: pause(self.call_folder(call)))

    def resume_file(self, call):
        def resume_file(resume):
            folder = self.call_folder(call)
            changed = resume(folder)
            with self.lock:
                if changed and self.session is not None and self.session.folder == folder:
                    self.update(self.session, read_only=True)
            return changed

        return self.file_action('resume', resume_file)

    def relink_file(self, call, path):
        def relink_file(relink):
            folder = self.call_folder(call)
            changed, data = relink(folder, path)
            details = file_view(data)
            with self.lock:
                if self.session is not None and self.session.folder == folder:
                    self.session.file = details
                    self.update(self.session, file=details)
                self.forget_file(folder)
                self.send(type='file_linked', file_linked=dict(call=call, file=details))
            return changed

        return self.file_action('relink', relink_file)

    def mark_file_me(self, speaker, session=None):
        session = self.session if session is None else session
        if getattr(session, 'file', None) is None:
            raise CommandError('not_file', say('core.speaker.me-only-in-file'))
        return self.edit(session, speaker=self.known(speaker, session), into=0)

    def call_folder(self, call):
        if self.recordings is None:
            raise CommandError('unavailable', say('core.record.no-past-calls'))
        folder = find_call(self.recordings.folder, call)
        if folder is None:
            raise CommandError('unknown_call', say('core.record.gone'))
        return folder

    def list_calls(self):
        """The list is sent on request only and is not a part of the state."""
        if self.recordings is None:
            raise CommandError('unavailable', say('core.record.no-past-calls'))
        try:
            calls = list_calls(self.recordings.folder)
        except OSError as error:
            raise CommandError('storage', say('core.folder.unreadable', error=type(error).__name__)) from error
        with self.lock:
            running = self.state['session']['id'] if self.active else None
            for job in self.state['file_jobs']:
                for call in calls:
                    if call['id'] == job['call'] and call.get('file'):
                        call['file'].update({key: value for key, value in job.items() if key not in ('call', 'name')})
        calls, damaged = [call for call in calls if call['id'] != running], False
        with self.project_storage() as projects:
            try:
                grouped = projects.grouped(calls)
            except DamagedProjects:
                grouped, damaged = calls, True  # Every recording by itself.
        self.calls_have_phrases = has_phrase(grouped)
        self.send(type='calls', calls=grouped, projects_damaged=damaged)
        with self.asking:
            if self.asked is not None and not {folder.name for folder, _, _ in self.asked['about'][2]} <= {call['id'] for call in calls}:
                self.check_question()
                self.tidying.set()
        return True

    # Video Descriptor: its records are moved once into our own format, its folder is never changed.

    def vd_state(self):
        if self.recordings is None or not self.vd_workspace:
            return None
        if self.moving is not None:
            return dict(found=True, offered=True, progress=self.moving)
        try:
            ledger = vd_import.read_ledger(self.recordings.folder)
            offered = ledger is not None and 'unfinished' not in ledger
        except OSError:
            offered = True
        return dict(found=True, offered=offered)

    def publish_vd(self):
        self.publish_read('vd_import', self.vd_state())

    def import_vd(self):
        """Moves what has not been moved yet, in a thread of its own. The Future tells how it went."""
        if self.recordings is None or not self.vd_workspace:
            raise CommandError('unavailable', say('core.vd.not-found'))
        if not self.importing.acquire(blocking=False):
            raise CommandError('busy', say('core.vd.moving'))
        answer = Future()
        self.show_import(0, None)
        self.import_thread = threading.Thread(target=self.run_import, args=(self.recordings.folder, answer), name='vd import', daemon=True)
        self.import_thread.start()
        return answer

    def show_import(self, done, total):
        self.moving = dict(done=done, total=total)
        self.publish_vd()

    def run_import(self, root, answer):
        result = failure = None
        try:
            result = self.move_vd(root)
        except Exception as error:
            failure = error
        self.moving = None
        self.publish_vd()
        self.importing.release()
        if failure is not None:
            answer.set_exception(failure)
        else:
            answer.set_result(told(result))

    def move_vd(self, root):
        try:
            report = vd_import.run(self.vd_workspace, root, on_moved=self.media_jobs.enqueue, on_progress=self.show_import,
                                   cancelled=self.closing.is_set, turn=self.project_turn)
        except Busy:
            raise CommandError('busy', say('core.vd.moving-elsewhere')) from None
        except ValueError as error:
            raise CommandError('storage', str(error)) from error
        except (*FILE_STORAGE, KeyError, TypeError) as error:
            raise CommandError('storage', say('core.vd.failed', error=type(error).__name__)) from error
        return dict(changed=bool(report['moved'] or report['projects']), report=report)

    def decline_vd(self):
        if self.recordings is None:
            raise CommandError('unavailable', say('core.record.none-here'))
        if not self.importing.acquire(blocking=False):
            raise CommandError('busy', say('core.vd.moving'))
        try:
            vd_import.decline(self.recordings.folder)
        except OSError as error:
            raise CommandError('storage', say('core.vd.answer-not-saved', error=type(error).__name__)) from error
        finally:
            self.importing.release()
        self.publish_vd()
        return True

    @contextmanager
    def project_storage(self):
        if self.recordings is None:
            raise CommandError('unavailable', say('core.record.no-past-calls'))
        try:
            with self.project_turn:
                yield Projects(self.recordings.folder)
        except ProjectError as error:
            raise CommandError(error.code, str(error)) from error
        except DamagedProjects as error:
            raise CommandError('storage', str(error)) from error
        except Busy:
            raise CommandError('busy', say('core.project.busy-elsewhere')) from None
        except (*FILE_STORAGE, ValueError, KeyError, TypeError) as error:
            raise CommandError('storage', say('core.project.data-failed', error=type(error).__name__)) from error

    def reset_projects(self):
        """Only by the word of a person: the damaged list is put aside, and a new one begins."""
        with self.project_storage() as projects:
            changed = projects.set_aside()
        self.list_calls()
        return changed

    def project_changed(self, project):
        shown = self.session
        if isinstance(shown, ProjectSession) and shown.project == project and not self.active:
            self.open_project(project)
        self.list_calls()
        return True

    def create_project(self, calls, title=None):
        with self.project_storage() as projects, projects.change() as data:
            project = projects.create(data, calls, title)
            if self.active and self.state['session']['id'] in project['calls']:
                raise CommandError('busy', say('core.record.stop-first'))
        self.project_changed(project['id'])
        return dict(changed=True, project=project['id'])

    def rename_project(self, project, title):
        from projects import title_of

        with self.project_storage() as projects, projects.change() as data:
            found = projects.get(data, project)
            title = title_of(title)
            if found['title'] == title:
                return False
            found['title'] = title
        return self.project_changed(project)

    def add_to_project(self, project, calls):
        with self.project_storage() as projects, projects.change() as data:
            found = projects.get(data, project)
            items = projects.selection(data, calls)
            if self.active and self.state['session']['id'] in calls:
                raise CommandError('busy', say('core.record.stop-first'))
            found['calls'].extend(c['id'] for c in items)
            found['saved'].update({c['id']: c for c in items})
        return self.project_changed(project)

    def remove_from_project(self, project, call):
        with self.project_storage() as projects, projects.change() as data:
            found = projects.get(data, project)
            if not isinstance(call, str) or call not in found['calls']:
                raise CommandError('unknown_call', say('core.project.no-record'))
            projects.detach(data, call)
        return self.project_changed(project)

    def move_in_project(self, project, call, index):
        with self.project_storage() as projects, projects.change() as data:
            found = projects.get(data, project)
            if not isinstance(call, str) or call not in found['calls']:
                raise CommandError('unknown_call', say('core.project.no-record'))
            if not whole(index) or not 0 <= index < len(found['calls']):
                raise CommandError('bad_arguments', say('core.project.wrong-place'))
            if found['calls'].index(call) == index:
                return False
            found['calls'].remove(call)
            found['calls'].insert(index, call)
        return self.project_changed(project)

    def close_project(self, project):
        with self.lock:
            if isinstance(self.session, ProjectSession) and self.session.project == project:
                self.leave()
                self.send(type='notices', notices=[])
                self.send(type='session_closed')

    def dissolve_project(self, project):
        with self.project_storage() as projects, projects.change() as data:
            data.remove(projects.get(data, project))
        self.close_project(project)
        self.list_calls()
        return True

    def delete_project_with_calls(self, project):
        try:
            with self.project_storage() as projects, projects.change() as data:
                found = projects.get(data, project)
                calls = list(found['calls'])
                # Refuse known busy recordings before recycling the first one.
                for call in calls:
                    folder = find_call(projects.root, call)
                    if folder is None:
                        continue
                    if folder in self.reading_calls:
                        raise CommandError('busy', say('core.project.close-window-first'))
                    if ((self.file_jobs and self.file_jobs.busy(folder))
                            or (self.active and self.session.folder == folder)):
                        raise CommandError('busy', say('core.project.stop-first'))
                    with recording_lock(folder) as free:
                        if not free:
                            raise CommandError('busy', say('core.project.record-busy-elsewhere'))
                for call in calls:
                    self.check_closing('core.project.some-not-deleted')
                    if find_call(projects.root, call) is not None:
                        self.delete_saved_call(call, projects=projects, data=data)
                data.remove(found)
        except CommandError:
            shown = self.session
            if isinstance(shown, ProjectSession) and shown.project == project:
                with suppress(CommandError):
                    self.open_project(project, expected=shown)
            raise
        self.close_project(project)
        self.list_calls()
        return True

    def open_project(self, project, *, expected=None):
        if self.active:
            raise CommandError('busy', say('core.record.stop-first'))
        with self.project_storage() as projects:
            grouped = projects.grouped(list_calls(projects.root), people=False)
            view = next((p for p in grouped if p['id'] == project and p['kind'] == 'project'), None)
            if view is None:
                projects.get(projects.read(), project)
            for item in view['items']:
                if not item['missing'] and not item.get('away'):
                    self.settle(projects.root / item['id'])
            session = ProjectSession(projects.root, view)
            if self.state['processing'] != 'local':
                for item in view['items']:
                    item.pop('folder', None)
        utterances = {}
        for call, key, start, rows in session.utterances:
            identity = f'{call}:{key}'
            utterances[identity] = dict(id=identity, call=call, utterance=key, start_s=start,
                                        track=rows[0]['track'], parts=[wire_part(row) for row in rows])
        people, _ = session.speakers()
        with self.lock:
            if expected is not None and (self.session is not expected or self.active):
                return False
            if self.active:
                raise CommandError('busy', say('core.record.stop-first'))
            self.leave()
            self.session = session
            calls = {item['id'] for item in view['items']}
            for item in view['items']:
                job = next((job for job in self.state['file_jobs'] if job['call'] == item['id']), None)
                if job and item.get('file'):
                    item['file'].update({key: value for key, value in job.items() if key not in ('call', 'name')})
            session.file_checkpoints = [(job['call'], job['state'], job['stage'], job['processed_s'])
                                        for job in self.state['file_jobs'] if job['call'] in calls]
            self.utterances = utterances
            self.state['session'] = dict(
                view, folder=None, past=True, phase='done', elapsed_s=view['duration_s'], lag_s=0, queue=0,
                speakers_state=session.diar_state, speakers=[dict(id=i, name=n, count=c) for i, (n, c) in people.items()],
                can_undo=False, drafts=dict.fromkeys(TRACKS, ''), stages=[], read_only=True,
                written_bytes=0, memory=None, device=None, minutes=None, minutes_items=[], loudness=[], no_speech=None)
            self.send(type='notices', notices=[])
            self.send(type='session_started', session={**self.state['session'], 'utterances': list(utterances.values())})
        if expected is None and self.media_jobs is not None:
            for item in view['items']:
                if (not item['missing'] and not item.get('away')
                        and item.get('file', {}).get('stage', 'done') == 'done'):
                    self.media_jobs.enqueue(projects.root / item['id'])
        return True

    def settle(self, folder, stop=False):
        """The minutes of a call are written by one thread only: wait for the one that still has this folder."""
        with self.lock:
            keepers = [k for k in self.keepers if k.folder == folder]
            for keeper in keepers:
                if stop:
                    keeper.close()
                elif keeper.wanted() or keeper.job:
                    raise CommandError('busy', say('core.minutes.open-later'))
                else:
                    keeper.retire()
        for keeper in keepers:
            keeper.thread.join(5)
            if keeper.thread.is_alive():
                raise CommandError('busy', say('core.minutes.try-later'))
            if not stop:
                keeper.save()
        with self.lock:
            self.keepers = [k for k in self.keepers if k not in keepers]

    def read_call(self, call):
        """Return a saved recording without replacing the current session."""
        folder = self.call_folder(call)
        with self.lock:
            if self.state['session'] is not None and self.state['session']['id'] == call:
                if self.active:
                    raise CommandError('busy', say('core.record.still-going'))
                self.reading_calls.add(folder)
                self.read_sessions.pop(folder, None)
                return dict(changed=False, session=deepcopy({**self.state['session'], 'utterances': list(self.utterances.values())}),
                            notices=deepcopy(self.state['notices']))
            own_job = self.file_jobs is not None and self.file_jobs.owns(folder)
            own_job |= self.media_jobs is not None and self.media_jobs.folder == folder
        try:
            with recording_lock(folder) if has_import(folder) and not own_job else nullcontext(True) as free:
                if not free:
                    raise CommandError('busy', say('core.file.busy-elsewhere'))
                cached = self.read_sessions.get(folder)
                session = cached or PastSession(folder)
                utterances = [dict(id=key, track=rows[0]['track'], parts=[wire_part(row) for row in rows])
                              for key, rows in session.rows()]
                people, can_undo = session.speakers()
                data = dict(id=call, folder=self.local_folder(session), past=True, phase='done',
                            elapsed_s=session.clock.target()[0] // RATE, speakers_state=session.diar_state,
                            can_undo=can_undo, drafts=dict.fromkeys(TRACKS, ''), stages=[],
                            speakers=[dict(id=i, name=name, count=count) for i, (name, count) in people.items()],
                            read_only=bool(session.file and session.file['stage'] != 'done'),
                            minutes=None, minutes_items=[], utterances=utterances)
                data.update(read_info(folder))
                data.update(read_media(folder))
                if session.file:
                    if cached is not None:
                        session.file = file_details(folder) or session.file
                    job = next((job for job in self.state['file_jobs'] if job['call'] == call), None)
                    if job and session.file['stage'] != 'done':
                        session.file['state'] = job['state']
                    data['file'] = session.file
                data['no_speech'] = no_speech(folder, media=data)
                data['previous_text'] = previous(folder)
                notices = [dict(code=code, message=message, level='error')
                           for code, message in self.gap_notices(data.get('audio_gaps', {}))]
                data['unread'] = unread(folder)
                if data['unread'] is not None:
                    notices.append(dict(code='unread', message=missing(data['unread'], folder), level='info'))
                if (folder / 'minutes.json').is_file():
                    protocol = Minutes({item['id']: item for item in utterances})
                    try:
                        minutes = json.loads((folder / 'minutes.json').read_text(encoding='utf-8'))
                        protocol.restore(minutes)
                        data['minutes_items'] = protocol.view()
                    except (Rejected, ValueError, OSError):
                        notices.append(dict(code='minutes_read', level='error', message=say('core.minutes.unreadable')))
                with self.lock:
                    self.reading_calls.add(folder)
                    if not session.file or session.file['stage'] == 'done':
                        self.read_sessions[folder] = session
                return dict(changed=False, session=data, notices=notices)
        except (*FILE_STORAGE, ValueError, KeyError, TypeError) as error:
            raise CommandError('storage', say('core.record.unreadable-this')) from error

    def close_read_call(self, call):
        with self.lock:
            opened = {folder for folder in self.reading_calls if folder.name == call}
            self.reading_calls.difference_update(opened)
            for folder in opened:
                self.read_sessions.pop(folder, None)
            return bool(opened)

    def edit_read_call(self, call, action, arguments):
        """Edit only the named recording, even when another call is active."""
        folder = self.call_folder(call)
        if folder not in self.reading_calls:
            raise CommandError('unknown_call', say('core.record.window-closed'))
        allowed = dict(rename_speaker=self.rename_speaker, merge_speakers=self.merge_speakers,
                       assign_speaker=self.assign_speaker, undo_speaker=self.undo_speaker, fix_text=self.fix_text,
                       settle_doubt=self.settle_doubt,
                       mark_file_me=self.mark_file_me, edit_minutes=self.edit_minutes)
        command = allowed.get(action) if isinstance(action, str) else None
        if command is None or not isinstance(arguments, dict) or 'session' in arguments:
            raise CommandError('bad_arguments', say('core.command.wrong-arguments'))
        if action == 'edit_minutes':
            target = self.state['session'] and self.state['session']['id'] == call
            if target and self.active:
                raise CommandError('busy', say('core.record.still-going'))
            if target:
                try:
                    signature(command).bind(**arguments)
                except TypeError as error:
                    raise CommandError('bad_arguments', say('core.command.wrong-arguments')) from error
                return command(**arguments)
            self.settle(folder)
            session = self.read_sessions.get(folder) or PastSession(folder)
            return self.edit_saved_minutes(session, arguments)
        session = self.session if self.session and self.session.folder == folder else self.read_sessions.get(folder)
        if session is None:
            session = PastSession(folder)
            self.check_file_edit(session)
            self.read_sessions[folder] = session
        if self.active_for(session):
            raise CommandError('busy', say('core.record.finish-first'))
        if session is not self.session:
            self.settle(folder)
        try:
            signature(command).bind(**arguments, session=session)
        except TypeError as error:
            raise CommandError('bad_arguments', say('core.command.wrong-arguments')) from error
        changed = command(**arguments, session=session)
        if changed and session is not self.session and (folder / 'minutes.json').is_file():
            self.edit_saved_minutes(session, None)
        return changed

    def edit_saved_minutes(self, session, arguments):
        path = session.folder / 'minutes.json'
        if not path.is_file():
            raise CommandError('minutes_off', say('core.minutes.none-yet'))
        try:
            data = json.loads(path.read_text(encoding='utf-8'))
            utterances = {key: dict(id=key, track=rows[0]['track'], parts=[wire_part(row) for row in rows])
                          for key, rows in session.rows()}
            desk = Desk(threading.RLock())
            def notice(_, message):
                if message:
                    raise CommandError('storage', message)
            with desk.ready:
                keeper = Keeper(utterances, lambda: session.clock.target()[0] / RATE,
                                lambda *_: None, notice, session.folder, desk)
                keeper.reopen(data)
                if arguments is None:
                    keeper.refresh()
                    changed = True
                else:
                    fields = dict(arguments)
                    changed = keeper.edit(fields.pop('item'), fields)
            if changed:
                keeper.save()
            return changed
        except (Rejected, KeyError, TypeError, ValueError, OSError) as error:
            raise CommandError('storage', say('core.minutes.not-changed')) from error

    def open_call(self, call):
        return self.show_call(call)

    def show_call(self, call, *, expected=None):
        """Show a saved call in place of the finished one."""
        if self.active:
            raise CommandError('busy', say('core.record.stop-first'))
        folder = self.call_folder(call)
        with self.lock:
            own_job = (self.file_jobs is not None and self.file_jobs.owns(folder))
            own_job |= (self.media_jobs is not None and self.media_jobs.folder == folder)
        try:
            with recording_lock(folder) if has_import(folder) and not own_job else nullcontext(True) as free:
                if not free:
                    raise CommandError('busy', say('core.file.busy-elsewhere'))
                shown = self.session
                if shown is not None and shown.folder == folder:
                    prior = getattr(shown, 'file', None)
                    if prior is None:
                        if self.media_jobs is not None:
                            self.media_jobs.enqueue(folder)
                        return False
                    details = file_details(folder)
                    if details and prior['stage'] == 'done' and details == prior:
                        with self.lock:
                            shown.file = details
                            self.update(shown, file=details)
                        if self.media_jobs is not None:
                            self.media_jobs.enqueue(folder)
                        return details != prior
                self.settle(folder)
                session = PastSession(folder)
                session_info = read_info(folder)
                lacks = unread(folder)
                minutes = None
                if (folder / 'minutes.json').is_file():
                    minutes = json.loads((folder / 'minutes.json').read_text(encoding='utf-8'))
        except MediaError as error:
            raise CommandError(error.code, str(error)) from error
        except (*FILE_STORAGE, ValueError, KeyError, TypeError) as error:
            raise CommandError('storage', say('core.record.unreadable-this-error', error=type(error).__name__)) from error
        self.publish_options()
        with self.lock:
            if expected is not None and (self.session is not expected or self.active):
                return False
            self.leave()
            self.session = session
            for key, rows in session.rows():
                self.utterances[key] = dict(id=key, track=rows[0]['track'], parts=[wire_part(row) for row in rows])
            people, can_undo = session.speakers()
            self.state['session'] = dict(
                id=folder.name, folder=self.local_folder(session), past=True, phase='done', elapsed_s=session.clock.target()[0] // RATE,
                lag_s=0, queue=0, speakers_state=session.diar_state, can_undo=can_undo, drafts=dict.fromkeys(TRACKS, ''), stages=[],
                speakers=[dict(id=i, name=name, count=count) for i, (name, count) in people.items()],
                read_only=bool(session.file and session.file['stage'] != 'done'),
                written_bytes=sum(session.written.values()), memory=None, device=None, minutes=None, minutes_items=[])
            self.state['session'].update(session_info)
            self.state['session'].update(read_media(folder))
            if not self.state['session']['loudness'] and not self.state['session']['read_only']:
                self.state['session']['loudness_ready'] = 0
            if session.file:
                job = next((job for job in self.state['file_jobs'] if job['call'] == call), None)
                if job and session.file['stage'] != 'done':
                    session.file['state'] = job['state']
                self.state['session']['file'] = session.file
            self.state['session']['no_speech'] = no_speech(folder, media=self.state['session'])
            self.state['session']['previous_text'] = previous(folder)
            self.state['session']['unread'] = lacks
            self.send(type='notices', notices=[])
            self.send(type='session_started', session={**self.state['session'], 'utterances': list(self.utterances.values())})
            self.publish_gaps(session_info.get('audio_gaps', {}))
            if lacks is not None:
                self.notice('unread', missing(lacks, folder), level='info')
            if minutes is not None:
                self.keep(session)
                try:
                    self.keeper.reopen(minutes)
                except Rejected:
                    self.keeper.close()
                    self.keeper = None
                    self.notice('minutes_read', say('core.minutes.unreadable-file-kept'))
        if self.media_jobs is not None and not self.state['session']['read_only']:
            self.media_jobs.enqueue(folder)
        return True

    def leave(self):
        """The finished call is not shown any more."""
        self.session = None
        self.utterances = {}
        if self.keeper is not None:
            self.keeper.retire()
            self.keeper = None
        self.state['notices'] = []
        self.state['session'] = None

    def delete_call(self, call):
        folder = self.call_folder(call)
        deleted_at = time.time()
        changed = self.delete_saved_call(call)
        if changed and self.restore is not None:
            self.deleted_call = (folder, deleted_at)
        return changed

    def restore_call(self, call):
        deleted = self.deleted_call
        if deleted is None or deleted[0].name != call or deleted[0].parent != self.recordings.folder:
            raise CommandError('unknown_call', say('core.record.not-returnable'))
        folder, deleted_at = deleted
        try:
            self.restore(folder, deleted_at)
        except OSError as error:
            raise CommandError('storage', say('core.record.not-returned')) from error
        self.deleted_call = None
        return True

    def delete_items(self, calls, projects, keep_calls=False):
        """Several recordings and projects at once. What is busy stays and says why, the rest goes."""
        for ids in (calls, projects):
            if not isinstance(ids, list) or any(not isinstance(item, str) for item in ids):
                raise CommandError('bad_arguments', say('core.command.wrong-arguments'))
        if not isinstance(keep_calls, bool) or not calls and not projects:
            raise CommandError('bad_arguments', say('core.delete.choose'))
        deleted, skipped, touched, gone = [], [], [], []
        failure = None

        def skip(item, error):
            skipped.append(dict(id=item, code=error.code, message=str(error)))

        try:
            with self.project_storage() as storage, storage.change() as data:
                chosen = [p for p in data if p['id'] in projects]
                known = {p['id'] for p in chosen}
                for project in dict.fromkeys(projects):
                    if project not in known:
                        skip(project, CommandError('unknown_project', say('core.project.gone')))
                inside = {call for p in chosen for call in p['calls']}
                targets = [call for call in dict.fromkeys(calls) if call not in inside]
                if not keep_calls:
                    targets += [call for p in chosen for call in p['calls'] if find_call(storage.root, call) is not None]
                # As it was before, for the undo.
                touched = [(index, deepcopy(p)) for index, p in enumerate(data)
                           if p['id'] in known or set(p['calls']).intersection(targets)]
                for call in targets:
                    folder = storage.root / call
                    try:
                        self.check_closing('core.project.some-not-deleted')  # The list of projects is saved with what is done.
                        self.delete_saved_call(call, projects=storage, data=data)
                    except CommandError as error:
                        if error.code == 'unknown_call' or folder.exists():
                            skip(call, error)
                            continue
                        # The folder is in the recycle bin, only the list of projects could not be written: the end tries again.
                        with self.lock:
                            self.forget_file(folder)
                    deleted.append(call)
                stayed = {item['id'] for item in skipped}
                for project in chosen:
                    if not keep_calls and stayed.intersection(project['calls']):
                        skip(project['id'], CommandError('project_kept', say('core.project.some-not-deleted')))
                    else:
                        data.remove(project)
                        gone.append(project['id'])
        except CommandError as error:
            if not deleted:
                raise
            failure = error
        if failure is not None:
            for project in gone:
                skip(project, failure)
            gone = []
        undo = None
        if deleted or gone:
            if self.restore is not None:
                undo = uuid4().hex
            self.deleted_items = undo and dict(undo=undo, calls=deleted, projects=touched, gone=set(gone), root=self.recordings.folder)
        shown = self.session
        if isinstance(shown, ProjectSession):
            if shown.project in gone:
                self.close_project(shown.project)
            elif shown.project in {p['id'] for _, p in touched}:
                with suppress(CommandError):
                    self.open_project(shown.project, expected=shown)
        return dict(changed=bool(deleted or gone), deleted=deleted, projects=gone, skipped=skipped, undo=undo)

    def restore_items(self, undo):
        """Everything of the last delete_items. What did not come back can be asked for again with the same mark."""
        batch = self.deleted_items
        if batch is None or undo != batch['undo'] or batch['root'] != self.recordings.folder:
            raise CommandError('unknown_call', say('core.delete.too-late'))
        root = batch['root']
        wanted = [root / call for call in batch['calls'] if not (root / call).exists()]
        if wanted and self.restore is restore_recycled:
            with suppress(OSError):  # Which folders are back is seen below.
                restore_all_recycled(wanted)
        elif self.restore is not None:
            for folder in wanted:
                with suppress(OSError):
                    self.restore(folder, None)
        restored = [call for call in batch['calls'] if (root / call).is_dir()]
        lost = [call for call in batch['calls'] if call not in restored]
        returned = []
        with self.project_storage() as storage, storage.change() as data:
            for index, before in batch['projects']:
                project = next((p for p in data if p['id'] == before['id']), None)
                back = set(restored)
                if project is None:
                    if before['id'] not in batch['gone']:
                        continue  # Taken apart after the deletion: its recordings stay outside.
                    project = dict(before, calls=[], saved={})
                    data.insert(index, project)
                    returned.append(project['id'])
                    back = set(before['calls']).difference(lost)
                taken = {call for p in data for call in p['calls']}
                present = set(project['calls'])
                present.update(call for call in before['calls'] if call in back and call not in taken)
                extra = [call for call in project['calls'] if call not in before['calls']]
                if present.difference(project['calls']):
                    project['calls'] = [call for call in before['calls'] if call in present] + extra
                    for call in present:
                        project['saved'].setdefault(call, before['saved'].get(call))
        batch['gone'].difference_update(returned)
        if lost:
            batch['calls'] = lost
        else:
            self.deleted_items = None
        shown = self.session
        if isinstance(shown, ProjectSession) and shown.project in {p['id'] for _, p in batch['projects']}:
            with suppress(CommandError):
                self.open_project(shown.project, expected=shown)
        return dict(changed=bool(restored or returned), restored=restored, projects=returned,
                    failed=[dict(id=call, code='storage', message=say('core.record.not-returned')) for call in lost])

    def delete_saved_call(self, call, *, projects=None, data=None):
        """The whole folder: sound, text and minutes."""
        folder = self.call_folder(call)
        with self.lock:
            if (self.queue_keeper is not None and self.queue_keeper.folder == folder
                    or any(item['call'] == call and item['state'] == 'running' for item in self.state['minutes_queue'])):
                raise CommandError('busy', say('core.minutes.stop-first'))
            if folder in self.reading_calls:
                raise CommandError('busy', say('core.record.close-window-first'))
            if self.file_jobs is not None and self.file_jobs.busy(folder):
                raise CommandError('busy', say('core.file.stop-first'))
            shown = self.session is not None and self.session.folder == folder
            if shown and self.active:
                raise CommandError('busy', say('core.record.stop-first'))
            if shown:
                self.leave()
                self.send(type='notices', notices=[])
                self.send(type='session_closed')
        self.settle(folder, stop=True)
        try:
            if projects is not None:
                discard(folder, self.remove)
                projects.detach(data, call)
                projects.write(data)
            else:
                with self.project_storage() as storage:
                    if storage.read():
                        with storage.change() as saved:
                            discard(folder, self.remove)
                            storage.detach(saved, call)
                    else:
                        discard(folder, self.remove)
        except Busy:
            raise CommandError('busy', say('core.record.written-elsewhere')) from None
        except OSError as error:
            raise CommandError('storage', say('core.delete.failed', error=type(error).__name__)) from error
        with self.lock:
            self.forget_file(folder)
        shown = self.session
        if projects is None and isinstance(shown, ProjectSession):
            self.open_project(shown.project)
        return True

    # Minutes. The keeper shares our lock, so its state and the transcript never disagree.

    def open_model(self, provider, model=None, consent=False, address=None, place=None):
        """Consent belongs to this one command. It is not stored, so it cannot pass to another call.

        `model`, `address` and `place` are what the user has seen: the consent is for them only.
        """
        about = self.connections.describe(provider)
        if about is None:
            raise CommandError('bad_arguments', say('core.connection.unknown'))
        if place not in (None, *PLACES):
            raise CommandError('bad_arguments', say('core.command.wrong-arguments'))
        if not about['address'] and provider == 'codex':
            raise CommandError('no_program', say('core.codex.not-found'))
        if not about['address']:
            raise CommandError('no_address', say('core.server.set-address-in-settings'))
        if address is not None and address != about['address']:
            raise self.outdated('address_changed', say('core.consent.address-changed'))
        if model not in (None, about['model']) or place is not None and PLACES.index(about['place']) > PLACES.index(place):
            raise self.outdated('model_changed', say('core.consent.model-changed'))
        model, place = about['model'], about['place']
        if place != 'local' and consent is not True:
            raise CommandError('no_consent', say('core.consent.needed'))
        if about['key'] == 'none':
            raise CommandError('no_key', say('core.model.no-key', name=about['name']))
        connection = self.connect(provider, model)
        if getattr(connection, 'address', about['address']) != about['address']:  # Changed just now by another copy.
            raise self.outdated('address_changed', say('core.consent.address-changed'))
        return connection, dict(provider=provider, model=model, place=place, address=about['address'])

    def outdated(self, code, message):
        """Another copy has changed the connection. The window gets the new one, or the user could not agree to it."""
        self.publish_models()
        return CommandError(code, message)

    def turn_on(self, session, connection, info, earlier):
        if self.keeper is None:
            self.keep(session)
        self.notice('minutes_moved', None)
        self.keeper.turn_on(connection, info, earlier)

    def keep(self, session):
        self.keeper = keeper = Keeper(
            self.utterances, lambda: session.clock.target()[0] / RATE,
            lambda status, items: self.update(session, minutes=status, minutes_items=items),
            self.notice, session.folder, self.desk, self.connections.step_s, allow=self.connections.allow, paid=self.paid)
        options = self.state['minutes_options']
        keeper.tune(options['every_s'], options['detail'])
        self.keepers = [k for k in self.keepers if k.thread.is_alive()] + [keeper]
        if self.state['session']['phase'] == 'done':
            keeper.finish()
        keeper.start()

    def paid(self, info, cost):
        try:
            self.connections.paid(info, cost)
        finally:
            self.publish_options()

    # Files of the connections may have to wait for another copy of the program, so nothing here and nothing that
    # reads them is called under `lock`: the transcript would wait too.

    def publish_options(self):
        with self.reading_options:
            options = self.connections.options.state()
            self.publish_read('minutes_options', options)
        return options

    def publish_models(self):
        with self.reading_options:
            return self.publish_read('minutes_models', self.connections.state())

    def learn_models(self):
        began = time.monotonic()
        changed = self.connections.learn()
        if not self.closed and (outcome := getattr(self.connections, 'learned', None)):
            self.outside_log('codex_models', 'codex', outcome, round((time.monotonic() - began) * 1000))
        if changed and not self.closed:
            self.publish_models()

    def connect(self, provider, model):
        return watched(self.connections.open(provider, model), provider, lambda *how: self.outside_log('minutes_request', *how))

    def outside_log(self, operation, who, outcome, ms, size=None):
        """For the journal of the interface: who was asked, how it ended and how long it took. Nothing of the request itself."""
        self.send(type='outside_log', operation=operation, who=who, outcome=outcome, ms=ms, size=size)

    def publish_read(self, name, value):
        with self.lock:
            if value == self.state[name]:
                return False
            self.state[name] = value
            self.send(type=name, **{name: value})
            return True

    def save_options(self, change, **fields):
        before = self.state['minutes_options']
        try:
            change(**fields)
        except ValueError:
            raise CommandError('storage', say('core.minutes.settings-damaged')) from None
        except OSError as error:
            raise CommandError('storage', say('core.minutes.settings-not-saved', error=type(error).__name__)) from None
        return self.publish_options() != before

    def tune_minutes(self, every_s=None, detail=None):
        """For this call and the next ones."""
        fields = {name: value for name, value in dict(every_s=every_s, detail=detail).items() if value is not None}
        if not fields or every_s is not None and (not whole(every_s) or every_s not in EVERY) or detail is not None and detail not in DETAILS:
            raise CommandError('bad_arguments', say('core.command.wrong-arguments'))
        changed = self.save_options(self.connections.options.change, **fields)
        with self.lock:
            if self.keeper is not None:
                options = self.state['minutes_options']
                self.keeper.tune(options['every_s'], options['detail'])
        return changed

    def limit_spending(self, usd=None):
        """Dollars a month for all clouds together. None removes the limit."""
        if usd is not None and not (amount(usd) and 0.01 <= usd <= LIMIT_MAX):
            raise CommandError('bad_arguments', say('core.spending.need-number', most=LIMIT_MAX))
        changed = self.save_options(self.connections.options.change, fresh=True, limit_usd=usd)
        self.publish_models()  # An unreadable file has been replaced.
        with self.lock:
            keeper = self.keeper
            if keeper is not None and keeper.error and keeper.error.code in ('budget', 'unknown_price', 'spending_unknown'):
                keeper.again()
        return changed

    def set_model(self, provider, model=None, address=None):
        """Which model a connection uses, and where the own server is. Without an address the own server is forgotten."""
        about = self.connections.describe(provider)
        own = provider == 'own'
        if about is None or address is not None and (not own or not isinstance(address, str)):
            raise CommandError('bad_arguments', say('core.command.wrong-arguments'))
        place = about['place']
        if own and address is not None:
            try:
                address, place = own_address(address)
            except ValueError as reason:
                raise CommandError('bad_address', str(reason)) from None
        if not (self.connections.valid_model(model) or own and address is None and model is None):
            raise CommandError('bad_model', say('core.model.need-name'))
        target = dict(address=(address or '') if own else about['address'], place=self.connections.place_of(provider, place, model or ''))
        # If this fails, the minutes go on to the address the user has agreed to.
        self.save_options(self.connections.choose, provider=provider, model=model, address=address)
        with self.lock:
            self.forget_check(provider)
            self.part_with(provider, target)
        changed = self.publish_models()
        if not target['address']:
            return changed
        connection = self.connect(provider, model)
        # Another copy may have changed the address once more.
        target['address'] = getattr(connection, 'address', target['address'])
        with self.lock:
            self.part_with(provider, target)
            keeper = self.keeper
            if keeper is not None and keeper.info and keeper.info['provider'] == provider and keeper.info['model'] != model:
                keeper.swap(connection, {**keeper.info, 'model': model})
        return changed

    def part_with(self, provider, target):
        """Stop the minutes whose text goes elsewhere than `target`, finished calls too. What counts is what the user
        agreed to for the call: the settings on the disk may come from another copy."""
        for keeper in self.keepers:
            if not keeper.info or keeper.info['provider'] != provider or not (keeper is self.keeper or keeper.job or keeper.wanted()):
                continue
            if keeper.info['address'] != target['address']:
                why = say('core.minutes.address-changed')
            elif keeper.info['place'] != target['place']:
                why = say('core.minutes.goes-elsewhere')
            else:
                continue
            keeper.turn_off()
            self.notice('minutes_moved', say('core.minutes.stopped-because', why=why), level='info')

    def forget_check(self, provider):
        """What was found with the old key, model or address means nothing now."""
        with self.lock:
            request = self.checking.pop(provider, None)
            if request is not None:
                request.stop()
            self.connections.checks.pop(provider, None)

    def check_model(self, provider):
        """Answers at once. The result comes with `minutes_models`. Not a word of the call is sent."""
        about = self.connections.describe(provider)
        if about is None:
            raise CommandError('bad_arguments', say('core.connection.unknown'))
        if not about['address'] and provider == 'codex':
            raise CommandError('no_program', say('core.codex.not-found'))
        if not about['address']:
            raise CommandError('no_address', say('core.server.set-address'))
        if about['key'] == 'none':
            raise CommandError('no_key', say('core.model.no-key', name=about['name']))
        model, what = self.connect(provider, about['model']), (about['address'], about['model'])
        with self.lock:
            if self.closed or provider in self.checking and self.connections.checks[provider][0] == what:
                return False
            self.forget_check(provider)
            request = self.checking[provider] = Request()
            self.connections.checks[provider] = what, dict(state='checking', message=None, seconds=None)
        self.publish_models()
        threading.Thread(target=self.run_check, args=(about, model, request), name='check', daemon=True).start()
        return True

    def run_check(self, about, model, request):
        result = self.connections.check(about, model, request)
        with self.lock:
            if self.checking.get(about['id']) is request:
                del self.checking[about['id']]
                self.connections.checks[about['id']] = (about['address'], about['model']), result
        self.publish_models()
        self.publish_options()

    def publish_minutes_queue(self):
        self.send(type='minutes_queue', minutes_queue=deepcopy(self.state['minutes_queue']))

    def start_minutes_queue(self, calls, provider, model=None, consent=False, address=None, place=None):
        if not isinstance(calls, list) or not calls or not all(isinstance(call, str) for call in calls):
            raise CommandError('bad_arguments', say('core.record.choose'))
        with self.lock:
            if self.recordings is None:
                raise CommandError('unavailable', say('core.record.no-past-calls'))
            if self.queue_thread is not None and self.queue_thread.is_alive():
                raise CommandError('busy', say('core.queue.already-running'))
            if not all(isinstance(value, str) and value for value in (model, address, place)):
                raise CommandError('no_consent', say('core.queue.confirm'))
        self.open_model(provider, model, consent, address, place)  # May wait for a file of another copy: never under `lock`.
        with self.lock:
            self.state['minutes_queue'] = [dict(call=call, state='waiting', reason=None) for call in dict.fromkeys(calls)]
            self.publish_minutes_queue()
            self.queue_thread = threading.Thread(target=self.run_minutes_queue,
                args=(self.recordings.folder, provider, model, consent, address, place), daemon=True, name='minutes queue')
            self.queue_thread.start()
        return True

    def stop_minutes_queue(self, call=None):
        with self.lock:
            for item in self.state['minutes_queue']:
                if (call is None or item['call'] == call) and item['state'] in ('waiting', 'running'):
                    if item['state'] == 'running' and self.queue_keeper is not None:
                        self.queue_keeper.close()
                    item.update(state='stopped', reason=say('core.queue.stopped-by-user'))
            self.publish_minutes_queue()
        return True

    def run_minutes_queue(self, root, provider, model, consent, address, place):
        for item in self.state['minutes_queue']:
            while not self.closed:
                with self.lock:
                    if item['state'] != 'waiting':
                        break
                    blocked = self.active or self.queue_starting
                    if not blocked:
                        item.update(state='running', reason=None)
                        self.publish_minutes_queue()
                    elif item['reason'] is None:
                        item['reason'] = say('core.queue.call-going')
                        self.publish_minutes_queue()
                if blocked:
                    time.sleep(.1)
                    continue
                try:
                    state, reason = self.queue_record(item, root, provider, model, consent, address, place)
                except CommandError as error:
                    state, reason = 'failed', str(error)
                except Exception as error:
                    state, reason = 'failed', say('core.minutes.failed-error', error=type(error).__name__)
                with self.lock:
                    if self.closed or item['state'] == 'stopped':
                        break
                    item.update(state=state, reason=reason)
                    self.publish_minutes_queue()
                if state == 'done' and not self.closed:
                    with suppress(CommandError):
                        self.list_calls()
        if not self.closed:
            with suppress(CommandError):
                self.list_calls()

    def queue_record(self, item, root, provider, model, consent, address, place):
        if self.recordings.folder != root:
            return 'skipped', say('core.queue.folder-changed')
        folder = find_call(root, item['call'])
        if folder is None:
            return 'skipped', say('core.queue.record-gone')
        if is_away(folder.stat()) or any(is_away(info) for info in files(folder).values()):
            return 'skipped', say('core.queue.only-in-onedrive')
        with recording_lock(folder) as free:
            if not free:
                return 'skipped', say('core.queue.record-busy')
            with self.lock:
                if item['state'] == 'stopped':
                    return 'stopped', None
                if self.active or self.queue_starting:
                    return 'waiting', say('core.queue.call-going')
                if any((folder / name).exists() for name in ('minutes.json', 'minutes.txt')):
                    return 'skipped', say('core.queue.minutes-exist')
                if any(k.folder == folder and (k.job or k.model or k.worth_saving()) for k in self.keepers):
                    return 'skipped', say('core.queue.minutes-in-progress')
                if self.file_jobs and self.file_jobs.busy(folder):
                    return 'skipped', say('core.queue.record-processing')
            session = PastSession(folder)
            if session.file and session.file['stage'] != 'done':
                return 'skipped', say('core.queue.no-transcript')
            rows = {key: dict(id=key, track=parts[0]['track'], parts=[wire_part(row) for row in parts])
                    for key, parts in session.rows()}
            if not rows:
                return 'skipped', say('core.queue.no-text')
            with self.lock:
                if item['state'] == 'stopped' or self.closed:
                    return 'stopped', None
                if self.active or self.queue_starting:
                    return 'waiting', say('core.queue.call-going')
                if any((folder / name).exists() for name in ('minutes.json', 'minutes.txt')):
                    return 'skipped', say('core.queue.minutes-exist')
                if any(k.folder == folder and (k.job or k.model or k.worth_saving()) for k in self.keepers):
                    return 'skipped', say('core.queue.minutes-in-progress')
                connection, info = self.open_model(provider, model, consent, address, place)

                def progress(status, _):
                    reason = status['error'] and status['error']['message']
                    if item['state'] == 'running' and reason != item['reason']:
                        item['reason'] = reason
                        self.publish_minutes_queue()

                keeper = Keeper(rows, lambda: session.clock.target()[0] / RATE, progress,
                                self.notice, folder, self.desk, self.connections.step_s,
                                allow=self.connections.allow, paid=self.paid)
                keeper.queue_record = True
                keeper.tune(self.state['minutes_options']['every_s'], self.state['minutes_options']['detail'])
                keeper.finish()
                keeper.turn_on(connection, info, True)
                if not keeper.allowed():
                    return 'skipped', say('core.queue.no-text')
                keeper.retire()
                keeper.start()
                self.queue_keeper = keeper
            try:
                keeper.thread.join()
                with self.lock:
                    if keeper.complete:
                        if keeper.save_conflict:
                            return 'skipped', say('core.queue.minutes-appeared')
                        if keeper.dirty:
                            return 'failed', say('core.minutes.not-saved')
                        if self.session is not None and self.session.folder == folder:
                            data = json.loads((folder / 'minutes.json').read_text(encoding='utf-8'))
                            if self.keeper is None:
                                self.keep(self.session)
                            self.keeper.reopen(data)
                        return 'done', None
                    if keeper.closed:
                        return 'waiting', say('core.queue.call-going')
                    return 'failed', keeper.error.message if keeper.error else say('core.minutes.failed')
            finally:
                with self.lock:
                    self.queue_keeper = None

    def start_minutes(self, provider, model=None, consent=False, earlier=False, address=None, place=None, call=None):
        """Also changes the model. `earlier` allows to send what was said before this moment.

        `call` is the recording the user has agreed for: another one may have been opened since.
        """
        if not isinstance(earlier, bool):
            raise CommandError('bad_arguments', say('core.command.wrong-arguments'))
        session = self.session
        if session is None:
            raise CommandError('no_session', say('core.record.none-yet'))
        if isinstance(session, ProjectSession):
            raise CommandError('project_read_only', say('core.minutes.open-single'))
        opened = self.open_model(provider, model, consent, address, place)
        self.publish_options()
        with self.lock:
            if self.queue_keeper is not None and self.queue_keeper.folder == session.folder:
                raise CommandError('busy', say('core.minutes.in-progress'))
            if self.file_jobs is not None and self.file_jobs.replaces_text(session.folder):
                raise CommandError('busy', say('core.minutes.text-changing'))
            if self.session is not session:
                raise CommandError('no_session', say('core.record.closed'))
            if call is not None and self.state['session']['id'] != call:
                raise CommandError('no_session', say('core.minutes.another-open'))
            self.turn_on(session, *opened, earlier)
        return True

    def stop_minutes(self):
        with self.lock:
            return self.keeper is not None and self.keeper.turn_off()

    def pause_minutes(self):
        with self.lock:
            return self.keeper is not None and self.keeper.pause()

    def working_keeper(self):
        if self.keeper is None or self.keeper.model is None:
            raise CommandError('minutes_off', say('core.minutes.off'))
        return self.keeper

    def resume_minutes(self, held=False):
        """`held` allows to send what was said while that was not allowed."""
        if not isinstance(held, bool):
            raise CommandError('bad_arguments', say('core.command.wrong-arguments'))
        with self.lock:
            return self.working_keeper().resume(held)

    def update_minutes(self):
        with self.lock:
            return self.working_keeper().update_now()

    def edit_minutes(self, item, **fields):
        with self.lock:
            keeper = self.keeper
            if keeper is None:
                raise CommandError('minutes_off', say('core.minutes.none-yet'))
            try:
                changed = keeper.edit(item, fields)
            except Rejected as reason:
                code = 'unknown_item' if str(reason) == 'id' else 'bad_arguments'
                raise CommandError(code, say('core.minutes.no-item') if code == 'unknown_item' else say('core.minutes.wrong-change')) from None
        if changed:
            keeper.save()
        return changed

    def set_model_key(self, provider, key=None, paid=False, remember=False, address=None):
        """None forgets the key. A key of the own server comes with the address it was entered for. `paid` is the user's word about Gemini: Google may learn from what comes with a free key."""
        about = self.connections.describe(provider)
        if about is None or about['key'] is None or not isinstance(remember, bool) or address is not None and provider != 'own':
            raise CommandError('bad_arguments', say('core.command.wrong-arguments'))
        if key is not None:
            if not isinstance(key, str) or not re.fullmatch(r'[!-~]{8,300}', key):
                raise CommandError('bad_key', say('core.key.wrong'))
            if provider == 'gemini' and paid is not True:
                raise CommandError('unpaid_key', say('core.key.need-paid'))
        if provider == 'own' and not about['address']:
            raise CommandError('no_address', say('core.server.set-address'))
        if provider == 'own' and address != about['address']:
            raise self.outdated('address_changed', say('core.key.address-changed'))
        try:
            self.connections.keys.set(self.connections.key_name(provider, about['address']), key, remember)
        except OSError as error:
            raise CommandError('storage', say('core.key.not-saved', error=type(error).__name__)) from None
        with self.lock:
            self.forget_check(provider)
        changed = self.publish_models()
        with self.lock:
            if key is not None and self.keeper is not None and self.keeper.info and self.keeper.info['provider'] == provider:
                self.keeper.again()
        return changed

    def stages(self, session):
        return [dict(id=name, **stage) for name, stage in session.stages.items()]

    def memory(self):
        machine = psutil.virtual_memory()
        return dict(core=psutil.Process().memory_info().rss, used=machine.total - machine.available, total=machine.total)

    def local_folder(self, session):
        return str(session.folder) if self.state['processing'] == 'local' else None

    def stop(self):
        with self.lock:
            if not self.active or self.state['session']['phase'] in ('saving', 'save_failed'):
                return False
            session = self.session
            self.update(session, phase='saving')
            if self.microphone is not None:
                self.microphone.stop_watch()
                self.mic_check.cancel('ended')
                self.mic_check.ask = None
                self.publish_microphone()
        session.stop()
        return True

    def retry_save(self):
        with self.reading_events:
            with self.lock:
                if not self.active or self.state['session']['phase'] != 'save_failed':
                    raise CommandError('busy', say('core.record.nothing-to-save'))
                session = self.session
                self.update(session, phase='saving')
            with session.lock:
                session.save_text(final=True)
            self.drain(session)
            self.finish(session)
            return session.saved

    def edit(self, session=None, **change):
        session = self.session if session is None else session
        if session is None:
            raise CommandError('no_session', say('core.record.none-yet'))
        self.check_file_edit(session)
        with self.media_jobs.edit(session.folder) if self.media_jobs and not self.active_for(session) else nullcontext():
            return self.edit_session(session, change)

    def edit_session(self, session, change):
        try:
            if 'fix' in change:
                changed = session.fix_text(*change['fix'])
            elif 'settle' in change:
                changed = session.settle_doubt(*change['settle'])
            else:
                changed = session.edit_speaker(**change) if change else session.undo_speaker()
        except OSError as error:
            raise CommandError('storage', say('core.record.edit-not-saved', error=type(error).__name__)) from error
        if changed:
            if not self.active_for(session):
                with self.reading_events:
                    self.drain(session)
            self.publish_speakers(session)
            if not self.active_for(session):
                rows = [part for _, parts in session.rows() for part in parts] if hasattr(session, 'rows') else session.transcript_rows()
                with recording_lock(session.folder) as free:
                    if free:
                        refresh_parts(session.folder, rows, session.clock.target()[0] / RATE)
                self.media_ready(session.folder)
        return changed

    def known(self, speaker, session=None):
        session = self.session if session is None else session
        self.check_file_edit(session)
        if not whole(speaker) or session is None or speaker not in session.speakers()[0]:
            raise CommandError('unknown_speaker', say('core.speaker.gone'))
        return speaker

    def check_file_edit(self, session=None):
        session = self.session if session is None else session
        if isinstance(session, ProjectSession):
            raise CommandError('project_read_only', say('core.speaker.open-single'))
        if (self.file_jobs and session is not None and session.folder in self.file_jobs.voices or
                (getattr(session, 'file', None) or {}).get('stage', 'done') != 'done'):
            raise CommandError('busy', say('core.speaker.finish-first'))

    def rename_speaker(self, speaker, name, session=None):
        if not isinstance(name, str) or not name.strip() or len(name) > 100:
            raise CommandError('bad_name', say('core.speaker.need-name'))
        return self.edit(session, speaker=self.known(speaker, session), name=name)

    def merge_speakers(self, speaker, into, session=None):
        return self.edit(session, speaker=self.known(speaker, session), into=self.known(into, session))

    def assign_speaker(self, utterance, offset, into=None, new=False, session=None):
        if not whole(utterance) or not whole(offset) or not isinstance(new, bool):
            raise CommandError('bad_arguments', say('core.command.wrong-arguments'))
        return self.edit(session, anchor=(utterance, offset), into=None if into is None else self.known(into, session), new=new)

    def fix_text(self, utterance, offset, text=None, session=None):
        """A person corrects what was recognized. None brings back the words of the model."""
        if not whole(utterance) or not whole(offset) or not (text is None or isinstance(text, str)):
            raise CommandError('bad_arguments', say('core.command.wrong-arguments'))
        text = None if text is None else ' '.join(text.split())
        if text is not None and not 0 < len(text) <= FIX_MAX:
            raise CommandError('bad_text', say('core.text.need-words', most=FIX_MAX))
        if self.active_for(self.session if session is None else session):
            raise CommandError('busy', say('core.record.finish-first'))
        return self.edit(session, fix=(utterance, offset, text))

    def settle_doubt(self, utterance, word, other, session=None):
        """The word the two models heard differently: `other` takes the variant, otherwise the word is confirmed."""
        if not whole(utterance) or not whole(word) or not isinstance(other, bool):
            raise CommandError('bad_arguments', say('core.command.wrong-arguments'))
        return self.edit(session, settle=(utterance, word, other))

    def export_text(self, call, kind):
        """The saved text for another program. The window writes the file: the core may be on another computer."""
        if kind not in KINDS:
            raise CommandError('bad_arguments', say('core.command.wrong-arguments'))
        folder = self.call_folder(call)
        with self.lock:
            if self.active and self.session.folder == folder:
                raise CommandError('busy', say('core.record.finish-first'))
        try:
            title = read_info(folder).get('title') or time.strftime('%d.%m.%Y %H:%M', time.strptime(folder.name[:15], '%Y%m%d-%H%M%S'))
            lacks = unread(folder)
            return dict(changed=False, text=export(load_utterances(folder / 'session.json'), kind, title, lacks and missing(lacks)))
        except FileNotFoundError as error:
            raise CommandError('unavailable', say('core.export.not-ready')) from error
        except (*FILE_STORAGE, ValueError, KeyError, TypeError) as error:
            raise CommandError('storage', say('core.record.unreadable-this')) from error

    def undo_speaker(self, session=None):
        return self.edit(session)

    # Session events

    def publish_gaps(self, gaps):
        for code, message in self.gap_notices(gaps):
            self.notice(code, message)

    @staticmethod
    def gap_notices(gaps):
        for track in TRACKS:
            values = gaps.get(track, {})
            if not isinstance(values, dict):
                continue
            parts = []
            for key, label in [('source_s', say('core.gap.no-sound')), ('disk_s', say('core.gap.not-on-disk'))]:
                seconds = values.get(key, 0)
                if isinstance(seconds, (int, float)) and seconds > 0:
                    duration = say('core.gap.seconds', seconds=seconds) if seconds >= 0.1 else say('core.gap.moment')
                    parts += [', ' if parts else ': ', label, ' ', duration]
            if parts:
                yield f'gap_{track}', joined(shown(track), *parts, '.')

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
            self.notice(f'device_{track}', say('core.track.device-lost', track=shown(track), why=why))
        elif kind == 'lost':
            track, why = item
            self.notice(f'device_{track}', why and say('core.track.device-lost-retrying', track=shown(track), why=why))
        elif kind == 'source':
            track, why, retrying = item
            state = say('core.track.connecting') if retrying else say('core.track.never-connected')
            self.notice(f'source_{track}', why and say('core.track.state-because', track=shown(track), state=state, why=why))
        elif kind == 'source_gap':
            track, missing = item
            self.notice(f'gap_live_{track}', say('core.track.no-sound', track=shown(track)) if missing else None)
        elif kind == 'wave_error':
            track, message = item
            self.notice(f'wave_{track}', message)
        elif kind == 'error':
            self.notice('processing', item)
        elif kind == 'text_late':
            self.notice(kind, item, level='info')
        elif kind in ('text_lost', 'save_error', 'journal_error', 'speaker_error', 'metrics_error'):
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
        elif kind == 'second_model':
            self.update(session, second_model=item)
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
        with self.lock:
            self.mic_wanted = None
        self.look_at_microphone(wait=LET_GO_S)  # Longer than that: whoever is switching it lets it go afterwards.
        with self.lock:
            if not getattr(session, 'saved', True):
                if not any(n['code'] == 'save_error' for n in self.state['notices']):
                    self.notice('save_error', say('core.record.not-saved'))
                self.update(session, phase='save_failed', lag_s=0, queue=0, memory=None)
                return
            self.publish_gaps(getattr(session, 'audio_gaps', {}))
            self.update(session, phase='done', speakers_state=session.diar_state, lag_s=0, queue=0, memory=None,
                        written_bytes=sum(session.written.values()))
            if self.session is session and self.file_jobs is not None:
                self.file_jobs.live = False
            if self.session is session and self.media_jobs is not None:
                self.media_jobs.live = False
                self.media_jobs.enqueue(session.folder)
            if self.session is session and self.keeper is not None:
                self.keeper.finish()

    def watch_microphone(self, session):
        """Apart from the pump: a device that does not answer must not hold the end of the call."""
        while self.active_for(session) and self.state['session']['phase'] != 'save_failed':
            self.look_at_microphone()
            time.sleep(METER_S)

    def pump(self, session):
        meter_at = slow_at = 0
        while self.active_for(session) and self.state['session']['phase'] != 'save_failed':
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
                            self.notice('processing', say('core.record.stopped-early'))
                    if stopped:
                        self.finish(session)
            if changed:
                self.publish_speakers(session)
            now = time.perf_counter()
            if now >= meter_at and self.active_for(session):
                meter_at = now + METER_S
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
        phase = self.state['session']['phase']
        if phase in ('loading', 'live'):
            self.mic_check.hear(levels.get('mic', 0), now)
            self.publish_microphone()
        if phase != 'live':
            return
        check = self.mic_check
        spoke = {u['track'] for u in self.utterances.values()}
        for track, hearing in self.hearing.items():
            if track == 'mic' and (check.muted or check.doubt or check.checking):
                hearing.started = now  # Nothing to hear while it is off or may be off.
                self.notice('quiet_mic', None)
                continue
            show = hearing.look(levels[track], track in spoke or bool(self.state['session']['drafts'][track]), now)
            # A track without a source already has its own message.
            broken = any(n['code'] in (f'device_{track}', f'source_{track}') for n in self.state['notices'])
            self.notice(f'quiet_{track}', say(HINT[track]) if show and not broken else None, level='info')

    def stop_work(self):
        """The program is being closed: the recording and the import end now, whatever command is still at work."""
        self.closing.set()
        self.stop()

    def close(self):
        """Stop recording and wait until it is saved. Requests for the minutes are broken off."""
        self.closing.set()
        if self.microphone is not None:
            self.microphone.stop_watch()
        with self.lock:
            self.closed = True
            if self.queue_keeper is not None:
                self.queue_keeper.close()
            for keeper in self.keepers:
                keeper.close()
            for request in self.checking.values():
                request.stop()
        self.tidying.set()
        try:
            if self.media_jobs is not None:
                self.media_jobs.close()
            if self.file_jobs is not None:
                self.file_jobs.close()
            self.stop()
            if self.session is not None and self.session.worker is not None:
                self.session.worker.join()
            if self.pump_thread is not None:
                self.pump_thread.join()
        finally:
            if self.microphone is not None:
                # A headset that does not answer must not hold the program. The note on the disk switches it on at the next start.
                release = threading.Thread(target=self.microphone.release, name='microphone release', daemon=True)
                release.start()
                release.join(RELEASE_S)
        if self.queue_thread is not None:
            self.queue_thread.join(2)
        if self.import_thread is not None:
            self.import_thread.join(5)  # It ends before the next record. What is not whole is swept by the next start.
        for keeper in self.keepers:
            keeper.thread.join(2)  # Looking up an address cannot be broken off, and the thread is a daemon.
            keeper.save()
