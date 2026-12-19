"""User metadata independent of transcription checkpoints."""

import json
import math
from pathlib import Path

from file_audio import VIDEO, local_attributes
from file_transcription import imported


INFO = 'recording.json'


def read_info(folder, from_file=None):
    data = imported(folder) if from_file is not False else None
    source = Path(data['source']['path']) if data else None
    # Imports made before the kind was stored fall back to the extension.
    kind = ('video' if source.suffix.lower() in VIDEO else 'audio') if source else 'audio' if from_file else 'call'
    result = dict(title=source.stem if source else None, kind=kind, marked=False)
    path = folder / INFO
    local_attributes(path)
    try:
        saved = json.loads(path.read_text(encoding='utf-8'))
    except FileNotFoundError:
        return result
    if isinstance(saved.get('title'), str):
        result['title'] = saved['title']
    if saved.get('kind') in ('call', 'video', 'audio'):
        result['kind'] = saved['kind']
    result['marked'] = saved.get('marked') is True
    if isinstance(saved.get('audio_gaps'), dict):
        result['audio_gaps'] = {track: gaps for track, gaps in saved['audio_gaps'].items() if isinstance(gaps, dict)}
    duration = saved.get('length_s')
    if isinstance(duration, (int, float)) and not isinstance(duration, bool) and math.isfinite(duration) and duration >= 0:
        result['length_s'] = duration
    return result


def write_info(folder, data):
    part = folder / (INFO + '.part')
    part.write_text(json.dumps(data, ensure_ascii=False), encoding='utf-8')
    part.replace(folder / INFO)
