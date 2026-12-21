import hashlib
import unittest

from diagnostics.UnityDirectSimulator.verify_direct import HOST, PASS, PREFIX, replay


def fixture(pipeline="Built-in"):
    rows = [HOST.format(pipeline)]
    for gen in (1, 2):
        for seq in range(1, 6):
            if pipeline != "Built-in":
                for eye in (0, 1):
                    rows.append(f"eye pipeline={pipeline} generation={gen} seq={seq} display={gen * 10 + seq} "
                                f"eye={eye} detached=yes")
            rows.append(
                f"joint generation={gen} seq={seq} session={gen + 10} swapchain={gen + 20} image={seq % 3} "
                f"display={gen * 10 + seq} width=512 height=256 near=12.100 far=6.000 samples=7,8,9,10"
            )
        rows.append(f"drained generation={gen} state=EXITING color=0 space=0 session=0 instance=0 runtime=1")
    return rows + [PASS]


def encode(rows):
    return ("engine prelude\n" + "".join(PREFIX + row + "\n" for row in rows)).encode()


class DirectProjectionReplay(unittest.TestCase):
    def test_complete_original(self):
        raw = encode(fixture())
        result = replay(raw, hashlib.sha256(raw).hexdigest())
        self.assertEqual(result["scope"], "direct-v3-in-process-projection")
        self.assertEqual(result["drainedGenerations"], 2)
        self.assertFalse(result["matrixQualified"])

    def test_refuses_changes_even_when_repinned(self):
        for old, new in [
            ("backend=IL2CPP", "backend=Mono"),
            ("seq=2", "seq=1"),
            ("display=12", "display=11"),
            ("session=11 swapchain=21 image=2", "session=12 swapchain=21 image=2"),
            ("session=12", "session=11"),
            ("swapchain=22", "swapchain=21"),
            ("state=EXITING", "state=STOPPING"),
            ("session=0 instance=0", "session=0 instance=-1"),
            ("far=6.000", "far=12.100"),
            ("samples=7,8", "samples=3,8"),
            (PREFIX + PASS, PREFIX + "HELD deadline"),
        ]:
            with self.subTest(old=old, new=new):
                raw = encode(fixture()).replace(old.encode(), new.encode())
                with self.assertRaises(ValueError):
                    replay(raw, hashlib.sha256(raw).hexdigest())

    def test_refuses_wrong_pin_and_drain_order(self):
        raw = encode(fixture())
        with self.assertRaises(ValueError):
            replay(raw, "0" * 64)
        rows = fixture()
        rows[5], rows[6] = rows[6], rows[5]
        raw = encode(rows)
        with self.assertRaises(ValueError):
            replay(raw, hashlib.sha256(raw).hexdigest())

    def test_typed_eyes_must_join_same_frame_and_pipeline(self):
        for pipeline in ("URP", "HDRP"):
            rows = fixture(pipeline)
            raw = encode(rows)
            digest = hashlib.sha256(raw).hexdigest()
            self.assertEqual(replay(raw, digest, pipeline)["pipeline"], pipeline)
            with self.assertRaises(ValueError):
                replay(raw, digest)
            rows[1], rows[2] = rows[2], rows[1]
            bad = encode(rows)
            with self.assertRaises(ValueError):
                replay(bad, hashlib.sha256(bad).hexdigest(), pipeline)
            for old, new in [("display=11 eye=1", "display=12 eye=1"), ("detached=yes", "detached=no")]:
                bad = raw.replace(old.encode(), new.encode(), 1)
                with self.assertRaises(ValueError):
                    replay(bad, hashlib.sha256(bad).hexdigest(), pipeline)


if __name__ == "__main__":
    unittest.main()
