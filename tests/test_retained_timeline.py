import json
from pathlib import Path
import tempfile
import unittest

from diagnostics.retained_timeline import collect, render


RUN = "smoke-" + "a"*32


class RetainedTimeline(unittest.TestCase):
    def setUp(self):
        work = tempfile.TemporaryDirectory()
        self.addCleanup(work.cleanup)
        self.root = Path(work.name)
        self.folder = self.root / RUN / "session"
        (self.folder / "UnityVR-evidence").mkdir(parents=True)
        self.identity = dict(run_id="session", process_id=12, runtime="openvr")
        self.status = dict(self.identity, timeline_total=129, timeline_written=129,
                           timeline_dropped=1, timeline_write_failures=0)
        self.timeline = dict(self.identity, clock="stopwatch", schema_version=1,
                             capacity=128, total=129, dropped=1, write_failures=0,
                             capture_correlation_version=1, ticks_per_second=1000,
                             start_utc="2026-12-18T00:00:00Z",
                             adapter_mvid="00000000-0000-0000-0000-000000000001",
                             events=[dict(sequence=n, ticks=n, kind="camera",
                                          generation=1, frame=n, submitted_pairs=n,
                                          revision=1, value="SECRET camera") for n in range(2, 130)])
        self.capture = dict(frame=22, vrFrameId=22, generation=1, gameFrame=24, poseRequestFrame=23,
                            earlyPose=True, headPosition=[0, 1, 2], headRotation=[0, 0, 0, 1],
                            correlation=dict(version=1, capability="stereo_capture", runId="session",
                                             processId=12, adapterMvid=self.timeline["adapter_mvid"],
                                             ticks=22, revision=1, runtime="openvr", clock="stopwatch",
                                             startUtc=self.timeline["start_utc"], ticksPerSecond=1000))
        self.probe = dict(focusProcess=12, lastRenderer=12, timingValid=True,
                          timing=dict(m_nFrameIndex=22, m_flTotalRenderGpuMs=2,
                                      m_flClientFrameIntervalMs=0, m_nNumDroppedFrames=3))
        self.write("../report.json", dict(scenario="Firewatch", secret="SECRET report"))
        self.write("receipt.yaml", dict(self.identity, executable=r"C:\SECRET\Firewatch.exe"))
        self.write("injector-status.yaml", self.status)
        self.write("injector-timeline.yaml", self.timeline)
        self.write("UnityVR-evidence/capture-22.json", self.capture)
        self.write("probe-smoke-1.json", self.probe)

    def write(self, name, value):
        (self.folder / name).write_text(json.dumps(value), encoding="utf-8")

    def test_distinct_clocks_and_private_projection(self):
        (self.folder / "process-stdout.log").write_text(
            "PAIR_WALL generation=1 frame=22 eyesMs=1.25 SECRET\n"
            "EYE_GPU generation=1 frame=22 leftSceneMs=2\n", encoding="utf-8")
        result = collect(self.root, RUN)
        self.assertIn("1 overwritten", result["notes"][0])
        pose, = [r for r in result["rows"] if r["source"] == "Capture"]
        self.assertEqual(pose["elapsedMs"], 22)
        self.assertIn("earlier Unity pose request", pose["flags"])
        probe, = [r for r in result["rows"] if r["source"] == "Compositor"]
        self.assertIsNone(probe["frame"])
        self.assertIn("reported drops", probe["flags"])
        self.assertIn("zero timing", probe["flags"])
        for source in ("CPU wall", "Eye GPU"):
            line, = [r for r in result["rows"] if r["source"] == source]
            self.assertEqual(line["frame"], 22)
            self.assertIsNone(line["elapsedMs"])
            self.assertIn("timing gap", line["flags"])
        html = render([result])
        self.assertNotIn("SECRET", html)
        self.assertNotIn(str(self.root), html)
        self.assertIn('default-src \'none\'', html)

    def test_invalid_probes_preserve_verified_rows(self):
        (self.folder / "probe-smoke-2.json").write_text("{", encoding="utf-8")
        self.write("probe-smoke-3.json", None)
        self.write("probe-smoke-4.json", [])
        rows = collect(self.root, RUN)["rows"]
        self.assertEqual(sum(row["source"] == "Event" for row in rows), 128)
        self.assertTrue(any(row["source"] == "Capture" and row["elapsedMs"] == 22 for row in rows))
        invalid = [row for row in rows if "missing or mismatched timing" in row["flags"]]
        self.assertEqual(len(invalid), 3)
        self.assertTrue(all(row["detail"] == {} for row in invalid))

    def test_timing_requires_complete_numeric_tokens(self):
        (self.folder / "process-stdout.log").write_text(
            "PAIR_WALL generation=1 frame=22 eyesMs=1,25 restoreMs=2/3 ackMs=1.25\n",
            encoding="utf-8")
        wall, = [row for row in collect(self.root, RUN)["rows"] if row["source"] == "CPU wall"]
        self.assertIsNone(wall["detail"]["eyesMs"])
        self.assertIsNone(wall["detail"]["restoreMs"])
        self.assertEqual(wall["detail"]["ackMs"], 1.25)
        self.assertIn("timing gap", wall["flags"])

    def test_bad_correlation_and_stale_probe(self):
        self.capture["correlation"]["processId"] = 999
        self.write("UnityVR-evidence/capture-22.json", self.capture)
        self.probe["timing"]["m_nFrameIndex"] = 21
        self.write("probe-smoke-2.json", self.probe)
        result = collect(self.root, RUN)
        self.assertTrue(any("Captures withheld" in note for note in result["notes"]))
        self.assertTrue(any("stale or repeated sample" in row["flags"] for row in result["rows"]))
        self.assertFalse(any(row["source"] == "Capture" for row in result["rows"]))

    def test_stale_snapshot_and_legacy_capture(self):
        self.timeline["total"] -= 1
        self.write("injector-timeline.yaml", self.timeline)
        del self.capture["correlation"]
        self.write("UnityVR-evidence/capture-22.json", self.capture)
        result = collect(self.root, RUN)
        self.assertIn("Stale or invalid timeline snapshot withheld.", result["notes"])
        pose, = [r for r in result["rows"] if r["source"] == "Capture"]
        self.assertIsNone(pose["elapsedMs"])
        self.assertIn("uncorrelated", pose["flags"])


if __name__ == "__main__":
    unittest.main()
