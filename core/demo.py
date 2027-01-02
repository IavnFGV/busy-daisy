"""An invented call for working on the interface: no microphone, models or saved recordings."""

import re
import time
from types import SimpleNamespace
import wave

import numpy as np

from diarization import Span, default_speaker
from headset import Headsets
from microphone import Microphone
from minutes_keeper import STEP, STORY
from minutes_models import CHECK, Connections, Stopped
from segment import RATE
from session import Session
from words import say


DEVICES = {'mic': [dict(index=1, name='Учебный микрофон')], 'system': [dict(index=2, name='Учебный динамик')]}
LINES = (
    (1, 'Давайте начнём с выставки. Стенд привезут в среду или в четверг?'),
    (2, 'В четверг утром. Я вчера звонил перевозчику, он подтвердил.'),
    (0, 'Хорошо, тогда монтаж ставим на четверг, на два часа.'),
    (1, 'А кто встречает машину? Мне в это время забирать каталоги.'),
    (None, 'Угу.'),
    (3, 'Могу я, только пришлите номер водителя.'),
    (2, 'Пришлю после звонка. И ещё: хватит ли нам розеток у стены?'),
    (0, 'Не знаю, надо спросить у площадки.'),
    (1, 'Я напишу им сегодня. Заодно спрошу про свет.'),
    (3, 'И про интернет, пожалуйста: в прошлый раз его не было полдня.'),
    (2, 'Тогда каталоги печатаем двести штук, как в том году?'),
)

# What the second invented model heard in some lines instead of a word.
HEARD = {0: ('Стенд', 'Тент'), 3: ('каталоги.', 'аналоги.'), 6: ('розеток', 'резеток'), 10: ('двести', 'триста')}

# What an invented model finds in each line.
FOUND = {
    0: [dict(do='add', kind='topic', text='Подготовка стенда к выставке', turn=0),
        dict(do='add', kind='question', text='В какой день привезут стенд?', turn=0)],
    1: [dict(do='answer', id='Q1', text='В четверг утром, перевозчик подтвердил', turn=1)],
    2: [dict(do='add', kind='decision', text='Монтаж в четверг в два часа', turn=2)],
    5: [dict(do='add', kind='action', text='Встретить машину со стендом', turn=5, owner='S3', due='четверг')],
    6: [dict(do='add', kind='action', text='Прислать номер водителя', turn=6, owner='S2', due='после звонка'),
        dict(do='add', kind='question', text='Хватит ли розеток у стены?', turn=6)],
    8: [dict(do='add', kind='action', text='Написать площадке про розетки, свет и интернет', turn=8, owner='S1', due='сегодня')],
    10: [dict(do='add', kind='question', text='Печатаем двести каталогов, как в прошлом году?', turn=10)],
}
POINTS = (dict(turn=9, text='В прошлый раз интернета не было полдня'),)
SUMMARY = 'Договорились о дне монтажа и о том, кто встречает машину. Про розетки, свет и интернет спросят у площадки.'


class DemoModel:
    """Answers without any network. The final pass merges what the steps have found."""

    def __init__(self, pace=1.0):
        self.pace = pace

    def cost(self, tokens_in, tokens_out):
        return 0

    def ask(self, rules, text, request):
        until = time.monotonic() + 1.5 * self.pace
        while time.monotonic() < until:
            if request.stopped:
                raise Stopped
            time.sleep(0.01)
        if rules == CHECK:
            return dict(ok=True), 0, 0
        step = rules == STEP
        turns = re.findall(r'^(\d+) ', text.split('NEW TURNS:' if step else 'THE CONVERSATION:')[1], re.MULTILINE)
        changes = [change for turn in dict.fromkeys(map(int, turns)) for change in FOUND.get(turn, ())]
        if step:
            return dict(changes=changes), 0, 0
        result = dict(topics=[], questions=[], decisions=[], actions=[])
        for change in changes:
            if change['do'] == 'add':
                result[change['kind'] + 's'].append({**change, 'answer': None})
            else:
                result['questions'][0]['answer'] = change
        if rules == STORY and result['topics']:
            items = [{**row, 'kind': kind} for kind in ('question', 'decision', 'action') for row in result[kind + 's']]
            points = [dict(kind='point', **point) for point in POINTS if point['turn'] in map(int, turns)]
            return dict(topics=[dict(title=result['topics'][0]['text'], turn=0, summary=SUMMARY, items=items + points)]), 0, 0
        return result, 0, 0


