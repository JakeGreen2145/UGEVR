"""Run the four offline panel-navigation checks without invoking Unity."""

import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from xml.etree import ElementTree

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
EDITOR_PROJECT = Path("tests/PanelNavigation/Editor/PanelNavigation.Editor.csproj")
RUNTIME_PROJECT = Path("tests/PanelNavigation/PanelNavigation.csproj")
STEREO_PASS = (
    "PASS controlled panel stereo, placement, recovery, settings "
    "preview/apply/rollback, pointer and cleanup"
)


def run(command, marker=None):
    result = subprocess.run(
        command, cwd=ROOT, check=False, text=True, errors="replace",
        stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
    )
    print(result.stdout, end="", flush=True)
    if result.returncode:
        raise subprocess.CalledProcessError(result.returncode, command)
    if marker is not None and marker not in result.stdout.splitlines():
        raise RuntimeError(f"Missing completion marker: {marker}")


def compile_references(dotnet, artifacts):
    run([dotnet, "build", str(EDITOR_PROJECT), "--artifacts-path", str(artifacts)])
    for project in (RUNTIME_PROJECT, EDITOR_PROJECT):
        outputs = list((artifacts / "bin" / project.stem).glob("*/*.dll"))
        assembly = [path for path in outputs if path.name == project.stem + ".dll"]
        if len(assembly) != 1 or assembly[0].stat().st_size == 0:
            raise RuntimeError(f"Missing fresh compiled output for {project}")


def file_hash(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def check_unity_modules(stage, runtime_project):
    manifest = json.loads(
        (stage / "Project/Packages/manifest.json").read_text(encoding="utf-8-sig")
    )
    if manifest.get("dependencies") != {"com.unity.modules.imgui": "1.0.0", "com.unity.modules.ui": "1.0.0", "com.unity.modules.vr": "1.0.0"}:
        raise RuntimeError("Expected only the built-in Unity IMGUI, UI and VR modules in the staged manifest.")

    project = ElementTree.parse(runtime_project)
    for name in ("UnityEngine.IMGUIModule", "UnityEngine.UIModule", "UnityEngine.VRModule"):
        matches = project.findall(f"./ItemGroup/Reference[@Include='{name}']")
        if len(matches) != 1 or matches[0].get("HintPath") != f"$(UnityManaged)/UnityEngine/{name}.dll":
            raise RuntimeError(f"Reference compile must explicitly bind staged {name}.")


def check_fixture_sources(directory, compile_sources):
    declared = set(compile_sources)
    missing = sorted(
        path.relative_to(directory).as_posix()
        for path in directory.rglob("*.cs")
        if path.is_file() and path.resolve() not in declared
    )
    if missing:
        raise RuntimeError("Fixture sources omitted from both compile projects: " + ", ".join(missing))


def check_stage(stage):
    commit = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    if (stage / "source-commit.txt").read_text().strip() != commit:
        raise RuntimeError("Staged source revision differs from HEAD.")
    check_unity_modules(stage, ROOT / RUNTIME_PROJECT)
    assets = stage / "Project" / "Assets"
    expected = {}
    for project, folder in ((RUNTIME_PROJECT, assets), (EDITOR_PROJECT, assets / "Editor")):
        for item in ElementTree.parse(ROOT / project).findall("./ItemGroup/Compile"):
            for include in item.attrib["Include"].split(";"):
                source = (ROOT / project.parent / include).resolve()
                target = folder / source.name
                if target in expected:
                    raise RuntimeError(f"Duplicate compile target: {target}")
                expected[target] = (source, file_hash(source))
    check_fixture_sources(HERE, (source for source, _ in expected.values()))
    shader = HERE / "ScreenCameraCoverage.shader"
    expected[assets / shader.name] = (shader, file_hash(shader))
    check_staged_assets(assets, expected, stage / "source-hashes.json")


def check_staged_assets(assets, expected, manifest_path):
    manifest = json.loads(manifest_path.read_text(encoding="utf-8-sig"))
    if not expected or not isinstance(manifest, list) or len(manifest) != len(expected):
        raise RuntimeError("Incomplete staging provenance.")
    actual = {Path(row["Staged"]).resolve(): (Path(row["Source"]).resolve(), row["SHA256"].lower())
              for row in manifest}
    staged_files = {path for path in assets.rglob("*") if path.is_file() or path.is_symlink()}
    if actual != expected or staged_files != expected.keys():
        raise RuntimeError("Staged source and shader inventory differs from the declared inputs.")
    for target, (_, digest) in expected.items():
        if target.is_symlink() or file_hash(target) != digest:
            raise RuntimeError(f"Staged source hash mismatch: {target}")


def check_suite(filename):
    suite = unittest.defaultTestLoader.discover(str(HERE), pattern=filename)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    if not result.testsRun or result.skipped or result.expectedFailures or not result.wasSuccessful():
        raise RuntimeError(f"Expected a nonempty, fully passing offline suite: {filename}")


def main():
    if len(sys.argv) != 1:
        raise ValueError("This offline entry point takes no arguments.")
    dotnet = shutil.which("dotnet")
    powershell = shutil.which("powershell.exe")
    for name, tool in (("dotnet", dotnet), ("powershell.exe", powershell)):
        if not tool:
            raise RuntimeError(f"Required tool not found: {name}")
    temp_root = Path(tempfile.gettempdir()).resolve()
    if temp_root == ROOT or ROOT in temp_root.parents:
        raise RuntimeError("Temporary staging must be outside the checkout.")

    with tempfile.TemporaryDirectory(prefix="ugevr-panel-navigation-", dir=temp_root) as temp:
        scratch = Path(temp)
        compile_references(dotnet, scratch / "artifacts")
        run([dotnet, "run", "--project", "tests/RecenterPanelStereo/RecenterPanelStereo.csproj"],
            STEREO_PASS)
        check_suite("test_verify.py")
        check_suite("test_check_offline.py")
        stage = scratch / "stage"
        run([powershell, "-NoProfile", "-NonInteractive", "-File", str(HERE / "Stage.ps1"),
             "-Destination", str(stage)])
        check_stage(stage)
    print("PASS all four panel navigation offline checks")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, RuntimeError, subprocess.CalledProcessError) as error:
        sys.exit(f"Panel navigation offline checks failed: {error}")
