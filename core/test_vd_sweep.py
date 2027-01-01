"""Nothing that is not proved to be ours is written to or deleted by the import of Video Descriptor. All of it is invented."""

import json
import os
from pathlib import Path
import subprocess
import unittest
from unittest.mock import patch

from archive import list_calls
from demo import invent_vd
from test_session import workspace_temp
import vd_import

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
        with patch('vd_import.write_info', side_effect=Killed), patch('vd_import.remove', create=True), \
                patch('vd_import.shutil.rmtree', create=True), self.assertRaises(Killed):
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
                stage.rename(self.root / f'done-{len(list(self.root.iterdir()))}')
                for name in ('kept', 'first'):
                    if (self.root / name).exists():
                        (self.root / name).rename(self.root / f'done-{len(list(self.root.iterdir()))}')

    @unittest.skipUnless(os.name == 'nt', 'Windows keeps an open folder in its place')
    def test_place_and_stage_cannot_be_replaced_during_the_work(self):
        real, tried = vd_import.write_transcript, []

        def replace(folder, rows):
            for path in (folder, folder.parent):
                try:
                    path.rename(self.root / f'taken-{len(tried)}')
                except OSError:
                    tried.append(path)
            real(folder, rows)

        with patch('vd_import.write_transcript', replace):
            self.assertEqual(vd_import.run(self.vd, self.recordings)['moved'], 2)
        self.assertEqual(len(tried), 4)

    def test_failed_record_keeps_what_someone_has_put_there(self):
        def fail(folder, _rows):
            (folder / 'mine.txt').write_text('чужое', encoding='utf-8')
            raise OSError('disk')

        with patch('vd_import.write_transcript', fail):
            self.assertEqual(vd_import.run(self.vd, self.recordings)['moved'], 0)
        self.assertEqual([path.read_text(encoding='utf-8') for path in self.place.rglob('mine.txt')], ['чужое', 'чужое'])

    def test_nothing_is_written_by_a_start_without_an_import(self):
        vd_import.sweep(self.recordings)
        self.place.mkdir()
        vd_import.sweep(self.recordings)
        self.assertEqual(list(self.place.iterdir()), [])


if __name__ == '__main__':
    unittest.main()
