"""Prepare local Community-1 models or run its offline pipeline on WAVs."""

import argparse
import json
import os
from pathlib import Path
import sys
import time
import wave

os.environ['HF_HUB_OFFLINE'] = '1'
os.environ['HF_HUB_DISABLE_TELEMETRY'] = '1'
os.environ['PYANNOTE_METRICS_ENABLED'] = '0'
os.environ['OPENVINO_TELEMETRY_DISABLED'] = '1'


def reference(root, output, wavs, device):
    import numpy as np
    import torch
    from pyannote.audio import Pipeline

    pipeline = Pipeline.from_pretrained(root / 'config.yaml', token=False)
    if device != 'cpu':
        pipeline.to(torch.device(device))
    for path in wavs:
        start = time.perf_counter()
        with wave.open(str(path), 'rb') as wav:
            if wav.getsampwidth() != 2:
                raise ValueError('Expected PCM16 WAV')
            rate, channels = wav.getframerate(), wav.getnchannels()
            samples = np.frombuffer(wav.readframes(wav.getnframes()), '<i2').reshape(-1, channels)
        waveform = torch.from_numpy(samples.T.astype(np.float32) / 32768)
        result = pipeline({'waveform': waveform, 'sample_rate': rate})
        ids = {}
        tracks = []
        for span, _, label in result.speaker_diarization.itertracks(yield_label=True):
            tracks.append([span.start, span.end, ids.setdefault(label, len(ids) + 1)])
        exclusive = [[span.start, span.end, ids[label]]
                     for span, _, label in result.exclusive_speaker_diarization.itertracks(yield_label=True)]
        payload = dict(duration_s=len(samples) / rate, elapsed_s=time.perf_counter() - start,
                       speakers=len(ids), tracks=tracks, exclusive=exclusive)
        (output / (path.stem + '.json')).write_text(json.dumps(payload), encoding='utf-8')
        print(json.dumps({key: payload[key] for key in ('duration_s', 'elapsed_s', 'speakers')}), flush=True)


def export(root, output, openvino_packages):
    import numpy as np
    import torch
    from pyannote.audio import Model
    from pyannote.audio.utils.powerset import Powerset

    if openvino_packages:
        sys.path.append(str(openvino_packages.resolve()))
    import openvino as ov

    from diarization_models import fbank

    class Embedding(torch.nn.Module):
        def __init__(self, model):
            super().__init__()
            self.resnet = model.resnet

        def forward(self, features):
            return self.resnet(features)[1]

    segmentation, embedding = [Model.from_pretrained(root / name / 'pytorch_model.bin', token=False).eval()
                               for name in ('segmentation', 'embedding')]
    spec = segmentation.specifications
    rng = np.random.default_rng(42)
    wave = rng.integers(-5000, 5000, size=(3, round(spec.duration * 16000)), dtype=np.int16)
    waveform = torch.from_numpy(wave[:, None].astype(np.float32) / 32768)
    features = torch.from_numpy(np.stack([fbank(x[:32000]) for x in wave]))
    core = ov.Core()
    options = {'INFERENCE_NUM_THREADS': 2, 'INFERENCE_PRECISION_HINT': 'f32'}
    report = {}
    with torch.no_grad():
        report['fbank_max_abs'] = float((embedding.compute_fbank(waveform[:, :, :32000]) - features).abs().max())
        cases = [
            ('segmentation', segmentation, waveform, waveform[:1].shape, segmentation(waveform).numpy()),
            ('embedding', Embedding(embedding).eval(), features, [1, -1, 80],
             embedding(waveform[:, :, :32000]).numpy()),
        ]
        for name, model, input_data, shape, expected in cases:
            path = output / f'community1_{name}.xml'
            sample = input_data[:1]
            traced = (model.to_torchscript(method='trace', example_inputs=sample, check_trace=False)
                      if name == 'segmentation' else torch.jit.trace(model, sample, check_trace=False))
            converted = ov.convert_model(traced, example_input=sample, input=shape)
            ov.save_model(converted, path, compress_to_fp16=False)
            compiled = core.compile_model(path, 'CPU', options)
            actual = np.concatenate([compiled(value[None].numpy())[0] for value in input_data])
            report[name + '_max_abs'] = float(np.max(np.abs(actual - expected)))
            if name == 'segmentation':
                report['segmentation_argmax_equal'] = float(np.mean(actual.argmax(-1) == expected.argmax(-1)))
            else:
                report['embedding_min_cosine'] = float(np.min(
                    (actual * expected).sum(-1) / (np.linalg.norm(actual, axis=-1) * np.linalg.norm(expected, axis=-1))))
                short = waveform[:1, :, :16000]
                report['embedding_1s_max_abs'] = float(np.max(np.abs(
                    compiled(fbank(wave[0, :16000])[None])[0] - embedding(short).numpy())))
    config = dict(window=wave.shape[-1], frame_center=segmentation.receptive_field_center(0),
                  frame_step=segmentation.receptive_field_center(1) - segmentation.receptive_field_center(0),
                  powerset=Powerset(len(spec.classes), spec.powerset_max_classes).mapping.int().tolist())
    if (report['segmentation_max_abs'] > 0.01 or report['embedding_min_cosine'] < 0.999
            or report['embedding_1s_max_abs'] > 0.01 or report['fbank_max_abs'] > 0.01):
        raise RuntimeError(json.dumps(report))
    (output / 'community1.json').write_text(json.dumps(config), encoding='utf-8')
    print(json.dumps(report), flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('model', type=Path)
    parser.add_argument('output', type=Path)
    action = parser.add_mutually_exclusive_group(required=True)
    action.add_argument('--reference', type=Path, nargs='+')
    action.add_argument('--export', action='store_true')
    parser.add_argument('--openvino-packages', type=Path)
    parser.add_argument('--reference-device', choices=('cpu', 'xpu'), default='cpu')
    args = parser.parse_args()
    import torch

    torch.set_num_threads(2)
    if args.output.resolve().is_relative_to(args.model.resolve()):
        parser.error('Output must be outside the original model directory')
    args.output.mkdir(parents=True, exist_ok=True)
    if args.reference:
        reference(args.model.resolve(), args.output, args.reference, args.reference_device)
    else:
        export(args.model.resolve(), args.output.resolve(), args.openvino_packages)


if __name__ == '__main__':
    main()
