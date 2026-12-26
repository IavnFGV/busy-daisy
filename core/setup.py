"""Prepare libraries and models. Can be interrupted at any moment and run again, it continues.

Runs on a bare Python: only the standard library may be imported before the libraries are installed.
The window runs --models and --speakers with --json and shows the steps itself.
"""

import argparse
import getpass
import hashlib
import http.client
import json
import os
from pathlib import Path
import shutil
import ssl
import subprocess
import sys
import time
import urllib.error
import urllib.request

from settings import Recordings, load_settings, personal_settings
from words import say

ROOT = Path(__file__).resolve().parent.parent
REQUIREMENTS = ROOT / 'requirements.txt'
LIBRARIES = Path(sys.executable).parent / 'ready'  # What is installed next to this Python.
SITE = 'https://huggingface.co'
PARAKEET = 'istupakov/parakeet-tdt-0.6b-v3-onnx', '36f28a2de19134f6ff12d6fe9da639041b92ae7f'
GIGAAM = 'ai-sage/GigaAM-v4', '180301a192bb45bc2b2ca122e0d4aab24ffe7a96'
COMMUNITY = 'pyannote/speaker-diarization-community-1', '3533c8cf8e369892e6b79ff1bf80f7b0286a54ee'
# Where the same files are now: authors rewrite history and pinned revisions vanish (#184). SHA-256 proves the content.
# The pairs above stay as they are: they are part of the `ready` mark on every computer.
MOVED = {PARAKEET: ('a332dd0b85e0d8c8486ef1b833aea3e89213d725',  # Tag onnx-asr-v0.13.
                    '807c281c25368b8024e1df34c29a03c010a0085e')}
# Size and SHA-256 of every file.
FILES = {
    'gigaam': (GIGAAM, {
        'modeling_gigaam.py': (177771, 'dc0b2b56e98c55dddcce2ec6400ea8df3958883a700c153a869577bcf4f52db8'),
        'vad.safetensors': (5378188, 'fd8dfeba717992416d7f76689977c4ae9e9cc99737c1853ed625355b9f2bf692'),
        'vad_config.json': (767, 'a2668614c2e0f8385115b6676c10c4cc02eb105bec4b4982582c56838c4b1141')}),
    'parakeet': (PARAKEET, {
        'vocab.txt': (93939, 'd58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d'),
        'nemo128.onnx': (139764, 'a9fde1486ebfcc08f328d75ad4610c67835fea58c73ba57e3209a6f6cf019e9f'),
        'decoder_joint-model.onnx': (72520893, 'e978ddf6688527182c10fde2eb4b83068421648985ef23f7a86be732be8706c1')}),
}
ENCODER = {
    'encoder-model.onnx': (41770866, '98a74b21b4cc0017c1e7030319a4a96f4a9506e50f0708f3a516d02a77c96bb1'),
    'encoder-model.onnx.data': (2435420160, '9a22d372c51455c34f13405da2520baefb7125bd16981397561423ed32d24f36')}
SPEAKERS = {
    'segmentation/pytorch_model.bin': (5906507, '7ad24338d844fb95985486eb1a464e32d229f6d7a03c9abe60f978bacf3f816e'),
    'embedding/pytorch_model.bin': (26646242, '6f10ff60898a1d185fa22e1d11e0bfa8a92efec811f11bca48cb8cafebefd929')}
# The second speech model, prepared only if a person chooses it. Not in FILES: they are the `ready` mark of every computer.
GIGAAM_TEXT = {
    'model.safetensors': (486276070, '2c38690c38edbd9dfc2190f1a2dacdcfbea2a692078457fc145a6034c031840a'),
    'config.json': (2826, '05bc09964ee47e29c1e926ef01d70978e3d686d102f1ca0324067bead88682ca'),
    'e2e_tokenizer.model': (14686, 'f547bcb38e071694ef1ddb25d9d40c86b4ab88cd0b16ab9fd52f27dd52c48e39'),
    'raw_tokenizer.model': (15374, 'dcbe2598d1b374065091832970593a06065d498a43fbb1787de73e180d0556bc')}
SPARE = 2 << 30  # For compressing, besides what is downloaded.


