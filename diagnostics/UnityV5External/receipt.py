"""Read-only V5 projection evidence. No device or runtime access."""
from hashlib import sha256
from io import BytesIO
import json
from pathlib import Path, PureWindowsPath
import re
import stat
import zipfile

from diagnostics import steamxr_evidence as xr
from diagnostics.v5_projection_evidence import match_witness, submitted, verify_presentation


def require(condition, message):
    if not condition:
        raise ValueError(message)


PLUGIN = "V5Mono_Data/Plugins/x86_64/UgevrV5Transport.dll"
INJECTOR = "BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll"
BOOTSTRAP = ("winhttp.dll", "doorstop_config.ini", "BepInEx/core/BepInEx.dll")
PLAYER = ("V5Mono.exe", "UnityPlayer.dll", "V5Mono_Data/Managed/Assembly-CSharp.dll")
FORBIDDEN = {"openxr_loader.dll", "openvr_api.dll", "warphost.dll",
             "unityvrrenderbridge.dll", "ugevr.openxr.dll"}


def file_inventory(root):
    """Hash regular files in a stationary private tree without following redirects."""
    require(root.is_absolute() and root.resolve(strict=True) == root, "inventory root")
    files = {}
    pending = [root]
    while pending:
        entry = pending.pop()
        info = entry.lstat()
        require(not info.st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT, "redirected input")
        if stat.S_ISDIR(info.st_mode):
            pending.extend(entry.iterdir())
            continue
        require(stat.S_ISREG(info.st_mode) and info.st_nlink == 1, "non-private file")
        h = sha256()
        with entry.open("rb") as stream:
            for chunk in iter(lambda: stream.read(1 << 20), b""):
                h.update(chunk)
        files[entry.relative_to(root).as_posix()] = h.hexdigest()
    return files


def _check_name(name):
    require(type(name) is str and all(
        part and not part.endswith((" ", ".")) and not re.search(r'[<>:"\\|?*\x00-\x1f]', part)
        for part in name.split("/")), "noncanonical file name")


def _validate_files(files, *, overlay):
    required = (*BOOTSTRAP, PLUGIN, INJECTOR) if overlay else PLAYER
    require(type(files) is dict, "expected file inventory")
    for name, digest in files.items():
        _check_name(name)
        require(type(digest) is str and re.fullmatch("[0-9a-f]{64}", digest), "file digest")
        leaf = name.split("/")[-1].casefold()
        require(leaf not in FORBIDDEN, "bundled runtime or bridge")
        for fixed in (*PLAYER, *BOOTSTRAP, PLUGIN, INJECTOR):
            if leaf == Path(fixed).name.casefold():
                require(name == fixed and fixed in required, "unexpected location for " + name)
        if leaf.endswith(".dll") and "plugins" in name.casefold().split("/"):
            require(name in (PLUGIN, INJECTOR), "unexpected player plugin")
        if name.casefold().startswith("bepinex/"):
            require(overlay, "unexpected player plugin")
    for name in required:
        require(name in files and files[name] != sha256(b"").hexdigest(), "missing or empty " + name)


def overlay_inventory(archive, overlay_sha256):
    """Read only pinned ZIP bytes. Never extract the archive."""
    raw = xr.read(archive, overlay_sha256, 64 << 20)
    files = {}
    seen = set()
    with zipfile.ZipFile(BytesIO(raw)) as package:
        require(sum(item.file_size for item in package.infolist()) <= 128 << 20, "overlay size")
        for item in package.infolist():
            name = item.orig_filename.replace("\\", "/")
            require(name.casefold() not in seen, "duplicate overlay path")
            seen.add(name.casefold())
            require(not stat.S_ISLNK(item.external_attr >> 16), "overlay link")
            if name.endswith("/"):
                _check_name(name[:-1])
                require(not item.file_size, "directory payload")
                continue
            files[name] = sha256(package.read(item)).hexdigest()
    _validate_files(files, overlay=True)
    return files


def _package_files(clean_manifest, clean_sha256, archive, overlay_sha256):
    clean = xr.document(xr.read(clean_manifest, clean_sha256))
    _validate_files(clean, overlay=False)
    overlay = overlay_inventory(archive, overlay_sha256)
    names = {name.casefold() for name in (*clean, *overlay)}
    require(len(names) == len(clean) + len(overlay), "overlapping player and overlay files")
    return clean, overlay


def verify_player_files(player_dir, *, clean_manifest, clean_sha256, archive, overlay_sha256):
    """Compare prelaunch files to the disjoint union of two separately pinned inputs."""
    clean, overlay = _package_files(clean_manifest, clean_sha256, archive, overlay_sha256)
    expected = {**clean, **overlay}
    require(file_inventory(player_dir) == expected, "composed player inventory mismatch")
    return dict(cleanSha256=clean_sha256, overlaySha256=overlay_sha256,
                playerSha256=clean["V5Mono.exe"], pluginSha256=overlay[PLUGIN],
                injectorSha256=overlay[INJECTOR], files=len(expected))


