"""Minutes with an invented model. No request leaves this computer: the only server here is a local one."""

import json
from pathlib import Path
import subprocess
import sys
import threading
import time
import unittest
from unittest.mock import patch

from demo import DEVICES, DemoConnections, DemoSession
from minutes import Minutes, Rejected, Voices
from minutes_keeper import STEP, Desk, Keeper
from minutes_models import ModelError, Stopped
from service import CallService, CommandError
from test_service import Mirror
from test_session import workspace_temp


ROOT = Path(__file__).resolve().parent


def part(text, speaker=None, label='Я', offset=0, start=0.0, pending=False):
    return dict(offset=offset, text=text, speaker=speaker, label=label, start=start, end=start + 1, pending=pending)


def turn(key, text, speaker=None, label=None, start=None, pending=False):
    start = key * 10 if start is None else start
    label = label or ('Я' if speaker is None else f'Собеседник {speaker}')
    return dict(id=key, track='mic' if speaker is None else 'system', parts=[part(text, speaker, label, start=start, pending=pending)])


def add(kind, text, at, **more):
    return dict(do='add', kind=kind, text=text, turn=at, **more)


class MinutesTests(unittest.TestCase):
    def setUp(self):
        self.turns = {0: turn(0, 'Кто позвонит в парк?'), 1: turn(1, 'Я позвоню завтра', 2, 'Вера'), 2: turn(2, 'Берём серые стойки', 1)}
        self.minutes = Minutes(self.turns)

    def apply(self, *changes):
        return self.minutes.apply(changes, set(self.turns), Voices(self.turns))

    def item(self, key):
        return next((x for x in self.minutes.view() if x['id'] == key), None)

    def test_codes_left_by_a_model_become_present_names(self):
        self.apply(add('question', 'Кто позвонит?', 0), dict(do='answer', id='Q1', text='S2', turn=1),
                   add('action', 'Передать S2 и S9 стойки', 2, owner='S1', due=None))
        self.assertEqual((self.item('Q1')['answer']['text'], self.item('A1')['text']), ('Вера', 'Передать Вера и S9 стойки'))
        self.turns[2]['parts'][0]['text'] = 'Файлы лежат в S2'
        self.assertEqual(self.item('A1')['text'], 'Передать S2 и S9 стойки')

    def test_valid_changes_apply_and_the_rest_are_dropped(self):
        rejected = self.apply(
            add('question', 'Кто позвонит в парк?', 0),
            dict(do='answer', id='new', question_turn=0, text='Вера', turn=1),
            add('action', 'Позвонить в парк', 0, owner='S2', due='завтра'),
            dict(do='decision', text='Серые стойки', turn='2'),
            add('decision', 'Чужая реплика', 77), add('decision', 'Не номер', True), add('decision', 'Не номер', None),
            add('decision', '  ', 1), add('decision', ['a'], 1), add('idea', 'Что-то', 1), add(['topic'], 'Что-то', 1),
            add('question', 'кто позвонит в парк', 0), 'add', None,
            dict(do='answer', id='Q9', text='Да', turn=1), dict(do='answer', id='D1', text='Да', turn=1),
            dict(do='cancel', id='Q1', turn=1), dict(do='drop', id='D1', turn=1), dict(do='cancel', id='D1', turn=2))
        self.assertEqual(len(rejected), 14)
        view = {x['id']: x for x in self.minutes.view()}
        self.assertEqual(set(view), {'Q1', 'A1', 'D1'})
        self.assertEqual([view['Q1']['answer'][name] for name in ('text', 'label', 'utterance')], ['Вера', 'Вера', 1])
        self.assertEqual((view['A1']['owner'], view['A1']['due']), (dict(speaker=2, label='Вера'), 'завтра'))
        self.assertEqual(view['D1']['cancelled']['utterance'], 2)

    def test_names_follow_rename_merge_and_correction(self):
        self.apply(add('action', 'Позвонить в парк', 0, owner='S2'), add('decision', 'Серые стойки', 2))
        self.assertEqual((self.item('A1')['label'], self.item('A1')['owner']['label']), ('Я', 'Вера'))
        self.turns[1] = turn(1, 'Я позвоню завтра', 1, 'Марта')  # merged into another person, who has a new name
        self.assertEqual(self.item('A1')['owner'], dict(speaker=1, label='Марта'))
        # The turn is split between two people: the item follows its words.
        self.apply(add('decision', 'Стойки с полосой', '2:2'))
        self.turns[2] = {**self.turns[2], 'parts': [part('Берём', 1, 'Марта', start=20), part('серые стойки', 3, 'Глеб', 1, start=21)]}
        self.assertEqual([self.item(key)['label'] for key in ('D1', 'D2')], ['Марта', 'Глеб'])
        self.assertNotIn('Марта', self.minutes.prompt())

    def test_model_respects_the_user(self):
        self.apply(add('action', 'Позвонить в парк', 0, owner='S2', due='завтра'), add('decision', 'Серые стойки', 2))
        self.assertTrue(self.minutes.edit('A1', dict(text='Написать в парк', owner=dict(name='Петя'))))
        self.assertFalse(self.minutes.edit('A1', dict(text='Написать в парк')))
        self.assertTrue(self.minutes.edit('D1', dict(deleted=True)))
        self.assertEqual(self.apply(
            dict(do='update', id='A1', turn=1, text='Позвонить', owner='S1', due='в среду'), dict(do='update', id='A1', turn=1, owner='S1'),
            add('decision', 'Ставим серые стойки', 2), add('action', 'Позвонить в парк', 1), dict(do='cancel', id='D1', turn=2)),
            ['edited', 'removed', 'repeat', 'id'])
        item = self.item('A1')
        self.assertEqual((item['text'], item['owner']['label'], item['due'], item['edited']),
                         ('Написать в парк', 'Петя', 'в среду', ['owner', 'text']))
        self.assertIsNone(self.item('D1'))
        self.minutes.edit('A1', dict(owner=dict(speaker='me'), due=None, cancelled=True))
        item = self.item('A1')
        self.assertEqual((item['owner']['label'], item['due'], item['cancelled']['utterance']), ('Я', None, None))
        self.assertTrue(self.minutes.edit('D1', dict(deleted=False)))
        for key, fields in (('A7', {}), ('A1', dict(answer='x')), ('A1', dict(text=None)), ('A1', dict(text=' ')), ('A1', dict(deleted=1)),
                            ('A1', dict(cancelled='да')), ('A1', dict(owner='Петя')), ('A1', dict(owner=dict(speaker=9))),
                            ('A1', dict(owner=dict(name=None))), ('A1', dict(owner=dict(speaker=[]))), ('A1', dict(text='я' * 501))):
            with self.subTest(fields=fields), self.assertRaises(Rejected):
                self.minutes.edit(key, fields)

    def test_final_pass_keeps_numbers_and_the_users_work(self):
        self.apply(add('topic', 'Парк', 0), add('question', 'Кто позвонит?', 0), add('action', 'Позвонить', 0, owner='S2'),
                   add('decision', 'Серые стойки', 2), add('action', 'Лишнее дело', 2))
        self.minutes.edit('A1', dict(text='Написать в парк'))
        self.minutes.edit('D1', dict(deleted=True))
        whole = dict(topics=[dict(id='T1', text='Встреча о парке', turn=0)],
                     questions=[dict(id=None, text='Кто позвонит?', turn=0, answer=dict(text='Вера', turn=1)), dict(text='Кто?', turn=99)],
                     decisions=[dict(id='D1', text='Серые стойки', turn=2)],
                     actions=[dict(id='A1', text='Позвонить', turn=1, owner='S2', due='завтра', cancelled_at=None)])
        self.assertEqual(self.minutes.replace(whole, {0, 1, 2}, Voices(self.turns)), ['turn', 'removed'])
        self.assertEqual({x['id']: x['text'] for x in self.minutes.view()},
                         {'T1': 'Встреча о парке', 'Q1': 'Кто позвонит?', 'A1': 'Написать в парк'})
        self.assertEqual((self.item('Q1')['answer']['text'], self.item('A1')['due']), ('Вера', 'завтра'))
        # What the model could not see stays. An answer without the right lists is refused as a whole.
        before = self.minutes.view()
        for broken in ({}, dict(whole, actions=None)):
            with self.assertRaises(Rejected):
                self.minutes.replace(broken, {0, 1, 2}, Voices(self.turns))
        self.minutes.replace(EMPTY, {2}, Voices(self.turns))
        self.assertEqual(self.minutes.view(), before)


