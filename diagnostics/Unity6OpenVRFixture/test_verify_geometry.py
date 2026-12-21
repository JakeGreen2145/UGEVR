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

        formats = dict(left=28, right=87)

        def image(points, eye, tag_key):
            result = bytearray(width * height * 4)
            for name, (x, y) in points.items():
                for row in range(int(y), int(y) + 2):
                    for column in range(int(x), int(x) + 2):
                        start = (row * width + column) * 4
                        result[start:start + 4] = MARKERS[name]
            for band in range(3):
                column = (2 * band + 1) * width // 6
                start = (height // 2 * width + column) * 4
                gen, frame = tag_key["generation"], tag_key["frame"]
                pixel = (255, gen, frame + band, 255) if eye == "left" else (gen, 255, frame + 2 - band, 255)
                result[start:start + 4] = bytes(pixel)
            return result

        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)

            def write(name, data):
                (root / name).write_bytes(data)
                return hashlib.sha256(data).hexdigest()

            def replay(actual, reference, capture_key=key, tag_key=key, capture_formats=formats,
                       after_read=None, after_copies=None, submitted=None, mapping=None, reference_key=key,
                       reference_formats=formats, observer_changes=None):
                eye_hashes = {eye: write(eye + ".rgba", image(points, eye, tag_key)) for eye, points in actual.items()}
                present = capture_key["present"]
                capture = dict(key=capture_key, pid=123, processCreated=456, width=width, height=height, eyes=eye_hashes,
                               formats=capture_formats, storage="RGBA8",
                               afterCopies=present if after_copies is None else after_copies,
                               afterRead=present if after_read is None else after_read)
                projected = dict(key=reference_key, width=width, height=height, projected=reference, formats=reference_formats)
                submit_key = {name: value for name, value in reference_key.items() if name != "present"}
                submit = dict(key=submit_key, pid=123, processCreated=456, status="Submitted", left=0, right=0)
                submit_hash = write("submit.json", json.dumps(dict(submit, **(submitted or {}))).encode())
                present = reference_key["present"]
                observer = dict(pid=124, processCreated=457, priorPresent=max(1, present - 1),
                                afterCopies=present, afterRead=present, openingQpc=100, closingQpc=200,
                                qpcFrequency=1000, tags=dict(
                                    left=[[255, 2, 17 + i, 255] for i in range(3)],
                                    right=[[2, 255, 19 - i, 255] for i in range(3)]))
                observed = dict(key=reference_key, pid=123, processCreated=456, submitSha256=submit_hash,
                                observer=dict(observer, **(observer_changes or {})))
                return verify(root, write("capture.json", json.dumps(capture).encode()),
                              write("reference.json", json.dumps(projected).encode()), submit_hash,
                              write("present.json", json.dumps(dict(observed, **(mapping or {}))).encode()))

            original = dict(left=left, right=right)
            evidence = replay(original, original)
            self.assertEqual(evidence["signedDisparityPx"], dict(near=7, far=3))
            self.assertFalse(evidence["openVRQualified"])
            srgb = dict(left=29, right=29)
            self.assertEqual(replay(original, original, capture_formats=srgb, reference_formats=srgb), evidence)
            for unsupported in (27, 91):
                wrong_formats = dict(left=unsupported, right=unsupported)
                with self.subTest(format=unsupported), self.assertRaisesRegex(ValueError, "active mirror format"):
                    replay(original, original, capture_formats=wrong_formats, reference_formats=wrong_formats)
            with self.assertRaisesRegex(ValueError, "disagrees with projection"):
                replay(dict(left=right, right=left), original)
            with self.assertRaisesRegex(ValueError, "frame differ"):
                replay(original, original, dict(key, present=81))
            with self.assertRaisesRegex(ValueError, "in-image frame"):
                replay(original, original, tag_key=dict(key, frame=18))
            with self.assertRaisesRegex(ValueError, "in-image frame"):
                replay(original, original, tag_key=dict(key, generation=3))
            with self.assertRaisesRegex(ValueError, "active mirror format"):
                replay(original, original, capture_formats=dict(left=87, right=87))
            with self.assertRaisesRegex(ValueError, "presentation changed"):
                replay(original, original, after_read=81)
            with self.assertRaisesRegex(ValueError, "presentation changed"):
                replay(original, original, after_copies=81)
            for submitted in (dict(pid=321), dict(processCreated=457), dict(key=dict(key, frame=18)), dict(key=dict(key, revision=2)),
                              dict(key=dict(key, present=81)), dict(right=102)):
                with self.subTest(submitted=submitted), self.assertRaisesRegex(ValueError, "authenticated submission"):
                    replay(original, original, submitted=submitted)
            for mapping in (dict(key=dict(key, present=81)), dict(processCreated=457),
                            dict(submitSha256="0" * 64)):
                with self.subTest(mapping=mapping), self.assertRaisesRegex(ValueError, "Submit-to-present"):
                    replay(original, original, mapping=mapping)
            largest = dict(key, present=2**32 - 1)
            self.assertEqual(replay(original, original, largest, reference_key=largest)["key"], largest)
            for present in (0, 2**32):
                out_of_range = dict(key, present=present)
                with self.subTest(present=present), self.assertRaisesRegex(ValueError, "frame differ"):
                    replay(original, original, out_of_range, reference_key=out_of_range)
            with self.assertRaisesRegex(ValueError, "independent observer receipt"):
                replay(original, original, mapping={"observer": {}})
            for observer_changes in (dict(pid=123), dict(priorPresent=80), dict(afterCopies=81)):
                with self.subTest(observer=observer_changes), self.assertRaisesRegex(ValueError, "observer custody or timing"):
                    replay(original, original, observer_changes=observer_changes)
            crossed = dict(left=[[2, 255, 19 - i, 255] for i in range(3)],
                           right=[[255, 2, 17 + i, 255] for i in range(3)])
            with self.assertRaisesRegex(ValueError, "wrong independent observer tag"):
                replay(original, original, observer_changes=dict(tags=crossed))
            flat = dict(left=left, right=left)
            with self.assertRaisesRegex(ValueError, "signed depth-dependent"):
                replay(flat, flat)


if __name__ == "__main__":
    unittest.main()
