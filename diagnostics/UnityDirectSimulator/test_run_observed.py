import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from diagnostics.UnityDirectSimulator.run_observed import PREFIX, ordinary_binary, reap_children, verify


class ReplayTest(unittest.TestCase):
    def test_hardlinked_runtime_refused_before_launch(self):
        with tempfile.TemporaryDirectory() as directory:
            original = Path(directory) / "runtime.dll"
            original.write_bytes(b"rt")
            ordinary_binary(original)
            os.link(original, original.with_suffix(".alias"))
            with self.assertRaisesRegex(ValueError, "single-link"):
                ordinary_binary(original)

    def test_reap_original_child_even_when_its_work_is_held(self):
        child = subprocess.Popen([sys.executable, "-B", "-c", "import time; time.sleep(30)"])
        rows = reap_children([child])
        self.assertTrue(rows[0]["terminated"])
        self.assertEqual(rows[0]["pid"], child.pid)
        self.assertIsNotNone(child.poll())

    def test_two_generations_and_mismatched_observer_refusal(self):
        log = [PREFIX + "host=Unity2019.4.31f1 backend=Mono pipeline=Built-in api=D3D11"]
        observers = []
        for gen in (1, 2):
            records = [{"pid": 1, "creation": 2, "observerPid": gen + 2}]
            for seq in range(1, 6):
                display = gen * 10 + seq
                log.append(PREFIX + f"joint generation={gen} seq={seq} session=7 swapchain=8 image=0 "
                           f"display={display} width=512 height=256 near=9.0 far=2.0 samples=4,4,4,4")
                records.append({
                    "connection": gen, "sequence": seq, "session": 7, "swapchain": 8,
                    "image": 0, "displayTime": display, "extent": [512, 256],
                    "leftSha256": "a" * 64, "rightSha256": "b" * 64, "jointSha256": "c" * 64,
                })
            log.append(PREFIX + f"drained generation={gen}")
            records.append({"closed": True, "connection": gen, "frames": 5})
            observers.append(("\n".join(map(json.dumps, records)), gen + 2, gen))
        log.append(PREFIX + "PASS two drained generations; ten stereo projections")
        text = " \r\n".join(log) + " \r\n"
        self.assertEqual(verify(text, observers, 1, 2)["jointFrames"], 10)
        self.assertFalse(verify(text, observers, 1, 2)["matrixQualified"])
        for incomplete in ([], observers[:1]):
            with self.subTest(observer_count=len(incomplete)):
                with self.assertRaisesRegex(ValueError, "exactly two observer transcripts"):
                    verify(text, incomplete, 1, 2)
        transcript, pid, connection = observers[1]
        with self.assertRaisesRegex(ValueError, "frame mismatch"):
            verify(text, [observers[0], (transcript.replace('"displayTime": 25', '"displayTime": 99'), pid, connection)], 1, 2)


if __name__ == "__main__":
    unittest.main()
