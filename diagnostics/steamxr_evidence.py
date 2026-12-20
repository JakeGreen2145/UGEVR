"""Replay a retained SteamVR scene witness. No OpenXR, OpenVR or live process calls."""
import argparse
import hashlib
import json
import math
import os
from pathlib import Path, PureWindowsPath
import re
import stat
import subprocess
import sys


VALVE = {
    "loader": "6e3d17b5ae139b964612acfdc1a188fc8823539f8ba0de2bc6693206dfa8ae3c",
    "manifest": "10469bd078bff1b81e106de79d7fad3b4803a7a540997c59e576daec70a1f984",
    "client": "d38e5417712412336e63205569811fd36af87a57b07e8a2882019c4beb738b67",
}
SIGNER = "ECFF2F423B725E9F2C3BAEAAB28A13BE6A2FBCBF"
ACTIVE = "Active HMD set to unityvrtest.unityvr-diagnostic-simulated-hmd-001"
LOG = r"logs\vrserver.txt"
FILES = {"inputs.json", "openvrpaths.vrpath", "lineage.json", "submission.json",
         "visibility.json", "graphics.json", "frame.json", "views.json", "color.json",
         "lifecycle.json", "space.json", "support.json", "formats.json", LOG}


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def fields(record, names):
    require(type(record) is dict and set(record) == set(names.split()), "unexpected receipt fields")


def exact(actual, expected, reason):
    # JSON booleans, integral floats and integers are different evidence.
    require(json.dumps(actual, sort_keys=True, allow_nan=False) ==
            json.dumps(expected, sort_keys=True, allow_nan=False), reason)


def integer(n, low=1, high=2**63 - 1):
    require(type(n) is int and low <= n <= high, "invalid integer")
    return n


def digest(data):
    return hashlib.sha256(data).hexdigest()


def unique(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, "duplicate JSON field")
        result[key] = value
    return result


def document(data):
    return json.loads(data.decode("utf-8-sig"), object_pairs_hook=unique)


def read(path, pin, limit=1024 * 1024):
    require(re.fullmatch(r"[A-Za-z]:", path.drive) and path.is_absolute() and
            ".." not in path.parts, "expected local absolute evidence path")
    for part in [*reversed(path.parents), path]:
        require(not part.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT,
                "redirected evidence")
    with path.open("rb") as stream:
        data = stream.read(limit + 1)
    require(0 < len(data) <= limit and digest(data) == pin, f"invalid evidence {path.name}")
    return data


def check_key(key):
    require(set(key) == set("run pid startTicks generation revision epoch frame "
                            "predictedDisplayTime luid".split()), "frame identity")
    require(re.fullmatch(r"openvr-[0-9a-f]{32}", key["run"]) and
            re.fullmatch(r"[0-9a-f]{16}", key["luid"]) and int(key["luid"], 16), "run or adapter")
    for field in ("startTicks", "predictedDisplayTime"):
        integer(key[field])
    for field in ("generation", "frame"):
        integer(key[field], 1, 2**64 - 1)
    for field in ("revision", "epoch"):
        integer(key[field], 0, 2**64 - 1)
    integer(key["pid"], 1, 2**31 - 1)


def eye_word(key, eye):
    label = f"{key['generation']}:{key['frame']}:{key['predictedDisplayTime']}:{eye}"
    return int(digest(label.encode("ascii"))[:4], 16)


def check_visibility(key, eyes):
    """Check compositor-side RGB8 samples, in top-left row-major order."""
    check_key(key)
    require(type(eyes) is dict and set(eyes) == {"L", "R"}, "missing eye")
    patterns = set()
    for eye, samples in eyes.items():
        word = eye_word(key, eye)
        require(word not in (0, 65535) and word not in patterns, "ambiguous stimulus")
        patterns.add(word)
        require(type(samples) is list and len(samples) == 16, "incomplete grid")
        for index, rgb in enumerate(samples):
            require(type(rgb) is list and len(rgb) == 3, "expected RGB8")
            expected = 255 if word & (0x8000 >> index) else 0
            for value in rgb:
                require(abs(integer(value, 0, 255) - expected) <= 32, f"{eye} cell {index}")


def process(identity, name):
    require(set(identity) == {"path", "sha256", "pid", "startTicks"}, "process fields")
    path = PureWindowsPath(identity["path"])
    require(re.fullmatch("[A-Za-z]:", path.drive) and path.is_absolute() and
            ".." not in path.parts and str(path) == identity["path"] and path.name == name and
            re.fullmatch("[a-f0-9]{64}", identity["sha256"]), "process image")
    integer(identity["startTicks"])
    return integer(identity["pid"], 1, 2**31 - 1)


