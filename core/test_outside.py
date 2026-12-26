"""What the journal hears about requests to the models, and answers invented to repeat a failure."""

import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest import mock

import outside
from minutes_models import ModelError, Request, Stopped


class Model:
    def __init__(self, answer=None, error=None):
        self.answer, self.error = answer, error

    def ask(self, rules, text, request):
        if self.error:
            raise self.error
        return self.answer, 1, 2


class OutsideTest(unittest.TestCase):
    def setUp(self):
        self.told = []

    def ask(self, model, request=None):
        return outside.told(model, 'gemini', lambda *how: self.told.append(how)).ask('rules', 'a secret text', request or Request())

    def stand(self, data, **more):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        path = Path(folder.name) / 'stand.json'
        path.write_text(json.dumps(data), encoding='utf-8')
        patch = mock.patch.dict(os.environ, {'HANDY_STENO_STAND': str(path), 'HANDY_STENO_DATA': folder.name, **more})
        patch.start()
        self.addCleanup(patch.stop)

    def test_outcome_and_time_are_told_without_the_text(self):
        self.assertEqual(self.ask(Model(dict(ok=True))), (dict(ok=True), 1, 2))
        for error, outcome in ((ModelError('limit', 'a secret message'), 'limit'), (Stopped(), 'stopped'), (ValueError('secret'), 'ValueError')):
            with self.assertRaises(type(error)):
                self.ask(Model(error=error))
            self.assertEqual(self.told[-1][1], outcome)
        self.assertEqual(self.told[0][:2], ('gemini', 'ok'))
        self.assertEqual(self.told[0][3], len('rules') + len('a secret text'))
        self.assertNotIn('secret', repr(self.told))

    def test_a_long_request_is_told_before_its_end(self):
        class Slow(Model):
            def ask(inner, rules, text, request):
                for _ in range(200):
                    if self.told:
                        return {}, 0, 0
                    outside.time.sleep(0.01)

        with mock.patch.object(outside, 'SLOW_S', 0.05):
            self.ask(Slow())
        self.assertEqual([how[1] for how in self.told], ['waiting', 'ok'])

    def test_a_stand_sets_the_answer_and_the_time(self):
        self.stand(dict(gemini=dict(ms=60, answer=dict(topics=[]))))
        self.assertEqual(self.ask(Model(error=AssertionError())), (dict(topics=[]), 0, 0))
        self.assertGreaterEqual(self.told[0][2], 50)

    def test_a_stand_sets_a_failure(self):
        for code, retry in (('timeout', True), ('no_money', False)):
            self.stand(dict(gemini=dict(outcome=code)))
            with self.assertRaises(ModelError) as caught:
                self.ask(Model({}))
            self.assertEqual((caught.exception.code, caught.exception.retry), (code, retry))

    def test_a_stopped_request_does_not_wait_for_the_stand(self):
        self.stand(dict(gemini=dict(ms=60_000)))
        request = Request()
        request.stop()
        with self.assertRaises(Stopped):
            self.ask(Model({}), request)

    def test_a_stand_needs_a_data_folder_of_its_own(self):
        self.stand(dict(gemini=dict(outcome='limit')), HANDY_STENO_DATA='')
        self.assertIsNone(outside.stand('gemini'))


if __name__ == '__main__':
    unittest.main()
