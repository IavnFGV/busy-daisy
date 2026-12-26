"""Are the pinned model files still on Hugging Face? Asks only for headers, downloads nothing."""

from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import sys
import urllib.error
import urllib.request

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / 'core'))
import setup


class NoRedirect(urllib.request.HTTPRedirectHandler):
    """The first answer already carries the size and the sum, the storage behind it does not."""

    def redirect_request(self, *_):
        return None


def look(item):
    source, revision, name, size, sha = item
    url = f'{setup.SITE}/{source}/resolve/{revision}/{name}'
    for attempt in range(3):
        try:
            answer = urllib.request.build_opener(NoRedirect()).open(urllib.request.Request(url, method='HEAD'), timeout=20)
            code, headers = answer.status, answer.headers
        except urllib.error.HTTPError as error:
            code, headers = error.code, error.headers
        except OSError as error:
            code, headers = type(error).__name__, {}
        if code in (200, 302, 307, 401, 403, 404):
            break
    if code in (401, 403) and source == setup.COMMUNITY[0]:
        return True, f'{source}@{revision[:7]} {name}: на месте, нужен ключ'
    found = headers.get('X-Linked-Size') or headers.get('Content-Length')
    etag = (headers.get('X-Linked-ETag') or '').strip('"')
    good = code in (200, 302, 307) and found == str(size) and (len(etag) != 64 or etag == sha)
    return good, f'{source}@{revision[:7]} {name}: {"на месте" if good else f"НЕ ТОТ ИЛИ НЕТ ({code}, {found})"}'


def main():
    groups = [*setup.FILES.values(), (setup.GIGAAM, setup.GIGAAM_TEXT), (setup.PARAKEET, setup.ENCODER), (setup.COMMUNITY, setup.SPEAKERS)]
    wanted = [(source[0], revision, name, *file) for source, files in groups
              for revision in setup.MOVED.get(source, source[1:]) for name, file in files.items()]
    with ThreadPoolExecutor(6) as pool:
        results = list(pool.map(look, wanted))
    for _, text in results:
        print(text)
    return 0 if all(good for good, _ in results) else 1


if __name__ == '__main__':
    raise SystemExit(main())
