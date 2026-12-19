"""Round trip a controlled Unity camera snapshot through the desktop selector."""
import argparse
from collections import Counter
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import uuid

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(ROOT))
from diagnostics.UnityAttachment.probe import EDITOR, invoke, parse, require, sha

BIN = ROOT / "frontend/UGEVR.Frontend/bin/Release/net10.0"
FRONT = BIN / "UGEVR.Frontend.exe"
CONTROLLER = BIN / "UGEVR.Controller.exe"
GAME = "assigned:481938ca-80c7-47ec-8f44-8aa665d11ada"
CAMERA = ["ApprovedCamera"]
LEAF = CAMERA + ["Lens/A"]


def inspect(path, build, count):
    rows = json.loads(path.read_text(encoding="utf-8"))
    require(rows[0] == ["ugevr-objects-v1", GAME, build], "snapshot identity")
    expected = Counter()
    for tail, types, n in [(CAMERA, ["", "Transform", "Camera"], 1),
                           (LEAF, ["", "Transform", "MeshRenderer"], count)]:
        for kind in types:
            expected[tuple(tail), kind] = n
    seen = Counter()
    indices = []
    for i, row in enumerate(rows[1:], 1):
        scene, full, *segments = row
        require(scene == "Selection", "unexpected scene")
        kind = ""
        if full:
            require(full.startswith("UnityEngine.") and ", UnityEngine.CoreModule," in full, "component type")
            kind = full.split(",", 1)[0].split(".")[-1]
        seen[tuple(segments), kind] += 1
        if kind == "MeshRenderer":
            indices.append(i)
    require(seen == expected, "wrong camera scope or component inventory")
    require(len({rows[i][1] for i in indices}) == 1, "renderer identities differ")
    return indices[0], rows[indices[0]][1]


def desktop(logs, build, store, output):
    one = logs / "camera-objects.yaml"
    two = logs / "duplicate.yaml"
    first, component = inspect(one, build, 1)
    repeated, same = inspect(two, build, 2)
    require(component == same, "renderer changed")
    identity = ["--storage-root", store, "--game-id", GAME, "--build-sha256", build]

    def select(label, path, index, revision, reply, expected):
        args = [FRONT, "select-object", *identity, "--snapshot", path,
                "--expected-revision", str(revision), "--filter", "Lens/A"]
        proc = subprocess.run(args, input=f"{index}\n{reply}\n", text=True, capture_output=True, timeout=15)
        (output / (label + ".txt")).write_text(proc.stdout + proc.stderr, encoding="utf-8")
        require(proc.returncode == expected and "Lens/A" in proc.stdout, label + " unexpected result")
        return proc.stdout

    cancel = select("cancel", one, first, 0, "cancel", 0)
    require(f"Type SAVE {first} " in cancel and not store.exists(), "cancel changed store")
    saved = select("confirm", one, first, 0, f"SAVE {first}", 0)
    require(f"Type SAVE {first} " in saved and "Saved selector revision" in saved, "confirmation")

    def load(label):
        raw = subprocess.check_output([CONTROLLER, "selector", "load", *identity], timeout=15)
        (output / (label + ".yaml")).write_bytes(raw)
        expected = dict(schema_version="1", game_id=GAME, build_sha256=build, revision="1",
                        scene_name="Selection", path_count="2", path_0=CAMERA[0], path_1=LEAF[1],
                        component_type=component)
        require(parse(raw) == expected, "controller load " + label)
        return raw

    before = load("loaded")
    rejected = select("refusal", two, repeated, 1, f"SAVE {repeated}", 2)
    require(f"{repeated} [ambiguous]" in rejected and "Type SAVE" not in rejected, "duplicate not refused")
    require(before == load("unchanged"), "duplicate changed selector")
    return dict(row=first, component=component, revision=1, duplicateExit=2,
                uniqueHash=sha(one), duplicateHash=sha(two))


