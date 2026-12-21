"""Анализ кадров прогона без модели (#176, пункт 3)."""

from __future__ import annotations

import argparse
import csv
import json
import sys
from dataclasses import dataclass
from pathlib import Path

import av
import numpy as np
from scipy import ndimage
from scipy.signal import fftconvolve


def read_frame(path):
    """Read one PNG frame: av.open -> frame.to_ndarray(format="rgb24")."""
    with av.open(str(path)) as container:
        for frame in container.decode(video=0):
            return frame.to_ndarray(format="rgb24")
    raise ValueError(f"no frame found in {path}")


def write_frame(path, frame):
    """Write a uint8 HxWx3 array as PNG via the png codec."""
    arr = np.asarray(frame)
    container = av.open(str(path), "w", format="image2")
    stream = container.add_stream("png")
    stream.cctx.width = arr.shape[1]
    stream.cctx.height = arr.shape[0]
    stream.cctx.pix_fmt = "rgb24"
    video = av.VideoFrame.from_ndarray(arr, format="rgb24")
    for packet in stream.encode(video):
        container.mux(packet)
    container.close()


class LazyFrames:
    """Frame access by index; files are read on first use."""

    def __init__(self, folder):
        self._folder = Path(folder)
        self._cache = {}

    def __len__(self):
        return len(list((self._folder / "frames").glob("*.png")))

    def __getitem__(self, index):
        if index not in self._cache:
            path = self._folder / "frames" / f"{index + 1:06d}.png"
            self._cache[index] = read_frame(path)
        return self._cache[index]


@dataclass
class Run:
    times: list
    frames: LazyFrames
    marks: list


def load_run(folder):
    folder = Path(folder)
    times = []
    with open(folder / "frames.csv", newline="", encoding="utf-8") as handle:
        reader = csv.reader(handle)
        next(reader, None)
        for row in reader:
            if not row:
                continue
            times.append(int(row[1].strip()))
    marks = json.loads((folder / "marks.json").read_text(encoding="utf-8"))
    return Run(times=times, frames=LazyFrames(folder), marks=marks)


def difference(a, b):
    """Mean absolute difference in 0..1; different sizes give 1.0."""
    a = np.asarray(a)
    b = np.asarray(b)
    if a.shape != b.shape:
        return 1.0
    diff = np.abs(a.astype(np.int32) - b.astype(np.int32))
    return float(diff.mean() / 255.0)


def _brightness(frame):
    frame = np.asarray(frame)
    if frame.ndim == 3:
        return frame.astype(np.float64).mean(axis=2) / 255.0
    return frame.astype(np.float64) / 255.0


def ssim(a, b):
    """SSIM of brightness maps; local window 7x7 via uniform_filter."""
    a = np.asarray(a)
    b = np.asarray(b)
    if a.shape != b.shape:
        raise ValueError("frame size mismatch")
    ba = _brightness(a)
    bb = _brightness(b)
    mu_a = ndimage.uniform_filter(ba, size=7)
    mu_b = ndimage.uniform_filter(bb, size=7)
    var_a = np.clip(ndimage.uniform_filter(ba * ba, size=7) - mu_a * mu_a, 0.0, None)
    var_b = np.clip(ndimage.uniform_filter(bb * bb, size=7) - mu_b * mu_b, 0.0, None)
    cov = ndimage.uniform_filter(ba * bb, size=7) - mu_a * mu_b
    c1 = 0.0001
    c2 = 0.0009
    num = (2.0 * mu_a * mu_b + c1) * (2.0 * cov + c2)
    den = (mu_a * mu_a + mu_b * mu_b + c1) * (var_a + var_b + c2)
    s_map = np.ones_like(num)
    valid = den > 0.0
    s_map[valid] = num[valid] / den[valid]
    return float(np.mean(s_map))


def _white_mask(frame, level):
    frame = np.asarray(frame)
    if frame.ndim == 3:
        return np.all(frame >= level, axis=2)
    return frame >= level


def white_share(frame, level=245):
    mask = _white_mask(frame, level)
    if mask.size == 0:
        return 0.0
    return float(np.count_nonzero(mask)) / float(mask.size)


def white_boxes(frame, level=245, smallest=400):
    mask = _white_mask(frame, level)
    if not mask.any():
        return []
    labels, count = ndimage.label(mask)
    boxes = []
    for label in range(1, count + 1):
        ys, xs = np.where(labels == label)
        area = int(ys.size)
        if area < smallest:
            continue
        x = int(xs.min())
        y = int(ys.min())
        w = int(xs.max() - x + 1)
        h = int(ys.max() - y + 1)
        boxes.append((x, y, w, h, area))
    boxes.sort(key=lambda box: (box[1], box[0]))
    return boxes


def flashes(run, threshold=0.08, longest_ms=200):
    """Return (start_index, end_index, strength) for each flash."""
    times = run.times
    count = len(times)
    found = []
    i = 1
    while i < count:
        if difference(run.frames[i], run.frames[i - 1]) >= threshold:
            base = run.frames[i - 1]
            end = None
            for k in range(i + 1, count):
                if difference(run.frames[k], base) < threshold / 4.0:
                    end = k
                    break
            if end is not None and times[end] - times[i] <= longest_ms:
                strength = max(
                    difference(run.frames[k], run.frames[k - 1])
                    for k in range(i, end + 1)
                )
                found.append((i, end, strength))
                i = end + 1
                continue
        i += 1
    return found


