"""Cached presentation data, calculated without recognition models."""

from collections import Counter
from contextlib import ExitStack
import json
from itertools import zip_longest
import math
from pathlib import Path
import sys
import time

import numpy as np

from file_audio import CONTAINERS, hold_source, local_attributes, open_sound
from recognition_status import is_unheard
from segment import RATE


MEDIA = 'media.json'
POINTS = 1000


def read_media(folder, *, summary=False):
    empty = dict(parts=[], frames=[])
    if not summary:
        empty['loudness'] = []
    try:
        local_attributes(folder / MEDIA, strict=True)
        data = json.loads((folder / MEDIA).read_text(encoding='utf-8'))
        if not isinstance(data, dict) or data.get('version') != 1 or any(not isinstance(data.get(key), list) for key in empty):
            return empty
        return {key: data[key] for key in empty}
    except (OSError, ValueError, KeyError, TypeError):
        return empty


def write_media(folder, data):
    part = folder / (MEDIA + '.part')
    part.write_text(json.dumps(dict(version=1, **data), ensure_ascii=False), encoding='utf-8')
    part.replace(folder / MEDIA)


def speaker_parts(rows, duration):
    if not math.isfinite(duration) or duration <= 0:
        return []
    events = {}
    for row in rows:
        if is_unheard(row):
            continue
        start = max(0, row['start'])
        end = min(duration, row['end'] if row['end'] is not None else row.get('speech_end', row['start']))
        if not math.isfinite(start + end) or end <= start:
            continue
        speaker = 0 if row['track'] == 'mic' else row['speaker_id']
        events.setdefault(start, []).append((speaker, 1))
        events.setdefault(end, []).append((speaker, -1))
    active, parts, previous = Counter(), [], 0

    def append(speaker, width):
        if width <= 0:
            return
        if parts and parts[-1][0] == speaker:
            parts[-1][1] += width
        else:
            parts.append([speaker, width])

    for at in sorted({0, duration, *events}):
        people = [key for key, count in active.items() if count > 0]
        append(people[0] if len(people) == 1 else None, (at - previous) / duration)
        for speaker, change in events.get(at, []):
            active[speaker] += change
        previous = at
    while len(parts) > 1:
        index = next((i for i, (_, width) in enumerate(parts) if width < .01), None)
        if index is None:
            break
        target = index - 1 if index and (index == len(parts) - 1 or parts[index - 1][1] >= parts[index + 1][1]) else index + 1
        parts[target][1] += parts[index][1]
        del parts[index]
        merged = []
        for speaker, width in parts:
            if merged and merged[-1][0] == speaker:
                merged[-1][1] += width
            else:
                merged.append([speaker, width])
        parts = merged
    return parts


def refresh_parts(folder, rows, duration):
    data = read_media(folder)
    data['parts'] = speaker_parts(rows, duration)
    write_media(folder, data)
    return data


def envelope(paths, duration, progress=None):
    peaks = np.zeros(POINTS, dtype=np.float32)
    if duration <= 0 or not paths:
        if progress:
            progress([], 1)
        return []
    total = duration * RATE
    offsets = [0] * len(paths)
    last = time.monotonic()

    def values():
        return [round(float(value), 5) for value in np.minimum(peaks, 1)]

    with ExitStack() as stack:
        tracks = [stack.enter_context(open_sound(path))[1] for path in paths]
        for blocks in zip_longest(*tracks):
            for i, block in enumerate(blocks):
                if block is None:
                    offsets[i] = max(offsets[i], total)
                    continue
                bins = np.minimum(POINTS - 1, ((np.arange(len(block)) + offsets[i]) * POINTS / total).astype(np.int64))
                np.maximum.at(peaks, bins, np.abs(block.astype(np.float32)) / 32768)
                offsets[i] += len(block)
            if progress and time.monotonic() - last >= .25:
                # Only completed bins shared by all tracks are published.
                count = min(POINTS - 1, int(min(offsets) * POINTS / total))
                progress(values()[:count] + [0.0] * (POINTS - count), count / POINTS)
                last = time.monotonic()
    result = values()
    if progress:
        progress(result, 1)
    return result


