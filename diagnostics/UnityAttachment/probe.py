"""Controlled Unity 2019 visual attachment check. No automatic player launch."""
import argparse
import hashlib
import json
import os
import re
from pathlib import Path
import shutil
import subprocess
import tempfile
import time
import uuid

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
EDITOR = Path(r"C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe")
CLI = ROOT / "controller/UGEVR.Controller/bin/Release/net10.0/UGEVR.Controller.dll"
GAME = "assigned:528155be-155d-4a9e-8ef6-61ebdb6cdadd"
SOURCES = ["AuthoringBrowser", "AuthoringSelector", "VisualAttachment", "TrackingMath", "CameraOffset"]
RECTS = {"before": (140, 110, 40, 20), "during0": (80, 70, 40, 20),
         "after0": (140, 110, 40, 20), "during1": (210, 160, 20, 40),
         "after1": (140, 110, 40, 20), "replacement": (140, 110, 40, 20)}


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def proposal(build, revision):
    return dict(schema_version="1", game_id=GAME, build_sha256=build, revision=revision,
                scene_name="Attachment", path_count="2", path_0="Approved", path_1="Marker", component_type="")


def parse(raw):
    fields = {}
    for row in raw.decode("utf-8-sig").splitlines():
        key, value = row.split(":", 1)
        require(key not in fields, "duplicate selector field")
        fields[key] = json.loads(value)
    return fields


def mapped(fields):
    require(fields["component_type"] == "" and fields["path_count"] == "2", "expected GameObject")
    return "\n".join(fields[k] for k in ("scene_name", "path_0", "path_1", "revision")) + "\n"


def roundtrip(logs, store, build, cli=CLI):
    path = logs / "proposal.yaml"
    path.write_text("".join(f"{k}: {json.dumps(v)}\n" for k, v in proposal(build, "0").items()))
    for action in ("save", "load"):
        args = ["dotnet", cli, "selector", action, "--storage-root", store, "--game-id", GAME,
                "--build-sha256", build]
        if action == "save":
            args.extend(["--input", path])
        raw = subprocess.check_output(args, timeout=15)
        (logs / (action + ".yaml")).write_bytes(raw)
        fields = parse(raw)
        require(fields == proposal(build, "1"), "unexpected selector " + action)
    (logs / "loaded.txt").write_bytes(mapped(fields).encode("ascii"))


def rectangle(box):
    x, y, width, height = box
    image = bytearray(320 * 240 * 3)
    for row in range(y, y + height):
        start = (row * 320 + x) * 3
        image[start:start+width*3] = bytes([0, 255, 0]) * width
    return image


def check_image(name, raw):
    want = rectangle(RECTS[name])
    if raw != want:
        mismatch = next((i for i, pair in enumerate(zip(raw, want)) if pair[0] != pair[1]), None)
        raise ValueError(f"{name} expected {RECTS[name]} first differing RGB byte {mismatch}, size {len(raw)}")


def replay(logs):
    run = json.loads((logs / "run.json").read_text())
    names = {"AttachmentProbe.exe", "Assembly-CSharp.dll", "UGEVR.Controller.dll",
             "AttachmentProbe.cs", "BuildAttachment.cs"} | {s + ".cs" for s in SOURCES}
    hashes = run["hashes"]
    require(set(hashes) == names and all(re.fullmatch("[0-9a-f]{64}", value)
            for value in [run["originalSelector"], *hashes.values()]), "build fingerprints")
    build = hashes["Assembly-CSharp.dll"]
    for action in ("proposal", "save", "load"):
        fields = parse((logs / (action + ".yaml")).read_bytes())
        require(fields == proposal(build, "0" if action == "proposal" else "1"), action + " selector mismatch")
    require((logs / "loaded.txt").read_text() == mapped(fields), "selector transfer")
    lines = [s.strip() for s in (logs / "player.log").read_text(errors="replace").splitlines()
             if s.startswith("ATTACH ")]
    expected = ["2019.4.31f1 Direct3D11 Attachment Approved Marker 1", "restored 0 False",
                "restored 1 True", "draw fault restored", "duplicate Ambiguous",
                "replacement Stale draws=2", "end 0"]
    for i, item in enumerate(expected):
        require(i < len(lines) and lines[i] == "ATTACH " + item, "missing or invalid " + item)
    require(len(lines) == len(expected) and run["exit"] == 0, "unclean player")
    images = {}
    for name in RECTS:
        raw = (logs / (name + ".rgb")).read_bytes()
        check_image(name, raw)
        images[name] = hashlib.sha256(raw).hexdigest()
    return dict(passed=True, evidence="controlled-unity-synthetic-poses", build=build,
                attachment=hashes["VisualAttachment.cs"], controller=hashes["UGEVR.Controller.dll"], images=images)