def commands(session, player, loader, approved_digest):
    """Construct the sole external profile. The digest must come from independent approval."""
    session, player, loader = map(Path, (session, player, loader))
    require(re.fullmatch(r"openvr-[0-9a-f]{32}", session.name), "run")
    for path in (session, player, loader):
        require(path.is_absolute() and path.resolve(strict=True) == path, "absolute canonical path")
    require(session.is_dir() and not (session / "player.log").exists() and
            not (session / "visibility.json").exists(), "fresh session")
    require(player.name == "V5Mono.exe" and player.is_file() and
            not any(p.name.lower() in FORBIDDEN
                    for p in player.parent.rglob("*")), "player or shadow runtime")
    require(loader.name == "openxr_loader.dll" and loader.is_file() and
            player.parent not in loader.parents and session not in loader.parents, "external loader")
    require(sha256(loader.read_bytes()).hexdigest() == approved_digest, "loader digest")
    return [str(player), "-force-d3d12", "-screen-fullscreen", "0", "-screen-width", "640",
            "-screen-height", "480", "-v5ExternalRun", session.name, "-ugevrOpenXRV5",
            str(loader), "-logFile", str(session / "player.log")]


def compare_presentation(session, *, pins_sha256, journal_sha256, player_sha256, client, luid,
                         expected_present):
    """Compare independently retained producer metadata with the exact observer snapshot.

    The caller supplies the original presentation separately, never from the
    client log or the journal being checked. Byte agreement cannot authenticate
    its acquisition, synchronization or compositor provenance.
    """
    xr.fields(expected_present, "compositor frameId ticks luid format width height pitch sha256")
    xr.process(expected_present["compositor"], "vrcompositor.exe")
    xr.exact(expected_present["luid"], luid, "producer adapter")
    journal = xr.document(xr.read(session / "observer.json", journal_sha256))
    events = journal.get("events") if isinstance(journal, dict) else None
    require(type(events) is list, "observer events")
    presents = [e for e in events if type(e) is dict and e.get("kind") == "present"]
    require(len(presents) == 1, "one presentation required")
    actual = {k: v for k, v in presents[0].items() if k not in ("kind", "sequence")}
    xr.exact(actual, expected_present, "producer and observer disagree")
    # Re-read through the same digest. The shared verifier checks the full
    # surface, process/IPC timeline, API calls and all 48 ordered client rows.
    result = verify_presentation(session, pins_sha256=pins_sha256, journal_sha256=journal_sha256,
                                 player_sha256=player_sha256, client=client, luid=luid)
    xr.exact(result["compositorFrameId"], actual["frameId"], "different presentation")
    return dict(result, surfaceSha256=actual["sha256"], producerProvenanceVerified=False)


def verify_module_history(session, *, history_sha256, clean_manifest, clean_sha256,
                          archive, overlay_sha256, **presentation):
    """Join a separately observed V5 startup and shutdown to one retained presentation."""
    result = compare_presentation(session, **presentation)
    pins = xr.document(xr.read(session / "pins.json", result["pinsSha256"]))
    lineage = xr.document(xr.read(session / "lineage.json", pins["lineage.json"]))
    submit = xr.document(xr.read(session / "submission.json", pins["submission.json"]))
    support = xr.document(xr.read(session / "support.json", pins["support.json"]))
    clean, overlay = _package_files(clean_manifest, clean_sha256, archive, overlay_sha256)
    history = xr.document(xr.read(session / "v5-modules.json", history_sha256))
    _check_modules(history, lineage, submit, support, clean, overlay, result["pinsSha256"],
                   clean_sha256, overlay_sha256)
    return dict(result, moduleHistorySha256=history_sha256, cleanSha256=clean_sha256,
                overlaySha256=overlay_sha256, moduleProvenanceVerified=False)


