"""Read-only access to Video Descriptor records and projects."""

from datetime import datetime
import json
import math
import os
from pathlib import Path

from file_audio import MediaError, local_attributes
from words import say


VIDEO_EXTENSIONS = {
    '.3g2', '.3gp', '.asf', '.avi', '.divx', '.f4v', '.flv', '.m2ts', '.m4v',
    '.mkv', '.mov', '.mp4', '.mpe', '.mpeg', '.mpg', '.mts', '.ogv', '.rm',
    '.rmvb', '.ts', '.vob', '.webm', '.wmv',
}
NOTES_NAMES = ('notes.user.md', 'editor-default.md', 'notes.md')
TEMP_SUFFIXES = ('.tmp', '.lock')


class _Bad(Exception):
    """A file cannot be read or does not look like the expected format."""


class _Cloud(_Bad):
    """The file is only in the cloud: reading it would download it."""


CLOUD = say('Файл только в облаке', 'The file is only in the cloud')


def _local(path):
    try:
        local_attributes(path)
    except MediaError as error:
        if error.code == 'offline':
            raise _Cloud(f'{CLOUD}: {path.name}') from error
        raise _Bad from error


def _is_number(value):
    return isinstance(value, (int, float)) and not isinstance(value, bool) and math.isfinite(value)


def _read_json(path):
    _local(path)  # Raises for cloud-only files: reading would download them.
    try:
        text = path.read_text(encoding='utf-8-sig')
    except (OSError, UnicodeError) as error:
        raise _Bad from error
    try:
        return json.loads(text)
    except (ValueError, TypeError) as error:
        raise _Bad from error


def _read_text(path):
    _local(path)  # Raises for cloud-only files: reading would download them.
    try:
        return path.read_text(encoding='utf-8-sig')
    except (OSError, UnicodeError) as error:
        raise _Bad from error


def _ignored(name):
    low = name.lower()
    return name.startswith('.') or low.endswith(TEMP_SUFFIXES)


def _resolve_path(workspace, value):
    path = Path(value)
    if not path.is_absolute():
        path = Path(workspace) / path
    return Path(os.path.abspath(str(path)))


def _local_absolute(value):
    text = os.path.expandvars(value.strip())
    if not text or text.startswith(('\\\\', '//')):
        return None
    path = Path(text)
    return path if path.is_absolute() else None


def _parse_time(value):
    if _is_number(value):
        return value
    if isinstance(value, str) and value.strip():
        text = value.strip()
        try:
            return float(text)
        except ValueError:
            pass
        try:
            return datetime.fromisoformat(text.replace('Z', '+00:00')).timestamp()
        except (ValueError, OverflowError, OSError):
            return None
    return None


def find_workspace(local_appdata, config_paths, fallback=None):
    """The folder with Video Descriptor records, or None if it is not there."""
    if isinstance(config_paths, (str, os.PathLike)):
        config_paths = [config_paths]
    chosen = None
    for entry in config_paths or ():
        if not entry:
            continue
        try:
            data = _read_json(Path(entry))
        except _Bad:
            continue
        if not isinstance(data, dict):
            continue
        value = data.get('records_directory')
        if isinstance(value, str) and value.strip():
            chosen = value
    if chosen is not None:
        path = _local_absolute(chosen)
        return path if path is not None and path.is_dir() else None
    if fallback is None and local_appdata:
        fallback = Path(local_appdata) / 'Programs' / 'VideoDescriptor' / 'windows-app' / 'runtime' / 'workspace'
    if fallback is not None and Path(fallback).is_dir():
        return Path(fallback)
    return None


def _load_titles(output):
    path = output / 'lecture-titles.json'
    try:
        if not path.is_file():
            return {}
        data = _read_json(path)
    except (_Bad, OSError):
        return {}
    if not isinstance(data, dict):
        return {}
    return {str(key): value.strip() for key, value in data.items()
            if isinstance(value, str) and value.strip()}


