"""Prepare libraries and models next to the program. Can be interrupted and run again.

Runs on a bare Python: only the standard library may be imported before the libraries are installed.
"""

import argparse
import getpass
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import urllib.error
import urllib.request

ROOT = Path(__file__).resolve().parent.parent
MODELS = ROOT / 'models'
REQUIREMENTS = ROOT / 'requirements.txt'
FREE_GB = 9
PARAKEET = 'istupakov/parakeet-tdt-0.6b-v3-onnx', '36f28a2de19134f6ff12d6fe9da639041b92ae7f'
GIGAAM = 'ai-sage/GigaAM-v4', '180301a192bb45bc2b2ca122e0d4aab24ffe7a96'
COMMUNITY = 'pyannote/speaker-diarization-community-1', '3533c8cf8e369892e6b79ff1bf80f7b0286a54ee'
FILES = {
    'gigaam': (GIGAAM, {
        'modeling_gigaam.py': 'dc0b2b56e98c55dddcce2ec6400ea8df3958883a700c153a869577bcf4f52db8',
        'vad.safetensors': 'fd8dfeba717992416d7f76689977c4ae9e9cc99737c1853ed625355b9f2bf692',
        'vad_config.json': 'a2668614c2e0f8385115b6676c10c4cc02eb105bec4b4982582c56838c4b1141'}),
    'parakeet': (PARAKEET, {
        'vocab.txt': 'd58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d',
        'nemo128.onnx': 'a9fde1486ebfcc08f328d75ad4610c67835fea58c73ba57e3209a6f6cf019e9f',
        'decoder_joint-model.onnx': 'e978ddf6688527182c10fde2eb4b83068421648985ef23f7a86be732be8706c1'}),
}
ENCODER = {'encoder-model.onnx': '98a74b21b4cc0017c1e7030319a4a96f4a9506e50f0708f3a516d02a77c96bb1',
           'encoder-model.onnx.data': '9a22d372c51455c34f13405da2520baefb7125bd16981397561423ed32d24f36'}
SPEAKERS = {'segmentation/pytorch_model.bin': '7ad24338d844fb95985486eb1a464e32d229f6d7a03c9abe60f978bacf3f816e',
            'embedding/pytorch_model.bin': '6f10ff60898a1d185fa22e1d11e0bfa8a92efec811f11bca48cb8cafebefd929'}


class SetupError(Exception):
    pass


class NoForeignAuthorization(urllib.request.HTTPRedirectHandler):
    """The token is for Hugging Face only, not for the storage it redirects to."""

    def redirect_request(self, *args):
        request = super().redirect_request(*args)
        if request is not None:
            request.headers.pop('Authorization', None)
        return request


def digest(path):
    result = hashlib.sha256()
    with open(path, 'rb') as file:
        while block := file.read(1 << 20):
            result.update(block)
    return result.hexdigest()


def download(source, name, folder, expected, token=None):
    target = folder / name
    if target.exists():
        if digest(target) == expected:
            return
        target.unlink()
    target.parent.mkdir(parents=True, exist_ok=True)
    part = target.with_name(target.name + '.part')
    opener = urllib.request.build_opener(NoForeignAuthorization())
    for attempt in range(5):
        done = part.stat().st_size if part.exists() else 0
        request = urllib.request.Request('https://huggingface.co/{}/resolve/{}/{}'.format(*source, name))
        if done:
            request.add_header('Range', f'bytes={done}-')
        if token:
            request.add_header('Authorization', f'Bearer {token}')
        try:
            with opener.open(request, timeout=60) as answer:
                if done and answer.status != 206:
                    done = 0
                total = done + int(answer.headers['Content-Length'])
                with open(part, 'ab' if done else 'wb') as file:
                    while block := answer.read(1 << 20):
                        file.write(block)
                        done += len(block)
                        print(f'\r  {name}: {done >> 20} из {total >> 20} МБ ', end='', flush=True)
            print()
            if done == total:
                break
        except urllib.error.HTTPError as error:
            if error.code == 416:  # Everything had arrived before the interruption.
                break
            if error.code in (401, 403):
                raise SetupError('Hugging Face не дал доступ: нужен ключ и согласие с условиями модели.') from None
            print(f'\n  Ответ сервера {error.code}, повторяем')
        except OSError:
            print('\n  Связь прервалась, продолжаем с того же места')
    else:
        raise SetupError(f'Не удалось скачать {name}. Запустите подготовку ещё раз, она продолжится.')
    if digest(part) != expected:
        part.unlink()
        raise SetupError(f'{name} скачался с ошибкой. Запустите подготовку ещё раз.')
    part.replace(target)


def run(*arguments):
    if subprocess.run([sys.executable, '-X', 'utf8', *map(str, arguments)], cwd=ROOT).returncode:
        raise SetupError('Шаг не завершился, причина написана выше.')


def wanted():
    """Changes when an update needs other libraries or models."""
    state = REQUIREMENTS.read_bytes().replace(b'\r\n', b'\n') + json.dumps([FILES, ENCODER]).encode()
    return hashlib.sha256(state).hexdigest()


