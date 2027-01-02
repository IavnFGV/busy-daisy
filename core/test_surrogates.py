"""Half of a character outside the basic plane, as in "\\ud83d", is read from JSON but cannot be written in UTF-8 (#305).

Everything here is invented: the models are a server on this computer and a stub.
"""

from concurrent.futures import Future
import json
from pathlib import Path
import re
import threading
import time
import unittest
from unittest.mock import patch

import channel
from minutes_keeper import LOG, Desk, Keeper
from minutes_models import ModelError, Own, Request, answer_json, bad_answer
import test_minutes
import test_minutes_codex
import test_minutes_models

HIGH, LOW, EMOJI, LOST = '\ud83d', '\ude00', '\U0001f600', '\ufffd'
SECRET = 'тайное слово'


class Pipe:
    """Keeps what the interface would read. `broken` is raised by every write."""

    def __init__(self, broken=None):
        self.data, self.broken, self.tries = b'', broken, 0

    def write(self, data):
        self.tries += 1
        if self.broken:
            raise self.broken
        self.data += data
        return len(data)

    def messages(self):
        return [json.loads(line) for line in self.data.decode().splitlines()]


class Service:
    """Only what the channel needs. `answers`: by command, what it returns or a function."""

    active = False

    def __init__(self, output, answers):
        self.output, self.answers = output, answers

    def snapshot(self):
        self.output(dict(type='snapshot'))

    def command(self, name, args):
        answer = self.answers[name]
        return answer() if callable(answer) else answer

    def refresh_devices(self):
        pass

    stop_work = close = refresh_devices