class Script:
    """A model that says what it is told, and remembers what it was shown."""

    def __init__(self, *answers):
        self.answers = list(answers)
        self.asked = []

    def cost(self, tokens_in, tokens_out):
        return (tokens_in + tokens_out) / 1000

    def ask(self, rules, text, request):
        self.asked.append((rules == STEP, text))
        answer = self.answers.pop(0) if self.answers else dict(changes=[])
        if isinstance(answer, Exception):
            raise answer
        return (answer() if callable(answer) else answer), 10, 5


LOCAL = dict(provider='ollama', model='m', place='local', address='127.0.0.1')
CLOUD = dict(provider='gemini', model='m', place='cloud', address='example')
EMPTY = dict(topics=[], questions=[], decisions=[], actions=[])
DOWN = ModelError('unavailable', 'Нет связи')


class KeeperTests(unittest.TestCase):
    def setUp(self):
        self.folder = self.enterContext(workspace_temp())
        self.now = 0.0
        self.turns, self.shown, self.notices = {}, [], {}
        self.desk = Desk(threading.RLock())
        self.enterContext(self.desk.ready)  # No threads here: each test runs the jobs itself.
        self.keeper = Keeper(self.turns, lambda: self.now, lambda *state: self.shown.append(state), self.notices.__setitem__,
                             self.folder, self.desk, clock=lambda: self.now)

    def say(self, key, text, speaker=None, **more):
        self.turns[key] = turn(key, text, speaker, start=self.now, **more)
        self.now += 1
        self.keeper.feed(key)

    def work(self):
        done = 0
        while job := self.keeper.take():
            self.keeper.work(job)
            done += 1
        return done

    def test_waits_for_enough_words_or_time(self):
        model = Script()
        self.say(0, 'Привет')
        self.assertEqual((self.work(), self.keeper.state()), (0, 'off'))
        self.keeper.turn_on(model, LOCAL, earlier=False)
        self.say(1, 'Раз два')
        self.say(2, '')
        self.assertEqual((self.work(), self.keeper.status()['waiting'], self.keeper.status()['held']), (0, 1, 1))
        self.now += 120
        self.assertEqual(self.work(), 1)
        self.assertIn('NEW TURNS:\n1 S0 | Раз два', model.asked[0][1])
        self.assertNotIn('Привет', model.asked[0][1])
        self.say(3, 'слово ' * 249)
        self.assertEqual(self.work(), 0)
        self.say(4, 'слово')
        self.assertEqual(self.work(), 1)
        self.assertIn('EARLIER TURNS (already processed):\n1 S0 | Раз два', model.asked[1][1])
        self.say(5, 'Угу')
        self.keeper.update_now()
        self.assertEqual((self.work(), self.keeper.state()), (1, 'waiting'))
        self.keeper.update_now()
        self.assertEqual(self.work(), 0)
        self.say(6, 'Угу')
        self.assertEqual(self.work(), 0)
        self.assertEqual(self.keeper.usage, dict(requests=3, tokens_in=30, tokens_out=15, cost_usd=0.045))

    def test_unnamed_speaker_holds_back_the_queue_for_a_while(self):
        model = Script()
        self.keeper.turn_on(model, LOCAL, earlier=True)
        self.work()
        self.now += 100
        self.say(0, 'слово ' * 300, 1, pending=True)
        self.say(1, 'слово ' * 300)
        self.assertEqual(self.work(), 0)
        self.now += 30
        self.assertEqual(self.work(), 1)
        self.assertIn('0 S1 |', model.asked[0][1])

    def test_corrected_turn_goes_again_under_its_number(self):
        model = Script(dict(changes=[add('decision', 'Пятое апреля', 0)]),
                       dict(changes=[dict(do='update', id='D1', text='Шестое апреля', turn=0)]))
        self.keeper.turn_on(model, LOCAL, earlier=True)
        self.say(0, 'Решили пятое', 1)
        self.keeper.update_now()
        self.work()
        self.turns[0] = turn(0, 'Решили пятое', 2, 'Вера')
        self.keeper.feed(0)
        self.assertEqual((self.keeper.status()['waiting'], self.shown[-1][1][0]['label']), (0, 'Вера'))
        self.turns[0] = turn(0, 'Решили шестое', 2, 'Вера')
        self.keeper.feed(0)
        self.keeper.update_now()
        self.work()
        self.assertIn('CORRECTED TURNS:\n0 S2 | Решили шестое', model.asked[1][1])
        self.assertEqual((self.keeper.items[0]['text'], self.keeper.items[0]['utterance']), ('Шестое апреля', 0))

    def test_trouble_keeps_the_minutes_and_tries_less_often(self):
        model = Script(dict(changes=[add('decision', 'Берём', 0)]), DOWN, ModelError('limit', 'Лимит', after=500), dict(changes=5),
                       RuntimeError('секрет'))
        self.keeper.turn_on(model, LOCAL, earlier=True)
        self.say(0, 'Берём')
        self.keeper.update_now()
        self.work()
        items = self.keeper.items
        self.say(1, 'Ещё')
        for code, delay in (('unavailable', 10), ('limit', 500), ('bad_answer', 60), ('internal', 120)):
            self.now += 120  # old enough to be sent
            self.assertEqual(self.work(), 1)
            status = self.keeper.status()
            self.assertEqual((status['state'], status['error']['code'], status['retry_s'], status['waiting']), ('retrying', code, delay, 1))
            self.assertEqual(self.keeper.items, items)
            self.assertNotIn('секрет', json.dumps(status, ensure_ascii=False))
            self.now += delay - 1
            self.assertEqual(self.work(), 0)
            self.now += 1
        self.assertEqual(self.work(), 1)
        self.assertEqual((self.keeper.state(), self.keeper.status()['waiting'], self.keeper.status()['error']), ('waiting', 0, None))

    def test_key_trouble_waits_for_the_user(self):
        self.keeper.turn_on(Script(ModelError('key_rejected', 'Ключ', retry=False)), CLOUD, earlier=True)
        self.say(0, 'Берём')
        self.keeper.update_now()
        self.work()
        self.now += 10_000
        self.assertEqual((self.work(), self.keeper.state(), self.keeper.status()['retry_s']), (0, 'failed', None))
        self.assertTrue(self.keeper.update_now())
        self.assertEqual((self.work(), self.keeper.state()), (1, 'waiting'))

    def test_unclear_answers_make_the_request_smaller(self):
        bad = ModelError('bad_answer', 'Неразборчиво')
        self.keeper.turn_on(Script(bad, bad), LOCAL, earlier=True)
        for key in range(10):
            self.say(key, 'слово ' * 200)
        sizes = []
        for _ in range(3):
            self.now += 200
            job = self.keeper.take()
            self.keeper.work(job)
            sizes.append(len(job.sent))
        self.assertEqual(sizes, [7, 3, 1])

    def test_speech_of_a_pause_is_never_sent_without_permission(self):
        model = Script()
        self.keeper.turn_on(model, CLOUD, earlier=True)
        self.say(0, 'До паузы')
        self.keeper.pause()
        self.say(1, 'Секрет первый')
        self.assertFalse(self.keeper.update_now())
        self.assertEqual((self.work(), self.keeper.state()), (0, 'paused'))
        self.turns[2] = turn(2, 'Секрет второй', start=self.now)
        self.now += 5
        self.keeper.resume(held=False)
        self.keeper.feed(2)  # recognized only after the pause, but said during it
        self.say(3, 'После паузы')
        self.assertEqual((self.keeper.status()['waiting'], self.keeper.status()['held']), (2, 2))
        self.keeper.update_now()
        self.work()
        self.keeper.finish()
        model.answers = [EMPTY]
        self.work()
        self.assertEqual([step for step, _ in model.asked], [True, False])
        self.assertTrue(all('До паузы' in text and 'После паузы' in text and 'Секрет' not in text for _, text in model.asked))
        self.assertEqual(self.keeper.state(), 'done')
        model.answers = [dict(changes=[]), EMPTY]
        self.assertTrue(self.keeper.resume(held=True))
        self.work()
        self.assertIn('Секрет второй', model.asked[-1][1])
        self.assertEqual((self.keeper.state(), self.keeper.status()['held']), ('done', 0))

    def test_another_model_continues_but_a_new_recipient_needs_permission_for_the_past(self):
        local, cloud = Script(dict(changes=[add('decision', 'Берём', 0)])), Script()
        self.keeper.turn_on(local, LOCAL, earlier=True)
        self.say(0, 'Берём')
        self.keeper.update_now()
        self.work()
        self.say(1, 'Старое')
        self.keeper.turn_on(cloud, CLOUD, earlier=False)
        self.say(2, 'Новое')
        self.keeper.update_now()
        self.work()
        text = cloud.asked[0][1]
        self.assertIn('D1 (turn 0) Берём', text)
        self.assertIn('NEW TURNS:\n2 S0 | Новое', text)
        self.assertNotIn('Старое', text)
        self.assertNotIn('0 S0 | Берём', text)
        cloud.answers = [EMPTY]
        self.keeper.finish()
        self.work()
        self.assertEqual([x['id'] for x in self.keeper.items], ['D1'])  # the final pass did not see its turn

    def test_returning_to_a_cloud_does_not_send_what_was_said_without_it(self):
        self.keeper.turn_on(Script(), CLOUD, earlier=True)
        self.keeper.turn_on(Script(), LOCAL, earlier=True)
        self.say(0, 'сказано без облака')
        self.keeper.turn_on(Script(), CLOUD, earlier=False)
        self.assertEqual((self.keeper.status()['held'], self.keeper.allowed()), (1, []))

    def test_stopped_request_changes_nothing(self):
        second = Script()

        def switch():
            self.keeper.turn_on(second, LOCAL, earlier=True)
            self.assertIsNone(self.keeper.take())  # still one request at a time
            return dict(changes=[add('decision', 'Поздно', 0)])

        self.keeper.turn_on(Script(switch), LOCAL, earlier=True)
        self.say(0, 'Берём')
        self.keeper.update_now()
        job = self.keeper.take()
        self.keeper.work(job)
        self.assertTrue(job.request.stopped)
        self.assertEqual((self.keeper.items, self.keeper.status()['waiting']), ([], 1))
        self.assertEqual((self.work(), len(second.asked)), (1, 1))

    def test_user_edits_during_a_request_win(self):
        def answer():
            self.keeper.edit('A1', dict(due='в субботу'))
            self.keeper.edit('D1', dict(deleted=True))
            return dict(changes=[dict(do='update', id='A1', due='в среду', turn=1), add('decision', 'Берём стойки', 0)])

        self.keeper.turn_on(Script(dict(changes=[add('action', 'Позвонить', 0, due='завтра'), add('decision', 'Берём стойки', 0)]), answer),
                            LOCAL, earlier=True)
        for key in (0, 1):
            self.say(key, 'Позвоню')
            self.keeper.update_now()
            self.work()
        self.assertEqual([(x['id'], x['due']) for x in self.keeper.items], [('A1', 'в субботу')])

    def test_failed_final_pass_leaves_what_was_collected(self):
        model = Script(dict(changes=[add('decision', 'Берём', 0)]))
        self.keeper.turn_on(model, LOCAL, earlier=True)
        self.say(0, 'Берём')
        self.keeper.update_now()
        self.work()
        self.say(1, 'Последнее слово')
        # An answer that lost the minutes is refused too.
        model.answers = [dict(changes=[add('action', 'Дело', 1)]), EMPTY, *[DOWN] * 5]
        self.keeper.finish()
        for _ in range(20):
            self.work()
            self.now += 300
        # The rest of the call goes as a usual step first, so a failed final pass loses nothing.
        self.assertEqual([step for step, _ in model.asked], [True, True, *[False] * 6])
        self.assertEqual((self.keeper.state(), self.keeper.status()['complete']), ('failed', False))
        self.assertEqual([x['id'] for x in self.keeper.items], ['D1', 'A1'])
        model.answers = [dict(EMPTY, decisions=[dict(id='D1', text='Берём', turn=0)], actions=[dict(id='A1', text='Дело', turn=1)])]
        self.keeper.update_now()
        self.work()
        self.assertEqual(self.keeper.state(), 'done')

    def test_files_are_whole_and_follow_names(self):
        self.keeper.save()
        self.assertEqual(list(self.folder.iterdir()), [])
        self.keeper.turn_on(Script(dict(changes=[add('question', 'Когда?', 0), add('action', 'Узнать', 1, owner='S1', due='завтра')])),
                            CLOUD, earlier=True)
        self.say(0, 'Когда?')
        self.say(1, 'Узнаю завтра', 1)
        self.keeper.update_now()
        self.work()
        self.keeper.save()
        self.turns[1] = turn(1, 'Узнаю завтра', 1, 'Вера', start=61)
        self.keeper.feed(1)
        with patch('minutes_keeper.os.fsync', side_effect=OSError('private')):
            self.keeper.save()
        self.assertEqual(self.notices['minutes_save'], 'Не удалось сохранить протокол (OSError)')
        self.assertIn('Собеседник 1', (self.folder / 'minutes.txt').read_text(encoding='utf-8'))
        self.keeper.save()
        self.assertIsNone(self.notices['minutes_save'])
        self.assertEqual((self.folder / 'minutes.txt').read_text(encoding='utf-8'),
                         'Вопросы\n- [00:00] Когда? — ответа нет\n\nПоручения\n- [01:01] Узнать — Вера, срок: завтра\n')
        saved = json.loads((self.folder / 'minutes.json').read_text(encoding='utf-8'))
        self.assertEqual((saved['items'], saved['complete']), (self.keeper.items, False))


