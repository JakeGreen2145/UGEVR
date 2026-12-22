import contextlib
import hashlib
import io
import json
import os
from pathlib import Path
import subprocess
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
        (folder / "camera-objects.yaml").write_text('["SECRET"]')

    def cli(self, *args):
        output = io.StringIO()
        self.errors = io.StringIO()
        with patch.object(support, "EVIDENCE", self.root), contextlib.redirect_stdout(output), \
                contextlib.redirect_stderr(self.errors), patch("socket.socket") as network, \
                patch("socket.getaddrinfo") as lookup:
            try:
                support.main(list(args))
            finally:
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
        self.assertIsNone(preview["contents"]["build.yaml"]["deployedComponents"])
        with self.assertRaises(SystemExit):
            self.cli(*args, "outcome", "--approve", preview["sha256"])
        self.report["worker"]["package"]["archiveSha256"] = "b"*64
        self.path.write_text(json.dumps(self.report))
        with self.assertRaises(SystemExit):
            self.cli(*args, "--approve", preview["sha256"])
        self.assertEqual(list(self.root.glob("*.zip")), [])

    def test_failed_session_exports_only_bound_deployed_component_fields(self):
        folder = self.path.parent / "session"
        folder.mkdir()
        receipt_path = folder / "receipt.yaml"
        receipt = dict(run_id="synthetic-private-run", process_id="7654321",
                       process_start_utc_ticks="638000000000000000",
                       executable=r"X:\SECRET\Firewatch.exe", executable_sha256="1"*64,
                       unity_version="2019.4.31f1", last_error="SECRET")
        receipt_path.write_text(json.dumps(receipt))
        (folder / "injector-status.yaml").write_text("SECRET")
        worker = self.report["worker"]
        worker["package"]["manifestSha256"] = "2"*64
        worker["livePayloadVerified"] = True
        components = dict(runId=receipt["run_id"], processId=int(receipt["process_id"]),
                          processStartUtcTicks=int(receipt["process_start_utc_ticks"]),
                          manifestSha256="2"*64, playerSha256="1"*64,
                          injectorSha256="3"*64, renderBridgeSha256="4"*64, privatePath="SECRET")
        worker["deployedComponents"] = components
        self.path.write_text(json.dumps(self.report))
        args = [self.run, "--select", "build"]
        preview = yaml.safe_load(self.cli(*args))
        expected = dict(evidence="worker_reported_deployment_files", unityVersion="2019.4.31f1",
                        playerSha256="1"*64, injectorSha256="3"*64, renderBridgeSha256="4"*64)
        self.assertEqual(preview["contents"]["build.yaml"]["deployedComponents"], expected)
        approved = [*args, "--approve", preview["sha256"]]
        for key, bad in (("run_id", "different-run"), ("process_id", "7654322"),
                         ("process_start_utc_ticks", "638000000000000001"),
                         ("executable_sha256", "5"*64)):
            receipt_path.write_text(json.dumps(dict(receipt, **{key: bad})))
            with self.assertRaises(SystemExit):
                self.cli(*approved)
        receipt_path.write_text(json.dumps(dict(receipt, unity_version="SECRET")))
        changed = yaml.safe_load(self.cli(*args))
        self.assertIsNone(changed["contents"]["build.yaml"]["deployedComponents"]["unityVersion"])
        with self.assertRaises(SystemExit):
            self.cli(*approved)
        receipt_path.write_text(json.dumps(receipt))
        for changed_hash in ("SECRET", "6"*64):
            components["injectorSha256"] = changed_hash
            self.path.write_text(json.dumps(self.report))
            with self.assertRaises(SystemExit):
                self.cli(*approved)
        components["injectorSha256"] = "3"*64
        self.path.write_text(json.dumps(self.report))
        archive_path = self.root / self.cli(*approved)
        with zipfile.ZipFile(archive_path) as archive:
            self.assertEqual(archive.namelist(), ["manifest.yaml", "build.yaml"])
            for name in archive.namelist():
                page = archive.read(name)
                for private in ("SECRET", receipt["run_id"], receipt["process_id"],
                                receipt["process_start_utc_ticks"]):
                    self.assertNotIn(private.encode(), page)

    def test_fresh_export_checks_each_deployment_hash_against_retained_manifest(self):
        folder = self.path.parent
        session = folder / "session"
        session.mkdir()
        receipt = dict(run_id="synthetic-run", process_id="99", process_start_utc_ticks="100",
                       executable="Firewatch.exe", executable_sha256="1"*64)
        (session / "receipt.yaml").write_text(json.dumps(receipt))
        raw = json.dumps(dict(files=[
            dict(path="payload/BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll", sha256="2"*64),
            dict(path="payload/UnityVRRenderBridge.dll", sha256="3"*64),
            dict(path="payload/SECRET", sha256="9"*64)])).encode()
        manifest = folder / "distribution.yaml"
        manifest_hash = hashlib.sha256(raw).hexdigest()
        worker = self.report["worker"]
        worker["package"]["manifestSha256"] = manifest_hash
        worker["livePayloadVerified"] = True
        observed = dict(runId=receipt["run_id"], processId=99, processStartUtcTicks=100,
                        manifestSha256=manifest_hash, playerSha256="1"*64,
                        injectorSha256="2"*64, renderBridgeSha256="3"*64)
        args = [self.run, "--select", "build"]
        for key in ("injectorSha256", "renderBridgeSha256"):
            worker["deployedComponents"] = dict(observed, **{key: "4"*64})
            self.path.write_text(json.dumps(self.report))
            manifest.write_bytes(raw)
            with self.assertRaises(SystemExit):
                self.cli(*args)
            manifest.unlink()
            fallback = yaml.safe_load(self.cli(*args))
            self.assertEqual(fallback["contents"]["build.yaml"]["deployedComponents"]["evidence"],
                             "worker_reported_deployment_files")
            path = self.root / self.cli(*args, "--approve", fallback["sha256"])
            self.assertTrue(path.exists())
            manifest.write_bytes(raw)
            with self.assertRaises(SystemExit):
                self.cli(*args, "--approve", fallback["sha256"])

        worker["deployedComponents"] = observed
        self.path.write_text(json.dumps(self.report))
        manifest.write_bytes(raw + b" ")
        with self.assertRaises(SystemExit):
            self.cli(*args)
        manifest.write_bytes(raw)
        preview = yaml.safe_load(self.cli(*args))
        self.assertEqual(preview["contents"]["build.yaml"]["deployedComponents"]["evidence"],
                         "manifest_matched_worker_reported_deployment_files")
        path = self.root / self.cli(*args, "--approve", preview["sha256"])
        with zipfile.ZipFile(path) as archive:
            self.assertNotIn("distribution.yaml", archive.namelist())
            self.assertNotIn(b"SECRET", archive.read("build.yaml"))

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

    def timeline_session(self):
        folder = self.path.parent / "session"
        folder.mkdir()
        receipt = dict(run_id="SECRET", process_id="7654321", executable=r"C:\SECRET\Firewatch.exe")
        (folder / "receipt.yaml").write_text(json.dumps(receipt))
        return folder, dict(run_id=receipt["run_id"], process_id=int(receipt["process_id"]))

    def test_flood_from_production_ring_through_approved_export(self):
        compiler = Path(os.environ.get("WINDIR", "")) / "Microsoft.NET/Framework/v4.0.30319/csc.exe"
        if not compiler.is_file():
            self.skipTest("Requires Windows .NET Framework 4 C# compiler")
        folder, identity = self.timeline_session()
        tests = Path(__file__).resolve().parent
        exe = self.root / "SupportTimeline.exe"
        subprocess.run([compiler, "/nologo", f"/out:{exe}", tests / "fixtures/SupportTimeline.cs",
                        tests.parent / "src/SessionTimeline.cs"], check=True, timeout=30)
        counters = subprocess.check_output([exe, folder, identity["run_id"], str(identity["process_id"])],
                                           text=True, timeout=30)
        total, written, dropped, failures = map(int, counters.split())
        status = dict(identity, timeline_total=total, timeline_written=written,
                      timeline_dropped=dropped, timeline_write_failures=failures)
        (folder / "injector-status.yaml").write_text(json.dumps(status))
        raw = (folder / "injector-timeline.yaml").read_bytes()
        self.assertLessEqual(len(raw), 65536)
        snapshot = yaml.safe_load(raw)
        self.assertEqual(len(snapshot["events"]), 128)
        self.assertEqual(snapshot["events"][0]["value"], "987654321")

        args = [self.run, "--select", "timeline", "outcome"]
        review = self.cli(*args)
        preview = yaml.safe_load(review)
        path = self.root / self.cli(*args, "--approve", preview["sha256"])
        with zipfile.ZipFile(path) as archive:
            export = yaml.safe_load(archive.read("timeline.yaml"))
            self.assertFalse(yaml.safe_load(archive.read("outcome.yaml"))["passed"])
        for private in ("SECRET", "7654321", "987654321", snapshot["start_utc"], snapshot["adapter_mvid"]):
            self.assertNotIn(private, review)
            self.assertNotIn(private.encode(), path.read_bytes())
        self.assertEqual(export, preview["contents"]["timeline.yaml"])
        self.assertEqual([export[k] for k in ("capacity", "total", "dropped", "write_failures")],
                         [128, 4098, 3970, 1])
        events = export["events"]
        self.assertEqual([e["sequence"] for e in events], list(range(3971, 4099)))
        self.assertEqual([e["frame"] for e in events[:-2]], list(range(3971, 4097)))
        self.assertEqual([(e["kind"], e["value"]) for e in events[-2:]],
                         [("session", "rendering"), ("input", "active")])

        # Even matching publications cannot claim fewer losses than the ring allows.
        snapshot["dropped"] = status["timeline_dropped"] = 3969
        (folder / "injector-timeline.yaml").write_text(json.dumps(snapshot))
        (folder / "injector-status.yaml").write_text(json.dumps(status))
        with self.assertRaises(SystemExit):
            self.cli(*args)

    def test_invalid_timeline_blocks_approval_but_not_independent_export(self):
        folder, identity = self.timeline_session()
        args = [self.run, "--select", "timeline"]
        status = dict(identity, timeline_total=1, timeline_written=1,
                      timeline_dropped=0, timeline_write_failures=0)
        heartbeat = folder / "injector-status.yaml"
        heartbeat.write_text(json.dumps(status))
        event = dict(sequence=1, ticks=10, kind="input", value="SECRET", frame=1,
                     generation=2, revision=1, submitted_pairs=1)
        snapshot = dict(identity, events=[event], schema_version=1, clock="stopwatch",
                        ticks_per_second=1000, capacity=128, total=1, dropped=0, write_failures=0)
        path = folder / "injector-timeline.yaml"
        with self.assertRaises(SystemExit):
            self.cli(*args)
        path.write_text(json.dumps(snapshot))
        preview = yaml.safe_load(self.cli(*args))
        self.assertIsNone(preview["contents"]["timeline.yaml"]["events"][0]["value"])
        approved = [*args, "--approve", preview["sha256"]]

        def refused():
            for command in (args, approved):
                with self.assertRaises(SystemExit) as error:
                    self.cli(*command)
                self.assertEqual(error.exception.code, 2)
                self.assertIn("collection or export failed", self.errors.getvalue())
                self.assertNotIn("SECRET", self.errors.getvalue())
            self.assertEqual(list(self.root.glob("*.zip")), [])

        for change in (dict(run_id="stale"), dict(process_id=99), dict(process_id=7654321.0),
                       dict(schema_version=True), dict(dropped=1), dict(events=[]),
                       dict(events=[dict(event, sequence=True)]), dict(write_failures=1)):
            with self.subTest(snapshot=change):
                path.write_text(json.dumps(dict(snapshot, **change)))
                refused()
        path.write_text(json.dumps(snapshot))
        for change in (dict(timeline_written=0), dict(timeline_total=True),
                       dict(timeline_dropped=False), dict(timeline_write_failures=0.0)):
            with self.subTest(status=change):
                heartbeat.write_text(json.dumps(dict(status, **change)))
                refused()
        heartbeat.write_text(json.dumps(status))
        receipt = folder / "receipt.yaml"
        original = receipt.read_bytes()
        receipt.write_text(json.dumps(dict(identity, executable="Firewatch.exe", process_id=7654321.5)))
        refused()
        receipt.write_bytes(original)
        for raw in (b"SECRET: [", b" " * 65537):
            path.write_bytes(raw)
            refused()
        outcome = [self.run, "--select", "outcome"]
        review = yaml.safe_load(self.cli(*outcome))
        with zipfile.ZipFile(self.root / self.cli(*outcome, "--approve", review["sha256"])) as archive:
            self.assertEqual(archive.namelist(), ["manifest.yaml", "outcome.yaml"])
