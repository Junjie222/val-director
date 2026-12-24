import unittest

from mk_plan import classify_component, classify_level, classify_levels, is_stray_scenery, left_out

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

    def test_wall_named_blocker_is_kept_and_light_blockers_are_not(self):
        wall = 'ShooterGame/Content/Environment/Canyon/Asset/Shell_5_WallBlocker.uasset'
        meshes = {m: dict(Triangles=100, Sections=[dict(MaterialIndex=0)]) for m in (wall, MESH)}

        def kept(owner, mesh=wall, level_cls='art', light='1' * 32):
            return classify_component(dict(Owner=owner, OwnerClass='StaticMeshActor', Mesh=mesh, Flags={}, OwnerFlags={}, MapBuildDataIds=[light]), level_cls, meshes)[1]
        self.assertTrue(kept('Shell_5_WallBlocker_3'))
        self.assertFalse(kept('Shell_5_WallBlocker_3', light='0' * 32))
        self.assertFalse(kept('Shell_5_WallBlocker_3', level_cls='lighting'))
        self.assertFalse(kept('LightBlocker80'))
        self.assertFalse(kept('TruckVisBlocker', mesh=MESH))

    def test_scenery_with_baked_light_in_a_gameplay_level_is_found(self):
        mural, sheet = ('ShooterGame/Content/Environment/Canyon/Asset/Mural.uasset', 'ShooterGame/Content/Environment/Canyon/VFX/Smoke.uasset')
        meshes = {m: dict(Triangles=2, Sections=[dict(MaterialIndex=0)], Slots=[dict(Index=0, Material='ShooterGame/Content/Environment/Canyon/M.uasset')])
                  for m in (mural, sheet, MESH)}

        def found(mesh=mural, owner_class='StaticMeshActor', level_cls='non-art', light='1' * 32, **more):
            return is_stray_scenery(dict(Owner='Mural', OwnerClass=owner_class, Mesh=mesh, Flags={}, OwnerFlags={}, MapBuildDataIds=[light], **more), level_cls, meshes)
        self.assertTrue(found())
        self.assertTrue(found(level_cls='vfx'))
        self.assertFalse(found(mesh=sheet))
        self.assertFalse(found(mesh=MESH))
        self.assertFalse(found(owner_class='TimedDoor_C'))
        self.assertFalse(found(light='0' * 32))
        self.assertFalse(found(level_cls='reference'))
        self.assertFalse(found(Overrides=['ShooterGame/Content/VFX/Glow.uasset']))
        self.assertTrue(found(level_cls='unclassified', owner_class='Actor', InstanceCount=4))
        meshes[mural]['Slots'].append(dict(Index=1, Material='ShooterGame/Content/Environment/Canyon/VFX/Core.uasset'))
        self.assertTrue(found())  # a cable with a lit core
        self.assertFalse(found(Overrides=['ShooterGame/Content/VFX/Glow.uasset']))
        rope = 'ShooterGame/Content/Environment/Asset/Ascender_0_Rope.uasset'
        meshes[rope] = dict(meshes[mural], Slots=[])
        self.assertTrue(found(mesh=rope, light='0' * 32))

    def test_wall_with_a_freely_chosen_name_and_bent_meshes(self):
        wall = 'ShooterGame/Content/Environment/Canyon/Asset/Wall.uasset'
        meshes = {m: dict(Triangles=100, Sections=[dict(MaterialIndex=0)]) for m in (wall, wall.replace('Wall', 'NavMesh_Target'))}

        def cls(mesh=wall, light='1' * 32, **more):
            return classify_component(dict(dict(Owner='Site_TriggerEdge', OwnerClass='StaticMeshActor', Mesh=mesh, Flags={}, OwnerFlags={}, MapBuildDataIds=[light]), **more), 'art', meshes)[0]
        self.assertEqual(cls(), 'art')
        self.assertEqual(cls(light='0' * 32), 'gameplay-actor')
        self.assertEqual(cls(OwnerClass='TriggerVolume'), 'gameplay-actor')
        self.assertEqual(cls(mesh=wall.replace('Wall', 'NavMesh_Target')), 'gameplay-actor')
        self.assertEqual(cls(ComponentType='USplineMeshComponent'), 'bent-mesh')

    def test_what_the_map_is_built_without_is_counted(self):
        effect, water = (f'ShooterGame/Content/Environment/Canyon/VFX/{n}.uasset' for n in ('Card', 'Canal_Water'))
        levels = [level('Art_Mid', DecalComponent=7, ParticleSystemComponent=2), level('VFX', ParticleSystemComponent=3), level('Audio', DecalComponent=9),
                  level('Art_Old', 'LevelStreamingDynamic', DecalComponent=50)]
        data = census(levels, {'Art_Mid': (90, 0, True)})
        for name, mesh, more in (('VFX', effect, dict(InstanceCount=3)), ('VFX', water, {}), ('VFX', water, dict(Flags=dict(bVisible=False))), ('Art_Old', water, {}),
                                 ('Art_Mid', MESH, dict(ComponentType='USplineMeshComponent')), ('Art_Mid', 'Gone.uasset', {}), ('Art_Mid', None, {})):
            data['Components'].append(dict(dict(Level=level(name)['Package'], Owner='X', OwnerClass='StaticMeshActor', Mesh=mesh, Flags={}, OwnerFlags={}, MapBuildDataIds=['1' * 32]), **more))
        data['Meshes'] |= {m: dict(Triangles=2, Sections=[dict(MaterialIndex=0)]) for m in (effect, water)}
        self.assertEqual(left_out(data, 'Canyon'), {'decals': 7, 'glows': 3, 'particles': 5, 'unreadable': 2, 'water': 1})

    def test_level_the_game_puts_elsewhere_is_not_built_at_the_wrong_place(self):
        moved = dict(level('Art_Far'), Streaming=dict(ExplicitLevelTransform=True, TranslationUECm=[0, 0, 500], RotationUEQuat=[0, 0, 0, 1], Scale3D=[1, 1, 1]))
        still = dict(level('Art_Mid'), Streaming=dict(TranslationUECm=[0, 0, 0], RotationUEQuat=[0, 0, 0, 1], Scale3D=[1, 1, 1]))
        self.assertEqual(self.included([still, moved], {'Art_Mid': (90, 0, True), 'Art_Far': (5, 0, True)}), {'Art_Mid': 'art'})

    def test_map_of_which_much_would_be_left_out_is_refused(self):
        levels = [level('Art_Mid'), level('Gameplay')]
        self.assertEqual(self.included(levels, {'Art_Mid': (90, 0, True), 'Gameplay': (10, 0, True)}), {'Art_Mid': 'art'})
        with self.assertRaisesRegex(SystemExit, 'Gameplay'):
            self.included(levels, {'Art_Mid': (80, 0, True), 'Gameplay': (20, 0, True)})
        with self.assertRaisesRegex(SystemExit, 'do not know'):
            self.included([level('Gameplay')], {'Gameplay': (0, 5, False)})


if __name__ == '__main__':
    unittest.main()
