import hashlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import ssl
import threading
import unittest
from unittest.mock import Mock, patch
import urllib.error

import setup
from test_session import workspace_temp

DATA = bytes(range(256)) * 4000


class Site(BaseHTTPRequestHandler):
    """Breaks the first connection halfway, then continues from where it is asked."""

    def do_GET(self):
        self.server.seen.append((self.headers['Range'], self.headers['Authorization']))
        self.server.paths.append(self.path)
        code = self.server.codes.get(self.path.split('/')[4])
        if code:
            self.send_error(code)
            return
        start = int((self.headers['Range'] or 'bytes=0-')[6:-1])
        self.send_response(206 if start else 200)
        self.send_header('Content-Length', str(len(DATA) - start))
        self.end_headers()
        self.wfile.write(DATA[start:start + self.server.piece])

    def log_message(self, *_):
        pass


class PrepareTests(unittest.TestCase):
    def prepared(self, goal, pair=True, ready=False):
        """What one start asks for: files downloaded with the first models, then what is prepared."""
        with workspace_temp() as folder:
            args = Mock(models=False, speakers=False, gigaam=False, libraries=False, **{})
            setattr(args, goal, True)
            with patch.object(setup, 'models') as models, patch.object(setup, 'gigaam') as gigaam, \
                    patch.object(setup, 'speakers'), patch.object(setup, 'gigaam_ready', return_value=ready):
                setup.prepare(args, folder, Mock(), pair)
                return len(models.call_args.args[2]), gigaam.called

    def test_new_user_gets_both_speech_models_in_one_download(self):
        self.assertEqual(self.prepared('models'), (len(setup.GIGAAM_TEXT), True))
        self.assertEqual(self.prepared('models', ready=True), (0, True))

    def test_other_languages_need_one_model(self):
        self.assertEqual(self.prepared('models', pair=False), (0, False))
        self.assertEqual(self.prepared('gigaam', pair=False), (len(setup.GIGAAM_TEXT), True))

    def test_speakers_bring_no_other_download(self):
        self.assertEqual(self.prepared('speakers'), (0, False))


class DownloadTests(unittest.TestCase):
    def setUp(self):
        self.folder = self.enterContext(workspace_temp())
        self.server = ThreadingHTTPServer(('127.0.0.1', 0), Site)
        self.server.seen, self.server.paths, self.server.codes = [], [], {}
        self.server.piece = len(DATA) // 2
        threading.Thread(target=self.server.serve_forever, daemon=True).start()
        self.addCleanup(self.server.server_close)
        self.addCleanup(self.server.shutdown)
        self.enterContext(patch.object(setup, 'SITE', f'http://127.0.0.1:{self.server.server_port}'))
        self.enterContext(patch.object(setup.time, 'sleep'))

    def fetch(self, sha):
        steps = []
        setup.download_all([(('a/b', 'rev'), 'model.bin', self.folder / 'model.bin', len(DATA), sha)],
                           lambda *step: steps.append(step))
        return steps

    def test_broken_download_continues_and_is_not_repeated(self):
        sha = hashlib.sha256(DATA).hexdigest()
        steps = self.fetch(sha)
        self.assertEqual((self.folder / 'model.bin').read_bytes(), DATA)
        self.assertEqual(self.server.seen, [(None, None), (f'bytes={len(DATA) // 2}-', None)])
        self.assertEqual(steps[-1], ('download', len(DATA), len(DATA)))
        self.assertEqual(self.fetch(sha), [])
        self.assertEqual(len(self.server.seen), 2)

    def test_wrong_file_is_never_kept(self):
        with self.assertRaises(setup.SetupError):
            self.fetch('0' * 64)
        self.assertEqual(list(self.folder.iterdir()), [])

    def test_many_breaks_do_not_stop_a_download_that_moves_on(self):
        self.server.piece = len(DATA) // 12
        self.fetch(hashlib.sha256(DATA).hexdigest())
        self.assertEqual((self.folder / 'model.bin').read_bytes(), DATA)
        self.assertGreater(len(self.server.seen), 10)

    def test_vanished_revision_is_replaced(self):
        self.server.codes = {'gone': 404}
        with patch.object(setup, 'MOVED', {('a/b', 'rev'): ('gone', 'kept')}):
            self.fetch(hashlib.sha256(DATA).hexdigest())
        self.assertEqual((self.folder / 'model.bin').read_bytes(), DATA)
        self.assertEqual(self.server.paths[:2], ['/a/b/resolve/gone/model.bin', '/a/b/resolve/kept/model.bin'])

    def test_missing_file_is_not_called_a_broken_connection(self):
        self.server.codes = {'rev': 404}
        with self.assertRaisesRegex(setup.SetupError, 'больше нет на Hugging Face'):
            self.fetch('0' * 64)
        self.assertEqual(len(self.server.seen), 1)

    def test_server_error_is_named(self):
        self.server.codes = {'rev': 503}
        with self.assertRaisesRegex(setup.SetupError, '503'):
            self.fetch('0' * 64)
        self.assertEqual(len(self.server.seen), 5)

    def test_bad_certificate_is_named(self):
        refused = urllib.error.URLError(ssl.SSLCertVerificationError('unable to get local issuer certificate'))
        with patch.object(setup.urllib.request.OpenerDirector, 'open', side_effect=refused), \
                self.assertRaisesRegex(setup.SetupError, 'сертификат'):
            self.fetch('0' * 64)


class ProcessorTests(unittest.TestCase):
    def test_half_precision_is_avoided_only_where_it_crashes(self):
        from recognition import cpu_options

        for name, has, expected in (('INTEL(R) XEON(R) PLATINUM 8573C', ['FP32', 'FP16'], 'f32'),
                                    ('Intel(R) Xeon(R) E5', ['FP32', 'INT8'], None),
                                    ('Intel(R) Core(TM) Ultra 7', ['FP32', 'FP16'], None)):
            core = Mock()
            core.get_property.side_effect = lambda _, key: name if key == 'FULL_DEVICE_NAME' else has
            self.assertEqual(cpu_options(core, 4).get('INFERENCE_PRECISION_HINT'), expected)


class ReadyMarkTests(unittest.TestCase):
    def test_mark_changes_only_with_the_models(self):
        # Another value makes every installed copy ask for the models again. Change it only together with the files.
        self.assertEqual(setup.models_state(), '725c056416abf65d9167d5e14a3a3a8b6c024384a49589103a506a35df25a3ad')


if __name__ == '__main__':
    unittest.main()
