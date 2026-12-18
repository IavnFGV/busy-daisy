import json
from pathlib import Path
import tempfile
import unittest

import vd_library


class VdLibraryTests(unittest.TestCase):
    def setUp(self):
        self.temp = self.enterContext(tempfile.TemporaryDirectory())
        self.root = Path(self.temp).resolve()  # The runner gives a short 8.3 name.
        self.appdata = self.root / 'LocalAppData'
        self.workspace = self.root / 'VD' / 'workspace'
        self.output = self.workspace / 'output'
        self.media = self.workspace / 'media'
        self.output.mkdir(parents=True)
        self.media.mkdir()

    def write_json(self, path, data):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(data, ensure_ascii=False), encoding='utf-8')

    def source(self, name):
        path = self.media / name
        path.write_bytes(b'invented media')
        return path

    def variant(self, name, video, manifest=None, speech=None, transcript=None, edits=None):
        folder = self.output / name
        folder.mkdir(parents=True, exist_ok=True)
        data = {'video': str(video), 'engine': 'invented'}
        data.update(manifest or {})
        self.write_json(folder / 'manifest.json', data)
        if speech is not None:
            self.write_json(folder / 'speech.json', speech)
        if transcript is not None:
            self.write_json(folder / 'transcript.json', transcript)
        if edits is not None:
            self.write_json(folder / 'transcript-edits.json', edits)
        return folder

    def test_find_workspace_config_and_default(self):
        self.assertIsNone(vd_library.find_workspace(self.appdata, []))

        default = self.appdata / 'Programs' / 'VideoDescriptor' / 'windows-app' / 'runtime' / 'workspace'
        default.mkdir(parents=True)
        self.assertEqual(vd_library.find_workspace(self.appdata, []), default)

        custom = self.root / 'chosen' / 'records'
        custom.mkdir(parents=True)
        install = self.root / 'install'
        example = install / 'config.example.json'
        local = install / 'config.local.json'
        self.write_json(example, {'records_directory': ''})
        self.write_json(local, {'records_directory': str(custom)})
        self.assertEqual(vd_library.find_workspace(self.appdata, [example, local]), custom)

        broken = install / 'broken.json'
        broken.write_text('{not json', encoding='utf-8')
        self.assertEqual(vd_library.find_workspace(self.appdata, [broken]), default)
        missing = install / 'nowhere.json'
        self.write_json(missing, {'records_directory': str(self.root / 'absent')})
        self.assertIsNone(vd_library.find_workspace(self.appdata, [missing]))

    def test_list_records_title_fallbacks_kind_time_and_notes(self):
        video = self.source('Лекция про стенд.mp4')
        first = self.variant(
            'speech-one', 'media/Лекция про стенд.mp4',
            manifest={'processed_duration': 12.5},
            speech={'segments': [{'start': 0, 'end': 1, 'text': 'Привет', 'speaker': 0}]},
        )
        (first / 'notes.md').write_text('Конспект из файла', encoding='utf-8')
        (first / 'article.md').write_text('Статья', encoding='utf-8')
        self.write_json(self.output / 'jobs' / 'one' / 'job.json', {
            'id': 'one', 'video': str(video), 'title': 'Название задания', 'created': 1700000000,
        })
        self.write_json(self.output / 'lecture-titles.json', {
            'media/Лекция про стенд.mp4': 'Переименованная лекция',
        })

        audio = self.source('Звонок.mp3')
        self.variant('speech-two', str(audio), manifest={'version_created': 1700000100})

        # Temporary and lock entries must not become records.
        (self.output / '.speech-bad.tmp').mkdir()
        (self.output / '.speech-bad.tmp' / 'manifest.json').write_text('{', encoding='utf-8')
        (self.output / 'worker.lock').write_text('', encoding='utf-8')

        records = {item['id']: item for item in vd_library.list_records(self.workspace)}
        self.assertEqual(set(records), {'speech-one', 'speech-two'})
        self.assertNotIn('error', records['speech-one'])
        self.assertEqual(records['speech-one']['title'], 'Переименованная лекция')
        self.assertEqual(records['speech-one']['source'], str(video.resolve()))
        self.assertEqual(records['speech-one']['duration_s'], 12.5)
        self.assertEqual(records['speech-one']['created'], 1700000000)
        self.assertTrue(records['speech-one']['has_notes'])
        self.assertTrue(records['speech-one']['has_article'])
        self.assertEqual(records['speech-one']['kind'], 'video')

        self.assertEqual(records['speech-two']['title'], 'Звонок.mp3')
        self.assertIsNone(records['speech-two']['duration_s'])
        self.assertEqual(records['speech-two']['created'], 1700000100)
        self.assertFalse(records['speech-two']['has_notes'])
        self.assertFalse(records['speech-two']['has_article'])
        self.assertEqual(records['speech-two']['kind'], 'audio')

    def test_job_title_is_used_without_lecture_title(self):
        source = self.source('clip.mp4')
        self.variant('speech-job', str(source))
        self.write_json(self.output / 'jobs' / 'job' / 'job.json', {
            'id': 'job', 'video': str(source), 'title': 'Из задания', 'created': 1700000300,
        })
        records = vd_library.list_records(self.workspace)
        self.assertEqual(records[0]['title'], 'Из задания')
        self.assertEqual(records[0]['created'], 1700000300)

    def test_derived_variant_is_not_a_second_record(self):
        source = self.source('talk.mp4')
        self.variant('speech-main', 'media/talk.mp4', manifest={'processed_duration': 5})
        self.variant('derived-notes', str(source), manifest={'version_of': 'speech-main'})
        self.variant('derived-alone', str(self.source('other.mp4')), manifest={'version_of': 'speech-gone'})
        records = vd_library.list_records(self.workspace)
        self.assertEqual([item['id'] for item in records], ['speech-main'])

    def test_read_record_edits_hidden_speakers_minus_one_end_and_notes(self):
        folder = self.variant(
            'speech-edit', self.source('edit.mp4'),
            speech={
                'speaker_names': {'0': 'Я', '1': 'Гость'},
                'segments': [
                    {'start': 0, 'end': 2, 'text': 'Черновой текст', 'speaker': 0},
                    {'start': 2, 'end': -1, 'text': 'Ещё черновик', 'speaker': 1},
                ],
            },
            edits={
                'segments': [
                    {'start': 0.5, 'end': -1, 'text': 'Исправленная фраза', 'speaker': 0},
                    {'start': 3, 'end': 4.25, 'text': 'Вторая фраза', 'speaker': 1},
                ],
                'translations': {'x': 'y'},
                'updated': 1700000400,
                'hidden_speakers': ['1'],
            },
        )
        (folder / 'notes.md').write_text('Общий конспект', encoding='utf-8')
        (folder / 'notes.user.md').write_text('Личный конспект', encoding='utf-8')
        (folder / 'article.md').write_text('Готовая статья', encoding='utf-8')
        before = {path.name: path.read_bytes() for path in folder.iterdir()}

        data = vd_library.read_record(self.workspace, 'speech-edit')
        self.assertNotIn('error', data)
        self.assertEqual(data['segments'], [
            {'start': 0.5, 'end': None, 'text': 'Исправленная фраза', 'speaker': 0},
            {'start': 3, 'end': 4.25, 'text': 'Вторая фраза', 'speaker': 1},
        ])
        self.assertEqual(data['speaker_names'], {'0': 'Я', '1': 'Гость'})
        self.assertEqual(data['hidden_speakers'], ['1'])
        self.assertEqual(data['notes'], 'Личный конспект')
        self.assertEqual(data['article'], 'Готовая статья')
        self.assertEqual({path.name: path.read_bytes() for path in folder.iterdir()}, before)

    def test_record_without_speech_uses_transcript_and_fallback_notes(self):
        folder = self.variant(
            'speech-old', self.source('old.mp4'),
            transcript=[
                {'id': 'u1', 'start': 1, 'end': 2, 'text': 'Старая реплика'},
                {'id': 'u2', 'start': 2, 'end': -1, 'text': 'Без конца'},
            ],
        )
        (folder / 'notes.md').write_text('Старый конспект', encoding='utf-8')
        data = vd_library.read_record(self.workspace, 'speech-old')
        self.assertNotIn('error', data)
        self.assertEqual(data['segments'], [
            {'start': 1, 'end': 2, 'text': 'Старая реплика', 'speaker': 'unknown'},
            {'start': 2, 'end': None, 'text': 'Без конца', 'speaker': 'unknown'},
        ])
        self.assertEqual(data['speaker_names'], {})
        self.assertEqual(data['hidden_speakers'], [])
        self.assertEqual(data['notes'], 'Старый конспект')
        self.assertIsNone(data['article'])

    def test_projects_keep_order_and_missing_part_becomes_none(self):
        one = self.source('one.mp4')
        two = self.source('two.mp4')
        self.variant('speech-p1', str(one))
        self.variant('speech-p2', 'media/two.mp4')
        self.write_json(self.output / 'projects.json', {
            'revision': 3,
            'projects': [
                {'id': 'pr1', 'title': 'Выдуманный проект', 'created': 1, 'parts': [
                    {'video': 'media/two.mp4'},
                    {'video': 'media/gone.mp4'},
                    {'video': str(one)},
                ]},
                {'id': 'pr2', 'title': 'Пустой', 'parts': []},
            ],
        })
        projects = vd_library.list_projects(self.workspace)
        self.assertEqual(projects, [
            {'id': 'pr1', 'title': 'Выдуманный проект', 'parts': ['speech-p2', None, 'speech-p1']},
            {'id': 'pr2', 'title': 'Пустой', 'parts': []},
        ])

    def test_broken_files_mark_errors_and_leave_other_records(self):
        good = self.source('good.mp4')
        self.variant('speech-good', str(good), speech={
            'segments': [{'start': 0, 'end': 1, 'text': 'Целая реплика', 'speaker': 0}],
        })
        bad_folder = self.output / 'speech-bad'
        bad_folder.mkdir()
        (bad_folder / 'manifest.json').write_text('{broken', encoding='utf-8')
        broken_speech = self.variant(
            'speech-broken-speech', self.source('broken.mp4'),
            speech={'segments': [{'start': 0, 'end': 1, 'text': 'Не прочитать', 'speaker': 0}]},
        )
        (broken_speech / 'speech.json').write_text('{"segments": [', encoding='utf-8')
        broken_edits = self.variant(
            'speech-broken-edits', self.source('edits.mp4'),
            speech={'segments': [{'start': 0, 'end': 1, 'text': 'Исходная', 'speaker': 0}]},
            edits={'segments': []},
        )
        (broken_edits / 'transcript-edits.json').write_text('oops', encoding='utf-8')
        (self.output / 'lecture-titles.json').write_text('{bad', encoding='utf-8')

        records = vd_library.list_records(self.workspace)
        by_id = {item['id']: item for item in records}
        self.assertEqual(set(by_id), {'speech-good', 'speech-bad', 'speech-broken-speech', 'speech-broken-edits'})
        self.assertNotIn('error', by_id['speech-good'])
        self.assertIn('error', by_id['speech-bad'])
        self.assertTrue(any('А' <= char <= 'я' for char in by_id['speech-bad']['error']))
        self.assertEqual(by_id['speech-bad']['source'], None)

        broken = vd_library.read_record(self.workspace, 'speech-broken-speech')
        self.assertIn('error', broken)
        self.assertEqual(broken['segments'], [])
        partial = vd_library.read_record(self.workspace, 'speech-broken-edits')
        self.assertIn('error', partial)
        self.assertEqual(partial['segments'], [
            {'start': 0, 'end': 1, 'text': 'Исходная', 'speaker': 0},
        ])

        (self.output / 'projects.json').write_text('{broken', encoding='utf-8')
        projects = vd_library.list_projects(self.workspace)
        self.assertEqual(len(projects), 1)
        self.assertIn('error', projects[0])

    def test_missing_workspace_and_record_do_not_fail(self):
        absent = self.root / 'no-such-workspace'
        self.assertIsNone(vd_library.find_workspace(self.appdata, []))
        self.assertEqual(vd_library.list_records(absent), [])
        self.assertEqual(vd_library.list_projects(absent), [])
        self.assertIn('error', vd_library.read_record(absent, 'speech-x'))
        self.assertIn('error', vd_library.read_record(self.workspace, 'speech-missing'))
        self.assertIn('error', vd_library.read_record(self.workspace, '../escape'))


if __name__ == '__main__':
    unittest.main()
