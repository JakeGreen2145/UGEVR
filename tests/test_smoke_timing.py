import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from PIL import Image

from diagnostics.run_smoke import Smoke, desktop_size
from diagnostics.smoke_timing import measure
from diagnostics.verify_simulated_gameplay import stationary_timing


class DesktopTimingTests(unittest.TestCase):
    def test_restoration_must_match_original_fullscreen_state(self):
        with TemporaryDirectory() as temp:
            run = Smoke("Firewatch", Path(temp), Path(), Path(), True, True, True)
            probe = run.root/"desktop-probe"
            probe.mkdir(parents=True)
            (probe/"original").write_text("3840x2160 fullscreen=True")
            (probe/"ready").write_text("1280x720 fullscreen=False")
            run.desktop_mode("resize", "ready")
            self.assertTrue((probe/"resize").exists())
            (probe/"restored").write_text("3840x2160 fullscreen=False")
            with self.assertRaisesRegex(ValueError, "Unexpected desktop mode"):
                run.desktop_mode("restore", "restored")
            self.assertTrue((probe/"restore").exists())

    def test_resize_requires_timed_firewatch_pause_route(self):
        for game, pause, timing in (("OuterWilds", True, True), ("Firewatch", False, True),
                                    ("Firewatch", True, False)):
            with self.subTest(game=game, pause=pause, timing=timing), self.assertRaises(ValueError):
                Smoke(game, Path(), Path(), Path(), pause, timing, resize_for_timing=True)

    def test_observed_window_size_and_reversion(self):
        with TemporaryDirectory() as temp:
            folder = Path(temp)
            for label in ("walk", "pause", "unpause", "timed"):
                Image.new("1", (1280, 720)).save(folder/f"desktop-{label}.png")
            self.assertEqual(desktop_size(folder, True), "1280x720")
            Image.new("1", (3840, 2160)).save(folder/"desktop-timed.png")
            with self.assertRaisesRegex(ValueError, "changed"):
                desktop_size(folder, True)
            for label in ("walk", "pause", "unpause"):
                Image.new("1", (3840, 2160)).save(folder/f"desktop-{label}.png")
            self.assertEqual(desktop_size(folder, False), "3840x2160")
            with self.assertRaisesRegex(ValueError, "1280x720"):
                desktop_size(folder, True)


