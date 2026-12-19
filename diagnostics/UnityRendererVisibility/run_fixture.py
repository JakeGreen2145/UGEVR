"""Offline by default. Opt-in commands are for a separately authorized disposable run."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(ROOT))
from diagnostics.UnityRendererVisibility import replay

sys.path.insert(0, str(ROOT / "diagnostics/UnityAttachment"))
import probe as attachment
from stored_probe import stage_controller, verify_deployment

GAME = "assigned:c38ef9a1-b179-48a5-b756-78f622713db9"
LEGACY_SCHEMA = "i59-separate-passes-v1"
SCHEMA = "i59-separate-passes-two-slots-v2"
SOURCES = ("AuthoringBrowser", "AuthoringSelector", "AuthoringReferenceRecord",
           "AuthoringRendererScope", "AuthoringVisibilityRecord", "AuthoringProfileVisibility")
PLAYER = "I59Visibility"
EDITOR = attachment.EDITOR
PROFILE_FILES = ("selector-before.yaml", "visibility-before.yaml", "visibility-after.yaml", "selector-after.yaml")
HEX = re.compile("[0-9a-f]{64}")


def require(ok, message):
    if not ok:
        raise ValueError(message)


def sha(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def qualified_type(module):
    command = "[Reflection.AssemblyName]::GetAssemblyName($env:I59_ENGINE_MODULE).FullName"
    env = dict(os.environ, I59_ENGINE_MODULE=str(module))
    identity = subprocess.check_output(["powershell", "-NoProfile", "-Command", command],
                                       env=env, text=True, timeout=15).strip()
    require(identity.startswith("UnityEngine.CoreModule, Version="), "unexpected renderer assembly identity")
    return "UnityEngine.MeshRenderer, " + identity


def stage(work):
    project = work / "unity"
    for folder in ("Assets/Editor", "Packages", "ProjectSettings"):
        (project / folder).mkdir(parents=True)
    (project / "Packages/manifest.json").write_text(
        '{"dependencies":{"com.unity.modules.physics":"1.0.0"}}', encoding="ascii")
    (project / "ProjectSettings/ProjectVersion.txt").write_text(
        "m_EditorVersion: 2019.4.31f1\n", encoding="ascii")
    for name in SOURCES:
        source = (ROOT / "src" / f"{name}.cs").read_bytes()
        if source.startswith(b"#nullable disable"):
            source = source.split(b"\n", 1)[1]
        (project / "Assets" / f"{name}.cs").write_bytes(source)
    for name in ("VisibilityPassProbe.cs", "VisibilityPlayerHost.cs"):
        shutil.copyfile(HERE / name, project / "Assets" / name)
    shutil.copyfile(HERE / "BuildVisibilityFixture.cs", project / "Assets/Editor/BuildVisibilityFixture.cs")
    return project


def reference_compile(work, project):
    managed = EDITOR.parent / "Data/Managed"
    module = managed / "UnityEngine/UnityEngine.CoreModule.dll"
    csc = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    refs = (managed / "UnityEditor.dll", managed / "UnityEngine/UnityEngine.dll", module)
    output = work / "reference.dll"
    subprocess.run([csc, "/nologo", "/warnaserror", "/target:library", f"/out:{output}",
                    *(f"/reference:{path}" for path in refs), *sorted((project / "Assets").rglob("*.cs"))],
                   check=True, timeout=45)
    return sha(output), qualified_type(module)


def selector(build, component, revision):
    return dict(schema_version="1", game_id=GAME, build_sha256=build, revision=revision,
                scene_name="Visibility", path_count="2", path_0="Rig", path_1="Body/Inner",
                component_type=component)


def read_profile(path):
    with path.open("rb") as file:
        data = file.read(65537)
    require(len(data) <= 65536, "profile evidence file exceeds fixture limit")
    return attachment.parse(data)


def verify_profile(folder, build, component, finished=True):
    selected = selector(build, component, "1")
    active = dict(selected, kind="renderer_visibility", selector_revision="1", mode="hide_eye_color")
    require(read_profile(folder / PROFILE_FILES[0]) == selected, "initial selector mismatch")
    require(read_profile(folder / PROFILE_FILES[1]) == active, "reviewed visibility mismatch")
    if finished:
        tombstone = dict(schema_version="1", kind="renderer_visibility", revision="2",
                         game_id=GAME, build_sha256=build, removed="true")
        require(read_profile(folder / PROFILE_FILES[2]) == tombstone, "unsave tombstone mismatch")
        require(read_profile(folder / PROFILE_FILES[3]) == selected, "ordinary selector changed")


class Profile:
    def __init__(self, work, evidence, deployment, pins, build, component):
        self.deployment, self.pins, self.build, self.component = deployment, pins, build, component
        self.store = work / "profiles"
        self.evidence = evidence

    def call(self, *args):
        verify_deployment(self.deployment, self.pins)
        command = ["dotnet", self.deployment / "UGEVR.Controller.dll", "selector", *args,
                   "--storage-root", self.store, "--game-id", GAME, "--build-sha256", self.build]
        raw = subprocess.check_output(command, timeout=15).replace(b"\r\n", b"\n")
        verify_deployment(self.deployment, self.pins)
        require(len(raw) <= 65536, "oversized controller stdout")
        return raw

    def prepare(self):
        proposal = self.evidence / "selector-proposal.yaml"
        proposal.write_text("".join(f"{k}: {json.dumps(v)}\n"
                                    for k, v in selector(self.build, self.component, "0").items()), encoding="utf-8")
        self.call("save", "--input", proposal)
        (self.evidence / PROFILE_FILES[0]).write_bytes(self.call("load"))
        self.call("visibility", "save", "--selector-revision", "1", "--expected-revision", "0")
        active = self.evidence / PROFILE_FILES[1]
        active.write_bytes(self.call("visibility", "load"))
        verify_profile(self.evidence, self.build, self.component, finished=False)
        context = self.evidence / "context.txt"
        context.write_text("\n".join([
            str(self.deployment), str(self.store), GAME, self.build, sha(active),
            *(f"{digest} {name}" for name, digest in self.pins.items()),
        ]) + "\n", encoding="utf-8")
        return context

    def verify_unsaved(self):
        (self.evidence / PROFILE_FILES[2]).write_bytes(self.call("visibility", "load"))
        (self.evidence / PROFILE_FILES[3]).write_bytes(self.call("load"))
        verify_profile(self.evidence, self.build, self.component)


def inventory(root):
    entries = list(root.rglob("*"))
    require(all(not p.is_symlink() and not p.is_junction() for p in entries), "unexpected fixture link")
    return {p.relative_to(root).as_posix(): sha(p) for p in sorted(entries) if p.is_file()}


def verify_candidate(folder, manifest):
    require(manifest["schema"] in (LEGACY_SCHEMA, SCHEMA) and manifest["editor_exit"] == 0 and
            manifest["player_exit"] == 0, "incomplete fixture receipt")
    require({"I59Visibility.exe", "I59Visibility_Data/Managed/Assembly-CSharp.dll", "UnityPlayer.dll"}
            <= manifest["player"].keys() and
            {"UGEVR.Controller.dll", "UGEVR.Controller.deps.json", "UGEVR.Controller.runtimeconfig.json"}
            <= manifest["controller"].keys() and
            {"VisibilityPassProbe.cs", "VisibilityPlayerHost.cs", "Editor/BuildVisibilityFixture.cs"}
            <= manifest["sources"].keys() and
            all(HEX.fullmatch(value) for name in ("player", "controller", "sources")
                for value in manifest[name].values()), "incomplete source, player or controller pins")
    build = manifest["player"]["I59Visibility_Data/Managed/Assembly-CSharp.dll"]
    require(HEX.fullmatch(build) and manifest["component_type"].startswith("UnityEngine.MeshRenderer, "),
            "invalid fixture build or component pin")
    verify_profile(folder, build, manifest["component_type"])
    context = (folder / "context.txt").read_text(encoding="utf-8").splitlines()
    require(context[2:5] == [GAME, build, sha(folder / PROFILE_FILES[1])] and
            context[5:] == [f"{digest} {name}" for name, digest in manifest["controller"].items()],
            "profile deployment context mismatch")
    require(manifest["captures"] == inventory(folder / "captures"), "capture inventory or hash mismatch")
    evidence_names = {"editor.log", "player.log", "selector-proposal.yaml", "context.txt", *PROFILE_FILES}
    require(set(manifest["evidence"]) == evidence_names and
            all(sha(folder / name) == manifest["evidence"][name] for name in evidence_names),
            "retained profile or log evidence changed")
    player_lines = (folder / "player.log").read_text(encoding="utf-8", errors="replace").splitlines()
    require(sum(line.rstrip(" ") == "I59 fixture complete" for line in player_lines) == 1,
            "missing or duplicate player completion marker")
    legacy = manifest["schema"] == LEGACY_SCHEMA
    counts = replay.replay(folder / "captures", legacy=legacy)
    if not legacy:
        require(manifest.get("sibling_green_pixels") == counts, "shared sibling pixel measurement differs")


def receipts(folder):
    manifest = json.loads((folder / "run.json").read_text(encoding="utf-8"))
    require(manifest.get("workspace_removed") is True, "incomplete fixture receipt")
    verify_candidate(folder, manifest)


def publish_receipt(evidence, name, manifest):
    destination = evidence / name
    pending = evidence / ("." + name + ".pending")
    require(not destination.exists(), "fixture success receipt already exists")
    with pending.open("x", encoding="utf-8") as file:
        json.dump(manifest, file, indent=2)
        file.write("\n")
    pending.replace(destination)


def require_idle(work):
    command = ("if (Get-Process Unity,UnityShaderCompiler,I59Visibility,AttachmentProbe,Firewatch,OuterWilds,"
               "vrserver,vrmonitor,vrcompositor -ErrorAction SilentlyContinue) { exit 1 }; "
               "$self = $PID; $ErrorActionPreference = 'Stop'; "
               "if (Get-CimInstance Win32_Process | Where-Object { "
               "$_.ProcessId -ne $self -and $_.CommandLine -and "
               "$_.CommandLine.IndexOf($env:I59_PRIVATE_WORKSPACE, [StringComparison]::OrdinalIgnoreCase) -ge 0 "
               "}) { exit 1 }")
    subprocess.run(["powershell", "-NoProfile", "-Command", command],
                   env=dict(os.environ, I59_PRIVATE_WORKSPACE=str(work)), check=True, timeout=15)


def launch(work, project, evidence, run_player, deployment, pins):
    require_idle(work)
    sources = inventory(project / "Assets")
    code, build_ms = attachment.invoke(
        project, EDITOR, ["-batchmode", "-quit", "-projectPath", project,
                          "-executeMethod", "BuildVisibilityFixture.Build"], evidence / "editor.log", 240)
    require(code == 0 and sources == {k: v for k, v in inventory(project / "Assets").items() if k in sources},
            "editor failed or staged fixture sources changed")
    require_idle(work)
    player = project / "Player"
    player_before = inventory(player)
    require({f"{PLAYER}.exe", f"{PLAYER}_Data/Managed/Assembly-CSharp.dll", "UnityPlayer.dll"} <= player_before.keys(),
            "incomplete private player build output")
    if not run_player:
        print(f"Private editor build passed in {build_ms} ms. No player started.")
        return dict(schema="i59-editor-build-v1", editor_exit=0, build_ms=build_ms,
                    sources=sources, player=player_before, editor_log=sha(evidence / "editor.log"))

    managed = player / f"{PLAYER}_Data/Managed"
    build = player_before[f"{PLAYER}_Data/Managed/Assembly-CSharp.dll"]
    profile = Profile(work, evidence, deployment, pins, build, qualified_type(managed / "UnityEngine.CoreModule.dll"))
    context = profile.prepare()
    captures = evidence / "captures"
    captures.mkdir()
    require_idle(work)
    code, player_ms = attachment.invoke(
        project, player / f"{PLAYER}.exe", ["-force-d3d11", "-screen-fullscreen", "0",
                                            "--i59-context", context, "--i59-captures", captures],
        evidence / "player.log", 60)
    require(code == 0, "visibility player exited unsuccessfully")
    require_idle(work)
    require(inventory(player) == player_before, "player files changed")
    profile.verify_unsaved()
    counts = replay.replay(captures)
    evidence_names = ("editor.log", "player.log", "selector-proposal.yaml", "context.txt", *PROFILE_FILES)
    return dict(schema=SCHEMA, editor_exit=0, player_exit=code, build_ms=build_ms, player_ms=player_ms,
                controller=pins, sources=sources, player=player_before, component_type=profile.component,
                captures=inventory(captures), sibling_green_pixels=counts,
                evidence={name: sha(evidence / name) for name in evidence_names})


def remove_work(work, parent):
    require(work.resolve() == work and work.parent == parent.resolve() and
            work.name.startswith("i59-private-"), "refused unexpected cleanup path")
    shutil.rmtree(work)
    require(not work.exists(), "private workspace still exists")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--build-player", action="store_true", help="opt-in private editor build, no player run")
    mode.add_argument("--run-player", action="store_true", help="opt-in private build and one player run")
    mode.add_argument("--replay", type=Path, help="read-only receipt and pixel replay")
    parser.add_argument("--evidence", type=Path, help="new evidence directory for an opt-in editor/player command")
    args = parser.parse_args()
    if args.replay:
        if args.evidence:
            parser.error("--replay does not accept --evidence")
        receipts(args.replay)
        print("I59 recorded separate-pass replay passed.")
        return
    live = args.build_player or args.run_player
    if live != bool(args.evidence):
        parser.error("an opt-in editor or player command requires a new --evidence directory")

    parent = ROOT / "build"
    parent.mkdir(exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix="i59-private-", dir=parent)).resolve()
    manifest = None
    retain = live
    try:
        project = stage(work)
        build, component = reference_compile(work, project)
        deployment, pins = stage_controller(work)
        if live:
            evidence = args.evidence.resolve()
            require(not evidence.is_relative_to(work), "evidence must outlive the disposable project")
            evidence.mkdir()
            manifest = launch(work, project, evidence, args.run_player, deployment, pins)
            if args.run_player:
                verify_candidate(evidence, manifest)
            retain = False
        else:
            profile = Profile(work, work, deployment, pins, build, component)
            profile.prepare()
            profile.call("visibility", "unsave", "--expected-revision", "1")
            profile.verify_unsaved()
            subprocess.run([sys.executable, "-B", "-m", "unittest",
                            "diagnostics.UnityRendererVisibility.test_replay",
                            "diagnostics.UnityRendererVisibility.test_run_fixture"],
                           cwd=ROOT, check=True, timeout=60)
    finally:
        if retain:
            print(f"I59 kept private workspace for investigation: {work}", file=sys.stderr)
        else:
            remove_work(work, parent)
    if manifest is not None:
        manifest["workspace_removed"] = True
        name = "run.json" if args.run_player else "build.json"
        publish_receipt(evidence, name, manifest)
    print("I59 fixture checks passed.")


if __name__ == "__main__":
    main()
