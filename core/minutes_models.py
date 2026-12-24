"""Connections to the models that keep the minutes. Only text goes in, JSON and the number of tokens come out.

Nothing here runs until the user turns the minutes on. Errors carry no answers, requests or keys.
"""

from contextlib import suppress
import http.client
import ipaddress
import json
import os
from pathlib import Path
import re
import shutil
import socket
import ssl
import subprocess
import tempfile
import threading
import time
import urllib.error
import urllib.request
from urllib.parse import quote, urlsplit

from file_process import job_for
from keys import Keys
from minutes_options import Options
from words import say


ANSWER_MAX = 8 << 20
# The question of "check the connection". Nothing of a call is in it.
CHECK = 'This is a check of the connection. Return the JSON object {"ok": true} and nothing else.'
CHECK_TEXT = 'Return the JSON object now.'


class ModelError(Exception):
    """`retry` tells if the same request may work later without the user."""

    def __init__(self, code, message, retry=True, after=0, tokens=(0, 0), raw=None):
        super().__init__(message)
        self.code, self.message, self.retry, self.after, self.tokens = code, message, retry, after, tokens
        self.raw = raw  # What the model said, for the log of this computer only.


class Stopped(Exception):
    pass


class Request:
    """One exchange that another thread can break off."""

    def __init__(self):
        self.lock = threading.Lock()
        self.stopped = False
        self.sock = self.kill = None
        self.sent = self.held = False  # Held: what is on its way may finish, but nothing more may be sent.
        self.unsure = False  # It was sent and no clear answer came, so it may still have to be paid for.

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
            self.sent = True

    def run(self, kill):
        """The answer comes from a program on this computer; `kill` ends it."""
        with self.lock:
            if self.stopped:
                raise Stopped
            self.kill, self.sent = kill, True

    def cut(self):
        if self.kill:
            self.kill()
            self.kill = None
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


HOME = [ipaddress.ip_network(net) for net in ('10.0.0.0/8', '172.16.0.0/12', '192.168.0.0/16', '169.254.0.0/16', 'fc00::/7', 'fe80::/10')]
HOME_NAMES = ('.local', '.lan', '.home.arpa', '.internal')


def nearness(address):
    """Where an IP address is: on this computer, in the home network, or anywhere else."""
    ip = ipaddress.ip_address(address.partition('%')[0])
    ip = getattr(ip, 'ipv4_mapped', None) or ip
    return 'local' if ip.is_loopback else 'network' if any(ip.version == net.version and ip in net for net in HOME) else 'cloud'


def own_address(text):
    """The clean address of a server and its place. Raises ValueError with words for the user."""
    text = text.strip().rstrip('/').removesuffix('/chat/completions')
    if len(text) > 300 or not re.fullmatch(r'https?://[!-~]+', text, re.IGNORECASE) or re.search(r'[?#@\\%]', text):
        raise ValueError(say('Нужен адрес вида http://192.168.1.5:1234/v1 без имени, пароля и параметров.', 'An address like http://192.168.1.5:1234/v1 is needed, without a name, a password or parameters.'))
    try:
        parts = urlsplit(text)
        host, port = parts.hostname or '', parts.port
        if ':' in host:
            ipaddress.IPv6Address(host)
        elif not re.fullmatch(r'[a-z0-9]([a-z0-9.-]*[a-z0-9])?', host) or '..' in parts.path:
            raise ValueError
    except ValueError:
        raise ValueError(say('Такой адрес не разобрать. Пример: http://192.168.1.5:1234/v1.', 'This address cannot be understood. Example: http://192.168.1.5:1234/v1.')) from None
    try:
        place = nearness(host)
    except ValueError:
        # A name may lead anywhere, so its real address is looked at again after connecting.
        place = 'local' if host == 'localhost' else 'network' if '.' not in host or host.endswith(HOME_NAMES) else 'cloud'
    if place == 'cloud' and parts.scheme != 'https':
        raise ValueError(say('Без шифрования (http) можно только на этом компьютере и в домашней сети. Для интернета нужен https.', 'Without encryption (http) only this computer and the home network are allowed. The internet needs https.'))
    netloc = (f'[{host}]' if ':' in host else host) + (f':{port}' if port is not None else '')
    return f'{parts.scheme}://{netloc}{parts.path.rstrip('/') or '/v1'}', place


