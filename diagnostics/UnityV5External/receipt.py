"""Read-only V5 projection evidence. No device or runtime access."""
from hashlib import sha256
import json
from pathlib import Path
import re

from diagnostics import steamxr_evidence as xr
from diagnostics.v5_projection_evidence import match_witness, submitted, verify_presentation


def require(condition, message):
    if not condition:
        raise ValueError(message)


def commands(session, player, loader, approved_digest):
    """Construct the sole external profile. The digest must come from independent approval."""
    session, player, loader = map(Path, (session, player, loader))
    require(re.fullmatch(r"openvr-[0-9a-f]{32}", session.name), "run")
    for path in (session, player, loader):
        require(path.is_absolute() and path.resolve(strict=True) == path, "absolute canonical path")
    require(session.is_dir() and not (session / "player.log").exists() and
            not (session / "visibility.json").exists(), "fresh session")
    require(player.name == "V5Mono.exe" and player.is_file() and
            not any(p.name.lower() in {"openxr_loader.dll", "openvr_api.dll", "warphost.dll"}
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
                presentTicks=present, clockProvenanceVerified=False)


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