def check_log(raw, offsets, client, args):
    """Fail closed on extra scene connects, interleaved ownership or foreign clears."""
    pid, exe = client["pid"], client["path"]
    name = PureWindowsPath(exe).stem
    app = f"system.generated.{name.lower()}.exe"
    connect = [
        f"New Connect message from {exe} (VRApplication_Scene) (Args: {args}) {pid} ",
        f"AppInfoManager.ProcessConnected BEGIN {pid} {exe} 1 {app}",
        f"SetApplicationPid appkey={app} pid={pid}, external transition",
        f"SetApplicationPid: Setting app {app} PID to {pid}",
        "AppInfoManager.ProcessConnected END",
    ]
    disconnect = [
        rf"Process {pid}: {name} disconnected \(Thread\(0x[0-9A-Fa-f]+/0x[0-9A-Fa-f]+\)",
        f"AppInfoManager.ProcessDisconnected processid={pid} eLaunchingApp=LaunchingApp_None",
        f"AppInfoManager.ProcessDisconnected: Clearing application {app} PID was {pid}",
        f"AppInfoManager.ProcessDisconnected: Clearing application {app} PID because {pid} has exited",
    ]
    before, attached, submitted, after = offsets
    require(before < attached <= submitted < after < len(raw), "log chronology")
    require(any(line.endswith(b" [Info] - " + ACTIVE.encode()) for line in raw[:before].splitlines()),
            "client before activation")
    events = [[], [], [], [], []]
    marker = re.compile(r"New\s+Connect|AppInfoManager\.Process(?:Connected|Disconnected)|"
                        r"SetApplicationPid|Clearing\s+application|Process\s+\d+:.*disconnected", re.I)
    prefix = re.compile(r"^[A-Za-z]{3} [A-Za-z]{3} [ 0-9]\d \d{4} \d\d:\d\d:\d\d\.\d{3} \[Info\] - ")
    for i, (lo, hi) in enumerate(zip([0] + offsets, offsets + [len(raw)])):
        for line in raw[lo:hi].decode("utf-8").split("\n"):
            if not marker.search(line):
                continue
            match = prefix.match(line)
            require(match, "malformed client event")
            body = line[match.end():].removesuffix("\r")
            # Runtime helpers can start before the baseline or exit after the scene.
            if i in (0, 4) and not re.search(
                    rf"\b{pid}\b|{re.escape(name)}|VRApplication_Scene", body, re.I):
                continue
            events[i].append(body)
    require(events[:3] == [[], connect, []] and not events[4], "ambiguous scene connection")
    require(len(events[3]) == 4 and re.fullmatch(disconnect[0], events[3][0]) and
            events[3][1:] == disconnect[1:], "ambiguous scene disconnect")


def inventory(base, server, runtime, driver, sha):
    audit = Path(__file__).resolve().parents[1] / "scripts/Assert-SteamVRDriverInventory.ps1"
    shell = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    subprocess.run([str(shell), "-NoProfile", "-NonInteractive", "-File", str(audit),
                    "-Log", str(base / LOG), "-ServerPid", str(server["pid"]),
                    "-Config", str(base / "config"), "-Runtime", str(runtime), "-Driver", driver,
                    "-ExpectedSha256", sha, "-RequireExit"], stdout=subprocess.DEVNULL,
                   check=True, timeout=30)


def check_support(record, submit, opened, requirements, chain):
    """Replay InstanceCore's default stereo selection before the graphics query."""
    fields(record, "key events")
    exact(record["key"], submit["key"], "different support frame")
    events = record["events"]
    require(type(events) is list and len(events) == 6, "support event count")
    previous = opened
    for row in events:
        require(type(row) is dict, "support event")
        tick = integer(row.get("ticks"))
        require(previous < tick < requirements, "support event order")
        previous = tick

    stereo = "PRIMARY_STEREO"

    def observed(row, call, **details):
        exact(row, dict(call=call, systemId=submit["systemId"], ticks=row["ticks"],
                        result=0, **details), "support evidence for " + call)

    def enumeration(query, data, call, wanted, **scope):
        capacity = integer(query.get("count"), 1, 65536)
        observed(query, call, capacity=0, count=capacity, **scope)
        count = integer(data.get("count"), 1, capacity)
        values = data.get("values")
        require(type(values) is list and len(values) == count and
                all(type(v) is str and v for v in values) and wanted in values,
                "missing support for " + wanted)
        observed(data, call, capacity=capacity, count=count, values=values, **scope)

    system, configs, types, views, modes, blends = events
    observed(system, "xrGetSystem", formFactor="HEAD_MOUNTED_DISPLAY")
    enumeration(configs, types, "xrEnumerateViewConfigurations", stereo)
    eyes = views.get("eyes")
    require(type(eyes) is list and len(eyes) == 2, "support view count")
    observed(views, "xrEnumerateViewConfigurationViews", configuration=stereo,
             capacity=2, count=2, eyes=eyes)
    # Both graphics backends cap each axis independently at the D3D limit.
    extent = [16384, 16384]
    for eye in eyes:
        fields(eye, "recommended maximum")
        for triple in eye.values():
            require(type(triple) is list and len(triple) == 3, "view limits")
        for i, (recommended, maximum) in enumerate(zip(eye["recommended"], eye["maximum"])):
            integer(recommended, 1, integer(maximum, 1, 2**32 - 1))
            if i < 2:
                extent[i] = min(extent[i], recommended)
    enumeration(modes, blends, "xrEnumerateEnvironmentBlendModes", "OPAQUE", configuration=stereo)
    exact(chain["extent"], extent, "unsupported stereo extent")


