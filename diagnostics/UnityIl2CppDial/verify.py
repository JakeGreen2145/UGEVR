"""Read-only replay. Capture exits separately from the Unity logs."""
import hashlib
import json
from pathlib import Path
import sys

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


def trace(text, build_exit, player_exit):
    if any(type(value) is not int or value != 0 for value in (build_exit, player_exit)):
        raise ValueError("Expected two observed numeric zero exits")
    lines = text.splitlines()
    events = tuple(line[len(PREFIX):] for line in lines if line.startswith(PREFIX))
    if events != EXPECTED or any("SIMULATED" in line or "Exception:" in line for line in lines):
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


def replay(root):
    result = json.loads((root / "result.json").read_bytes())
    if result["before"] != identities(root):
        raise ValueError("Changed player inputs")
    trace((root / "player.log").read_text(encoding="utf-8-sig"), result["buildExit"], result["playerExit"])


if __name__ == "__main__":
    replay(Path(sys.argv[1]))
    print("Matched retained IL2CPP dial trace and player input hashes")
