"""Inference for the local PyanNet and WeSpeaker models: CPU, for files also the graphics card."""

import json
import queue

import numpy as np


FRAME = 400
HOP = 160
FFT = 512
HAMMING = np.hamming(FRAME).astype(np.float32)
MEL_EDGES = np.linspace(1127 * np.log1p(20 / 700), 1127 * np.log1p(8000 / 700), 82, dtype=np.float32)
MEL_FREQ = 1127 * np.log1p(np.arange(FFT // 2, dtype=np.float32) * (16000 / FFT / 700))
MEL_BANK = np.maximum(0, np.minimum(
    (MEL_FREQ[:, None] - MEL_EDGES[:-2]) / (MEL_EDGES[1:-1] - MEL_EDGES[:-2]),
    (MEL_EDGES[2:] - MEL_FREQ[:, None]) / (MEL_EDGES[2:] - MEL_EDGES[1:-1])))


def fbank(pcm):
    """WeSpeaker's Kaldi filterbank, with utterance mean normalization."""
    frames = np.lib.stride_tricks.sliding_window_view(pcm, FRAME)[::HOP].astype(np.float32)
    frames -= frames.mean(axis=1, keepdims=True)
    frames[:, 1:] -= 0.97 * frames[:, :-1]
    frames[:, 0] *= 0.03
    power = np.abs(np.fft.rfft(frames * HAMMING, n=FFT))[:, :-1] ** 2
    energy = np.einsum('tf,fm->tm', power, MEL_BANK, dtype=np.float32, casting='same_kind')
    features = np.log(np.maximum(energy, np.finfo(np.float32).eps))
    return features - features.mean(axis=0)


class DiarizationModels:
    def __init__(self, path, threads=2, device='CPU', parallel=1):
        import openvino as ov

        config = json.loads((path / 'community1.json').read_text(encoding='utf-8'))
        self.window = config['window']
        self.frame_center = config['frame_center']
        self.frame_step = config['frame_step']
        self.powerset = np.array(config['powerset'], dtype=bool)
        core = ov.Core()
        options = dict(INFERENCE_NUM_THREADS=threads, NUM_STREAMS=1, INFERENCE_PRECISION_HINT='f32')
        segmentation = core.compile_model(path / 'community1_segmentation.xml', 'CPU', {
            **options, 'INFERENCE_NUM_THREADS': threads * parallel, 'NUM_STREAMS': parallel})
        self.parallel = parallel
        self.requests = queue.SimpleQueue()  # One request cannot serve two threads.
        for _ in range(parallel):
            self.requests.put(segmentation.create_infer_request())
        self.embedding = core.compile_model(path / 'community1_embedding.xml', 'CPU', options)
        # The longest voice piece and by far the most frequent one, see OnlineDiarization.window.
        self.full = 3 * 16000 // self.frame_step * self.frame_step
        self.fast = None
        if device == 'GPU' or device == 'AUTO' and any(name.split('.')[0] == 'GPU' for name in core.available_devices):
            try:
                self.fast = self.graphics(core, path / 'community1_embedding.xml')
            except Exception:
                pass  # No usable card: everything stays on the CPU.

    def graphics(self, core, path):
        # The card builds its program anew for every input length, so it gets one length only.
        # No CACHE_DIR: a model from that cache has once given other results.
        probe = fbank(np.random.default_rng(0).normal(0, 3000, self.full).astype(np.int16))[None]
        model = core.read_model(path)
        model.reshape(list(probe.shape))
        fast = core.compile_model(model, 'GPU', dict(INFERENCE_PRECISION_HINT='f32'))
        for features in (probe, probe[:, ::-1].copy()):
            ours, right = fast(features)[0][0], self.embedding(features)[0][0]
            if not ours @ right >= 0.9999 * np.linalg.norm(ours) * np.linalg.norm(right) > 0:
                raise ValueError('Different embedding')
        return fast

    def segment(self, pcm):
        request = self.requests.get()
        try:
            scores = request.infer([pcm[None, None].astype(np.float32) / 32768])[0][0]
        finally:
            self.requests.put(request)
        if not np.isfinite(scores).all():
            raise ValueError('Non-finite segmentation')
        return self.powerset[scores.argmax(axis=-1)], np.exp(scores.max(axis=-1))

    def embed(self, pcm):
        features = fbank(pcm)[None]
        if self.fast is not None and len(pcm) == self.full:
            try:
                vector = self.fast(features)[0][0]
                norm = np.linalg.norm(vector)
                if np.isfinite(norm) and norm:
                    return vector / norm
            except Exception:
                pass
            self.fast = None
        vector = self.embedding(features)[0][0]
        norm = np.linalg.norm(vector)
        if not np.isfinite(norm) or norm == 0:
            raise ValueError('Invalid embedding')
        return vector / norm