def stage(project):
    assets = project / "Assets"
    for folder in ("Assets/Editor", "Packages", "ProjectSettings"):
        (project / folder).mkdir(parents=True)
    (project / "Packages/manifest.json").write_text('{"dependencies":{"com.unity.modules.physics":"1.0.0"}}')
    (project / "ProjectSettings/ProjectVersion.txt").write_text("m_EditorVersion: 2019.4.31f1\n")
    shutil.copyfile(ROOT / "src/AuthoringBrowser.cs", assets / "AuthoringBrowser.cs")
    shutil.copyfile(ROOT / "src/AuthoringOperations.cs", assets / "AuthoringOperations.cs")
    shutil.copyfile(HERE / "CameraOperationsProbe.cs", assets / "CameraOperationsProbe.cs")
    selector = (ROOT / "src/AuthoringSelector.cs").read_bytes()
    if selector.startswith(b"#nullable disable"):
        selector = selector.split(b"\n", 1)[1]
    (assets / "AuthoringSelector.cs").write_bytes(selector)
    shutil.copyfile(HERE / "CameraSelectionProbe.cs", assets / "CameraSelectionProbe.cs")
    shutil.copyfile(HERE / "BuildCameraSelection.cs", assets / "Editor/BuildCameraSelection.cs")
    managed = EDITOR.parent / "Data/Managed"
    refs = [managed / "UnityEditor.dll"] + [managed / "UnityEngine" / ("UnityEngine" + name + ".dll")
            for name in ("", ".CoreModule", ".PhysicsModule")]
    csc = Path("C:/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe")
    subprocess.run([csc, "/nologo", "/warnaserror", "/target:library", "/out:" + str(project / "compile.dll"),
                    *("/reference:" + str(p) for p in refs), *assets.rglob("*.cs")], check=True, timeout=30)


def controls(project):
    build = sha(project / "compile.dll")
    def row(name, path):
        return ["Selection", "UnityEngine." + name + ", UnityEngine.CoreModule, Version=0.0.0.0" if name else "", *path]
    header = [["ugevr-objects-v1", GAME, build]]
    roots = [row(name, CAMERA) for name in ("", "Transform", "Camera")]
    children = [row(name, LEAF) for name in ("", "Transform", "MeshRenderer")]
    for name, n in [("camera-objects", 1), ("duplicate", 2)]:
        (project / (name + ".yaml")).write_text(json.dumps(header + roots + children*n))
    desktop(project, build, project / "offline-store", project)
    op_lines = ["OP begin mask=5 custom=0.375"]
    for i, (kind, effect) in enumerate(zip(["SetMask", "RestoreMask"]*2 + ["ResetProjection"],
            ["Applied 5 17", "Restored 17 5", "Applied 5 33", "ExternalChange 65 65", "Applied 65 65"]), 7):
        op_lines.append(f"OP queued {i} {kind} for={i+1} NotApproved Duplicate TooEarly")
        op_lines.append(f"OP executed {i+1} {effect} original={i==11} repeat=Stale")
    op_lines.append("OP exit 0")
    check_operations(op_lines)
    # Never grant credit to an altered receipt that lost the competing edit or one-shot checks.
    for index, old, new in [(1, "TooEarly", "Applied"), (2, "Stale", "Applied"), (4, "17 5", "17 17"),
                            (8, "65 65", "65 5"), (10, "True", "False")]:
        altered = op_lines.copy()
        altered[index] = altered[index].replace(old, new)
        try:
            check_operations(altered)
        except ValueError:
            continue
        raise AssertionError("accepted altered operation " + old)
    print("PASS LateUpdate receipt, reference compilation, cancellation, confirmed component, duplicate and reload", flush=True)


def tools():
    return [FRONT, CONTROLLER, FRONT.with_suffix(".dll"), CONTROLLER.with_suffix(".dll")]


def launch(project, logs, operations):
    subprocess.run(["powershell", "-NoProfile", "-Command",
                    "if(Get-Process Unity,CameraSelectionProbe,Firewatch,OuterWilds,vrserver,vrmonitor "
                    "-ErrorAction SilentlyContinue){exit 1}"], check=True, timeout=15)
    logs.mkdir()
    print(logs, flush=True)
    code, build_ms = invoke(project, EDITOR, ["-batchmode", "-quit", "-projectPath", project,
                                            "-executeMethod", "BuildCameraSelection.Build"], logs / "editor.log", 240)
    require(code == 0, "editor failed")
    exe = project / "Player/CameraSelectionProbe.exe"
    assembly = project / "Player/CameraSelectionProbe_Data/Managed/Assembly-CSharp.dll"
    files = [exe, assembly, *tools(), *(project / "Assets").rglob("*.cs")]
    hashes = {p.name: sha(p) for p in files}
    (logs / "identity.txt").write_text(GAME + "\n" + hashes[assembly.name] + "\n")
    code, player_ms = invoke(project, exe, ["-force-d3d11", "-screen-fullscreen", "0", "-screen-width",
                                           "640", "-screen-height", "480"] +
                             (["-controlledCameraOperations"] if operations else []), logs / "player.log", 60)
    run = dict(hashes=hashes, buildMs=build_ms, playerMs=player_ms, exit=code, operations=operations)
    (logs / "run.json").write_text(json.dumps(run, indent=2))
    require(code == 0 and all(sha(p) == hashes[p.name] for p in files), "player failed or build changed")


