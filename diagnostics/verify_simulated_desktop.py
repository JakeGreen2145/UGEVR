"""Correlate the three game-window samples with verified controller receipts."""
import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path

from PIL import Image, ImageChops, ImageStat
import yaml

if __package__:
    from .verify_simulated_launches import payload_hashes, require, verify_session
else:
    from verify_simulated_launches import payload_hashes, require, verify_session


def unity_screen_sizes(folder, *, expected_pairs=None):
    """Unity Screen values at stereo checkpoints, independent of Windows DPI."""
    counts = Counter()
    images = folder / "UnityVR-evidence"
    diagnostics = sorted(images.glob("capture-diagnostics-[0-9]*.json"))
    if expected_pairs is not None:
        captures = {path.name for path in images.glob("capture-[0-9]*.json")}
        require(len(captures) == expected_pairs and
                captures == {path.name.replace("capture-diagnostics-", "capture-", 1) for path in diagnostics},
                f"{folder.name}: screen diagnostics do not match stereo checkpoints")
    for path in diagnostics:
        record = json.loads(path.read_bytes())
        size = record["screenWidth"], record["screenHeight"]
        require(all(type(n) is int and n > 0 for n in size), f"Invalid Unity screen size at {path}")
        counts[size] += 1
    return [dict(size=size, captures=n) for size, n in sorted(counts.items())]


def desktop_samples(folder, session):
    samples = {}
    reference = None
    for name, receipt in (("active", "receipt.yaml"), ("disabled", "disabled.txt"), ("resumed", "resumed.txt")):
        record = yaml.safe_load((folder / receipt).read_bytes())
        status = yaml.safe_load((folder / f"desktop-{name}.yaml").read_bytes())
        enabled = name != "disabled"
        require(status["run_id"] == session["run"] and type(status["process_id"]) is int
                and status["process_id"] == session["pid"] and type(status["acknowledged_revision"]) is int
                and status.get("game_preset") == session["game_preset"]
                and status["acknowledged_revision"] == int(record["acknowledged_revision"]),
                f"{name}: window sample does not match session or revision")
        require(status["engine_ready"] is True and status["runtime_ready"] is True
                and status["rendering_active"] is enabled and not status["last_error"]
                and not status["initialization_error"]
                and status["gameplay_input_state"] == ("active" if enabled else "disabled"),
                f"{name}: unexpected rendering or input state")
        pairs = status["submitted_pairs"]
        require(type(pairs) is int and pairs >= int(record["submitted_pairs"])
                and (enabled or pairs == session["disabled"]), f"{name}: unexpected submission count")
        path = folder / f"desktop-{name}.png"
        with Image.open(path) as image:
            require(image.format == "PNG", f"{name}: expected PNG")
            rgb = image.convert("RGB")
        require(any(lo != hi for lo, hi in rgb.getextrema()), f"{name}: uniform window capture")
        if reference is None:
            reference = rgb
        require(rgb.size == reference.size, f"{name}: window dimensions changed")
        samples[name] = dict(size=rgb.size, submitted_pairs=pairs,
                             sha256=hashlib.sha256(path.read_bytes()).hexdigest(),
                             mean_absolute_rgb_delta=ImageStat.Stat(ImageChops.difference(reference, rgb)).mean)
    require(samples["active"]["submitted_pairs"] <= session["disabled"] <
            samples["resumed"]["submitted_pairs"], "Invalid desktop checkpoint sequence")
    return samples


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("sessions", type=Path, nargs="+")
    args = parser.parse_args()
    payload = payload_hashes(args.archive)
    reports = []
    for folder in args.sessions:
        session = verify_session(folder, payload)
        reports.append(dict(session=session["session"], pid=session["pid"], run=session["run"],
                            unity_screen_sizes=unity_screen_sizes(folder),
                            samples=desktop_samples(folder, session)))
    print(json.dumps(dict(scope="window evidence consistency only, inspect scene and UI visually",
                          sessions=reports), indent=2))