def check_graphics(record, submit, opened):
    """Join observed requirements to the actual session binding, before frame replay."""
    fields(record, "run client runtime generation session requirements binding")
    key = submit["key"]
    for name, expected in (("run", key["run"]), ("generation", key["generation"]),
                           ("client", submit["client"]), ("runtime", submit["runtime"])):
        exact(record[name], expected, "graphics owner mismatch")
    query, binding = record["requirements"], record["binding"]
    fields(query, "call result ticks systemId luid minimum")
    fields(binding, "api ticks systemId luid level device queue")
    api = submit["api"]
    call = {"d3d11": "xrGetD3D11GraphicsRequirementsKHR",
            "d3d12": "xrGetD3D12GraphicsRequirementsKHR"}[api]
    exact(query["call"], call, "graphics query")
    exact(query["result"], 0, "graphics result")
    exact(binding["api"], api, "graphics binding type")
    system = integer(submit["systemId"], 1, 2**64 - 1)
    exact(query["systemId"], system, "graphics query system")
    exact(binding["systemId"], system, "graphics binding system")
    require(integer(opened) < integer(query["ticks"]) < integer(binding["ticks"])
            <= integer(submit["created"]), "graphics chronology")
    exact(query["luid"], key["luid"], "required adapter")
    exact(binding["luid"], key["luid"], "bound adapter")
    levels = (0xa000, 0xa100, 0xb000, 0xb100, 0xc000, 0xc100, 0xc200)
    minimum, level = integer(query["minimum"]), integer(binding["level"])
    require(minimum in levels and level in levels and level >= minimum and
            (api == "d3d11" or minimum >= 0xb000), "graphics feature level")
    device = integer(binding["device"], 1, 2**64 - 1)
    exact(binding["queue"], None if api == "d3d11" else
          {"type": "DIRECT", "owner": device, "nodes": 1, "removedReason": 0},
          "graphics queue or device")
    return call


def check_lifecycle(record, submit, frame, witnessed, focus_change):
    """One uninterrupted visible interval, bounded by READY and STOPPING."""
    fields(record, "key lostEvents events")
    exact(record["key"], frame["key"], "different lifecycle frame")
    exact(record["lostEvents"], 0, "session event loss")
    events = record["events"]
    require(type(events) is list and all(type(row) is dict for row in events),
            "session history")

    # Hold the selected state through its presentation. Only an explicit
    # recovery observation can change focus before the next wait.
    focused = submit["projection"]["state"] == "FOCUSED"
    before = [dict(state="IDLE"), dict(state="READY"),
              dict(call="xrBeginSession", configuration="PRIMARY_STEREO", result=0),
              dict(state="SYNCHRONIZED"), dict(state="VISIBLE")]
    after = [dict(state="SYNCHRONIZED"), dict(state="STOPPING"),
             dict(call="xrEndSession", result=0)]
    if focused:
        before.append(dict(state="FOCUSED"))
        after.insert(0, dict(state="VISIBLE"))
    if focus_change is not None:
        require(submit["api"] == "d3d11", "session focus route")
        # A focused client can drop to visible early. A newly focused
        # client must return to visible again before shutdown.
        if not focused:
            after[:0] = [dict(state="FOCUSED"), dict(state="VISIBLE")]
    if submit["api"] == "d3d12":
        after.insert(0, dict(call="xrRequestExitSession", result=0))
    require(len(events) == len(before) + len(after), "session history length")
    if focus_change is not None:
        exact(events[len(before)], focus_change, "session focus disagreement")
    for rows, expected, previous, limit in (
        (events[:len(before)], before, submit["created"], frame["events"][0]["ticks"]),
        (events[len(before):], after, witnessed, submit["destroyed"]),
    ):
        for row, detail in zip(rows, expected):
            tick = integer(row.get("ticks"))
            require(previous < tick < limit, "session event order")
            exact(row, dict(session=submit["session"], ticks=tick, **detail),
                  "session transition")
            previous = tick


def check_frame(frame, submit, graphics, attached):
    """Join one normalized frame to the original session creation observation."""
    fields(frame, "key events")
    key = submit["key"]
    exact(frame["key"], key, "different native frame")
    session = integer(graphics["session"], 1, 2**64 - 1)
    exact(submit["session"], session, "different created session")
    space = integer(submit["space"], 1, 2**64 - 1)
    time = key["predictedDisplayTime"]
    events = frame["events"]
    expected = (
        ("xrWaitFrame", dict(predictedDisplayTime=time, shouldRender=True)),
        ("xrBeginFrame", {}),
        ("xrLocateViews", dict(displayTime=time, space=space, configuration="PRIMARY_STEREO",
                               viewCount=2, orientationValid=True, positionValid=True)),
        ("xrEndFrame", dict(displayTime=time, space=space, projectionSlices=[0, 1])),
    )
    require(type(events) is list and len(events) == len(expected), "frame event count")
    previous = attached
    for event, (call, details) in zip(events, expected):
        require(type(event) is dict, "frame event")
        tick = integer(event.get("ticks"))
        require(previous < tick, "frame event order")
        exact(event, dict(call=call, result=0, session=session, ticks=tick, **details),
              "frame evidence for " + call)
        previous = tick
    exact(previous, submit["submitted"], "end frame timestamp")


