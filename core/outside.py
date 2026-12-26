"""How each request to a model for the minutes has ended, for the journal, and invented answers to repeat a failure from a report.

Only the provider, the outcome and the time get out of here: no words of a call, addresses, keys or names typed by the user.
"""

import json
import os
from pathlib import Path
import threading
import time

from words import say


SLOW_S = 10  # An answer that takes longer is written down before it comes: the program may end first.
FINAL = ('no_key', 'key_rejected', 'no_money', 'no_model', 'no_login', 'no_program', 'too_long', 'refused', 'certificate', 'not_local')


def stand(who):
    """What `who` has to answer: {ms, outcome, answer}. Only a copy with its own data folder listens to it. See docs/architecture.md."""
    path = os.environ.get('HANDY_STENO_STAND')
    if not path or not os.environ.get('HANDY_STENO_DATA'):
        return None
    return json.loads(Path(path).read_text(encoding='utf-8')).get(who)


def told(connection, provider, tell):
    """The same connection, but every answer is told about."""
    ask, invented = connection.ask, stand(provider)

    def timed(rules, text, request):
        from minutes_models import ModelError, Stopped

        def finish(outcome):
            slow.cancel()
            tell(provider, outcome, round((time.monotonic() - began) * 1000), len(rules) + len(text))

        began = time.monotonic()
        slow = threading.Timer(SLOW_S, lambda: tell(provider, 'waiting', SLOW_S * 1000, len(rules) + len(text)))
        slow.daemon = True
        slow.start()
        try:
            answer = answer_of(invented, ask, rules, text, request)
        except Stopped:
            finish('stopped')
            raise
        except ModelError as error:
            finish(error.code)
            raise
        except Exception as error:
            finish(type(error).__name__)
            raise
        finish('ok')
        return answer

    connection.ask = timed
    return connection


def answer_of(invented, ask, rules, text, request):
    from minutes_models import ModelError, Stopped

    if invented is None:
        return ask(rules, text, request)
    until = time.monotonic() + invented.get('ms', 0) / 1000
    while time.monotonic() < until:
        if request.stopped:
            raise Stopped
        time.sleep(0.02)
    code = invented.get('outcome', 'ok')
    if code != 'ok':
        raise ModelError(code, say('core.model.no-connection', error=code), retry=code not in FINAL)
    return (invented['answer'], 0, 0) if 'answer' in invented else ask(rules, text, request)
