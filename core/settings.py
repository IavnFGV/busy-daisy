"""Program settings, the personal file above them, and where calls are saved."""

import json
import os
from pathlib import Path
from uuid import uuid4


def personal_settings():
    return Path(os.environ.get('LOCALAPPDATA', '')) / 'HandySteno' / 'settings.json'


def load_settings(path, personal=None):
    """Program settings. The personal file wins, survives updates and is shared by every copy of the program."""
    settings = json.loads(path.read_text(encoding='utf-8'))
    settings['own_recordings'] = settings['recordings']
    folders = ('models', 'recordings', 'own_recordings', 'encoder', 'parakeet_assets', 'gigaam_vad_assets',
               'gigaam_text_assets', 'model_cache', 'diarization_models')
    base = dict.fromkeys(settings, path.parent)
    if personal and personal.is_file():
        changes = json.loads(personal.read_text(encoding='utf-8-sig'))  # Notepad may add a BOM.
        settings.update(changes)
        base.update(dict.fromkeys(changes, personal.parent))
    for key in folders:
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


class Recordings:
    """The folder for calls. Read again every time: another copy of the program may have changed it."""

    def __init__(self, default, personal):
        self.default = default
        self.personal = personal

    def changes(self):
        try:
            changes = json.loads(self.personal.read_text(encoding='utf-8-sig'))
        except FileNotFoundError:
            return {}
        return changes if isinstance(changes, dict) else {}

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
        changes = self.changes()
        changes.pop(key, None)
        if value is not None:
            changes[key] = value
        self.personal.parent.mkdir(parents=True, exist_ok=True)
        part = self.personal.with_name(f'{self.personal.name}.{uuid4().hex}.part')
        try:
            part.write_text(json.dumps(changes, ensure_ascii=False, indent=2), encoding='utf-8')
            part.replace(self.personal)
        finally:
            part.unlink(missing_ok=True)

    def state(self):
        folder = self.folder
        clouds = [Path(os.environ[name]) for name in ('OneDrive', 'OneDriveConsumer', 'OneDriveCommercial') if os.environ.get(name)]
        return dict(folder=str(folder), default=folder == self.default, sound_days=self.sound_days,
                    speech_model=self.speech_model,
                    cloud=any(folder.is_relative_to(cloud) for cloud in clouds))
