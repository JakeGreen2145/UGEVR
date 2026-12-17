"""Summarize one fixed-viewpoint window of optional D3D11 stereo timestamps."""
import argparse
import json
import math
from pathlib import Path
import re
from statistics import median


def summarize(lines):
    samples = []
    for line in lines:
        match = re.fullmatch(r".*EYE_GPU generation=(\d+) frame=(\d+) leftSceneMs=(\S+) leftUiMs=(\S+) "
                             r"rightSceneMs=(\S+) rightUiMs=(\S+)", line.strip())
        if not match:
            raise ValueError("Expected a complete eye timing record")
        generation, frame = map(int, match.groups()[:2])
        values = list(map(float, match.groups()[2:]))
        if (not generation or not frame or frame % 15 or
                any(not math.isfinite(v) or v < 0 for v in values) or
                (samples and (generation != samples[-1][0] or frame <= samples[-1][1]))):
            raise ValueError("Invalid or unordered GPU timing window")
        samples.append((generation, frame, *values))
    if not samples:
        raise ValueError("Empty GPU timing window")
    totals = [sum(row[2:]) for row in samples]
    return dict(generation=samples[0][0], first_frame=samples[0][1], last_frame=samples[-1][1],
                samples=len(samples), skipped_slots=(samples[-1][1]-samples[0][1])//15+1-len(samples),
                scene_median_ms=median(row[2]+row[4] for row in samples),
                ui_median_ms=median(row[3]+row[5] for row in samples),
                combined_median_ms=median(totals), over_90hz_budget=sum(t > 1000/90 for t in totals))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("window", type=Path)
    print(json.dumps(summarize(parser.parse_args().window.read_text(encoding="ascii").splitlines()), indent=2))
