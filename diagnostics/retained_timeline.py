"""Build a standalone local HTML viewer for retained simulator smoke sessions."""
import argparse
from dataclasses import dataclass
import json
import math
from pathlib import Path
import re
import stat

import yaml

if __package__:
    from .measure_simulated_eyes import correlated_captures
    from .support_bundle import load_report, local_stat, read_local, session_records
    from .verify_simulated_gameplay import audit_timeline_snapshot, timing_sample
else:
    from measure_simulated_eyes import correlated_captures
    from support_bundle import load_report, local_stat, read_local, session_records
    from verify_simulated_gameplay import audit_timeline_snapshot, timing_sample


@dataclass(frozen=True)
class Capture:
    name: str
    raw: bytes

    @property
    def stem(self):
        return self.name[:-5]

    def read_bytes(self):
        return self.raw


def counter(value):
    return value if type(value) is int and 0 <= value < 2**53 else None


def vector(value, size):
    if isinstance(value, list) and len(value) == size and all(
            type(n) in (float, int) and abs(n) <= 1e12 and math.isfinite(n) for n in value):
        return value
    return None


def capture_rows(root, folder, receipt, snapshot):
    images = folder / "UnityVR-evidence"
    try:
        if not stat.S_ISDIR(local_stat(root, images).st_mode):
            raise ValueError("Expected a capture evidence directory")
    except FileNotFoundError:
        return [], "No capture metadata retained."
    files = sorted(p for p in images.glob("capture-*.json") if re.fullmatch("capture-[0-9]+.json", p.name))
    if len(files) > 128:
        raise ValueError("Capture count exceeds viewer limit")
    sources = [Capture(p.name, read_local(root, p)) for p in files]
    try:
        captures = list(correlated_captures(sources, receipt, snapshot))
    except (ValueError, TypeError, KeyError, AttributeError):
        return [], "Capture identity, order or metadata failed validation. Captures withheld."
    rows = []
    seen = set()
    for source, data in captures:
        frame, generation = counter(data.get("vrFrameId")), counter(data.get("generation"))
        key = generation, frame
        if (None in key or key in seen or counter(data.get("frame")) is None or
                int(source.stem[8:]) != data["frame"]):
            return [], "Capture frame identifiers are ambiguous. Captures withheld."
        seen.add(key)
        position = vector(data.get("headPosition"), 3)
        rotation = vector(data.get("headRotation"), 4)
        c = data.get("correlation")
        ticks = counter(c["ticks"]) if c else None
        revision = counter(c["revision"]) if c else None
        if c and (ticks is None or revision is None):
            return [], "Capture clock or revision exceeds viewer limit. Captures withheld."
        requested, game = counter(data.get("poseRequestFrame")), counter(data.get("gameFrame"))
        flags = [] if c else ["uncorrelated"]
        if requested is not None and game is not None and data.get("earlyPose") is True and requested < game:
            flags.append("earlier Unity pose request")
        if not position or not rotation:
            flags.append("pose gap")
        rows.append(dict(source="Capture", generation=generation, frame=frame,
                         elapsedMs=1000*ticks/snapshot["ticks_per_second"] if c else None,
                         detail=dict(headPosition=position, headRotation=rotation,
                                     captureFrame=data["frame"], requestUnityFrame=requested,
                                     renderUnityFrame=game, ticks=ticks, revision=revision),
                         flags=flags))
    return rows, None if rows else "No capture metadata retained."


TIMINGS = {
    "PAIR_WALL": ("poseTexturesMs", "poseToTickMs", "prepareMs", "eyesMs",
                  "restoreMs", "submitTexturesMs", "ackMs"),
    "EYE_GPU": ("leftSceneMs", "leftUiMs", "rightSceneMs", "rightUiMs",
                "beforeEyesMs", "betweenEyesMs", "afterEyesMs"),
}
LOG_TIMING = re.compile(r"\b(PAIR_WALL|EYE_GPU) generation=([0-9]+) frame=([0-9]+) (.*)$")


def log_rows(root, folder):
    try:
        log = read_local(root, folder / "process-stdout.log", 8 * 1024 * 1024)
    except FileNotFoundError:
        return []
    rows = []
    seen = set()
    for line in log.decode("utf-8", errors="replace").splitlines():
        match = LOG_TIMING.search(line)
        if not match:
            continue
        kind, generation, frame, fields = match.groups()
        generation, frame = counter(int(generation)), counter(int(frame))
        key = kind, generation, frame
        values = dict.fromkeys(TIMINGS[kind])
        keys = set()
        for token in fields.split():
            name, _, value = token.partition("=")
            if name in values:
                valid = name not in keys and re.fullmatch(r"-?[0-9]+(?:\.[0-9]+)?", value)
                values[name] = float(value) if valid else None
                keys.add(name)
        flags = ["uncorrelated clock"]
        if key in seen:
            flags.append("repeated timing")
        if any(n is None or not 0 <= n <= 1e9 for n in values.values()):
            flags.append("timing gap")
        values = {k: n if n is not None and 0 <= n <= 1e9 else None for k, n in values.items()}
        seen.add(key)
        rows.append(dict(source="CPU wall" if kind == "PAIR_WALL" else "Eye GPU",
                         generation=generation, frame=frame, elapsedMs=None, detail=values, flags=flags))
        if len(rows) == 2048:
            break
    return rows


