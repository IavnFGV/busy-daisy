import unittest
from unittest.mock import Mock, patch
import threading

from media_jobs import MediaJobs
from test_session import workspace_temp
from work import Work


class WorkTests(unittest.TestCase):
    def setUp(self):
        self.now = 0
        self.messages = []
        self.work = Work(lambda **message: self.messages.append(message['work']), lambda: self.now)

    def test_batch_snapshot_and_finish(self):
        work = self.work
        work.queued('a', 'loudness', 1, 10)
        work.started('a', 'loudness')
        for index in range(3):
            work.add('a', 'loudness', at_s=index, loudness={'from': index, 'values': [index]})
        self.assertEqual(len(self.messages), 2)
        self.now = .25
        work.flush()
        self.assertEqual(self.messages[-1]['add']['loudness'], {'from': 0, 'values': [0, 1, 2]})
        work.add('a', 'loudness', at_s=4, loudness={'from': 3, 'values': [3]})
        snapshot, = work.snapshot('a')
        self.assertEqual(snapshot['add']['loudness']['values'], [0, 1, 2, 3])
        self.assertEqual(snapshot['seq'], 3)
        work.add('a', 'loudness', at_s=5, loudness={'from': 4, 'values': [4]})
        self.now = .5
        work.flush()
        self.assertEqual(self.messages[-1]['add']['loudness'], {'from': 4, 'values': [4]})
        work.add('a', 'loudness', at_s=10, loudness={'from': 5, 'values': [5]})
        work.finish('a', 'loudness', 'done')
        self.assertEqual([m['seq'] for m in self.messages], list(range(1, 7)))
        self.assertEqual(self.messages[-2]['add']['loudness']['values'], [5])
        self.assertEqual(self.messages[-1]['state'], 'done')
        self.assertEqual(work.snapshot(), [])

    def test_revise_only_in_the_final_message(self):
        work = self.work
        work.queued('a', 'speakers', 1, 10)
        work.started('a', 'speakers')
        work.add('a', 'speakers', at_s=4, speakers=[dict(start_s=0, end_s=4, speaker=1, sign='weak')])
        final = [dict(start_s=0, end_s=4, speaker=2, sign='sure')]
        work.finish('a', 'speakers', 'done', revise=dict(speakers=final))
        self.assertEqual(self.messages[-1]['state'], 'done')
        self.assertEqual(self.messages[-1]['revise'], dict(speakers=final))
        self.assertTrue(all('revise' not in message for message in self.messages[:-1]))

    def test_preempt_and_missing(self):
        with workspace_temp() as folder, patch.object(MediaJobs, 'watch'):
            process = Mock()
            process.poll.return_value = None
            process.progress = None
            jobs = MediaJobs(threading.RLock(), Mock(), start=Mock(return_value=process), work=self.work)
            try:
                jobs.enqueue(folder)
                jobs.tick()
                with jobs.live_start():
                    pass
                self.assertEqual([(m['state'], m.get('reason'), m['seq']) for m in self.messages],
                                 [('queued', None, 1), ('working', None, 2), ('skipped', 'busy', 3), ('queued', None, 1)])
                jobs.live = False
                jobs.tick()
                self.assertEqual(self.messages[-1]['state'], 'working')
                jobs.enqueue(folder / 'missing')
                self.assertEqual(self.messages[-1]['reason'], 'missing')
                self.assertEqual(self.messages[-1]['state'], 'skipped')
            finally:
                jobs.close()
