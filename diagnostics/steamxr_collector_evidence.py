"""Consume independent scene events and one final side-by-side surface.

No player, compositor or device API. Producer provenance is an external
prerequisite. This module never manufactures an IPC peer from a log line.
"""
from collections import Counter
from copy import deepcopy
import subprocess

from diagnostics import steamxr_evidence as xr


def sample_surface(surface, pitch):
    """Default unityvrtest viewports, top-down BGRA8. Copy both eyes from one immutable present."""
    xr.integer(pitch, 2048 * 4, 2048 * 4 + 4096)
    xr.require(type(surface) is bytes and pitch % 4 == 0 and len(surface) == pitch * 1024,
               "incomplete or mutable surface")
    # Cell centers at 0.35, 0.45, 0.55 and 0.65. Use integer arithmetic so
    # pixel selection doesn't depend on floating point rounding.
    centers = [1024 * n // 100 for n in (35, 45, 55, 65)]
    eyes = {"L": [], "R": []}
    for eye, offset in (("L", 0), ("R", 1024)):
        for y in centers:
            for x in centers:
                start = y * pitch + 4 * (x + offset)
                b, g, r, _ = surface[start:start + 4]
                eyes[eye].append([r, g, b])
    return eyes


def identify(projections, eyes):
    """Derive the frame from both grids without accepting a proposed frame index."""
    xr.require(type(projections) is list and 1 <= len(projections) <= 4096, "projection count")
    words = {}
    for eye in ("L", "R"):
        word = 0
        for rgb in eyes[eye]:
            xr.require(max(rgb) <= 32 or min(rgb) >= 223, "unreadable compositor cell")
            word = word * 2 + int(min(rgb) >= 223)
        words[eye] = word
    counts = Counter()
    matches = []
    last = None
    for key in projections:
        xr.check_key(key)
        if last:
            for field in ("run", "pid", "startTicks", "luid", "generation", "revision", "epoch"):
                xr.require(last[field] == key[field], "projection ownership changed")
            xr.require(last["frame"] < key["frame"] and
                       last["predictedDisplayTime"] < key["predictedDisplayTime"], "stale projection")
        last = key
        expected = {eye: xr.eye_word(key, eye) for eye in ("L", "R")}
        counts.update(expected.values())
        if expected == words:
            matches.append(key)
    xr.require(len(matches) == 1 and all(counts[w] == 1 for w in words.values()),
               "unsubmitted or ambiguous compositor frame")
    xr.check_visibility(matches[0], eyes)
    return matches[0]


class SceneCollector:
    """Single-use event sink. A malformed or missing event poisons the run."""
    ORDER = ("before", "spawn", "connected", "attached", "present", "submitted",
             "disconnected", "exit", "after", "complete")

    def __init__(self, run, server, compositor):
        xr.require(xr.process(server, "vrserver.exe") != xr.process(compositor, "vrcompositor.exe"),
                   "non-exclusive process identity")
        self.run = run
        self.trace = deepcopy(dict(server=server, compositor=compositor,
                                   checkpoints=[], connections=[]))
        self.last_tick = max(server["startTicks"], compositor["startTicks"])
        self.index = 0
        self.prefix = b""
        self.failed = False

    def observe(self, event, data=None):
        """Supply the actual byte snapshot only for a log checkpoint or present."""
        xr.require(not self.failed and self.index < len(self.ORDER), "closed scene collector")
        self.failed = True
        phase = self.ORDER[self.index]
        xr.exact(event["sequence"], self.index + 1, "observer sequence gap")
        xr.require(event["kind"] == phase, "unexpected scene event")
        ticks = xr.integer(event["ticks"])
        xr.require(ticks > self.last_tick, "observer clock reversal")
        self.last_tick = ticks
        trace = self.trace
        if phase in ("before", "attached", "submitted", "after", "complete"):
            xr.require(type(data) is bytes and 0 < len(data) <= 64 << 20 and
                       data.endswith(b"\n") and data.startswith(self.prefix), "changed log prefix")
            self.prefix = data
            if phase == "complete":
                xr.fields(event, "kind sequence ticks lostEvents selectionChanges servers")
                xr.exact(event["lostEvents"], 0, "observer gap")
                xr.exact(event["servers"], [trace["server"]], "second server")
                xr.exact(event["selectionChanges"], [], "selection changed")
                for field in ("lostEvents", "selectionChanges", "servers"):
                    trace[field] = deepcopy(event[field])
                xr.check_log(data, [p["bytes"] for p in trace["checkpoints"]],
                             trace["client"], subprocess.list2cmdline(trace["argv"][1:]))
            else:
                self._checkpoint(event, data)
        elif phase == "present":
            xr.fields(event, "kind sequence ticks compositor frameId luid format width height pitch sha256")
            xr.exact(event["compositor"], trace["compositor"], "foreign compositor")
            xr.exact([event["width"], event["height"], event["format"]],
                     [2048, 1024, "BGRA8"], "wrong display layout")
            self.frame_id = xr.integer(event["frameId"], 1, 2**64 - 1)
            self.luid = event["luid"]
            self.eyes = sample_surface(data, event["pitch"])
            xr.require(xr.digest(data) == event["sha256"], "changed presentation")
            self.presented = ticks
        else:
            xr.require(data is None, "unexpected payload")
            if phase == "spawn":
                xr.fields(event, "kind sequence ticks client argv selection layers")
                pid = xr.integer(event["client"]["pid"], 1, 2**31 - 1)
                xr.require(pid not in (trace["server"]["pid"], trace["compositor"]["pid"]),
                           "non-exclusive scene identity")
                xr.require(trace["checkpoints"][0]["ticks"] < xr.integer(event["client"]["startTicks"])
                           <= ticks, "stale scene process")
                for field in ("client", "argv", "selection", "layers"):
                    trace[field] = deepcopy(event[field])
            elif phase == "exit":
                xr.fields(event, "kind sequence ticks client exitCode")
                xr.exact(event["client"], trace["client"], "scene process changed")
                xr.exact(event["exitCode"], 0, "scene failure")
                trace.update(exited=ticks, exitCode=event["exitCode"])
            else:
                xr.fields(event, "kind sequence ticks client server channel")
                xr.exact(event["client"], trace["client"], "scene process changed")
                xr.exact(event["server"], trace["server"], "different IPC peer")
                if phase == "connected":
                    self.channel = xr.integer(event["channel"], 1, 2**64 - 1)
                    trace["open"] = ticks
                else:
                    xr.exact(event["channel"], self.channel, "different IPC connection")
                    trace["close"] = ticks
                    trace["connections"].append(dict(client=trace["client"], server=trace["server"],
                                                     open=trace["open"], close=ticks))
        self.index += 1
        self.failed = False

    def _checkpoint(self, event, data):
        xr.fields(event, "kind sequence ticks server compositor client images pathsSha256")
        phase = event["kind"]
        for role in ("server", "compositor", "client"):
            absent = role == "client" and phase in ("before", "after")
            xr.exact(event[role], None if absent else self.trace[role], "checkpoint process changed")
        points = self.trace["checkpoints"]
        if points:
            for field in ("images", "pathsSha256"):
                xr.exact(event[field], points[0][field], "checkpoint selection changed")
        point = deepcopy(event)
        del point["sequence"], point["kind"]
        point.update(phase=phase, bytes=len(data), sha256=xr.digest(data))
        points.append(point)

    def finish(self, projections):
        xr.require(not self.failed and self.index == len(self.ORDER), "incomplete observation")
        self.failed = True
        key = identify(projections, self.eyes)
        xr.exact(self.luid, key["luid"], "different presentation adapter")
        xr.require(key["run"] == self.run and all(
            key[field] == self.trace["client"][field] for field in ("pid", "startTicks")),
            "unrelated scene")
        visible = dict(key=key, compositor=self.trace["compositor"], source="compositor-stereo",
                       ticks=self.presented, eyes=self.eyes)
        return deepcopy(self.trace), deepcopy(visible)


def verify_collection(base, pins_sha256, journal_sha256, projections):
    """Reconstruct both receipts from a separately authenticated observer journal.

    projections must come from the route's full independently checked submission
    trace. Neither a player-supplied candidate index nor a screenshot is accepted.
    """
    journal = xr.document(xr.read(base / "observer.json", journal_sha256))
    xr.fields(journal, "run server compositor events")
    xr.require(journal["run"] == base.name and type(journal["events"]) is list and
               len(journal["events"]) == len(SceneCollector.ORDER), "wrong observer journal")
    collector = SceneCollector(base.name, journal["server"], journal["compositor"])
    pins = xr.document(xr.read(base / "pins.json", pins_sha256))
    raw = xr.read(base / xr.LOG, pins[xr.LOG], 64 << 20)
    for event in journal["events"]:
        phase = event["kind"]
        payload = None
        if phase in ("before", "attached", "submitted", "after", "complete"):
            length = xr.integer(event.pop("bytes"), 1, len(raw))
            payload = raw[:length]
            xr.require(xr.digest(payload) == event.pop("sha256") and
                       (phase != "complete" or length == len(raw)), "observer prefix mismatch")
        elif phase == "present":
            payload = xr.read(base / "present.bgra", event["sha256"], 12 << 20)
        collector.observe(event, payload)
    lineage, visible = collector.finish(projections)
    for name, derived in (("lineage.json", lineage), ("visibility.json", visible)):
        xr.exact(xr.document(xr.read(base / name, pins[name])), derived, "observer disagreement")
    result = xr.replay(base, pins_sha256)
    result.update(observerSha256=journal_sha256, compositorFrameId=collector.frame_id)
    return result
