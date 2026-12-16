import hashlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import threading
import unittest
from unittest.mock import patch

import setup
from test_session import workspace_temp

DATA = bytes(range(256)) * 4000


class Site(BaseHTTPRequestHandler):
    """Breaks the first connection halfway, then continues from where it is asked."""

    def do_GET(self):
        self.server.seen.append((self.headers['Range'], self.headers['Authorization']))
        start = int((self.headers['Range'] or 'bytes=0-')[6:-1])
        self.send_response(206 if start else 200)
        self.send_header('Content-Length', str(len(DATA) - start))
        self.end_headers()
        self.wfile.write(DATA[start:len(DATA) // 2] if not start else DATA[start:])

    def log_message(self, *_):
        pass


class DownloadTests(unittest.TestCase):
    def setUp(self):
        self.folder = self.enterContext(workspace_temp())
        self.server = ThreadingHTTPServer(('127.0.0.1', 0), Site)
        self.server.seen = []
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


if __name__ == '__main__':
    unittest.main()