def settle(run, start_ms, still_ms=300, noise=0.002):
    """Return ms offset after start_ms when the image settled."""
    times = run.times
    count = len(times)
    start = 0
    while start < count and times[start] < start_ms:
        start += 1
    if start >= count:
        return None
    last_change = None
    for k in range(start, count):
        if k > 0 and difference(run.frames[k], run.frames[k - 1]) >= noise:
            last_change = k
    if last_change is None:
        return 0
    for k in range(last_change + 1, count):
        if k > 0 and difference(run.frames[k], run.frames[k - 1]) >= noise:
            return None
    if times[count - 1] - times[last_change] < still_ms:
        return None
    return int(times[last_change] - start_ms)


def find(frame, sample, least=0.9):
    """Locate sample in frame by normalized correlation; None if absent."""
    frame = np.asarray(frame)
    sample = np.asarray(sample)
    if frame.ndim != 3 or sample.ndim != 3:
        raise ValueError("frames must be HxWx3")
    height, width = frame.shape[:2]
    sample_h, sample_w = sample.shape[:2]
    if sample_h > height or sample_w > width:
        return None
    channels = frame.shape[2]
    cross = None
    for c in range(channels):
        f = frame[..., c].astype(np.float64)
        s = sample[..., c].astype(np.float64)
        corr = fftconvolve(f, s[::-1, ::-1], mode="valid")
        cross = corr if cross is None else cross + corr
    total = int(sample.size)
    s_flat = sample.reshape(-1).astype(np.float64)
    s_sum = float(s_flat.sum())
    s_sq = float(np.dot(s_flat, s_flat))
    s_var = s_sq - s_sum * s_sum / total
    best_score = None
    best_pos = None
    for y in range(height - sample_h + 1):
        for x in range(width - sample_w + 1):
            patch = frame[y:y + sample_h, x:x + sample_w]
            p_flat = patch.reshape(-1).astype(np.float64)
            f_sum = float(p_flat.sum())
            f_sq = float(np.dot(p_flat, p_flat))
            f_var = f_sq - f_sum * f_sum / total
            if f_var <= 0.0 or s_var <= 0.0:
                score = 0.0
            else:
                num = cross[y, x] - f_sum * s_sum / total
                score = float(num / np.sqrt(f_var * s_var))
            if best_score is None or score > best_score:
                best_score = score
                best_pos = (x, y)
    if best_pos is None or best_score < least:
        return None
    return (int(best_pos[0]), int(best_pos[1]), float(best_score))


def compare(frame, reference, least=0.97):
    """Return ssim and the box of the maximum difference, or None."""
    score = ssim(frame, reference)
    if score < least:
        return None
    diff = np.abs(np.asarray(frame).astype(np.int16) - np.asarray(reference).astype(np.int16))
    if diff.ndim == 3:
        diff = diff.mean(axis=2)
    max_diff = float(diff.max())
    ys, xs = np.where(diff >= max_diff)
    x = int(xs.min())
    y = int(ys.min())
    box = (x, y, int(xs.max() - x + 1), int(ys.max() - y + 1))
    return {"ssim": float(score), "box": box, "max_diff": max_diff}


def collect_white_areas(run, level=245, smallest=400):
    """White boxes over all frames; adjacent identical frames count once."""
    areas = []
    previous = None
    for index in range(len(run.times)):
        frame = run.frames[index]
        if previous is not None and np.array_equal(frame, previous):
            continue
        for box in white_boxes(frame, level=level, smallest=smallest):
            areas.append((index, box))
        previous = frame
    return areas


def main(argv=None, out=None):
    parser = argparse.ArgumentParser(description="Анализ кадров прогона без модели")
    parser.add_argument("folder")
    parser.add_argument("--dark", action="store_true")
    parser.add_argument("--json", metavar="FILE")
    args = parser.parse_args(argv)
    if out is None:
        out = sys.stdout
    run = load_run(args.folder)
    flash_list = flashes(run)
    lines = [f"вспышек: {len(flash_list)}"]
    for start, end, strength in flash_list:
        lines.append(
            f"вспышка: кадр {start + 1} (время {run.times[start]} мс), "
            f"конец кадр {end + 1} (время {run.times[end]} мс), сила {strength:.2f}"
        )
    areas = collect_white_areas(run) if args.dark else []
    if args.dark:
        lines.append(f"белых областей: {len(areas)}")
        for index, box in areas:
            x, y, w, h, area = box
            lines.append(
                f"белая область: кадр {index + 1} (время {run.times[index]} мс), "
                f"x={x}, y={y}, ширина={w}, высота={h}, площадь={area}"
            )
    out.write("\n".join(lines) + "\n")
    if args.json is not None:
        report = {
            "flashes": [
                {"start": start, "end": end, "strength": strength}
                for start, end, strength in flash_list
            ],
            "white_areas": [
                {"frame": index, "time": run.times[index], "box": list(box)}
                for index, box in areas
            ],
        }
        Path(args.json).write_text(
            json.dumps(report, ensure_ascii=False, indent=1) + "\n", encoding="utf-8"
        )
    found = bool(flash_list) or bool(areas)
    return 1 if found else 0


if __name__ == "__main__":
    raise SystemExit(main())