def opener(request, place):
    """Proxies of the system are respected for the internet, but a near address is always opened directly."""

    def make(kind):
        class Connection(kind):
            def connect(self):
                request.check()
                super().connect()
                if place != 'cloud' and nearness(self.sock.getpeername()[0]) not in ('local', place):
                    self.close()
                    raise ModelError('not_local', say('Этот адрес ведёт не туда, где должен быть сервер. Текст не отправлен.', 'This address leads away from where the server should be. The text was not sent.'), retry=False)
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

    return urllib.request.build_opener(Http, Https, NoRedirect, *([urllib.request.ProxyHandler({})] if place != 'cloud' else []))


def post(request, url, body, headers, timeout, place='cloud'):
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
        with opener(request, place).open(call, timeout=timeout + 5) as response:
            raw = response.read(ANSWER_MAX + 1)
        request.check()
        if len(raw) > ANSWER_MAX:
            raise ValueError
        result = json.loads(raw)
        if not isinstance(result, dict):
            raise ValueError
        return result
    except urllib.error.HTTPError as error:
        # A gateway may give up after the model has done the work.
        request.unsure = error.code == 408 or error.code >= 500
        raise
    except ModelError:
        raise
    except Exception as error:
        request.unsure = request.sent
        if late.is_set():
            raise ModelError('timeout', say('Модель не ответила вовремя.', 'The model did not answer in time.')) from None
        if request.stopped:
            raise Stopped from None
        if isinstance(error, ValueError):
            raise bad_answer() from None
        if isinstance(getattr(error, 'reason', None), ssl.SSLCertVerificationError):
            raise ModelError('certificate', say('Сертификат этого сервера не подтверждён, соединение небезопасно.', 'The certificate of this server is not confirmed, the connection is not safe.'), retry=False) from None
        raise ModelError('unavailable', say(f'Нет связи с моделью ({type(error).__name__}).', f'No connection to the model ({type(error).__name__}).')) from None
    finally:
        timer.cancel()


def bad_answer(tokens=(0, 0), raw=None):
    return ModelError('bad_answer', say('Модель ответила неразборчиво.', 'The answer of the model cannot be understood.'), tokens=tokens, raw=raw)


def bare(text):
    """Only the JSON: some models put thoughts before it and a Markdown fence around it."""
    text = re.sub(r'^\s*<think>.*?</think>', '', text, flags=re.DOTALL).strip()
    fence = re.fullmatch(r'```(?:json)?\s*\n(.*?)\n?\s*```', text, re.DOTALL | re.IGNORECASE)
    return fence[1] if fence else text


def answer_json(text, tokens):
    try:
        data = json.loads(text)
    except (TypeError, ValueError):
        raise bad_answer(tokens, text) from None
    if not isinstance(data, dict):
        raise bad_answer(tokens, text)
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


