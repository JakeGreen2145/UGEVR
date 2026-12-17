import unittest

import numpy as np

from diagnostics.verify_firewatch_panel import dimming, match_dimming, panel_sample


class PanelTests(unittest.TestCase):
    def test_sample_preserves_top_left_orientation(self):
        rgb = np.arange(180*320*3).reshape(180, 320, 3)
        corners = [[0, 0, 1], [0, 180, 1], [320, 180, 1], [320, 0, 1]]
        np.testing.assert_array_equal(panel_sample(rgb, corners), rgb[:, 48:272])
        corners[1][0] = -200
        corners[0][0] = -200
        with self.assertRaisesRegex(ValueError, "outside"):
            panel_sample(rgb, corners)

    def test_canted_depth_moves_center(self):
        # At the midpoint, project (0 + 320*2)/(1 + 2), not (0 + 320)/2.
        rgb = np.indices((180, 320))[1][:, :, None]
        corners = [[0, 0, 1], [0, 180, 1], [320, 135, 2], [320, 45, 2]]
        sampled = panel_sample(rgb, corners)
        self.assertEqual(sampled[90, 112, 0], 213)

    def test_all_channels_must_darken(self):
        scene = np.full((20, 5, 3), 100)
        panel = scene - 1
        panel[0, :, 1] = 100
        self.assertEqual(dimming(scene, panel), [.5] + [1.]*9)

    def test_both_window_states_and_both_eyes_required(self):
        eyes = [[.98]*10, [.97]*10]
        windows = [[.96]*10, [.99]*10]
        self.assertEqual(match_dimming(eyes, windows), .02)
        windows[1][0] = .91
        with self.assertRaisesRegex(ValueError, "differs"):
            match_dimming(eyes, windows)
        eyes[1][0] = 0
        with self.assertRaisesRegex(ValueError, "full-height"):
            match_dimming(eyes, windows)