class ServiceMinutesTests(unittest.TestCase):
    def setUp(self):
        self.folder = self.enterContext(workspace_temp())
        self.mirror = Mirror()

    def service(self, connections):
        service = CallService(lambda _: DemoSession(self.folder, pace=0.02), lambda: DEVICES, self.mirror, connections=connections)
        self.addCleanup(service.close)
        service.snapshot()
        service.refresh_devices()
        return service

    def refuse(self, code, service, name, **args):
        with self.assertRaises(CommandError) as refused:
            service.command(name, args)
        self.assertEqual(refused.exception.code, code)

    def wait(self, check):
        self.assertTrue(self.mirror.wait(lambda m: check(m.state['session'])), self.mirror.state['session']['minutes'])

    def minutes(self, check):
        self.wait(lambda session: session['minutes'] and check(session['minutes']))

    def test_off_by_default(self):
        with patch.object(DemoConnections, 'open', side_effect=AssertionError):
            service = self.service(DemoConnections(0.02))
            service.command('start', dict(mic='1', system='2'))
            self.wait(lambda s: len(s['utterances']) == 11)
            service.close()
        self.assertIsNone(service.keeper)
        self.assertEqual((self.mirror.state['session']['minutes'], self.mirror.state['session']['minutes_items']), (None, []))
        self.assertEqual(list(service.session.folder.glob('minutes*')), [])

    def test_consent_is_for_one_call(self):
        service = self.service(DemoConnections(0.02))
        cloud = dict(provider='gemini')
        self.refuse('no_session', service, 'start_minutes', **cloud, consent=True)
        for code, minutes in (('no_consent', cloud), ('no_key', dict(cloud, consent=True)), ('bad_arguments', dict(provider='other', consent=True)),
                              ('bad_arguments', dict(provider=['gemini'])), ('bad_arguments', dict(key='x')), ('bad_arguments', 'gemini')):
            self.refuse(code, service, 'start', mic='1', minutes=minutes)
        self.assertIsNone(service.session)
        self.refuse('unpaid_key', service, 'set_model_key', provider='gemini', key='invented-key')
        self.refuse('bad_key', service, 'set_model_key', provider='gemini', key='with space', paid=True)
        service.command('set_model_key', dict(provider='gemini', key='invented-key', paid=True))
        self.assertEqual(self.mirror.state['minutes_models'][0], dict(
            id='gemini', name='Gemini', place='cloud', address='generativelanguage.googleapis.com', model='gemini-3.8-flash', key='memory'))
        service.command('start', dict(mic='1', system='2', minutes=dict(cloud, consent=True)))
        self.minutes(lambda m: (m['place'], m['address']) == ('cloud', 'generativelanguage.googleapis.com'))
        for consent in (False, 1, 'да', None):
            self.refuse('no_consent', service, 'start_minutes', **cloud, consent=consent)
        service.command('stop_minutes', {})
        self.refuse('no_consent', service, 'start_minutes', **cloud)
        service.command('stop', {})
        self.wait(lambda s: s['phase'] == 'done')
        service.command('start', dict(mic='1'))
        self.assertIsNone(self.mirror.state['session']['minutes'])
        self.refuse('no_consent', service, 'start_minutes', **cloud)
        self.assertNotIn('invented-key', json.dumps(self.mirror.state))

    def test_whole_call(self):
        service = self.service(DemoConnections(0.02))
        service.command('start', dict(mic='1', system='2', minutes=dict(provider='ollama')))
        self.wait(lambda s: any(x['id'] == 'D1' for x in s['minutes_items']))
        service.command('edit_minutes', dict(item='D1', text='Монтаж в два'))
        self.refuse('unknown_item', service, 'edit_minutes', item='D9', text='x')
        self.refuse('bad_arguments', service, 'edit_minutes', item='D1', color='x')
        self.wait(lambda s: len(s['utterances']) == 11)
        service.command('rename_speaker', dict(speaker=3, name='Марта'))
        service.command('stop', {})
        self.minutes(lambda m: m['state'] == 'done')
        items = {x['id']: x for x in self.mirror.state['session']['minutes_items']}
        self.assertEqual((items['D1']['text'], items['A1']['owner']['label'], len(items)), ('Монтаж в два', 'Марта', 8))
        service.command('rename_speaker', dict(speaker=3, name='Вера'))
        self.wait(lambda s: any(x['id'] == 'A1' and x['owner']['label'] == 'Вера' for x in s['minutes_items']))
        live = self.mirror.state
        service.snapshot()
        self.assertEqual(self.mirror.state, live)
        service.close()
        self.assertIn('Вера', (service.session.folder / 'minutes.txt').read_text(encoding='utf-8'))

    def test_minutes_of_a_finished_call(self):
        service = self.service(DemoConnections(0.02))
        service.command('start', dict(mic='1', system='2'))
        self.wait(lambda s: len(s['utterances']) == 11)
        service.command('stop', {})
        self.wait(lambda s: s['phase'] == 'done')
        service.command('start_minutes', dict(provider='ollama'))
        self.minutes(lambda m: (m['state'], m['held']) == ('waiting', 11))
        service.command('resume_minutes', dict(held=True))
        self.minutes(lambda m: m['state'] == 'done' and m['usage']['requests'] == 1)

    def test_stop_and_close_do_not_wait_for_the_model(self):
        entered = threading.Event()

        class Stuck:
            def ask(self, rules, text, request):
                entered.set()
                while not request.stopped:
                    time.sleep(0.01)
                raise Stopped

        connections = DemoConnections(0.02)
        connections.open = lambda provider, model: Stuck()
        service = self.service(connections)
        service.command('start', dict(mic='1', system='2', minutes=dict(provider='ollama')))
        self.assertTrue(entered.wait(5))
        self.wait(lambda s: len(s['utterances']) == 11)
        service.command('stop', {})
        self.wait(lambda s: s['phase'] == 'done')
        self.assertTrue((service.session.folder / 'session.json').exists())
        self.assertEqual(self.mirror.state['session']['minutes']['state'], 'updating')
        started = time.monotonic()
        service.close()
        self.assertLess(time.monotonic() - started, 2)
        self.assertFalse(service.keeper.thread.is_alive())

    def test_next_call_does_not_break_the_final_pass_of_the_previous(self):
        gate, order = threading.Event(), []
        connections = DemoConnections(0.02)
        real = connections.open

        def open_model(provider, model):
            inner, name = real(provider, model), len(order)
            order.append([])
            ask = inner.ask

            def slow(rules, text, request):
                order[name].append(rules == STEP)
                if name == 0 and rules != STEP:
                    gate.wait(10)
                return ask(rules, text, request)

            inner.ask = slow
            return inner

        connections.open = open_model
        service = self.service(connections)
        chosen = dict(mic='1', system='2', minutes=dict(provider='ollama'))
        service.command('start', dict(chosen))
        self.wait(lambda s: len(s['utterances']) == 11)
        service.command('stop', {})
        self.minutes(lambda m: m['state'] == 'finishing')
        old, thread = service.session.folder, service.keeper.thread
        service.command('start', dict(chosen))
        self.minutes(lambda m: m['waiting'] > 2)
        self.assertEqual(order[1], [])  # one request at a time, for all calls
        gate.set()
        thread.join(5)
        self.assertFalse(thread.is_alive())
        self.assertTrue(json.loads((old / 'minutes.json').read_text(encoding='utf-8'))['complete'])
        self.minutes(lambda m: m['usage']['requests'] > 0)
        self.assertFalse(self.mirror.state['session']['minutes']['complete'])

    def test_minutes_survive_process_death(self):
        child = """
import os, sys, time
from pathlib import Path
from demo import DEVICES, DemoConnections, DemoSession
from service import CallService
service = CallService(lambda _: DemoSession(Path(sys.argv[1]), pace=0.02), lambda: DEVICES, lambda _: None, connections=DemoConnections(0.02))
service.refresh_devices()
service.command('start', dict(mic='1', system='2', minutes=dict(provider='ollama')))
while len(service.keeper.items) < 2:
    time.sleep(0.01)
service.command('edit_minutes', dict(item='Q1', text='Мой вопрос'))
os._exit(7)
"""
        done = subprocess.run([sys.executable, '-B', '-X', 'utf8', '-c', child, str(self.folder)], cwd=ROOT, timeout=30)
        self.assertEqual(done.returncode, 7)
        folder = next(self.folder.iterdir())
        items = json.loads((folder / 'minutes.json').read_text(encoding='utf-8'))['items']
        self.assertEqual({x['id']: x['text'] for x in items}['Q1'], 'Мой вопрос')
        self.assertIn('Мой вопрос', (folder / 'minutes.txt').read_text(encoding='utf-8'))


if __name__ == '__main__':
    unittest.main()