class OutputTests(unittest.TestCase):
    def sent(self, *messages):
        pipe = Pipe()
        output = channel.Output(pipe)
        for message in messages:
            output(message)
        output.close()
        self.assertFalse(output.worker.is_alive())
        return pipe.messages()

    def test_message_that_cannot_be_written_is_left_out_and_the_next_ones_go_on(self):
        for name, bad in (('high', HIGH), ('low', LOW), ('both apart', LOW + HIGH), ('not JSON', object())):
            with self.subTest(name), patch.object(threading, 'excepthook') as fell:
                first, second = dict(type='utterance', text='до ' + EMOJI), dict(type='utterance', text='после')
                got = self.sent(first, dict(type='session', text=[SECRET, bad]), second)
                self.assertEqual([got[0], got[-1]], [first, second])
                fell.assert_not_called()
                note, = got[1:-1]
                self.assertEqual(note, dict(type='outside_log', operation='core_output', who='session', size=None, ms=0,
                                            outcome='TypeError' if name == 'not JSON' else 'UnicodeEncodeError'))

    def test_whole_emoji_goes_as_it_is(self):
        pipe = Pipe()
        output = channel.Output(pipe)
        output(dict(type='utterance', text=EMOJI))
        output.close()
        self.assertIn(EMOJI.encode(), pipe.data)

    def test_reply_that_cannot_be_written_becomes_a_refusal_with_its_number(self):
        got = self.sent(dict(type='reply', id=7, ok=True, changed=True, text=SECRET + HIGH), dict(type='reply', id=8, ok=True, changed=False))
        self.assertEqual([(row['id'], row['ok']) for row in got if row['type'] == 'reply'], [(7, False), (8, True)])
        self.assertEqual(got[0]['error']['code'], 'internal')
        self.assertIn('UnicodeEncodeError', got[0]['error']['message'])
        self.assertNotIn(SECRET, json.dumps(got, ensure_ascii=False))
        self.assertEqual([(row['who'], row['outcome']) for row in got if row['type'] == 'outside_log'], [('reply', 'UnicodeEncodeError')])

    def test_damaged_type_does_not_stop_the_answers_that_follow(self):
        last = dict(type='reply', id=7, ok=True, changed=False)
        for name, bad in (('high', dict(type=HIGH)), ('low in a word', dict(type='session' + LOW)), ('object', dict(type=object())),
                          ('list', dict(type=[SECRET + HIGH])), ('no type', dict(text=HIGH)), ('not a message', [HIGH]),
                          ('unknown', dict(type=SECRET, text=HIGH)), ('number of a reply', dict(type='reply', id=object(), ok=True))):
            with self.subTest(name), patch.object(threading, 'excepthook') as fell:
                *others, got = self.sent(bad, last)
                self.assertEqual(got, last)
                fell.assert_not_called()
                note = others.pop()
                self.assertEqual((note['type'], note['operation'], note['who']),
                                 ('outside_log', 'core_output', 'reply' if name == 'number of a reply' else 'unknown'))
                self.assertEqual([(row['type'], row['id'], row['ok']) for row in others],
                                 [('reply', None, False)] if name == 'number of a reply' else [])
                self.assertNotIn(SECRET, json.dumps([note, *others], ensure_ascii=False))

    def test_every_type_of_the_contract_is_named_in_the_journal(self):
        source = (Path(channel.__file__).with_name('service.py')).read_text(encoding='utf-8')
        sent = set(re.findall(r"send\(\s*type='(\w+)'", source)) | set(re.findall(r"publish_read\('(\w+)'", source))
        self.assertGreater(len(sent), 15)
        for kind in sent | {'reply'}:
            with self.subTest(kind):
                note = self.sent(dict(type=kind, text=HIGH))[-1]
                self.assertEqual((note['operation'], note['who']), ('core_output', kind))

    def test_every_command_is_answered_by_its_number(self):
        later, pipe = Future(), Pipe()
        output = channel.Output(pipe)
        asked = (1, 'good'), (2, 'bad'), (3, 'later'), (4, 'fails'), ('half' + HIGH, 'good'), ([HIGH], 'good'), (5, 'good')

        def lines():
            for number, name in asked:
                yield json.dumps(dict(id=number, command=name))
            end = time.monotonic() + 10  # A closed channel drops the commands that wait, so it is open until the last answer.
            while pipe.data.count(b'"reply"') < len(asked) and time.monotonic() < end:
                time.sleep(.01)

        def fails():
            later.set_result(dict(changed=True, text=LOW))
            raise RuntimeError(SECRET + HIGH)
        channel.serve(Service(output, dict(good=True, bad=dict(changed=True, text=HIGH), later=later, fails=fails)), output, lines())
        output.close()
        got = {row['id']: row['ok'] for row in pipe.messages() if row['type'] == 'reply'}
        self.assertEqual(got, {1: True, 2: False, 3: False, 4: False, 'half' + HIGH: False, None: False, 5: True})
        self.assertNotIn(SECRET, pipe.data.decode())

    def test_command_whose_answer_is_lost_is_not_run_again(self):
        ran, pipe = [], Pipe()
        output = channel.Output(pipe)

        def delete():
            ran.append('delete')
            return dict(changed=True, text=SECRET + HIGH)

        def lines():
            yield json.dumps(dict(id=1, command='delete'))
            yield json.dumps(dict(id=2, command='good'))
            end = time.monotonic() + 10
            while pipe.data.count(b'"reply"') < 2 and time.monotonic() < end:
                time.sleep(.01)
        channel.serve(Service(output, dict(delete=delete, good=True)), output, lines())
        output.close()
        self.assertEqual(ran, ['delete'])
        self.assertEqual([(row['id'], row['ok']) for row in pipe.messages() if row['type'] == 'reply'], [(1, False), (2, True)])

    def test_closed_channel_ends_the_writing_but_not_the_thread(self):
        for error in (OSError('gone'), ValueError('write to closed file')):
            with self.subTest(error=error), patch.object(threading, 'excepthook') as fell:
                pipe = Pipe(error)
                output = channel.Output(pipe)
                for _ in range(3):
                    output(dict(type='reply', id=1, ok=True))
                output.close()
                self.assertFalse(output.worker.is_alive())
                fell.assert_not_called()
                self.assertEqual(pipe.tries, 1)


