"""CPU inference for the local PyanNet and WeSpeaker models."""

import json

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
    def __init__(self, path, threads=2):
        import openvino as ov

        config = json.loads((path / 'community1.json').read_text(encoding='utf-8'))
        self.window = config['window']
        self.frame_center = config['frame_center']
        self.frame_step = config['frame_step']
        self.powerset = np.array(config['powerset'], dtype=bool)
        core = ov.Core()
        options = dict(INFERENCE_NUM_THREADS=threads, NUM_STREAMS=1, INFERENCE_PRECISION_HINT='f32')
        self.segmentation = core.compile_model(path / 'community1_segmentation.xml', 'CPU', options)
        self.embedding = core.compile_model(path / 'community1_embedding.xml', 'CPU', options)

    def segment(self, pcm):
        scores = self.segmentation(pcm[None, None].astype(np.float32) / 32768)[0][0]
        if not np.isfinite(scores).all():
            raise ValueError('Non-finite segmentation')
        return self.powerset[scores.argmax(axis=-1)], np.exp(scores.max(axis=-1))

    def embed(self, pcm):
        vector = self.embedding(fbank(pcm)[None])[0][0]
        norm = np.linalg.norm(vector)
        if not np.isfinite(norm) or norm == 0:
            raise ValueError('Invalid embedding')
        return vector / norm
