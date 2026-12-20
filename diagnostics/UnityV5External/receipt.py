"""Read-only V5 projection evidence. No device or runtime access."""
from hashlib import sha256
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
