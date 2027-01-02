"""Nothing that is not proved to be ours is written to or deleted by the import of Video Descriptor. All of it is invented."""

import json
import os
from pathlib import Path
import subprocess
import unittest
from unittest.mock import patch
from uuid import uuid4

from archive import list_calls
from demo import invent_vd
from test_session import workspace_temp
from session import write_transcript
import vd_import
import vd_library

FOREIGN = 'new-' + 'a' * 32


class Killed(BaseException):
    pass


def link(place, target):
    """A junction needs no rights, unlike a symbolic link."""
    if os.name == 'nt':
        subprocess.run(['cmd', '/c', 'mklink', '/J', str(place), str(target)], check=True, capture_output=True)
    else:
        place.symlink_to(target, target_is_directory=True)


class SweepTests(unittest.TestCase):
    def setUp(self):
        self.root = self.enterContext(workspace_temp())
        self.vd = invent_vd(self.root / 'vd')
        self.recordings = self.root / 'recordings'
        self.recordings.mkdir()
        self.place = self.recordings / vd_import.LOCK

    def files(self, folder):
        return {str(path.relative_to(folder)): path.read_bytes() if path.is_file() else None for path in folder.rglob('*')}

    def foreign(self, folder):
        (folder / FOREIGN).mkdir(parents=True)
        (folder / FOREIGN / 'notes.txt').write_text('чужое', encoding='utf-8')
        return self.files(folder)

    def killed(self):
        """What a killed import leaves."""
        before = set(self.place.iterdir()) if self.place.is_dir() else set()
        real = vd_import.write_new

        def killed(path, data):
            if path.name == vd_import.INFO:
                raise Killed
            real(path, data)

        with patch('vd_import.write_new', killed), patch('vd_import.remove'), self.assertRaises(Killed):
            vd_import.run(self.vd, self.recordings)
        return next(path for path in self.place.iterdir() if path not in before and path.is_dir())

    def unlink(self, path):
        if os.path.lexists(path):
            os.rmdir(path) if os.name == 'nt' else path.unlink()

    def test_foreign_folder_with_our_name_is_not_touched(self):
        before = self.foreign(self.place)
        vd_import.sweep(self.recordings)
        self.assertEqual(self.files(self.place), before)
        with self.assertRaises(OSError):  # Not a sign of our import here: it is not ours to write to.
            vd_import.run(self.vd, self.recordings)
        self.assertEqual(self.files(self.place), before)
        self.assertEqual(list_calls(self.recordings), [])

    def test_foreign_folder_beside_our_lock_stays(self):
        vd_import.run(self.vd, self.recordings)
        before = self.foreign(self.place)
        vd_import.sweep(self.recordings)
        vd_import.run(self.vd, self.recordings)
        self.assertEqual(self.files(self.place), before)

    def test_linked_place_is_refused(self):
        elsewhere = self.root / 'elsewhere'
        for ours in (False, True):
            with self.subTest(ours=ours):
                if ours:  # Even what looks like ours is not followed.
                    self.killed()
                    self.place.rename(elsewhere)
                    before = self.files(elsewhere)
                else:
                    before = self.foreign(elsewhere)
                link(self.place, elsewhere)
                try:
                    vd_import.sweep(self.recordings)
                    with self.assertRaises(OSError):
                        vd_import.run(self.vd, self.recordings)
                    self.assertEqual(self.files(elsewhere), before)
                finally:
                    self.unlink(self.place)
                    elsewhere.rename(self.root / f'was-{ours}')

    def test_linked_stage_is_not_followed(self):
        stage = self.killed()
        elsewhere = self.root / 'elsewhere'
        stage.rename(elsewhere)
        before = self.files(elsewhere)
        link(stage, elsewhere)
        self.addCleanup(self.unlink, stage)
        vd_import.sweep(self.recordings)
        self.assertEqual(self.files(elsewhere), before)
        self.assertTrue(os.path.lexists(stage))

    def test_ours_is_swept_and_nothing_else(self):
        stage = self.killed()
        vd_import.sweep(self.recordings)
        self.assertFalse(stage.exists())
        self.assertTrue(vd_import.run(self.vd, self.recordings)['moved'])

    def test_any_doubt_keeps_everything(self):
        def copied(stage):
            other = stage.with_name(FOREIGN)
            stage.rename(self.root / 'kept')
            other.mkdir()
            for path in (self.root / 'kept').iterdir():
                if path.is_file():
                    (other / path.name).write_bytes(path.read_bytes())
            return other

        def renamed(stage):
            stage.rename(stage.with_name(FOREIGN))
            return stage.with_name(FOREIGN)

        def same_name(stage):  # The name is the same, the folder is not.
            stage.rename(self.root / 'first')
            stage.mkdir()
            for path in (self.root / 'first').iterdir():
                if path.is_file():
                    (stage / path.name).write_bytes(path.read_bytes())

        def strange(name):
            def add(stage):
                (stage / name).write_text('чужое', encoding='utf-8')
            return add

        def folder(stage):
            (stage / vd_import.NOTES).mkdir()

        def no_mark(stage):
            (stage / vd_import.MARK).unlink()

        def broken_mark(stage):
            (stage / vd_import.MARK).write_text('[1, 2', encoding='utf-8')

        def inner(stage):
            (stage / ('.transcript-' + 'b' * 32)).mkdir()
            (stage / ('.transcript-' + 'b' * 32) / 'mine.txt').write_text('чужое', encoding='utf-8')

        for change in (copied, renamed, same_name, strange('notes.txt'), strange('mic.wav'), folder, no_mark, broken_mark, inner):
            with self.subTest(getattr(change, '__qualname__', change)):
                stage = self.killed()
                stage = change(stage) or stage
                before = self.files(stage)
                vd_import.sweep(self.recordings)
                self.assertTrue(stage.is_dir())
                self.assertEqual(self.files(stage), before)
                stage.rename(self.root / f'done-{uuid4().hex}')
                for name in ('kept', 'first'):
                    if (self.root / name).exists():
                        (self.root / name).rename(self.root / f'done-{uuid4().hex}')

    @unittest.skipUnless(os.name == 'nt', 'Windows keeps an open folder in its place')
    def test_place_and_stage_cannot_be_replaced_during_the_work(self):
        real, tried = vd_import.write_new, []

        def replace(file, data):
            for path in (file.parent, file.parent.parent) if file.name == 'session.json' else ():
                try:
                    path.rename(self.root / f'taken-{len(tried)}')
                except OSError:
                    tried.append(path)
            real(file, data)

        with patch('vd_import.write_new', replace):
            self.assertEqual(vd_import.run(self.vd, self.recordings)['moved'], 2)
        self.assertEqual(len(tried), 4)

    def test_failed_record_keeps_what_someone_has_put_there(self):
        real = vd_import.write_new
        for name in ('mine.txt', vd_import.ARTICLE):
            with self.subTest(name):
                def fail(path, data):
                    if path.name == 'session.txt':
                        (path.parent / name).write_text('чужое', encoding='utf-8')
                        raise OSError('disk')
                    real(path, data)

                recordings = self.root / f'recordings-{uuid4().hex}'
                with patch('vd_import.write_new', fail):
                    self.assertEqual(vd_import.run(self.vd, recordings)['moved'], 0)
                kept = list((recordings / vd_import.LOCK).rglob(name))
                self.assertEqual([path.read_text(encoding='utf-8') for path in kept], ['чужое', 'чужое'])
                self.assertTrue(all((path.parent / 'session.json').is_file() for path in kept))  # All of it, not only the strange.

    def test_full_disk_leaves_nothing(self):
        for failed in (1, 3, 5):  # Also in the middle of a file.
            with self.subTest(failed):
                real, times = os.fsync, []

                def full(number):
                    times.append(number)
                    if len(times) == failed:
                        raise OSError('disk')
                    real(number)

                recordings = self.root / f'recordings-{failed}'
                with patch('vd_import.os.fsync', full):
                    self.assertEqual(vd_import.run(self.vd, recordings)['moved'], 1)
                left = [path for path in (recordings / vd_import.LOCK).iterdir() if path.is_dir()]
                self.assertEqual(left, [])

    def test_transcript_is_the_same_as_of_a_call(self):
        rows = vd_import.rows_of(vd_library.read_record(self.vd, vd_library.list_records(self.vd)[0]['id']))
        self.assertTrue(rows)
        write_transcript(self.root, rows)
        for name, data in vd_import.transcript(rows).items():
            self.assertEqual(data, (self.root / name).read_bytes())

    def test_names_already_taken_are_never_written_through(self):
        """A hard link, put into the new folder before our first file, leads to somebody's file outside."""
        identity = vd_import.Folder.identity
        names = (vd_import.MARK, vd_import.NOTES, vd_import.ARTICLE, vd_import.INFO, vd_import.INFO + '.part',
                 vd_import.DATABASE, 'session.json', 'session.txt')
        for name in names:
            with self.subTest(name):
                outside = self.root / f'outside-{uuid4().hex}'
                outside.write_text('чужое', encoding='utf-8')
                linked, recordings = [], self.root / f'recordings-{uuid4().hex}'

                def taken(folder):
                    if folder.path not in linked and not (folder.path / vd_import.MARK).exists():
                        linked.append(folder.path)
                        os.link(outside, folder.path / name)
                    return identity(folder)

                with patch.object(vd_import.Folder, 'identity', taken):
                    report = vd_import.run(self.vd, recordings)
                self.assertEqual(outside.read_text(encoding='utf-8'), 'чужое')
                self.assertEqual((report['moved'], len(linked)), (0, 2))
                for stage in linked:
                    self.assertTrue((stage / name).samefile(outside))
                self.assertEqual(list_calls(recordings), [])

    def test_ledger_is_not_written_through_a_name_already_taken(self):
        outside = self.root / 'outside'
        outside.write_text('чужое', encoding='utf-8')
        for name in (vd_import.LEDGER, vd_import.LEDGER + '.part'):
            os.link(outside, self.recordings / name)
        self.assertEqual(vd_import.run(self.vd, self.recordings)['moved'], 2)
        self.assertEqual(outside.read_text(encoding='utf-8'), 'чужое')
        self.assertEqual(vd_import.run(self.vd, self.recordings)['before'], 2)

    def test_known_name_with_strange_words_keeps_everything(self):
        for name in (vd_import.ARTICLE, vd_import.NOTES, vd_import.INFO, 'session.txt', 'session.json', vd_import.DATABASE):
            with self.subTest(name):
                stage = self.killed()
                with (stage / name).open('ab') as file:  # A new file, or words added to ours.
                    file.write('чужое'.encode())
                before = self.files(stage)
                vd_import.sweep(self.recordings)
                self.assertTrue(stage.is_dir())
                self.assertEqual(self.files(stage), before)
                stage.rename(self.root / f'done-{uuid4().hex}')

    def test_nothing_is_written_by_a_start_without_an_import(self):
        vd_import.sweep(self.recordings)
        self.place.mkdir()
        vd_import.sweep(self.recordings)
        self.assertEqual(list(self.place.iterdir()), [])


if __name__ == '__main__':
    unittest.main()
