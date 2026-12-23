"""Codex as the keeper of the minutes, with an invented program instead of the real one."""

import json
from pathlib import Path
import sys
import threading
import time
import unittest
from unittest.mock import patch

from minutes import Minutes, Rejected, Voices, flat
from minutes_keeper import SIMPLE, STORY, Desk, Keeper
from minutes_models import Codex, Connections, ModelError, Request, Stopped
from minutes_options import Options
from test_minutes import turn
from test_session import workspace_temp

FAKE = '''import json, os, sys, time
from pathlib import Path
home = Path(__file__).parent
text = sys.stdin.buffer.read().decode()
(home / 'seen.json').write_text(json.dumps(dict(args=sys.argv[1:], text=text, files=os.listdir('.'), key=os.environ.get('OPENAI_API_KEY'))))
for line in json.loads((home / 'say.json').read_text()):
    if line == 'hang':
        (home / 'hangs').touch()
        time.sleep(60)
    print(line if isinstance(line, str) else json.dumps(line), flush=True)
sys.exit(int((home / 'code').read_text()))
'''


def said(text):
    return [dict(type='turn.started'), dict(type='item.completed', item=dict(type='agent_message', text=text)),
            dict(type='turn.completed', usage=dict(input_tokens=100, output_tokens=15))]


