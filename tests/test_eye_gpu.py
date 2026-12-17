import unittest

from diagnostics.measure_eye_gpu import summarize


class EyeGpuTests(unittest.TestCase):
    first = "EYE_GPU generation=1 frame=15 leftSceneMs=3 leftUiMs=1 rightSceneMs=4 rightUiMs=2"

    def test_paired_intervals_and_skips(self):
        second = self.first.replace("frame=15", "frame=45").replace("leftUiMs=1", "leftUiMs=5")
        result = summarize([self.first, second])
        self.assertEqual(result["skipped_slots"], 1)
        self.assertEqual(result["scene_median_ms"], 7)
        self.assertEqual(result["ui_median_ms"], 5)
        self.assertEqual(result["combined_median_ms"], 12)
        self.assertEqual(result["over_90hz_budget"], 1)

    def test_reject_bad_or_mixed_windows(self):
        second = self.first.replace("frame=15", "frame=30")
        for bad in [[], [self.first, self.first], [second, self.first], [self.first, second.replace("generation=1", "generation=2")],
                    [second[:-1]], [second.replace("Ms=2", "Ms=nan")], [second.replace("Ms=2", "Ms=-1")]]:
            with self.assertRaises(ValueError):
                summarize(bad)
