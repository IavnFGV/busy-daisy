import ctypes as C
import os
import stat
import unittest
from unittest.mock import patch

import numpy as np
import soundfile

from file_audio import AWAY, BLOCK, MediaError, hold_source, identify, open_sound
from media_foundation import AAC, FIRST_AUDIO, PCM, PTR, TIME, TICKS, UINT, Reader, api, call, media_type, platform, release
from segment import RATE
from test_session import workspace_temp


def write_m4a(path):
    rate = 48000
    with platform() as (mf, rw):
        writer = PTR()
        api(rw, 'MFCreateSinkWriterFromURL', (C.c_wchar_p, PTR, PTR, PTR),
            str(path), None, None, C.byref(writer))
        try:
            stream = UINT()
            with media_type(mf, AAC, rate=rate, channels=1, bits=16, avg_bytes=16000) as output:
                call(writer, 3, (PTR, PTR), output, C.byref(stream))
            with media_type(mf, PCM, rate=rate, channels=1, bits=16, avg_bytes=rate * 2, block_align=2) as input_type:
                call(writer, 4, (UINT, PTR, PTR), stream, input_type, None)
            call(writer, 5)
            samples = (np.sin(np.arange(rate // 10) * 2 * np.pi * 440 / rate) * 14000).astype('<i2').tobytes()
            for block in range(10):
                sample, buffer, data = PTR(), PTR(), PTR()
                try:
                    api(mf, 'MFCreateSample', (PTR,), C.byref(sample))
                    api(mf, 'MFCreateMemoryBuffer', (UINT, PTR), len(samples), C.byref(buffer))
                    call(buffer, 3, (PTR, PTR, PTR), C.byref(data), None, None)
                    try:
                        C.memmove(data, samples, len(samples))
                    finally:
                        call(buffer, 4)
                    call(buffer, 6, (UINT,), len(samples))
                    call(sample, 42, (PTR,), buffer)
                    call(sample, 36, (TIME,), block * TICKS // 10)
                    call(sample, 38, (TIME,), TICKS // 10)
                    call(writer, 6, (UINT, PTR), stream, sample)
                finally:
                    release(buffer)
                    release(sample)
            call(writer, 11)
        finally:
            release(writer)


class FileAudioTests(unittest.TestCase):
    def setUp(self):
        self.folder = self.enterContext(workspace_temp())

    def test_sndfile_formats_stream_and_downmix(self):
        rate = 44100
        seconds = 1.2
        t = np.arange(round(seconds * rate)) / rate
        tone = 0.6 * np.sin(2 * np.pi * 220 * t)
        for ext, codec in (('wav', 'FLOAT'), ('flac', 'PCM_16'), ('mp3', 'MPEG_LAYER_III'), ('ogg', 'VORBIS')):
            with self.subTest(ext=ext):
                path = self.folder / f'Пример.{ext}'
                soundfile.write(path, np.column_stack((tone, tone / 2)), rate, subtype=codec)
                before = identify(str(path))
                with hold_source(before), open_sound(str(path)) as (duration, blocks):
                    blocks = list(blocks)
                self.assertAlmostEqual(duration, seconds, delta=0.1)
                self.assertGreater(len(blocks), 2)
                self.assertTrue(all(block.dtype == np.int16 and 0 < len(block) <= BLOCK for block in blocks))
                self.assertAlmostEqual(sum(map(len, blocks)), RATE * seconds, delta=1600)
                self.assertGreater(np.max(blocks[0]), 6000)
                self.assertEqual(identify(str(path)), before)

    def test_cloud_attributes_rejected_before_open(self):
        path = self.folder / 'example.wav'
        path.touch()
        if os.name == 'nt':
            for bit in (0x1000, 0x40000, 0x400000):
                with self.subTest(bit=bit), patch('file_audio.ctypes.windll.kernel32.GetFileAttributesW', return_value=bit):
                    with patch('file_audio.Path.resolve', side_effect=AssertionError('placeholder resolved')):
                        with self.assertRaises(MediaError) as error:
                            identify(str(path))
                    self.assertEqual(error.exception.code, 'offline')
        self.assertEqual(AWAY, 0x441000)

    @unittest.skipUnless(os.name == 'nt', 'Windows reparse points required')
    def test_link_chain_checks_cloud_target_before_resolving_or_opening_it(self):
        shortcut = self.folder / 'linked'
        alias = self.folder / 'alias.wav'
        cloud = self.folder / 'cloud.wav'
        names = {str(shortcut): (0x410, self.folder), str(alias): (0x400, cloud), str(cloud): (0x40000, None)}
        query = C.windll.kernel32.GetFileAttributesW
        query.argtypes, query.restype = (C.c_wchar_p,), C.c_uint32

        def attrs(path):
            name = path[4:]
            return names[name][0] if name in names else query(path)

        def link(path):
            return str(names[path[4:]][1])

        with patch('file_audio.ctypes.windll.kernel32.GetFileAttributesW', side_effect=attrs), \
                patch('file_audio.reparse_tag', side_effect=[stat.IO_REPARSE_TAG_MOUNT_POINT, stat.IO_REPARSE_TAG_SYMLINK]), \
                patch('file_audio.os.readlink', side_effect=link) as readlink, \
                patch('file_audio.Path.resolve', side_effect=AssertionError('placeholder resolved')), \
                patch('file_audio.Path.lstat', side_effect=AssertionError('placeholder opened')):
            with self.assertRaises(MediaError) as error:
                identify(str(shortcut / 'alias.wav'))
        self.assertEqual(error.exception.code, 'offline')
        self.assertEqual(readlink.call_count, 2)

    def test_invalid_missing_and_corrupt_file(self):
        for path, code in (('file.wav', 'bad_arguments'), (str(self.folder / 'x.txt'), 'format'),
                           (str(self.folder / 'x.wav'), 'missing')):
            with self.assertRaises(MediaError) as error:
                identify(path)
            self.assertEqual(error.exception.code, code)
        for ext in ('wav', 'm4a'):
            path = self.folder / f'bad.{ext}'
            path.write_bytes(b'broken media')
            with self.assertRaises(MediaError) as error:
                with open_sound(str(path)):
                    self.fail('accepted corrupt media')
            self.assertEqual(error.exception.code, 'codec')

    def test_media_without_an_audio_stream_has_its_own_error(self):
        from contextlib import ExitStack

        def missing_audio(_reader, slot, _types, stream, *_args):
            self.assertEqual((slot, stream), (5, FIRST_AUDIO))
            raise OSError(0xc00d36b3, 'no stream')

        with patch('media_foundation.api'), patch('media_foundation.call', side_effect=missing_audio), ExitStack() as stack:
            with self.assertRaises(MediaError) as error:
                Reader(None, None, self.folder / 'video.mp4', stack)
        self.assertEqual(error.exception.code, 'no_audio')

    @unittest.skipUnless(os.name == 'nt', 'Windows file sharing required')
    def test_open_source_disallows_concurrent_writes(self):
        path = self.folder / 'example.wav'
        path.write_bytes(b'fictional')
        with hold_source(identify(str(path))):
            with self.assertRaises(PermissionError):
                with path.open('r+b'):
                    self.fail('accepted write access')
        self.assertEqual(path.read_bytes(), b'fictional')

    @unittest.skipUnless(os.name == 'nt', 'Media Foundation requires Windows')
    def test_media_foundation_decodes_its_own_aac_file(self):
        path = self.folder / 'Искусственный тон.m4a'
        try:
            write_m4a(path)
        except OSError as error:
            if getattr(error, 'winerror', None) == 126 or error.errno == 0xc00d5212:
                self.skipTest('Media Foundation or the Windows AAC encoder is not installed')
            raise
        source = identify(str(path))
        with hold_source(source), open_sound(str(path)) as (duration, blocks):
            output = np.concatenate(list(blocks))
        self.assertAlmostEqual(duration, 1, delta=0.15)
        self.assertAlmostEqual(len(output), RATE, delta=2000)
        self.assertGreater(np.max(output), 6000)
        self.assertEqual(identify(str(path)), source)
