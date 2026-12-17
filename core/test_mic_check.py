import json
import time
import unittest

from demo import DEVICES, DemoHeadset, DemoSession, demo_microphone
from mic_check import ABANDONED, HEARD_FOR, MicCheck
from service import CallService, CommandError
from test_microphone import Windows
from test_service import Mirror
from test_session import workspace_temp


KEY = dict(collection=0, page=0xFF00, report=1, usage=1)


class Call:
    """A headset with a lamp, the sound and a person, all by an invented clock."""

    def __init__(self, sees='press', follows=False, inverted=False):
        self.logs = []
        self.check = MicCheck(lambda event, details: self.logs.append((event, details)))
        self.sees, self.follows, self.inverted = sees, follows, inverted
        self.now, self.windows, self.off = 100.0, False, False
        self.check.tell('chosen', {})
        self.wait(0.2)

    def wait(self, seconds, loud=False):
        for _ in range(round(seconds * 10)):
            self.now += 0.1
            self.check.look(self.windows, self.now)
            self.check.hear(0.3 if loud else 0, self.now)

    def press(self):
        before, was = self.windows, self.off
        self.off = not self.off
        if self.follows:
            self.windows = self.off
        self.wait(0.5)
        if self.sees != 'nothing':
            changes = [dict(KEY, before=was != self.inverted, after=self.off != self.inverted)] if self.sees == 'field' else []
            self.check.tell('pressed', dict(windows_before=before, windows_after=self.windows, changes=changes,
                                            windows_followed=before != self.windows))
        self.wait(0.1)

    def lie(self):
        """Windows says "off" while the voice goes on."""
        self.windows = self.off = False
        self.wait(0.2)
        self.windows = True
        self.wait(1, loud=True)

    def test(self, lamps=None):
        self.check.start(self.now)
        for step in range(4):
            self.press()
            self.check.answer(self.off if lamps is None else lamps[step], self.now)
            self.wait(1)

    @property
    def state(self):
        return self.check.state()

    def results(self):
        return [details for event, details in self.logs if event == 'check']


