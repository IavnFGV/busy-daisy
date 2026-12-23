"""Connections to the models against a server on this computer, and the storage of keys."""

from contextlib import suppress
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from contextlib import contextmanager
import json
import os
from pathlib import Path
import subprocess
import sys
import threading
import unittest
from unittest.mock import patch

from keys import Keys
from minutes_models import CHECK, ChatGpt, Claude, Connections, Gemini, ModelError, Ollama, Own, Request, Stopped, own_address
from minutes_options import Options
from test_session import workspace_temp


class Server(BaseHTTPRequestHandler):
    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        self.server.seen.append((self.path, dict(self.headers), body))
        reply = self.server.replies.pop(0)
        if reply == 'hang':
            self.server.entered.set()
            self.server.gate.wait(10)
            return
        code, data, headers = reply
        raw = data if isinstance(data, bytes) else json.dumps(data).encode()
        self.send_response(code)
        for name, value in headers.items():
            self.send_header(name, value)
        self.send_header('Content-Length', str(len(raw)))
        self.end_headers()
        with suppress(OSError):
            self.wfile.write(raw)

    def log_message(self, *args):
        pass


def said(text, finish='STOP'):
    return 200, dict(candidates=[dict(finishReason=finish, content=dict(parts=[dict(text='мысль', thought=True), dict(text=text)]))],
                     usageMetadata=dict(promptTokenCount=100, candidatesTokenCount=10, thoughtsTokenCount=5)), {}


def claude_said(text, why='end_turn'):
    return 200, dict(content=[dict(type='thinking', thinking=''), dict(type='text', text=text)], stop_reason=why,
                     usage=dict(input_tokens=100, output_tokens=15)), {}


def gpt_said(text, status='completed', kind='output_text'):
    part = dict(type=kind, text=text) if kind == 'output_text' else dict(type=kind, refusal=text)
    return 200, dict(status=status, output=[dict(type='reasoning', summary=[]), dict(type='message', content=[part])],
                     usage=dict(input_tokens=100, output_tokens=15)), {}


def own_said(text, why='stop'):
    return 200, dict(choices=[dict(finish_reason=why, message=dict(content=text))], usage=dict(prompt_tokens=100, completion_tokens=15)), {}


