import hashlib
import json
from pathlib import Path
import tempfile
import unittest

from diagnostics.Unity6OpenVRFixture.verify_pattern import verify


class ProducerReplay(unittest.TestCase):
    def test_exact_readback_and_refusals(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            receipt = dict(generation=2, frame=17, revision=1, fence=5, completed=6, drained=True)
            captures = {"left.rgba": bytes((255, 0, 18, 255)) * 4096,
                        "right.rgba": bytes((0, 255, 18, 255)) * 4096}

            def replay(data, images, repin=True):
                files = dict(images, **{"producer.json": json.dumps(data).encode()})
                for name, blob in files.items():
                    (root / name).write_bytes(blob)
                pins = {name: hashlib.sha256(blob).hexdigest() for name, blob in files.items()}
                if not repin:
                    pins["left.rgba"] = "0" * 64
                return verify(root, pins)

            self.assertEqual(replay(receipt, captures)["pixelsPerEye"], 4096)
            self.assertFalse(replay(receipt, captures)["openVRQualified"])
            for field, value in (("completed", 4), ("frame", 18), ("drained", False), ("fence", True)):
                with self.subTest(field=field), self.assertRaisesRegex(ValueError, "frame, fence or drain"):
                    replay(dict(receipt, **{field: value}), captures)
            for left in (captures["right.rgba"], captures["left.rgba"][:-4] + bytes((255, 0, 17, 255)),
                         captures["left.rgba"][:-4]):
                with self.assertRaisesRegex(ValueError, "wrong producer pixels"):
                    replay(receipt, dict(captures, **{"left.rgba": left}))
            with self.assertRaisesRegex(ValueError, "digest mismatch"):
                replay(receipt, captures, repin=False)


if __name__ == "__main__":
    unittest.main()
