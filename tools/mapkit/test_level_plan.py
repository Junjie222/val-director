import unittest

from mk_plan import classify_level


class LevelPlanTests(unittest.TestCase):
    def test_always_loaded_compact_defender_path_is_art(self):
        row = {'Package': 'ShooterGame/Content/Maps/Jam/Jam_ArtDefPathCExterior.umap',
               'StreamingClass': 'LevelStreamingAlwaysLoaded'}
        self.assertEqual(classify_level(row, 'Jam')[:3], ('ArtDefPathCExterior', 'art', True))
        row['StreamingClass'] = 'LevelStreamingDynamic'
        self.assertEqual(classify_level(row, 'Jam')[:3], ('ArtDefPathCExterior', 'art', False))


if __name__ == '__main__':
    unittest.main()