class SetupError(Exception):
    pass


class NoForeignAuthorization(urllib.request.HTTPRedirectHandler):
    """The token is for Hugging Face only, not for the storage it redirects to."""

    def redirect_request(self, *args):
        request = super().redirect_request(*args)
        if request is not None:
            request.headers.pop('Authorization', None)
        return request


class Report:
    """Steps for a person in a console, or JSON lines for the window."""

    TEXT = dict(libraries='core.setup.libraries', compress='core.setup.compress', check='core.setup.check', tool='core.setup.tool',
                convert='core.setup.convert')

    def __init__(self, as_json):
        self.as_json = as_json
        self.shown = 0

    def __call__(self, step, done=0, total=0):
        now = time.monotonic()
        if step == 'download' and done < total and now - self.shown < 0.2:
            return
        self.shown = now
        if self.as_json:
            print(json.dumps(dict(step=step, done=done, total=total)), flush=True)
        elif step == 'download':
            print(say('core.setup.download', done=done >> 20, total=total >> 20), end='\n' if done == total else '', flush=True)
        else:
            print(say(self.TEXT[step]), flush=True)

    def end(self, error=None):
        if self.as_json:
            print(json.dumps(dict(ok=error is None, error=error)), flush=True)
        else:
            print(f"\n{error or say('core.setup.done')}")


def digest(path):
    result = hashlib.sha256()
    with open(path, 'rb') as file:
        while block := file.read(1 << 20):
            result.update(block)
    return result.hexdigest()


def download(source, name, target, size, expected, progress, token=None):
    target.parent.mkdir(parents=True, exist_ok=True)
    part = target.with_name(target.name + '.part')
    opener = urllib.request.build_opener(NoForeignAuthorization())
    revisions = list(MOVED.get(source, source[1:]))
    failures, reason = 0, ''
    while failures < 5:  # In a row: a long download may break many times and still move on.
        before = done = part.stat().st_size if part.exists() else 0
        if done >= size:
            break
        request = urllib.request.Request(f'{SITE}/{source[0]}/resolve/{revisions[0]}/{name}')
        if done:
            request.add_header('Range', f'bytes={done}-')
        if token:
            request.add_header('Authorization', f'Bearer {token}')
        try:
            with opener.open(request, timeout=60) as answer:
                if done and answer.status != 206:
                    done = 0
                with open(part, 'ab' if done else 'wb') as file:
                    while block := answer.read(1 << 18):
                        file.write(block)
                        done += len(block)
                        progress(min(done, size))
        except urllib.error.HTTPError as error:
            if error.code in (401, 403):
                raise SetupError(say('core.setup.no-access')) from None
            if error.code in (404, 410):
                revisions.pop(0)
                if not revisions:
                    raise SetupError(say('core.setup.model-gone')) from None
                continue
            reason = say('core.setup.server-error', code=error.code)
        except (OSError, http.client.HTTPException) as error:
            if part.exists() and shutil.disk_usage(part.parent).free < 1 << 20:
                raise SetupError(say('core.setup.disk-full')) from error
            cause = getattr(error, 'reason', error)
            reason = (say('core.setup.bad-certificate')
                      if isinstance(cause, ssl.SSLCertVerificationError) else '')
        if part.exists() and part.stat().st_size > before:
            failures = 0
        else:
            time.sleep(failures)
            failures += 1
    if not part.exists() or part.stat().st_size < size:
        raise SetupError(say('core.setup.try-again', reason=reason or say('core.setup.connection-broke')))
    if digest(part) != expected:
        part.unlink()
        raise SetupError(say('core.setup.wrong-file'))
    part.replace(target)


def download_all(wanted, report, token=None):
    """`wanted` is a list of (source, name, target, size, sha256). Files that are right are kept."""
    missing = [item for item in wanted if not item[2].exists() or digest(item[2]) != item[4]]
    total = sum(item[3] for item in missing)
    ready = 0
    if missing:
        report('download', sum(min(item[3], part.stat().st_size) for item in missing
                               if (part := item[2].with_name(item[2].name + '.part')).exists()), total)
    for source, name, target, size, expected in missing:
        download(source, name, target, size, expected, lambda done: report('download', ready + done, total), token)
        ready += size


