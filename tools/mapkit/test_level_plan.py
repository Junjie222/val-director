import unittest

from mk_plan import classify_component, classify_level, classify_levels

MESH = 'ShooterGame/Content/Meshes/Crate.uasset'


def level(name, streaming='LevelStreamingAlwaysLoaded', **classes):
    return {'Package': f'ShooterGame/Content/Maps/Canyon/Canyon_{name}.umap' if name else 'ShooterGame/Content/Maps/Canyon/Canyon.umap',
            'StreamingClass': streaming if name else None, 'ExportClasses': classes}


def census(levels, placements):
    """placements: {level name: (art, gameplay actors, baked light)}; every crate has 100 triangles."""
    components = []
    for name, (art, gameplay, baked) in placements.items():
        package = level(name)['Package']
        for owner, count in (('StaticMeshActor', art), ('SpawnBarrier_C', gameplay)):
            components += [dict(Level=package, Owner='Crate', OwnerClass=owner, Mesh=MESH, Flags={}, OwnerFlags={},
                                MapBuildDataIds=['1' * 32 if baked else '0' * 32]) for _ in range(count)]
    return dict(Levels=levels, Components=components, Meshes={MESH: dict(Triangles=100, Sections=[dict(MaterialIndex=0)])})


class LevelPlanTests(unittest.TestCase):
    def test_always_loaded_compact_defender_path_is_art(self):
        row = {'Package': 'ShooterGame/Content/Maps/Jam/Jam_ArtDefPathCExterior.umap',
               'StreamingClass': 'LevelStreamingAlwaysLoaded'}
        self.assertEqual(classify_level(row, 'Jam')[:3], ('ArtDefPathCExterior', 'art', True))
        row['StreamingClass'] = 'LevelStreamingDynamic'
        self.assertEqual(classify_level(row, 'Jam')[:3], ('ArtDefPathCExterior', 'art', False))

    def included(self, levels, placements):
        return {name: cls for name, cls, include, _ in classify_levels(census(levels, placements), 'Canyon') if include}

    def test_level_without_a_name_rule_is_judged_by_what_it_holds(self):
        levels = [level(''), level('AtkSpawn'), level('Barriers'), level('SidePath'), level('Update', 'LevelStreamingDynamic'),
                  level('LightingTest', DirectionalLightComponent=1)]
        found = self.included(levels, {'AtkSpawn': (9, 1, True), 'Barriers': (0, 20, False), 'SidePath': (1, 0, False),
                                       'Update': (9, 0, True), 'LightingTest': (1, 0, True)})
        # Barriers hold gameplay actors, SidePath has no baked light and Update is not loaded by default.
        self.assertEqual(found, {'': 'persistent', 'AtkSpawn': 'art', 'LightingTest': 'lighting'})

    def test_the_only_standard_lighting_level_is_used_when_none_is_always_loaded(self):
        levels = [level('Art_Mid'), level('Lighting', 'LevelStreamingDynamic', DirectionalLightComponent=1),
                  level('LightingSnowball', 'LevelStreamingDynamic', DirectionalLightComponent=1)]
        placed = {'Art_Mid': (9, 0, True), 'Lighting': (2, 0, True), 'LightingSnowball': (2, 0, True)}
        self.assertEqual(self.included(levels, placed), {'Art_Mid': 'art', 'Lighting': 'lighting'})
        levels[1]['StreamingClass'] = 'LevelStreamingAlwaysLoaded'
        self.assertEqual(self.included(levels, placed), {'Art_Mid': 'art', 'Lighting': 'lighting'})

    def test_scenery_named_barrier_is_kept_and_gameplay_barriers_are_not(self):
        def kept(owner, owner_class, **more):
            return classify_component(dict(Owner=owner, OwnerClass=owner_class, Mesh=MESH, Flags={}, OwnerFlags={}, **more), 'art',
                                      {MESH: dict(Triangles=100, Sections=[dict(MaterialIndex=0)])})[1]
        self.assertTrue(kept('Wall_2_SpawnBarrierB', 'StaticMeshActor'))
        self.assertTrue(kept('Barrier_1_Concrete', 'Actor', InstanceCount=3))
        for owner, owner_class in (('Wall', 'SpawnBarrier_C'), ('Wall', 'RGM_LaneBarrier_C'), ('Wall', 'SoundBarrier_C'),
                                   ('CanyonNavmeshTarget_0', 'StaticMeshActor'), ('BP_BlockingVolume5', 'StaticMeshActor')):
            self.assertFalse(kept(owner, owner_class), (owner, owner_class))

    def test_map_of_which_much_would_be_left_out_is_refused(self):
        levels = [level('Art_Mid'), level('Gameplay')]
        self.assertEqual(self.included(levels, {'Art_Mid': (90, 0, True), 'Gameplay': (10, 0, True)}), {'Art_Mid': 'art'})
        with self.assertRaisesRegex(SystemExit, 'Gameplay'):
            self.included(levels, {'Art_Mid': (80, 0, True), 'Gameplay': (20, 0, True)})
        with self.assertRaisesRegex(SystemExit, 'do not know'):
            self.included([level('Gameplay')], {'Gameplay': (0, 5, False)})


if __name__ == '__main__':
    unittest.main()
