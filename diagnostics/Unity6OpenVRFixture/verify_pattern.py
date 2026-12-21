"""Independently verify the private producer's exact raw eye bytes."""
import argparse
import hashlib
import json
from pathlib import Path


def verify(root, pins):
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
    for name, rgba in (("left.rgba", (255, 0, marker, 255)), ("right.rgba", (0, 255, marker, 255))):
        if read(name, count * 4) != bytes(rgba) * count:
            raise ValueError("wrong producer pixels: " + name)
    return dict(frame=receipt["frame"], pixelsPerEye=count, evidence="v7-producer-readback",
                openVRQualified=False)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    for name in ("receipt", "left", "right"):
        parser.add_argument("--" + name + "-sha256", required=True)
    args = parser.parse_args()
    try:
        print(json.dumps(verify(args.root, {"producer.json": args.receipt_sha256,
                                               "left.rgba": args.left_sha256, "right.rgba": args.right_sha256})))
    except (OSError, ValueError) as error:
        parser.error(str(error))
