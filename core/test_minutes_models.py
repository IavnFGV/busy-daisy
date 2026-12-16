"""Connections to the models against a server on this computer, and the storage of keys."""

from contextlib import suppress
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
import threading
import unittest
from unittest.mock import patch

from keys import Keys
from minutes_models import Connections, Gemini, ModelError, Ollama, Request, Stopped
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
        self.enterContext(patch.object(Ollama, 'base', base))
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
                         dict(gemini=('cloud', 'memory'), ollama=('local', None)))
        self.assertNotIn('invented-key', repr(vars(connections.open('gemini', 'm'))))
        self.assertTrue(connections.valid_model('qwen3.5:9b'))
        for name in ('', '../x', 'a b', 'a?key=1', None, 'a' * 101):
            self.assertFalse(connections.valid_model(name))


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
