import unittest

from mk_assemble import placement_matrix


def rounded_native_placement():
    # Synthetic FTransform. The float32 basis comes from CUE4Parse TransformPosition
    # on the origin and three 100 cm axis points, serialized as shortest decimal strings.
    return dict(rotation=[0, 0, .6, .8], translation=[700000.1, -850000.06, 300000.03],
                scale=[1.234, 2.345, .987],
                basis=[[700000.1, -850000.06, 300000.03], [700034.7, -849881.6, 300000.03],
                       [699775, -849934.4, 300000.03], [700000.1, -850000.06, 300098.72]])


class NativeBasisTests(unittest.TestCase):
    def test_far_placement_accepts_exact_native_basis(self):
        matrix, error = placement_matrix(rounded_native_placement())
        self.assertEqual(error, 0.0)
        self.assertEqual([row[3] for row in matrix[:3]], [700000.125, -850000.0625, 300000.03125])

    def test_float32_difference_does_not_bypass_basis_check(self):
        placement = rounded_native_placement()
        placement['basis'][1][0] += .0625
        _, error = placement_matrix(placement)
        self.assertGreater(error, .02)

    def test_existing_nearby_placement_retains_decimal_transform(self):
        placement = dict(rotation=[0, 0, 0, 1], translation=[123.12345, 0, 0], scale=[1, 1, 1],
                         basis=[[123.12345, 0, 0], [223.12345, 0, 0], [123.12345, 100, 0], [123.12345, 0, 100]])
        matrix, error = placement_matrix(placement)
        self.assertEqual(error, 0.0)
        self.assertEqual(matrix[0][3], 123.12345)


if __name__ == '__main__':
    unittest.main()