class CodexTests(unittest.TestCase):
    def setUp(self):
        self.folder = self.enterContext(workspace_temp())
        (self.folder / 'fake.py').write_text(FAKE)
        self.program = [sys.executable, str(self.folder / 'fake.py')]
        self.model = Codex('gpt-6.2-sol', self.program)

    def say(self, lines, code=0):
        (self.folder / 'say.json').write_text(json.dumps(lines))
        (self.folder / 'code').write_text(str(code))

    def seen(self):
        return json.loads((self.folder / 'seen.json').read_text())

    def test_answer_comes_from_a_program_that_may_do_nothing_else(self):
        self.say(['WARNING: something', *said('```json\n{"topics": []}\n```')])
        with patch.dict('os.environ', OPENAI_API_KEY='invented-key'):
            self.assertEqual(self.model.ask('правила', 'разговор', Request()), ({'topics': []}, 100, 15))
        seen = self.seen()
        self.assertTrue(seen['text'].startswith('правила') and seen['text'].endswith('разговор'))
        self.assertNotIn('разговор', ' '.join(seen['args']))
        for name in ('shell_tool', 'apps', 'plugins', 'browser_use', 'computer_use'):
            self.assertEqual(seen['args'][seen['args'].index(name) - 1], '--disable')
        self.assertIn('read-only', seen['args'])
        self.assertEqual((seen['files'], seen['key'], self.model.cost(100, 15)), ([], None, 0))

    def test_any_action_breaks_the_request_off(self):
        self.say([dict(type='item.started', item=dict(type='mcp_tool_call')), 'hang'])
        started = time.monotonic()
        with self.assertRaises(ModelError) as error:
            self.model.ask('', '', Request())
        self.assertEqual((error.exception.code, error.exception.retry), ('refused', False))
        self.assertLess(time.monotonic() - started, 20)

    def test_trouble_is_told_without_the_words_of_codex(self):
        for line, code in (('Error: Not logged in. Run `codex login`', 'no_login'),
                           (dict(type='error', message="You've hit your usage limit. Secret words"), 'limit'),
                           (dict(type='turn.failed', error=dict(message="The 'x' model is not supported")), 'no_model'),
                           ('error: unexpected argument', 'refused'), ('Secret words', 'unavailable')):
            with self.subTest(code=code):
                self.say([line], 1)
                with self.assertRaises(ModelError) as error:
                    self.model.ask('', '', Request())
                self.assertEqual(error.exception.code, code)
                self.assertNotIn('Secret', error.exception.message)
        with self.assertRaises(ModelError) as error:
            Codex('m', None).ask('', '', Request())
        self.assertEqual(error.exception.code, 'no_program')

    def test_stop_ends_the_program_at_once(self):
        self.say(['hang'])
        request, result = Request(), []

        def ask():
            try:
                self.model.ask('', '', request)
            except Stopped:
                result.append('stopped')
        thread = threading.Thread(target=ask)
        thread.start()
        while not (self.folder / 'hangs').exists() and thread.is_alive():
            time.sleep(.02)
        request.stop()
        thread.join(10)
        self.assertEqual(result, ['stopped'])

    def test_models_are_those_codex_shows(self):
        self.say(['warning', json.dumps(dict(models=[dict(slug='b', visibility='list'), dict(slug='x', visibility='hide'), dict(slug='a', visibility='list')]))])
        connections = Connections(options=Options(self.folder / 'minutes.json'))
        with patch.object(connections, 'find_codex', return_value=self.program):
            self.assertTrue(connections.learn())
            self.assertFalse(connections.learn())
            about = connections.describe('codex')
            self.assertEqual((about['models'], about['key'], about['place'], about['address']), (['b', 'a'], None, 'cloud', 'chatgpt.com'))
            connections.options.change(limit_usd=.0001)
            connections.allow(about, connections.open('codex', 'a'), 10 ** 6)  # A limit in money says nothing about a subscription.
        with patch.object(connections, 'find_codex', return_value=None):
            self.assertEqual(connections.describe('codex')['address'], '')
            self.assertFalse(connections.learn())

    def test_call_is_sent_once_and_only_when_it_has_ended(self):
        class Model:
            after_call = free = True
            style, asked = 'story', []

            def cost(self, *_):
                return 0

            def ask(self, rules, text, request):
                self.asked.append((rules, text))
                return dict(topics=[dict(title='Стойки', turn=0, items=[])]), 0, 0
        lock = threading.RLock()
        model, turns = Model(), {key: turn(key, 'слово ' * 300) for key in range(3)}
        keeper = Keeper(turns, lambda: 40, lambda *_: None, lambda *_: None, self.folder, Desk(lock))
        with lock:
            keeper.turn_on(model, dict(provider='codex', model='m', place='cloud', address='chatgpt.com'), True)
            self.assertEqual((keeper.take(), keeper.state(), keeper.update_now()), (None, 'later', False))
            keeper.finish()
            job = keeper.take()
        keeper.work(job)
        self.assertEqual((keeper.state(), len(model.asked), model.asked[0][0]), ('done', 1, STORY))
        turns[1] = turn(1, 'исправлено', 2)
        with lock:
            keeper.feed(1)
            self.assertEqual((keeper.take(), keeper.wanted(), keeper.state()), (None, False, 'done'))
            self.assertTrue(keeper.update_now())
            self.assertIsNotNone(keeper.take())

    def test_story_is_put_in_the_order_of_the_conversation(self):
        turns = {key: turn(key, f'слово {key}', key * 5) for key in range(6)}
        minutes = Minutes(turns)
        item = dict(answer=None, owner=None, due=None, cancelled_at=None)
        answer = dict(topics=[
            dict(title='Стойки', summary='Выбрали серые.', turn=0, items=[
                dict(item, kind='decision', text='Берём серые', turn=2, cancelled_at=5), dict(item, kind='point', text='Есть три места', turn=0),
                dict(item, kind='joke', text='Мимо', turn=1)]),
            dict(title='Склад', summary=None, turn=3, items=[
                dict(item, kind='question', text='Какая площадь?', turn=3, answer=dict(text='Сто метров', turn=4))])])
        minutes.replace(flat(answer), set(turns), Voices(turns))
        view = minutes.view()
        self.assertEqual([x['text'] for x in view], ['Стойки', 'Есть три места', 'Берём серые', 'Склад', 'Какая площадь?'])
        self.assertEqual([x['summary'] for x in view if x['kind'] == 'topic'], ['Выбрали серые.', None])
        self.assertEqual((view[2]['cancelled']['utterance'], view[4]['answer']['text']), (5, 'Сто метров'))
        again = Minutes(turns)
        again.restore(dict(source=json.loads(json.dumps(minutes.stored()))))
        self.assertEqual(again.view(), view)
        for broken in ({}, dict(topics=[dict(title='x')]), dict(topics=['x'])):
            with self.assertRaises(Rejected):
                flat(broken)

    def test_small_model_is_asked_little_and_takes_nothing_away(self):
        class Model:
            after_call, style = True, 'simple'

            def cost(self, *_):
                return 0

            def ask(self, rules, text, request):
                assert rules == SIMPLE and 'OLD' not in text
                return dict(topics=[dict(text='Стойки', turn=0)], points=[dict(text='Есть три места', turn=1)]), 0, 0
        lock = threading.RLock()
        turns = {key: turn(key, f'слово {key}', key * 5) for key in range(3)}
        keeper = Keeper(turns, lambda: 20, lambda *_: None, lambda *_: None, self.folder, Desk(lock))
        keeper.minutes.replace(dict(topics=[], questions=[], actions=[], decisions=[dict(text='OLD', turn=2)]), set(turns), Voices(turns))
        with lock:
            keeper.turn_on(Model(), dict(provider='ollama', model='m', place='local', address='x'), True)
            keeper.finish()
            job = keeper.take()
        keeper.work(job)
        self.assertEqual((keeper.state(), [(x['kind'], x['text']) for x in keeper.items]),
                         ('done', [('topic', 'Стойки'), ('point', 'Есть три места'), ('decision', 'OLD')]))


if __name__ == '__main__':
    unittest.main()
