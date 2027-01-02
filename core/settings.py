"""Program settings, the personal file above them, and where calls are saved."""

from contextlib import suppress
import json
import logging
import os
from pathlib import Path
from uuid import uuid4


log = logging.getLogger(__name__)
FOLDERS = ('models', 'recordings', 'own_recordings', 'encoder', 'parakeet_assets', 'gigaam_vad_assets',
           'gigaam_text_assets', 'model_cache', 'diarization_models')


def personal_settings():
    return Path(os.environ.get('LOCALAPPDATA', '')) / 'HandySteno' / 'settings.json'


def read_personal(path):
    """What a person has chosen, and the error when the file is damaged. Then nothing of it is used and it is left as it is."""
    try:
        changes = json.loads(path.read_bytes().decode('utf-8-sig'))  # Notepad may add a BOM.
        if not isinstance(changes, dict):
            raise TypeError('not an object')
        for key in FOLDERS:
            value = changes.get(key)
            if value is not None and (not isinstance(value, str) or '\0' in value):
                raise TypeError('not a folder')
    except FileNotFoundError:
        return {}, None
    except (OSError, ValueError, TypeError, RecursionError) as error:
        return {}, error
    return changes, None


def load_settings(path, personal=None):
    """Program settings. The personal file wins, survives updates and is shared by every copy of the program."""
    settings = json.loads(path.read_text(encoding='utf-8'))
    settings['own_recordings'] = settings['recordings']
    base = dict.fromkeys(settings, path.parent)
    if personal:
        changes, error = read_personal(personal)
        if error is not None:  # Only the kind: the message may hold a piece of the file.
            log.warning('Personal settings cannot be read, the usual ones are used: %s', type(error).__name__)
        settings.update(changes)
        base.update(dict.fromkeys(changes, personal.parent))
    for key in FOLDERS:
        if settings.get(key):
            settings[key] = (base[key] / os.path.expandvars(settings[key])).resolve()
    models = settings['models']
    for key, place in (('encoder', 'parakeet/encoder-int8.xml'), ('parakeet_assets', 'parakeet'),
                       ('gigaam_vad_assets', 'gigaam'), ('gigaam_text_assets', 'gigaam-text'),
                       ('model_cache', 'cache'), ('diarization_models', 'speakers')):
        settings.setdefault(key, models / place)
    # The model that tells the speakers apart is prepared only on request.
    if settings['diarization_models'] and not (settings['diarization_models'] / 'community1.json').exists():
        settings['diarization_models'] = None
    # GigaAM writes unless a person has chosen other languages. Without its files Parakeet works alone.
    if settings.get('speech_model') == 'parakeet' or not (settings['gigaam_text_assets'] / 'ready').exists():
        settings['speech_model'] = 'parakeet'
    else:
        settings['speech_model'] = 'gigaam'
    # It checks the words of the first one and knows the languages that one does not.
    settings['second_model'] = 'parakeet' if settings['speech_model'] == 'gigaam' else None
    return settings


DAMAGED = 'damaged_settings'  # In the new file, while the person has not answered about the damaged one.


def discard(path, made):
    """Only the file made here, not another one under its name."""
    with suppress(OSError):
        if os.path.samestat(os.lstat(path), made):
            path.unlink()


def keep(path, data):
    """A new file, on the disk for certain: otherwise a power cut may leave zeros. Returns what was made, for `discard`."""
    file = path.open('xb')  # Never into something that is there already.
    made = os.fstat(file.fileno())
    try:
        with file:
            file.write(data)
            file.flush()
            os.fsync(file.fileno())
    except BaseException:
        discard(path, made)
        raise
    return made


class Recordings:
    """The folder for calls. Read again every time: another copy of the program may have changed it."""

    def __init__(self, default, personal):
        self.default = default
        self.personal = personal

    def changes(self):
        return read_personal(self.personal)[0]

    @property
    def damaged(self):
        """The choices of a person are lost, so the folder may be another one. True until the person has answered."""
        changes, error = read_personal(self.personal)
        return error is not None or changes.get(DAMAGED) is True

    def accept_damage(self):
        self.save(DAMAGED, None)

    @property
    def folder(self):
        chosen = self.changes().get('recordings')
        return (self.personal.parent / chosen).resolve() if chosen else self.default

    @property
    def sound_days(self):
        """None keeps the sound forever. So does anything unclear in the file: nothing is deleted by mistake."""
        days = self.changes().get('keep_sound_days')
        return days if type(days) is int and days > 0 else None

    @property
    def speech_model(self):
        return 'parakeet' if self.changes().get('speech_model') == 'parakeet' else 'gigaam'

    def choose_model(self, name):
        self.save('speech_model', None if name == 'gigaam' else name)

    def choose(self, folder):
        """None returns to the folder next to the program. Recordings made before stay where they are."""
        if folder is not None:
            folder.mkdir(parents=True, exist_ok=True)
            probe = folder / f'.handy-steno-{uuid4().hex}'
            probe.touch()
            probe.unlink()
        self.save('recordings', None if folder is None else str(folder))

    def keep_sound(self, days):
        self.save('keep_sound_days', days)

    def save(self, key, value):
        changes, error = read_personal(self.personal)
        if isinstance(error, OSError):  # Perhaps it is whole and only busy.
            raise error
        if error is not None:
            keep(self.personal.with_name(f'{self.personal.stem}-damaged-{uuid4().hex}.json'), self.personal.read_bytes())
            changes = {DAMAGED: True}
        changes.pop(key, None)
        if key == 'recordings':
            changes.pop(DAMAGED, None)
        if value is not None:
            changes[key] = value
        self.personal.parent.mkdir(parents=True, exist_ok=True)
        part = self.personal.with_name(f'{self.personal.name}.{uuid4().hex}.part')
        made = keep(part, json.dumps(changes, ensure_ascii=False, indent=2).encode())
        try:
            part.replace(self.personal)
        except BaseException:
            discard(part, made)
            raise

    def state(self):
        folder = self.folder
        clouds = [Path(os.environ[name]) for name in ('OneDrive', 'OneDriveConsumer', 'OneDriveCommercial') if os.environ.get(name)]
        return dict(folder=str(folder), default=folder == self.default, sound_days=self.sound_days,
                    speech_model=self.speech_model, **(dict(damaged=True) if self.damaged else {}),
                    cloud=any(folder.is_relative_to(cloud) for cloud in clouds))