def run(command, problem):
    # Our own output may be a channel with JSON, so everything else goes to the error output.
    code = subprocess.run([str(part) for part in command], cwd=ROOT, stdin=subprocess.DEVNULL, stdout=sys.stderr).returncode
    if code:
        # A crash in a library says nothing by itself.
        print(say('core.setup.problem-code', problem=problem, code=code & 0xFFFFFFFF), file=sys.stderr, flush=True)
        raise SetupError(problem)


def own(*arguments):
    return [sys.executable, '-X', 'utf8', '-B', *arguments]


def libraries(report):
    state = hashlib.sha256(REQUIREMENTS.read_bytes().replace(b'\r\n', b'\n')).hexdigest()
    if LIBRARIES.exists() and LIBRARIES.read_text() == state:
        return
    report('libraries')
    problem = say('core.setup.libraries-failed')
    run(own('-m', 'ensurepip', '--upgrade'), problem)
    run(own('-m', 'pip', 'install', '--disable-pip-version-check', '--no-warn-script-location', '-r', REQUIREMENTS), problem)
    LIBRARIES.write_text(state)


def models_state():
    return hashlib.sha256(json.dumps([FILES, ENCODER]).encode()).hexdigest()


def models_ready(folder):
    try:
        return (folder / 'ready').read_text() == models_state()
    except OSError:
        return False


def speakers_ready(folder):
    return (folder / 'speakers' / 'community1.json').exists()


def models(folder, report, more=()):
    """`more` is downloaded together with them, so that a person sees one download."""
    if models_ready(folder):
        return
    encoder = folder / 'parakeet' / 'encoder-int8.xml'
    wanted = [(source, name, folder / place / name, *file) for place, (source, files) in FILES.items()
              for name, file in files.items()]
    if not encoder.exists():
        wanted += [(PARAKEET, name, folder / 'parakeet' / name, *file) for name, file in ENCODER.items()]
        here = sum(path.stat().st_size for path in folder.glob('parakeet/encoder-model*'))
        need = sum(size for size, _ in ENCODER.values()) + sum(item[3] for item in more) + SPARE - here
        if shutil.disk_usage(folder).free < need:
            raise SetupError(say('core.setup.need-space', disk=folder.drive, size=need / (1 << 30)))
    download_all(wanted + list(more), report)
    if not encoder.exists():
        report('compress')
        run(own(Path(__file__), '--compress'), say('core.setup.compress-failed'))
    for name in ENCODER:
        (folder / 'parakeet' / name).unlink(missing_ok=True)
    report('check')
    run(own(Path(__file__), '--self-test'), say('core.setup.models-not-started'))
    (folder / 'ready').write_text(models_state())


def gigaam_state():
    return hashlib.sha256(json.dumps([GIGAAM, GIGAAM_TEXT]).encode()).hexdigest()


def gigaam_ready(folder):
    try:
        return (folder / 'gigaam-text' / 'ready').read_text() == gigaam_state()
    except OSError:
        return False


def gigaam_files(folder):
    return [(GIGAAM, name, folder / 'gigaam-source' / name, *file) for name, file in GIGAAM_TEXT.items()]


def gigaam(folder, report):
    if gigaam_ready(folder):
        return
    source, made, place = folder / 'gigaam-source', folder / 'gigaam-new', folder / 'gigaam-text'
    here = sum(path.stat().st_size for path in source.glob('*')) if source.exists() else 0
    need = sum(size for size, _ in GIGAAM_TEXT.values()) + (1 << 30) - here
    if shutil.disk_usage(folder).free < need:
        raise SetupError(say('core.setup.need-space-more', disk=folder.drive, size=need / (1 << 30)))
    download_all(gigaam_files(folder), report)
    report('compress')
    shutil.rmtree(made, ignore_errors=True)
    made.mkdir()
    # Its own code and the speech detector, already checked by SHA-256 with the first models.
    for name in FILES['gigaam'][1]:
        shutil.copyfile(folder / 'gigaam' / name, source / name)
    run(own(Path(__file__), '--convert-gigaam'), say('core.setup.compress-failed'))
    shutil.rmtree(place, ignore_errors=True)
    made.replace(place)
    for path in place.glob('whole.*'):
        path.unlink()
    report('check')
    run(own(Path(__file__), '--test-gigaam'), say('core.setup.models-not-started'))
    (place / 'ready').write_text(gigaam_state())
    shutil.rmtree(source, ignore_errors=True)


