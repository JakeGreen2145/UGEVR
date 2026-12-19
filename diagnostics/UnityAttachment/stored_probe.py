"""Versioned stored attachment fixtures. The default path is entirely offline."""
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
RESET_SOURCES = [probe.ROOT / "src/RebindingVisualAttachment.cs", probe.HERE / "StoredAttachmentResetProbe.cs"]
V1 = "stored-attachment-v1"
V2 = "stored-attachment-v2"
RECTS = {**probe.RECTS, "during0": (90, 60, 20, 40), "during1": (200, 170, 40, 20)}
RESET_RECTS = {
    "reset-adjusted": (140, 150, 40, 20),
    "reset-baseline": (170, 90, 40, 20),
    "reset-saved": (190, 130, 20, 40),
    "reset-restored": (170, 90, 40, 20),
    "reset-fault-restored": (170, 90, 40, 20),
}
MARKERS = ["poses and frame refusals", "scene replacement and draw restoration",
           "modified and removed rules refused"]
RESET_MARKERS = ["reset stale preview refused", "reset saved pose and restoration",
                 "reset saved records unchanged"]


def stage_controller(project):
    deployment = project / "controller"
    subprocess.run(["dotnet", "build", probe.ROOT / "controller/UGEVR.Controller", "-c", "Release",
                    "--artifacts-path", project / "controller-artifacts", "-o", deployment,
                    "-p:UseAppHost=false", "-p:DebugType=None", "-p:NuGetAudit=false", "-v:q"],
                   check=True, timeout=90)
    files = list(deployment.iterdir())
    probe.require(all(path.is_file() and not path.is_symlink() for path in files),
                  "expected a flat private controller deployment")
    hashes = {path.name: probe.sha(path) for path in sorted(files)}
    probe.require({"UGEVR.Controller.dll", "UGEVR.Controller.deps.json",
                   "UGEVR.Controller.runtimeconfig.json"} <= hashes.keys(), "incomplete private controller")
    return deployment, hashes


def verify_deployment(deployment, hashes):
    probe.require({path.name for path in deployment.iterdir()} == hashes.keys() and
                  all(probe.sha(deployment / name) == digest for name, digest in hashes.items()),
                  "private controller deployment changed")


def prepare(logs, store, build, deployment, hashes):
    cli = deployment / "UGEVR.Controller.dll"
    verify_deployment(deployment, hashes)
    probe.roundtrip(logs, store, build, cli)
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
        verify_deployment(deployment, hashes)
        raw = subprocess.check_output(["dotnet", cli, "attachment", *command, *args], timeout=15)
        (logs / (name + ".yaml")).write_bytes(raw)
    verify_deployment(deployment, hashes)
    validate_snapshot(logs, build)
    (logs / "stored-context.txt").write_text(
        "\n".join([str(deployment), str(store), probe.GAME, build] +
                  [f"{digest} {name}" for name, digest in hashes.items()]) + "\n", encoding="utf-8")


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


def verify_player_markers(log, reset=False):
    # Unity's player logger may append ASCII spaces to the message line.
    markers = [line.rstrip(" ") for line in log.splitlines()
               if line.startswith(("STORED ", "ATTACH end "))]
    expected = MARKERS[:2] + RESET_MARKERS + MARKERS[2:] if reset else MARKERS
    probe.require(markers == ["STORED " + marker for marker in expected] + ["ATTACH end 0"],
                  "player markers")


def replay(logs):
    run = json.loads((logs / "run.json").read_text())
    probe.require(run["schema"] in (V1, V2) and run["exit"] == 0, "player exit")
    reset = run["schema"] == V2
    validate_snapshot(logs, run["hashes"]["Assembly-CSharp.dll"])
    context = (logs / "stored-context.txt").read_text(encoding="utf-8").splitlines()
    probe.require(context[2:4] == [probe.GAME, run["hashes"]["Assembly-CSharp.dll"]] and
                  context[4:] == [f"{digest} {name}" for name, digest in run["controller"].items()],
                  "controller deployment receipt")
    verify_player_markers((logs / "player.log").read_text(errors="replace"), reset)
    if reset:
        probe.require(all(path.name in run["hashes"] for path in RESET_SOURCES), "reset fixture fingerprints")
        for after, before in (("reset-resolved", "resolved"), ("reset-aim", "other-calibration")):
            probe.require(probe.parse((logs / (after + ".yaml")).read_bytes()) ==
                          probe.parse((logs / (before + ".yaml")).read_bytes()), "reset saved records changed")
    images = {}
    for name, rectangle in (RECTS | RESET_RECTS if reset else RECTS).items():
        raw = (logs / (name + ".rgb")).read_bytes()
        probe.require(raw == probe.rectangle(rectangle), "unexpected RGB pixels in " + name)
        images[name] = hashlib.sha256(raw).hexdigest()
    return {"passed": True, "build": run["hashes"]["Assembly-CSharp.dll"], "images": images}


def launch(project, logs, deployment, controller_hashes, schema):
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
    files = [exe, assembly, *(project / "Assets").rglob("*.cs")]
    hashes = {path.name: probe.sha(path) for path in files}
    prepare(logs, project / "profiles", hashes[assembly.name], deployment, controller_hashes)
    code, player_ms = probe.invoke(project, exe, ["-force-d3d11", "-screen-fullscreen", "0",
                                   "--" + schema], logs / "player.log", 60)
    (logs / "run.json").write_text(json.dumps(dict(schema=schema, hashes=hashes,
                                                   controller=controller_hashes,
                                                   exit=code, buildMs=build_ms, playerMs=player_ms), indent=2))
    probe.require(all(probe.sha(path) == hashes[path.name] for path in files), "build changed")
    verify_deployment(deployment, controller_hashes)
    print(json.dumps(replay(logs)))


def main():
    parser = argparse.ArgumentParser()
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--run-player", action="store_true")
    mode.add_argument("--replay", type=Path)
    parser.add_argument("--reset-v2", action="store_true", help="Stage the reset fixture instead of v1")
    args = parser.parse_args()
    if args.replay:
        if args.reset_v2:
            parser.error("--replay selects the mode from the retained receipt")
        print(json.dumps(replay(args.replay)))
        return
    schema = V2 if args.reset_v2 else V1
    build_dir = probe.ROOT / "build"
    build_dir.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=schema + "-", dir=build_dir) as folder:
        project = Path(folder)
        deployment, controller_hashes = stage_controller(project)
        probe.stage(project, EXTRA + RESET_SOURCES if args.reset_v2 else EXTRA)
        offline = project / "offline"
        offline.mkdir()
        prepare(offline, offline / "profiles", probe.sha(project / "compile.dll"), deployment, controller_hashes)
        subprocess.run(["dotnet", "run", "--project", probe.ROOT / "tests/VisualAttachment", "-c", "Release",
                        "--", offline], check=True, timeout=60)
        if args.run_player:
            launch(project, probe.ROOT / "evidence" / (schema + "-" + uuid.uuid4().hex),
                   deployment, controller_hashes, schema)


if __name__ == "__main__":
    main()
