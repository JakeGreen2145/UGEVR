"""Read-only verification of the private rig player's ordered lifecycle."""
import argparse
import hashlib
import json
from pathlib import Path

PREFIX = "UGEVR_RIG "
AOT_EVENT = "backend=il2cpp windows=x64 unity=2019.4.31f1"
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


def identities(root, *, il2cpp=False):
    player = root / "Player"
    data = player / "Rig_Data"
    native = list((data / "Plugins").rglob("*.dll"))
    if len(native) != 1 or native[0].name != "UGEVR.OpenXR.dll":
        raise ValueError("Expected only the private pose publisher")
    managed = data / "Managed"
    paths = [player / "Rig.exe", player / "UnityPlayer.dll", native[0]]
    assembly = player / "GameAssembly.dll"
    metadata = data / "il2cpp_data/Metadata/global-metadata.dat"
    if il2cpp:
        if ((managed / "Assembly-CSharp.dll").exists() or (managed / "UGEVR.Pose.dll").exists() or
                (player / "MonoBleedingEdge").exists() or
                (root / "Assets/Plugins/UGEVR.Pose.dll").exists()):
            raise ValueError("Unexpected Mono inputs for IL2CPP")
        paths.extend([assembly, metadata])
    else:
        if assembly.exists() or metadata.exists():
            raise ValueError("Unexpected IL2CPP inputs for Mono")
        paths.extend([managed / "Assembly-CSharp.dll", managed / "UGEVR.Pose.dll"])
    if digest(native[0]) != digest(root / "Assets/Plugins/x86_64/UGEVR.OpenXR.dll"):
        raise ValueError("Unexpected native publisher")
    return {path.relative_to(player).as_posix(): digest(path) for path in paths}


def replay(root, *, il2cpp=False):
    result = json.loads((root / "result.json").read_bytes())
    for key in ("buildExit", "playerExit"):
        if type(result.get(key)) is not int or result[key] != 0:
            raise ValueError("Expected numeric zero " + key)
    if result.get("before") != identities(root, il2cpp=il2cpp):
        raise ValueError("Player inputs changed")
    log = (root / "player.log").read_text(encoding="utf-8-sig")
    messages = [line[len(PREFIX):].removesuffix(" ")
                for line in log.split("\n") if line.startswith(PREFIX)]
    expected = [AOT_EVENT, *EVENTS] if il2cpp else EVENTS
    if messages != expected or "Exception:" in log or "SIMULATED" in log:
        raise ValueError("Incomplete or unexpected rig trace")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(allow_abbrev=False)
    parser.add_argument("root", type=Path)
    parser.add_argument("--il2cpp", action="store_true")
    args = parser.parse_args()
    replay(args.root, il2cpp=args.il2cpp)
    print("Matched private rig inputs and ordered lifecycle")