def convert_gigaam(folder):
    """PyTorch to OpenVINO: the encoder in INT8 for the NPU, the small decoder as it is."""
    source, made = folder / 'gigaam-source', folder / 'gigaam-new'
    os.environ['HF_HUB_OFFLINE'] = '1'  # Everything is here, nothing may be fetched.
    sys.path.insert(0, str(source))
    import modeling_gigaam
    import nncf
    import numpy as np
    import openvino as ov
    import torch

    model = modeling_gigaam.GigaAMModel.from_pretrained(str(source), local_files_only=True).eval().model
    encoder, head = model.encoder, model.heads['e2e']
    encoder._onnx_context = None

    class Encoder(torch.nn.Module):
        def __init__(self):
            super().__init__()
            self.encoder = encoder

        def forward(self, features, lengths):
            return encoder.forward_for_export(features, lengths)

    with torch.no_grad(), encoder.onnx_export_mode():
        whole = ov.convert_model(Encoder(), example_input=(torch.randn(1, 64, 700), torch.tensor([650])),
                                 input=[ov.PartialShape([1, 64, -1]), ov.PartialShape([1])])
        decoder = ov.convert_model(head.decoder, example_input=(
            torch.zeros(1, 1, dtype=torch.long), torch.zeros(1, 1, 320), torch.zeros(1, 1, 320)))
        joint = ov.convert_model(head.joint, example_input=(torch.zeros(1, 768, 8), torch.zeros(1, 320, 1)))
    # Written out first: compressed in memory it shares the weights with PyTorch and comes out different.
    ov.save_model(whole, made / 'whole.xml')
    ov.save_model(decoder, made / 'decoder.xml', compress_to_fp16=False)
    ov.save_model(joint, made / 'joint.xml', compress_to_fp16=False)
    ov.save_model(nncf.compress_weights(ov.Core().read_model(made / 'whole.xml'), mode=nncf.CompressWeightsMode.INT8_SYM),
                  made / 'encoder-int8.xml')
    np.save(made / 'mel.npy', model.preprocessor.featurizer[0].mel_scale.fb.numpy())
    shutil.copyfile(source / 'e2e_tokenizer.model', made / 'e2e_tokenizer.model')
    for name in ('whole.xml', 'whole.bin'):
        try:
            (made / name).unlink()
        except OSError:  # Still open in OpenVINO; gigaam() removes it.
            pass


def compress(folder):
    """FP32 to INT8: 2.4 GB become 0.65 GB, and the NPU accepts the model."""
    import nncf
    import openvino as ov

    folder = folder / 'parakeet'
    model = nncf.compress_weights(ov.Core().read_model(folder / 'encoder-model.onnx'),
                                  mode=nncf.CompressWeightsMode.INT8_SYM)
    ov.save_model(model, folder / 'new.xml', compress_to_fp16=True)
    (folder / 'new.bin').replace(folder / 'encoder-int8.bin')
    (folder / 'new.xml').replace(folder / 'encoder-int8.xml')


def self_test(settings):
    import numpy as np

    from recognition import GigaVAD, Parakeet

    silence = np.zeros(16000, dtype=np.int16)
    GigaVAD(settings['gigaam_vad_assets'], settings['vad_threads']).probabilities(silence)
    model = Parakeet(settings)
    model.decode(silence, 0)
    print(say('core.setup.runs-on'), model.device)


def test_gigaam(settings):
    import numpy as np

    from recognition import GigaAM

    model = GigaAM(settings)
    model.decode(np.zeros(16000, dtype=np.int16), 0)
    print(say('core.setup.runs-on'), model.device)


