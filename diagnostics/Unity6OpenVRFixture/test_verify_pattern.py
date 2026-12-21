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


    def test_geometry_and_repinned_pixel_refusals(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            receipt = dict(generation=3, frame=17, revision=1, fence=5, completed=5, drained=True)
            (root / "producer.json").write_text(json.dumps(receipt), encoding="ascii")
            images = []
            for eye, (near, far) in enumerate(((36, 34), (28, 30))):
                image = bytearray(bytes((0, 0, 0, 255)) * 4096)

                def paint(x, y, width, color):
                    for row in range(y, y + width):
                        offset = (row * 64 + x) * 4
                        image[offset:offset + width * 4] = bytes(color) * width

                paint(near - 1, 19, 2, (255, 0, 255, 255))
                paint(far - 1, 43, 2, (0, 255, 255, 255))
                for band, x in enumerate((10, 32, 53)):
                    paint(x - 1, 31, 3, (3, 255, 19 - band, 255) if eye else (255, 3, 17 + band, 255))
                images.append(image)

            def replay(left, right, *, geometry=True):
                for name, image in zip(("left.rgba", "right.rgba"), (left, right)):
                    (root / name).write_bytes(image)
                pins = {p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in root.iterdir()}
                return verify(root, pins, geometry=geometry)

            result = replay(*images)
            self.assertEqual(result["signedDisparityPx"], {"near": 8, "far": 4})
            self.assertFalse(result["openVRQualified"])
            with self.assertRaisesRegex(ValueError, "wrong producer pixels"):
                replay(*images, geometry=False)
            with self.assertRaisesRegex(ValueError, "wrong producer pixels"):
                replay(*reversed(images))
            for row, col in ((19, 35), (43, 33), (32, 10)):
                bad = images[0].copy()
                bad[(row * 64 + col) * 4] ^= 1
                with self.subTest(row=row, col=col), self.assertRaisesRegex(ValueError, "wrong producer pixels"):
                    replay(bad, images[1])


if __name__ == "__main__":
    unittest.main()
