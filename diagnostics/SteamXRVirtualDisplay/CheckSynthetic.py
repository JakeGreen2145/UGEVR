"""One synthetic raster and independently computed expected v5 keys only."""
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from diagnostics.steamxr_collector_evidence import identify, sample_surface


def main():
    keys = [dict(run="openvr-" + "1"*32, pid=123, startTicks=456, generation=7, revision=1,
                 epoch=9, frame=n, predictedDisplayTime=n*100, luid="0123456789abcdef")
            for n in range(1, 49)]
    eyes = sample_surface(Path("synthetic.bgra").read_bytes(), 8192)
    if identify(keys, eyes) != keys[-1]:
        raise ValueError("wrong synthetic application frame")
    for candidates, pixels in ((keys[:-1], eyes), (keys, {"L": eyes["R"], "R": eyes["L"]})):
        try:
            identify(candidates, pixels)
        except ValueError:
            continue
        raise ValueError("missing frame or eye swap passed")
    print("PASS synthetic frame 48 of 48, missing submission and swapped eyes refused")


if __name__ == "__main__":
    main()
