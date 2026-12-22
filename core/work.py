"""Incremental results on the recording clock."""

from copy import deepcopy
import threading
import time


def merge(target, pieces):
    for key, value in pieces.items():
        if key == 'loudness':
            if key not in target:
                target[key] = {'from': value['from'], 'values': []}
            target[key]['values'].extend(value['values'])
        else:
            target.setdefault(key, []).extend(value)


class Work:
    def __init__(self, send, clock=time.monotonic):
        self.send, self.clock = send, clock
        self.lock = threading.RLock()
        self.jobs = {}

    def queued(self, call, job, queue, duration_s=None):
        with self.lock:
            key = call, job
            if key not in self.jobs:
                self.jobs[key] = dict(message=dict(call=call, job=job, seq=0, state='queued',
                                                  queue=None, at_s=None, duration_s=duration_s),
                                      ready={}, pending={}, last=None)
            item = self.jobs[key]
            if item['message']['queue'] != queue:
                item['message'].update(queue=queue, state='queued')
                self.emit(item)

    def started(self, call, job, duration_s=None):
        with self.lock:
            item = self.jobs[call, job]
            item['message'].update(state='working', queue=0, at_s=0)
            if duration_s is not None:
                item['message']['duration_s'] = duration_s
            self.emit(item)

    def add(self, call, job, at_s=None, duration_s=None, **pieces):
        with self.lock:
            item = self.jobs[call, job]
            if at_s is not None:
                item['message']['at_s'] = at_s
            if duration_s is not None:
                item['message']['duration_s'] = duration_s
            merge(item['pending'], pieces)
            self.flush()

    def flush(self):
        with self.lock:
            for item in self.jobs.values():
                if item['pending'] and self.clock() - item['last'] >= .25:
                    self.emit(item)

    def flush_job(self, call, job):
        with self.lock:
            item = self.jobs.get((call, job))
            if item and item['pending']:
                self.emit(item)

    def emit(self, item):
        message = item['message']
        message['seq'] += 1
        payload = dict(message)
        if item['pending']:
            payload['add'] = item['pending']
            merge(item['ready'], item['pending'])
            item['pending'] = {}
        item['last'] = self.clock()
        self.send(type='work', work=payload)

    def finish(self, call, job, state, reason=None, revise=None):
        with self.lock:
            item = self.jobs.pop((call, job), None)
            if item is None:
                return
            if item['pending']:
                self.emit(item)
            item['message']['state'] = state
            if reason is not None:
                item['message']['reason'] = reason
            if revise is not None:
                # Final pieces that replace everything sent before for this job.
                item['message']['revise'] = revise
            self.emit(item)

    def snapshot(self, call=None):
        with self.lock:
            result = []
            for item in self.jobs.values():
                message = item['message']
                if call is None or message['call'] == call:
                    payload = dict(message)
                    # The snapshot replaces the receiver's state, including buffered pieces.
                    merge(item['ready'], item['pending'])
                    item['pending'] = {}
                    ready = deepcopy(item['ready'])
                    if ready:
                        payload['add'] = ready
                    result.append(payload)
            return result