class DemoConnections(Connections):
    """Looks like the real ones, so consent, keys and pauses can be tried. Nothing leaves the program."""

    def __init__(self, pace=1.0, keys=None):
        super().__init__(keys)
        self.pace = pace
        self.step_s = 6 * pace

    def open(self, provider, model):
        opened = DemoModel(self.pace)
        opened.after_call = provider == 'codex'
        opened.style = 'story' if opened.after_call else None
        return opened

    def find_codex(self):
        return ['demo']

    def learn(self):
        return False


def demo_microphone(folder, headset=None):
    """An invented switch: the real microphone is not touched."""
    muted = {}
    if headset is not None:
        return Microphone(folder, find=lambda device: [device['name']], read=lambda name: headset.windows, write=headset.write,
                          watch=lambda *args: Headsets(*args, device=lambda: headset), hardware=lambda name: None)
    return Microphone(folder, find=lambda device: [device['name']], read=lambda name: muted.get(name, False),
                      write=muted.__setitem__)


class DemoHeadset:
    """An invented headset whose icon goes wrong. It looks at what the window is shown and acts for the user:
    every few seconds Windows says the wrong thing, and in the check the button presses itself. The invented lamp is
    lit after the first and the third press.
    """

    FIELD = 0, 0xFF00, 1, 1

    def __init__(self, kind, pace=1.0):
        self.kind, self.pace = kind, pace
        self.windows = self.off = False  # What Windows says and what is true.
        self.seen, self.waiting, self.since = None, None, 0

    def show(self, message):
        """Every message for the window goes through here."""
        if message['type'] == 'microphone':
            self.seen = message['microphone']

    def write(self, name, muted):
        if self.windows != muted:
            self.off = muted
        self.windows = muted

    def discover(self, endpoint, stop):
        self.windows = self.off = False
        self.waiting, self.since = None, time.monotonic()

    def pressed(self):
        """Asked by the headset thread many times a second."""
        now, seen = time.monotonic(), self.seen
        if seen is None:
            return False
        check = seen['check']
        waiting = (check['step'], check['outcome']) if check else (seen['muted'], seen['doubt'] is None)
        if waiting != self.waiting:
            self.waiting, self.since = waiting, now
        if self.since is None or now - self.since < (2 if check else 6) * self.pace:
            return False
        if check and not check['outcome']:
            self.since = None  # Once for a step.
            self.off = not self.off
            return self.kind != 'nothing'
        if not check and seen['doubt'] is None:
            self.windows, self.off, self.since = not self.windows, False, now
        return False

    def features(self, stop, known_only=False):
        return {self.FIELD: self.off} if self.kind == 'field' and not known_only else {}

    def muted(self, features):
        return None

    def description(self):
        return dict(vid=None, pid=None, bus='other', product=None, collections=[])

    def close(self):
        pass


