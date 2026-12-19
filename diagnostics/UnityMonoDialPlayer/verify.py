"""Read-only replay of a retained Mono driver run. Never launch the player."""
import hashlib
import json
from pathlib import Path
import sys


PREFIX = "UGEVR_MONO_DIAL "
EXPECTED = [
    "first=unique approval=unused",
    "unloaded=first unused=destroyed",
    "sameSelector=true stale=refused level=37 captured=37 calls=1",
    "unloaded=replacement complete",
    "complete",
]
FILES = ("MonoDial.exe", "UnityPlayer.dll", "MonoDial_Data/Managed/Assembly-CSharp.dll")


def identities(root):
    player = root / "Player"
    if (player / "GameAssembly.dll").exists():
        raise ValueError("Unexpected IL2CPP assembly")
    result = {}
    for name in FILES:
        path = player / name
        if not path.is_file() or path.stat().st_size == 0:
            raise ValueError("Missing Mono input " + name)
        with path.open("rb") as stream:
            result[name] = hashlib.file_digest(stream, "sha256").hexdigest()
    return result


def replay(root):
    receipt = json.loads((root / "result.json").read_bytes())
    for key in ("buildExit", "playerExit"):
        if type(receipt.get(key)) is not int or receipt[key] != 0:
            raise ValueError("Expected numeric zero " + key)
    if receipt["before"] != identities(root):
        raise ValueError("Mono player inputs changed")
    log = (root / "player.log").read_text(encoding="utf-8-sig")
    # Unity 2019.4 Mono can append one ASCII space to Debug.Log output.
    # read_text normalizes CRLF. Other whitespace is part of the evidence.
    messages = [line[len(PREFIX):].removesuffix(" ")
                for line in log.split("\n") if line.startswith(PREFIX)]
    if messages != EXPECTED or any(item in log for item in ("SIMULATED", "Exception:", "UGEVR_DIAL ")):
        raise ValueError("Expected exact Mono replacement and cleanup trace")


if __name__ == "__main__":
    replay(Path(sys.argv[1]))
    print("Matched Mono dial player inputs and ordered replacement trace")
