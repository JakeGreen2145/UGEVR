import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from diagnostics.smoke_timing import measure
from diagnostics.verify_simulated_gameplay import stationary_timing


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

    def test_quality_separate_from_speed_and_full_matrix(self):
        result = measure(self.folder, 42, "camp")
        self.assertTrue(result["valid"])
        self.assertEqual((result["afterCapture"], result["afterFrame"]), ("fullBefore", 45))
        self.assertEqual(result["clientOverBudget"], 14)
        self.assertEqual(result["eyeOverBudget"], 1)
        self.assertEqual(result["eyesGpuMedianMs"], 13)
        self.assertEqual(result["tickToSubmitMedianMs"], 20.02)
        self.assertEqual(result["tickToSubmitOverBudget"], 1)
        self.assertEqual(result["restoreMedianMs"], 6)
        with self.assertRaisesRegex(ValueError, "Incomplete or unexpected"):
            stationary_timing(self.folder, 42, require_history=True)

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