def _check_modules(history, lineage, submit, support, clean, overlay, pins_sha256, clean_sha256, overlay_sha256):
    xr.fields(history, "client pinsSha256 cleanSha256 overlaySha256 lostEvents conflicts events")
    client = lineage["client"]
    xr.exact(history["client"], client, "module process")
    xr.exact(client["sha256"], clean["V5Mono.exe"], "different executable")
    xr.exact(history["pinsSha256"], pins_sha256, "module session")
    xr.exact(history["cleanSha256"], clean_sha256, "different clean build")
    xr.exact(history["overlaySha256"], overlay_sha256, "different overlay")
    xr.exact(history["lostEvents"], 0, "module observation gap")
    xr.exact(history["conflicts"], [], "competing runtime or module change")

    # The native transport and managed assembly can be mapped in either order.
    # All other milestones are ordered by the original observer clock.
    events = history["events"]
    require(type(events) is list and len(events) == 10, "module event count")
    ticks = []
    for event in events:
        require(type(event) is dict, "module event")
        ticks.append(xr.integer(event.get("ticks")))
    require(client["startTicks"] < ticks[0] and ticks[-1] < lineage["exited"] and
            all(a < b for a, b in zip(ticks, ticks[1:])), "module event order")
    require(ticks[5] < lineage["open"] and ticks[6] < support["events"][0]["ticks"] and
            submit["destroyed"] < ticks[8],
            "module lifetime outside session order")

    player = PureWindowsPath(client["path"]).parent
    expected = {"transport": PLUGIN, "injector": INJECTOR}
    for event in events[:2]:
        role = event.get("role")
        require(type(role) is str and role in expected, "missing or duplicate V5 image")
        name = expected.pop(role)
        xr.exact(event, dict(role=role, ticks=event["ticks"], path=str(player / name),
                             sha256=overlay[name]), "loaded V5 image")

    images = lineage["checkpoints"][1]["images"]
    guard, load, first, runtime, create, attach, destroy, release = events[2:]
    xr.exact(guard, dict(op="beforeOpen", ticks=ticks[2], manifest=images["manifest"],
                         layers=[], preloaded=[], unityXR=False, pipeline="BuiltIn",
                         api="D3D12", colorSpace="Linear"), "V5 admission")
    handle = xr.integer(load.get("handle"), 1, 2**64 - 1)
    xr.exact(load, dict(op="LoadLibraryExW", ticks=ticks[3], handle=handle,
                        flags=0x100 | 0x800, image=images["loader"]), "loader mapping")
    xr.exact(first, dict(op="xrGetInstanceProcAddr", ticks=ticks[4], handle=handle,
                         instance=0, name="xrEnumerateInstanceExtensionProperties", result=0),
             "first OpenXR call")
    xr.exact(runtime, dict(op="runtimeMapped", ticks=ticks[5], image=submit["runtime"]),
             "runtime mapping")
    instance = xr.integer(create.get("instance"), 1, 2**64 - 1)
    xr.exact(create, dict(op="xrCreateInstance", ticks=ticks[6], instance=instance, result=0),
             "instance creation")
    xr.exact(attach, dict(op="xrCreateSession", ticks=submit["created"], instance=instance,
                          session=submit["session"], result=0), "different instance or session")
    xr.exact(destroy, dict(op="xrDestroyInstance", ticks=ticks[8], instance=instance, result=0),
             "instance destruction")
    xr.exact(release, dict(op="FreeLibrary", ticks=ticks[9], handle=handle, success=True),
             "loader release")


