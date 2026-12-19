import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from diagnostics import smoke_scenarios as smoke


class SmokeAntiAliasingChecks(unittest.TestCase):
    def setUp(self):
        temporary = TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.folder = Path(temporary.name)
        images = self.folder / "UnityVR-evidence"
        images.mkdir()
        (self.folder / "receipt.yaml").write_text("process_id: 123")
        self.captures = []
        for frame, label in enumerate(("expedition", "walk", "roast", "partialBefore", "fullBefore"), 8):
            (self.folder / f"{label}.frame").write_text(str(frame))
            self.captures.append(images / f"capture-{frame}.json")
            self.captures[-1].write_text("{}")
            overlay = dict(unexpectedGeometryChanges=0, protectedInactiveCanvasCount=1, rectCount=frame)
            (images / f"capture-diagnostics-{frame}.json").write_text(json.dumps({"overlayCapture": overlay}))
        # Isolate the AA contract from bitmap, handoff and transform checks.
        for name, value in (
            ("completed_captures", self.captures[::-1]), ("probe_eyes", []),
            ("compare", {"eyes": {"left": {"changed_pixels": 1}, "right": {"changed_pixels": 2}}}),
            ("check_canvas_contexts", 1), ("check_placement", (.01, .02, .03)),
        ):
            mock = patch.object(smoke, name, return_value=value)
            mock.start()
            self.addCleanup(mock.stop)

    def record(self, index, value):
        self.captures[index].write_text(json.dumps({"antiAliasing": value}))

    def test_smoke_refuses_orphaned_capture_correlation(self):
        self.captures[2].write_text(json.dumps({"correlation": {"version": 1}}))
        with self.assertRaisesRegex(ValueError, "Missing capture timeline identity"):
            smoke.verify_submissions(self.folder, "OuterWilds")

    def test_observation_is_opt_in_and_outer_wilds_only(self):
        self.assertEqual(smoke.verify_submissions(self.folder, "OuterWilds"), dict(
            submittedPairs=5, raycasterHandoffs=5, rectRange=[8, 12],
            maxEyeAxisErrorMm=.01, maxViewAxisErrorMm=.02, maxSliceResidualUm=.03))
        with self.assertRaisesRegex(ValueError, "OuterWilds"):
            smoke.verify_submissions(self.folder, "Firewatch", observe_aa=True)
        with self.assertRaisesRegex(ValueError, "antiAliasing at 8"):
            smoke.verify_submissions(self.folder, "OuterWilds", observe_aa=True)

    def test_keeps_order_and_reports_cumulative_count_after_method_switch(self):
        methods = ["none", "fxaa", "taa", "taa", "smaa"]
        for i, (method, count) in enumerate(zip(methods, (0, 0, 9, 17, 17))):
            self.record(i, dict(method=method, isolated=method == "taa", historyPairs=count))
        result = smoke.verify_submissions(self.folder, "OuterWilds", observe_aa=True)
        self.assertEqual(result["aaMethods"], methods)
        self.assertEqual(result["taaCheckpoints"], 2)
        self.assertEqual(result["taaHistoryPairs"], 17)
        self.captures[-1].write_text("{}")
        with self.assertRaisesRegex(ValueError, "antiAliasing at 12"):
            smoke.verify_submissions(self.folder, "OuterWilds", observe_aa=True)

    def test_rejects_incomplete_mistyped_or_contradictory_records(self):
        none = dict(method="none", isolated=False, historyPairs=0)
        for i in range(5):
            self.record(i, none)
        for value in (None, [], {}, dict(none, extra=True), dict(method="none", isolated=False),
                      dict(none, method="msaa"), dict(none, method=[]), dict(none, isolated=0),
                      dict(none, isolated=True), dict(none, historyPairs=-1), dict(none, historyPairs=1.0),
                      dict(none, historyPairs="1"), dict(none, historyPairs=True),
                      dict(method="taa", isolated=False, historyPairs=1),
                      dict(method="taa", isolated=1, historyPairs=1),
                      dict(method="taa", isolated=True, historyPairs=0)):
            self.record(0, value)
            with self.subTest(value=value), self.assertRaisesRegex(ValueError, "antiAliasing.* at 8"):
                smoke.verify_submissions(self.folder, "OuterWilds", observe_aa=True)

    def test_active_taa_requires_a_new_commit_per_checkpoint(self):
        for i in range(5):
            self.record(i, dict(method="taa", isolated=True, historyPairs=3))
        with self.assertRaisesRegex(ValueError, "history count at 9"):
            smoke.verify_submissions(self.folder, "OuterWilds", observe_aa=True)

    def test_regression_fails_even_outside_taa(self):
        for i in range(5):
            self.record(i, dict(method="fxaa", isolated=False, historyPairs=0))
        self.record(1, dict(method="taa", isolated=True, historyPairs=3))
        with self.assertRaisesRegex(ValueError, "history count at 10"):
            smoke.verify_submissions(self.folder, "OuterWilds", observe_aa=True)
