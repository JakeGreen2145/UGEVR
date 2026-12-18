import contextlib
import hashlib
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
import zipfile

import yaml

from diagnostics import support_bundle as support


class SupportBundleTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.run = "smoke-" + "a"*32
        folder = self.root / self.run
        folder.mkdir()
        self.path = folder / "report.json"
        self.report = dict(scenario="Firewatch", passed=False, failure="SECRET",
                           evidence="SECRET", cleanupFailure="SECRET", runtimeStopped=True,
                           worker=dict(restored=False, package=dict(archiveSha256="a"*64,
                                       sourceRevision="SECRET"), metrics=dict(timing=dict(
                                           valid=False, eyesGpuP95Ms=2.5, clientP95Ms=11,
                                           historyFrames="SECRET", eyeSamples=True))))
        self.path.write_text(json.dumps(self.report), encoding="utf-8-sig")
        (folder / "SECRET.png").write_bytes(b"SECRET")

    def cli(self, *args):
        output = io.StringIO()
        with patch.object(support, "EVIDENCE", self.root), contextlib.redirect_stdout(output), \
                contextlib.redirect_stderr(io.StringIO()), patch("socket.socket") as network, \
                patch("socket.getaddrinfo") as lookup:
            support.main(list(args))
            network.assert_not_called()
            lookup.assert_not_called()
        return output.getvalue().strip()

    def test_review_then_export_exact_inventory(self):
        args = [self.run, "--select", "timing", "outcome"]
        preview = yaml.safe_load(self.cli(*args))
        self.assertEqual(list(self.root.glob("*.zip")), [])
        self.assertEqual(preview["manifest"]["omitted"], ["build", "timeline", "configuration"])
        self.assertIn("Game name", str(preview["manifest"]["privacy"]))
        self.assertNotIn("SECRET", str(preview))
        self.assertNotIn(self.run, str(preview))
        timing = preview["contents"]["timing.yaml"]
        self.assertEqual(timing["application"]["eyesGpuP95Ms"], 2.5)
        self.assertEqual(timing["compositor"]["clientP95Ms"], 11)
        self.assertIsNone(timing["compositor"]["historyFrames"])
        self.assertIsNone(timing["application"]["eyeSamples"])
        self.assertFalse(timing["valid"])
        self.assertIsNone(timing["streaming"])
        outcome = preview["contents"]["outcome.yaml"]
        self.assertEqual(outcome["failuresRecorded"], ["failure", "cleanupFailure"])
        self.assertFalse(outcome["restored"])
        approved = [*args, "--approve", preview["sha256"]]
        path = self.root / self.cli(*approved)
        self.assertEqual(hashlib.sha256(path.read_bytes()).hexdigest(), preview["sha256"])
        with zipfile.ZipFile(path) as archive:
            self.assertEqual(sorted(archive.namelist()), ["manifest.yaml", "outcome.yaml", "timing.yaml"])
            manifest = yaml.safe_load(archive.read("manifest.yaml"))
            self.assertEqual(manifest, preview["manifest"])
            self.assertEqual(len(manifest["inventory"]), 2)
            for item in manifest["inventory"]:
                content = archive.read(item["name"])
                self.assertEqual(len(content), item["bytes"])
                self.assertEqual(hashlib.sha256(content).hexdigest(), item["sha256"])
                self.assertEqual(yaml.safe_load(content), preview["contents"][item["name"]])
        with self.assertRaises(SystemExit):
            self.cli(*approved)

    def test_build_disclosed_and_approval_bound_to_contents_and_selection(self):
        args = [self.run, "--select", "build"]
        preview = yaml.safe_load(self.cli(*args))
        self.assertIn("fingerprints", str(preview["manifest"]["privacy"]))
        self.assertNotIn("Firewatch", str(preview))
        self.assertIsNone(preview["contents"]["build.yaml"]["sourceRevision"])
        with self.assertRaises(SystemExit):
            self.cli(*args, "outcome", "--approve", preview["sha256"])
        self.report["worker"]["package"]["archiveSha256"] = "b"*64
        self.path.write_text(json.dumps(self.report))
        with self.assertRaises(SystemExit):
            self.cli(*args, "--approve", preview["sha256"])
        self.assertEqual(list(self.root.glob("*.zip")), [])

    def test_missing_timing_and_failed_collection(self):
        del self.report["worker"]["metrics"]
        self.path.write_text(json.dumps(self.report))
        args = [self.run, "--select", "timing"]
        preview = yaml.safe_load(self.cli(*args))
        self.assertIsNone(preview["contents"]["timing.yaml"]["valid"])
        for raw in (b"{", b"[]", b" " * (support.LIMIT+1), None):
            if raw is None:
                self.path.unlink()
            else:
                self.path.write_bytes(raw)
            with self.assertRaises(SystemExit):
                self.cli(*args, "--approve", preview["sha256"])
        self.assertEqual(list(self.root.glob("*.zip")), [])

    def test_arbitrary_sources_refused(self):
        for run in ("../" + self.run, "//server/share", "smoke-abc"):
            with self.assertRaises(SystemExit):
                self.cli(run, "--select", "build")

    def test_configuration_uses_acknowledged_live_pair_and_excludes_raw_records(self):
        folder = self.path.parent / "session"
        folder.mkdir()
        identity = dict(run_id="SECRET", process_id=7654321)
        (folder/"receipt.yaml").write_text(json.dumps(dict(identity, executable=r"C:\SECRET\Firewatch.exe")))
        status = dict(identity, acknowledged_revision=5, Tracking_UnitsPerMeter="1.25",
                      Tracking_RetainGamePitchAndRoll=True, camera_offset="custom:40,0,-80",
                      render_scale="auto", last_error="SECRET")
        path = folder/"injector-status.yaml"
        path.write_text(json.dumps(status))
        args = [self.run, "--select", "configuration"]
        initial = yaml.safe_load(self.cli(*args))
        self.assertEqual(initial["contents"]["configuration.yaml"]["unitsPerMeter"], 1.25)
        status.update(tracking_revision=3, live_Tracking_UnitsPerMeter="0.875",
                      live_Tracking_RetainGamePitchAndRoll=False)
        path.write_text(json.dumps(status))
        with self.assertRaises(SystemExit):
            self.cli(*args, "--approve", initial["sha256"])
        preview = yaml.safe_load(self.cli(*args))
        self.assertNotIn("SECRET", str(preview))
        self.assertNotIn("7654321", str(preview))
        self.assertIn("millimeters", str(preview["manifest"]["privacy"]))
        self.assertEqual(preview["contents"]["configuration.yaml"], dict(acknowledgedRevision=5,
                         trackingRevision=3, unitsPerMeter=.875, retainGamePitchAndRoll=False,
                         renderScale="auto", cameraSlot="custom", cameraOffsetMm=[40, 0, -80]))
        for change in (dict(run_id="other"), dict(process_id=1), dict(tracking_revision=6),
                       dict(camera_offset="SECRET"), dict(camera_offset="0:1,0,0"),
                       dict(live_Tracking_UnitsPerMeter="NaN"),
                       dict(live_Tracking_RetainGamePitchAndRoll="false"), dict(render_scale="inf")):
            path.write_text(json.dumps(dict(status, **change)))
            with self.assertRaises(SystemExit):
                self.cli(*args)
        del status["live_Tracking_UnitsPerMeter"]
        path.write_text(json.dumps(status))
        with self.assertRaises(SystemExit):
            self.cli(*args)

    def test_timeline_retains_loss_and_order_without_identifiers_or_free_text(self):
        folder = self.path.parent / "session"
        folder.mkdir()
        args = [self.run, "--select", "timeline"]
        with self.assertRaises(SystemExit):
            self.cli(*args)
        identity = dict(run_id="SECRET", process_id=7654321)
        receipt = dict(identity, executable=r"C:\SECRET\Firewatch.exe")
        (folder/"receipt.yaml").write_text(json.dumps(receipt))
        status = dict(identity, timeline_total=130, timeline_written=130,
                      timeline_dropped=2, timeline_write_failures=1)
        (folder/"injector-status.yaml").write_text(json.dumps(status))
        events = [dict(sequence=i, ticks=i*10, kind="camera", value="SECRET", frame=i,
                       generation=2, revision=1, submitted_pairs=i) for i in range(3, 131)]
        events[-2].update(kind="input", value="SECRET")
        events[-1].update(kind="input", value="disabled")
        snapshot = dict(identity, events=events, schema_version=1, clock="stopwatch",
                        ticks_per_second=1000, capacity=128, total=130, dropped=2, write_failures=1)
        path = folder/"injector-timeline.yaml"
        path.write_text(json.dumps(snapshot))
        review = self.cli(*args)
        self.assertNotIn("SECRET", review)
        self.assertNotIn("7654321", review)
        preview = yaml.safe_load(review)
        approved = [*args, "--approve", preview["sha256"]]
        with zipfile.ZipFile(self.root/self.cli(*approved)) as archive:
            export = yaml.safe_load(archive.read("timeline.yaml"))
        self.assertEqual(export, preview["contents"]["timeline.yaml"])
        self.assertEqual([export[k] for k in ("total", "dropped", "write_failures")], [130, 2, 1])
        self.assertEqual([e["sequence"] for e in export["events"]], list(range(3, 131)))
        self.assertIsNone(export["events"][-2]["value"])
        self.assertEqual(export["events"][-1]["value"], "disabled")
        for change in (dict(run_id="stale"), dict(process_id=99), dict(dropped=1),
                       dict(events=events[:-1]), dict(write_failures=0)):
            path.write_text(json.dumps(dict(snapshot, **change)))
            with self.assertRaises(SystemExit):
                self.cli(*args)
        path.write_bytes(b" " * 65537)
        with self.assertRaises(SystemExit):
            self.cli(*args)
        self.assertNotIn("timeline.yaml", self.cli(self.run, "--select", "outcome"))
