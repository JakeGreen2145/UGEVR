import unittest

import numpy as np

from diagnostics.measure_simulated_eyes import axis_comparison, check_hierarchy, missed_coordinates, translation_floor


class TranslationLimitTests(unittest.TestCase):
    def test_isolated_axis_readback_rounds_to_engine_precision(self):
        record = dict(beforeAxis=[-2.60810852, -.799484253, .624954224])
        expected = np.array([-2.6080877710504042, -.7994848098409622, .6249588353877515])
        prior = np.array(record["beforeAxis"], dtype=np.float32).astype(float)
        unchanged = axis_comparison(record, prior, expected, 1)
        self.assertFalse(unchanged["changed"] or unchanged["passed_before"])
        moved = axis_comparison(record, prior + [2**-16, 0, 0], expected, 1)
        self.assertTrue(moved["changed"] and moved["passed_after"])
        self.assertLess(moved["after"], moved["before"])
        with self.assertRaisesRegex(ValueError, "Invalid isolated"):
            axis_comparison(dict(beforeAxis=[0, np.nan, 0]), prior, expected, 1)

    def test_final_retry_requires_progress_after_axis_probe(self):
        expected = np.zeros(3)
        record = dict(beforeFinish=[21e-6, 0, 0])
        def result(x):
            return axis_comparison(record, np.array([x, 0, 0]), expected, 0, "beforeFinish")
        self.assertTrue(result(6e-6)["passed_after"])
        self.assertFalse(result(float(np.float32(21e-6)))["changed"])
        with self.assertRaisesRegex(ValueError, "Invalid final"):
            result(24e-6)
        record["beforeAxis"] = [21e-6, 0, 0]
        with self.assertRaisesRegex(ValueError, "Invalid final"):
            result(6e-6)
        record["beforeAxis"] = [21e-6, 15e-6, 0]
        axis = axis_comparison(record, np.array([6e-6, 0, 0]), expected, 0)
        self.assertEqual(axis["after"], result(6e-6)["before"])
        self.assertFalse(axis["passed_after"])
        self.assertTrue(result(6e-6)["passed_after"])
        with self.assertRaisesRegex(ValueError, "Invalid final"):
            result(23e-6)

    def test_bracket_both_signs_and_zero(self):
        for sign in (-1, 1):
            # Around 1202 the spacing is 2^-13, so these round to zero.
            shift = np.float32(sign * 1202)
            for target in (0, 2**-15, -2**-15):
                self.assertEqual(translation_floor(target, [shift]), abs(target))
            self.assertEqual(translation_floor(2**-13, [shift]), 0)
            self.assertEqual(translation_floor(sign * 2**-15, [shift, np.float32(sign * 2**-15)]), 0)

    def test_reachable_miss_is_separate_from_hierarchy_limit(self):
        target = np.array([2**-15, 0., 0.])
        readback = np.zeros(3)
        bound = dict(minimum_error_xyz=target.tolist(), outside_tolerance=["x"])
        left, = missed_coordinates(readback, target, bound, 0)
        self.assertTrue(left["unreachable"] and left["nearest"])
        right, = missed_coordinates(readback, target, None, 1)
        self.assertFalse(right["unreachable"])
        self.assertIsNone(right["nearest"])
        self.assertNotEqual(left["eye"], right["eye"])
        worse, = missed_coordinates(np.array([2**-13, 0., 0.]), target, bound, 1)
        self.assertTrue(worse["unreachable"])
        self.assertFalse(worse["nearest"])

    def test_unreachable_component_does_not_pass(self):
        unit = [0, 0, 0, 0, 0, 0, 1, 1, 1, 1]
        record = dict(complete=True, atTranslationLimit=True, localTrs=[unit, unit, [1202] + unit[1:]])
        expected = np.array([2**-15, 0, 0])
        result = check_hierarchy(record, np.zeros(3), expected)
        self.assertEqual(result["outside_tolerance"], ["x"])
        with self.assertRaisesRegex(ValueError, "Skipped reachable"):
            check_hierarchy(record, np.array([2**-13, 0, 0]), expected)
        record["localTrs"][2][3] = 1e-7
        with self.assertRaisesRegex(ValueError, "Unverified"):
            check_hierarchy(record, np.zeros(3), expected)
        record["atTranslationLimit"] = False
        self.assertIsNone(check_hierarchy(record, np.zeros(3), expected))
