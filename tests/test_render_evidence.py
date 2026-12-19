"""Exercise the approved ZIP with no raw evidence available to its reader."""
from hashlib import sha256
import shutil
import subprocess
import sys
import unittest
import zipfile

from PIL import Image
import yaml

from tests import test_retained_support


class RenderEvidence(unittest.TestCase):
    def setUp(self):
        self.session = test_retained_support.RetainedSupport()
        self.addCleanup(self.session.doCleanups)
        self.session.setUp()
        self.images = self.session.folder / "UnityVR-evidence"
        self.timing = dict(valid=True, sampledP95WithinBudget=True, budgetMs=11.1,
                           eyeSamples=5, historyFrames=8, skippedSlots=0, clientP95Ms=10,
                           eyesGpuP95Ms=9, totalRenderGpuP95Ms=10.5, tickToSubmitP95Ms=7)
        self.session.report["worker"]["metrics"] = dict(timing=self.timing)
        # Independent asymmetric frusta, different signs in X, positive Y offset.
        self.details = dict(diagnosticVersion=1, gameFrame=12, selectedCamera="PRIVATE_NAME",
                            projectionRaw=[dict(eye=i, left=-1.5+i, right=.5+i, top=-.75, bottom=1.25,
                                beforeRenderCallback=[[1, 0, -.5+i, 0], [0, 1, .25, 0],
                                                      [0, 0, -1.01, -.2], [0, 0, -1, 0]]) for i in (0, 1)])
        for i, side in enumerate(("left", "right")):
            image = Image.new("RGB", (4, 3))
            image.putpixel((i, 0), (20, 30, 40))
            image.save(self.images / f"eye-{i}-9.png")
            image.transpose(Image.Transpose.FLIP_TOP_BOTTOM).save(self.mirror(side))

    def mirror(self, side):
        return self.images / f"compositor-{side}-9.bmp-submitted.bmp"

    def preview(self):
        self.session.write("../report.json", self.session.report)
        self.session.write("UnityVR-evidence/capture-diagnostics-9.json", self.details)
        return yaml.safe_load(self.session.cli("--select", "render-evidence"))

    def observe(self):
        return self.preview()["contents"]["render-evidence.yaml"]

    def test_zip_alone_preserves_three_independent_measurements(self):
        self.timing.update(eyesGpuP95Ms=13.25, sampledP95WithinBudget=False)
        self.details["projectionRaw"][1]["beforeRenderCallback"][0][2] = .75
        Image.new("RGB", (4, 3)).save(self.mirror("left"))
        preview = self.preview()
        name = self.session.cli("--select", "render-evidence", "--approve", preview["sha256"]).strip()
        shutil.rmtree(self.session.folder.parent)
        archive = self.session.root / name
        self.assertEqual(sha256(archive.read_bytes()).hexdigest(), preview["sha256"])
        with zipfile.ZipFile(archive) as z:
            self.assertEqual(z.namelist(), ["manifest.yaml", "render-evidence.yaml"])
            raw = z.read("render-evidence.yaml")
            self.assertEqual(sha256(raw).hexdigest(), yaml.safe_load(z.read("manifest.yaml"))["inventory"][0]["sha256"])
            for secret in (b"PRIVATE", b"7654321", b"0.123456789", b"beforeRenderCallback", b".png", b".bmp"):
                self.assertNotIn(secret, raw)
        report = yaml.safe_load(raw)
        self.assertEqual(report, preview["contents"]["render-evidence.yaml"])
        self.assertEqual(report["timing"]["state"], "over-budget")
        self.assertEqual(report["timing"]["overBudget"], ["eyesGpuP95Ms"])
        self.assertEqual(report["timing"]["p95"]["eyesGpuP95Ms"], 13.25)
        pair, = report["captures"]
        self.assertEqual((pair["generation"], pair["vrFrame"], pair["captureFrame"]), (4, 61, 9))
        self.assertEqual(pair["right"]["projection"]["maxAbsX"], .25)
        self.assertEqual(pair["right"]["projection"]["state"], "different")
        self.assertEqual(pair["left"]["submission"]["differentPixels"], 1)
        self.assertEqual(pair["left"]["submission"]["state"], "different")
        self.assertEqual(pair["right"]["submission"]["state"], "identical")
        self.assertEqual(pair["left"]["projection"]["state"], "aligned")

    def test_timing_is_independent_and_not_a_missing_sample_verdict(self):
        baseline = self.observe()
        self.assertEqual(baseline["timing"]["state"], "within-budget")
        for change, state in [
            (dict(valid=False), "invalid-window"), (dict(skippedSlots=1), "incomplete-sampling"),
            (dict(eyeSamples=True), "unavailable"), (dict(historyFrames=0), "unavailable"),
            (dict(budgetMs=None), "unavailable"), (dict(clientP95Ms=0), "invalid-p95"),
            (dict(eyesGpuP95Ms=float("inf")), "unavailable"),
            (dict(tickToSubmitP95Ms=15), "inconsistent-report"),
            (dict(tickToSubmitP95Ms=15, sampledP95WithinBudget=False), "over-budget"),
        ]:
            with self.subTest(change=change):
                self.session.report["worker"]["metrics"]["timing"] = dict(self.timing, **change)
                report = self.observe()
                self.assertEqual(report["timing"]["state"], state)
                self.assertEqual(report["captures"], baseline["captures"])
        self.session.report["worker"].pop("metrics")
        self.assertEqual(self.observe()["timing"]["state"], "unavailable")

    def test_zero_p95_preserves_other_exceedances_without_certifying_window(self):
        self.timing.update(eyesGpuP95Ms=0, tickToSubmitP95Ms=15, sampledP95WithinBudget=False)
        timing = self.observe()["timing"]
        self.assertEqual(timing["state"], "invalid-p95")
        self.assertEqual(timing["p95"]["eyesGpuP95Ms"], 0)
        self.assertEqual(timing["overBudget"], ["tickToSubmitP95Ms"])
        self.timing["eyesGpuP95Ms"] = None
        self.assertEqual(self.observe()["timing"]["state"], "unavailable")

    def test_projection_only_and_unusable_records(self):
        baseline = self.observe()
        left = self.details["projectionRaw"][0]
        matrix = left["beforeRenderCallback"]
        matrix[2][2] = -10
        self.assertEqual(self.observe(), baseline)
        matrix[3][2] = 1
        report = self.observe()
        self.assertEqual(report["captures"][0]["left"]["projection"]["maxAbsW"], 2)
        self.assertEqual(report["captures"][0]["left"]["submission"]["state"], "identical")
        self.assertEqual(report["timing"], baseline["timing"])
        matrix[1][1] = True
        self.assertEqual(self.observe()["captures"][0]["left"]["projection"]["state"], "unavailable")
        matrix[1][1] = 1
        left["top"] = 2
        self.assertEqual(self.observe()["captures"][0]["left"]["projection"]["state"], "invalid-tangents")
        self.details["gameFrame"] = 13
        self.assertEqual(self.observe()["captures"][0]["right"]["projection"]["state"], "unavailable")

    def test_submission_only_and_missing_images(self):
        first = self.preview()
        Image.new("RGB", (4, 3)).save(self.mirror("left"))
        changed = self.observe()
        expected = first["contents"]["render-evidence.yaml"]
        expected["captures"][0]["left"]["submission"].update(state="different", differentPixels=1)
        self.assertEqual(changed, expected)
        self.mirror("left").unlink()
        with self.assertRaises(SystemExit):
            self.session.cli("--select", "render-evidence", "--approve", first["sha256"])
        self.assertFalse(list(self.session.root.glob("*.zip")))
        self.mirror("right").write_bytes(b"PRIVATE")
        pair = self.observe()["captures"][0]
        for side, status in (("left", "missing"), ("right", "invalid")):
            self.assertEqual(pair[side]["submission"]["submitted"], status)
            self.assertEqual(pair[side]["submission"]["state"], "unavailable")
            self.assertEqual(pair[side]["projection"]["state"], "aligned")
        Image.new("RGB", (2, 2)).save(self.mirror("right"))
        self.assertEqual(self.observe()["captures"][0]["right"]["submission"]["state"], "size-mismatch")
        (self.images / "raw-bmp-directory.txt").write_text("PRIVATE")
        pair = self.observe()["captures"][0]
        self.assertEqual(pair["right"]["submission"]["submitted"], "external-excluded")
        self.assertEqual(pair["right"]["submission"]["state"], "unavailable")

    def test_missing_and_wrong_session(self):
        self.session.capture["correlation"]["processId"] += 1
        self.session.write("UnityVR-evidence/capture-9.json", self.session.capture)
        report = self.observe()
        self.assertEqual(report["captureState"], "unavailable")
        self.assertIn("withheld", report["captureNote"])
        self.assertEqual(report["captures"], [])
        (self.images / "capture-9.json").unlink()
        self.assertIn("No capture metadata", self.observe()["captureNote"])
        (self.session.folder / "receipt.yaml").unlink()
        report = self.observe()
        self.assertEqual(report["captureState"], "missing-session-input")
        self.assertEqual(report["timing"]["state"], "within-budget")

    def test_pose_gap_and_legacy(self):
        self.session.capture.pop("headPosition")
        self.session.write("UnityVR-evidence/capture-9.json", self.session.capture)
        pair = self.observe()["captures"][0]
        self.assertFalse(pair["poseFieldsPresent"])
        self.assertEqual(pair["left"]["submission"]["state"], "identical")
        self.session.snapshot.pop("capture_correlation_version")
        self.session.write("injector-timeline.yaml", self.session.snapshot)
        self.session.capture.pop("correlation")
        self.session.write("UnityVR-evidence/capture-9.json", self.session.capture)
        self.assertEqual(self.observe()["captureState"], "uncorrelated")

    def test_missing_capture_is_not_submission_failure(self):
        (self.images / "eye-1-9.png").unlink()
        right = self.observe()["captures"][0]["right"]
        self.assertEqual(right["submission"], dict(capture="missing", submitted="available", state="unavailable"))
        self.assertEqual(right["projection"]["state"], "aligned")

    def test_script_with_other_sections_and_no_camera_diagnostic(self):
        self.session.write("../report.json", self.session.report)
        setup = ("import sys; from pathlib import Path; "
                 "script, evidence, run = sys.argv[1:]; "
                 "sys.path.insert(0, str(Path(script).parent)); "
                 "import support_bundle; support_bundle.EVIDENCE = Path(evidence); "
                 "support_bundle.main([run, '--select', 'timing', 'render-evidence', 'retained-timeline'])")
        result = subprocess.run([sys.executable, "-B", "-c", setup, test_retained_support.support_bundle.__file__,
                                 self.session.root, self.session.run], capture_output=True, text=True,
                                check=True, timeout=20)
        data = yaml.safe_load(result.stdout)["contents"]
        self.assertEqual(set(data), {"timing.yaml", "render-evidence.yaml", "retained-timeline.yaml"})
        pair, = data["render-evidence.yaml"]["captures"]
        self.assertEqual(pair["left"]["projection"]["state"], "unavailable")
        self.assertEqual(pair["left"]["submission"]["state"], "identical")
