"""Replay signed disparity from independently pinned full-eye geometry captures."""
import hashlib
import json
from pathlib import Path


MARKERS = {"near": bytes((255, 0, 255, 255)), "far": bytes((0, 255, 255, 255))}


def _read(path, digest, limit):
    with path.open("rb") as stream:
        data = stream.read(limit + 1)
    if len(data) > limit or hashlib.sha256(data).hexdigest() != digest:
        raise ValueError("geometry artifact size or digest mismatch")
    return data


def _fields(pairs):
    fields = dict(pairs)
    if len(fields) != len(pairs):
        raise ValueError("duplicate geometry field")
    return fields


def _key(key):
    return (type(key) is dict and set(key) == {"generation", "frame", "revision", "present"}
            and all(type(value) is int and 0 < value < 2**64 - 1 for value in key.values()))


def _pair(points):
    return type(points) is list and len(points) == 2 and all(type(v) in (int, float) for v in points)


def _centers(data, width):
    sums = {name: [0, 0, 0] for name in MARKERS}
    colors = {color: sums[name] for name, color in MARKERS.items()}
    for pixel, offset in enumerate(range(0, len(data), 4)):
        total = colors.get(data[offset:offset + 4])
        if total is not None:
            total[0] += pixel % width
            total[1] += pixel // width
            total[2] += 1
    if any(count < 4 for _, _, count in sums.values()):
        raise ValueError("missing authored geometry marker")
    return {name: (x / size, y / size) for name, (x, y, size) in sums.items()}


def verify(root, capture_sha256, reference_sha256):
    """Check geometry only. Reference projections need an independent producer."""
    root = Path(root)
    capture = json.loads(_read(root / "capture.json", capture_sha256, 4096), object_pairs_hook=_fields)
    reference = json.loads(_read(root / "reference.json", reference_sha256, 4096), object_pairs_hook=_fields)
    if (type(capture) is not dict or type(reference) is not dict or
            set(capture) != {"key", "width", "height", "eyes"} or
            set(reference) != {"key", "width", "height", "projected"} or
            not _key(capture["key"]) or capture["key"] != reference["key"] or
            not _key(reference["key"])):
        raise ValueError("geometry capture and independent projection frame differ")
    width, height = capture["width"], capture["height"]
    if (type(width) is not int or type(height) is not int or not 4 <= width <= 2048 or
            not 4 <= height <= 2048 or (width, height) != (reference["width"], reference["height"])):
        raise ValueError("invalid geometry extent")
    pins, projected = capture["eyes"], reference["projected"]
    if (type(pins) is not dict or type(projected) is not dict or
            set(pins) != {"left", "right"} or set(projected) != {"left", "right"}):
        raise ValueError("missing eye geometry")
    observed = {}
    for eye in ("left", "right"):
        count = width * height * 4
        image = _read(root / (eye + ".rgba"), pins[eye], count)
        if len(image) != count:
            raise ValueError("incomplete eye geometry")
        observed[eye] = _centers(image, width)
        points = projected[eye]
        if type(points) is not dict or set(points) != set(MARKERS):
            raise ValueError("missing independent projected markers")
        for name, expected in points.items():
            if (not _pair(expected) or not (0 <= expected[0] < width and 0 <= expected[1] < height)
                    or max(abs(a - b) for a, b in zip(expected, observed[eye][name])) > 1):
                raise ValueError("observed eye geometry disagrees with projection")
    disparity = {name: observed["left"][name][0] - observed["right"][name][0] for name in MARKERS}
    if (not disparity["near"] > disparity["far"] + 1 or disparity["far"] < 1 or
            any(abs(observed["left"][name][1] - observed["right"][name][1]) > 1 for name in MARKERS)):
        raise ValueError("missing signed depth-dependent stereo disparity")
    return {"key": capture["key"], "signedDisparityPx": disparity, "openVRQualified": False}