def compositor_rows(root, folder, pid):
    paths = [p for p in folder.glob("probe-smoke-*.json") if re.fullmatch("probe-smoke-[0-9]+.json", p.name)]
    if len(paths) > 128:
        raise ValueError("Probe count exceeds viewer limit")
    rows, seen = [], set()
    for path in sorted(paths, key=lambda p: int(p.stem.rsplit("-", 1)[1])):
        raw = read_local(root, path)
        flags = ["uncorrelated compositor index"]
        index = None
        try:
            probe = json.loads(raw)
            if not isinstance(probe, dict) or not isinstance(probe.get("timing"), dict):
                raise ValueError("Invalid compositor timing record")
            index = counter(probe["timing"].get("m_nFrameIndex"))
            if index is None or (seen and index <= max(seen)):
                raise ValueError("Invalid or stale compositor index")
            sample = timing_sample(probe, pid, seen, "probe")
        except (ValueError, TypeError, KeyError):
            flags.append("stale or repeated sample" if index is not None and seen and index <= max(seen)
                         else "missing or mismatched timing")
            sample = {}
        else:
            if not sample["usable"]:
                flags.append("zero timing")
            drops = counter(probe["timing"].get("m_nNumDroppedFrames"))
            sample["reportedDrops"] = drops
            if drops:
                flags.append("reported drops")
        rows.append(dict(source="Compositor", generation=None, frame=None, elapsedMs=None,
                         detail=sample, flags=flags))
    return rows


def collect(root, run):
    receipt, status = session_records(root, run, load_report(root, run))
    folder = root / run / "session"
    rows, notes = [], []
    snapshot = {}
    try:
        candidate = yaml.safe_load(read_local(root, folder / "injector-timeline.yaml", 65536))
        summary = audit_timeline_snapshot(folder, dict(run=receipt["run_id"], pid=status["process_id"]),
                                          status, candidate)
    except FileNotFoundError:
        notes.append("Timeline snapshot unavailable.")
    except (ValueError, TypeError, KeyError, AttributeError, yaml.YAMLError):
        notes.append("Stale or invalid timeline snapshot withheld.")
    else:
        snapshot = candidate
        notes.append(f"Event ring: {summary['total']} recorded, {summary['dropped']} overwritten, "
                     f"{summary['write_failures']} write failures. Event rows are checkpoints, not all frames.")
        for item in snapshot["events"]:
            rows.append(dict(source="Event", generation=item["generation"], frame=item["frame"],
                             elapsedMs=1000*item["ticks"]/snapshot["ticks_per_second"],
                             detail=dict(kind=item["kind"], sequence=item["sequence"],
                                         submittedPairs=item["submitted_pairs"], revision=item["revision"]),
                             flags=["exception"] if item["kind"] == "exception" else []))
    captures, note = capture_rows(root, folder, receipt, snapshot)
    rows.extend(captures)
    if note:
        notes.append(note)
    if captures:
        notes.append("Pose captures are sparse. Missing capture frames do not establish dropped frames.")
    timing = log_rows(root, folder)
    rows.extend(timing)
    for source in ("CPU wall", "Eye GPU"):
        if not any(r["source"] == source for r in timing):
            notes.append(f"{source} timing unavailable in retained stdout.")
    if len(timing) == 2048:
        notes.append("Limited to the first 2048 timing log rows.")
    probes = compositor_rows(root, folder, status["process_id"])
    rows.extend(probes)
    if not probes:
        notes.append("No compositor timing probes retained.")
    rows.sort(key=lambda r: (r["elapsedMs"] is None, r["elapsedMs"] or 0))
    return dict(run=run, notes=notes, rows=rows)


def render(runs):
    template = Path(__file__).with_suffix(".html").read_text(encoding="utf-8")
    data = json.dumps(runs, allow_nan=False).replace("<", "\\u003c")
    return template.replace("<!-- RUN_DATA -->", data)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--evidence", required=True, type=Path)
    parser.add_argument("--run", required=True, action="append")
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    try:
        runs = [collect(args.evidence.absolute(), run) for run in dict.fromkeys(args.run)]
        html = render(runs)
        with args.output.open("x", encoding="utf-8") as output:
            output.write(html)
    except (OSError, ValueError, TypeError, KeyError, AttributeError, yaml.YAMLError):
        parser.exit(2, "Unable to build timeline. Check smoke evidence and choose a fresh output file.\n")


if __name__ == "__main__":
    main()