class SmokeTimingTests(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.folder = Path(temp.name)
        images = self.folder/"UnityVR-evidence"
        images.mkdir()
        (self.folder/"fullBefore.frame").write_text("45")
        self.capture = images/"capture-45.json"
        self.capture.write_text(json.dumps(dict(frame=45, generation=1, vrFrameId=45)))
        self.path = self.folder/"timing-camp.json"
        self.records = []
        for i in range(1, 16):
            timing = dict(m_nFrameIndex=i, m_nNumFramePresents=1, m_nNumDroppedFrames=0,
                          m_nNumMisPresented=0, m_flTotalRenderGpuMs=14, m_flClientFrameIntervalMs=30,
                          m_flPreSubmitGpuMs=10, m_flPostSubmitGpuMs=4, m_flCompositorRenderGpuMs=1)
            self.records.append(dict(valid=True, serial="unityvr-diagnostic-simulated-hmd-001",
                                     focusProcess=42, lastRenderer=42, timingValid=True,
                                     transform=list(range(12)), timing=timing,
                                     timingHistory=[dict(timing, m_nFrameIndex=i-1), timing]))
        self.path.write_text(json.dumps(self.records))
        (self.folder/"eye-timing-camp.txt").write_text(
            "EYE_GPU generation=1 frame=60 leftSceneMs=4 leftUiMs=2 rightSceneMs=5 rightUiMs=2")
        (self.folder/"pair-wall.txt").write_text(
            "PAIR_WALL generation=1 frame=60 unityFrames=0 poseTexturesMs=0.1 poseToTickMs=1 "
            "prepareMs=5 eyesMs=9 restoreMs=6 submitTexturesMs=0.02 ackMs=2")

    def test_tracking_restart_timing_follows_post_restart_pressure(self):
        (self.folder/"tracking-returned.yaml").touch()
        (self.folder/"full.frame").write_text("45")
        (self.folder/"fullBefore.frame").write_text("99")
        result = measure(self.folder, 42, "camp")
        self.assertEqual((result["afterCapture"], result["afterFrame"]), ("full", 45))

    def test_quality_separate_from_speed_and_full_matrix(self):
        result = measure(self.folder, 42, "camp")
        self.assertIsNone(result["scheduling"])
        self.assertTrue(result["valid"])
        self.assertIs(result["sampledP95WithinBudget"], False)
        self.assertEqual(result["totalRenderGpuP95Ms"], 14)
        self.assertEqual(result["totalRenderGpuOverBudget"], 14)
        self.assertEqual(result["tickToSubmitP95Ms"], 20.02)
        self.assertEqual(result["eyesGpuP95Ms"], 13)
        self.assertEqual((result["afterCapture"], result["afterFrame"]), ("fullBefore", 45))
        self.assertEqual(result["clientOverBudget"], 14)
        self.assertEqual(result["eyeOverBudget"], 1)
        self.assertEqual(result["eyesGpuMedianMs"], 13)
        self.assertEqual(result["tickToSubmitMedianMs"], 20.02)
        self.assertEqual(result["tickToSubmitOverBudget"], 1)
        self.assertEqual(result["restoreMedianMs"], 6)
        with self.assertRaisesRegex(ValueError, "Incomplete or unexpected"):
            stationary_timing(self.folder, 42, require_history=True)

    def test_submission_events_use_same_frame_and_keep_zero_cost(self):
        for probe in self.records:
            for frame in probe["timingHistory"]:
                n = frame["m_nFrameIndex"]
                frame.update(m_flSystemTimeInSeconds=n, m_flWaitGetPosesCalledMs=-5,
                             m_flNewPosesReadyMs=-7 if n % 2 else 0, m_flNewFrameReadyMs=8,
                             m_flSubmitFrameMs=0.04 if n == 1 else 0, m_nReprojectionFlags=0)
        self.path.write_text(json.dumps(self.records))
        result = measure(self.folder, 42, "camp")["scheduling"]
        self.assertEqual(result, dict(samples=14, incomplete=0, posesReadyBeforeCall=7,
                                     callToSecondSubmitMedianMs=13, callToSecondSubmitP95Ms=13,
                                     callToSecondSubmitOverBudget=14, afterCallAndReadyP95Ms=13,
                                     afterCallAndReadyOverBudget=7, submitMedianMs=0, submitMaxMs=0.04))

    def test_budget_boundary_and_independent_gpu_history(self):
        for probe in self.records:
            for frame in probe["timingHistory"]:
                frame.update(m_flClientFrameIntervalMs=1000/90, m_flTotalRenderGpuMs=10)
        self.path.write_text(json.dumps(self.records))
        gpu = self.folder/"eye-timing-camp.txt"
        gpu.write_text(gpu.read_text().replace("rightSceneMs=5", "rightSceneMs=2"))
        wall = self.folder/"pair-wall.txt"
        wall.write_text(wall.read_text().replace("prepareMs=5 eyesMs=9 restoreMs=6", "prepareMs=2 eyesMs=6 restoreMs=2"))
        self.assertIs(measure(self.folder, 42, "camp")["sampledP95WithinBudget"], True)
        self.records[3]["timingHistory"][0].update(m_flTotalRenderGpuMs=20, m_nNumDroppedFrames=2,
                                                   m_nNumFramePresents=0)
        self.path.write_text(json.dumps(self.records))
        result = measure(self.folder, 42, "camp")
        self.assertIs(result["sampledP95WithinBudget"], False)
        self.assertAlmostEqual(result["totalRenderGpuP95Ms"], 13.5)
        self.assertEqual((result["historyFrames"], result["framesWithDrops"], result["framesWithoutPresents"]),
                         (14, 1, 1))
        self.assertEqual(result["eyeOverBudget"], 0)
        self.assertEqual(result["totalRenderGpuOverBudget"], 1)

    def test_skipped_gpu_slot_prevents_conclusion(self):
        for name in ("eye-timing-camp.txt", "pair-wall.txt"):
            path = self.folder/name
            row = path.read_text()
            path.write_text(row+"\n"+row.replace("frame=60", "frame=90"))
        result = measure(self.folder, 42, "camp")
        self.assertEqual(result["skippedSlots"], 1)
        self.assertIsNone(result["sampledP95WithinBudget"])

    def test_zero_eye_duration_is_not_a_fast_sample(self):
        path = self.folder/"eye-timing-camp.txt"
        path.write_text("EYE_GPU generation=1 frame=60 leftSceneMs=0 leftUiMs=0 rightSceneMs=0 rightUiMs=0")
        result = measure(self.folder, 42, "camp")
        self.assertIsNone(result["eyesGpuP95Ms"])
        self.assertIsNone(result["sampledP95WithinBudget"])

    def test_firewatch_window_follows_last_checkpoint(self):
        for name in ("timing-camp.json", "eye-timing-camp.txt"):
            (self.folder/name).rename(self.folder/name.replace("camp", "walk"))
        (self.folder/"walk.frame").write_text("45")
        self.assertEqual(measure(self.folder, 42, "walk")["afterCapture"], "walk")
        (self.folder/"unpause.frame").write_text("48")
        final = self.capture.with_name("capture-48.json")
        final.write_text(json.dumps(dict(frame=48, generation=1, vrFrameId=59)))
        result = measure(self.folder, 42, "walk")
        self.assertEqual((result["afterCapture"], result["afterFrame"]), ("unpause", 48))
        final.write_text(json.dumps(dict(frame=48, generation=1, vrFrameId=60)))
        with self.assertRaisesRegex(ValueError, "does not follow"):
            measure(self.folder, 42, "walk")

    def test_persistent_zeros_are_invalid(self):
        self.records[3]["timingHistory"][0]["m_flClientFrameIntervalMs"] = 0
        self.path.write_text(json.dumps(self.records))
        result = measure(self.folder, 42, "camp")
        self.assertFalse(result["valid"])
        self.assertIsNone(result["sampledP95WithinBudget"])
        self.assertEqual(result["zeroIntervals"], [3])
        self.assertEqual(result["clientWithinBudget"], 0)

    def test_wrong_process_or_generation(self):
        with self.assertRaisesRegex(ValueError, "misattributed"):
            measure(self.folder, 99, "camp")
        for generation, frame in ((2, 45), (1, 60)):
            self.capture.write_text(json.dumps(dict(frame=45, generation=generation, vrFrameId=frame)))
            with self.assertRaisesRegex(ValueError, "does not follow"):
                measure(self.folder, 42, "camp")

    def test_missing_pair_sample(self):
        (self.folder/"pair-wall.txt").write_text("")
        with self.assertRaisesRegex(ValueError, "Missing main-thread"):
            measure(self.folder, 42, "camp")
