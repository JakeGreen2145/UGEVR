"""Version 1 stored attachment fixture. The default path is entirely offline."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import uuid

import probe

EXTRA = [probe.ROOT / "src/StoredVisualAttachment.cs",
         probe.HERE / "StoredAttachmentProbe.cs", probe.HERE / "StoredAttachmentCli.cs"]
RECTS = {**probe.RECTS, "during0": (90, 60, 20, 40), "during1": (200, 170, 40, 20)}
MARKERS = ["poses and frame refusals", "scene replacement and draw restoration",
           "modified and removed rules refused"]


def prepare(logs, store, build):
    probe.roundtrip(logs, store, build)
    args = ["--storage-root", store, "--game-id", probe.GAME, "--build-sha256", build,
            "--selector-revision", "1"]
    commands = {
        "rule": ["save", "--expected-revision", "0", "--source", "RightGrip"],
        "calibration": ["save-calibration", "--expected-revision", "0", "--source", "RightGrip",
                        "--offset-world", "0.5,0.25,0.125",
                        "--rotation-xyzw", "0,0,0.7071067811865476,0.7071067811865476"],
        "other-calibration": ["save-calibration", "--expected-revision", "0", "--source", "RightAim",
                              "--offset-world", "-9,-8,-7", "--rotation-xyzw", "0,0,0,1"],
        "resolved": ["resolve", "--rule-revision", "1", "--calibration-revision", "1"],
    }
    for name, command in commands.items():
        raw = subprocess.check_output(["dotnet", probe.CLI, "attachment", *command, *args], timeout=15)
        (logs / (name + ".yaml")).write_bytes(raw)
    validate_snapshot(logs, build)
    (logs / "stored-context.txt").write_text(
        "\n".join([str(probe.CLI), str(store), probe.GAME, build]) + "\n", encoding="utf-8")


def validate_snapshot(logs, build):
    loaded = probe.parse((logs / "load.yaml").read_bytes())
    probe.require(loaded == probe.proposal(build, "1"), "selector identity")
    canonical = "".join(f"{key}: {json.dumps(value)}\n" for key, value in sorted(loaded.items()))
    selector_hash = hashlib.sha256(canonical.encode("utf-8")).hexdigest()
    snapshot = probe.parse((logs / "resolved.yaml").read_bytes())
    rule = probe.parse((logs / "rule.yaml").read_bytes())
    calibration = probe.parse((logs / "calibration.yaml").read_bytes())
    other = probe.parse((logs / "other-calibration.yaml").read_bytes())
    probe.require(other["source"] == "RightAim" and other["offset_world"] == "-9,-8,-7",
                  "independent aim calibration")
    probe.require(rule["source"] == calibration["source"] == "RightGrip" and
                  rule["selector_sha256"] == calibration["selector_sha256"] ==
                  other["selector_sha256"] == selector_hash and
                  rule["revision"] == calibration["revision"] == other["revision"] == "1" and
                  calibration["offset_world"] == "0.5,0.25,0.125" and
                  calibration["rotation_xyzw"] == "0,0,0.7071067811865476,0.7071067811865476",
                  "reviewed rule and calibration")
    expected = {key: value for key, value in loaded.items() if key != "revision"}
    expected.update(kind="visual_attachment_snapshot", selector_revision="1", rule_revision="1",
                    calibration_revision="1", source="RightGrip",
                    selector_sha256=rule["selector_sha256"], offset_world=calibration["offset_world"],
                    rotation_xyzw=calibration["rotation_xyzw"])
    probe.require(snapshot == expected, "resolved snapshot mismatch")


def replay(logs):
    run = json.loads((logs / "run.json").read_text())
    probe.require(run["schema"] == "stored-attachment-v1" and run["exit"] == 0, "player exit")
    validate_snapshot(logs, run["hashes"]["Assembly-CSharp.dll"])
    lines = (logs / "player.log").read_text(errors="replace").splitlines()
    probe.require([line for line in lines if line.startswith("STORED ")] ==
                  ["STORED " + marker for marker in MARKERS] and "ATTACH end 0" in lines, "player markers")
    images = {}
    for name, rectangle in RECTS.items():
        raw = (logs / (name + ".rgb")).read_bytes()
        probe.require(raw == probe.rectangle(rectangle), "unexpected RGB pixels in " + name)
        images[name] = hashlib.sha256(raw).hexdigest()
    return {"passed": True, "build": run["hashes"]["Assembly-CSharp.dll"], "images": images}


def launch(project, logs):
    subprocess.run(["powershell", "-NoProfile", "-Command",
                    "if(Get-Process Unity,AttachmentProbe,Firewatch,OuterWilds,vrserver,vrmonitor "
                    "-ErrorAction SilentlyContinue){exit 1}"], check=True, timeout=15)
    logs.mkdir(parents=True)
    print(logs, flush=True)
    code, build_ms = probe.invoke(project, probe.EDITOR, ["-batchmode", "-quit", "-projectPath", project,
                                  "-executeMethod", "BuildAttachment.Build"], logs / "editor.log", 240)
    probe.require(code == 0, "editor failed")
    exe = project / "Player/AttachmentProbe.exe"
    assembly = project / "Player/AttachmentProbe_Data/Managed/Assembly-CSharp.dll"
    files = [exe, assembly, probe.CLI, *(project / "Assets").rglob("*.cs")]
    hashes = {path.name: probe.sha(path) for path in files}
    prepare(logs, project / "profiles", hashes[assembly.name])
    code, player_ms = probe.invoke(project, exe, ["-force-d3d11", "-screen-fullscreen", "0",
                                   "--stored-attachment-v1"], logs / "player.log", 60)
    (logs / "run.json").write_text(json.dumps(dict(schema="stored-attachment-v1", hashes=hashes,
                                                   exit=code, buildMs=build_ms, playerMs=player_ms), indent=2))
    probe.require(all(probe.sha(path) == hashes[path.name] for path in files), "build changed")
    print(json.dumps(replay(logs)))


def main():
    parser = argparse.ArgumentParser()
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--run-player", action="store_true")
    mode.add_argument("--replay", type=Path)
    args = parser.parse_args()
    if args.replay:
        print(json.dumps(replay(args.replay)))
        return
    subprocess.run(["dotnet", "build", probe.ROOT / "controller/UGEVR.Controller", "-c", "Release",
                    "-p:NuGetAudit=false", "-v:q"], check=True, timeout=90)
    build_dir = probe.ROOT / "build"
    build_dir.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="stored-attachment-v1-", dir=build_dir) as folder:
        project = Path(folder)
        probe.stage(project, EXTRA)
        offline = project / "offline"
        offline.mkdir()
        prepare(offline, offline / "profiles", probe.sha(project / "compile.dll"))
        subprocess.run(["dotnet", "run", "--project", probe.ROOT / "tests/VisualAttachment", "-c", "Release",
                        "--", offline], check=True, timeout=60)
        if args.run_player:
            launch(project, probe.ROOT / "evidence" / ("stored-attachment-v1-" + uuid.uuid4().hex))


if __name__ == "__main__":
    main()