def _load_jobs(output, workspace):
    by_id, by_video = {}, {}
    jobs_dir = output / 'jobs'
    try:
        with os.scandir(jobs_dir) as scan:
            entries = sorted(scan, key=lambda item: item.name)
    except OSError:
        return by_id, by_video
    for entry in entries:
        if _ignored(entry.name):
            continue
        try:
            if not entry.is_dir():
                continue
        except OSError:
            continue
        try:
            job = _read_json(jobs_dir / entry.name / 'job.json')
        except _Bad:
            continue
        if not isinstance(job, dict):
            continue
        job_id = job.get('id')
        if isinstance(job_id, str) and job_id.strip():
            by_id.setdefault(job_id, job)
        by_id.setdefault(entry.name, job)
        video = job.get('video')
        if isinstance(video, str) and video.strip():
            source = _resolve_path(workspace, video)
            by_video.setdefault(os.path.normcase(str(source)), job)
    return by_id, by_video


def _find_job(folder_name, manifest, source, jobs):
    by_id, by_video = jobs
    for key in ('job', 'job_id'):
        value = manifest.get(key)
        if isinstance(value, str) and value in by_id:
            return by_id[value]
    job = by_video.get(os.path.normcase(source))
    if job is not None:
        return job
    if folder_name in by_id:
        return by_id[folder_name]
    if '-' in folder_name:
        tail = folder_name.split('-', 1)[1]
        if tail in by_id:
            return by_id[tail]
    return None


def _title_for(raw_video, source, folder_name, job, titles):
    for key in (raw_video, source):
        value = titles.get(key)
        if value:
            return value
    if job:
        value = job.get('title')
        if isinstance(value, str) and value.strip():
            return value.strip()
    name = Path(source).name
    return name or folder_name


def _created_at(manifest, manifest_path, job):
    values = []
    if job:
        values.append(job.get('created'))
    values.extend((manifest.get('version_created'), manifest.get('created')))
    for value in values:
        parsed = _parse_time(value)
        if parsed is not None:
            return parsed
    try:
        return manifest_path.stat().st_mtime
    except OSError:
        return None


def _has_notes(folder):
    return any((folder / name).is_file() for name in NOTES_NAMES)


def _manifest_record(workspace, folder, folder_name, titles, jobs):
    manifest_path = folder / 'manifest.json'
    try:
        manifest = _read_json(manifest_path)
    except _Cloud:
        raise
    except _Bad as error:
        if not manifest_path.exists():
            raise _Bad(say('Нет файла manifest.json', 'The file manifest.json is missing')) from error
        raise _Bad(say('Не удалось прочитать manifest.json', 'Could not read manifest.json')) from error
    if not isinstance(manifest, dict):
        raise _Bad(say('Файл manifest.json записан неверно', 'The file manifest.json is written wrongly'))
    raw_video = manifest.get('video')
    if not isinstance(raw_video, str) or not raw_video.strip():
        raise _Bad(say('В manifest.json не указан исходный файл', 'manifest.json does not name the original file'))
    source = str(_resolve_path(workspace, raw_video))
    job = _find_job(folder_name, manifest, source, jobs)
    duration = manifest.get('processed_duration')
    if not _is_number(duration):
        duration = None
    version_of = manifest.get('version_of')
    derived = isinstance(version_of, str) and bool(version_of.strip())
    record = {
        'id': folder_name,
        'title': _title_for(raw_video, source, folder_name, job, titles),
        'source': source,
        'duration_s': duration,
        'created': _created_at(manifest, manifest_path, job),
        'has_notes': _has_notes(folder),
        'has_article': (folder / 'article.md').is_file(),
        'kind': 'video' if Path(source).suffix.lower() in VIDEO_EXTENSIONS else 'audio',
    }
    return record, os.path.normcase(source), derived


