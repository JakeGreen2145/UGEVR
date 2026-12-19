"""Run the four offline panel-navigation checks without invoking Unity."""

import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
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

    run([dotnet, "build", "tests/PanelNavigation/Editor/PanelNavigation.Editor.csproj"])
    run([dotnet, "run", "--project", "tests/RecenterPanelStereo/RecenterPanelStereo.csproj"],
        STEREO_PASS)

    suite = unittest.defaultTestLoader.discover(str(HERE), pattern="test_verify.py")
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    if not result.testsRun or result.skipped or result.expectedFailures or not result.wasSuccessful():
        raise RuntimeError("Expected a nonempty, fully passing replay suite.")

    with tempfile.TemporaryDirectory(prefix="ugevr-panel-navigation-", dir=temp_root) as temp:
        stage = Path(temp) / "stage"
        run([powershell, "-NoProfile", "-NonInteractive", "-File", str(HERE / "Stage.ps1"),
             "-Destination", str(stage)])
        manifest = json.loads((stage / "source-hashes.json").read_text(encoding="utf-8-sig"))
        if not isinstance(manifest, list) or not manifest or not (stage / "source-commit.txt").read_text().strip():
            raise RuntimeError("Staging did not produce source provenance.")
    print("PASS all four panel navigation offline checks")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, RuntimeError, subprocess.CalledProcessError) as error:
        sys.exit(f"Panel navigation offline checks failed: {error}")
