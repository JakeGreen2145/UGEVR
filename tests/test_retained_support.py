import contextlib
from hashlib import sha256
import io
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
import zipfile

import yaml

from diagnostics import support_bundle


class RetainedSupport(unittest.TestCase):
    def setUp(self):
        work = tempfile.TemporaryDirectory()
        self.addCleanup(work.cleanup)
        self.root = Path(work.name)
        self.run = "smoke-" + "a" * 32
        self.folder = self.root / self.run / "session"
        (self.folder / "UnityVR-evidence").mkdir(parents=True)
        self.identity = dict(run_id="PRIVATE_RUN", process_id=7654321, runtime="openvr")
        self.module = "fedcba98-1234-1234-1234-123456789abc"
        self.start = "2026-12-18T00:00:00Z"
        self.report = dict(scenario="Firewatch", worker=dict(package=dict(sourceRevision="e" * 40,
                           archiveSha256="b" * 64, sourceDirty=False)), path="PRIVATE_REPORT")
        self.status = dict(self.identity, timeline_total=129, timeline_written=129,
                           timeline_dropped=1, timeline_write_failures=2)
        self.snapshot = dict(self.identity, schema_version=1, clock="stopwatch", ticks_per_second=1000,
                             start_utc=self.start, adapter_mvid=self.module, capture_correlation_version=1,
                             capacity=128, total=129, dropped=1, write_failures=2,
                             events=[dict(kind="camera", sequence=n, ticks=2*n, generation=4, frame=n,
                                          submitted_pairs=n, revision=8, value="PRIVATE_CAMERA")
                                     for n in range(2, 130)])
        self.capture = dict(frame=9, vrFrameId=61, generation=4, gameFrame=12, poseRequestFrame=10,
                            earlyPose=True, headPosition=[0.123456789, 2, 3], headRotation=[0, 0, 0, 1],
                            correlation=dict(version=1, capability="stereo_capture", runId="PRIVATE_RUN",
                                             processId=7654321, adapterMvid=self.module, ticks=122,
                                             revision=8, runtime="openvr", clock="stopwatch",
                                             startUtc=self.start, ticksPerSecond=1000))
        self.write("../report.json", self.report)
        self.write("receipt.yaml", dict(self.identity, executable=r"C:\PRIVATE_DIRECTORY\Firewatch.exe"))
        self.write("injector-status.yaml", self.status)
        self.write("injector-timeline.yaml", self.snapshot)
        self.write("UnityVR-evidence/capture-9.json", self.capture)
        (self.folder / "UnityVR-evidence/eye-0-9.png").write_bytes(b"PRIVATE_IMAGE")

    def write(self, name, value):
        (self.folder / name).write_text(json.dumps(value), encoding="utf-8")

    def cli(self, *args):
        output, self.err = io.StringIO(), io.StringIO()
        with patch.object(support_bundle, "EVIDENCE", self.root), contextlib.redirect_stdout(output), \
                contextlib.redirect_stderr(self.err), patch("socket.socket") as socket, \
                patch("socket.getaddrinfo") as lookup:
            try:
                support_bundle.main([self.run, *args])
            finally:
                socket.assert_not_called()
                lookup.assert_not_called()
        return output.getvalue()

    def test_preview_cancel_and_export(self):
        (self.folder / "process-stdout.log").write_text(
            "PAIR_WALL generation=4 frame=61 eyesMs=4.5 PRIVATE_CONTROLLER_TEXT\n"
            "EYE_GPU generation=4 frame=61 leftSceneMs=2.5\n"
            + "".join(f"PAIR_WALL generation=4 frame={frame} eyesMs=5\n" for frame in range(62, 132)),
            encoding="utf-8")
        for sample, index, gpu, focus in ((1, 900, 3, 7654321), (2, 899, 4, 7654321),
                                          (3, 901, 999, 44), (4, 902, 0, 7654321)):
            self.write(f"probe-smoke-{sample}.json", dict(focusProcess=focus, lastRenderer=focus, timingValid=True,
                timing=dict(m_nFrameIndex=index, m_flTotalRenderGpuMs=gpu, m_flClientFrameIntervalMs=11,
                            m_nNumDroppedFrames=7)))
        args = ("--select", "retained-timeline")
        output = self.cli(*args)
        self.assertEqual(list(self.root.glob("*.zip")), [])
        review = yaml.safe_load(output)
        data = review["contents"]["retained-timeline.yaml"]
        self.assertTrue(data["identity"]["sharedRunAndProcessValidated"])
        self.assertEqual(data["identity"]["correlatedCaptureCapability"], "stereo_capture")
        self.assertEqual(data["identity"]["build"]["adapterModuleId"], self.module)
        self.assertEqual(data["identity"]["build"]["package"]["archiveSha256"], "b" * 64)
        self.assertEqual(data["clock"]["ticksPerSecond"], 1000)
        self.assertIsNone(data["clock"]["crossSourceUncertaintyMs"])
        self.assertEqual(data["eventRing"]["overwritten"], 1)
        self.assertEqual(data["eventRing"]["writeFailures"], 2)
        event = data["eventRing"]["rows"][59]
        capture, = data["poseCaptures"]["rows"]
        self.assertEqual([event[k] for k in ("generation", "frame", "ticks", "revision")], [4, 61, 122, 8])
        self.assertEqual([capture[k] for k in ("generation", "frame", "ticks", "revision")], [4, 61, 122, 8])
        self.assertIn("earlier Unity pose request", capture["flags"])
        self.assertEqual(capture["requestUnityFrame"], 10)
        timing = data["timing"]
        self.assertEqual(timing["cpuWall"]["rows"][0]["intervalsMs"]["eyesMs"], 4.5)
        self.assertEqual((timing["cpuWall"]["retainedRows"], timing["cpuWall"]["omittedRows"]), (71, 7))
        self.assertEqual(timing["eyeGpu"]["rows"][0]["intervalsMs"]["leftSceneMs"], 2.5)
        compositor = timing["compositor"]["rows"]
        self.assertEqual(compositor[0]["compositorIndex"], 900)
        self.assertEqual(compositor[0]["reportedDrops"], 7)
        self.assertNotIn("frame", compositor[0])
        self.assertTrue(all(not row["usable"] and row["gpuMs"] is None for row in compositor[1:]))
        self.assertEqual(timing["streaming"]["availability"], "unavailable")
        self.assertIn("Performance data", " ".join(review["manifest"]["privacy"]))
        path = self.root / self.cli(*args, "--approve", review["sha256"]).strip()
        self.assertEqual(sha256(path.read_bytes()).hexdigest(), review["sha256"])
        with zipfile.ZipFile(path) as archive:
            self.assertEqual(set(archive.namelist()), {"manifest.yaml", "retained-timeline.yaml"})
            entry, = review["manifest"]["inventory"]
            self.assertEqual(sha256(archive.read(entry["name"])).hexdigest(), entry["sha256"])
            self.assertEqual(yaml.safe_load(archive.read(entry["name"])), data)
        for private in ("PRIVATE_", self.run, self.start, "7654321", "0.123456789", "headPosition", "<html"):
            self.assertNotIn(private, output)
            self.assertNotIn(private.encode(), path.read_bytes())

    def test_changed_association_refuses_approval_and_reports_gaps(self):
        args = ("--select", "retained-timeline")
        before = yaml.safe_load(self.cli(*args))
        timing = before["contents"]["retained-timeline.yaml"]["timing"]
        self.assertTrue(all(timing[key]["availability"] == "unavailable"
                            for key in ("cpuWall", "eyeGpu", "compositor", "streaming")))
        approved = (*args, "--approve", before["sha256"])
        for field, value in (("processId", 5), ("adapterMvid", "different"), ("ticksPerSecond", 20),
                             ("startUtc", "2026-12-19T00:00:00Z"), ("capability", "different")):
            with self.subTest(field=field):
                capture = dict(self.capture, correlation=dict(self.capture["correlation"], **{field: value}))
                self.write("UnityVR-evidence/capture-9.json", capture)
                with self.assertRaises(SystemExit):
                    self.cli(*approved)
                self.assertIn("differs from approval", self.err.getvalue())
                changed = yaml.safe_load(self.cli(*args))["contents"]["retained-timeline.yaml"]
                self.assertIn("Captures withheld", changed["poseCaptures"]["note"])
                self.assertIsNone(changed["identity"]["correlatedCaptureCapability"])
        self.snapshot["process_id"] = 5
        self.write("injector-timeline.yaml", self.snapshot)
        with self.assertRaises(SystemExit):
            self.cli(*approved)
        self.assertEqual(list(self.root.glob("*.zip")), [])
        self.assertIn("build.yaml", yaml.safe_load(self.cli("--select", "build"))["contents"])

    def test_legacy_capture_has_no_session_clock_join(self):
        del self.snapshot["capture_correlation_version"]
        del self.capture["correlation"]
        self.write("injector-timeline.yaml", self.snapshot)
        self.write("UnityVR-evidence/capture-9.json", self.capture)
        data = yaml.safe_load(self.cli("--select", "retained-timeline"))["contents"]["retained-timeline.yaml"]
        capture, = data["poseCaptures"]["rows"]
        self.assertEqual(data["poseCaptures"]["legacyRows"], 1)
        self.assertIsNone(capture["ticks"])
        self.assertIsNone(capture["revision"])
        self.assertIn("uncorrelated", capture["flags"])

    def test_standalone_script_imports(self):
        script = Path(support_bundle.__file__).resolve()
        setup = ("import sys; from pathlib import Path; "
                 "path, evidence, run = sys.argv[1:]; "
                 "sys.path.insert(0, str(Path(path).parent)); "
                 "import support_bundle; support_bundle.EVIDENCE = Path(evidence); "
                 "support_bundle.main([run, '--select', 'retained-timeline'])")
        result = subprocess.run([sys.executable, "-c", setup, script, self.root, self.run],
                                capture_output=True, text=True, check=True, timeout=20)
        packaged = yaml.safe_load(self.cli("--select", "retained-timeline"))
        self.assertEqual(yaml.safe_load(result.stdout), packaged)


if __name__ == "__main__":
    unittest.main()