def _record_order(record):
    created = record.get('created')
    present = _is_number(created)
    return (record.get('error') is not None, not present, -created if present else 0, record['id'])


def list_records(workspace):
    """One main record per source; derived variants are not listed."""
    if not workspace:
        return []
    ws = Path(workspace)
    output = ws / 'output'
    try:
        with os.scandir(output) as scan:
            entries = sorted(scan, key=lambda item: item.name)
    except OSError:
        return []
    titles = _load_titles(output)
    jobs = _load_jobs(output, ws)
    groups = {}
    errors = []
    for entry in entries:
        if entry.name == 'jobs' or _ignored(entry.name):
            continue
        try:
            if not entry.is_dir():
                continue
        except OSError:
            continue
        folder = output / entry.name
        try:
            record, source_key, derived = _manifest_record(ws, folder, entry.name, titles, jobs)
        except _Bad as bad:
            message = str(bad) or say('Не удалось прочитать запись', 'Could not read the recording')
            errors.append({
                'id': entry.name,
                'title': None,
                'source': None,
                'duration_s': None,
                'created': None,
                'has_notes': False,
                'has_article': False,
                'kind': None,
                'error': message,
            })
            continue
        if derived:
            continue
        groups.setdefault(source_key, []).append(record)
    records = []
    for candidates in groups.values():
        records.append(max(candidates, key=lambda item: (_sort_created(item.get('created')), item['id'])))
    records.extend(errors)
    records.sort(key=_record_order)
    return records


def _sort_created(created):
    return created if _is_number(created) else float('-inf')


def _safe_id(value):
    return (isinstance(value, str) and bool(value) and value not in ('.', '..', 'jobs')
            and not any(char in value for char in '/\\:\0'))


def _normalise_segments(raw, default_speaker):
    segments = []
    for item in raw:
        if not isinstance(item, dict):
            raise _Bad
        start, end = item.get('start'), item.get('end')
        if start is not None and not _is_number(start):
            raise _Bad
        if end == -1:
            end = None
        elif end is not None and not _is_number(end):
            raise _Bad
        text = item.get('text', '')
        if not isinstance(text, str):
            raise _Bad
        speaker = item.get('speaker', default_speaker)
        if speaker is None:
            speaker = default_speaker
        segments.append({'start': start, 'end': end, 'text': text, 'speaker': speaker})
    return segments


def _first_text(folder, names):
    for name in names:
        path = folder / name
        try:
            if not path.is_file():
                continue
        except OSError:
            continue
        try:
            return _read_text(path), None
        except _Cloud as cloud:
            return None, str(cloud)
        except _Bad:
            return None, say(f'Не удалось прочитать {name}', f'Could not read {name}')
    return None, None


