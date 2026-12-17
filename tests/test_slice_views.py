import unittest

import numpy as np

from diagnostics.measure_slice_views import check_oblique, errors, fixture_rotation


class SliceViewTests(unittest.TestCase):
    def setUp(self):
        def views(z, error):
            matrices = []
            for sign in (-1, 1):
                view = np.diag([1., 1., -1., 1.])
                view[2, 3] = z
                view[0, 3] = -sign * (.03125 if z == 0 else .03125 / 8) + error
                matrices.append(view)
            return matrices

        identity = [0, 0, 0, 1]
        zero = [0, 0, 0]
        self.data = dict(retainGameTilt=True, sliceViewReads=[1, 1], eyeViewReads=[1, 1],
                         unitsPerMeter=2, baseRotation=identity, originRotation=identity,
                         headRotation=identity, basePosition=zero, cameraOffsetMm=zero,
                         originPosition=zero, headPosition=zero, eyeViews=views(0, 0),
                         sliceBefore=views(-16, 2**-16), sliceViews=views(-16, 0))
        self.overlay = dict(depthSlice=True, planeDistance=4)

    def test_measures_both_eyes_in_scaled_units(self):
        np.testing.assert_allclose(list(errors(self.data, self.overlay)), [[2**-17 * 1e6, 0]] * 2)

    def test_oblique_projection_holds_head_plane_across_both_eyes(self):
        for i in (0, 1):
            relative = fixture_rotation(i, True)
            scene = np.eye(4)
            scene[3] = [0, 0, -1, 0]
            projection = scene.copy()
            projection[2] = np.array([relative[2, 0], 0, -relative[2, 2], -.25]) * 120
            check_oblique(projection, scene, relative, .25)
            with self.assertRaisesRegex(ValueError, "clipped|widened"):
                check_oblique(projection, scene, fixture_rotation(1 - i, True), .25)
            projection[2] /= 2
            with self.assertRaisesRegex(ValueError, "widened"):
                check_oblique(projection, scene, relative, .25)

    def test_rejects_duplicate_callback(self):
        self.data["sliceViewReads"][1] = 2
        with self.assertRaisesRegex(ValueError, "one depth-slice"):
            list(errors(self.data, self.overlay))

    def test_rejects_basis_change(self):
        self.data["sliceViews"][0][0, 0] = -1
        with self.assertRaisesRegex(ValueError, "view change"):
            list(errors(self.data, self.overlay))