def check_space(record, submit, frame, chain, lifecycle):
    """Join the LOCAL lifetime to the serial hosts' setup, selected frame and teardown."""
    fields(record, "key create changes destroy")
    exact(record["key"], frame["key"], "different reference frame")
    owner = dict(session=submit["session"], space=submit["space"])
    create, destroy = record["create"], record["destroy"]
    fields(create, "call session space ticks result type position orientation")
    fields(destroy, "call session space ticks result")
    start, stop = integer(create["ticks"]), integer(destroy["ticks"])
    exact(create, dict(**owner, call="xrCreateReferenceSpace", ticks=start, result=0,
                       type="LOCAL", position=[0, 0, 0], orientation=[0, 0, 0, 1]),
          "LOCAL creation")
    exact(destroy, dict(**owner, call="xrDestroySpace", ticks=stop, result=0), "LOCAL destruction")
    states = lifecycle["events"]
    require(submit["created"] < start < chain["created"] < states[0]["ticks"] and
            states[-1]["ticks"] < chain["destroyed"] < stop < submit["destroyed"],
            "reference space lifetime")

    # The single-interval fixture allows one future boundary on D3D11.
    # D3D12 retires on notification, regardless of its effective XrTime.
    changes = record["changes"]
    require(type(changes) is list and len(changes) <= 1, "overlapping LOCAL changes")
    if changes:
        require(submit["api"] == "d3d11", "D3D12 LOCAL retirement")
        change = changes[0]
        fields(change, "session type ticks changeTime")
        exact(change["session"], owner["session"], "LOCAL change owner")
        exact(change["type"], "LOCAL", "reference change type")
        wait = frame["events"][0]
        observed = integer(change["ticks"])
        require(chain["created"] < observed < wait["ticks"] and
                all(observed != row["ticks"] for row in states), "LOCAL observation order")
        require(wait["predictedDisplayTime"] < integer(change["changeTime"]),
                "LOCAL change effective at prediction")


def check_views(record, frame):
    """The flat fixture submits both located views unchanged, in array order."""
    fields(record, "key located projected")
    exact(record["key"], frame["key"], "different view frame")
    for stage, event in zip(("located", "projected"), frame["events"][2:]):
        sample = record[stage]
        fields(sample, "session space displayTime ticks views")
        for field in ("session", "space", "displayTime", "ticks"):
            exact(sample[field], event[field], stage + " view " + field)
        views = sample["views"]
        require(type(views) is list and len(views) == 2, "stereo views")
        for index, view in enumerate(views):
            fields(view, "eye position orientation fov")
            exact(view["eye"], ("L", "R")[index], "view order")
            for name, size in (("position", 3), ("orientation", 4), ("fov", 4)):
                values = view[name]
                require(type(values) is list and len(values) == size and
                        all(type(v) in (int, float) and abs(v) <= 3.4028234663852886e38
                            for v in values), "invalid view " + name)
            require(abs(sum(v*v for v in view["orientation"]) - 1) <= 1e-4, "view quaternion")
            left, right, up, down = view["fov"]
            require(-math.pi/2 < left < right < math.pi/2 and
                    -math.pi/2 < down < up < math.pi/2, "flat view frustum")
    exact(record["projected"]["views"], record["located"]["views"], "changed projection views")


def check_d3d11_resources(resources, key, chain, transfer):
    """Match the producer's ordered pair to the three actual CopyStereoD3D11 arguments."""
    fields(resources, "producer write")
    producer, write = resources["producer"], resources["write"]
    fields(producer, "key session encoding eyes")
    exact(producer["key"], key, "different producer frame")
    exact(producer["session"], chain["session"], "different producer session")
    exact(producer["encoding"], "LinearRGBA8", "D3D11 eye encoding")
    eyes = producer["eyes"]
    require(type(eyes) is list and len(eyes) == 2, "D3D11 eye count")
    left, right = (integer(texture, 1, 2**64 - 1) for texture in eyes)
    require(left != right and left not in chain["textures"] and right not in chain["textures"],
            "aliased D3D11 eyes")

    fields(write, "session ticks removedReason left right target")
    exact(write["session"], chain["session"], "D3D11 write session")
    exact(write["ticks"], transfer["ticks"], "D3D11 write time")
    exact(write["removedReason"], 0, "D3D11 device removed")
    render_target, shader_resource = 0x20, 0x08
    for role, texture, storage in (
        ("left", left, transfer["sources"][0]),
        ("right", right, transfer["sources"][1]),
        ("target", transfer["texture"], transfer["storage"]),
    ):
        desc = write[role]
        require(type(desc) is dict, "D3D11 texture description")
        flags = integer(desc.get("bindFlags"), 0, 2**32 - 1)
        required = render_target
        if role != "target" and transfer["operation"] in ("linear-to-srgb", "gamma-bgra-pack"):
            required |= shader_resource
        require(flags & required == required, "D3D11 bind flags")
        exact(desc, dict(texture=texture, device=chain["device"], extent=chain["extent"],
                         storage=storage, arraySize=2 if role == "target" else 1,
                         mipLevels=1, samples=1, quality=0, usage="DEFAULT",
                         bindFlags=flags, cpuAccessFlags=0, miscFlags=0),
              "D3D11 descriptor for " + role)


