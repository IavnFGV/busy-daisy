import io
import json
import sys
import tempfile
import unittest
from pathlib import Path

import numpy as np

SCRIPTS = Path(__file__).resolve().parent
if str(SCRIPTS) not in sys.path:
    sys.path.insert(0, str(SCRIPTS))

import regression_frames as rf  # noqa: E402


def dark(h=8, w=8, color=(10, 12, 15)):
    return np.full((h, w, 3), color, dtype=np.uint8)


def white(h=8, w=8):
    return np.full((h, w, 3), 255, dtype=np.uint8)


class RegressionFramesTests(unittest.TestCase):
    def make_run(self, frames, times, marks=None):
        base = tempfile.TemporaryDirectory(prefix="regression-frames-")
        self.addCleanup(base.cleanup)
        folder = Path(base.name) / "run"
        (folder / "frames").mkdir(parents=True)
        for index, frame in enumerate(frames, start=1):
            rf.write_frame(folder / "frames" / f"{index:06d}.png", frame)
        rows = ["index,ms"] + [f"{i},{t}" for i, t in enumerate(times, start=1)]
        (folder / "frames.csv").write_text("\n".join(rows) + "\n", encoding="utf-8")
        (folder / "marks.json").write_text(json.dumps(marks or []), encoding="utf-8")
        return folder

    def test_load_run_reads_times_frames_and_marks(self):
        frames = [dark(), white()]
        times = [0, 120]
        marks = [{"name": "момент", "ms": 50}]
        folder = self.make_run(frames, times, marks)
        run = rf.load_run(folder)
        self.assertEqual(run.times, [0, 120])
        self.assertEqual(run.marks, marks)
        self.assertEqual(run.frames[0].shape, (8, 8, 3))
        self.assertTrue(np.array_equal(run.frames[0], dark()))
        self.assertTrue(np.array_equal(run.frames[1], white()))

    def test_load_run_accepts_frames_of_different_sizes(self):
        folder = self.make_run([dark(), dark(6, 6)], [0, 90])
        run = rf.load_run(folder)
        self.assertEqual(run.frames[0].shape, (8, 8, 3))
        self.assertEqual(run.frames[1].shape, (6, 6, 3))

    def test_load_run_missing_frame_raises(self):
        folder = self.make_run([dark()], [0])
        run = rf.load_run(folder)
        with self.assertRaises(FileNotFoundError):
            run.frames[1]

    def test_difference_identical_frames_is_zero(self):
        frame = dark()
        self.assertEqual(rf.difference(frame, frame), 0.0)

    def test_difference_found_case(self):
        diff = rf.difference(dark(), white())
        self.assertGreater(diff, 0.0)
        self.assertLessEqual(diff, 1.0)

    def test_difference_size_mismatch_is_one(self):
        self.assertEqual(rf.difference(dark(), np.zeros((4, 4, 3), np.uint8)), 1.0)

    def test_ssim_identical_frames_is_one(self):
        frame = dark()
        self.assertAlmostEqual(rf.ssim(frame, frame), 1.0)

    def test_ssim_found_case(self):
        self.assertLess(rf.ssim(dark(), white()), 1.0)

    def test_ssim_size_mismatch_raises(self):
        with self.assertRaises(ValueError):
            rf.ssim(dark(), np.zeros((4, 4, 3), np.uint8))

    def test_flashes_transition_a_to_b_is_not_flash(self):
        folder = self.make_run([dark(), white()], [0, 100])
        run = rf.load_run(folder)
        self.assertEqual(rf.flashes(run), [])

    def test_flashes_a_b_a_within_60ms_is_flash(self):
        folder = self.make_run([dark(), white(), dark()], [0, 30, 60])
        run = rf.load_run(folder)
        flashes = rf.flashes(run)
        self.assertEqual(len(flashes), 1)
        start, end, strength = flashes[0]
        self.assertEqual((start, end), (1, 2))
        self.assertGreaterEqual(strength, 0.08)

    def test_flashes_a_b_a_over_900ms_is_not_flash(self):
        folder = self.make_run([dark(), white(), dark()], [0, 450, 900])
        run = rf.load_run(folder)
        self.assertEqual(rf.flashes(run), [])

    def test_flashes_smooth_movement_is_not_flash(self):
        first = dark()
        second = first.copy()
        second[0, 0] = (5, 5, 5)
        third = second.copy()
        third[0, 1] = (5, 5, 5)
        folder = self.make_run([first, second, third], [0, 50, 100])
        run = rf.load_run(folder)
        self.assertEqual(rf.flashes(run), [])

    def test_white_share_found_case(self):
        frame = dark(30, 30)
        frame[2:22, 2:22] = 255
        frame[25:30, 25:30] = 255
        share = rf.white_share(frame)
        self.assertAlmostEqual(share, 425.0 / 900.0)

    def test_white_share_not_found_case(self):
        self.assertEqual(rf.white_share(dark()), 0.0)

    def test_white_boxes_found_case(self):
        frame = dark(30, 30)
        frame[2:22, 2:22] = 255
        frame[25:30, 25:30] = 255
        self.assertEqual(rf.white_boxes(frame), [(2, 2, 20, 20, 400)])

    def test_white_boxes_not_found_case(self):
        self.assertEqual(rf.white_boxes(dark()), [])

    def test_settle_found_case(self):
        frames = [dark(), white(), white(), white()]
        folder = self.make_run(frames, [0, 100, 500, 900])
        run = rf.load_run(folder)
        self.assertEqual(rf.settle(run, 0), 100)

    def test_settle_not_found_case(self):
        frames = [dark(), white(), dark(8, 8, (50, 50, 50))]
        folder = self.make_run(frames, [0, 100, 200])
        run = rf.load_run(folder)
        self.assertIsNone(rf.settle(run, 0))

    def test_find_found_case(self):
        frame = dark(20, 20)
        sample = dark(4, 4)
        sample[1:3, 1:3] = 255
        frame[5:9, 5:9] = sample
        result = rf.find(frame, sample, least=0.9)
        self.assertIsNotNone(result)
        x, y, score = result
        self.assertEqual((x, y), (5, 5))
        self.assertGreaterEqual(score, 0.9)

    def test_find_not_found_case(self):
        frame = dark(20, 20)
        sample = np.full((4, 4, 3), 200, dtype=np.uint8)
        self.assertIsNone(rf.find(frame, sample, least=0.9))

    def test_compare_found_case(self):
        reference = dark(64, 64)
        frame = reference.copy()
        frame[5:7, 5:7] = 255
        result = rf.compare(frame, reference)
        self.assertIsNotNone(result)
        self.assertGreaterEqual(result["ssim"], 0.97)
        self.assertEqual(result["box"], (5, 5, 2, 2))

    def test_compare_not_found_case(self):
        self.assertIsNone(rf.compare(white(), dark()))

    def test_cli_reports_flash_without_dark(self):
        folder = self.make_run([dark(), white(), dark()], [0, 30, 60])
        buf = io.StringIO()
        code = rf.main([str(folder)], out=buf)
        text = buf.getvalue()
        self.assertEqual(code, 1)
        self.assertIn("вспышек: 1", text)
        self.assertNotIn("белых областей", text)
        self.assertIn("сила", text)

    def test_cli_dark_reports_white_areas_once(self):
        frame0 = dark(30, 30)
        frame1 = dark(30, 30)
        frame1[2:22, 2:22] = 255
        folder = self.make_run([frame0, frame1, frame1.copy(), frame0], [0, 100, 200, 900])
        buf = io.StringIO()
        code = rf.main([str(folder), "--dark"], out=buf)
        text = buf.getvalue()
        self.assertEqual(code, 1)
        self.assertIn("белых областей: 1", text)
        self.assertIn(
            "белая область: кадр 2 (время 100 мс), x=2, y=2, ширина=20, высота=20, площадь=400",
            text,
        )

    def test_cli_json_report(self):
        folder = self.make_run([dark(), white(), dark()], [0, 30, 60])
        base = tempfile.TemporaryDirectory(prefix="regression-frames-json-")
        self.addCleanup(base.cleanup)
        json_path = Path(base.name) / "report.json"
        buf = io.StringIO()
        code = rf.main([str(folder), "--json", str(json_path)], out=buf)
        self.assertEqual(code, 1)
        data = json.loads(json_path.read_text(encoding="utf-8"))
        self.assertEqual(len(data["flashes"]), 1)
        self.assertEqual(data["flashes"][0]["start"], 1)
        self.assertEqual(data["flashes"][0]["end"], 2)
        self.assertEqual(data["white_areas"], [])

    def test_cli_no_findings_exits_zero(self):
        folder = self.make_run([dark(), dark()], [0, 100])
        buf = io.StringIO()
        code = rf.main([str(folder)], out=buf)
        self.assertEqual(code, 0)
        self.assertIn("вспышек: 0", buf.getvalue())


if __name__ == "__main__":
    unittest.main()
