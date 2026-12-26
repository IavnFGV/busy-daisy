"""Offline Parakeet TDT decoder and the local GigaAM VAD."""

import importlib
from pathlib import Path
import re
import sys
import threading
import time

import numpy as np

from outside import stand
from segment import RATE, Word


class GigaVAD:
    def __init__(self, path, threads):
        import torch

        sys.path.insert(0, str(path))
        try:
            module = importlib.import_module('modeling_gigaam')
        finally:
            sys.path.pop(0)
        torch.set_num_threads(threads)
        self.torch = torch
        self.module = module
        self.model = module._load_vad_from_assets(
            path / 'vad.safetensors', path / 'vad_config.json', 'cpu')
        self.step = self.model.step_sec

    def probabilities(self, samples):
        audio = self.torch.from_numpy(samples.astype(np.float32) / 32768)
        return self.model.speech_probs(audio).numpy()

    def reference(self, samples):
        return self.module.speech_timestamps(self.probabilities(samples), self.step, len(samples) / RATE)


def cpu_options(core, threads):
    options = {'INFERENCE_NUM_THREADS': threads}
    # Half precision of server Xeons (AMX) kills the process with an illegal instruction on Windows.
    # Ordinary processors have FP16 too, and it works there.
    if ('XEON' in core.get_property('CPU', 'FULL_DEVICE_NAME').upper()
            and 'FP16' in core.get_property('CPU', 'OPTIMIZATION_CAPABILITIES')):
        options['INFERENCE_PRECISION_HINT'] = 'f32'
    return options


class Recognizer:
    """A speech model: the encoder runs on the NPU if there is one, everything else on the processor."""
    channels = 0

    def load_encoder(self, path, settings, params, progress):
        self.encoding = threading.Lock()
        device = settings['encoder_device']
        automatic = device == 'AUTO'
        if automatic:
            device = 'NPU' if any(name.split('.')[0] == 'NPU' for name in self.core.available_devices) else 'CPU'
        try:
            self.compile_encoder(path, device, settings, params, progress)
        except Exception:
            if not automatic or device != 'NPU':
                raise
            device = 'CPU'
            self.compile_encoder(path, device, settings, params, progress)
        self.device = device

    def compile_encoder(self, path, device, settings, params, progress):
        self.buckets = [] if device == 'CPU' else sorted(settings['encoder_buckets'])
        total = len(self.buckets or [0]) + 2
        progress(1, total)
        cache = {'CACHE_DIR': str(settings['model_cache'])} if settings.get('model_cache') else {}
        self.encoders = {}
        for bucket in self.buckets or [0]:
            model = self.core.read_model(str(path))
            if bucket:
                model.reshape({model.input(0): [1, self.channels, bucket], model.input(1): [1]})
            self.encoders[bucket] = self.core.compile_model(
                model, device, params if device == 'CPU' else cache).create_infer_request()
            progress(len(self.encoders) + 1, total)

    def run_encoder(self, features, length, silence=0.0):
        bucket = 0
        if self.buckets:
            bucket = next(b for b in self.buckets if b >= features.shape[2])
            features = np.pad(features, ((0, 0), (0, 0), (0, bucket - features.shape[2])), constant_values=silence)
        encoder = self.encoders[bucket]
        with self.encoding:
            encoder.infer([np.ascontiguousarray(features), length.astype(np.int64)])
            encoded = encoder.get_output_tensor(0).data.copy()
            frames = min(int(encoder.get_output_tensor(1).data[0]), encoded.shape[2])
        return encoded, frames


class Parakeet(Recognizer):
    channels = 128

    def __init__(self, settings, progress=lambda done, total: None):
        import onnxruntime as ort
        import openvino as ov

        assets = settings['parakeet_assets']
        self.vocab = {int(index): piece for piece, index in (
            line.rsplit(' ', 1) for line in (assets / 'vocab.txt').read_text(encoding='utf-8').splitlines())}
        self.blank = next(index for index, piece in self.vocab.items() if piece == '<blk>')
        self.core = ov.Core()
        params = cpu_options(self.core, settings['asr_threads'])
        options = ort.SessionOptions()
        options.intra_op_num_threads = 1
        self.pre = ort.InferenceSession(str(assets / 'nemo128.onnx'), options,
                                        providers=['CPUExecutionProvider'])
        self.inputs = [item.name for item in self.pre.get_inputs()]
        self.load_encoder(settings['encoder'], settings, params, progress)
        self.joint = self.core.compile_model(str(assets / 'decoder_joint-model.onnx'), 'CPU',
                                             params).create_infer_request()
        total = len(self.encoders) + 2
        progress(total, total)

    def encode(self, samples, progress=lambda: None):
        """The part for the NPU. May run for the next piece while decode() works on this one."""
        audio = (samples.astype(np.float32) / 32768)[None]
        features, length = self.pre.run(None, dict(zip(self.inputs, (audio, np.array([len(samples)], np.int64)))))
        progress()
        encoded, frames = self.run_encoder(features, length)
        progress()
        return encoded, frames

    def decode(self, samples, origin, progress=lambda: None, encoded=None):
        if not len(samples):
            return []
        encoded, frames = encoded or self.encode(samples, progress)
        states = [np.zeros((2, 1, 640), np.float32) for _ in range(2)]
        previous, frame, emissions = self.blank, 0, 0
        group = []
        words = []
        vocab_size = len(self.vocab)
        frame_samples = RATE * 8 // 100  # 10 ms feature hop × 8 encoder subsampling.
        while frame < frames:
            self.joint.infer({'encoder_outputs': np.ascontiguousarray(encoded[:, :, frame:frame + 1]),
                              'targets': np.array([[previous]], np.int32),
                              'target_length': np.array([1], np.int32),
                              'input_states_1': states[0], 'input_states_2': states[1]})
            scores = self.joint.get_tensor('outputs').data.reshape(-1)
            token = int(scores[:vocab_size].argmax())
            duration = int(scores[vocab_size:].argmax())
            if token != self.blank:
                states = [self.joint.get_tensor(f'output_states_{n}').data.copy() for n in (1, 2)]
                previous = token
                emissions += 1
                piece = self.vocab[token]
                if not re.fullmatch(r'<.*>', piece):
                    if piece.startswith('▁') and group:
                        words.append(self.word(group))
                        group = []
                    group.append((piece.lstrip('▁'), origin + frame * frame_samples,
                                  origin + (frame + duration) * frame_samples))
            if duration or token == self.blank or emissions == 10:
                frame += duration or 1
                emissions = 0
            progress()
        if group:
            words.append(self.word(group))
        return [word for word in words if word.text]

    @staticmethod
    def word(group):
        # TDT's duration head supplies token ends, including zero durations.
        return Word(''.join(piece for piece, _, _ in group), group[0][1], max(end for _, _, end in group))


