"""Independently verify the private producer's exact raw eye bytes."""
import argparse
import hashlib
import json
from pathlib import Path


def geometry_eye(generation, frame, eye):
    # Independent inverse projection: trace each pixel-center ray back to
    # the authored depth planes and test the world-space marker footprints.
    origin = (-1, 1)[eye] / 4
    points = ((.75, 2, (255, 0, 255, 255)), (-1.5, 4, (0, 255, 255, 255)))
    tags = {column: band for band, center in enumerate((10, 32, 53))
            for column in range(center - 1, center + 2)}
    pixels = bytearray()
    for row in range(64):
        for column in range(64):
            color = (0, 0, 0, 255)
            for y, depth, marker in points:
                x_at_depth = origin + (column + .5 - 32) * depth / 32
                y_at_depth = (32 - row - .5) * depth / 32
                if abs(x_at_depth) < depth / 32 and abs(y_at_depth - y) < depth / 32:
                    color = marker
            if row in (31, 32, 33) and column in tags:
                band = tags[column]
                color = ((generation, 255, frame + 2 - band, 255) if eye else
                         (255, generation, frame + band, 255))
            pixels.extend(color)
    return bytes(pixels)


def verify(root, pins, *, geometry=False):
    def read(name, limit):
        path = root / name
        with path.open("rb") as stream:
            data = stream.read(limit + 1)
        if len(data) > limit or hashlib.sha256(data).hexdigest() != pins[name]:
            raise ValueError("size or original digest mismatch: " + name)
        return data

    def fields(pairs):
        result = dict(pairs)
        if len(result) != len(pairs):
            raise ValueError("duplicate producer receipt field")
        return result

    receipt = json.loads(read("producer.json", 1024), object_pairs_hook=fields)
    names = {"generation", "frame", "revision", "fence", "completed"}
    if (type(receipt) is not dict or set(receipt) != names | {"drained"} or
            any(type(receipt[key]) is not int or not 0 < receipt[key] < 2**64 - 1 for key in names) or
            receipt["drained"] is not True or receipt["completed"] < receipt["fence"] or
            (receipt["frame"], receipt["revision"]) != (17, 1)):
        raise ValueError("wrong producer frame, fence or drain receipt")
    count = 64 * 64
    marker = receipt["frame"] % 251 + 1
    if geometry and receipt["generation"] > 254:
        raise ValueError("producer generation outside tag range")
    for eye, name in enumerate(("left.rgba", "right.rgba")):
        rgba = ((255, 0, marker, 255), (0, 255, marker, 255))[eye]
        expected = (geometry_eye(receipt["generation"], receipt["frame"], eye) if geometry
                    else bytes(rgba) * count)
        if read(name, count * 4) != expected:
            raise ValueError("wrong producer pixels: " + name)
    result = dict(frame=receipt["frame"], pixelsPerEye=count, evidence="v7-producer-readback",
                  openVRQualified=False)
    if geometry:
        result.update(evidence="v7-producer-stereo-geometry-readback",
                      signedDisparityPx={"near": 8, "far": 4})
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("--geometry", action="store_true")
    for name in ("receipt", "left", "right"):
        parser.add_argument("--" + name + "-sha256", required=True)
    args = parser.parse_args()
    try:
        print(json.dumps(verify(args.root, {"producer.json": args.receipt_sha256,
                                               "left.rgba": args.left_sha256, "right.rgba": args.right_sha256}, geometry=args.geometry)))
    except (OSError, ValueError) as error:
        parser.error(str(error))