class ModelTests(unittest.TestCase):
    def setUp(self):
        self.server = ThreadingHTTPServer(('127.0.0.1', 0), Server)
        self.server.daemon_threads = True
        self.server.seen, self.server.replies = [], []
        self.server.gate, self.server.entered = threading.Event(), threading.Event()
        threading.Thread(target=self.server.serve_forever, kwargs=dict(poll_interval=0.02), daemon=True).start()
        self.addCleanup(self.server.server_close)
        self.addCleanup(self.server.shutdown)
        self.addCleanup(self.server.gate.set)
        base = f'http://127.0.0.1:{self.server.server_port}'
        self.enterContext(patch.object(Gemini, 'base', base))
        for kind in (Ollama, Claude, ChatGpt):
            self.enterContext(patch.object(kind, 'base', base))
        self.base = base
        self.enterContext(patch.dict(os.environ, dict(no_proxy='127.0.0.1')))
        self.gemini = Gemini('gemini-3.8-flash', lambda: 'invented-key')

    def trouble(self, model, *replies):
        self.server.replies = list(replies)
        with self.assertRaises(ModelError) as caught:
            model.ask('правила', 'текст', Request())
        return caught.exception

    def test_gemini(self):
        self.server.replies = [said('{"changes": []}')]
        self.assertEqual(self.gemini.ask('правила', 'текст', Request()), (dict(changes=[]), 100, 15))
        path, headers, body = self.server.seen[0]
        self.assertEqual((path, headers['X-Goog-Api-Key']), ('/v1beta/models/gemini-3.8-flash:generateContent', 'invented-key'))
        self.assertEqual(body['contents'][0]['parts'][0]['text'], 'текст')
        self.assertAlmostEqual(self.gemini.cost(100, 15), 0.00013125)
        self.assertIsNone(Gemini('other', None).cost(1, 1))
        error = dict(error=dict(message='invented-key текст', details=[dict(reason='API_KEY_INVALID')]))
        for reply, code, retry in (
                ((400, error, {}), 'key_rejected', False), ((403, {}, {}), 'key_rejected', False), ((404, b'x', {}), 'no_model', False),
                ((429, {}, {'Retry-After': '7'}), 'limit', True), ((503, {}, {}), 'unavailable', True),
                ((400, dict(error=[]), {}), 'refused', False), ((302, {}, {'Location': '/other'}), 'refused', False),
                ((200, b'<html>', {}), 'bad_answer', True), ((200, [], {}), 'bad_answer', True),
                ((200, dict(candidates=[]), {}), 'bad_answer', True), (said('{"changes": ['), 'bad_answer', True),
                (said('[]'), 'bad_answer', True), (said('{}', 'MAX_TOKENS'), 'bad_answer', True)):
            with self.subTest(reply=reply):
                found = self.trouble(self.gemini, reply)
                self.assertEqual((found.code, found.retry), (code, retry))
                self.assertNotIn('invented-key', str(found))
        self.assertEqual(found.tokens, (100, 15))  # an unusable answer is paid for too
        self.assertFalse([path for path, *_ in self.server.seen if path == '/other'])
        self.assertEqual(self.trouble(Gemini('m', lambda: None)).code, 'no_key')

    def test_ollama_stays_on_this_computer(self):
        model = Ollama('qwen3.5:9b')
        self.assertEqual(self.trouble(model, (200, dict(remote_host='https://ollama.com'), {})).code, 'not_local')
        answer = 200, dict(message=dict(content='{"changes": []}'), done_reason='stop', prompt_eval_count=9, eval_count=3), {}
        self.server.replies = [(200, {}, {}), answer, answer]
        with patch.dict(os.environ, dict(http_proxy='http://127.0.0.1:1', no_proxy='')):
            for size in (10, 20_000):
                self.assertEqual(model.ask('правила', 'я' * size, Request()), (dict(changes=[]), 9, 3))
        self.assertEqual([body['options']['num_ctx'] for path, _, body in self.server.seen if path == '/api/chat'], [8192, 16384])
        with self.assertRaises(ModelError) as long:
            model.ask('', 'я' * 70_000, Request())
        self.assertEqual((long.exception.code, long.exception.retry), ('too_long', False))
        self.assertEqual(self.trouble(model, (404, {}, {})).code, 'no_model')
        with patch.object(Ollama, 'base', 'http://127.0.0.1:1'):
            error = self.trouble(model)
            self.assertEqual((error.code, error.retry), ('unavailable', True))
            self.assertIn('Ollama не отвечает', error.message)

    def test_waiting_can_be_broken_off(self):
        self.server.replies = ['hang']
        request, result = Request(), []

        def ask():
            try:
                self.gemini.ask('правила', 'текст', request)
            except Exception as error:
                result.append(type(error))

        thread = threading.Thread(target=ask, daemon=True)
        thread.start()
        self.assertTrue(self.server.entered.wait(5))
        request.stop()
        thread.join(2)
        self.assertEqual(result, [Stopped])
        with patch.object(Gemini, 'timeout', 0.3):
            self.assertEqual(self.trouble(self.gemini, 'hang').code, 'timeout')
        with self.assertRaises(Stopped):
            self.gemini.ask('правила', 'текст', request)

    def test_connections_show_where_the_text_goes(self):
        keys = Keys()
        keys.set('gemini', 'invented-key', remember=False)
        connections = Connections(keys)
        self.assertEqual({item['id']: (item['place'], item['key']) for item in connections.state()},
                         dict(gemini=('cloud', 'memory'), claude=('cloud', 'none'), chatgpt=('cloud', 'none'),
                              codex=('cloud', None), ollama=('local', None), own=('cloud', 'optional')))
        self.assertNotIn('invented-key', repr(vars(connections.open('gemini', 'm'))))
        self.assertTrue(connections.valid_model('qwen3.5:9b'))
        for name in ('', '../x', 'a b', 'a?key=1', None, 'a' * 101):
            self.assertFalse(connections.valid_model(name))


    def troubles(self, model, *rows):
        for reply, code, retry in rows:
            with self.subTest(reply=reply):
                found = self.trouble(model, reply)
                self.assertEqual((found.code, found.retry), (code, retry))
                self.assertNotIn('invented-key', str(found))
                self.assertNotIn('текст', str(found))

    def test_claude(self):
        model = Claude('claude-opus-5-5', lambda: 'invented-key')
        self.server.replies = [claude_said('```json\n{"changes": []}\n```')]
        self.assertEqual(model.ask('правила', 'текст', Request()), (dict(changes=[]), 100, 15))
        path, headers, body = self.server.seen[0]
        self.assertEqual((path, headers['X-Api-Key'], headers['Anthropic-Version']), ('/v1/messages', 'invented-key', '2026-10-21'))
        self.assertEqual((body['system'], body['messages']), ('правила', [dict(role='user', content='текст')]))
        self.assertFalse({'temperature', 'thinking', 'fallbacks'} & set(body))
        self.assertAlmostEqual(model.cost(100, 15), 0.0007)
        self.assertEqual([round(Claude('claude-haiku-5-5', None).cost(size, 0), 6) for size in (100_000, 200_000)], [0.01, 0.1])
        self.assertIsNone(Claude('claude-unknown', None).cost(1, 1))
        limit = dict(error=dict(type='rate_limit_error', message='invented-key', details=dict(error_code='enforced_spend_limit_reached')))
        self.troubles(model, (claude_said('{}', 'max_tokens'), 'bad_answer', True), (claude_said('', 'refusal'), 'refused', False),
                      ((200, dict(content=None), {}), 'bad_answer', True), ((401, {}, {}), 'key_rejected', False), ((402, {}, {}), 'no_money', False),
                      ((429, limit, {}), 'no_money', False), ((429, {}, {}), 'limit', True), ((529, {}, {}), 'unavailable', True))

    def test_chatgpt(self):
        model = ChatGpt('gpt-6.2-sol', lambda: 'invented-key')
        self.server.replies = [gpt_said('{"changes": []}')]
        self.assertEqual(model.ask('правила', 'текст', Request()), (dict(changes=[]), 100, 15))
        path, headers, body = self.server.seen[0]
        self.assertEqual((path, headers['Authorization']), ('/v1/responses', 'Bearer invented-key'))
        self.assertEqual((body['store'], body['service_tier'], body['prompt_cache_options']), (False, 'default', dict(mode='explicit')))
        self.assertEqual([row['content'] for row in body['input']], ['правила', 'текст'])
        self.assertAlmostEqual(model.cost(100, 15), 0.00035)
        self.assertAlmostEqual(model.cost(300_000, 1000), 1.215)
        self.troubles(model, (gpt_said('{', 'incomplete'), 'bad_answer', True), (gpt_said('нет', kind='refusal'), 'refused', False),
                      ((429, dict(error=dict(code='credit_balance_exhausted', type='insufficient_quota')), {}), 'no_money', False),
                      ((400, dict(error=dict(code='context_length_exceeded')), {}), 'too_long', False), ((404, {}, {}), 'no_model', False),
                      ((302, {}, {'Location': '/other'}), 'refused', False))

    def test_own_server(self):
        model = Own('home/model', lambda: None, self.base + '/v1', 'local')
        self.server.replies = [(400, dict(error='response_format'), {}), own_said('<think>мысль</think>\n{"changes": []}'), own_said('{}')]
        self.assertEqual(model.ask('правила', 'текст', Request()), (dict(changes=[]), 100, 15))
        self.assertEqual(model.ask('правила', 'текст', Request())[0], {})
        self.assertEqual(['response_format' in body for *_, body in self.server.seen], [True, False, False])
        self.assertTrue(all(path == '/v1/chat/completions' and 'Authorization' not in headers for path, headers, _ in self.server.seen))
        self.assertIsNone(model.cost(1, 1))
        model.key = lambda: 'invented-key'
        self.troubles(model, (own_said('{}', 'length'), 'bad_answer', True), ((401, {}, {}), 'key_rejected', False), ((404, {}, {}), 'no_model', False),
                      ((307, {}, {'Location': self.base + '/other'}), 'refused', False), ((200, dict(choices=[]), {}), 'bad_answer', True))
        self.assertEqual(self.server.seen[-1][1]['Authorization'], 'Bearer invented-key')
        self.assertFalse([path for path, *_ in self.server.seen if path == '/other'])

    def test_near_address_must_really_be_near(self):
        port = self.server.server_port
        with patch.dict(os.environ, dict(http_proxy='http://127.0.0.1:1', no_proxy='')):  # never through a proxy
            self.server.replies = [own_said('{}')]
            Own('m', lambda: None, f'http://localhost:{port}/v1', 'network').ask('правила', 'текст', Request())
        before = len(self.server.seen)
        for found in ('cloud', 'network'):
            with patch('minutes_models.nearness', return_value=found):
                error = self.trouble(Own('m', lambda: 'invented-key', f'http://localhost:{port}/v1', 'local'))
                self.assertEqual((error.code, error.retry), ('not_local', False))
        self.assertEqual(len(self.server.seen), before)

    def test_addresses(self):
        for text, expected in (
                ('http://localhost:1234', ('http://localhost:1234/v1', 'local')), (' http://127.0.0.1:1/v1/ ', ('http://127.0.0.1:1/v1', 'local')),
                ('http://[::1]:8080/v1', ('http://[::1]:8080/v1', 'local')), ('http://192.168.1.5:8000/api', ('http://192.168.1.5:8000/api', 'network')),
                ('http://homeserver:8000/v1/chat/completions', ('http://homeserver:8000/v1', 'network')), ('http://box.local', ('http://box.local/v1', 'network')),
                ('HTTPS://Models.Example.com/v1', ('https://models.example.com/v1', 'cloud')), ('https://10.0.0.2/v1', ('https://10.0.0.2/v1', 'network')),
                ('https://localhost.example.com', ('https://localhost.example.com/v1', 'cloud'))):
            with self.subTest(text=text):
                self.assertEqual(own_address(text), expected)
        for text in ('', 'localhost:1234', 'ftp://localhost', 'http://example.com/v1', 'http://8.8.8.8', 'http://172.32.0.1', 'http://127.1:80',
                     'http://localhost.example.com', 'http://user:secret@localhost', 'http://localhost?key=1', 'http://localhost#x', 'http://a b',
                     'http://example.com\\@localhost', 'http://localhost:99999', 'http://[::1', 'https://', 'http://0.0.0.0', 'http://дом'):
            with self.subTest(text=text), self.assertRaises(ValueError) as refused:
                own_address(text)
            self.assertNotIn('secret', str(refused.exception))

    def test_unsure_only_after_sending(self):
        request = Request()
        with patch.object(Gemini, 'base', 'http://127.0.0.1:1'), self.assertRaises(ModelError):
            self.gemini.ask('правила', 'текст', request)
        self.assertFalse(request.unsure)
        self.server.replies = [(503, {}, {}), 'hang']
        with self.assertRaises(ModelError):
            self.gemini.ask('правила', 'текст', request)
        with patch.object(Gemini, 'timeout', 0.3), self.assertRaises(ModelError):
            self.gemini.ask('правила', 'текст', request)
        self.assertTrue(request.unsure)

    def test_server_trouble_after_sending_may_be_billed(self):
        for code, unsure in ((408, True), (500, True), (502, True), (504, True), (400, False), (401, False), (429, False)):
            request = Request()
            self.server.replies = [(code, {}, {})]
            with self.subTest(code=code), self.assertRaises(ModelError):
                self.gemini.ask('правила', 'текст', request)
            self.assertEqual(request.unsure, unsure, code)

    def test_held_request_is_not_sent_again(self):
        model, request = Own('m', lambda: None, self.base + '/v1', 'local'), Request()
        self.server.replies = [(400, {}, {}), own_said('{}')]
        request.held = True
        with self.assertRaises(Stopped):
            model.ask('правила', 'текст', request)
        self.assertEqual(len(self.server.seen), 1)
        request.held = False
        self.assertEqual(model.ask('правила', 'текст', request)[0], {})

    def test_nothing_is_cached_so_one_price_is_right(self):
        self.server.replies = [claude_said('{}'), gpt_said('{}')]
        Claude('claude-opus-5-5', lambda: 'invented-key').ask('правила', 'текст', Request())
        ChatGpt('gpt-6.2-sol', lambda: 'invented-key').ask('правила', 'текст', Request())
        self.assertNotIn('cache_control', json.dumps(self.server.seen[0][2]))
        self.assertEqual(self.server.seen[1][2]['prompt_cache_options'], dict(mode='explicit'))
        self.assertNotIn('breakpoint', json.dumps(self.server.seen[1][2]))

    def test_key_of_own_server_stays_with_its_address(self):
        connections = Connections()
        connections.choose('own', 'm', 'http://127.0.0.1:1/v1')
        connections.keys.set(connections.key_name('own'), 'invented-key', False)
        old = connections.open('own', 'm')
        self.assertEqual(old.key(), 'invented-key')
        connections.choose('own', 'm2', 'http://127.0.0.1:1/api')
        self.assertEqual(connections.open('own', 'm2').key(), 'invented-key')
        connections.choose('own', 'm', 'https://example.com/v1')
        self.assertIsNone(connections.open('own', 'm').key())
        connections.keys.set(connections.key_name('own'), 'another-key', False)
        self.assertIsNone(old.key())
        self.assertEqual(connections.describe('own')['place'], 'cloud')
        connections.choose('own', 'big:cloud', 'http://localhost:11434/v1')
        self.assertEqual(connections.describe('own')['place'], 'cloud')
        connections.choose('own', None, None)
        self.assertEqual((connections.describe('own')['address'], connections.describe('own')['model']), ('', ''))

    def test_check_sends_nothing_of_the_call(self):
        connections = Connections()
        connections.options.change(limit_usd=1)
        about = connections.describe('claude')
        self.server.replies = [claude_said('{"ok": true}')]
        model = Claude(about['model'], lambda: 'invented-key')
        result = connections.check(about, model, Request())
        self.assertEqual((result['state'], result['message']), ('ok', None))
        self.assertEqual(self.server.seen[0][2]['system'], CHECK)
        self.assertAlmostEqual(connections.options.state()['spent_usd'], 0.0007)
        self.server.replies = [(401, dict(error=dict(message='invented-key')), {})]
        self.assertEqual(connections.check(about, model, Request())['message'], 'Anthropic не принял ключ.')
        connections.options.change(limit_usd=0.0001)
        self.assertIn('Потолок', connections.check(about, model, Request())['message'])
        self.assertEqual(len(self.server.seen), 2)


