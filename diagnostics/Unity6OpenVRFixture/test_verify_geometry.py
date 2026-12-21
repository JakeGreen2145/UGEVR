import hashlib
import json
from pathlib import Path
import tempfile
import unittest

from diagnostics.Unity6OpenVRFixture.verify_geometry import MARKERS, verify


class GeometryReplay(unittest.TestCase):
    def test_signed_disparity_refuses_swapped_stale_and_flat(self):
        width = height = 32
        key = dict(generation=2, frame=17, revision=1, present=80)
        left = dict(near=[19.5, 8.5], far=[13.5, 19.5])
        right = dict(near=[12.5, 8.5], far=[10.5, 19.5])

        def image(points):
            result = bytearray(width * height * 4)
            for name, (x, y) in points.items():
                for row in range(int(y), int(y) + 2):
                    for column in range(int(x), int(x) + 2):
                        start = (row * width + column) * 4
                        result[start:start + 4] = MARKERS[name]
            return result

        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)

            def write(name, data):
                (root / name).write_bytes(data)
                return hashlib.sha256(data).hexdigest()

            def replay(actual, reference, capture_key=key):
                eye_hashes = {eye: write(eye + ".rgba", image(points)) for eye, points in actual.items()}
                capture = dict(key=capture_key, width=width, height=height, eyes=eye_hashes)
                projected = dict(key=key, width=width, height=height, projected=reference)
                return verify(root, write("capture.json", json.dumps(capture).encode()),
                              write("reference.json", json.dumps(projected).encode()))

            original = dict(left=left, right=right)
            evidence = replay(original, original)
            self.assertEqual(evidence["signedDisparityPx"], dict(near=7, far=3))
            self.assertFalse(evidence["openVRQualified"])
            with self.assertRaisesRegex(ValueError, "disagrees with projection"):
                replay(dict(left=right, right=left), original)
            with self.assertRaisesRegex(ValueError, "frame differ"):
                replay(original, original, dict(key, present=81))
            flat = dict(left=left, right=left)
            with self.assertRaisesRegex(ValueError, "signed depth-dependent"):
                replay(flat, flat)


if __name__ == "__main__":
    unittest.main()