def compare_grid_interiors(session, *, pins_sha256, journal_sha256, player_sha256, client, luid,
                           expected_present):
    """Require a contiguous central patch per cell on the flat 1024-square eye layout."""
    result = compare_presentation(session, pins_sha256=pins_sha256, journal_sha256=journal_sha256,
                                  player_sha256=player_sha256, client=client, luid=luid,
                                  expected_present=expected_present)
    surface = xr.read(session / "present.bgra", result["surfaceSha256"], 12 << 20)
    # The collector already checked this digest against pitch * 1024.
    pitch = len(surface) // 1024
    radius = 16
    checked = {}
    for eye, offset in (("L", 0), ("R", 1024)):
        word = xr.eye_word(result["key"], eye)
        checked[eye] = 0
        for cell in range(16):
            # FrameGrid.shader places the four centers at 35%, 45%, 55%, 65%.
            x = offset + (35 + 10 * (cell % 4)) * 1024 // 100
            y = (35 + 10 * (cell // 4)) * 1024 // 100
            white = bool(word & (0x8000 >> cell))
            for row in range(y - radius, y + radius + 1):
                start = row * pitch + (x - radius) * 4
                for pos in range(start, start + (2 * radius + 1) * 4, 4):
                    rgb = surface[pos:pos+3]
                    require(min(rgb) >= 223 if white else max(rgb) <= 32,
                            f"{eye} cell {cell} interior mismatch")
                    checked[eye] += 1
    return dict(result, interiorPixels=checked)


def correlate_latest(session, *, pins_sha256, journal_sha256, player_sha256, client, luid,
                     expected_present, trace_sha256):
    """Require the selected eyes to match the last completed projection before present.

    The separately pinned trace timestamps successful projection returns in the
    observer's tick domain. OpenXR predicted display times are identifiers only.
    """
    result = compare_presentation(session, pins_sha256=pins_sha256, journal_sha256=journal_sha256,
                                  player_sha256=player_sha256, client=client, luid=luid,
                                  expected_present=expected_present)
    checked, _ = _return_trace(session, result, pins_sha256, journal_sha256, expected_present, trace_sha256)
    return checked


def _return_trace(session, result, pins_sha256, journal_sha256, expected_present, trace_sha256):
    pins = xr.document(xr.read(session / "pins.json", pins_sha256))
    submit = xr.document(xr.read(session / "submission.json", pins["submission.json"]))
    trace = xr.document(xr.read(session / "projection-returns.json", trace_sha256))
    xr.fields(trace, "clock journalSha256 lostEvents returns")
    xr.exact(trace["clock"], "observer-ticks", "unrelated clock")
    xr.exact(trace["journalSha256"], journal_sha256, "different observation")
    xr.exact(trace["lostEvents"], 0, "incomplete trace")
    rows = trace["returns"]
    require(type(rows) is list and len(rows) == result["retiredPairs"], "missing projection returns")
    keys = []
    previous = submit["created"]
    latest = None
    present = xr.integer(expected_present["ticks"])
    for row in rows:
        xr.fields(row, "key ticks xrEndFrame")
        xr.exact(row["xrEndFrame"], 0, "projection failed")
        tick = xr.integer(row["ticks"])
        require(previous < tick < submit["destroyed"] and tick != present, "ambiguous return order")
        previous = tick
        keys.append(row["key"])
        if tick < present:
            latest = row
    # Same canonical JSON as verify_presentation, including every non-selected key.
    keys_digest = xr.digest(json.dumps(keys, sort_keys=True, separators=(",", ":")).encode())
    xr.exact(keys_digest, result["projectionsSha256"], "different projection sequence")
    require(latest is not None, "no preceding return")
    xr.exact(latest["key"], result["key"], "different latest completed projection")
    xr.exact(latest["ticks"], submit["submitted"], "different submission tick")
    return dict(result, projectionReturnsSha256=trace_sha256, lastCompletedTicks=latest["ticks"],
                presentTicks=present, clockProvenanceVerified=False), rows


def verify_transfers(session, *, transfer_sha256, expected_binding, **presentation):
    """Replay the serial V5 staged copy path against independently observed object IDs."""
    result = compare_presentation(session, **presentation)
    pins = xr.document(xr.read(session / "pins.json", presentation["pins_sha256"]))
    graphics = xr.document(xr.read(session / "graphics.json", pins["graphics.json"]))
    color = xr.document(xr.read(session / "color.json", pins["color.json"]))
    trace = xr.document(xr.read(session / "transfers.json", transfer_sha256))
    xr.fields(trace, "journalSha256 playerSha256 binding lostEvents pairs")
    xr.exact(trace["journalSha256"], presentation["journal_sha256"], "different observation")
    xr.exact(trace["playerSha256"], result["playerSha256"], "different player trace")
    xr.exact(trace["lostEvents"], 0, "incomplete transfer trace")

    xr.fields(expected_binding, "session device queue unityFence privateFence")
    xr.exact(trace["binding"], expected_binding, "different transfer binding")
    xr.exact(expected_binding["session"], graphics["session"], "transfer session")
    xr.exact(expected_binding["device"], graphics["binding"]["device"], "transfer device")
    limit = 2**64 - 1
    textures = color["chain"]["textures"]
    objects = [xr.integer(expected_binding[k], 1, limit)
               for k in ("device", "queue", "unityFence", "privateFence")]
    reserved = set(objects + textures)
    require(len(reserved) == len(objects) + len(textures), "aliased object identities")
    device, queue, unity, private = objects

    pairs = trace["pairs"]
    require(type(pairs) is list and len(pairs) == result["retiredPairs"], "transfer count")
    keys = []
    previous = 0
    for serial, pair in enumerate(pairs, 1):
        xr.fields(pair, "key events")
        keys.append(pair["key"])
        events = pair["events"]
        require(type(events) is list and len(events) == 5, "transfer event count")
        stage, ready, copy, signal, retire = events
        xr.fields(stage, "op device fence before ticket outputs")
        xr.fields(ready, "op fence completed")
        xr.fields(copy, "op queue inputs texture slices")
        xr.fields(signal, "op queue fence value result")
        xr.fields(retire, "op fence completed removedReason")
        eyes = stage["outputs"]
        require(type(eyes) is list and len(eyes) == 2 and
                len({xr.integer(eye, 1, limit) for eye in eyes} - reserved) == 2,
                "aliased staging textures")
        before = xr.integer(stage["before"], 0, limit - 1)
        ticket = xr.integer(stage["ticket"], 1, limit - 1)
        done = xr.integer(ready["completed"], 1, limit - 1)
        require(previous <= before < ticket <= done, "Unity fence order")
        previous = done
        texture = xr.integer(copy["texture"], 1, limit)
        require(texture in textures, "foreign swapchain image")
        if pair["key"] == result["key"]:
            xr.exact(texture, color["events"][2]["texture"], "different selected image")
        # The Unity fence may advance for unrelated work. This private fence
        # starts at zero and only the serial transfer signals it, once per pair.
        xr.exact(events, [
            dict(op="stage", device=device, fence=unity, before=before, ticket=ticket, outputs=eyes),
            dict(op="collect", fence=unity, completed=done),
            dict(op="copy", queue=queue, inputs=eyes, texture=texture, slices=[0, 1]),
            dict(op="signal", queue=queue, fence=private, value=serial, result=0),
            dict(op="retire", fence=private, completed=serial, removedReason=0),
        ], "transfer sequence")
    digest = xr.digest(json.dumps(keys, sort_keys=True, separators=(",", ":")).encode())
    xr.exact(digest, result["projectionsSha256"], "different transfer keys")
    return dict(result, transfersSha256=transfer_sha256, retiredTransfers=len(pairs),
                lastUnityCompletion=previous, transferProvenanceVerified=False)


def _active_start(events, frame):
    # The shared lifecycle check has already established one visible interval.
    return max(e["ticks"] for e in events if e.get("state") in ("VISIBLE", "FOCUSED")
               and e["ticks"] < frame["events"][0]["ticks"])


def verify_image_lifetimes(session, *, lifetime_sha256, transfer_sha256, trace_sha256, **presentation):
    """Join every color acquisition to the original write, release, return and CPU retirement."""
    transfers = verify_transfers(session, transfer_sha256=transfer_sha256, **presentation)
    result, returns = _return_trace(session, transfers, presentation["pins_sha256"],
                                    presentation["journal_sha256"], presentation["expected_present"],
                                    trace_sha256)
    pins = xr.document(xr.read(session / "pins.json", result["pinsSha256"]))
    color = xr.document(xr.read(session / "color.json", pins["color.json"]))
    lifecycle = xr.document(xr.read(session / "lifecycle.json", pins["lifecycle.json"]))
    frame = xr.document(xr.read(session / "frame.json", pins["frame.json"]))
    pairs = xr.document(xr.read(session / "transfers.json", transfer_sha256))["pairs"]
    history = xr.document(xr.read(session / "image-lifetimes.json", lifetime_sha256))
    xr.fields(history, "clock pinsSha256 transfersSha256 projectionReturnsSha256 lostEvents images")
    xr.exact(history["clock"], "observer-ticks", "unrelated image clock")
    for field in ("pinsSha256", "transfersSha256", "projectionReturnsSha256"):
        xr.exact(history[field], result[field], "different image history input")
    xr.exact(history["lostEvents"], 0, "incomplete image history")
    rows = history["images"]
    require(type(rows) is list and len(rows) == len(pairs) == len(returns), "image history count")

    chain = color["chain"]
    textures = chain["textures"]
    binding = dict(session=chain["session"], swapchain=chain["swapchain"])
    events = lifecycle["events"]
    exit_request = next(e["ticks"] for e in events if e.get("call") == "xrRequestExitSession")
    previous = max(_active_start(events, frame), chain["created"])
    limit = min(exit_request, chain["destroyed"])
    for row, pair, returned in zip(rows, pairs, returns):
        xr.fields(row, "key events retirement")
        xr.exact(row["key"], returned["key"], "different image key")
        operations = row["events"]
        require(type(operations) is list and len(operations) == 4 and
                all(type(op) is dict for op in operations), "image event count")
        index = xr.integer(operations[0].get("index"), 0, len(textures) - 1)
        texture = textures[index]
        xr.exact(texture, pair["events"][2]["texture"], "copy outside acquired image")
        if row["key"] == result["key"]:
            xr.exact(operations, color["events"], "different selected acquisition")
            require(previous < frame["events"][0]["ticks"], "previous image still pending at frame wait")
        # Wait and release take no index. Require exactly one outstanding
        # acquisition, including for images other than the visible witness.
        for op, (call, details) in zip(operations, (
            ("xrAcquireSwapchainImage", dict(index=index, result=0)),
            ("xrWaitSwapchainImage", dict(result=0)),
            ("WriteStereo", dict(texture=texture, slices=[0, 1], success=True)),
            ("xrReleaseSwapchainImage", dict(result=0)),
        )):
            tick = xr.integer(op.get("ticks"))
            require(previous < tick < returned["ticks"], "image operation order")
            xr.exact(op, dict(call=call, ticks=tick, **binding, **details), "image operation " + call)
            previous = tick

        # Release is queue-ordered. The issuer observes private completion
        # after xrEndFrame, before accepting another pair or requesting exit.
        retirement = row["retirement"]
        require(type(retirement) is dict, "image retirement")
        previous = xr.integer(retirement.get("ticks"))
        require(returned["ticks"] < previous < limit, "image retirement order")
        xr.exact(retirement, dict(pair["events"][4], ticks=previous), "different image retirement")
    return dict(result, imageLifetimesSha256=lifetime_sha256, retiredImages=len(rows),
                lastRetirementTicks=previous, imageProvenanceVerified=False)


def verify_projection_series(session, *, series_sha256, **lifetimes):
    """Join all submitted V5 view pairs to the verified serial color and return traces."""
    result = verify_image_lifetimes(session, **lifetimes)
    series = xr.document(xr.read(session / "projection-series.json", series_sha256))
    xr.fields(series, "clock imageLifetimesSha256 lostEvents projections")
    xr.exact(series["clock"], "observer-ticks", "unrelated projection clock")
    xr.exact(series["imageLifetimesSha256"], result["imageLifetimesSha256"], "different image history")
    xr.exact(series["lostEvents"], 0, "incomplete projection series")
    rows = series["projections"]
    require(type(rows) is list and len(rows) == result["retiredImages"], "projection series count")

    # Reopen only through the digests checked above. Each image and return
    # already has the same ordered key as the corresponding player log row.
    pins = xr.document(xr.read(session / "pins.json", result["pinsSha256"]))

    def pinned(name):
        return xr.document(xr.read(session / name, pins[name]))

    images = xr.document(xr.read(session / "image-lifetimes.json", result["imageLifetimesSha256"]))
    returns = xr.document(xr.read(session / "projection-returns.json", result["projectionReturnsSha256"]))
    submit, graphics, color = pinned("submission.json"), pinned("graphics.json"), pinned("color.json")
    selected_frame, selected_views = pinned("frame.json"), pinned("views.json")
    attached = pinned("lineage.json")["checkpoints"][1]["ticks"]
    previous = max(attached, _active_start(pinned("lifecycle.json")["events"], selected_frame))
    for row, image, returned in zip(rows, images["images"], returns["returns"]):
        xr.fields(row, "frame views projection layer")
        frame, views = row["frame"], row["views"]
        # Keep the original session, LOCAL space and layer contract. Only
        # the key and successful return time vary with the independent trace.
        current = dict(submit, key=returned["key"], submitted=returned["ticks"])
        xr.exact(row["layer"], submit["projection"], "changed projection layer")
        xr.check_frame(frame, current, graphics, previous)
        xr.check_views(views, frame)
        xr.check_color(dict(key=image["key"], chain=color["chain"], events=image["events"],
                            projection=row["projection"]), frame, current, graphics)
        if returned["key"] == result["key"]:
            xr.exact(frame, selected_frame, "different selected frame")
            xr.exact(views, selected_views, "different selected views")
            xr.exact(row["projection"], color["projection"], "different selected projection")
        previous = image["retirement"]["ticks"]
    return dict(result, projectionSeriesSha256=series_sha256, checkedProjections=len(rows),
                projectionProvenanceVerified=False)


def verify_prediction_history(session, *, history_sha256, expected_last_frame, **projections):
    """Account for every prediction in a fresh, single-session V5 capture."""
    result = verify_projection_series(session, **projections)
    last = xr.integer(expected_last_frame, result["checkedProjections"], 4096)
    history = xr.document(xr.read(session / "prediction-history.json", history_sha256, 4 * 1024 * 1024))
    xr.fields(history, "clock projectionSeriesSha256 lostEvents zeroLayerFrames")
    xr.exact(history["projectionSeriesSha256"], result["projectionSeriesSha256"], "different series")
    xr.exact(history["clock"], "observer-ticks", "unrelated prediction clock")
    xr.exact(history["lostEvents"], 0, "incomplete prediction history")
    gaps = history["zeroLayerFrames"]
    require(type(gaps) is list and len(gaps) == last - result["checkedProjections"], "prediction count")
    series = xr.document(xr.read(session / "projection-series.json", result["projectionSeriesSha256"]))
    images = xr.document(xr.read(session / "image-lifetimes.json", result["imageLifetimesSha256"]))
    pins = xr.document(xr.read(session / "pins.json", result["pinsSha256"]))
    attached = xr.document(xr.read(session / "lineage.json", pins["lineage.json"]))["checkpoints"][1]
    lifecycle = xr.document(xr.read(session / "lifecycle.json", pins["lifecycle.json"]))
    frames = [row["frame"] for row in series["projections"]]
    start = max(attached["ticks"], _active_start(lifecycle["events"], frames[0]))
    skipped, unavailable = _prediction_gaps(frames, images["images"], gaps, start, last)
    return dict(result, predictionHistorySha256=history_sha256, checkedPredictions=last,
                skipped=skipped, viewsUnavailable=unavailable, predictionProvenanceVerified=False)


def _prediction_gaps(frames, images, gaps, previous, last):
    # Only Predict increments sequence. Event polling yields have no frame
    # number. The exit request after pair 48 forbids trailing predictions.
    xr.exact(frames[-1]["key"]["frame"], last, "unexpected final prediction")
    session = frames[0]["events"][0]["session"]
    space = frames[0]["events"][2]["space"]
    ordinal = skipped = unavailable = display = 0
    pending = iter(gaps)
    for serial, (frame, image) in enumerate(zip(frames, images)):
        key = frame["key"]
        retirement = image["retirement"]
        while ordinal + 1 < key["frame"]:
            ordinal += 1
            row = next(pending, None)
            xr.fields(row, "key events fence completed")
            xr.fields(row["key"], " ".join(key))
            time = xr.integer(row["key"].get("predictedDisplayTime"), display + 1)
            xr.exact(row["key"], dict(key, frame=ordinal, predictedDisplayTime=time), "zero-layer identity")
            xr.exact(row["fence"], retirement["fence"], "different private fence")
            xr.exact(row["completed"], serial, "transfer on zero-layer frame")
            previous, located = _zero_layer(row["events"], previous, session, space, time)
            display = time
            skipped += int(not located)
            unavailable += int(located)
        require(previous < frame["events"][0]["ticks"] and display < key["predictedDisplayTime"],
                "prediction overlaps next projection")
        previous = retirement["ticks"]
        display = key["predictedDisplayTime"]
        ordinal += 1
    return skipped, unavailable


def _zero_layer(events, previous, session, space, time):
    require(type(events) is list and len(events) in (3, 4), "zero-layer event count")
    require(all(type(e) is dict for e in events), "zero-layer event")
    located = len(events) == 4
    expected = [dict(call="xrWaitFrame", predictedDisplayTime=time, shouldRender=located),
                dict(call="xrBeginFrame")]
    if located:
        sample = events[2]
        count = xr.integer(sample.get("viewCount"), 0, 2)
        orientation, position = sample.get("orientationValid"), sample.get("positionValid")
        require(type(orientation) is bool and type(position) is bool and
                not (count == 2 and orientation and position), "expected unavailable stereo views")
        expected.append(dict(call="xrLocateViews", configuration="PRIMARY_STEREO", space=space,
                             displayTime=time, viewCount=count, orientationValid=orientation,
                             positionValid=position))
    expected.append(dict(call="xrEndFrame", displayTime=time, layers=0))
    for event, details in zip(events, expected):
        tick = xr.integer(event.get("ticks"), previous + 1)
        xr.exact(event, dict(details, result=0, ticks=tick, session=session), "zero-layer call")
        previous = tick
    return previous, located


def verify_resource_history(session, *, resource_sha256, expected_eyes, **projections):
    """Check the single-sample V5 resource and command history against the submitted series."""
    result = verify_projection_series(session, **projections)
    history = xr.document(xr.read(session / "resource-history.json", resource_sha256))
    xr.fields(history, "projectionSeriesSha256 lostEvents eyes swapchain pairs")
    xr.exact(history["projectionSeriesSha256"], result["projectionSeriesSha256"], "different projection series")
    xr.exact(history["lostEvents"], 0, "incomplete resource history")
    pins = xr.document(xr.read(session / "pins.json", result["pinsSha256"]))
    chain = xr.document(xr.read(session / "color.json", pins["color.json"]))["chain"]
    formats = xr.document(xr.read(session / "formats.json", pins["formats.json"]))
    trace = xr.document(xr.read(session / "transfers.json", result["transfersSha256"]))
    _check_resources(history, expected_eyes, chain, formats, trace)
    return dict(result, resourceHistorySha256=resource_sha256, checkedResourcePairs=len(history["pairs"]),
                resourceProvenanceVerified=False)


def _check_resources(history, expected_eyes, chain, formats, trace):
    # Allocation identities cover the whole capture. Raw address reuse cannot
    # distinguish the fresh committed staging objects created by V5Stage.
    binding = trace["binding"]
    device = binding["device"]
    occupied = set(chain["textures"])
    occupied.update(binding[k] for k in ("device", "queue", "unityFence", "privateFence"))
    require(type(expected_eyes) is list and len(expected_eyes) == 2, "expected stereo resources")
    for eye in expected_eyes:
        identity = xr.integer(eye, 1, 2**64 - 1)
        require(identity not in occupied, "aliased Unity eye")
        occupied.add(identity)

    rgba, typeless = 28, 27
    xr.exact(formats["create"]["format"], rgba, "single-sample V5 format")

    def texture(identity, storage, slices, flags):
        return dict(texture=identity, device=device, dimension="TEXTURE2D", extent=chain["extent"],
                    storage=storage, arraySize=slices, mipLevels=1, samples=1, quality=0,
                    layout="UNKNOWN", flags=flags)

    eyes = history["eyes"]
    require(type(eyes) is list and len(eyes) == 2 and type(eyes[0]) is dict, "Unity eye records")
    storage = xr.integer(eyes[0].get("storage"))
    require(storage in (rgba, typeless), "Unity eye storage")
    xr.exact(eyes, [dict(texture(eye, storage, 1, "ALLOW_RENDER_TARGET"), view=rgba)
                    for eye in expected_eyes], "Unity eye descriptor")
    xr.exact(history["swapchain"], [texture(t, rgba, 2, "ALLOW_RENDER_TARGET")
                                    for t in chain["textures"]], "swapchain descriptors")
    pairs = history["pairs"]
    require(type(pairs) is list and len(pairs) == len(trace["pairs"]), "resource pair count")
    for pair, transfer in zip(pairs, trace["pairs"]):
        xr.fields(pair, "key staging unity private")
        xr.exact(pair["key"], transfer["key"], "resource frame identity")
        stage, _, copy, signal, _ = transfer["events"]
        outputs = stage["outputs"]
        require(occupied.isdisjoint(outputs), "reused staging allocation")
        occupied.update(outputs)
        xr.exact(pair["staging"], [dict(texture(t, rgba, 1, "NONE"), heap="DEFAULT", committed=True,
                                        initial="COPY_DEST") for t in outputs], "staging descriptors")

        # Copy.cpp records each full copy and its barrier before the next eye.
        commands = []
        for src, dst in zip(expected_eyes, outputs):
            commands.extend([dict(op="CopyResource", source=src, target=dst),
                             dict(op="transition", texture=dst, subresource=0,
                                  before="COPY_DEST", after="COPY_SOURCE")])
        states = [dict(texture=t, expected="COPY_SOURCE", current="COPY_SOURCE") for t in expected_eyes]
        xr.exact(pair["unity"], dict(fence=stage["fence"], ticket=stage["ticket"],
                                     states=states, commands=commands), "Unity staging commands")

        # D3D12Transfer::Record takes staged inputs already in COPY_SOURCE.
        target = copy["texture"]
        commands = [dict(op="transition", texture=target, subresource="ALL",
                         before="RENDER_TARGET", after="COPY_DEST")]
        for index, source in enumerate(outputs):
            commands.append(dict(op="CopyTextureRegion", source=source, sourceSlice=0,
                                 target=target, targetSlice=index, offset=[0, 0, 0], box=None))
        commands.append(dict(op="transition", texture=target, subresource="ALL",
                             before="COPY_DEST", after="RENDER_TARGET"))
        xr.exact(pair["private"], dict(queue=copy["queue"], fence=signal["fence"],
                                       value=signal["value"], commands=commands), "private copy commands")


def verify_callback_history(session, *, callback_sha256, expected_dispatch, **resources):
    """Replay the successful callbacks and final drain of a fresh V5 Mono process."""
    result = verify_resource_history(session, **resources)
    history = xr.document(xr.read(session / "callback-history.json", callback_sha256))
    xr.fields(history, "resourceHistorySha256 lostEvents clock dispatch boot pairs close")
    xr.exact(history["resourceHistorySha256"], result["resourceHistorySha256"], "different resource history")
    xr.exact(history["lostEvents"], 0, "incomplete callback history")
    xr.exact(history["clock"], "observer-ticks", "different callback clock")

    def read(name, digest):
        return xr.document(xr.read(session / name, digest))

    pins = read("pins.json", result["pinsSha256"])
    submit = read("submission.json", pins["submission.json"])
    lineage = read("lineage.json", pins["lineage.json"])
    series = read("projection-series.json", result["projectionSeriesSha256"])
    images = read("image-lifetimes.json", result["imageLifetimesSha256"])
    trace = read("transfers.json", result["transfersSha256"])
    _check_callbacks(history, expected_dispatch, resources["expected_eyes"], submit, lineage,
                     series["projections"], images["images"], trace)
    return dict(result, callbackHistorySha256=callback_sha256, checkedCallbacks=len(history["pairs"]),
                markerDrained=True, callbackProvenanceVerified=False)


def _callback_interval(events, expected, start, stop):
    require(type(events) is list and len(events) == len(expected), "callback event count")
    for event, details in zip(events, expected):
        require(type(event) is dict, "callback record")
        tick = xr.integer(event.get("ticks"))
        require(start < tick < stop, "callback outside ownership interval")
        xr.exact(event, dict(details, ticks=tick), "callback mismatch " + details["op"])
        start = tick


def _check_callbacks(history, dispatch, eyes, submit, lineage, projections, images, trace):
    xr.fields(dispatch, "issuer renderer reservedId")
    issuer = xr.integer(dispatch["issuer"], 1, 2**32 - 1)
    renderer = xr.integer(dispatch["renderer"], 1, 2**32 - 1)
    reserved = xr.integer(dispatch["reservedId"], 0, 2**31 - 1)
    require(issuer != renderer, "shared issuer and renderer")
    xr.exact(history["dispatch"], dispatch, "different callback binding")
    epoch = submit["key"]["epoch"]
    _callback_interval(history["boot"], [
        dict(op="issueBoot", thread=issuer, id=0),
        dict(op="Boot", thread=renderer, reservedId=reserved, epoch=epoch),
        dict(op="V5Initialized", thread=issuer, epoch=epoch, result=1),
    ], lineage["client"]["startTicks"], submit["created"])

    pairs = history["pairs"]
    require(type(pairs) is list and len(pairs) == len(projections), "callback pair count")
    for serial, (row, projection, image, pair) in enumerate(
            zip(pairs, projections, images, trace["pairs"]), 1):
        xr.fields(row, "key events retired")
        xr.exact(row["key"], pair["key"], "different scheduled frame")
        stage, ready, _, _, retire = pair["events"]
        # V5Schedule arms a GL serial. Copy consumes it and dispatches the
        # producer's reserved ID with a separate token, never the GL ID.
        locate = projection["frame"]["events"][2]["ticks"]
        acquire = image["events"][0]["ticks"]
        _callback_interval(row["events"], [
            dict(op="V5Schedule", thread=issuer, eyes=eyes, serial=serial, token=serial),
            dict(op="Copy", thread=renderer, serial=serial, eventId=reserved, token=serial),
            dict(op="ExecuteCommandList", thread=renderer, fence=stage["fence"],
                 before=stage["before"], ticket=stage["ticket"]),
            dict(op="V5Take", thread=issuer, token=serial, fence=ready["fence"],
                 completed=ready["completed"], outputs=stage["outputs"], result="Ready"),
        ], locate, acquire)
        xr.exact(row["retired"], dict(thread=issuer, fence=retire["fence"],
                                      completed=retire["completed"], ticks=image["retirement"]["ticks"]),
                 "different private completion")

    # DrainRoute destroys the session before V5Close offers its serial-zero
    # marker. Only successful renderer shutdown permits managed eye release.
    _callback_interval(history["close"], [
        dict(op="issueMarker", thread=issuer, id=0, session=submit["session"]),
        dict(op="Marker", thread=renderer, id=0, drained=True, unregistered=True),
        dict(op="V5Close", thread=issuer, result=1, detached=eyes),
        dict(op="Release", thread=issuer, texture=eyes[0]),
        dict(op="Release", thread=issuer, texture=eyes[1]),
    ], submit["destroyed"], lineage["exited"])