class OptionTests(unittest.TestCase):
    def setUp(self):
        self.path = self.enterContext(workspace_temp()) / 'new' / 'minutes.json'
        self.month = '2026-12'
        self.options = self.open()

    def open(self):
        return Options(self.path, lambda: self.month)

    def test_spending_survives_a_restart_and_starts_again_next_month(self):
        self.options.change(limit_usd=2, detail='full')
        for usd in (0.5, None, 0.25):
            self.options.spend(usd)
        state = self.open().state()
        self.assertEqual(state, dict(every_s=120, detail='full', limit_usd=2, spent_usd=0.75, unpriced=1))
        self.month = '2027-01'
        self.assertEqual((self.options.state()['spent_usd'], self.options.state()['limit_usd']), (0, 2))
        self.options.spend(0.1)
        self.assertEqual((self.open().state()['spent_usd'], self.open().state()['unpriced']), (0.1, 0))
        self.assertFalse(list(self.path.parent.glob('*.part')))

    def test_expense_at_the_turn_of_the_month_is_not_lost(self):
        self.options.spend(1)
        for turn in range(1, 5):
            path = self.path.with_name(f'{turn}.json')
            path.write_text(self.path.read_text(encoding='utf-8'), encoding='utf-8')
            calls = iter(['2026-12'] * turn)
            options = Options(path, lambda: next(calls, '2027-01'))
            options.spend(0.25)
            with self.subTest(turn=turn):
                options.month = lambda: '2027-01'
                self.assertIn(options.state()['spent_usd'], (0, 0.25))
                found = json.loads(path.read_text(encoding='utf-8'))
                self.assertIn((found['month'], found['spent_usd']), (('2026-12', 1.25), ('2027-01', 0.25)))

    def test_numbers_fit_the_contract(self):
        self.options.change(every_s=120.0, unpriced=10 ** 9, month=self.month)
        self.options.spend(None)
        state = self.options.state()
        self.assertEqual((type(state['every_s']), state['every_s'], state['unpriced']), (int, 120, 10 ** 9))
        for text in ('{"unpriced": -1}', '{"unpriced": 3000000000}', '{"unpriced": 1.0}', '{"spent_usd": 1%s}' % ('0' * 400)):
            self.path.write_text(text, encoding='utf-8')
            with self.subTest(text=text[:30]):
                self.assertIsNone(self.options.state()['spent_usd'])

    def test_failed_write_loses_neither_the_file_nor_the_money(self):
        self.options.spend(1)
        with patch('minutes_options.os.fsync', side_effect=OSError), self.assertRaises(OSError):
            self.options.spend(0.5)
        self.assertEqual((self.open().state()['spent_usd'], self.options.state()['spent_usd']), (1, 1.5))
        self.options.spend(0.25)
        self.assertEqual(self.open().state()['spent_usd'], 1.75)

    def test_unreadable_file_is_not_zero(self):
        connections = Connections(options=self.options)
        cloud, model = dict(place='cloud'), Claude('claude-opus-5-5', None)
        self.options.spend(1)
        for text in ('{', '[]', '{"spent_usd": -1}', '{"limit_usd": "2"}', '{"spent_usd": NaN}'):
            self.path.write_text(text, encoding='utf-8')
            self.assertIsNone(self.options.state()['spent_usd'])
            with self.assertRaises(ModelError) as refused:
                connections.allow(cloud, model, 10)
            self.assertEqual(refused.exception.code, 'spending_unknown')
            with self.assertRaises(ValueError):
                self.options.change(detail='full')
        connections.allow(dict(place='local'), model, 10)
        self.options.change(fresh=True, limit_usd=3)
        self.assertEqual((self.options.state()['limit_usd'], self.options.state()['spent_usd']), (3, 0))

    def test_limit(self):
        connections = Connections(options=self.options)
        cloud, model = dict(place='cloud'), Claude('claude-opus-5-5', None)
        unknown = Own('m', None, 'https://example.com/v1', 'cloud')
        connections.allow(cloud, unknown, 10)
        self.options.change(limit_usd=1)
        connections.paid(dict(place='local'), 5)
        connections.paid(cloud, 0.9)
        connections.allow(cloud, model, 40_000)
        for asked, size, code in ((model, 60_000, 'budget'), (unknown, 10, 'unknown_price')):
            with self.assertRaises(ModelError) as refused:
                connections.allow(cloud, asked, size)
            self.assertEqual((refused.exception.code, refused.exception.retry), (code, False))
        connections.allow(dict(place='network'), unknown, 10)

    def test_two_copies_choose_at_once(self):
        first, second = Connections(options=self.options), Connections(options=self.open())
        alone = first.options.alone

        @contextmanager
        def late():
            second.choose('gemini', 'gemini-other')  # Just before the first one gets the file.
            with alone():
                yield

        with patch.object(first.options, 'alone', late):
            first.choose('claude', 'claude-sonnet-5-5')
        self.assertEqual([first.describe(name)['model'] for name in ('gemini', 'claude')], ['gemini-other', 'claude-sonnet-5-5'])

    def test_two_copies_lose_nothing(self):
        child = ('import sys; from pathlib import Path; from minutes_options import Options; '
                 'o = Options(Path(sys.argv[1]), lambda: "2026-12")\nfor _ in range(25): o.spend(0.01)')
        copies = [subprocess.Popen([sys.executable, '-B', '-c', child, str(self.path)], cwd=Path(__file__).parent) for _ in range(3)]
        self.assertEqual([copy.wait(60) for copy in copies], [0, 0, 0])
        self.assertAlmostEqual(self.options.state()['spent_usd'], 0.75)


class KeyTests(unittest.TestCase):
    def test_key_is_never_readable_on_disk(self):
        with workspace_temp() as folder:
            path = folder / 'new' / 'keys.json'
            keys = Keys(path)
            self.assertEqual((keys.state('gemini'), keys.get('gemini')), ('none', None))
            keys.set('gemini', 'invented-key', remember=False)
            self.assertEqual((keys.state('gemini'), keys.get('gemini'), path.exists()), ('memory', 'invented-key', False))
            if os.name == 'nt':
                keys.set('gemini', 'invented-key', remember=True)
                self.assertEqual((keys.state('gemini'), Keys(path).get('gemini')), ('saved', 'invented-key'))
                self.assertNotIn(b'invented-key', path.read_bytes())
                path.write_text('{"gemini": "AAAA"}', encoding='utf-8')
                self.assertIsNone(Keys(path).get('gemini'))
            keys.set('gemini', None, remember=False)
            self.assertEqual((keys.state('gemini'), Keys(path).state('gemini')), ('none', 'none'))
            path.parent.mkdir(exist_ok=True)
            path.write_text('[', encoding='utf-8')
            self.assertEqual(keys.state('gemini'), 'none')


if __name__ == '__main__':
    unittest.main()