class MicCheckTests(unittest.TestCase):
    def shows(self, call, **expected):
        self.assertEqual({key: call.state[key] for key in expected}, expected)

    def test_single_failure_needs_one_answer(self):
        call = Call()
        call.windows = True
        call.wait(0.4, loud=True)
        self.shows(call, muted=True, doubt=None, ask=None)
        call.wait(0.4, loud=True)
        self.shows(call, muted=None, doubt='heard', ask='first')
        call.wait(HEARD_FOR + 1)
        self.shows(call, muted=None, doubt='unknown', ask='first')
        call.wait(1, loud=True)
        self.shows(call, doubt='heard')
        self.assertTrue(call.check.sync())
        self.assertFalse(call.check.sync())
        call.wait(600, loud=True)
        self.shows(call, muted=False, doubt=None, ask=None, unreliable=False)
        call.windows = False
        call.wait(0.1)
        call.windows = True
        call.wait(0.1)
        self.shows(call, muted=True)  # Follows Windows again.
        self.assertEqual(call.results(), [dict(outcome='answered')])

    def test_windows_that_comes_to_its_senses_takes_the_question_back(self):
        call = Call()
        call.lie()
        call.windows = False
        call.wait(0.1)
        self.shows(call, muted=False, doubt=None, ask=None)
        self.assertFalse(call.check.sync())

    def test_asks_twice_at_most_and_then_says_it_does_not_know(self):
        call = Call()
        for ask in ('first', 'again'):
            call.lie()
            self.shows(call, doubt='heard', ask=ask)
            call.check.sync()
        for _ in range(3):
            call.lie()
            self.shows(call, muted=None, doubt='heard', ask=None, unreliable=True)
            call.wait(HEARD_FOR + 1)
            self.shows(call, muted=None, doubt='unknown', ask=None)
        self.assertEqual([item['outcome'] for item in call.results()], ['answered', 'answered', 'gave_up'])

    def test_unanswered_questions_count_too(self):
        call = Call()
        seen = []
        for _ in range(4):
            call.lie()
            seen.append(call.state['ask'])
        self.assertEqual(seen, ['first', 'again', None, None])

    def test_not_now_lasts_until_the_end_but_the_warning_stays(self):
        call = Call()
        call.lie()
        self.assertTrue(call.check.decline())
        for _ in range(3):
            self.shows(call, muted=None, doubt='heard', ask=None)
            call.lie()
        self.assertTrue(call.check.start(call.now))  # By hand it is still possible.

    def test_silence_with_the_microphone_on_is_not_a_fault(self):
        call = Call()
        call.wait(600)
        self.shows(call, muted=False, doubt=None, ask=None)

    def test_a_field_that_agrees_with_the_lamp_leads_the_icon(self):
        for inverted in (False, True):
            call = Call('field', inverted=inverted)
            call.lie()
            call.test()
            self.assertEqual(call.state['check']['seen'], ['field'] * 4)
            self.assertEqual(call.state['check']['outcome'], 'field')
            self.assertEqual(call.results()[-1]['field'], dict(KEY, inverted=inverted))
            self.shows(call, muted=False, doubt=None, unreliable=False)
            call.press()
            self.shows(call, muted=True)
            call.check.switched(False)  # The ring. The headset follows it.
            call.off = False
            self.shows(call, muted=False)
            call.press()
            self.shows(call, muted=True)

    def test_presses_alone_lead_the_icon_from_the_last_answer(self):
        call = Call('press')
        call.lie()
        call.test()
        self.shows(call, muted=False, doubt=None)
        self.assertEqual(call.state['check']['outcome'], 'presses')
        call.press()
        self.shows(call, muted=True)
        call.check.tell('changed', dict(windows_before=True, windows_after=False))
        self.shows(call, muted=False)
        call.check.switched(True)
        self.shows(call, muted=True)
        # A press during our own switching: what the ring did counts.
        call.check.tell('pressed', dict(windows_before=True, windows_after=False, windows_followed=None, changes=[]))
        self.shows(call, muted=True)
        call.wait(1, loud=True)
        self.shows(call, muted=None, doubt='heard', ask=None, unreliable=True)

    def test_a_press_the_headset_still_reports_is_not_a_fault(self):
        call = Call()
        call.windows = True
        for _ in range(20):
            call.now += 0.1
            call.check.look(True, call.now, pressing=True)
            call.check.hear(0.3, call.now)
        self.shows(call, muted=True, doubt=None)

    def test_a_silent_headset_is_honestly_unknown_until_the_ring_is_used(self):
        call = Call('nothing')
        call.lie()
        call.test()
        self.assertEqual(call.state['check']['outcome'], 'nothing')
        self.shows(call, muted=None, doubt='unknown', unreliable=True)
        call.check.switched(True)
        self.shows(call, muted=True, doubt=None)
        self.assertTrue(call.check.cancel())  # Puts the result away.
        self.assertIsNone(call.state['check'])

    def test_answers_that_agree_with_nothing_are_not_believed(self):
        for lamps in ((True, True, True, True), (True, True, False, True)):
            call = Call('press')
            call.test(lamps)
            self.assertEqual(call.state['check']['outcome'], 'unclear')
            self.shows(call, doubt='unknown', unreliable=True)

    def test_windows_that_is_right_stays_in_charge(self):
        call = Call(follows=True)
        call.test()
        self.assertEqual(call.state['check']['outcome'], 'works')
        call.press()
        self.shows(call, muted=True, doubt=None, unreliable=False)

    def test_checks_by_hand_do_not_use_up_the_questions(self):
        call = Call(follows=True)
        call.test()
        call.test()
        call.lie()
        self.shows(call, ask='first', unreliable=False, check=None)

    def test_the_press_may_be_reported_after_the_answer(self):
        call = Call()
        call.check.start(call.now)
        self.assertTrue(call.check.answer(True, call.now))
        self.assertFalse(call.check.answer(False, call.now))
        self.assertTrue(call.state['check']['reading'])
        call.press()
        call.wait(0.3)
        self.assertEqual((call.state['check']['step'], call.state['check']['seen']), (2, ['press', 'nothing']))

    def test_unplugging_cancels_the_check_and_what_was_found(self):
        call = Call()
        call.check.start(call.now)
        call.press()
        call.windows = None
        call.wait(0.1)
        self.shows(call, muted=None, doubt=None, ask=None, check=None)
        self.assertEqual(call.results()[-1]['reason'], 'unplugged')
        call.windows = False
        call.test()
        self.assertIsNotNone(call.check.follow)
        call.check.tell('chosen', {})  # It was back before anybody noticed.
        self.assertIsNone(call.check.follow)
        self.shows(call, muted=False)

    def test_the_ring_and_a_long_absence_cancel_the_check(self):
        call = Call()
        call.check.start(call.now)
        call.check.switched(True)
        self.assertIsNone(call.state['check'])
        call.check.start(call.now)
        call.wait(ABANDONED + 1)
        self.assertIsNone(call.state['check'])
        self.assertEqual([item['reason'] for item in call.results()], ['switched', 'abandoned'])

    def test_no_second_notice_during_a_check(self):
        call = Call()
        call.check.start(call.now)
        call.lie()
        self.shows(call, muted=None, doubt='heard', ask=None)
        self.assertIsNotNone(call.state['check'])