def check_formats(record, submit, color):
    """Reproduce color selection for the two RGBA8 scene clients."""
    d11 = submit["api"] == "d3d11"
    # Old linearScene=false also covers unknown projects. Only an explicit
    # Gamma observation permits preserving encoded bytes on an sRGB fallback.
    gamma = "gammaScene" in record
    fields(record, "key linearScene query data create transfer" + (" resources" if d11 else "") +
           (" gammaScene" if gamma else ""))
    if gamma:
        require(d11 and record["gammaScene"] is True and record["linearScene"] is False, "Gamma route")
    exact(record["key"], submit["key"], "different format frame")
    session = submit["session"]
    query, data = record["query"], record["data"]
    fields(query, "session result capacity count")
    fields(data, "session result capacity count values")
    capacity = integer(query["count"], 1, 65536)
    exact(query, dict(session=session, result=0, capacity=0, count=capacity), "format count query")
    count = integer(data["count"], 1, capacity)
    values = data["values"]
    require(type(values) is list and len(values) == count, "format list length")
    for value in values:
        integer(value, -(2**63), 2**63 - 1)
    exact(data, dict(session=session, result=0, capacity=capacity, count=count, values=values),
          "format enumeration")

    # DXGI_FORMAT values. The D3D11 path remembers the first
    # convertible entry but still searches the entire list for UNORM.
    rgba, rgba_srgb, bgra_srgb = 28, 29, 91
    linear = record["linearScene"]
    require((type(linear) is bool if d11 else linear is None), "color route")
    selected = rgba
    if rgba not in values:
        require(linear is True or gamma, "exact RGBA8 required")
        selected = next((v for v in values if v in (rgba_srgb, bgra_srgb)), None)
        require(selected is not None, "no convertible format")

    chain = color["chain"]
    exact(record["create"], dict(session=session, swapchain=chain["swapchain"], ticks=chain["created"],
                                 format=selected, result=0), "negotiated color format")
    check_transfer(record, submit, color, selected, gamma)


def check_transfer(record, submit, color, selected, gamma):
    """Check one write against the session's negotiated DXGI format."""
    d11 = submit["api"] == "d3d11"
    session = submit["session"]
    chain = color["chain"]
    rgba, bgra_srgb = 28, 91
    write = color["events"][2]
    transfer = record["transfer"]
    fields(transfer, "session device ticks texture storage sources operation")
    storage = integer(transfer["storage"])
    typeless = 90 if selected == bgra_srgb else 27
    require(storage == selected or (d11 and storage == typeless), "destination storage")
    sources = transfer["sources"]
    require(type(sources) is list and len(sources) == 2, "stereo source count")
    source = integer(sources[0])
    require(source == rgba or (d11 and source == 27), "source storage")
    operation = "copy"
    if selected != rgba:
        operation = "linear-to-srgb"
        if gamma:
            operation = "gamma-bgra-pack" if selected == bgra_srgb else "gamma-rgba-copy"
    exact(transfer, dict(session=session, device=chain["device"], ticks=write["ticks"],
                         texture=write["texture"], storage=storage, sources=[source, source],
                         operation=operation),
          "color transfer")
    if d11:
        check_d3d11_resources(record["resources"], submit["key"], chain, transfer)


