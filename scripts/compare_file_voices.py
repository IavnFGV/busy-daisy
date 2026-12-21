"""Сравнение порядка проходов на одном файле. Вывод: секунды, пик памяти, различия голосов.

python -B scripts/compare_file_voices.py FILE --settings SETTINGS
"""

import argparse
from itertools import zip_longest
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import time

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / 'core'))


def measure(path, settings_path, folder, second_pass):
    import psutil
    from file_audio import identify
    from file_transcription import create_import, imported, transcribe
    from session import load_utterances
    from settings import load_settings

    settings = load_settings(settings_path)
    if not settings.get('diarization_models'):
        raise RuntimeError('diarization_models')
    folder.mkdir()
    settings['model_cache'] = folder / 'cache'
    create_import(folder, identify(str(path)))
    start = time.monotonic()
    if transcribe(folder, settings, second_pass=second_pass) or imported(folder)['error']:
        raise RuntimeError('processing')
    elapsed = time.monotonic() - start
    peak = psutil.Process().memory_info().peak_wset
    rows = load_utterances(folder / 'session.json')
    (folder / 'numbers.json').write_text(json.dumps([elapsed, peak, [row['speaker_id'] for row in rows]]))


def main():
    sys.stdout.reconfigure(encoding='utf-8')
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('file', type=Path)
    parser.add_argument('--settings', type=Path, default=ROOT / 'settings.json')
    parser.add_argument('--child', type=Path, help=argparse.SUPPRESS)
    parser.add_argument('--second-pass', action='store_true', help=argparse.SUPPRESS)
    args = parser.parse_args()
    if args.child:
        measure(args.file.resolve(), args.settings.resolve(), args.child, args.second_pass)
        return
    with tempfile.TemporaryDirectory() as temp:
        results = []
        for name in ('second', 'following'):
            folder = Path(temp) / name
            command = [sys.executable, '-B', __file__, str(args.file), '--settings', str(args.settings), '--child', str(folder)]
            if name == 'second':
                command.append('--second-pass')
            if subprocess.run(command, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL).returncode:
                return 1
            results.append(json.loads((folder / 'numbers.json').read_text()))
        old, new = results
        missing = object()
        def by_appearance(speakers):  # Only who is the same person matters, not the numbers.
            known = {None: None}
            return [known.setdefault(speaker, len(known)) for speaker in speakers]

        old[2], new[2] = by_appearance(old[2]), by_appearance(new[2])
        differences = sum(a != b for a, b in zip_longest(old[2], new[2], fillvalue=missing))
        print(json.dumps(dict(second_pass_seconds=round(old[0], 3), second_pass_peak_bytes=old[1],
                              following_seconds=round(new[0], 3), following_peak_bytes=new[1],
                              different_speakers=differences)))
    return 0


if __name__ == '__main__':
    sys.exit(main())
