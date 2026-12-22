"""Replay signed disparity from independently pinned full-eye geometry captures."""
import argparse
import hashlib
import json
from pathlib import Path

if __package__:
    from .compact_compound import has_recenter_hud
else:
    from compact_compound import has_recenter_hud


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
            and all(type(value) is int and 0 < value < 2**64 - 1 for value in key.values())
            and key["generation"] <= 254 and key["frame"] <= 250 and key["present"] < 2**32)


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


def _tag(key, eye, band):
    generation, frame = key["generation"], key["frame"]
    return (255, generation, frame + band, 255) if eye == "left" else (
        generation, 255, frame + 2 - band, 255)


def _observer(evidence, key, scene_pid):
    required = {"pid", "processCreated", "priorPresent", "afterCopies", "afterRead",
                "openingQpc", "closingQpc", "qpcFrequency", "tags"}
    if type(evidence) is not dict or set(evidence) != required:
        raise ValueError("missing independent observer receipt")
    numeric = required - {"tags"}
    if (any(type(evidence[field]) is not int or not 0 < evidence[field] < 2**64 - 1 for field in numeric)
            or evidence["pid"] >= 2**32 or evidence["pid"] == scene_pid
            or evidence["priorPresent"] >= key["present"]
            or evidence["afterCopies"] != key["present"] or evidence["afterRead"] != key["present"]
            or evidence["closingQpc"] < evidence["openingQpc"]
            or evidence["closingQpc"] - evidence["openingQpc"] > 5 * evidence["qpcFrequency"]):
        raise ValueError("invalid independent observer custody or timing")
    tags = evidence["tags"]
    if (type(tags) is not dict or set(tags) != {"left", "right"}
            or any(type(tags[eye]) is not list or len(tags[eye]) != 3 for eye in tags)):
        raise ValueError("missing independent observer tags")
    for eye in tags:
        for band, pixel in enumerate(tags[eye]):
            if (type(pixel) is not list or any(type(v) is not int for v in pixel)
                    or pixel != list(_tag(key, eye, band))):
                raise ValueError("wrong independent observer tag")


def _verify_tags(image, width, height, key, eye):
    for band in range(3):
        column = (2 * band + 1) * width // 6
        offset = (height // 2 * width + column) * 4
        if image[offset:offset + 4] != bytes(_tag(key, eye, band)):
            raise ValueError("wrong in-image frame or eye tag: " + eye)


def verify(root, capture_sha256, reference_sha256, submit_sha256, present_sha256, *, require_hud=False, eye_root=None):
    """Check geometry only. Reference projections need an independent producer."""
    root = Path(root)
    eye_root = root if eye_root is None else Path(eye_root)
    capture = json.loads(_read(root / "capture.json", capture_sha256, 4096), object_pairs_hook=_fields)
    reference = json.loads(_read(root / "reference.json", reference_sha256, 4096), object_pairs_hook=_fields)
    submit = json.loads(_read(root / "submit.json", submit_sha256, 4096), object_pairs_hook=_fields)
    mapping = json.loads(_read(root / "present.json", present_sha256, 4096), object_pairs_hook=_fields)
    if (type(capture) is not dict or type(reference) is not dict or
            set(capture) != {"key", "pid", "processCreated", "width", "height", "eyes", "formats", "storage", "afterCopies", "afterRead"} or
            set(reference) != {"key", "width", "height", "projected", "formats"} or
            not _key(capture["key"]) or capture["key"] != reference["key"] or
            not _key(reference["key"])):
        raise ValueError("geometry capture and independent projection frame differ")
    pid, created = capture["pid"], capture["processCreated"]
    submit_key = {name: value for name, value in capture["key"].items() if name != "present"}
    if (type(pid) is not int or not 0 < pid < 2**32 or
            type(created) is not int or not 0 < created < 2**64 - 1 or type(submit) is not dict or
            set(submit) != {"key", "pid", "processCreated", "status", "left", "right"} or
            type(submit["pid"]) is not int or submit["pid"] != pid or
            type(submit["processCreated"]) is not int or submit["processCreated"] != created or
            type(submit["key"]) is not dict or submit["key"] != submit_key or
            any(type(v) is not int for v in submit["key"].values()) or submit["status"] != "Submitted" or
            any(type(submit[eye]) is not int or submit[eye] != 0 for eye in ("left", "right"))):
        raise ValueError("mirror capture differs from authenticated submission")
    if (type(mapping) is not dict or set(mapping) != {"key", "pid", "processCreated", "submitSha256", "observer"} or
            type(mapping["pid"]) is not int or mapping["pid"] != pid or
            type(mapping["processCreated"]) is not int or mapping["processCreated"] != created or
            not _key(mapping["key"]) or mapping["key"] != capture["key"] or mapping["submitSha256"] != submit_sha256):
        raise ValueError("mirror capture differs from independent Submit-to-present mapping")
    _observer(mapping["observer"], capture["key"], pid)
    if any(type(capture[name]) is not int or capture[name] != capture["key"]["present"]
           for name in ("afterCopies", "afterRead")):
        raise ValueError("mirror presentation changed during capture")
    width, height = capture["width"], capture["height"]
    if (type(width) is not int or type(height) is not int or not 6 <= width <= 2048 or
            not 4 <= height <= 2048 or (width, height) != (reference["width"], reference["height"])):
        raise ValueError("invalid geometry extent")
    formats = capture["formats"]
    if (capture["storage"] != "RGBA8" or type(formats) is not dict or
            set(formats) != {"left", "right"} or formats != reference["formats"] or
            any(type(value) is not int or value not in (28, 29, 87) for value in formats.values())):
        raise ValueError("invalid active mirror format")
    pins, projected = capture["eyes"], reference["projected"]
    if (type(pins) is not dict or type(projected) is not dict or
            set(pins) != {"left", "right"} or set(projected) != {"left", "right"}):
        raise ValueError("missing eye geometry")
    observed = {}
    for eye in ("left", "right"):
        count = width * height * 4
        image = _read(eye_root / (eye + ".rgba"), pins[eye], count)
        if len(image) != count:
            raise ValueError("incomplete eye geometry")
        _verify_tags(image, width, height, capture["key"], eye)
        if require_hud and not has_recenter_hud(image, width, height):
            raise ValueError("same-present recenter HUD missing from " + eye)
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
    return {"key": capture["key"], "pid": pid, "processCreated": created, "signedDisparityPx": disparity, "openVRQualified": False}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("--capture-sha256", required=True)
    parser.add_argument("--reference-sha256", required=True)
    parser.add_argument("--submit-sha256", required=True)
    parser.add_argument("--present-sha256", required=True)
    args = parser.parse_args()
    try:
        print(json.dumps(verify(args.root, args.capture_sha256, args.reference_sha256, args.submit_sha256, args.present_sha256)))
    except (OSError, ValueError) as error:
        parser.error(str(error))