class AnswerTests(unittest.TestCase):
    """The only place where the text of a foreign model is cleaned."""

    def text(self, written):
        """`written` is how the model wrote the text inside its JSON."""
        return answer_json(f'{{"text": "{written}"}}', (1, 2))[0]['text']

    def test_half_of_a_pair_is_replaced_and_a_whole_one_stays(self):
        for name, written, wanted in (
                ('high', r'а\ud83dб', f'а{LOST}б'), ('low', r'а\ude00б', f'а{LOST}б'), ('high at the end', r'а\ud83d', f'а{LOST}'),
                ('two high', r'\ud83d\ud83d', LOST * 2), ('wrong order', r'\ude00\ud83d', LOST * 2), ('high and a pair', r'\ud83d\ud83d\ude00', LOST + EMOJI),
                ('escaped pair', r'\ud83d\ude00', EMOJI), ('emoji', EMOJI, EMOJI), ('family', '👩\u200d👩\u200d👧🏽', '👩\u200d👩\u200d👧🏽'),
                ('raw high', f'а{HIGH}б', f'а{LOST}б'), ('pair in two pieces', HIGH + LOW, EMOJI), ('raw and escaped', HIGH + r'\ude00', EMOJI),
                ('usual', 'Ёлка, “цена” \u2028 5 €', 'Ёлка, “цена” \u2028 5 €')):
            with self.subTest(name):
                self.assertEqual(self.text(written), wanted)

    def test_everything_inside_is_cleaned_and_other_values_stay(self):
        data, *tokens = answer_json(r'{"a\ud83d": [{"b": "\ude00"}, 1, 2.5, true, null], "c": {"d": ["\ud83d\ude00"]}}', (1, 2))
        self.assertEqual((data, tokens), ({f'a{LOST}': [dict(b=LOST), 1, 2.5, True, None], 'c': dict(d=[EMOJI])}, [1, 2]))

    def test_unusable_answer_is_cleaned_for_the_journal_too(self):
        for text in (f'не JSON {HIGH}{EMOJI}', f'["{HIGH}{EMOJI}"]'):
            with self.subTest(text=ascii(text)), self.assertRaises(ModelError) as caught:
                answer_json(text, (1, 2))
            self.assertEqual((caught.exception.code, caught.exception.raw, caught.exception.tokens),
                             ('bad_answer', text.replace(HIGH, LOST), (1, 2)))
        self.assertIsNone(bad_answer().raw)

    def test_endless_nesting_is_a_bad_answer_that_is_paid_for(self):
        deep = 900  # JSON reads it, a function of Python that calls itself may not.
        for levels in (deep, 100_000):
            with self.subTest(levels=levels):
                try:
                    answer_json('{"a":' + '[' * levels + ']' * levels + '}', (1, 2))
                except ModelError as error:
                    self.assertEqual((error.code, error.tokens), ('bad_answer', (1, 2)))


class ProviderTests(test_minutes_models.ModelTests):
    """Every provider, with the half in the envelope and inside the JSON of the model."""

    def test_every_provider_is_cleaned(self):
        models = test_minutes_models
        ollama = models.Ollama('qwen3.5:9b')
        ollama.checked = True
        ways = dict(
            gemini=(self.gemini, models.said), claude=(models.Claude('claude-opus-5-5', lambda: 'invented-key'), models.claude_said),
            chatgpt=(models.ChatGpt('gpt-6.2-sol', lambda: 'invented-key'), models.gpt_said),
            own=(Own('m', lambda: None, self.base + '/v1', 'local'), models.own_said),
            ollama=(ollama, lambda text: (200, dict(message=dict(content=text), done_reason='stop', prompt_eval_count=9, eval_count=3), {})))
        for name, (model, said) in ways.items():
            for written in (f'{{"text": "{HIGH} {LOW} {EMOJI}"}}', r'{"text": "\ud83d \ude00 \ud83d\ude00"}'):
                with self.subTest(name, written=ascii(written)):
                    self.server.replies = [said(written)]
                    self.assertEqual(model.ask('правила', 'текст', Request())[0], dict(text=f'{LOST} {LOST} {EMOJI}'))

    def test_broken_off_answer_of_ollama_is_cleaned(self):
        model = test_minutes_models.Ollama('qwen3.5:9b')
        model.checked = True
        error = self.trouble(model, (200, dict(message=dict(content='{"a": "' + HIGH), done_reason='length'), {}))
        self.assertEqual((error.code, error.raw), ('bad_answer', 'done_reason=length\n{"a": "' + LOST))


class CodexTests(test_minutes_codex.CodexTests):
    def test_answer_is_cleaned(self):
        for written in (f'{{"text": "{HIGH} {EMOJI}"}}', r'{"text": "\ud83d \ud83d\ude00"}'):
            with self.subTest(written=ascii(written)):
                self.say(test_minutes_codex.said(written))
                self.assertEqual(self.model.ask('', '', Request())[0], dict(text=f'{LOST} {EMOJI}'))


def only_own(kind, parent):
    """The tests of the parent run in their own module."""
    for name in dir(parent):
        if name.startswith('test_') and name not in vars(kind):
            setattr(kind, name, None)


only_own(ProviderTests, test_minutes_models.ModelTests)
only_own(CodexTests, test_minutes_codex.CodexTests)