class GigaAM(Recognizer):
    """Russian and English only. Hears other languages as wrong Russian words, so a person chooses it."""
    channels = 64
    SILENCE = float(np.log(1e-9))  # What the model's own features give for zeros.
    FRAME = RATE * 4 // 100  # 10 ms feature hop × 4 encoder subsampling.
    WINDOW = 8  # Frames looked through at once: most of them say nothing.

    def __init__(self, settings, progress=lambda done, total: None):
        import openvino as ov
        from sentencepiece import SentencePieceProcessor

        assets = settings['gigaam_text_assets']
        self.core = ov.Core()
        params = cpu_options(self.core, settings['asr_threads'])
        self.vocab = SentencePieceProcessor(model_file=str(assets / 'e2e_tokenizer.model'))
        self.blank = len(self.vocab)
        self.window, self.filters = np.hanning(321)[:-1], np.load(assets / 'mel.npy')
        self.load_encoder(assets / 'encoder-int8.xml', settings, params, progress)
        self.predictor, self.joint = (self.core.compile_model(str(assets / f'{name}.xml'), 'CPU', params).create_infer_request()
                                      for name in ('decoder', 'joint'))
        total = len(self.encoders) + 2
        progress(total, total)

    def features(self, samples):
        """Log-mel as in the model's own FeatureExtractor: 20 ms windows every 10 ms, no padding."""
        audio = np.pad(samples.astype(np.float32) / 32768, (0, max(0, 320 - len(samples))))
        windows = np.lib.stride_tricks.sliding_window_view(audio, 320)[::160] * self.window
        power = np.abs(np.fft.rfft(windows)) ** 2
        return np.log(np.clip(power @ self.filters, 1e-9, 1e9)).T[None].astype(np.float32)

    def encode(self, samples, progress=lambda: None):
        features = self.features(samples)
        progress()
        encoded = self.run_encoder(features, np.array([features.shape[2]]), self.SILENCE)
        progress()
        return encoded

    def predict(self, token, state):
        self.predictor.infer([np.array([[token]], np.int64), *state])
        said, *state = (self.predictor.get_output_tensor(n).data.copy() for n in range(3))
        return said.transpose(0, 2, 1), state

    def decode(self, samples, origin, progress=lambda: None, encoded=None):
        if not len(samples):
            return []
        encoded, frames = encoded or self.encode(samples, progress)
        # The blank has a zero embedding: the same start as in the model's own decoder.
        said, state = self.predict(self.blank, [np.zeros((1, 1, 320), np.float32) for _ in range(2)])
        frame, emissions, group, words = 0, 0, [], []
        while frame < frames:
            self.joint.infer([np.ascontiguousarray(encoded[:, :, frame:min(frame + self.WINDOW, frames)]), said])
            tokens = self.joint.get_output_tensor(0).data[0, :, 0].argmax(-1)
            progress()
            speaking = np.flatnonzero(tokens != self.blank)
            if not len(speaking):
                frame += len(tokens)
                emissions = 0
                continue
            if speaking[0]:
                frame += int(speaking[0])
                emissions = 0
            token = int(tokens[speaking[0]])
            said, state = self.predict(token, state)
            emissions += 1
            piece = self.vocab.IdToPiece(token)
            if piece.startswith('▁') and group:
                words.append(self.word(group))
                group = []
            if not self.vocab.IsControl(token) and not self.vocab.IsUnknown(token):
                group.append((piece.lstrip('▁'), origin + frame * self.FRAME, origin + (frame + 1) * self.FRAME))
            if emissions == 10:
                frame += 1
                emissions = 0
        if group:
            words.append(self.word(group))
        return [word for word in words if word.text]

    @staticmethod
    def word(group):
        return Word(''.join(piece for piece, _, _ in group), group[0][1], group[-1][2])


def load_recognizer(settings, progress=lambda done, total: None):
    if invented := stand('speech_model'):
        time.sleep(invented.get('ms', 0) / 1000)
        if invented.get('outcome', 'ok') != 'ok':
            raise OSError
    return (GigaAM if settings.get('speech_model') == 'gigaam' else Parakeet)(settings, progress)
