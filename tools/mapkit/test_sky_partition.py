import unittest
from mk_assemble import material_names, sky_products, sky_size


class SkyProductsTests(unittest.TestCase):
    def test_unique_native_names_stay_unchanged(self):
        self.assertEqual(material_names({'/A': {'name': 'Stone'}, '/B': {'name': 'Metal'}}), {'/A': 'Stone', '/B': 'Metal'})

    def test_native_packages_with_same_name_keep_distinct_bindable_names(self):
        rows = {'/MapA/Metal': {'name': 'Metal'}, '/MapB/Metal': {'name': 'Metal'}}
        names = material_names(rows)
        self.assertEqual(len(set(names.values())), 2)
        self.assertTrue(all(name.startswith('Metal__') for name in names.values()))
        self.assertEqual(names, material_names(dict(reversed(list(rows.items())))))

    def test_case_insensitive_consumers_cannot_merge_materials(self):
        names = material_names({'/A': {'name': 'Metal'}, '/B': {'name': 'metal'}})
        self.assertEqual(len({name.casefold() for name in names.values()}), 2)

    def test_one_or_no_sky_placement_needs_no_choice(self):
        self.assertEqual(sky_products([], None), [])
        self.assertEqual(sky_products([{'owner': 'Dome'}], None), [('sky', [{'owner': 'Dome'}])])

    def test_the_largest_placement_in_the_map_is_the_dome(self):
        def placed(owner, mesh, scale):
            return {'owner': owner, 'mesh': mesh, 'basis': [[5, 5, 5], [5 + 100 * scale, 5, 5], [5, 5 + 100 * scale, 5], [5, 5, 5 + 100 * scale]]}
        meshes = {'sun': {'BoundsExtentUECm': [8, 8, 8]}, 'dome': {'BoundsExtentUECm': [4000, 4000, 3000]}, 'plain': {}}
        sun, dome, unknown = placed('Sun', 'sun', 150), placed('Dome', 'dome', 2), placed('Unknown', 'plain', 9)
        self.assertAlmostEqual(sky_size(sun, meshes), 150 * 8 * 3 ** 0.5)
        self.assertEqual(sky_products([sun, unknown, dome], None, meshes), [('sky', [dome]), ('sky-part-001', [sun]), ('sky-part-002', [unknown])])

    def test_explicit_dome_retains_every_other_placement_in_order(self):
        sun, dome, extra = ({'owner': 'Sun'}, {'owner': 'Dome'}, {'owner': 'Moon'})
        self.assertEqual(sky_products([sun, dome, extra], 'Dome'),
                         [('sky', [dome]), ('sky-part-001', [sun]), ('sky-part-002', [extra])])

    def test_unknown_or_ambiguous_owner_refuses(self):
        for rows in ([{'owner': 'Sun'}], [{'owner': 'Dome'}, {'owner': 'Dome'}]):
            with self.assertRaisesRegex(ValueError, 'exactly one'):
                sky_products(rows, 'Dome')

    def test_excess_parts_refuse_instead_of_dropping(self):
        with self.assertRaisesRegex(ValueError, '16 additional'):
            sky_products([{'owner': str(i)} for i in range(18)], '0')


if __name__ == '__main__':
    unittest.main()