class KeeperTests(unittest.TestCase):
    """The thread of the minutes is a real one here."""

    def setUp(self):
        self.folder = self.enterContext(test_minutes.workspace_temp())
        self.turns, self.notices, self.told = {}, {}, []
        self.desk = Desk(threading.RLock())
        self.fell = self.enterContext(patch.object(threading, 'excepthook'))
        self.keeper = Keeper(self.turns, lambda: 1.0, lambda *state: None, self.notice, self.folder, self.desk, step_s=0)
        self.addCleanup(self.close)

    def notice(self, code, message):
        self.notices[code] = message
        if message:
            self.told.append((code, message))

    def close(self):
        with self.desk.ready:
            self.keeper.close()
        self.keeper.thread.join(10)
        self.assertFalse(self.keeper.thread.is_alive())

    def begin(self, model):
        with self.desk.ready:
            self.keeper.turn_on(model, test_minutes.LOCAL, earlier=True)
        self.keeper.start()

    def say(self, key, text, speaker=None, label=None):
        with self.desk.ready:
            self.turns[key] = test_minutes.turn(key, text, speaker, label)
            self.keeper.feed(key)
            self.keeper.update_now()

    def wait(self, check):
        end = time.monotonic() + 10
        while not check() and time.monotonic() < end:
            time.sleep(.01)
        self.assertTrue(check(), (self.told, self.fell.call_args_list))

    def rows(self):
        path = self.folder / LOG
        return [json.loads(row) for row in path.read_text(encoding='utf-8').splitlines()] if path.exists() else []

    def test_half_of_an_emoji_from_a_model_reaches_the_files_cleaned(self):
        def answer():
            return answer_json(r'{"changes": [{"do": "add", "kind": "decision", "text": "Берём \ud83d и \ud83d\ude00", "turn": 0}]}', (1, 1))[0]
        self.begin(test_minutes.Script(answer, bad_answer(raw=f'оборвано {LOW}')))
        words = f'Берём {EMOJI}'
        self.say(0, words)
        self.wait(lambda: (self.folder / 'minutes.txt').exists() and self.rows())
        text = f'Берём {LOST} и {EMOJI}'
        self.assertIn(text, (self.folder / 'minutes.txt').read_text(encoding='utf-8'))
        self.assertEqual(json.loads((self.folder / 'minutes.json').read_text(encoding='utf-8'))['items'][0]['text'], text)
        self.assertEqual(self.rows()[0]['answer']['changes'][0]['text'], text)
        self.assertIn(words, self.rows()[0]['text'])
        self.say(1, 'Ещё')
        self.wait(lambda: len(self.rows()) == 2)
        self.assertEqual(self.rows()[1]['raw'], f'оборвано {LOST}')
        self.assertEqual(self.told, [])

    def test_words_of_the_recognition_are_not_touched(self):
        model = test_minutes.Script()
        self.begin(model)
        before = f'слово {EMOJI} {HIGH}'
        self.say(0, before)
        self.wait(lambda: model.asked)
        self.assertEqual(self.turns[0]['parts'][0]['text'], before)
        self.assertIn(before, model.asked[0][1])

    def test_journal_that_cannot_be_written_does_not_end_the_minutes(self):
        model = test_minutes.Script()
        self.begin(model)
        self.say(0, f'{SECRET} {HIGH}')
        self.wait(lambda: self.notices.get('minutes_log'))
        self.assertIn('UnicodeEncodeError', self.notices['minutes_log'])
        self.assertNotIn(SECRET, self.notices['minutes_log'])
        time.sleep(1.5)  # Longer than a turn of the thread: what was accepted is not asked, or paid for, again.
        self.assertEqual(len(model.asked), 1)
        for error in (RecursionError(SECRET), PermissionError(SECRET)):
            self.told.clear()
            with patch('minutes_keeper.json.dumps', side_effect=error):
                self.say(len(self.turns), 'Дальше')
                self.wait(lambda: self.told)
            self.assertIn(type(error).__name__, self.told[0][1])
            self.assertNotIn(SECRET, str(self.told))
        with self.desk.ready:
            self.turns[0]['parts'][0]['text'] = 'Исправлено'
        self.say(3, 'Ещё')
        self.wait(lambda: self.notices['minutes_log'] is None)  # The next record is written, the trouble is over.
        self.assertTrue(self.keeper.thread.is_alive())
        self.fell.assert_not_called()

    def test_files_that_cannot_be_written_do_not_end_the_minutes(self):
        model = test_minutes.Script(dict(changes=[test_minutes.add('action', 'Позвонить', 0, owner='S1')]))
        self.begin(model)
        self.say(0, 'Позвоню', 1, 'Вера' + HIGH)
        self.wait(lambda: self.notices.get('minutes_save'))
        self.assertIn('UnicodeEncodeError', self.notices['minutes_save'])
        self.assertNotIn('Вера', self.notices['minutes_save'])
        self.say(0, 'Позвоню', 1, 'Вера')
        self.wait(lambda: self.notices['minutes_save'] is None)  # Nothing was lost: it is saved once it can be.
        self.assertIn('Вера', (self.folder / 'minutes.txt').read_text(encoding='utf-8'))
        self.fell.assert_not_called()


if __name__ == '__main__':
    unittest.main()
