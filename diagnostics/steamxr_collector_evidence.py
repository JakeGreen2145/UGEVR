"""Consume independent scene events and final side-by-side surfaces.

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
    return _identify(projections, eyes, None)


def _identify(projections, eyes, transition):
    # Keep both generations in the ambiguity check. Only the pinned adjacent
    # submissions can straddle the skipped LOCAL boundary.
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
            for field in ("run", "pid", "startTicks", "luid", "revision", "epoch"):
                xr.require(last[field] == key[field], "projection ownership changed")
            if last["generation"] != key["generation"]:
                xr.exact((last, key), transition, "projection ownership changed")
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

    RECOVERY_ORDER = ORDER[:ORDER.index("submitted")] + ("recovered",) + ORDER[ORDER.index("submitted"):]

    def __init__(self, run, server, compositor, *, transition=None):
        if transition is not None:
            old, new = transition
            xr.check_key(old)
            xr.check_key(new)
            xr.exact(new, dict(old, generation=old["generation"] + 1, frame=old["frame"] + 2,
                               predictedDisplayTime=new["predictedDisplayTime"]), "wrong LOCAL transition")
        self.transition = deepcopy(transition)
        self.order = self.ORDER if transition is None else self.RECOVERY_ORDER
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
        xr.require(not self.failed and self.index < len(self.order), "closed scene collector")
        self.failed = True
        phase = self.order[self.index]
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
        elif phase in ("present", "recovered"):
            xr.fields(event, "kind sequence ticks compositor frameId luid format width height pitch sha256")
            xr.exact(event["compositor"], trace["compositor"], "foreign compositor")
            xr.exact([event["width"], event["height"], event["format"]],
                     [2048, 1024, "BGRA8"], "wrong display layout")
            frame_id = xr.integer(event["frameId"], 1, 2**64 - 1)
            eyes = sample_surface(data, event["pitch"])
            xr.require(xr.digest(data) == event["sha256"], "changed presentation")
            if phase == "present":
                self.frame_id = frame_id
                self.luid = event["luid"]
                self.eyes = eyes
                self.presented = ticks
            else:
                xr.require(frame_id > self.frame_id, "stale compositor frame")
                xr.exact(event["luid"], self.luid, "changed presentation adapter")
                self.recovered_id = frame_id
                self.recovered_eyes = eyes
                self.recovered_ticks = ticks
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
        xr.require(not self.failed and self.index == len(self.order), "incomplete observation")
        self.failed = True
        key = _identify(projections, self.eyes, self.transition)
        if self.transition is not None:
            recovered = _identify(projections, self.recovered_eyes, self.transition)
            xr.exact((key, recovered), self.transition, "wrong recovery presentations")
        xr.exact(self.luid, key["luid"], "different presentation adapter")
        xr.require(key["run"] == self.run and all(
            key[field] == self.trace["client"][field] for field in ("pid", "startTicks")),
            "unrelated scene")
        visible = dict(key=key, compositor=self.trace["compositor"], source="compositor-stereo",
                       ticks=self.presented, eyes=self.eyes)
        return deepcopy(self.trace), deepcopy(visible)


def verify_collection(base, pins_sha256, journal_sha256, projections, *, recovery_sha256=None):
    """Reconstruct both receipts from a separately authenticated observer journal.

    projections must come from the route's full independently checked submission
    trace. Neither a player-supplied candidate index nor a screenshot is accepted.
    A recovery digest requires a second presentation in this same journal.
    """
    journal = xr.document(xr.read(base / "observer.json", journal_sha256))
    xr.fields(journal, "run server compositor events")
    pins = xr.document(xr.read(base / "pins.json", pins_sha256))
    transition = None
    if recovery_sha256 is not None:
        original = xr.document(xr.read(base / "submission.json", pins["submission.json"]))
        recovery = xr.document(xr.read(base / "recovery.json", recovery_sha256))
        resumed = recovery["resumed"]
        transition = (original["key"], resumed["frame"]["key"])
    collector = SceneCollector(base.name, journal["server"], journal["compositor"], transition=transition)
    xr.require(journal["run"] == base.name and type(journal["events"]) is list and
               len(journal["events"]) == len(collector.order), "wrong observer journal")
    raw = xr.read(base / xr.LOG, pins[xr.LOG], 64 << 20)
    for phase, event in zip(collector.order, journal["events"]):
        xr.require(event["kind"] == phase, "unexpected scene event")
        payload = None
        if phase in ("before", "attached", "submitted", "after", "complete"):
            length = xr.integer(event.pop("bytes"), 1, len(raw))
            payload = raw[:length]
            xr.require(xr.digest(payload) == event.pop("sha256") and
                       (phase != "complete" or length == len(raw)), "observer prefix mismatch")
        elif phase in ("present", "recovered"):
            payload = xr.read(base / (phase + ".bgra"), event["sha256"], 12 << 20)
        collector.observe(event, payload)
    lineage, visible = collector.finish(projections)
    for name, derived in (("lineage.json", lineage), ("visibility.json", visible)):
        xr.exact(xr.document(xr.read(base / name, pins[name])), derived, "observer disagreement")
    if transition is not None:
        history = xr.document(xr.read(base / "lifecycle.json", pins["lifecycle.json"]))
        ticks = collector.recovered_ticks
        xr.require(xr.integer(resumed["submitted"]) < ticks and
                   not any(resumed["submitted"] < row["ticks"] <= ticks for row in history["events"]),
                   "recovered presentation outside visible interval")
    result = xr.replay(base, pins_sha256, recovery_sha256=recovery_sha256)
    if transition is not None:
        result.update(recoveredCompositorFrameId=collector.recovered_id,
                      recoveredPresentationTicks=collector.recovered_ticks)
    result.update(observerSha256=journal_sha256, compositorFrameId=collector.frame_id)
    return result


def _check_cycle(cycle, row, previous, submit, graphics, transitions, boundary):
    """Return whether this end contributes a projection to the grid search."""
    xr.fields(cycle, "key outcome events")
    key, events = row["key"], cycle["events"]
    xr.exact(cycle["key"], key, "different cycle key")
    xr.require(type(events) is list and events and type(events[0]) is dict, "missing cycle wait")
    wait = xr.integer(events[0]["ticks"])
    xr.require(not any(wait <= tick <= row["ticks"] for tick in transitions),
               "transition during frame cycle")
    if cycle["outcome"] == "Skipped":
        # Only the LOCAL boundary can suppress a renderable prediction.
        end = xr.check_empty_frame(events, submit["session"], key["predictedDisplayTime"],
                                   previous, should_render=boundary, label="skip")
        xr.exact(end, row["ticks"], "different skip end")
        return False
    xr.require(not boundary and cycle["outcome"] == "Submitted", "unexpected cycle outcome")
    current = dict(submit, key=key, submitted=row["ticks"])
    xr.check_frame(dict(key=key, events=events), current, graphics, previous)
    return True


def _check_image_series(packet, cycles_sha256, cycles, submit, graphics, selected, formats, recovery):
    """One serial image owner per projected cycle, no image calls on skips."""
    xr.fields(packet, "frameCyclesSha256 lostEvents images")
    xr.exact(packet["frameCyclesSha256"], cycles_sha256, "different cycle packet")
    xr.exact(packet["lostEvents"], 0, "image event loss")
    images = packet["images"]
    xr.require(type(images) is list and len(images) == len(cycles), "image cycle count")
    descriptors = {}
    targets = set()
    writes = 0
    for image, cycle in zip(images, cycles):
        key = cycle["key"]
        if cycle["outcome"] == "Skipped":
            xr.exact(image, dict(key=key, events=[]), "image work on skipped frame")
            continue
        xr.fields(image, "key events projection transfer resources")
        xr.exact(image["key"], key, "different image cycle")
        color = dict(key=key, chain=selected["chain"], events=image["events"], projection=image["projection"])
        current = dict(submit, key=key)
        xr.check_color(color, cycle, current, graphics)
        xr.check_transfer(image, current, color, formats["create"]["format"], formats.get("gammaScene") is True)

        # Match each detailed observation, even when another image
        # index or source pair would also be legal.
        if key == submit["key"]:
            original = (selected, formats)
        elif recovery is not None and key == recovery["resumed"]["frame"]["key"]:
            original = (recovery["resumed"]["color"], recovery["resumed"]["formats"])
        else:
            original = None
        if original is not None:
            xr.exact(color, original[0], "different witnessed color")
            for field in ("transfer", "resources"):
                xr.exact(image[field], original[1][field], "different witnessed " + field)

        # Cycle order and the locate-to-end bounds above establish that
        # each prior release preceded the next acquisition, even on reuse.
        write = image["resources"]["write"]
        for role in ("left", "right", "target"):
            desc = write[role]
            known = descriptors.setdefault(desc["texture"], desc)
            xr.exact(desc, known, "changed texture descriptor")
        targets.add(write["target"]["texture"])
        writes += 1
    return dict(stereoWrites=writes, distinctTargets=len(targets))


def _check_render_series(packet, images_sha256, images, cycles, selected, recovery):
    """Join the borrowed Render arguments and return to the locate, copy and projection."""
    xr.fields(packet, "imageSeriesSha256 lostEvents renders")
    xr.exact(packet["imageSeriesSha256"], images_sha256, "different image series")
    xr.exact(packet["lostEvents"], 0, "render event loss")
    renders = packet["renders"]
    xr.require(type(renders) is list and len(renders) == len(cycles), "render cycle count")
    count = 0
    for record, image, cycle in zip(renders, images["images"], cycles):
        key = cycle["key"]
        if cycle["outcome"] == "Skipped":
            xr.exact(record, dict(key=key, calls=[]), "render on skipped cycle")
            continue
        xr.fields(record, "key located projected calls")
        views = {name: record[name] for name in ("key", "located", "projected")}
        xr.check_views(views, cycle)
        if key == selected["key"]:
            xr.exact(views, selected, "different selected views")
        if recovery is not None and key == recovery["resumed"]["frame"]["key"]:
            xr.exact(views, recovery["resumed"]["views"], "different resumed views")

        calls = record["calls"]
        xr.require(type(calls) is list and len(calls) == 1 and type(calls[0]) is dict, "render call count")
        tick = xr.integer(calls[0]["ticks"])
        _, wait, write, _ = image["events"]
        xr.require(wait["ticks"] < tick < write["ticks"], "render outside image wait and write")
        # Frame carries the logical number, generation and display time.
        # The enclosing cycle supplies the session and process identity.
        frame = dict(generation=key["generation"], number=key["frame"], displayTime=key["predictedDisplayTime"])
        xr.exact(calls[0], dict(call="StereoSource::Render", ticks=tick, frame=frame,
                                views=views["located"]["views"], eyes=image["resources"]["producer"]["eyes"]),
                 "different render arguments or return")
        count += 1
    return count


def verify_d3d11_trace(base, *, pins_sha256, journal_sha256, trace_sha256,
                       first_frame, last_frame, recovery_sha256=None, cycles_sha256=None,
                       images_sha256=None, renders_sha256=None):
    """Derive candidates from every end call in an independently bounded D3D11 run."""
    first = xr.integer(first_frame, 1, 2**64 - 1)
    last = xr.integer(last_frame, first, 2**64 - 1)
    xr.require(last - first < 4096, "end trace range")
    trace = xr.document(xr.read(base / "end-frames.json", trace_sha256, 4 << 20))
    xr.fields(trace, "pinsSha256 journalSha256 recoverySha256 lostEvents begin end calls")
    xr.exact(trace["pinsSha256"], pins_sha256, "different session pins")
    xr.exact(trace["journalSha256"], journal_sha256, "different observer")
    xr.exact(trace["recoverySha256"], recovery_sha256, "different recovery trace")
    xr.exact(trace["lostEvents"], 0, "end trace event loss")
    calls = trace["calls"]
    xr.require(type(calls) is list and len(calls) == last - first + 1, "end trace count")
    pins = xr.document(xr.read(base / "pins.json", pins_sha256))

    def retained(name):
        return xr.document(xr.read(base / name, pins[name]))

    submit = retained("submission.json")
    xr.exact(submit["api"], "d3d11", "wrong end trace route")
    history = retained("lifecycle.json")["events"]
    # The full replay below checks the session state machine. Its first
    # VISIBLE and final SYNCHRONIZED bracket this fixture's end calls.
    xr.require(type(history) is list and len(history) >= 8, "short session history")
    xr.exact(trace["begin"], history[2], "different session begin")
    xr.exact(trace["end"], history[-1], "different session end")
    previous = xr.integer(history[4]["ticks"])
    stop = xr.integer(history[-3]["ticks"])
    selected = submit["key"]
    number = selected["frame"]
    selected_frame = retained("frame.json")
    wait = selected_frame["events"][0]["ticks"]
    changes = retained("space.json")["changes"]
    recovery = None
    if recovery_sha256 is not None:
        recovery = xr.document(xr.read(base / "recovery.json", recovery_sha256))
        xr.require(type(recovery) is dict, "recovery record")
    final_witness = number if recovery is None else number + 2
    xr.require(first <= number and final_witness <= last, "witness outside trace")

    cycles = None
    if cycles_sha256 is not None:
        packet = xr.document(xr.read(base / "frame-cycles.json", cycles_sha256, 8 << 20))
        xr.fields(packet, "endFramesSha256 lostEvents cycles")
        xr.exact(packet["endFramesSha256"], trace_sha256, "different end trace")
        xr.exact(packet["lostEvents"], 0, "cycle event loss")
        cycles = packet["cycles"]
        xr.require(type(cycles) is list and len(cycles) == len(calls), "frame cycle count")
        graphics = retained("graphics.json")
        transitions = [xr.integer(event["ticks"]) for event in history + changes]

    projections = []
    prediction = 0
    for index, row in enumerate(calls, first):
        tick = xr.integer(row["ticks"])
        xr.require(previous < tick < stop and (index >= number or tick < wait), "end trace order")
        key = row["key"]
        xr.check_key(key)
        display = key["predictedDisplayTime"]
        xr.require(prediction < display, "end trace display order")
        prediction = display
        # A stale request does not consume a frame. The boundary consumes
        # exactly one, with no projection and no candidate grid.
        skip = recovery is not None and index == number + 1
        advanced = recovery is not None and index > number + 1
        generation = selected["generation"] + int(advanced)
        xr.exact(key, dict(selected, frame=index, generation=generation, predictedDisplayTime=display),
                 "end trace identity")
        if index == number:
            xr.exact(key, selected, "different selected prediction")
            xr.exact(tick, submit["submitted"], "different selected end")
        elif skip:
            boundary = recovery["boundary"]
            xr.exact(key, boundary["key"], "different skipped prediction")
            xr.exact(tick, boundary["events"][-1]["ticks"], "different skipped end")
        elif advanced and index == number + 2:
            resumed = recovery["resumed"]
            xr.exact(key, resumed["frame"]["key"], "different resumed prediction")
            xr.exact(tick, resumed["submitted"], "different resumed end")
        elif changes and not advanced:
            xr.require(display < changes[0]["changeTime"], "unhandled LOCAL boundary")
        project = not skip
        if cycles is not None:
            cycle = cycles[index - first]
            project = _check_cycle(cycle, row, previous, submit, graphics, transitions, skip)
            if index == number:
                xr.exact(cycle, dict(selected_frame, outcome="Submitted"), "different selected cycle")
            elif skip:
                xr.exact(cycle, recovery["boundary"], "different boundary cycle")
            elif advanced and index == number + 2:
                xr.exact(cycle, dict(recovery["resumed"]["frame"], outcome="Submitted"),
                         "different resumed cycle")
        previous = tick
        layers = []
        if project:
            layers.append(dict(space=submit["space"], swapchain=submit["projection"]["swapchain"],
                               slices=[0, 1], type="PROJECTION"))
        xr.exact(row, dict(call="xrEndFrame", session=submit["session"], key=key, ticks=tick,
                           result=0, displayTime=display, blend="OPAQUE", layers=layers), "end trace call")
        if project:
            projections.append(key)

    image_result = {}
    if images_sha256 is not None:
        xr.require(cycles is not None, "image series requires frame cycles")
        images = xr.document(xr.read(base / "image-series.json", images_sha256, 16 << 20))
        image_result = _check_image_series(images, cycles_sha256, cycles, submit, graphics,
                                           retained("color.json"), retained("formats.json"), recovery)
        image_result["imageSeriesSha256"] = images_sha256
    if renders_sha256 is not None:
        xr.require(images_sha256 is not None, "render series requires image series")
        renders = xr.document(xr.read(base / "render-series.json", renders_sha256, 16 << 20))
        count = _check_render_series(renders, images_sha256, images, cycles, retained("views.json"), recovery)
        image_result.update(renderSeriesSha256=renders_sha256, stereoRenders=count)
    result = verify_collection(base, pins_sha256, journal_sha256, projections,
                               recovery_sha256=recovery_sha256)
    if cycles is not None:
        skipped = len(calls) - len(projections)
        result.update(frameCyclesSha256=cycles_sha256, runtimeSkips=skipped - int(recovery is not None))
    return dict(result, endFramesSha256=trace_sha256, endFrameCount=len(calls),
                projectionCount=len(projections), **image_result)