class DemoSession(Session):
    def __init__(self, folder, pace=1.0, muted=lambda: False, talking=False, errors=False):
        """`talking`: the microphone hears a voice all the time it is on."""
        self.pace, self.muted, self.talking = pace, muted, talking
        self.speaking = None
        self.demo_errors = errors
        super().__init__({'recordings': folder}, {}, diar_factory=object)

    def status(self):
        return 0, 0, 0.4

    def pause(self, seconds):
        until = time.perf_counter() + seconds * self.pace
        while time.perf_counter() < until and not self.clock.target()[1]:
            time.sleep(0.01)
            self.sound()
        return self.clock.target()[1]

    def sound(self):
        """Invented loudness for the meters. Both tracks grow with time, as real files do."""
        end = self.clock.target()[0]
        for track in self.written:
            size = end - self.written[track] // 2
            if size >= RATE // 10:
                loud = np.random.default_rng().uniform(0.05, 0.6) if track == self.speaking else 0.0008
                if track == 'mic' and self.muted():
                    loud = 0
                elif track == 'mic' and self.talking:
                    loud = max(loud, 0.2)
                self.meter(track, np.full(size, int(loud * 32767), dtype=np.int16), size * 2)

    def load(self):
        self.speaking = 'mic'  # People start talking before the models are ready.
        for name, total in (('speech', 0), ('text', 5), ('speakers', 0)):
            for done in range(max(1, total)):
                self.stage(name, 'loading', done, total)
                if self.pause(0.9):
                    return
            self.stage(name, 'ready')
        self.speaking = None

    def run(self):
        self.load()
        self.events.put(('models', True))
        self.events.put(('second_model', True))
        missing_from = missing_to = None
        for index, (speaker, phrase) in enumerate(LINES):
            if self.demo_errors and index == 1:
                missing_from = self.clock.position()
                self.events.put(('lost', ('system', 'устройство отключено')))
            if self.demo_errors and index == 3:
                missing_to = self.clock.position()
                self.events.put(('lost', ('system', None)))
            track = 'system' if speaker != 0 else 'mic'
            if track == 'system' and missing_from is not None and missing_to is None:
                if self.pause(2):
                    break
                continue
            self.speaking = track
            if self.demo_errors and index == 4:
                self.text_late(True)
                self.pause(3)  # Long enough to read it.
            if self.demo_errors and index == 5:
                self.text_lost(say('core.session.model-silent-live'), say('core.session.model-silent'))
                self.text_late(False)
            if self.demo_errors and index >= 5:
                phrase = ''  # Somebody speaks, and nobody writes it down.
            words = phrase.split()
            begin = self.clock.position() / RATE
            if not words:
                self.pause(1.5)
            for count in range(2, len(words), 3):
                self.events.put(('draft', (track, ' '.join(words[:count]))))
                if self.pause(0.5):
                    break
            self.speaking = None
            self.say(speaker, phrase, track, begin)
            stopped = self.pause(0.15)
            word, other = HEARD.get(index, (None, None))
            if self.demo_errors and index >= 3:
                self.stop_checking()  # The second model has failed: these phrases stay without a check.
            else:
                self.compare(len(self.results) - 1, [SimpleNamespace(text=other if said == word else said) for said in words])
            if stopped or self.pause(0.65):
                break
        while not self.pause(1):
            pass
        with self.lock:
            self.diar_state = 'refining'
            self.events.put(('speaker_finalize', None))
        time.sleep(1.5 * self.pace)
        self.save_sound()
        if missing_from is not None:
            end = self.clock.target()[0]
            missing_to = end if missing_to is None else missing_to
            self.stats['system'] = dict(samples=end, source_samples=end - (missing_to - missing_from),
                                        source_gap_ranges=[[missing_from, missing_to]])
        with self.lock:
            self.diar_state = 'done'
            self.save_text(final=True)

    def save_text(self, final=False):
        if final and self.demo_errors:
            self.demo_errors = False
            self.events.put(('save_error', 'Не удалось сохранить запись: нет места на диске.'))
            return self.transcript_rows()
        return super().save_text(final=final)

    def save_sound(self):
        """A quiet hum in place of each phrase, so listening can be tried."""
        end = self.clock.target()[0]
        for track in self.written:
            sound = np.zeros(end, dtype=np.int16)
            for row in self.results:
                if row['track'] == track:
                    first, last = (min(end, round(row[edge] * RATE)) for edge in ('start', 'end'))
                    moments = np.arange(last - first) / RATE
                    pitch = 180 + 35 * (row['utterance_id'] % 5)
                    sound[first:last] = 2500 * np.sin(2 * np.pi * pitch * moments) * np.abs(np.sin(2 * np.pi * 2 * moments))
            with wave.open(str(self.folder / f'{track}.wav'), 'wb') as wav:
                wav.setparams((1, 2, RATE, 0, 'NONE', 'not compressed'))
                wav.writeframes(sound.tobytes())

    def say(self, speaker, phrase, track, begin):
        end = max(begin + 0.2, self.clock.position() / RATE)
        words = phrase.split()
        step = (end - begin) / max(1, len(words))
        timed = [dict(text=word, start=begin + i * step, end=begin + (i + 1) * step) for i, word in enumerate(words)]
        with self.lock:
            key = len(self.results)
            row = dict(utterance_id=key, track=track, start=begin, end=end, speech_start=begin, speech_end=end,
                       words=timed, text=phrase, failed_chunks=int(not words), empty_chunks=0, delay_s=0.0,
                       status='ok' if words else 'unrecognized', incomplete=not words)
            self.results.append(row)
            first = default_speaker(row, track == 'system')
            if track == 'system':
                self.labels[key] = [first]
            if words:
                self.checking.add(key)
            self.emit_utterance('final', key, self.marked(key, [first]))
            if track == 'system':
                self.timeline.extend([Span(round(begin * RATE), round(end * RATE), speaker, 0.8)])
                self.revise(row)


