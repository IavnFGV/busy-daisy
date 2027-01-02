"""The list of projects is written only through a new file of our own. All of it is invented."""

import os
import unittest
from unittest.mock import patch

from demo import invent_vd
from projects import FILE, Projects
from test_session import workspace_temp
import vd_import


class WriteTests(unittest.TestCase):
    def setUp(self):
        self.root = self.enterContext(workspace_temp())
        self.recordings = self.root / 'recordings'
        self.recordings.mkdir()
        self.outside = self.root / 'outside'
        self.outside.write_text('чужое', encoding='utf-8')
        self.names = FILE, FILE + '.part'

    def project(self):
        return dict(id='project-' + 'a' * 32, title='Лекции', calls=[], saved={})

    def strange(self):
        return sorted(path.name for path in self.recordings.iterdir() if path.name.startswith(FILE) and path.name not in self.names)

    def test_import_does_not_write_through_a_taken_name(self):
        part = self.recordings / (FILE + '.part')
        os.link(self.outside, part)
        report = vd_import.run(invent_vd(self.root / 'vd'), self.recordings)
        self.assertEqual(self.outside.read_text(encoding='utf-8'), 'чужое')
        self.assertTrue(part.samefile(self.outside))
        self.assertEqual(report['projects'], 1)
        self.assertEqual(len(Projects(self.recordings).read()), 1)
        self.assertEqual(self.strange(), [])

    def test_linked_list_is_replaced_and_not_written_into(self):
        os.link(self.outside, self.recordings / FILE)
        Projects(self.recordings).write([self.project()])
        self.assertEqual(self.outside.read_text(encoding='utf-8'), 'чужое')
        self.assertEqual(Projects(self.recordings).read(), [self.project()])

    def test_failure_keeps_the_list_and_what_is_not_ours(self):
        projects = Projects(self.recordings)
        projects.write([self.project()])
        before = (self.recordings / FILE).read_bytes()
        os.link(self.outside, self.recordings / (FILE + '.part'))
        with patch('pathlib.Path.replace', side_effect=OSError('disk')), self.assertRaises(OSError):
            projects.write([])
        self.assertEqual((self.recordings / FILE).read_bytes(), before)
        self.assertEqual(self.strange(), [])
        self.assertTrue((self.recordings / (FILE + '.part')).samefile(self.outside))

    def test_name_taken_just_now_is_refused_and_kept(self):
        with patch('projects.uuid4') as number:
            number.return_value.hex = 'b' * 32
            taken = self.recordings / f'{FILE}.{"b" * 32}.part'
            os.link(self.outside, taken)
            with self.assertRaises(FileExistsError):
                Projects(self.recordings).write([])
        self.assertEqual(self.outside.read_text(encoding='utf-8'), 'чужое')
        self.assertTrue(taken.samefile(self.outside))


if __name__ == '__main__':
    unittest.main()