def check_color(record, frame, submit, graphics):
    """One array swapchain, one outstanding color acquisition in this fixture."""
    fields(record, "key chain events projection")
    exact(record["key"], frame["key"], "different color frame")
    chain = record["chain"]
    fields(chain, "session device swapchain created destroyed extent arraySize textures")
    session = submit["session"]
    exact(chain["session"], session, "color session")
    exact(chain["device"], graphics["binding"]["device"], "color device")
    handle = integer(chain["swapchain"], 1, 2**64 - 1)
    exact(submit["projection"]["swapchain"], handle, "submitted color swapchain")
    wait, _, locate, end = frame["events"]
    require(submit["created"] < integer(chain["created"]) < wait["ticks"] and
            end["ticks"] < integer(chain["destroyed"]) < integer(submit["destroyed"]),
            "color lifetime")
    exact(chain["arraySize"], 2, "color array size")
    extent = chain["extent"]
    require(type(extent) is list and len(extent) == 2, "color extent")
    for size in extent:
        integer(size, 1, 2**31 - 1)
    textures = chain["textures"]
    require(type(textures) is list and textures and
            len({integer(t, 1, 2**64 - 1) for t in textures}) == len(textures),
            "color texture inventory")

    events = record["events"]
    require(type(events) is list and len(events) == 4 and
            all(type(event) is dict for event in events), "color event count")
    index = integer(events[0].get("index"), 0, len(textures) - 1)
    previous = locate["ticks"]
    # Wait and release have no index argument. Their association depends on
    # the complete serial trace, not on a caller-supplied destination index.
    for event, (call, details) in zip(events, (
        ("xrAcquireSwapchainImage", dict(index=index, result=0)),
        ("xrWaitSwapchainImage", dict(result=0)),
        ("WriteStereo", dict(texture=textures[index], slices=[0, 1], success=True)),
        ("xrReleaseSwapchainImage", dict(result=0)),
    )):
        tick = integer(event.get("ticks"))
        require(previous < tick < end["ticks"], "color event order")
        exact(event, dict(call=call, ticks=tick, session=session, swapchain=handle, **details),
              "color evidence for " + call)
        previous = tick

    eyes = [dict(swapchain=handle, imageArrayIndex=i, offset=[0, 0], extent=extent)
            for i in end["projectionSlices"]]
    exact(record["projection"], dict(session=session, ticks=end["ticks"], subImages=eyes),
          "color projection")


def check_empty_frame(events, session, time, previous, *, should_render, label):
    """One balanced wait/begin/end without a locate or projection."""
    require(type(events) is list and len(events) == 3, label + " event count")
    for event, (call, detail) in zip(events, (
        ("xrWaitFrame", dict(shouldRender=should_render, predictedDisplayTime=time)),
        ("xrBeginFrame", {}),
        ("xrEndFrame", dict(displayTime=time, layers=0)),
    )):
        require(type(event) is dict, label + " event")
        tick = integer(event.get("ticks"))
        require(previous < tick, label + " chronology")
        exact(event, dict(session=session, ticks=tick, call=call, result=0, **detail),
              label + " " + call)
        previous = tick
    return previous


def check_recovery(record, files, pins_sha256, checkpoint):
    """Optional D3D11 LOCAL handoff after the witnessed projection, on the same session."""
    names = "pinsSha256 lostEvents boundary stale resumed"
    change = record.get("focusChange")
    fields(record, names if change is None else names + " focusChange")
    exact(record["pinsSha256"], pins_sha256, "different recovery bundle")
    exact(record["lostEvents"], 0, "recovery event loss")
    submit = files["submission.json"]
    changes = files["space.json"]["changes"]
    require(submit["api"] == "d3d11" and len(changes) == 1, "no pending D3D11 LOCAL change")
    old, session = submit["key"], submit["session"]
    boundary = record["boundary"]
    fields(boundary, "key events outcome")
    key = boundary["key"]
    check_key(key)
    time = key["predictedDisplayTime"]
    exact(key, dict(old, frame=old["frame"] + 1, predictedDisplayTime=time), "boundary identity")
    require(time >= changes[0]["changeTime"], "early LOCAL boundary")
    exact(boundary["outcome"], "Skipped", "boundary outcome")

    # Require a renderable runtime prediction so that an ordinary runtime
    # skip cannot substitute for the host's suppression at the origin change.
    stable_since = files["visibility.json"]["ticks"] if change is None else change["ticks"]
    previous = check_empty_frame(boundary["events"], session, time, stable_since,
                                 should_render=True, label="boundary")

    stale = record["stale"]
    fields(stale, "session ticks generation frame outcome events")
    refused = integer(stale["ticks"])
    require(previous < refused, "stale prediction order")
    number = key["frame"] + 1
    exact(stale, dict(session=session, ticks=refused, generation=old["generation"],
                      frame=number, outcome="Stale", events=[]), "stale prediction reached runtime")

    resumed = record["resumed"]
    fields(resumed, "frame submitted projection views color formats")
    projection = submit["projection"] if change is None else dict(submit["projection"], state=change["state"])
    exact(resumed["projection"], projection, "changed recovery projection")
    frame = resumed["frame"]
    fields(frame, "key events")
    fresh = frame["key"]
    check_key(fresh)
    predicted = fresh["predictedDisplayTime"]
    exact(fresh, dict(old, generation=old["generation"] + 1, frame=number,
                      predictedDisplayTime=predicted), "recovery identity")
    require(predicted > time, "stale recovery time")
    end = integer(resumed["submitted"])
    require(end < checkpoint and not any(stable_since < row["ticks"] <= end
                                         for row in files["lifecycle.json"]["events"]),
            "recovery outside visible interval")

    # Only frame-local data can change. Bind the new locate, write and
    # release to the original device, space, chain and negotiated format.
    current = dict(submit, key=fresh, submitted=end, projection=projection)
    check_frame(frame, current, files["graphics.json"], refused)
    check_views(resumed["views"], frame)
    color, formats = resumed["color"], resumed["formats"]
    exact(color["chain"], files["color.json"]["chain"], "replaced recovery swapchain")
    for name in ("query", "data", "create", "linearScene"):
        exact(formats[name], files["formats.json"][name], "replaced recovery format")
    exact(formats.get("gammaScene"), files["formats.json"].get("gammaScene"), "replaced recovery format")
    check_color(color, frame, current, files["graphics.json"])
    check_formats(formats, current, color)
    return fresh


