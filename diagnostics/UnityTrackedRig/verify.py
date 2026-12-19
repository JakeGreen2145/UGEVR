"""Read-only verification of the private rig player's ordered lifecycle."""
import hashlib
import json
from pathlib import Path
import sys

PREFIX = "UGEVR_RIG "
EVENTS = [
    "generation=7 callbacks=3 staleReset=Expired reset=2 movement=verified",
    "destroyed=right remaining=unchanged disconnect=Ok",
    "deferred=right nextFrame=destroyed",
    "unloaded=first targets=destroyed",
    "retired=expired replacement=unchanged",
    "generation=8 callbacks=2 stalePublish=Expired staleReset=Expired staleStop=Expired",
    "disabled=expired stop=Ok",
    "unloaded=second targets=destroyed",
    "probe complete",
]


def digest(path):
    if not path.is_file() or not path.stat().st_size:
        raise ValueError("Missing input " + str(path))
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def identities(root):
    player = root / "Player"
    data = player / "Rig_Data"
    native = list((data / "Plugins").rglob("*.dll"))
    if len(native) != 1 or native[0].name != "UGEVR.OpenXR.dll" or (player / "GameAssembly.dll").exists():
        raise ValueError("Expected only the private pose publisher in Mono plugins")
    managed = data / "Managed"
    paths = [player / "Rig.exe", player / "UnityPlayer.dll", managed / "Assembly-CSharp.dll",
             managed / "UGEVR.Pose.dll", native[0]]
    if digest(native[0]) != digest(root / "Assets/Plugins/x86_64/UGEVR.OpenXR.dll"):
        raise ValueError("Unexpected native publisher")
    return {path.relative_to(player).as_posix(): digest(path) for path in paths}


def replay(root):
    result = json.loads((root / "result.json").read_bytes())
    for key in ("buildExit", "playerExit"):
        if type(result.get(key)) is not int or result[key] != 0:
            raise ValueError("Expected numeric zero " + key)
    if result.get("before") != identities(root):
        raise ValueError("Player inputs changed")
    log = (root / "player.log").read_text(encoding="utf-8-sig")
    messages = [line[len(PREFIX):].removesuffix(" ")
                for line in log.split("\n") if line.startswith(PREFIX)]
    if messages != EVENTS or "Exception:" in log or "SIMULATED" in log:
        raise ValueError("Incomplete or unexpected rig trace")


if __name__ == "__main__":
    replay(Path(sys.argv[1]))
    print("Matched private rig inputs and ordered lifecycle")
