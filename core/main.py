"""Entry point: the core for the overlay, and a real-time simulation from WAV files."""

import argparse
from contextlib import ExitStack
from pathlib import Path
from queue import Empty
import sys
from tempfile import TemporaryDirectory
import time

import numpy as np

from audio import LABEL, TRACKS, WaveInput, wasapi_devices
from recognition import GigaVAD, load_recognizer
from recorder import Recorder
from segment import RATE
from session import Session
from settings import Recordings, load_settings, personal_settings


def simulate(settings, paths, reference=None):
    with ExitStack() as stack:
        sources = {}
        for track, path in zip(TRACKS, paths):
            source = WaveInput(path)
            stack.callback(source.close)
            sources[track] = source
        vad = GigaVAD(settings['gigaam_vad_assets'], settings['vad_threads'])
        model = load_recognizer(settings)
        warm = np.zeros(RATE, dtype=np.int16)
        vad.probabilities(warm)
        model.decode(warm, 0)
        length = max(source.duration for source in sources.values())
        print(f'Симуляция: {length / RATE:.3f} с, 2 дорожки', flush=True)
        session = Session(settings, {track: lambda clock, s=source: s for track, source in sources.items()},
                          duration=length, models=(vad, model), reference=reference)
        report_at = 60
        try:
            while session.worker.is_alive():
                try:
                    while True:
                        session.events.get_nowait()
                except Empty:
                    pass
                elapsed = time.perf_counter() - session.clock.started
                if elapsed >= report_at:
                    queue_age, pending, lag = session.status()
                    print(f'{min(elapsed, length / RATE):.0f} c | ASR {queue_age:.2f} c | очередь {pending} | VAD {lag:.2f} c',
                          flush=True)
                    report_at += 60
                session.worker.join(0.10)
        except KeyboardInterrupt:
            session.stop()
            session.worker.join()
        metrics = session.folder / 'metrics.json'
        print(f'Сессия: {session.folder}', flush=True)
        if not metrics.exists():
            return 1
        print(metrics.read_text(encoding='utf-8'), flush=True)
        return int(session.errors > 0 or session.diar_errors > 0
                   or any(item.get('write_error') for item in session.stats.values()))


def run_core(settings, demo=False, reload=None, real_minutes=False, mic_trouble=None, demo_errors=False):
    """Serve the overlay: audio and models stay here, the design lives in another process."""
    from channel import Output, private_stdin, private_stdout, serve
    from headset import Headsets
    from keys import Keys
    from microphone import Microphone
    from minutes_models import Connections
    from service import CallService
    from vd_import import default_workspace

    commands = private_stdin()
    output = Output(private_stdout())
    with ExitStack() as stack:
        if demo:
            from archive import erase
            from demo import DEVICES, DemoConnections, DemoHeadset, DemoSession, demo_microphone, invent_vd, demo_work
            folder = Path(stack.enter_context(TemporaryDirectory(prefix='handy-steno-demo-')))
            recordings = Recordings(folder / 'recordings', folder / 'settings.json')
            if real_minutes:
                connections = Connections(Keys(personal_settings().with_name('keys.json')))
                connections.step_s = 10  # The invented call is short.
            else:
                connections = DemoConnections(keys=Keys(folder / 'keys.json'))
                connections.keys.set('gemini', 'invented-key', remember=False)
            headset = DemoHeadset(mic_trouble) if mic_trouble else None
            microphone = demo_microphone(folder, headset)

            def publish(message):
                if headset is not None:
                    headset.show(message)
                output(message)

            def muted():
                return headset.off if headset is not None else microphone.read(DEVICES['mic'][0]['name'])
            trash = folder / 'trash'
            trash.mkdir()

            def demo_remove(path):
                if path.is_dir():
                    path.rename(trash / path.name)
                else:
                    erase(path)

            def demo_restore(path, _):
                (trash / path.name).rename(path)

            service = CallService(lambda _: DemoSession(recordings.folder, muted=muted, talking=headset is not None, errors=demo_errors),
                                  lambda: DEVICES, publish, recordings=recordings, connections=connections,
                                  microphone=microphone, remove=demo_remove, restore=demo_restore, vd_workspace=invent_vd(folder / 'vd'))
            import threading
            demo_stop = threading.Event()
            def demo_work_loop():
                # Invented IDs: their pictures live apart so the demo list stays clean. Repeats for watching animations.
                while not demo_stop.is_set():
                    demo_work(service.work, folder / 'work-demo', demo_stop)
                    demo_stop.wait(5)
            demo_thread = threading.Thread(target=demo_work_loop, daemon=True)
            demo_thread.start()
        else:
            recordings = Recordings(settings['own_recordings'], personal_settings())

            def open_session(devices):
                # Read again: the models may have been prepared since the start.
                current = reload() if reload else settings
                return Session({**current, 'recordings': recordings.folder}, {},
                               recorder=lambda *args: Recorder(devices, *args).run())
            service = CallService(open_session, wasapi_devices, output, recordings=recordings,
                                  connections=Connections(Keys(personal_settings().with_name('keys.json'))),
                                  microphone=Microphone(personal_settings().parent, watch=Headsets),
                                  file_settings=reload or (lambda: settings), vd_workspace=default_workspace())
        try:
            serve(service, output, commands)
        finally:
            if demo:
                demo_stop.set()
                demo_thread.join()
            output.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--settings', type=Path, default=Path(__file__).resolve().parent.parent / 'settings.json')
    parser.add_argument('--no-diarization', action='store_true')
    parser.add_argument('--diarization-reference', type=Path)
    modes = parser.add_mutually_exclusive_group(required=True)
    modes.add_argument('--simulate', nargs=2, metavar=('MIC_WAV', 'SYSTEM_WAV'), type=Path)
    modes.add_argument('--list-devices', action='store_true')
    modes.add_argument('--core', action='store_true', help='ядро для оверлея: команды и события через stdin/stdout')
    parser.add_argument('--demo', action='store_true', help='с --core: выдуманный звонок без звука и моделей')
    parser.add_argument('--demo-errors', action='store_true', help='с --demo: потеря устройства, замолчавшая модель и ошибка сохранения')
    parser.add_argument('--real-minutes', action='store_true',
                        help='с --demo: разговор выдуманный, а протокол ведёт настоящая модель. Текст уходит в сеть')
    parser.add_argument('--mic-trouble', choices=('field', 'presses', 'nothing'),
                        help='с --demo: гарнитура, с которой расходится значок микрофона, и что от неё видно при нажатии')
    args = parser.parse_args()
    if args.list_devices:
        for track, devices in wasapi_devices().items():
            for device in devices:
                print(f"{LABEL[track]}: {device['index']} {device['name']}")
        return 0

    def load():
        settings = load_settings(args.settings.resolve(), personal_settings())
        if args.no_diarization:
            settings['diarization_models'] = None
        return settings
    settings = load()
    if args.simulate:
        return simulate(settings, args.simulate, args.diarization_reference)
    run_core(settings, args.demo, load, args.real_minutes, args.mic_trouble, args.demo_errors)
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
