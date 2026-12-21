import json
import unittest
from unittest.mock import patch

from projects import Projects
from session import recording_lock
from test_projects import ProjectTests as Base


class BulkDeleteTests(unittest.TestCase):
    call, create, view, refuse = Base.call, Base.create, Base.view, Base.refuse

    def setUp(self):
        Base.setUp(self)
        self.trash = self.root / 'trash'
        self.trash.mkdir()
        self.stuck = set()

        def move(source, target):
            if source.name in self.stuck:
                raise OSError('invented')
            source.rename(target / source.name)
        self.service.remove = lambda folder: move(folder, self.trash)
        self.service.restore = lambda folder, _: move(self.trash / folder.name, folder.parent)

    def delete(self, calls=(), projects=(), **args):
        return self.service.command('delete_items', dict(calls=list(calls), projects=list(projects), **args))

    def undo(self, answer):
        return self.service.command('restore_items', dict(undo=answer['undo']))

    def left(self):
        self.service.list_calls()
        return {c['id'] for c in self.mirror.state['calls']}

    def stored(self):
        return [(p['title'], p['calls']) for p in Projects(self.recordings.folder).read()]

    def codes(self, answer, field='skipped'):
        return {item['id']: item['code'] for item in answer[field]}

    def test_records_and_projects_go_once_and_come_back_as_they_were(self):
        one, two, three, loose, kept = (self.call(f'Курс {i}') for i in range(1, 6))
        first = self.create([one, two], 'Первый')
        second = self.service.command('create_project', dict(calls=[three], title='Второй'))['project']
        before = self.stored()
        answer = self.delete([loose, one, loose], [first, first, second])
        self.assertEqual(sorted(answer['deleted']), sorted([one, two, three, loose]))
        self.assertEqual((answer['projects'], answer['skipped']), ([first, second], []))
        self.assertEqual(self.left(), {kept})
        self.assertEqual(self.stored(), [])
        back = self.undo(answer)
        self.assertEqual((sorted(back['restored']), back['projects'], back['failed']), (sorted(answer['deleted']), [first, second], []))
        self.assertEqual(self.stored(), before)
        self.assertEqual(self.left(), {first, second, loose, kept})
        self.refuse('unknown_call', 'restore_items', undo=answer['undo'])

    def test_projects_can_go_without_their_records(self):
        one, two, loose = self.call(), self.call('Курс 2'), self.call('Другое')
        project = self.create([one, two])
        before = self.stored()
        # A record chosen together with its project belongs to the project.
        answer = self.delete([one, loose], [project], keep_calls=True)
        self.assertEqual((answer['deleted'], answer['projects']), ([loose], [project]))
        self.assertEqual(self.left(), {one, two})
        self.undo(answer)
        self.assertEqual(self.stored(), before)

    def test_busy_records_stay_with_a_reason_and_their_project_too(self):
        one, two, separate, loose = self.call(), self.call('Курс 2'), self.call('Окно'), self.call('Другое')
        project = self.create([one, two])
        self.service.command('read_call', dict(call=separate))
        with recording_lock(self.recordings.folder / two):
            answer = self.delete([separate, loose, 'нет такой'], [project, 'project-x'])
        self.assertEqual(self.codes(answer), {separate: 'busy', two: 'busy', project: 'project_kept',
                                              'нет такой': 'unknown_call', 'project-x': 'unknown_project'})
        self.assertTrue(all(item['message'] for item in answer['skipped']))
        self.assertEqual(sorted(answer['deleted']), sorted([one, loose]))
        self.assertEqual([i['id'] for i in self.view(project)['items']], [two])
        self.undo(answer)
        self.assertEqual(self.stored(), [('Курс', [one, two])])

    def test_the_live_call_is_never_deleted(self):
        from test_archive import ArchiveTests
        case = ArchiveTests('test_a_call_is_deleted_whole_and_nothing_else_is')
        case.setUp()
        self.addCleanup(case.doCleanups)
        case.service.command('start', dict(mic='1'))
        live = case.session['id']
        answer = case.service.command('delete_items', dict(calls=[live], projects=[]))
        self.assertEqual((answer['changed'], answer['deleted'], answer['undo'], self.codes(answer)), (False, [], None, {live: 'busy'}))
        self.assertTrue((case.recordings.folder / live).exists())

    def test_a_failure_in_the_middle_tells_what_stayed(self):
        one, two, three = self.call(), self.call('Курс 2'), self.call('Курс 3')
        project = self.create([one, two])
        self.stuck = {two}
        answer = self.delete([three], [project])
        self.assertEqual(sorted(answer['deleted']), sorted([one, three]))
        self.assertEqual(self.codes(answer), {two: 'storage', project: 'project_kept'})
        # The record is not busy, it could not be deleted: the words about the project suit both.
        self.assertEqual(answer['skipped'][-1]['message'], 'В проекте остались неудалённые записи.')
        self.assertEqual(self.left(), {project})

    def test_undo_can_be_repeated_for_what_did_not_come_back(self):
        one, two = self.call(), self.call('Курс 2')
        project = self.create([one, two])
        before = self.stored()
        answer = self.delete([], [project])
        self.stuck = {one}
        back = self.undo(answer)
        self.assertEqual((back['restored'], self.codes(back, 'failed')), ([two], {one: 'storage'}))
        self.assertEqual(self.stored(), [('Курс', [two])])
        self.stuck = set()
        self.assertEqual(self.undo(answer)['restored'], [one])
        self.assertEqual(self.stored(), before)

    def test_undo_respects_what_was_changed_after_the_deletion(self):
        one, two, three, new = (self.call(f'Курс {i}') for i in range(1, 5))
        project = self.create([one, two, three])
        answer = self.delete([two])
        self.service.command('rename_project', dict(project=project, title='Новое имя'))
        self.service.command('add_to_project', dict(project=project, calls=[new]))
        self.service.command('remove_from_project', dict(project=project, call=three))
        self.undo(answer)
        self.assertEqual(self.stored(), [('Новое имя', [one, two, new])])
        gone = self.delete([], [project], keep_calls=True)
        self.service.command('create_project', dict(calls=[two], title='Другой'))
        self.undo(gone)
        self.assertEqual(self.stored(), [('Новое имя', [one, new]), ('Другой', [two])])

    def test_the_open_project_closes_or_follows_its_records(self):
        one, two = self.call(), self.call('Курс 2')
        project = self.create([one, two])
        self.service.open_project(project)
        first = self.delete([one])
        self.assertEqual([i['id'] for i in self.mirror.state['session']['items']], [two])
        self.undo(first)
        self.assertEqual([i['id'] for i in self.mirror.state['session']['items']], [one, two])
        self.delete([], [project])
        self.assertIsNone(self.mirror.state['session'])

    def test_a_project_list_that_cannot_be_written_is_told_and_repaired_by_undo(self):
        one, two = self.call(), self.call('Курс 2')
        project = self.create([one, two])
        before = self.stored()
        with patch.object(Projects, 'write', side_effect=OSError('invented')):
            answer = self.delete([], [project])
        self.assertEqual((sorted(answer['deleted']), answer['projects'], self.codes(answer)), ([one, two], [], {project: 'storage'}))
        self.assertTrue(all(i['missing'] for i in self.view(project)['items']))
        self.undo(answer)
        self.assertEqual(self.stored(), before)
        self.assertFalse(any(i['missing'] for i in self.view(project)['items']))

    def test_nothing_is_touched_when_the_request_or_the_projects_are_broken(self):
        one = self.call()
        for calls, projects, keep in (([], [], False), ('x', [], False), ([1], [], False), ([one], [], 1)):
            self.refuse('bad_arguments', 'delete_items', calls=calls, projects=projects, keep_calls=keep)
        (self.recordings.folder / 'projects.json').write_text('{broken', encoding='utf-8')
        self.refuse('storage', 'delete_items', calls=[one], projects=[])
        self.assertTrue((self.recordings.folder / one).exists())

    def test_a_restored_record_reads_the_same(self):
        one = self.call('Планёрка')
        path = self.recordings.folder / one / 'recording.json'
        before = json.loads(path.read_text(encoding='utf-8'))
        self.undo(self.delete([one]))
        self.assertEqual(json.loads(path.read_text(encoding='utf-8')), before)


if __name__ == '__main__':
    unittest.main()
