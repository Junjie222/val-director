"""Blended materials: which of the two layers is drawn and in which colour (made-up materials)."""
import json
import tempfile
import unittest
from pathlib import Path

from mk_assemble import Materials, blend_layer, painted_colours, words


class BlendLayers(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.index = dict(json={}, props={}, png={})

    def resolve(self, name, textures, colours, missing=(), painted=None, switches=None):
        stem = f'ShooterGame/Content/Test/{name}'
        path = Path(self.temp.name) / f'{name}.json'
        path.write_text(json.dumps(dict(Textures={k: f'/Game/Test/{v}.{v}' for k, v in textures.items()},
                                        Parameters=dict(Colors={k: dict(zip('RGB', v)) for k, v in colours.items()}, Switches=switches or {}))))
        self.index['json'][stem.lower()] = dict(path=str(path))
        for v in textures.values():
            if v not in missing:
                self.index['png'][f'shootergame/content/test/{v}'.lower()] = dict(path=v)
        row = Materials(self.index, painted and {stem + '.uasset': painted}).resolve(stem + '.uasset')
        return row['texture'] and row['texture']['path'], row['colour']

    TILES = {'PM_Diffuse': 'Sand_M9_LooseLow_DF', 'Diffuse A': 'Tile_M9_Round_DF', 'Diffuse B': 'Blank_M9_White_DF', 'Diffuse B Low': 'Sand_M9_LooseLow_DF'}
    TINTS = {'Layer A Tint': (0.8, 0.7, 0.6), 'Layer B Tint': (0.2, 0.1, 0.05)}

    def test_a_tile_floor_is_not_drawn_as_the_sand_on_it(self):
        self.assertEqual(self.resolve('Tile_M9_RoundB_MI', self.TILES, self.TINTS), ('Tile_M9_Round_DF', [0.8, 0.7, 0.6]))

    def test_sand_keeps_its_picture_and_gets_its_colour(self):
        self.assertEqual(self.resolve('Sand_M9_Loose_MI', self.TILES, self.TINTS), ('Sand_M9_LooseLow_DF', [0.2, 0.1, 0.05]))

    def test_without_the_other_picture_the_stand_in_stays_with_its_own_colour(self):
        self.assertEqual(self.resolve('Tile_M9_RoundB_MI', self.TILES, self.TINTS, missing=('Tile_M9_Round_DF',)), ('Sand_M9_LooseLow_DF', [0.2, 0.1, 0.05]))

    def test_one_picture_in_both_layers_takes_the_first_colour(self):
        both = {'PM_Diffuse': 'Wood_DF', 'Diffuse A': 'Wood_DF', 'Diffuse B': 'Wood_DF'}
        self.assertEqual(self.resolve('Wood_MI', both, self.TINTS), ('Wood_DF', [0.8, 0.7, 0.6]))
        self.assertEqual(self.resolve('Wood_MI', both, {'Layer B Tint': (0.2, 0.1, 0.05)}), ('Wood_DF', [1, 1, 1]))

    def test_a_colour_for_the_whole_material_comes_first_and_stays_in_range(self):
        one = {'PM_Diffuse': 'Wood_DF', 'Diffuse A': 'Wood_DF'}
        self.assertEqual(self.resolve('Wood_MI', one, {'DiffuseColor': (0.5, 0.5, 0.5), **self.TINTS})[1], [0.5, 0.5, 0.5])
        self.assertEqual(self.resolve('Wood_MI', one, {'Layer A Tint': (2, 1.6, 0.4)})[1], [1, 1, 0.4])

    def test_a_material_without_layers_does_not_take_a_layer_colour(self):
        self.assertEqual(self.resolve('Wood_MI', {'Diffuse': 'Wood_DF'}, self.TINTS), ('Wood_DF', [1, 1, 1]))
        self.assertEqual(blend_layer('Wood_MI', {}, None), (None, None))

    def test_the_painted_share_decides_before_the_name(self):
        self.assertEqual(self.resolve('Tile_M9_RoundB_MI', self.TILES, self.TINTS, painted=[1, 1, 1, 0.9])[0], 'Sand_M9_LooseLow_DF')
        self.assertEqual(self.resolve('Sand_M9_Loose_MI', self.TILES, self.TINTS, painted=[1, 1, 1, 0.3])[0], 'Tile_M9_Round_DF')
        self.assertEqual(self.resolve('Sand_M9_Loose_MI', self.TILES, self.TINTS, painted=[1, 1, 1, 0.9], switches={'Reverse Layer Blend': True})[0], 'Tile_M9_Round_DF')

    def test_an_even_share_leaves_it_to_the_name(self):
        for name, picture in (('Tile_M9_RoundB_MI', 'Tile_M9_Round_DF'), ('Sand_M9_Loose_MI', 'Sand_M9_LooseLow_DF')):
            self.assertEqual(self.resolve(name, self.TILES, self.TINTS, painted=[1, 1, 1, 0.61])[0], picture)

    def test_painted_leaves_are_green(self):
        leaves = {'Diffuse': 'Leaf_DF'}
        self.assertEqual(self.resolve('Leaf_MI', leaves, {}, painted=[0.2, 0.4, 0.1, 1], switches={'Use Vertex Color': True}), ('Leaf_DF', [0.2, 0.4, 0.1]))
        self.assertEqual(self.resolve('Leaf_MI', leaves, {'DiffuseColor': (0.5, 0.5, 0.5)}, painted=[0.2, 0.4, 0.1, 1], switches={'Use Vertex Color': True})[1], [0.1, 0.2, 0.05])
        self.assertEqual(self.resolve('Leaf_MI', leaves, {}, painted=[0.2, 0.4, 0.1, 1])[1], [1, 1, 1])

    def test_the_mean_covers_every_placement_by_its_vertices(self):
        meshes = dict(one=dict(Sections=[dict(MaterialIndex=0, MinVertexIndex=0, MaxVertexIndex=9), dict(MaterialIndex=1, MinVertexIndex=10, MaxVertexIndex=19)]),
                      two=dict(Sections=[dict(MaterialIndex=0, MinVertexIndex=0, MaxVertexIndex=29)], VertexColours=[[0, 1, 0, 1]]),
                      bare=dict(Sections=[dict(MaterialIndex=0, MinVertexIndex=0, MaxVertexIndex=9)]))
        variants = dict(a=dict(mesh='one', materials=['leaf', 'wood']), b=dict(mesh='two', materials=['leaf']), c=dict(mesh='bare', materials=['stone']))
        rows = [dict(variant_id='a', painted=[[1, 0, 0, 0], None]), dict(variant_id='b'), dict(variant_id='c')]
        self.assertEqual(painted_colours(rows, variants, meshes), {'leaf': [0.25, 0.75, 0, 0.75]})
        self.assertEqual(painted_colours([dict(variant_id='b'), dict(variant_id='c')], variants, dict(meshes, two=dict(meshes['two'], VertexColours=None))), {})

    def test_words(self):
        self.assertEqual(words('Tile_M6_RoundDamagedTilesA_MI'), {'tile', 'round', 'damaged'})

    def test_parent_chain_properties_are_cached_across_materials(self):
        from unittest import mock
        import mk_assemble
        root = Path(self.temp.name)
        master = root / 'M_Master.properties.json'
        master.write_text(json.dumps(dict(Type='Material', Name='M_Master', Properties=dict(BlendMode='BLEND_Masked', MaterialDomain='MD_Surface', ShadingModel='MSM_DefaultLit', TwoSided=True, OpacityMaskClipValue=0.4))))
        self.index['props']['shootergame/content/test/m_master'] = dict(path=str(master))
        for i in range(4):
            mi_prop = root / f'MI_{i}.properties.json'
            mi_prop.write_text(json.dumps(dict(Type='MaterialInstanceConstant', Name=f'MI_{i}', Properties=dict(Parent=dict(ObjectPath='/Game/Test/M_Master.M_Master')))))
            mi_json = root / f'MI_{i}.json'
            mi_json.write_text(json.dumps(dict(Textures={}, Parameters=dict(Colors={}, Scalars={}, Switches={}))))
            stem = f'shootergame/content/test/mi_{i}'
            self.index['props'][stem] = dict(path=str(mi_prop))
            self.index['json'][stem] = dict(path=str(mi_json))
        reads = []
        real_read = mk_assemble.read_json
        def spy(path):
            reads.append(str(path))
            return real_read(path)
        with mock.patch.object(mk_assemble, 'read_json', spy):
            mats = Materials(self.index)
            rows = [mats.resolve(f'ShooterGame/Content/Test/MI_{i}.uasset') for i in range(4)]
        self.assertTrue(all(r['blend'] == 'BLEND_Masked' and r['clip'] == 0.4 and r['chain_complete'] for r in rows))
        self.assertEqual(reads.count(str(master)), 1)


if __name__ == '__main__':
    unittest.main()
