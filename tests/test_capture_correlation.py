import json
from pathlib import Path
import tempfile
import unittest

from diagnostics.measure_simulated_eyes import correlated_captures


class CaptureCorrelation(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.paths = [Path(tmp.name) / f"capture-{n}.json" for n in (10, 9)]
        self.receipt = dict(run_id="ef472d4a-c5a2-4e39-9ad8-e2a3d9019620", process_id="12", runtime="openvr")
        self.timeline = dict(self.receipt, process_id=12, capture_correlation_version=1, clock="stopwatch",
                             start_utc="2026-12-18T10:11:12.1234567Z", ticks_per_second=1000,
                             adapter_mvid="86aa5b2e-e5e2-496d-a746-eb8accdd21ac")
        self.identity = dict(version=1, capability="stereo_capture", runId=self.receipt["run_id"], processId=12,
                             clock="stopwatch", startUtc=self.timeline["start_utc"], ticksPerSecond=1000,
                             adapterMvid=self.timeline["adapter_mvid"], runtime="openvr", revision=2, ticks=20)
        self.write(9, self.identity)
        self.write(10, dict(self.identity, ticks=21))

    def write(self, frame, correlation):
        self.paths[10-frame].write_text(json.dumps(dict(frame=frame, vrFrameId=frame+1, generation=1,
                                                      correlation=correlation)))

    def read(self):
        return [d["frame"] for _, d in correlated_captures(self.paths, self.receipt, self.timeline)]

    def test_numeric_order_and_session(self):
        self.assertEqual(self.read(), [9, 10])
        self.receipt["process_id"] = "13"
        with self.assertRaises(ValueError):
            self.read()

    def test_mixed_or_regressing_evidence(self):
        for key, value in dict(version=True, capability="other", processId=13, runId="another",
                               adapterMvid="another", runtime="openxr", startUtc="later", ticksPerSecond=1,
                               ticks=19, revision=1, clock="other").items():
            self.write(10, dict(self.identity, **{key: value}))
            with self.subTest(field=key), self.assertRaises(ValueError):
                self.read()

    def test_legacy_requires_both_markers_absent(self):
        self.paths[0].write_text('{"frame":10}')
        with self.assertRaises(ValueError):
            self.read()
        self.timeline = {}
        with self.assertRaises(ValueError):
            self.read()
        self.paths[1].write_text('{"frame":9}')
        self.assertEqual(self.read(), [9, 10])
