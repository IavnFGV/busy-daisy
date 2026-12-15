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
    if personal and personal.is_file():
        changes = json.loads(personal.read_text(encoding='utf-8-sig'))  # Notepad may add a BOM.
        for key in ('encoder', 'parakeet_assets', 'gigaam_vad_assets', 'recordings', 'model_cache', 'diarization_models'):
            if changes.get(key):
                changes[key] = str(personal.parent / changes[key])
        settings.update(changes)
    for key in ('encoder', 'parakeet_assets', 'gigaam_vad_assets', 'recordings', 'own_recordings'):
        settings[key] = (path.parent / settings[key]).resolve()
    if settings.get('model_cache'):
        settings['model_cache'] = (path.parent / settings['model_cache']).resolve()
    if settings.get('diarization_models'):
        folder = (path.parent / settings['diarization_models']).resolve()
        # Prepared only on request: setup.cmd --speakers.
        settings['diarization_models'] = folder if (folder / 'community1.json').exists() else None
        options = settings.get('diarization_options', {})
        settings['diarization_options'] = {key: value for key, value in options.items()
                                           if key not in ('match', 'new', 'margin', 'new_s')}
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

    def choose(self, folder):
        """None returns to the folder next to the program. Recordings made before stay where they are."""
        changes = self.changes()
        changes.pop('recordings', None)
        if folder is not None:
            folder.mkdir(parents=True, exist_ok=True)
            probe = folder / f'.handy-steno-{uuid4().hex}'
            probe.touch()
            probe.unlink()
            changes['recordings'] = str(folder)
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
        return dict(folder=str(folder), default=folder == self.default,
                    cloud=any(folder.is_relative_to(cloud) for cloud in clouds))