def check_operations(lines):
    require(len(lines) == 12 and lines[0] == "OP begin mask=5 custom=0.375" and lines[-1] == "OP exit 0",
            "incomplete operations")
    first = int(lines[1].split()[2])
    require(first >= 0, "invalid start frame")
    steps = [("SetMask", "Applied 5 17"), ("RestoreMask", "Restored 17 5"),
             ("SetMask", "Applied 5 33"), ("RestoreMask", "ExternalChange 65 65"),
             ("ResetProjection", "Applied 65 65")]
    for i, (kind, expected) in enumerate(steps):
        frame = first+i
        require(lines[1+2*i] == f"OP queued {frame} {kind} for={frame+1} NotApproved Duplicate TooEarly",
                f"queue {kind} at {frame}")
        require(lines[2+2*i] == f"OP executed {frame+1} {expected} original={i==4} repeat=Stale",
                f"execution {kind} at {frame+1}")
    return dict(firstQueue=first, lastExecution=first+5, restoredMask=5, preservedMask=65, projectionReset=True)


def verify(logs, output):
    run = json.loads((logs / "run.json").read_text())
    build = run["hashes"]["Assembly-CSharp.dll"]
    require(run["exit"] == 0 and (logs / "identity.txt").read_text().splitlines() == [GAME, build], "player identity")
    lines = [s.strip() for s in (logs / "player.log").read_text(errors="replace").splitlines()
             if s.startswith("SELECTION ")]
    require(lines == ["SELECTION 2019.4.31f1 Direct3D11", "SELECTION camera-objects Complete children=1",
                      "SELECTION duplicate Complete children=2", "SELECTION exit 0"], "snapshot sequence")
    op_lines = [s.strip() for s in (logs / "player.log").read_text(errors="replace").splitlines()
                if s.startswith("OP ")]
    operations = run.get("operations", False)
    require(bool(op_lines) == operations, "wrong operations mode")
    receipt = check_operations(op_lines) if operations else None
    if operations:
        for name in ("CameraOperationsProbe.cs", "AuthoringOperations.cs"):
            require(len(run["hashes"][name]) == 64, "missing operations source hash")
    with tempfile.TemporaryDirectory() as temp:
        result = desktop(logs, build, Path(temp) / "isolated store", output)
    if receipt:
        result["operations"] = receipt
    result.update(evidence="controlled-unity-direct-snapshot", build=build,
                  sameTools=all(sha(p) == run["hashes"][p.name] for p in tools()))
    return result


def main():
    parser = argparse.ArgumentParser()
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--run-player", action="store_true")
    mode.add_argument("--run-operations", action="store_true")
    mode.add_argument("--replay", type=Path)
    args = parser.parse_args()
    subprocess.run(["dotnet", "build", ROOT / "frontend/UGEVR.Frontend", "-c", "Release",
                    "-p:NuGetAudit=false", "-v:q"], check=True, timeout=90)
    if args.replay:
        logs = args.replay.resolve()
        recorded = json.loads((logs / "result.json").read_text())
        require(recorded["uniqueHash"] == sha(logs / "camera-objects.yaml") and
                recorded["duplicateHash"] == sha(logs / "duplicate.yaml"), "snapshot changed")
        with tempfile.TemporaryDirectory() as temp:
            output = Path(temp)
            result = verify(logs, output)
            require(recorded.get("operations") == result.get("operations"), "operation replay mismatch")
            for key in ("row", "component", "build", "revision", "duplicateExit"):
                require(recorded[key] == result[key], "replay mismatch " + key)
            for name in ("loaded.yaml", "unchanged.yaml"):
                require(parse((logs / name).read_bytes()) == parse((output / name).read_bytes()),
                        "historical selector mismatch")
            print(json.dumps(result))
        return
    run = "unity-selection-" + uuid.uuid4().hex
    project = ROOT / "build" / run
    logs = ROOT / "evidence" / run
    project.mkdir(parents=True)
    try:
        stage(project)
        controls(project)
        if args.run_player or args.run_operations:
            launch(project, logs, args.run_operations)
            result = verify(logs, logs)
            require(result["sameTools"], "frontend or controller changed")
            (logs / "result.json").write_text(json.dumps(result, indent=2))
            print(json.dumps(result))
    except Exception as error:
        if logs.exists():
            (logs / "failure.txt").write_text(str(error))
        raise
    finally:
        if project.resolve() == project and project.parent == ROOT / "build" and project.name == run:
            shutil.rmtree(project)


if __name__ == "__main__":
    main()