def stage(project, extra_sources=()):
    assets = project / "Assets"
    for folder in ("Assets/Editor", "Packages", "ProjectSettings"):
        (project / folder).mkdir(parents=True)
    (project / "Packages/manifest.json").write_text('{"dependencies":{"com.unity.modules.physics":"1.0.0"}}')
    (project / "ProjectSettings/ProjectVersion.txt").write_text("m_EditorVersion: 2019.4.31f1\n")
    for stem in SOURCES:
        data = (ROOT / "src" / (stem + ".cs")).read_bytes()
        if stem == "AuthoringSelector" and data.startswith(b"#nullable disable"):
            data = data.split(b"\n", 1)[1]  # Unity 2019 C# compiler predates nullable annotations.
        (assets / (stem + ".cs")).write_bytes(data)
    shutil.copyfile(HERE / "BuildAttachment.cs", assets / "Editor/BuildAttachment.cs")
    shutil.copyfile(HERE / "AttachmentProbe.cs", assets / "AttachmentProbe.cs")
    for source in extra_sources:
        shutil.copyfile(source, assets / source.name)
    managed = EDITOR.parent / "Data/Managed"
    refs = [managed / "UnityEditor.dll"] + [managed / "UnityEngine" / ("UnityEngine" + name + ".dll")
            for name in ("", ".CoreModule", ".PhysicsModule")]
    csc = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    subprocess.run([csc, "/nologo", "/warnaserror", "/target:library", "/out:" + str(project / "compile.dll"),
                    *("/reference:" + str(p) for p in refs), *assets.rglob("*.cs")], check=True, timeout=30)


def controls(project):
    with tempfile.TemporaryDirectory() as tmp:
        folder = Path(tmp)
        roundtrip(folder, folder / "store", sha(project / "compile.dll"))
    for name in RECTS:
        check_image(name, rectangle(RECTS[name]))
        try:
            check_image(name, rectangle(RECTS["before" if name.startswith("during") else "during0"]))
        except ValueError:
            continue
        raise AssertionError("missed stale " + name)
    print("PASS Unity references, selector save/load, motion and restoration controls", flush=True)


def invoke(project, exe, args, log, timeout):
    start = time.perf_counter()
    info = subprocess.STARTUPINFO()
    info.dwFlags |= subprocess.STARTF_USESHOWWINDOW
    info.wShowWindow = subprocess.SW_HIDE
    result = subprocess.run([exe, *args, "-logFile", log], cwd=project, timeout=timeout, startupinfo=info)
    return result.returncode, round((time.perf_counter()-start)*1000)


def launch(project, logs):
    subprocess.run(["powershell", "-NoProfile", "-Command",
                    "if(Get-Process Unity,AttachmentProbe,Firewatch,OuterWilds,vrserver,vrmonitor "
                    "-ErrorAction SilentlyContinue){exit 1}"], check=True, timeout=15)
    logs.mkdir()
    print(logs, flush=True)
    code, build_ms = invoke(project, EDITOR, ["-batchmode", "-quit", "-projectPath", project,
                                            "-executeMethod", "BuildAttachment.Build"], logs / "editor.log", 240)
    require(code == 0, "editor failed")
    exe = project / "Player/AttachmentProbe.exe"
    assembly = project / "Player/AttachmentProbe_Data/Managed/Assembly-CSharp.dll"
    files = [exe, assembly, CLI, *(project / "Assets").rglob("*.cs")]
    hashes = {p.name: sha(p) for p in files}
    roundtrip(logs, project / "profiles", hashes[assembly.name])
    run = dict(hashes=hashes, buildMs=build_ms, originalSelector=sha(ROOT / "src/AuthoringSelector.cs"))
    (logs / "run.json").write_text(json.dumps(run, indent=2))
    code, player_ms = invoke(project, exe, ["-force-d3d11", "-screen-fullscreen", "0", "-screen-width",
                                           "640", "-screen-height", "480"], logs / "player.log", 60)
    run.update(exit=code, playerMs=player_ms)
    (logs / "run.json").write_text(json.dumps(run, indent=2))
    require(all(sha(p) == hashes[p.name] for p in files), "build changed")
    print(f"build={build_ms} ms player={player_ms} ms exit={code}")


def main():
    parser = argparse.ArgumentParser()
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--run-player", action="store_true")
    mode.add_argument("--replay", type=Path)
    args = parser.parse_args()
    if args.replay:
        print(json.dumps(replay(args.replay)))
        return
    subprocess.run(["dotnet", "build", ROOT / "controller/UGEVR.Controller", "-c", "Release",
                    "-p:NuGetAudit=false", "-v:q"], check=True, timeout=90)
    run = "unity-attachment-" + uuid.uuid4().hex
    project = ROOT / "build" / run
    logs = ROOT / "evidence" / run
    project.mkdir(parents=True)
    try:
        stage(project)
        controls(project)
        if args.run_player:
            launch(project, logs)
            result = replay(logs)
            (logs / "result.json").write_text(json.dumps(result, indent=2))
            print("PASS " + result["evidence"])
    except Exception as error:
        if logs.exists():
            (logs / "failure.txt").write_text(str(error))
        raise
    finally:
        if project.resolve() == project and project.parent == ROOT / "build" and project.name == run:
            shutil.rmtree(project)


if __name__ == "__main__":
    main()