def invent_vd(root):
    """An invented Video Descriptor folder: a lecture with sound, one whose file has moved, one that cannot be read."""
    import json

    def write(path, data):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(data, ensure_ascii=False), encoding='utf-8')

    output = root / 'output'
    media = root / 'data' / 'uploads'
    media.mkdir(parents=True)
    sound = media / 'лекция-про-карты.wav'
    with wave.open(str(sound), 'wb') as file:
        file.setnchannels(1)
        file.setsampwidth(2)
        file.setframerate(RATE)
        file.writeframes(np.zeros(RATE * 40, dtype=np.int16).tobytes())
    now = time.time()
    write(output / 'speech-lecture' / 'manifest.json', dict(video=str(sound), processed_duration=40))
    write(output / 'speech-lecture' / 'speech.json', dict(
        speaker_names={'SPEAKER_00': 'Лектор'},
        segments=[dict(start=1, end=8, text='Сегодня разберём, как читать горизонтали на карте.', speaker='SPEAKER_00'),
                  dict(start=9, end=14, text='А чем они отличаются от изобат?', speaker='SPEAKER_01'),
                  dict(start=15, end=-1, text='Изобаты показывают глубину, а не высоту.', speaker='SPEAKER_00')]))
    (output / 'speech-lecture' / 'notes.md').write_text('# Горизонтали\n', encoding='utf-8')
    write(output / 'jobs' / 'lecture' / 'job.json', dict(id='lecture', video=str(sound), title='Лекция про карты',
                                                         created=now - 3 * 86400))
    write(output / 'speech-moved' / 'manifest.json', dict(video=str(media / 'переехал.mp4'), processed_duration=95))
    write(output / 'speech-moved' / 'transcript.json', [dict(start=0, end=6, text='Запись, у которой исходник переехал.')])
    write(output / 'jobs' / 'moved' / 'job.json', dict(id='moved', video=str(media / 'переехал.mp4'),
                                                       title='Разбор маршрута', created=now - 10 * 86400))
    (output / 'speech-broken').mkdir()
    write(output / 'projects.json', dict(revision=1, projects=[dict(
        id='maps', title='Курс по картам', created=now, parts=[dict(video=str(media / 'переехал.mp4')), dict(video=str(sound))])]))
    return root


