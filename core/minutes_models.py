"""Connections to the models that keep the minutes. Only text goes in, JSON and the number of tokens come out.

Nothing here runs until the user turns the minutes on. Errors carry no answers, requests or keys.
"""

from contextlib import suppress
import http.client
import json
import re
import socket
import threading
import urllib.error
import urllib.request
from urllib.parse import quote

from keys import Keys


ANSWER_MAX = 8 << 20


class ModelError(Exception):
    """`retry` tells if the same request may work later without the user."""

    def __init__(self, code, message, retry=True, after=0, tokens=(0, 0)):
        super().__init__(message)
        self.code, self.message, self.retry, self.after, self.tokens = code, message, retry, after, tokens


class Stopped(Exception):
    pass


class Request:
    """One exchange that another thread can break off."""

    def __init__(self):
        self.lock = threading.Lock()
        self.stopped = False
        self.sock = None

    def stop(self):
        with self.lock:
            self.stopped = True
            self.cut()

    def use(self, sock):
        with self.lock:
            self.sock = sock
            if self.stopped:
                self.cut()
                raise Stopped

    def cut(self):
        if self.sock:
            # On Windows only closing the handle itself wakes the thread that waits for an answer.
            with suppress(OSError, ValueError):
                socket.socket.shutdown(self.sock, socket.SHUT_RDWR)
            with suppress(OSError, ValueError):
                socket.close(self.sock.detach())
            self.sock = None

    def check(self):
        if self.stopped:
            raise Stopped


def opener(request, local):
    """Proxies of the system are respected for the internet, but a local address is always opened directly."""

    def make(kind):
        class Connection(kind):
            def connect(self):
                request.check()
                super().connect()
                request.use(self.sock)

        return Connection

    class Http(urllib.request.HTTPHandler):
        def http_open(self, req):
            return self.do_open(make(http.client.HTTPConnection), req)

    class Https(urllib.request.HTTPSHandler):
        def https_open(self, req):
            return self.do_open(make(http.client.HTTPSConnection), req)

    class NoRedirect(urllib.request.HTTPRedirectHandler):
        def redirect_request(self, *args):
            return None  # The key and the text must not follow to another address.

    return urllib.request.build_opener(Http, Https, NoRedirect, *([urllib.request.ProxyHandler({})] if local else []))


def post(request, url, body, headers, timeout, local=False):
    """Returns the decoded JSON. The time limit covers the whole exchange."""
    late = threading.Event()

    def expire():
        late.set()
        request.stop()

    timer = threading.Timer(timeout, expire)
    timer.daemon = True
    timer.start()
    try:
        data = json.dumps(body, ensure_ascii=False).encode()
        call = urllib.request.Request(url, data, {'Content-Type': 'application/json', **headers})
        with opener(request, local).open(call, timeout=timeout + 5) as response:
            raw = response.read(ANSWER_MAX + 1)
        request.check()
        if len(raw) > ANSWER_MAX:
            raise ValueError
        result = json.loads(raw)
        if not isinstance(result, dict):
            raise ValueError
        return result
    except urllib.error.HTTPError:
        raise
    except Exception as error:
        if late.is_set():
            raise ModelError('timeout', 'Модель не ответила вовремя.') from None
        if request.stopped:
            raise Stopped from None
        if isinstance(error, ValueError):
            raise bad_answer() from None
        raise ModelError('unavailable', f'Нет связи с моделью ({type(error).__name__}).') from None
    finally:
        timer.cancel()


def bad_answer(tokens=(0, 0)):
    return ModelError('bad_answer', 'Модель ответила неразборчиво.', tokens=tokens)


def answer_json(text, tokens):
    try:
        data = json.loads(text)
    except (TypeError, ValueError):
        raise bad_answer(tokens) from None
    if not isinstance(data, dict):
        raise bad_answer(tokens)
    return data, *tokens


def count(value):
    return value if isinstance(value, int) else 0


def details(error):
    """Reads only the machine part of an error: its message may repeat the request."""
    try:
        return json.loads(error.read(1 << 16))['error'], error.headers
    except Exception:
        return {}, error.headers
    finally:
        error.close()


