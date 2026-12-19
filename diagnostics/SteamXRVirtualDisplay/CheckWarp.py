"""Join a private WARP readback to the synthetic #563 trace. No player or server."""
from hashlib import sha256
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from diagnostics import v5_projection_evidence as v5
from tests.test_steamxr_evidence import SteamXREvidence


def digest(data):
    return sha256(data).hexdigest()


def check(case):
    meta = json.loads(Path("warp.json").read_bytes())
    raster = Path("warp.bgra").read_bytes()
    case.assertGreater(meta["sourcePitch"], meta["pitch"])
    case.assertEqual(meta["pitch"], 8192)
    case.assertEqual(len(raster), 8192 * 1024)
    case.assertEqual(meta["frameId"], 1200)
    case.assertEqual(meta["ticks"], 80)
    case.configure_v5()
    luid = meta["luid"]
    # Leave the independently generated expected colors and selected client
    # frame untouched. Only the software device identity varies by machine.
    for name in ("visibility.json", "submission.json"):
        case.docs[name]["key"]["luid"] = luid
    case.docs["submission.json"]["adapter"] = luid
    pins = case.save(case.docs)
    observer = case.capture()
    event = observer["events"][4]
    case.assertEqual(event["kind"], "present")
    event.update(luid=luid, pitch=meta["pitch"], ticks=meta["ticks"], frameId=meta["frameId"])
    # Discard the helper's placeholder surface before any replay.
    payload = case.base / "present.bgra"
    payload.unlink()
    client = case.docs["lineage.json"]["client"]

    def row(n):
        time = n * 11111111
        left, right = [digest(f"1:{n}:{time}:{eye}".encode())[:4] for eye in "LR"]
        return f"V5_EXTERNAL retired 1 1 1 {n} {time} {luid} {left} {right}"

    def verify(pixels, frames, adapter=luid):
        event["sha256"] = digest(pixels)
        journal = json.dumps(observer).encode()
        (case.base / "observer.json").write_bytes(journal)
        payload.write_bytes(pixels)
        lines = [f"V5_EXTERNAL begin {case.base.name} 9500 30", *map(row, frames),
                 "V5_EXTERNAL xrRequestExitSession=0", "V5_EXTERNAL STOPPING xrEndSession=0",
                 "V5_EXTERNAL closed 48 96"]
        log = "\n".join(lines).encode()
        (case.base / "player.log").write_bytes(log)
        return v5.verify_presentation(case.base, pins_sha256=pins, journal_sha256=digest(journal),
                                      player_sha256=digest(log), client=client, luid=adapter)

    frames = range(1, 49)
    result = verify(raster, frames)
    case.assertEqual(result["retiredPairs"], 48)
    case.assertEqual(result["key"]["frame"], 7)
    case.assertEqual(result["compositorFrameId"], 1200)
    case.assertFalse(result["openXRBindingVerified"])
    with case.assertRaisesRegex(ValueError, "binding"):
        verify(raster, frames, f"{int(luid, 16) ^ 1:016x}")
    with case.assertRaisesRegex(ValueError, "unsubmitted"):
        verify(raster, [n for n in range(1, 50) if n != 7])
    swapped = b"".join(raster[start + 4096:start + 8192] + raster[start:start + 4096]
                       for start in range(0, len(raster), 8192))
    with case.assertRaisesRegex(ValueError, "unsubmitted"):
        verify(swapped, frames)
    print("PASS #563 synthetic 48-row trace, client frame 7 / present 1200, "
          "wrong adapter, missing selected key and swapped WARP eyes refused")


if __name__ == "__main__":
    fixture = SteamXREvidence()
    try:
        fixture.setUp()
        check(fixture)
    finally:
        fixture.doCleanups()
