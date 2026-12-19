"""Read-only replay of a retained IL2CPP build and one associated player run."""
import json
from pathlib import Path
import sys

from probe import EXE, PLUGIN, REVISION, digest, inventory, require, verify


def replay(folder):
    root = folder.parent
    run = json.loads((folder / "run.json").read_bytes())
    require(type(run.get("exit")) is int and run["exit"] == 0 and "timeout" not in run,
            "Unsuccessful player exit")
    log = folder / "player.log"
    require(digest(log) == run["log"], "Player log changed")

    def bound(file, expected):
        path = root / file
        require(digest(path) == expected, f"Changed {file}")
        return json.loads(path.read_bytes())

    build = bound("build.json", run["build"])
    inputs = bound("inputs.json", build["inputs"])
    module = bound("module.json", build["module"])
    require(inputs["revision"] == REVISION and "UnityPlayer.dll" in module["variation"] and
            "build/deploy/net471/il2cpp.exe" in module["backend"], "Missing AOT inputs")
    require(digest(root / "editor.log") == build["editor_log"], "Editor log changed")
    player = root / "Player"
    files = inventory(player)
    require(files == build["player"], "Player inventory changed")
    for name in (EXE, "GameAssembly.dll", "UnityPlayer.dll",
                 "Il2CppCamera_Data/il2cpp_data/Metadata/global-metadata.dat"):
        require(name in files and (player / name).stat().st_size > 0, f"Missing {name}")
    dlls = [value for name, value in files.items() if Path(name).name == PLUGIN]
    require(dlls == [inputs["assets"]["Plugins/x86_64/" + PLUGIN]], "Plugin identity mismatch")
    require(all(build["assets"].get(k) == v for k, v in inputs["assets"].items()),
            "Staged inputs differ from build")
    require(run["arguments"] == [str(player / EXE), "-batchmode", "-nographics", "-logFile", str(log)],
            "Run path or arguments changed")
    verify(log.read_text(encoding="utf-8", errors="replace"))
    return dict(evidence="controlled-il2cpp-camera", build=run["build"],
                gameAssembly=files["GameAssembly.dll"], callbacks=8, generations=4)


if __name__ == "__main__":
    print(json.dumps(replay(Path(sys.argv[1]).resolve())))
