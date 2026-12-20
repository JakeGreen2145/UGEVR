"""Read-only replay. Capture exits separately from the Unity logs."""
import argparse
import hashlib
import json
from pathlib import Path
import re

PREFIX = "UGEVR_DIAL "
EXPECTED = (
    "backend=il2cpp windows=x64 unity=2019.4.31f1",
    "metadata=Level:Int32:get,set Capture:Void()",
    "lookup=unique level=37 captured=37 calls=1 replay=stale",
    "old=destroyed replacement=approved calls=1 revoked=stale",
    "ambiguous=refused cleanup=complete",
    "scene=unloaded callback=1 unspent=destroyed",
    "sameSelector=true stale=refused level=37 captured=37 calls=1",
    "replacement=unloaded",
    "complete",
)
FILES = ("DialProbe.exe", "GameAssembly.dll", "UnityPlayer.dll",
         "DialProbe_Data/il2cpp_data/Metadata/global-metadata.dat")


TICK = re.compile(r"late=([1-9][0-9]?) frame=(0|[1-9][0-9]{0,9}) thread=([1-9][0-9]{0,9}) "
                  r"generation=([12]) instance=(-?[1-9][0-9]{0,9}) phase=([a-z0-9-]+) reads=([012])")


def late_trace(events):
    if len(events) != 15 or events[:2] != EXPECTED[:2] or events[-1] != "complete":
        raise ValueError("Expected late IL2CPP trace")
    owner = first = prior = previous_id = None
    for generation in (1, 2):
        offset = 2 + (generation - 1) * 6
        phases = ("waiting" if generation == 1 else "stale-refused", "read0", "read37", "silent", "silent")
        for index, expected in enumerate(phases):
            match = TICK.fullmatch(events[offset + index])
            if not match:
                raise ValueError("Malformed LateUpdate")
            ordinal, frame, thread, gen, instance = map(int, match.groups()[:5])
            if owner is None:
                owner, first = thread, frame
            if index == 0:
                if previous_id == instance:
                    raise ValueError("Replacement identity reused")
                previous_id = instance
            if (ordinal != (generation - 1) * 5 + index + 1 or gen != generation or
                    instance != previous_id or thread != owner or not -(2**31) <= instance < 2**31 or
                    max(frame, thread) >= 2**31 or frame - first > 120 or
                    (prior is not None and (frame <= prior or (index and frame != prior + 1))) or
                    match[6] != expected or int(match[7]) != min(index, 2)):
                raise ValueError("Unexpected LateUpdate ordering, identity or effect")
            prior = frame
        if events[offset + 5] != f"retired={generation} unloads=1 destroyed=true stale=refused calls=1":
            raise ValueError("Missing exact retirement")


def trace(text, build_exit, player_exit, late=False):
    if any(type(value) is not int or value != 0 for value in (build_exit, player_exit)):
        raise ValueError("Expected two observed numeric zero exits")
    lines = text.splitlines()
    events = tuple(line[len(PREFIX):] for line in lines if line.startswith(PREFIX))
    if any("SIMULATED" in line or "Exception:" in line for line in lines):
        raise ValueError("Unexpected player error or simulated input")
    if late:
        late_trace(events)
    elif events != EXPECTED:
        raise ValueError("Expected exact IL2CPP metadata, lifecycle and cleanup trace")


def identities(root):
    files = {}
    for name in FILES:
        path = root / "Player" / name
        if not path.is_file() or not path.stat().st_size:
            raise ValueError("Missing player input " + name)
        with path.open("rb") as stream:
            files[name] = hashlib.file_digest(stream, "sha256").hexdigest()
    return files


def inventory_digest(files):
    return hashlib.sha256(json.dumps(files, sort_keys=True, separators=(",", ":")).encode()).hexdigest()


def replay(root, late=None):
    result = json.loads((root / "result.json").read_bytes())
    files = identities(root)
    if result["before"] != files:
        raise ValueError("Changed player inputs")
    raw = (root / "player.log").read_bytes()
    if late is not None and tuple(late) != (inventory_digest(files), hashlib.sha256(raw).hexdigest()):
        raise ValueError("Late player inventory or log pin mismatch")
    trace(raw.decode("utf-8-sig"), result["buildExit"], result["playerExit"], late is not None)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("root", type=Path)
    parser.add_argument("--late", nargs=2, metavar=("BEFORE_SHA256", "LOG_SHA256"))
    args = parser.parse_args()
    replay(args.root, args.late)
    print("Matched retained IL2CPP dial trace and player input hashes")