def speakers(folder, report):
    if speakers_ready(folder):
        return
    token = os.environ.pop('HF_TOKEN', '').strip()
    if not token:
        print(say('core.setup.token-steps'), file=sys.stderr)
        token = getpass.getpass(say('core.setup.token')).strip()
    source, tool, made = folder / 'speakers-source', folder / 'speakers-tool', folder / 'speakers-new'
    download_all([(COMMUNITY, name, source / name, *file) for name, file in SPEAKERS.items()], report, token)
    # The converter needs other versions of the same libraries, so it lives apart and is removed afterwards.
    report('tool')
    run(own('-m', 'venv', '--clear', tool), say('core.setup.tool-failed'))
    python = tool / 'Scripts' / 'python.exe'
    run([python, '-X', 'utf8', '-m', 'pip', 'install', '--disable-pip-version-check', '--extra-index-url',
         'https://download.pytorch.org/whl/cpu', 'torch==2.14.1+cpu', 'torchaudio==2.11.0', 'pyannote.audio==4.0.7'],
        say('core.setup.tool-not-downloaded'))
    report('convert')
    shutil.rmtree(made, ignore_errors=True)
    run([python, '-X', 'utf8', '-B', ROOT / 'core' / 'prepare_diarization.py', source, made, '--export',
         '--openvino-packages', Path(sys.executable).parent / 'Lib' / 'site-packages'],
        say('core.setup.speakers-failed'))
    made.replace(folder / 'speakers')
    shutil.rmtree(tool, ignore_errors=True)
    shutil.rmtree(source, ignore_errors=True)


def prepare(args, folder, report, pair=True):
    if not args.models and not args.speakers and not args.gigaam:
        libraries(report)
    if args.libraries:
        return
    folder.mkdir(parents=True, exist_ok=True)
    import msvcrt

    with open(folder / '.lock', 'a+b') as lock:
        lock.seek(0)
        try:
            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        except OSError:
            raise SetupError(say('core.setup.busy-elsewhere')) from None
        # Both speech models at once, unless a person has chosen other languages.
        both = args.gigaam or pair and not args.speakers
        models(folder, report, gigaam_files(folder) if both and not gigaam_ready(folder) else ())
        if args.speakers:
            speakers(folder, report)
        if both:
            gigaam(folder, report)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    modes = parser.add_mutually_exclusive_group()
    modes.add_argument('--state', action='store_true', help='что уже подготовлено, одна строка JSON')
    modes.add_argument('--libraries', action='store_true', help='только библиотеки')
    modes.add_argument('--models', action='store_true', help='только модели')
    modes.add_argument('--speakers', action='store_true', help='модели и та, что различает собеседников')
    modes.add_argument('--gigaam', action='store_true', help='модели, если до этого была только Parakeet: добавить GigaAM')
    modes.add_argument('--convert-gigaam', action='store_true', help=argparse.SUPPRESS)
    modes.add_argument('--test-gigaam', action='store_true', help=argparse.SUPPRESS)
    modes.add_argument('--compress', action='store_true', help=argparse.SUPPRESS)
    modes.add_argument('--self-test', action='store_true', help=argparse.SUPPRESS)
    parser.add_argument('--json', action='store_true', help='ход работы строками JSON')
    args = parser.parse_args()
    settings = load_settings(ROOT / 'settings.json', personal_settings())
    folder = settings['models']
    pair = Recordings(settings['recordings'], personal_settings()).speech_model == 'gigaam'
    if args.state:
        more = sum(size for size, _ in GIGAAM_TEXT.values())
        size = (more if pair else 0) + sum(size for _, files in (*FILES.values(), (None, ENCODER)) for size, _ in files.values())
        print(json.dumps(dict(models=models_ready(folder),
                              speakers=settings['diarization_models'] is not None, size=size,
                              gigaam=gigaam_ready(folder), gigaam_size=more)))
        return 0
    if args.convert_gigaam or args.test_gigaam:
        convert_gigaam(folder) if args.convert_gigaam else test_gigaam(settings)
        return 0
    if args.compress or args.self_test:
        compress(folder) if args.compress else self_test(settings)
        return 0
    report = Report(args.json)
    try:
        prepare(args, folder, report, pair)
    except SetupError as error:
        report.end(str(error))
        return 1
    except OSError as error:
        report.end(say('core.setup.not-written', error=type(error).__name__))
        return 1
    report.end()
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
