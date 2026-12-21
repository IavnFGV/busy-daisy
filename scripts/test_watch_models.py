import unittest

import watch_models as watch


class CompareTests(unittest.TestCase):
    def compare(self, before, now):
        return watch.compare('a/b', 'f' * 40, {'model.bin'}, before, now)

    def test_nothing_new(self):
        self.assertIsNone(self.compare({'model.bin': '1'}, {'model.bin': '1'}))

    def test_changed_added_and_removed(self):
        mark, title, text = self.compare({'model.bin': '1', 'old.bin': '1'}, {'model.bin': '2', 'new.bin': '1'})
        self.assertIn('a/b', title)
        self.assertIn('**наш** `model.bin` — изменился', text)
        self.assertIn('- `new.bin` — добавился', text)
        self.assertIn('- `old.bin` — удалён', text)
        self.assertNotEqual(mark, self.compare({'model.bin': '1'}, {'model.bin': '3'})[0])
        self.assertEqual(mark, self.compare({'model.bin': '1', 'old.bin': '1'}, {'model.bin': '2', 'new.bin': '1'})[0])

    def test_vanished(self):
        self.assertTrue(self.compare({'model.bin': '1'}, None)[0].startswith('gone:'))

    def test_every_model_of_the_program_is_watched(self):
        self.assertEqual(set(watch.used()), {watch.setup.PARAKEET[0], watch.setup.GIGAAM[0], watch.setup.COMMUNITY[0]})


if __name__ == '__main__':
    unittest.main()