def ready():
    try:
        return (MODELS / 'ready').read_text() == wanted()
    except OSError:
        return False


def compress():
    """FP32 to INT8: 2.4 GB become 0.65 GB, and the NPU accepts the model."""
    import nncf
    import openvino as ov

    folder = MODELS / 'parakeet'
    model = nncf.compress_weights(ov.Core().read_model(folder / 'encoder-model.onnx'),
                                  mode=nncf.CompressWeightsMode.INT8_SYM)
    ov.save_model(model, folder / 'new.xml', compress_to_fp16=True)
    (folder / 'new.bin').replace(folder / 'encoder-int8.bin')
    (folder / 'new.xml').replace(folder / 'encoder-int8.xml')


def check():
    import numpy as np

    from recognition import GigaVAD, Parakeet
    from settings import load_settings, personal_settings

    settings = load_settings(ROOT / 'settings.json', personal_settings())
    silence = np.zeros(16000, dtype=np.int16)
    GigaVAD(settings['gigaam_vad_assets'], settings['vad_threads']).probabilities(silence)
    model = Parakeet(settings)
    model.decode(silence, 0)
    print('  Распознавание считает', model.device)


def prepare():
    MODELS.mkdir(exist_ok=True)
    encoder = MODELS / 'parakeet' / 'encoder-int8.xml'
    if not encoder.exists() and shutil.disk_usage(ROOT).free < FREE_GB << 30:
        raise SetupError(f'Нужно {FREE_GB} ГБ свободного места на этом диске. После подготовки останется занято около 3.')
    print('1 из 4. Библиотеки')
    run('-m', 'ensurepip', '--upgrade')
    run('-m', 'pip', 'install', '--disable-pip-version-check', '--no-warn-script-location', '-r', REQUIREMENTS)
    print('2 из 4. Модели')
    for folder, (source, files) in FILES.items():
        for name, expected in files.items():
            download(source, name, MODELS / folder, expected)
    if not encoder.exists():
        for name, expected in ENCODER.items():
            download(PARAKEET, name, MODELS / 'parakeet', expected)
        print('3 из 4. Сжимаем модель, это займёт несколько минут')
        run(Path(__file__), '--compress')
    for name in ENCODER:
        (MODELS / 'parakeet' / name).unlink(missing_ok=True)
    print('4 из 4. Проверяем. Первый запуск на новом компьютере бывает долгим')
    run(Path(__file__), '--self-test')
    (MODELS / 'ready').write_text(wanted())


def speakers():
    if (MODELS / 'speakers' / 'community1.json').exists():
        print('Модель собеседников уже готова.')
        return
    print('Модель, которая различает собеседников, бесплатная, но её авторы просят войти на Hugging Face.\n'
          '1. Примите условия: https://huggingface.co/pyannote/speaker-diarization-community-1\n'
          '2. Создайте ключ с правом чтения: https://huggingface.co/settings/tokens\n'
          'Ключ нужен один раз и никуда не сохраняется.')
    token = os.environ.get('HF_TOKEN') or getpass.getpass('Ключ (при вставке не виден): ').strip()
    source, tool = MODELS / 'speakers-source', ROOT / 'runtime' / 'speakers-tool'
    for name, expected in SPEAKERS.items():
        download(COMMUNITY, name, source, expected, token)
    # The converter needs other versions of the same libraries, so it lives apart and is removed afterwards.
    run('-m', 'venv', '--clear', tool)
    python = tool / 'Scripts' / 'python.exe'
    packages = Path(sys.executable).parent / 'Lib' / 'site-packages'
    for command in (['-m', 'pip', 'install', '--disable-pip-version-check', '--extra-index-url',
                     'https://download.pytorch.org/whl/cpu', 'torch==2.14.1+cpu', 'torchaudio==2.11.0',
                     'pyannote.audio==4.0.7'],
                    ['-X', 'utf8', '-B', ROOT / 'core' / 'prepare_diarization.py', source, MODELS / 'speakers',
                     '--export', '--openvino-packages', packages]):
        if subprocess.run([python, *map(str, command)], cwd=ROOT).returncode:
            raise SetupError('Модель собеседников не подготовлена, причина написана выше. Остальное работает.')
    shutil.rmtree(tool)
    shutil.rmtree(source)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    modes = parser.add_mutually_exclusive_group()
    modes.add_argument('--check', action='store_true', help='код 0, если всё подготовлено')
    modes.add_argument('--speakers', action='store_true', help='ещё и модель, которая различает собеседников')
    modes.add_argument('--compress', action='store_true', help=argparse.SUPPRESS)
    modes.add_argument('--self-test', action='store_true', help=argparse.SUPPRESS)
    args = parser.parse_args()
    if args.check:
        return int(not ready())
    if args.compress or args.self_test:
        compress() if args.compress else check()
        return 0
    try:
        if not ready():
            prepare()
        if args.speakers:
            speakers()
    except SetupError as error:
        print(f'\n{error}')
        return 1
    print('\nГотово.')
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
