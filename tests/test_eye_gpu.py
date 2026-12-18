import unittest

from diagnostics.measure_eye_gpu import summarize


class EyeGpuTests(unittest.TestCase):
    first = "EYE_GPU generation=1 frame=15 leftSceneMs=3 leftUiMs=1 rightSceneMs=4 rightUiMs=2"
    wall = ("[Info] PAIR_WALL generation=1 frame=15 unityFrames=0 poseTexturesMs=1 poseToTickMs=2 "
            "prepareMs=3 eyesMs=4 restoreMs=5 submitTexturesMs=6 ackMs=7")

    def test_log_join_uses_frame_and_generation(self):
        other = self.wall.replace("generation=1", "generation=3")
        later = self.wall.replace("frame=15", "frame=45").replace("unityFrames=0", "unityFrames=1")
        rows = [self.first, self.first.replace("frame=15", "frame=45")]
        result = summarize(rows, [self.wall, other, later])["main_thread"]
        self.assertEqual(result["same_unity_frame"], 1)
        self.assertEqual(result["max_unity_frame_gap"], 1)
        self.assertEqual(result["median_ms"]["restoreMs"], 5)
        self.assertEqual(result["median_request_to_ack_ms"], 28)
        for bad in [[other], [later], [self.wall]*2, [self.wall[:-1]], [self.wall.replace("Ms=4", "Ms=inf")]]:
            with self.assertRaises(ValueError):
                summarize([self.first], bad)

    def test_tick_to_submit_sums_each_frame_before_taking_median(self):
        eyes, log = [], []
        for frame, prep, render in [(15, 1, 8), (30, 8, 1), (45, 1, 1)]:
            eyes.append(self.first.replace("frame=15", f"frame={frame}"))
            log.append(self.wall.replace("frame=15", f"frame={frame}")
                       .replace("prepareMs=3 eyesMs=4 restoreMs=5 submitTexturesMs=6",
                                f"prepareMs={prep} eyesMs={render} restoreMs=1 submitTexturesMs=2"))
        result = summarize(eyes, log)["main_thread"]
        self.assertEqual(result["median_tick_to_submit_ms"], 12)
        self.assertEqual(result["tick_to_submit_p95_ms"], 12)
        self.assertEqual(result["tick_to_submit_over_90hz_budget"], 2)

    def test_paired_intervals_and_skips(self):
        second = self.first.replace("frame=15", "frame=45").replace("leftUiMs=1", "leftUiMs=5")
        result = summarize([self.first, second])
        self.assertEqual(result["skipped_slots"], 1)
        self.assertEqual(result["scene_median_ms"], 7)
        self.assertEqual(result["ui_median_ms"], 5)
        self.assertEqual(result["combined_median_ms"], 12)
        self.assertAlmostEqual(result["combined_p95_ms"], 13.8)
        self.assertEqual(result["over_90hz_budget"], 1)

    def test_optional_overlay_intervals_are_nested_and_never_double_counted(self):
        suffix = (" inventoryMs=2 panelMs=1 sceneWallMs=3 uiWallMs=0.5"
                  " rectRestoreMs=1 rectVerifyMs=2")
        row = self.wall + suffix
        result = summarize([self.first], [row])["main_thread"]
        self.assertEqual(result["median_request_to_ack_ms"], 28)
        self.assertEqual(result["median_tick_to_submit_ms"], 18)
        self.assertEqual(result["overlay_median_ms"]["rectVerifyMs"], 2)
        self.assertNotIn("restoreOtherMs", result["overlay_median_ms"])
        timed = row + " panelRebuildMs=0.75 restoreRebuildMs=1 desktopRebuildMs=0.5"
        result = summarize([self.first], [timed])["main_thread"]
        self.assertEqual(result["median_tick_to_submit_ms"], 18)
        self.assertEqual(result["overlay_median_ms"]["restoreOtherMs"], 0.5)
        self.assertEqual(result["overlay_median_ms"]["panelRebuildMs"], 0.75)
        for bad in [timed.rsplit(" ", 1)[0], timed.replace("RebuildMs=0.75", "RebuildMs=1.1"),
                    timed.replace("desktopRebuildMs=0.5", "desktopRebuildMs=1.1"),
                    timed.replace("restoreRebuildMs=1", "restoreRebuildMs=nan")]:
            with self.assertRaises(ValueError):
                summarize([self.first], [bad])
        with self.assertRaisesRegex(ValueError, "Mixed"):
            summarize([self.first, self.first.replace("frame=15", "frame=30")],
                      [timed, row.replace("frame=15", "frame=30")])
        self.assertNotIn("overlay_median_ms", summarize([self.first], [self.wall])["main_thread"])
        for bad in [row.rsplit(" ", 1)[0], row.replace("panelMs=1", "panelMs=2"),
                    row.replace("uiWallMs=0.5", "uiWallMs=nan"), row.replace("rectVerifyMs=2", "rectVerifyMs=5")]:
            with self.assertRaises(ValueError):
                summarize([self.first], [bad])
        with self.assertRaisesRegex(ValueError, "Mixed"):
            summarize([self.first, self.first.replace("frame=15", "frame=30")],
                      [row, self.wall.replace("frame=15", "frame=30")])

    def test_reject_bad_or_mixed_windows(self):
        second = self.first.replace("frame=15", "frame=30")
        for bad in [[], [self.first, self.first], [second, self.first], [self.first, second.replace("generation=1", "generation=2")],
                    [second[:-1]], [second.replace("Ms=2", "Ms=nan")], [second.replace("Ms=2", "Ms=-1")]]:
            with self.assertRaises(ValueError):
                summarize(bad)

    def test_extended_span_preserves_legacy_intervals_and_pairs_gaps_before_percentiles(self):
        suffix = " beforeEyesMs=3 betweenEyesMs=2 afterEyesMs=1"
        first = self.first + suffix
        second = first.replace("frame=15", "frame=30").replace("beforeEyesMs=3", "beforeEyesMs=1")
        third = second.replace("frame=30", "frame=45").replace("afterEyesMs=1", "afterEyesMs=5")
        report = summarize([first, second, third])
        self.assertEqual(report["combined_median_ms"], 10)
        self.assertEqual(report["over_90hz_budget"], 0)
        self.assertEqual(report["gpu_span"], dict(beforeEyesMedianMs=1, betweenEyesMedianMs=2,
                         afterEyesMedianMs=1, medianMs=16, p95Ms=17.8, overBudget=3))
        self.assertNotIn("gpu_span", summarize([self.first]))
        for bad in [[self.first, second], [first.rsplit(" ", 1)[0]], [first+" extra=0"],
                    [first.replace("beforeEyesMs=3", "beforeEyesMs=-1")],
                    [first.replace("afterEyesMs=1", "afterEyesMs=nan")]]:
            with self.assertRaises(ValueError):
                summarize(bad)