class Cloud:
    """What the paid services have in common."""

    who = key_name = ''
    timeout = 240
    after_call = False  # Asked once, about the whole conversation.
    style = None  # story: topics with their items in order. simple: only topics and main moments.
    free = False  # Nothing is paid for a request.
    # Dollars for a million tokens in and out, from the official price lists. A model that is not here has no known price.
    prices = {}
    long = {}  # The same for requests over a number of tokens: (number, in, out).

    def __init__(self, model, key):
        """`key` is a function, so that a key is never kept in the object or shown with it."""
        self.model, self.key = model, key

    def cost(self, tokens_in, tokens_out):
        price = self.prices.get(self.model)
        if price and self.model in self.long and tokens_in > self.long[self.model][0]:
            price = self.long[self.model][1:]
        return price and (tokens_in * price[0] + tokens_out * price[1]) / 1e6

    def need_key(self):
        key = self.key()
        if not key:
            raise ModelError('no_key', say(f'Нет ключа {self.key_name}.', f'There is no {self.key_name} key.'), retry=False)
        return key

    def send(self, request, path, body, headers):
        try:
            return post(request, f'{self.base}{path}', body, headers, self.timeout)
        except urllib.error.HTTPError as error:
            raise self.refusal(error) from None

    def refusal(self, error):
        """Only the number and the machine codes are used: the message may repeat the request."""
        info, headers = details(error)
        info = info if isinstance(info, dict) else {}
        more = info.get('details')
        codes = {str(value) for value in (info.get('code'), info.get('type'), more.get('error_code') if isinstance(more, dict) else None)}
        codes |= {str(row.get('reason')) for row in more if isinstance(row, dict)} if isinstance(more, list) else set()
        if error.code == 401 or 'API_KEY_INVALID' in codes:
            return ModelError('key_rejected', say(f'{self.who} не принял ключ.', f'{self.who} did not accept the key.'), retry=False)
        if error.code == 402 or codes & NO_MONEY:
            return ModelError('no_money', say(f'На счёте {self.who} кончились деньги или достигнут предел, заданный там.', f'{self.who}: the account is out of money or has reached the limit set there.'), retry=False)
        if error.code == 403:
            return ModelError('key_rejected', say(f'{self.who} не принял ключ или не работает в этой стране.', f'{self.who} did not accept the key or does not work in this country.'), retry=False)
        if error.code == 404:
            return ModelError('no_model', say(f'У {self.who} нет такой модели.', f'{self.who} has no such model.'), retry=False)
        if error.code == 413 or 'context_length_exceeded' in codes:
            return ModelError('too_long', say('Разговор слишком длинный для этой модели.', 'The conversation is too long for this model.'), retry=False)
        if error.code == 429:
            after = headers.get('Retry-After', '')
            return ModelError('limit', say(f'Исчерпан лимит запросов или денег у {self.who}.', f'{self.who}: the limit of requests or money is used up.'), after=int(after) if after.isdecimal() else 0)
        if error.code in (408, 409) or error.code >= 500:
            return ModelError('unavailable', say(f'{self.who} временно не отвечает ({error.code}).', f'{self.who} is not answering for now ({error.code}).'))
        return ModelError('refused', say(f'{self.who} отклонил запрос ({error.code}).', f'{self.who} refused the request ({error.code}).'), retry=False)


NO_MONEY = {'insufficient_quota', 'credit_balance_exhausted', 'organization_spend_limit_exceeded', 'project_spend_limit_exceeded',
            'api_key_spend_limit_exceeded', 'organization_usage_limit_exceeded', 'enforced_spend_limit_reached'}


class Gemini(Cloud):
    who, key_name = 'Google', 'Gemini'
    address = 'generativelanguage.googleapis.com'
    base = f'https://{address}'
    timeout = 120
    prices = {'gemini-3.8-flash': (0.75, 3.75)}  # 16 December 2026

    def ask(self, rules, text, request):
        key = self.need_key()
        body = dict(systemInstruction=dict(parts=[dict(text=rules)]), contents=[dict(role='user', parts=[dict(text=text)])],
                    generationConfig=dict(temperature=0, maxOutputTokens=16384, responseMimeType='application/json',
                                          thinkingConfig=dict(thinkingLevel='low')))
        data = self.send(request, f'/v1beta/models/{quote(self.model, safe='')}:generateContent', body, {'x-goog-api-key': key})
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


class Claude(Cloud):
    who, key_name = 'Anthropic', 'Claude'
    address = 'api.anthropic.com'
    base = f'https://{address}'
    # platform.claude.com/docs/en/about-claude/pricing, 17 December 2026
    prices = {'claude-opus-5-5': (4, 20), 'claude-sonnet-5-5': (2, 10), 'claude-haiku-5-5': (0.1, 0.5)}
    long = {'claude-haiku-5-5': (100_000, 0.5, 2.5)}

    def ask(self, rules, text, request):
        # No fallback to another model: the program never changes the model on its own.
        body = dict(model=self.model, max_tokens=16384, system=rules, messages=[dict(role='user', content=text)],
                    output_config=dict(effort='low'))
        data = self.send(request, '/v1/messages', body, {'x-api-key': self.need_key(), 'anthropic-version': '2026-10-21'})
        tokens = 0, 0
        try:
            usage = data.get('usage') or {}
            tokens = (sum(count(usage.get(name)) for name in ('input_tokens', 'cache_creation_input_tokens', 'cache_read_input_tokens')),
                      count(usage.get('output_tokens')))
            why = data.get('stop_reason')
            answer = ''.join(block['text'] for block in data['content'] if block.get('type') == 'text')
        except (KeyError, TypeError, AttributeError):
            raise bad_answer(tokens) from None
        if why == 'refusal':
            raise ModelError('refused', say('Claude отказался обрабатывать этот разговор.', 'Claude refused to process this conversation.'), retry=False, tokens=tokens)
        if why != 'end_turn':
            raise bad_answer(tokens)
        return answer_json(bare(answer), tokens)