def replay(base, pins_sha256, *, recovery_sha256=None):
    pins = document(read(base / "pins.json", pins_sha256))
    require(set(pins) == FILES, "evidence set")
    raw = read(base / LOG, pins[LOG], 64 << 20)
    files = {name: document(read(base / name, pins[name])) for name in FILES - {LOG}}
    pre = files["inputs.json"]
    paths, hashes = pre["files"], pre["sha256"]
    required = set("archive manifest loader client server monitor compositor driver "
                   "driverManifest driverSettings".split())
    require(set(paths) == set(hashes) == required and all(
        re.fullmatch("[a-fA-F0-9]{64}", pin) for pin in hashes.values()), "incomplete preflight")
    require(pre["stage"] == "static-inputs" and pre["runtimeIsolationVerified"] is False and
            pre["loaderSigner"] == SIGNER, "wrong preflight")
    runtime = PureWindowsPath(paths["manifest"]).parent
    driver = PureWindowsPath(paths["driver"]).parents[2]
    require(runtime.is_absolute() and driver.is_absolute() and driver.name == "driver" and
            all(re.fullmatch("[A-Za-z]:", p.drive) and ".." not in p.parts for p in (runtime, driver)),
            "runtime roots")
    for name, path in {
        "manifest": runtime / "steamxr_win64.json", "loader": runtime / r"bin\win64\openxr_loader.dll",
        "client": runtime / r"bin\vrclient_x64.dll", "server": runtime / r"bin\win64\vrserver.exe",
        "compositor": runtime / r"bin\win64\vrcompositor.exe",
        "driver": driver / r"bin\win64\driver_unityvrtest.dll",
    }.items():
        require(paths[name] == str(path), "preflight image")
    for name, pin in VALVE.items():
        require(hashes[name].lower() == pin, "unreviewed Valve input")
    exact(files["openvrpaths.vrpath"], {
        "jsonid": "vrpathreg", "version": 1, "runtime": [str(runtime)],
        "external_drivers": [str(driver)], "config": [str(base / "config")],
        "log": [str(base / "logs")]}, "private paths")

    trace, submit, visible = (files[n] for n in ("lineage.json", "submission.json", "visibility.json"))
    fields(trace, "client server compositor servers connections checkpoints selection argv layers "
                  "lostEvents selectionChanges open close exited exitCode")
    fields(submit, "key api client runtime adapter systemId session space created submitted destroyed calls projection")
    fields(visible, "key compositor source ticks eyes")
    key = submit["key"]
    check_key(key)
    require(key["run"] == base.name, "wrong private session")
    route = submit["api"]
    require(route in ("d3d11", "d3d12"), "unsupported graphics API")
    client, server, compositor = trace["client"], trace["server"], trace["compositor"]
    names = {"d3d11": "SteamXRSession.exe", "d3d12": "V5Mono.exe"}
    ids = {process(client, names[route]), process(server, "vrserver.exe"),
           process(compositor, "vrcompositor.exe")}
    require(len(ids) == 3 and key["pid"] == client["pid"] and
            key["startTicks"] == client["startTicks"], "client lineage")
    for name, identity in (("server", server), ("compositor", compositor)):
        require(identity["path"] == paths[name] and identity["sha256"] == hashes[name].lower(),
                "unapproved server image")
    argv = [client["path"]]
    if route == "d3d12":
        require(key["revision"] == 1 and key["epoch"] > 0, "v5 frame identity")
        argv += ["-force-d3d12", "-screen-fullscreen", "0", "-screen-width", "640",
                 "-screen-height", "480", "-v5ExternalRun", base.name,
                 "-ugevrOpenXRV5", paths["loader"], "-logFile", str(base / "player.log")]
    else:
        argv += ["-ugevrOpenXR", paths["loader"]]
    exact(trace["argv"], argv, "unexpected arguments")
    exact(trace["selection"], {
        "XR_RUNTIME_JSON": paths["manifest"], "VR_OVERRIDE": str(runtime),
        "VR_CONFIG_PATH": str(base / "config"), "VR_LOG_PATH": str(base / "logs"),
        "VR_PATHREG_OVERRIDE": str(base / "openvrpaths.vrpath")}, "runtime selection")
    exact(trace["layers"], [], "unexpected API layer")
    exact(trace["lostEvents"], 0, "observer gap")
    exact(trace["selectionChanges"], [], "runtime changed during session")
    exact(trace["exitCode"], 0, "client exit")
    exact(trace["servers"], [server], "conflicting server")
    exact(trace["connections"], [{"client": client, "server": server,
                                   "open": trace["open"], "close": trace["close"]}], "peer lifetime")
    images = {n: {"path": paths[n], "sha256": hashes[n].lower()}
              for n in ("loader", "manifest", "client", "driver")}
    phases = trace["checkpoints"]
    require(type(phases) is list and len(phases) == 4, "checkpoint count")
    offsets, ticks = [], []
    for phase, item in zip(("before", "attached", "submitted", "after"), phases):
        fields(item, "phase ticks server compositor client images pathsSha256 bytes sha256")
        length = integer(item["bytes"], 1, len(raw))
        offsets.append(length)
        ticks.append(integer(item["ticks"]))
        require(raw[length-1] == 10 and item["sha256"] == digest(raw[:length]), "changed prefix")
        exact(item["server"], server, "server replaced")
        exact(item["compositor"], compositor, "compositor replaced")
        exact(item["client"], client if phase in ("attached", "submitted") else None, "client replaced")
        exact(item["images"], images, "runtime selection changed")
        require(item["phase"] == phase and item["pathsSha256"] == pins["openvrpaths.vrpath"],
                "path or phase changed")
    check_log(raw, offsets, client, subprocess.list2cmdline(argv[1:]))

    # One session and its selected projection. No inference about warm-up frames.
    exact(submit["client"], client, "submission owner")
    exact(submit["runtime"], images["client"], "wrong OpenXR runtime")
    exact(submit["adapter"], key["luid"], "adapter mismatch")
    query = check_graphics(files["graphics.json"], submit, trace["open"])
    check_support(files["support.json"], submit, trace["open"],
                  files["graphics.json"]["requirements"]["ticks"], files["color.json"]["chain"])
    exit_calls = ("xrRequestExitSession",) if route == "d3d12" else ()
    exact(submit["calls"], [[op, 0] for op in (
        "xrCreateInstance", "xrGetSystem", query, "xrCreateSession",
        "xrEnumerateSwapchainFormats", "xrEnumerateSwapchainFormats", "xrBeginSession",
        "xrWaitFrame", "xrBeginFrame", "xrLocateViews", "xrEndFrame", *exit_calls, "xrEndSession",
        "xrDestroySession", "xrDestroyInstance")], "session lifecycle")
    exact(submit["projection"], {"swapchain": submit["projection"]["swapchain"],
                                 "blend": "OPAQUE", "layers": 1, "views": ["L", "R"], "shouldRender": True,
                                 "state": submit["projection"]["state"]}, "projection")
    require(submit["projection"]["state"] in ("VISIBLE", "FOCUSED"), "invisible session")
    check_frame(files["frame.json"], submit, files["graphics.json"], ticks[1])
    recovery = None
    if recovery_sha256 is not None:
        recovery = document(read(base / "recovery.json", recovery_sha256))
        require(type(recovery) is dict, "recovery record")
    check_lifecycle(files["lifecycle.json"], submit, files["frame.json"], integer(visible["ticks"]),
                    recovery.get("focusChange") if recovery is not None else None)
    check_views(files["views.json"], files["frame.json"])
    check_color(files["color.json"], files["frame.json"], submit, files["graphics.json"])
    check_formats(files["formats.json"], submit, files["color.json"])
    check_space(files["space.json"], submit, files["frame.json"],
                files["color.json"]["chain"], files["lifecycle.json"])
    exact(visible["key"], key, "stale compositor frame")
    exact(visible["compositor"], compositor, "wrong visibility owner")
    require(visible["source"] == "compositor-stereo", "non-compositor pixels")
    check_visibility(key, visible["eyes"])
    require(max(server["startTicks"], compositor["startTicks"]) < ticks[0] < client["startTicks"]
            < integer(trace["open"]) < integer(submit["created"]) < ticks[1]
            < integer(submit["submitted"]) < integer(visible["ticks"]) < ticks[2]
            < integer(submit["destroyed"]) < integer(trace["close"]) < integer(trace["exited"])
            < ticks[3], "session outside observed connection")
    extra = {}
    if recovery is not None:
        extra["recoveredSubmission"] = check_recovery(recovery, files, pins_sha256, ticks[2])
        extra["recoverySha256"] = recovery_sha256
    inventory(base, server, runtime, paths["driver"], pins[LOG])
    return {"retainedEvidenceConsistent": True, "openXRBindingVerified": False,
            "key": key, "api": route, "serverPid": server["pid"], "pinsSha256": pins_sha256,
            "session": submit["session"], "frameSha256": pins["frame.json"],
            "formatsSha256": pins["formats.json"],
            "supportSha256": pins["support.json"],
            "lifecycleSha256": pins["lifecycle.json"], "spaceSha256": pins["space.json"],
            "viewsSha256": pins["views.json"], "colorSha256": pins["color.json"], **extra}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("session", type=Path)
    parser.add_argument("pins_sha256")
    parser.add_argument("--recovery-sha256")
    args = parser.parse_args()
    try:
        print(json.dumps(replay(args.session, args.pins_sha256, recovery_sha256=args.recovery_sha256)))
    except (ValueError, KeyError, IndexError, TypeError, OSError, subprocess.SubprocessError) as error:
        sys.exit(f"SteamXR evidence refused: {error}")