def demo_work(work, root, stop):
    """Invented recordings, including the IDs used by RecordingsDemo."""
    import av
    from recording_media import write_media

    recordings = [('20000000-lekcia', 1980, 'done'),
                  ('20000000-planerka', 1500, 'done'),
                  ('20000000-tihaya', 120, 'done'),
                  ('20000000-zametka', 240, 'failed'),
                  ('20000000-staroe', 3960, 'skipped')]
    jobs = [('loudness', 'text', 'speakers', 'frames'), ('loudness', 'text', 'speakers'),
            ('loudness',), ('loudness',), ('loudness',)]
    for position, ((call, duration, _), kinds) in enumerate(zip(recordings, jobs), 1):
        for job in kinds:
            work.queued(call, job, position, duration)
    for index, ((call, duration, state), kinds) in enumerate(zip(recordings, jobs)):
        for position, ((waiting, length, _), waiting_jobs) in enumerate(zip(recordings[index + 1:], jobs[index + 1:]), 1):
            for job in waiting_jobs:
                work.queued(waiting, job, position, length)
        if state == 'skipped':
            work.finish(call, 'loudness', state, 'offline')
            continue
        work.started(call, 'loudness')
        folder = root / call
        folder.mkdir(parents=True, exist_ok=True)
        values, frames, parts, pieces = [], [], [], []
        signs = [('sure', {'speaker': 1}), ('weak', {'speaker': 2}), ('unknown', {'speaker': None}),
                 ('overlap', {'speakers': [1, 2]}), ('manual', {'speaker': 0})]
        silent = call == '20000000-tihaya'
        for step in range(12 if 'text' in kinds else 10 if state == 'done' else 5):
            if stop.wait(.25):
                return
            if step < 10:
                at = duration * (step + 1) / 10
                chunk = [0.0] * 100 if silent else [
                    round(.1 + .7 * abs(np.sin(i * .17) * np.cos(i * .031)), 5)
                    for i in range(step * 100, (step + 1) * 100)]
                values.extend(chunk)
                work.add(call, 'loudness', at_s=at, loudness={'from': step * 100, 'values': chunk})
                if step == 0 and 'text' in kinds:
                    work.started(call, 'text')
            if 'text' in kinds and 1 <= step <= 10:
                at = duration * step / 10
                work.add(call, 'text', at_s=at,
                         text=[dict(start_s=duration * (step - 1) / 10, end_s=at)])
                if step == 1:
                    work.started(call, 'speakers')
            if 'speakers' in kinds and 2 <= step <= 11:
                at = duration * (step - 1) / 10
                sign, person = signs[(step - 2) % len(signs)]
                part = dict(start_s=duration * (step - 2) / 10, end_s=at, sign=sign, **person)
                pieces.append(part)
                parts.append([person.get('speaker'), .1])
                work.add(call, 'speakers', at_s=at, speakers=[part])
        final_pieces = None
        if state == 'done' and 'speakers' in kinds:
            final_pieces = [dict(part) for part in pieces]
            if final_pieces:
                # The final pass can change a sign or a speaker of a piece or two.
                final_pieces[0]['sign'] = 'weak'
            if len(final_pieces) > 1:
                final_pieces[1]['speaker'] = 1
        if state == 'done':
            media_parts = [[piece.get('speaker'), .1] for piece in final_pieces] if final_pieces is not None else parts
            write_media(folder, dict(loudness=values, frames=frames, parts=media_parts))
        for job in kinds:
            if job == 'frames':
                continue
            revise = dict(speakers=final_pieces) if job == 'speakers' and final_pieces is not None else None
            work.finish(call, job, state, 'error' if state == 'failed' else None, revise=revise)
        if 'frames' in kinds:
            work.started(call, 'frames')
            for step in range(10):
                if stop.wait(.25):
                    return
                at = duration * (step + 1) / 10
                picture = np.full((90, 160, 3), (40 + step * 15, 75, 120), dtype=np.uint8)
                name = f'frame-{step:02d}.jpg'
                with av.open(str(folder / name), 'w', format='mjpeg') as output:
                    stream = output.add_stream('mjpeg', rate=1)
                    stream.width, stream.height, stream.pix_fmt = 160, 90, 'yuvj420p'
                    for packet in stream.encode(av.VideoFrame.from_ndarray(picture, format='rgb24')):
                        output.mux(packet)
                    for packet in stream.encode():
                        output.mux(packet)
                frame = dict(file=name, at_s=at, cover=step == 0)
                frames.append(frame)
                work.add(call, 'frames', at_s=at, frames=[frame])
            write_media(folder, dict(loudness=values, frames=frames, parts=media_parts))
            work.finish(call, 'frames', 'done')