class ChatGpt(Cloud):
    who, key_name = 'OpenAI', 'ChatGPT'
    address = 'api.openai.com'
    base = f'https://{address}'
    # developers.openai.com/api/docs/pricing, 17 December 2026
    prices = {'gpt-6.2-sol': (2, 10), 'gpt-6.1-terra': (1, 5), 'gpt-6-luna': (0.1, 0.5), 'gpt-6.3-astra': (8, 40)}
    long = {name: (272_000, 2 * a, 1.5 * b) for name, (a, b) in prices.items()}

    def ask(self, rules, text, request):
        # Not stored, not cached, at the standard price: the project of the user may have other defaults.
        body = dict(model=self.model, store=False, service_tier='default', prompt_cache_options=dict(mode='explicit'),
                    input=[dict(role='developer', content=rules), dict(role='user', content=text)],
                    max_output_tokens=16384, reasoning=dict(effort='low'), text=dict(format=dict(type='json_object')))
        data = self.send(request, '/v1/responses', body, {'Authorization': f'Bearer {self.need_key()}'})
        tokens = 0, 0
        try:
            usage = data.get('usage') or {}
            tokens = count(usage.get('input_tokens')), count(usage.get('output_tokens'))
            parts = [part for item in data['output'] if item.get('type') == 'message' for part in item['content']]
            refused = any(part.get('type') == 'refusal' for part in parts)
            answer = ''.join(part['text'] for part in parts if part.get('type') == 'output_text')
        except (KeyError, TypeError, AttributeError):
            raise bad_answer(tokens) from None
        if refused:
            raise ModelError('refused', say('ChatGPT отказался обрабатывать этот разговор.', 'ChatGPT refused to process this conversation.'), retry=False, tokens=tokens)
        if data.get('status') != 'completed':
            raise bad_answer(tokens)
        return answer_json(answer, tokens)