class MicCheckServiceTests(unittest.TestCase):
    def setUp(self):
        self.folder = self.enterContext(workspace_temp())
        self.mirror = Mirror()

    def serve(self, microphone, **session):
        service = CallService(lambda _: DemoSession(self.folder, pace=0.02, **session), lambda: DEVICES, self.mirror,
                              microphone=microphone)
        self.addCleanup(service.close)
        service.snapshot()
        service.refresh_devices()
        return service

    def refused(self, service, code, name, **arguments):
        with self.assertRaises(CommandError) as refusal:
            service.command(name, arguments)
        self.assertEqual(refusal.exception.code, code)

    def test_commands_end_with_the_call_and_never_switch_anything(self):
        name = DEVICES['mic'][0]['name']
        windows = Windows(**{name: True})
        service = self.serve(windows.microphone(self.folder), talking=True)
        self.refused(service, 'no_session', 'start_mic_check')
        service.start(mic='1', system='2')
        windows.on_write = lambda: self.fail('the check must not switch the microphone')
        self.assertTrue(self.mirror.wait(lambda m: m.state['microphone']['ask'] == 'first'))
        self.assertIsNone(self.mirror.state['microphone']['muted'])
        self.refused(service, 'bad_arguments', 'answer_mic_check', lamp='да')
        self.refused(service, 'no_check', 'answer_mic_check', lamp=True)
        self.assertTrue(service.command('sync_mic', {}))
        self.assertIs(self.mirror.state['microphone']['muted'], False)
        self.assertFalse(service.command('skip_mic_check', {}))
        self.assertTrue(service.command('start_mic_check', {}))
        self.assertFalse(service.command('start_mic_check', {}))
        self.assertEqual(self.mirror.state['microphone']['check']['step'], 1)
        windows.on_write = lambda: None
        service.command('stop', {})
        self.assertIsNone(self.mirror.state['microphone']['check'])
        self.refused(service, 'no_session', 'cancel_mic_check')
        self.assertTrue(self.mirror.wait(lambda m: m.state['session']['phase'] == 'done'))
        logged = [item['details'] for item in self.mirror.microphone_logs if item['event'] == 'check']
        self.assertEqual([item['outcome'] for item in logged], ['answered', 'cancelled'])
        self.assertNotIn(name, json.dumps(logged, ensure_ascii=False))
        service.start(system='2')  # Another call, without a microphone.
        self.assertEqual(self.mirror.state['microphone'], dict(muted=None, left_off=False, doubt=None, unreliable=False,
                                                               ask=None, check=None))
        self.refused(service, 'microphone', 'start_mic_check')

    def test_the_ring_reaches_a_microphone_windows_already_calls_off(self):
        name = DEVICES['mic'][0]['name']
        windows = Windows(**{name: True})
        service = self.serve(windows.microphone(self.folder), talking=True)
        service.start(mic='1')
        self.assertTrue(self.mirror.wait(lambda m: m.state['microphone']['doubt']))
        writes = []
        windows.on_write = lambda: writes.append(windows.muted[name])
        service.command('mute_mic', dict(muted=True))
        self.assertEqual(writes, [True, False])  # Off and on again: the headset hears only about changes.
        self.assertTrue(windows.muted[name])
        self.assertIsNone(service.mic_check.doubt)

    def test_the_result_is_logged_after_the_limit(self):
        service = self.serve(None)
        for _ in range(60):
            service.microphone_log('pressed', {})
        service.microphone_log('check', dict(outcome='nothing'))
        self.assertEqual([item['event'] for item in self.mirror.microphone_logs][-2:], ['limit', 'check'])
        for _ in range(60):
            service.microphone_log('check', {})
        self.assertEqual(len(self.mirror.microphone_logs), 50)

    def test_the_invented_headset_shows_the_whole_way(self):
        headset = DemoHeadset('field', pace=0.25)
        service = CallService(lambda _: DemoSession(self.folder, 0.02, lambda: headset.off, talking=True), lambda: DEVICES,
                              lambda message: (headset.show(message), self.mirror(message)),
                              microphone=demo_microphone(self.folder, headset))
        self.addCleanup(service.close)
        service.snapshot()
        service.refresh_devices()
        service.start(mic='1')
        for ask in ('first', 'again'):
            self.assertTrue(self.mirror.wait(lambda m: m.state['microphone']['ask'] == ask), ask)
            service.command('sync_mic' if ask == 'first' else 'start_mic_check', {})
        for step in range(1, 5):
            self.assertTrue(self.mirror.wait(lambda m: m.state['microphone']['check']['step'] == step))
            time.sleep(0.8)  # The button presses itself.
            service.command('answer_mic_check', dict(lamp=step % 2 == 1))
        self.assertTrue(self.mirror.wait(lambda m: m.state['microphone']['check']['outcome']))
        self.assertEqual(self.mirror.state['microphone']['check']['outcome'], 'field')
        self.assertIs(self.mirror.state['microphone']['muted'], False)


if __name__ == '__main__':
    unittest.main()