def read_record(workspace, record_id):
    """Transcript after edits, speakers, notes and article of one variant."""
    result = {
        'id': record_id if isinstance(record_id, str) else None,
        'segments': [],
        'speaker_names': {},
        'hidden_speakers': [],
        'notes': None,
        'article': None,
    }
    if not workspace or not _safe_id(record_id):
        result['error'] = say('Запись не найдена', 'The recording was not found')
        return result
    folder = Path(workspace) / 'output' / record_id
    try:
        if not folder.is_dir():
            result['error'] = say('Запись не найдена', 'The recording was not found')
            return result
    except OSError:
        result['error'] = say('Запись не найдена', 'The recording was not found')
        return result
    errors = []
    speech_path = folder / 'speech.json'
    transcript_path = folder / 'transcript.json'
    segments, speaker_names, hidden = [], {}, []
    default_speaker = None
    if speech_path.is_file():
        try:
            data = _read_json(speech_path)
            if not isinstance(data, dict) or not isinstance(data.get('segments'), list):
                raise _Bad
            segments = _normalise_segments(data['segments'], None)
            names = data.get('speaker_names')
            if names is not None and not isinstance(names, dict):
                raise _Bad
            if isinstance(names, dict):
                speaker_names = dict(names)
            hidden_value = data.get('hidden_speakers', [])
            if not isinstance(hidden_value, list):
                raise _Bad
            hidden = list(hidden_value)
        except _Cloud as cloud:
            errors.append(str(cloud))
            segments, speaker_names, hidden = [], {}, []
        except _Bad:
            errors.append(say('Не удалось прочитать speech.json', 'Could not read speech.json'))
            segments, speaker_names, hidden = [], {}, []
    elif transcript_path.is_file():
        default_speaker = 'unknown'
        try:
            data = _read_json(transcript_path)
            if not isinstance(data, list):
                raise _Bad
            segments = _normalise_segments(data, 'unknown')
        except _Cloud as cloud:
            errors.append(str(cloud))
            segments = []
        except _Bad:
            errors.append(say('Не удалось прочитать transcript.json', 'Could not read transcript.json'))
            segments = []
    edits_path = folder / 'transcript-edits.json'
    if edits_path.is_file():
        try:
            edits = _read_json(edits_path)
            if not isinstance(edits, dict) or not isinstance(edits.get('segments'), list):
                raise _Bad
            edited = _normalise_segments(edits['segments'], default_speaker)
            if 'hidden_speakers' in edits:
                if not isinstance(edits['hidden_speakers'], list):
                    raise _Bad
                hidden = list(edits['hidden_speakers'])
            names = edits.get('speaker_names')
            if isinstance(names, dict):
                speaker_names.update(names)
            segments = edited
        except _Cloud as cloud:
            errors.append(str(cloud))
        except _Bad:
            errors.append(say('Не удалось прочитать transcript-edits.json', 'Could not read transcript-edits.json'))
    notes, note_error = _first_text(folder, NOTES_NAMES)
    if note_error:
        errors.append(note_error)
    article, article_error = _first_text(folder, ('article.md',))
    if article_error:
        errors.append(article_error)
    result.update(segments=segments, speaker_names=speaker_names, hidden_speakers=hidden,
                  notes=notes, article=article)
    if errors:
        result['error'] = ' '.join(errors)
    return result


def list_projects(workspace):
    """Projects with their parts in order; unknown parts become None."""
    if not workspace:
        return []
    ws = Path(workspace)
    path = ws / 'output' / 'projects.json'
    try:
        if not path.is_file():
            return []
        data = _read_json(path)
    except (_Bad, OSError):
        return [{'id': None, 'title': None, 'parts': [], 'error': say('Не удалось прочитать projects.json', 'Could not read projects.json')}]
    if not isinstance(data, dict) or not isinstance(data.get('projects'), list):
        return [{'id': None, 'title': None, 'parts': [], 'error': say('Файл projects.json записан неверно', 'The file projects.json is written wrongly')}]
    source_to_id = {}
    for record in list_records(ws):
        if not record.get('error') and record.get('source'):
            source_to_id[os.path.normcase(record['source'])] = record['id']
    projects = []
    for item in data['projects']:
        if not isinstance(item, dict):
            projects.append({'id': None, 'title': None, 'parts': [], 'error': say('Проект записан неверно', 'The project is written wrongly')})
            continue
        parts = []
        raw_parts = item.get('parts')
        if not isinstance(raw_parts, list):
            projects.append({'id': item.get('id'), 'title': item.get('title'), 'parts': [],
                             'error': say('В проекте не указаны части', 'The project names no parts')})
            continue
        for part in raw_parts:
            video = part.get('video') if isinstance(part, dict) else part if isinstance(part, str) else None
            record_id = None
            if isinstance(video, str) and video.strip():
                source = str(_resolve_path(ws, video))
                record_id = source_to_id.get(os.path.normcase(source))
            parts.append(record_id)
        projects.append({'id': item.get('id'), 'title': item.get('title'), 'parts': parts})
    return projects