def video_frames(folder, path, duration, progress=None):
    import av

    targets = sorted({round(duration * .1, 6), *np.linspace(0, max(0, duration - .001), min(59, max(1, math.ceil(duration / 10)))).tolist()})
    result = []
    with av.open(str(path), options={'protocol_whitelist': 'file', 'format_whitelist': CONTAINERS}) as container:
        if not container.streams.video:
            return []
        stream = container.streams.video[0]
        origin = (container.start_time or 0) / 1_000_000
        cover = round(duration * .1, 6)
        for index, target in sorted(enumerate(targets), key=lambda pair: pair[1] != cover):
            container.seek(round((origin + target) / float(stream.time_base)), stream=stream, backward=True)
            chosen = None
            for frame in container.decode(stream):
                chosen = frame
                if frame.time is None or frame.time - origin >= target:
                    break
            if chosen is None:
                continue
            width = min(320, chosen.width)
            height = max(2, round(chosen.height * width / chosen.width / 2) * 2)
            at_s = max(0, float(chosen.time if chosen.time is not None else origin) - origin)
            image = chosen.reformat(width=width, height=height, format='yuvj420p')
            encoder = av.CodecContext.create('mjpeg', 'w')
            encoder.width, encoder.height, encoder.pix_fmt = width, height, 'yuvj420p'
            encoder.time_base = stream.time_base
            image.pts = 0
            name = f'frame-{index:02d}.jpg'
            content = b''.join(bytes(packet) for packet in [*encoder.encode(image), *encoder.encode(None)])
            part = folder / (name + '.part')
            part.write_bytes(content)
            part.replace(folder / name)
            frame = dict(file=name, at_s=at_s, cover=target == cover)
            result.append(frame)
            if progress:
                progress(frame)
    return sorted(result, key=lambda frame: frame['file'])


def build_media(folder, progress=None, work=None, *, before_transcription=False):
    from archive import PastSession, files, is_away
    from file_transcription import imported
    from recording_info import read_info
    from session import recording_lock

    with ExitStack() as guard:
        free = guard.enter_context(recording_lock(folder))
        if not free:
            return 2
        if any(is_away(info) for info in files(folder).values()):
            return 3
        file = imported(folder)
        unfinished = file is not None and file['stage'] != 'done'
        if unfinished and not before_transcription:
            return 0
        data = read_media(folder)
        if unfinished:
            rows, duration = [], 0
            # The source is read-only; transcription must be able to lock its checkpoint.
            guard.close()
        else:
            session = PastSession(folder)
            rows = [part for _, parts in session.rows() for part in parts]
            duration = session.clock.target()[0] / RATE
            data['parts'] = speaker_parts(rows, duration)
            if not file or not data['loudness']:
                write_media(folder, data)
        with ExitStack() as stack:
            if file:
                source = file['source']
                stack.enter_context(hold_source(source))
                paths = [Path(source['path'])]
                if unfinished:
                    with open_sound(paths[0]) as (duration, _):
                        pass
            else:
                paths = [folder / name for name in ('mic.wav', 'system.wav') if (folder / name).exists()]
                for path in paths:
                    local_attributes(path, strict=True)
            if not paths and work:
                return 4
            sent = 0

            def loudness(values, ready):
                nonlocal sent
                if progress:
                    progress(values, ready)
                count = round(len(values) * ready)
                if work and count > sent:
                    work('loudness', at_s=duration * ready, duration_s=duration,
                         loudness={'from': sent, 'values': values[sent:count]})
                sent = count

            if not file or not data['loudness']:
                data['loudness'] = envelope(paths, duration, loudness)
            if not unfinished and read_info(folder)['kind'] == 'video' and paths:
                data['frames'] = video_frames(folder, paths[0], duration, lambda frame: work(
                    'frames', at_s=frame['at_s'], duration_s=duration, frames=[frame]) if work else None)
            write_media(folder, data)
    return 0


if __name__ == '__main__':
    request = json.loads(sys.stdin.readline())
    try:
        code = build_media(Path(request['folder']), work=lambda job, **pieces: print(
            json.dumps(dict(work=dict(job=job, **pieces))), flush=True), before_transcription=True)
    except Exception as error:
        code = {'offline': 3, 'missing': 4}.get(getattr(error, 'code', None), 1)
        if isinstance(error, FileNotFoundError):
            code = 4
    sys.exit(code)
