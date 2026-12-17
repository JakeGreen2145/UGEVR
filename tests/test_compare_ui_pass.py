import unittest

import numpy as np

from diagnostics.compare_ui_pass import check_panel


class PanelCopyTests(unittest.TestCase):
    def setUp(self):
        self.scene = np.full((10, 8, 3), 42, dtype=np.uint8)
        self.scratch = self.scene.copy()
        self.scratch[0:2, 2:7] = 0
        self.scratch[9, 2:7] = 0
        self.scratch[6:9, 2:7] = 215
        self.final = self.scene.copy()
        self.final[6:9, 2:7] = 215
        self.rect = [2, 1, 5, 3]

    def check(self):
        return check_panel(self.scene, self.scratch, self.final, self.rect)

    def test_bottom_left_origin_and_bands(self):
        result = self.check()
        self.assertEqual(result["panel_xywh_top_left"], [2, 6, 5, 3])
        self.assertEqual(result["solid_black_bands_xywh_top_left"], [[2, 0, 5, 2], [2, 9, 5, 1]])
        self.assertEqual(result["excluded_black_above"], 10)
        self.assertEqual(result["excluded_black_below"], 5)

    def test_broken_band(self):
        self.scratch[1, 2, 1] = 1
        self.assertEqual(self.check()["solid_black_bands_xywh_top_left"], [[2, 0, 5, 1], [2, 9, 5, 1]])

    def test_off_panel_leak(self):
        self.final[9, 3, 0] = 0
        with self.assertRaisesRegex(ValueError, "outside"):
            self.check()

    def test_missing_panel_pixel(self):
        self.final[8, 6, 2] = 42
        with self.assertRaisesRegex(ValueError, "differs"):
            self.check()

    def test_oblique_whole_pixel_coverage(self):
        self.rect = dict(corners=[[1, 1, 1], [1, 4, 1], [7, 7, 1], [7, 1, 1]], runs=3)
        self.scratch[:] = 220
        self.final[:] = 42
        self.final[6:9, 1:3] = 220
        self.final[5:9, 3:5] = 220
        self.final[4:9, 5:7] = 220
        self.assertEqual(self.check()["panel_pixels"], 24)
        self.final[5, 2] = 220
        with self.assertRaisesRegex(ValueError, "outside"):
            self.check()
        self.final[5, 2] = 42
        self.final[4, 5] = 42
        with self.assertRaisesRegex(ValueError, "differs"):
            self.check()
        self.rect["runs"] = 1
        with self.assertRaisesRegex(ValueError, "count"):
            self.check()

    def test_bad_rectangles(self):
        for rect in (None, [], [True, 1, 5, 3], [2, -1, 5, 3], [2, 1, 7, 3], [2, 1, 5, 0]):
            self.rect = rect
            with self.subTest(rect=rect), self.assertRaises(ValueError):
                self.check()