class Gemini:
    address = 'generativelanguage.googleapis.com'
    base = f'https://{address}'
    timeout = 120
    # Dollars for a million tokens in and out, as of 16 December 2026.
    prices = {'gemini-3.8-flash': (0.75, 3.75)}

    def __init__(self, model, key):
        """`key` is a function, so that a key is never kept in the object or shown with it."""
        self.model, self.key = model, key

    def cost(self, tokens_in, tokens_out):
        price = self.prices.get(self.model)
        return price and (tokens_in * price[0] + tokens_out * price[1]) / 1e6

    def ask(self, rules, text, request):
        key = self.key()
        if not key:
            raise ModelError('no_key', 'Нет ключа Gemini.', retry=False)
        body = dict(systemInstruction=dict(parts=[dict(text=rules)]), contents=[dict(role='user', parts=[dict(text=text)])],
                    generationConfig=dict(temperature=0, maxOutputTokens=16384, responseMimeType='application/json',
                                          thinkingConfig=dict(thinkingLevel='low')))
        try:
            data = post(request, f'{self.base}/v1beta/models/{quote(self.model, safe='')}:generateContent', body, {'x-goog-api-key': key}, self.timeout)
        except urllib.error.HTTPError as error:
            raise self.refusal(error) from None
        tokens = 0, 0
        try:
            usage = data.get('usageMetadata') or {}
            tokens = count(usage.get('promptTokenCount')), count(usage.get('candidatesTokenCount')) + count(usage.get('thoughtsTokenCount'))
            reply = data['candidates'][0]
            whole = reply.get('finishReason') == 'STOP'
            answer = ''.join(part.get('text', '') for part in reply['content']['parts'] if not part.get('thought'))
        except (KeyError, IndexError, TypeError, AttributeError):
            raise bad_answer(tokens) from None
        if not whole:
            raise bad_answer(tokens)
        return answer_json(answer, tokens)

    def refusal(self, error):
        info, headers = details(error)
        reasons = {d.get('reason') for d in info.get('details', []) if isinstance(d, dict)} if isinstance(info, dict) else set()
        if error.code in (401, 403) or 'API_KEY_INVALID' in reasons:
            return ModelError('key_rejected', 'Google не принял ключ.', retry=False)
        if error.code == 404:
            return ModelError('no_model', 'У Google нет такой модели.', retry=False)
        if error.code == 429:
            after = headers.get('Retry-After', '')
            return ModelError('limit', 'Исчерпан лимит запросов или денег у Google.', after=int(after) if after.isdecimal() else 0)
        if error.code == 408 or error.code >= 500:
            return ModelError('unavailable', f'Google временно не отвечает ({error.code}).')
        return ModelError('refused', f'Google отклонил запрос ({error.code}).', retry=False)


class Ollama:
    address = '127.0.0.1:11434'
    base = f'http://{address}'
    timeout = 300
    contexts = (8192, 16384, 32768)
    answer = 4096

    def __init__(self, model, key=None):
        self.model = model
        self.checked = False

    def cost(self, tokens_in, tokens_out):
        return 0

    def post(self, request, path, body, more=0):
        try:
            return post(request, f'{self.base}{path}', body, {}, self.timeout + more, local=True)
        except urllib.error.HTTPError as error:
            error.close()
            if error.code == 404:
                raise ModelError('no_model', 'В Ollama нет такой модели.', retry=False) from None
            raise ModelError('unavailable', f'Ollama не справилась ({error.code}).') from None
        except ModelError as error:
            if error.code == 'unavailable':
                error.message = 'Ollama не отвечает. Запустите её заново, протокол продолжится сам.'
            raise

    def ask(self, rules, text, request):
        if not self.checked:
            # Ollama can pass requests on to its own cloud. Such a model is not "this computer".
            about = self.post(request, '/api/show', dict(model=self.model))
            if about.get('remote_host') or about.get('remote_model') or self.model.endswith('cloud'):
                raise ModelError('not_local', 'Эта модель Ollama работает в облаке, а не на этом компьютере.', retry=False)
            self.checked = True
        # Ollama cuts a long request silently, so ask for enough room. Russian takes at least two characters a token.
        need = (len(rules) + len(text)) // 2 + self.answer
        room = next((size for size in self.contexts if size >= need), None)
        if room is None:
            raise ModelError('too_long', 'Разговор слишком длинный для модели на этом компьютере.', retry=False)
        data = self.post(request, '/api/chat', dict(
            model=self.model, stream=False, think=False, format='json', keep_alive='10m',
            messages=[dict(role='system', content=rules), dict(role='user', content=text)],
            options=dict(temperature=0, num_ctx=room, num_predict=self.answer)),
            more=len(text) // 15)  # An hour of talk takes a laptop many minutes.
        message = data.get('message')
        tokens = count(data.get('prompt_eval_count')), count(data.get('eval_count'))
        if data.get('done_reason') != 'stop' or not isinstance(message, dict):
            raise bad_answer(tokens)
        return answer_json(message.get('content'), tokens)


class Connections:
    """The models the user can choose from."""

    step_s = 120
    kinds = dict(gemini=(Gemini, 'Gemini', 'cloud', 'gemini-3.8-flash'), ollama=(Ollama, 'Ollama', 'local', 'qwen3.5:9b'))

    def __init__(self, keys=None):
        self.keys = keys or Keys()

    def state(self):
        return [dict(id=kind, name=name, place=place, address=connection.address, model=model,
                     key=self.keys.state(kind) if place == 'cloud' else None)
                for kind, (connection, name, place, model) in self.kinds.items()]

    def describe(self, provider):
        return next((item for item in self.state() if item['id'] == provider), None)

    def valid_model(self, model):
        return isinstance(model, str) and re.fullmatch(r'[A-Za-z0-9][A-Za-z0-9._:/-]{0,99}', model) and '..' not in model

    def open(self, provider, model):
        return self.kinds[provider][0](model, lambda: self.keys.get(provider))