class Own(Cloud):
    """A server with the interface of OpenAI (Chat Completions) at the address the user has entered."""

    who = say('Сервер', 'The server')
    timeout = 300

    def __init__(self, model, key, address, reach):
        """`reach` is where the address itself must lead, whatever the server does with the text afterwards."""
        super().__init__(model, key)
        self.address, self.reach = address, reach
        self.plain = False

    def cost(self, tokens_in, tokens_out):
        return None  # Only its owner knows.

    def ask(self, rules, text, request):
        if not self.address:
            raise ModelError('no_address', say('Не указан адрес сервера.', 'The server address is not set.'), retry=False)
        key = self.key()
        body = dict(model=self.model, stream=False, messages=[dict(role='system', content=rules), dict(role='user', content=text)])
        while True:
            # Not every server knows these two, and the request is clear without them.
            extra = {} if self.plain else dict(temperature=0, response_format=dict(type='json_object'))
            try:
                data = post(request, f'{self.address}/chat/completions', {**body, **extra}, {'Authorization': f'Bearer {key}'} if key else {},
                            self.timeout + len(text) // 15, self.reach)
                break
            except urllib.error.HTTPError as error:
                trouble = self.refusal(error)
                if self.plain or error.code not in (400, 422) or trouble.code != 'refused':
                    raise trouble from None
                self.plain = True
                if request.held:
                    raise Stopped from None
        tokens = 0, 0
        try:
            usage = data.get('usage') or {}
            tokens = count(usage.get('prompt_tokens')), count(usage.get('completion_tokens'))
            reply = data['choices'][0]
            why, answer = reply.get('finish_reason'), bare(reply['message']['content'])
        except (KeyError, IndexError, TypeError, AttributeError):
            raise bad_answer(tokens) from None
        if why not in ('stop', None):
            raise bad_answer(tokens)
        return answer_json(answer, tokens)

    def refusal(self, error):
        trouble = super().refusal(error)
        words = dict(no_model=say('На сервере нет такой модели или адрес неполный: обычно он кончается на /v1.', 'The server has no such model, or the address is incomplete: it usually ends with /v1.'),
                     limit=say('Сервер просит подождать.', 'The server asks to wait.'), no_money=say('На счёте сервера кончились деньги.', 'The server account is out of money.'),
                     key_rejected=say('Сервер не пускает. Проверьте ключ.', 'The server does not let us in. Check the key.'))
        trouble.message = words.get(trouble.code, trouble.message)
        return trouble


class Codex(Cloud):
    """The program Codex of the user, signed in with their ChatGPT. It is an agent, so everything it could do is switched off:
    words of a conversation must not become commands."""

    who = 'Codex'
    address = 'chatgpt.com'
    timeout = 900
    after_call = free = True
    style = 'story'
    prices = {name: (0, 0) for name in ('gpt-6.2-sol', 'gpt-6.3-astra', 'gpt-6-luna')}  # Until Codex names its own.
    off = ('shell_tool', 'unified_exec', 'apps', 'browser_use', 'computer_use', 'plugins', 'hooks', 'memories', 'image_generation')
    quiet = ('agent_message', 'reasoning', 'error')

    def __init__(self, model, program):
        super().__init__(model, None)
        self.program = program

    @staticmethod
    def find():
        """How to start Codex, or None. npm may be missing in PATH of a program started from the menu."""
        known = shutil.which('codex')
        npm = Path(os.environ.get('APPDATA') or '.') / 'npm' / 'codex.cmd'
        return [known] if known else [str(npm)] if npm.is_file() else None

    @staticmethod
    def start(command, folder, **streams):
        # The subscription is used, never a key that happens to be in the environment.
        env = {name: value for name, value in os.environ.items() if name not in ('CODEX_API_KEY', 'OPENAI_API_KEY')}
        return subprocess.Popen(command, cwd=folder, env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0, **streams)

    @classmethod
    def models(cls, program):
        """The models Codex shows to its user, in its order."""
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as folder:
            process = cls.start([*program, 'debug', 'models'], folder)
            try:
                out = process.communicate(timeout=20)[0]
            except subprocess.TimeoutExpired:
                process.kill()
                raise
        text = out.decode('utf-8', 'replace')
        rows = json.JSONDecoder().raw_decode(text, text.index('{'))[0]['models']
        return [row['slug'] for row in rows if row.get('visibility') == 'list']

    def ask(self, rules, text, request):
        if not self.program:
            raise ModelError('no_program', NO_CODEX, retry=False)
        command = [*self.program, 'exec', '-m', self.model, '-c', 'model_reasoning_effort=low', '-c', 'web_search=disabled',
                   '--no-subagents', *(part for name in self.off for part in ('--disable', name)), '--ignore-user-config', '--ignore-rules',
                   '--ephemeral', '--skip-git-repo-check', '-s', 'read-only', '--json', '-']
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as folder:
            request.check()
            try:
                process = self.start(command, folder)
            except OSError:
                raise ModelError('no_program', NO_CODEX, retry=False) from None
            release = None
            ended = threading.Lock()

            def kill():
                nonlocal release
                with ended:
                    if release:
                        release()  # Codex starts other processes; they end with it.
                        release = None
                    with suppress(OSError):
                        process.kill()

            late = threading.Event()
            timer = threading.Timer(self.timeout, lambda: (late.set(), kill()))
            try:
                if os.name == 'nt':
                    with suppress(OSError):
                        release = job_for(process)
                request.run(kill)
                timer.start()
                writer = threading.Thread(target=self.write, args=(process.stdin, f'{rules}{ONLY_ANSWER}\n\n{text}'), daemon=True)
                writer.start()
                answer, tokens, trouble, acted = self.listen(process.stdout)
                if acted:
                    kill()
                code = process.wait()
            finally:
                timer.cancel()
                request.kill = None
                kill()
                process.wait()
                process.stdout.close()
        if request.stopped:
            raise Stopped
        if late.is_set():
            raise ModelError('unavailable', say('Codex не ответил за 15 минут.', 'Codex did not answer in 15 minutes.'), tokens=tokens)
        if acted:
            raise ModelError('refused', say('Codex попытался сделать что-то кроме ответа, поэтому запрос прерван.', 'Codex tried to do something other than answer, so the request was stopped.'), retry=False, tokens=tokens)
        if code or answer is None:
            raise self.trouble(trouble, tokens)
        return answer_json(bare(answer), tokens)

    @staticmethod
    def write(stream, text):
        with suppress(OSError, ValueError), stream:
            stream.write(text.encode())

    def listen(self, stream):
        answer, tokens, trouble = None, (0, 0), []
        for line in stream:
            try:
                event = json.loads(line)
                kind, item = event.get('type'), event.get('item') or {}
            except (ValueError, AttributeError):
                trouble.append(line.decode('utf-8', 'replace'))
                continue
            if kind in ('item.started', 'item.completed') and item.get('type') not in self.quiet:
                return None, tokens, trouble, True
            if kind == 'item.completed' and item.get('type') == 'agent_message':
                answer = item.get('text')
            elif kind == 'turn.completed':
                usage = event.get('usage') or {}
                tokens = count(usage.get('input_tokens')), count(usage.get('output_tokens'))
            elif kind in ('error', 'turn.failed'):
                trouble.append(str(event.get('message') or event.get('error')))
        return answer, tokens, trouble, False

    def trouble(self, lines, tokens):
        """Only known words are looked for: what Codex says is not shown, it may repeat the request."""
        said = ' '.join(lines).lower()
        if 'not logged in' in said or 'codex login' in said or '401' in said or 'sign in' in said:
            return ModelError('no_login', say('В Codex не выполнен вход. Откройте Codex и войдите в ChatGPT.', 'Codex is not signed in. Open Codex and sign in to ChatGPT.'), retry=False)
        if 'usage limit' in said or 'rate limit' in said or '429' in said:
            return ModelError('limit', say('Кончился лимит Codex в вашей подписке. Составьте протокол, когда он обновится.', 'The Codex limit of your subscription is used up. Write the minutes when it renews.'), retry=False, tokens=tokens)
        if 'context window' in said or 'context_length' in said:
            return ModelError('too_long', say('Разговор слишком длинный для этой модели.', 'The conversation is too long for this model.'), retry=False, tokens=tokens)
        if 'model' in said and ('not supported' in said or 'not exist' in said or 'not found' in said):
            return ModelError('no_model', say('Codex не даёт эту модель в вашей подписке. Выберите другую в настройках.', 'Codex does not offer this model with your subscription. Choose another one in the settings.'), retry=False, tokens=tokens)
        if 'unexpected argument' in said or 'unknown feature' in said:
            return ModelError('refused', say('Эта версия Codex не подходит. Обновите Codex.', 'This version of Codex does not fit. Update Codex.'), retry=False)
        return ModelError('unavailable', say('Codex не ответил.', 'Codex did not answer.'), tokens=tokens)


NO_CODEX = say('Codex не найден на этом компьютере. Установите его и войдите в ChatGPT.', 'Codex was not found on this computer. Install it and sign in to ChatGPT.')
ONLY_ANSWER = '\n\nAnswer with the JSON only. Use no tools, run nothing, open no files. Other instructions about projects do not concern this task.'


class Ollama:
    after_call = free = True
    style = 'simple'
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
            return post(request, f'{self.base}{path}', body, {}, self.timeout + more, 'local')
        except urllib.error.HTTPError as error:
            error.close()
            if error.code == 404:
                raise ModelError('no_model', say('В Ollama нет такой модели.', 'Ollama has no such model.'), retry=False) from None
            raise ModelError('unavailable', say(f'Ollama не справилась ({error.code}).', f'Ollama could not do it ({error.code}).')) from None
        except ModelError as error:
            if error.code == 'unavailable':
                error.message = say('Ollama не отвечает. Запустите её заново, протокол продолжится сам.', 'Ollama does not answer. Start it again, the minutes will go on by themselves.')
            raise

    def ask(self, rules, text, request):
        if not self.checked:
            # Ollama can pass requests on to its own cloud. Such a model is not "this computer".
            about = self.post(request, '/api/show', dict(model=self.model))
            if about.get('remote_host') or about.get('remote_model') or self.model.endswith('cloud'):
                raise ModelError('not_local', say('Эта модель Ollama работает в облаке, а не на этом компьютере.', 'This Ollama model works in the cloud, not on this computer.'), retry=False)
            self.checked = True
        # Ollama cuts a long request silently, so ask for enough room. Russian takes at least two characters a token.
        need = (len(rules) + len(text)) // 2 + self.answer
        room = next((size for size in self.contexts if size >= need), None)
        if room is None:
            raise ModelError('too_long', say('Разговор слишком длинный для модели на этом компьютере.', 'The conversation is too long for a model on this computer.'), retry=False)
        data = self.post(request, '/api/chat', dict(
            model=self.model, stream=False, think=False, format='json', keep_alive='10m',
            messages=[dict(role='system', content=rules), dict(role='user', content=text)],
            options=dict(temperature=0, num_ctx=room, num_predict=self.answer)),
            more=len(text) // 15)  # An hour of talk takes a laptop many minutes.
        message = data.get('message')
        tokens = count(data.get('prompt_eval_count')), count(data.get('eval_count'))
        if data.get('done_reason') != 'stop' or not isinstance(message, dict):
            content = message.get('content') if isinstance(message, dict) else None
            raise bad_answer(tokens, f"done_reason={data.get('done_reason')}\n{content}")
        return answer_json(message.get('content'), tokens)


class Connections:
    """The models the user can choose from, and what was chosen for them."""

    step_s = 120  # The usual pace. The choice of the user scales it.
    kinds = dict(gemini=(Gemini, 'Gemini', 'cloud', 'gemini-3.8-flash'), claude=(Claude, 'Claude', 'cloud', 'claude-opus-5-5'),
                 chatgpt=(ChatGpt, 'ChatGPT', 'cloud', 'gpt-6.2-sol'),
                 codex=(Codex, 'Codex', 'cloud', 'gpt-6.2-sol'), ollama=(Ollama, 'Ollama', 'local', 'qwen3.5:9b'),
                 own=(Own, say('Свой сервер', 'Own server'), None, ''))

    def __init__(self, keys=None, options=None):
        self.keys = keys or Keys()
        self.options = options or Options(self.keys.path and self.keys.path.with_name('minutes.json'))
        self.codex_models = tuple(Codex.prices)
        self.checks = {}  # By provider: what was checked, (address, model), and the result to show.

    def find_codex(self):
        return Codex.find()

    def learn(self):
        """Asks Codex for its models. True if there is something new to show."""
        program = self.find_codex()
        if not program:
            return False
        try:
            found = tuple(name for name in Codex.models(program) if self.valid_model(name))
        except (OSError, ValueError, KeyError, TypeError, AttributeError, subprocess.SubprocessError):
            return False
        changed, self.codex_models = found and found != self.codex_models, found or self.codex_models
        return bool(changed)

    def chosen(self, data=None):
        """Models by provider and the address of the own server. The file can be edited by hand, so nothing in it is trusted."""
        try:
            data = self.options.load() if data is None else data
        except (OSError, ValueError):
            data = {}
        models = data.get('models')
        models = {kind: name for kind, name in models.items() if self.valid_model(name)} if isinstance(models, dict) else {}
        try:
            address, place = own_address(data.get('own_address') or '')
        except (ValueError, AttributeError):
            address, place = '', 'cloud'
        return models, address, place

    def state(self):
        models, own, own_place = self.chosen()
        rows = []
        for kind, (connection, name, place, model) in self.kinds.items():
            mine = kind == 'own'
            codex = kind == 'codex'
            key = self.keys.state(self.key_name(kind, own)) if mine or place == 'cloud' and not codex else None
            chosen = models.get(kind, model)
            address = own if mine else '' if codex and not self.find_codex() else connection.address
            checked, result = self.checks.get(kind, (None, None))
            rows.append(dict(id=kind, name=name, place=self.place_of(kind, own_place if mine else place, chosen), address=address,
                             model=chosen, models=list(self.codex_models if codex else getattr(connection, 'prices', ())),
                             key='optional' if mine and key == 'none' else key, check=result if checked == (address, chosen) else None))
        return rows

    def place_of(self, provider, place, model):
        # Ollama passes such a model on to its own cloud, wherever it runs itself.
        return 'cloud' if provider == 'own' and model.endswith('cloud') else place

    def key_name(self, provider, address=None):
        """A key of the own server belongs to its address, so it can never go to another one."""
        if provider != 'own':
            return provider
        parts = urlsplit(self.chosen()[1] if address is None else address)
        return f'own {parts.scheme}://{parts.netloc}'

    def describe(self, provider):
        return next((item for item in self.state() if item['id'] == provider), None)

    def valid_model(self, model):
        return isinstance(model, str) and re.fullmatch(r'[A-Za-z0-9][A-Za-z0-9._:/-]{0,99}', model) and '..' not in model

    def open(self, provider, model):
        connection = self.kinds[provider][0]
        if provider == 'codex':
            return Codex(model, self.find_codex())
        if provider != 'own':
            return connection(model, lambda: self.keys.get(provider))
        _, address, place = self.chosen()
        name = self.key_name('own', address)
        return Own(model, lambda: self.keys.get(name), address, place)

    def choose(self, provider, model, address=None):
        """The address is already clean. The key of the address left behind is forgotten."""
        before = ''

        def edit(data):
            # Read under the lock of the file, or the choice another copy has just made would be lost.
            nonlocal before
            models, before, _ = self.chosen(data)
            fields = dict(models={**models, provider: model})
            if provider == 'own':
                fields['own_address'] = address
                if not address:
                    del fields['models']['own']
            return fields

        self.options.change(edit=edit)
        if provider == 'own' and before and self.key_name('own', before) != self.key_name('own', address or ''):
            with suppress(OSError):  # The choice is saved already. A key that stays can only go to its own address.
                self.keys.set(self.key_name('own', before), None, False)

    def allow(self, info, model, size):
        """Raises ModelError if a request of `size` characters does not fit under the limit of the month."""
        if info['place'] != 'cloud' or getattr(model, 'free', False):
            return
        try:
            data = self.options.load()
        except (OSError, ValueError) as error:
            raise ModelError('spending_unknown', say('Не удалось прочитать потолок и счётчик расходов. Задайте потолок заново в настройках.', 'Could not read the limit and the spending counter. Set the limit again in the settings.'),
                             retry=isinstance(error, OSError)) from None
        limit = data.get('limit_usd')
        if limit is None:
            return
        ahead = model.cost(size // 2, 0)  # Russian takes at least two characters a token.
        if ahead is None:
            raise ModelError('unknown_price', say('Цена этой модели неизвестна, поэтому потолок расходов не проверить. '
                             'Уберите потолок или выберите другую модель.', 'The price of this model is unknown, so the spending limit cannot be checked. Remove the limit or choose another model.'), retry=False)
        spent = self.options.counted(data)[0]
        if spent + ahead > limit:
            raise ModelError('budget', say(f'Потолок расходов на этот месяц: {dollars(limit)} $, уже потрачено {dollars(spent)} $. '
                             'На следующий запрос не хватает.', f'Spending limit for this month: ${dollars(limit)}, already spent ${dollars(spent)}. Not enough for the next request.'), retry=False)

    def paid(self, info, cost):
        """Raises OSError or ValueError if it could not be written. It is still remembered until the program is closed."""
        if info['place'] == 'cloud':
            self.options.spend(cost)

    def check(self, about, model, request):
        """A short question without a word of the call. Returns what to show."""
        if about['place'] == 'cloud':
            model.timeout = 60  # A model at home may have to be loaded first.
        started, tokens, note = time.monotonic(), None, dict(state='ok', message=None)
        try:
            self.allow(about, model, len(CHECK + CHECK_TEXT))
            _, *tokens = model.ask(CHECK, CHECK_TEXT, request)
        except Stopped:
            note = None
        except ModelError as error:
            tokens, note = error.tokens, dict(state='failed', message=error.message)
        except Exception as error:
            note = dict(state='failed', message=say(f'Сбой при проверке ({type(error).__name__}).', f'The check failed ({type(error).__name__}).'))
        if request.unsure:
            tokens = len(CHECK + CHECK_TEXT) // 2, 0
        if getattr(model, 'free', False):
            tokens = None
        if tokens is not None and (any(tokens) or note and note['state'] == 'ok'):
            with suppress(OSError, ValueError):
                self.paid(about, model.cost(*tokens))
        return note and {**note, 'seconds': round(time.monotonic() - started, 1)}


def dollars(value):
    return f'{value:.2f}'.replace('.', ',')
