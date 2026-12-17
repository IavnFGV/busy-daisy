import ctypes as C
from fractions import Fraction
import os
import stat
import unittest
from unittest.mock import patch

import av
import numpy as np

from file_audio import AWAY, BLOCK, EXTENSIONS, MediaError, hold_source, identify, open_sound
from segment import RATE
from test_session import workspace_temp


SAMPLES = (
    ('wav', 'pcm_f32le', None), ('mp3', 'libmp3lame', None), ('m4a', 'aac', None), ('aac', 'aac', None),
    ('flac', 'flac', None), ('ogg', 'libopus', None), ('opus', 'libopus', None), ('wma', 'wmav2', None),
    ('aiff', 'pcm_s16be', None), ('mp4', 'aac', 'mpeg4'), ('m4v', 'aac', 'mpeg4'), ('mkv', 'aac', 'mpeg4'),
    ('mov', 'aac', 'mpeg4'), ('webm', 'libopus', 'libvpx'), ('avi', 'libmp3lame', 'mpeg4'), ('wmv', 'wmav2', 'wmv2'),
    ('3gp', 'aac', 'mpeg4'), ('ts', 'aac', 'mpeg2video'), ('mpg', 'mp2', 'mpeg2video'))
FORMATS = {'m4a': 'ipod', 'aac': 'adts', 'wma': 'asf', 'wmv': 'asf', 'm4v': 'mp4', 'ts': 'mpegts', 'mpg': 'mpeg'}


def write_media(path, sound='pcm_s16le', picture=None, seconds=1.2, hole=None, rate=48000):
    """A tone, with moving grey where a picture is asked for. `hole` is when the sound stops and for how long."""
    with av.open(str(path), 'w', format=FORMATS.get(path.suffix[1:])) as out:
        video = audio = None
        if picture:
            video = out.add_stream(picture, rate=25)
            video.codec_context.width, video.codec_context.height, video.codec_context.pix_fmt = 64, 48, 'yuv420p'
        if sound:
            audio = out.add_stream(sound, rate=rate, layout='stereo')
            audio.codec_context.bit_rate = 128000
        if video:
            for index in range(round(seconds * 25)):
                frame = av.VideoFrame.from_ndarray(np.full((48, 64, 3), index * 8 % 255, np.uint8), format='rgb24')
                frame.pts, frame.time_base = index, Fraction(1, 25)
                out.mux(video.encode(frame))
            out.mux(video.encode(None))
        if audio:
            for start in range(0, round(seconds * rate), 960):
                wave = np.sin(np.arange(start, start + 960) * 2 * np.pi * 220 / rate) * 19000
                frame = av.AudioFrame.from_ndarray(np.repeat(wave, 2).astype(np.int16)[None], format='s16', layout='stereo')
                late = round(hole[1] * rate) if hole and start >= hole[0] * rate else 0
                frame.sample_rate, frame.pts, frame.time_base = rate, start + late, Fraction(1, rate)
                out.mux(audio.encode(frame))
            out.mux(audio.encode(None))


def read(path):
    with open_sound(str(path)) as (duration, blocks):
        return duration, list(blocks)


class FileAudioTests(unittest.TestCase):
    def setUp(self):
        self.folder = self.enterContext(workspace_temp())

    def test_every_format_is_read_in_small_blocks_and_left_alone(self):
        self.assertEqual({'.' + ext for ext, *_ in SAMPLES} | {'.amr'}, EXTENSIONS)  # There is no AMR encoder.
        for ext, sound, picture in SAMPLES:
            with self.subTest(ext=ext):
                path = self.folder / f'Пример.{ext}'
                write_media(path, sound, picture)
                before = identify(str(path))
                with hold_source(before):
                    duration, blocks = read(path)
                if ext == 'aac':
                    self.assertIsNone(duration)
                else:
                    self.assertAlmostEqual(duration, 1.2, delta=0.15)
                self.assertTrue(all(block.dtype == np.int16 and 0 < len(block) <= BLOCK for block in blocks))
                self.assertAlmostEqual(sum(map(len, blocks)), RATE * 1.2, delta=1600)
                self.assertGreater(np.max(blocks[1]), 12000)
                self.assertEqual(identify(str(path)), before)

    def test_the_same_file_always_gives_the_same_samples(self):
        # Continuing after a pause counts samples from the beginning.
        path = self.folder / 'talk.mp4'
        write_media(path, 'aac', 'mpeg4', seconds=3)
        self.assertTrue(np.array_equal(np.concatenate(read(path)[1]), np.concatenate(read(path)[1])))

    def test_a_hole_in_the_sound_becomes_silence_so_times_stay_right(self):
        path = self.folder / 'hole.mkv'
        write_media(path, 'pcm_s16le', seconds=2, hole=(1, 3))
        sound = np.concatenate(read(path)[1])
        self.assertAlmostEqual(len(sound), 5 * RATE, delta=200)
        self.assertGreater(np.max(sound[:RATE - 200]), 12000)
        self.assertEqual(np.max(np.abs(sound[RATE + 200:4 * RATE - 200])), 0)
        self.assertGreater(np.max(sound[4 * RATE + 200:]), 12000)

    def test_damage_inside_a_file_does_not_stop_it(self):
        path = self.folder / 'damaged.mp3'
        write_media(path, 'libmp3lame', seconds=4)
        data = bytearray(path.read_bytes())
        data[len(data) // 2:len(data) // 2 + 1500] = b'\xff' * 1500
        path.write_bytes(data)
        self.assertAlmostEqual(sum(map(len, read(path)[1])), 4 * RATE, delta=RATE // 2)

    def test_old_russian_tags_do_not_matter(self):
        path = self.folder / 'tags.mp3'
        write_media(path, 'libmp3lame')
        title = b'\x00' + 'Совещание'.encode('cp1251')
        frame = b'TIT2' + len(title).to_bytes(4, 'big') + b'\x00\x00' + title
        path.write_bytes(b'ID3\x03\x00\x00' + bytes((0, 0, 0, len(frame))) + frame + path.read_bytes())
        self.assertAlmostEqual(sum(map(len, read(path)[1])), RATE * 1.2, delta=1600)

    def test_a_playlist_under_a_media_name_is_refused(self):
        write_media(self.folder / 'other.ts', 'aac')
        for name, text in (('list.mp4', f'#EXTM3U\n#EXT-X-TARGETDURATION:2\n#EXTINF:1.2,\nother.ts\n#EXT-X-ENDLIST\n'),
                           ('list.mkv', f"ffconcat version 1.0\nfile 'other.ts'\n")):
            with self.subTest(name=name):
                (self.folder / name).write_text(text, encoding='utf-8')
                with self.assertRaises(MediaError) as error:
                    read(self.folder / name)
                self.assertEqual(error.exception.code, 'codec')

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
        path = self.folder / 'silent.mp4'
        write_media(path, None, 'mpeg4')
        with self.assertRaises(MediaError) as error:
            read(path)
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
