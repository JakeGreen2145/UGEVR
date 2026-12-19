"""Run the managed profile attachment fixture with a disposable controller store."""

from pathlib import Path
import subprocess
import sys
import tempfile


ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "diagnostics/UnityAttachment"))
import probe
from stored_probe import stage_controller, verify_deployment


def main():
    with tempfile.TemporaryDirectory(prefix="ugevr-profile-hmd-") as directory:
        work = Path(directory)
        deployment, hashes = stage_controller(work)
        fixtures = work / "fixture"
        subprocess.run(
            ["dotnet", "build", ROOT / "tests/VisualAttachment", "-c", "Release",
             "--artifacts-path", work / "fixture-artifacts", "-o", fixtures,
             "-p:NuGetAudit=false", "-v:q"],
            check=True, timeout=90,
        )
        fixture = fixtures / "VisualAttachment.dll"
        build = probe.sha(fixture)
        cli = deployment / "UGEVR.Controller.dll"
        store = work / "store"
        verify_deployment(deployment, hashes)
        probe.roundtrip(work, store, build, cli)
        common = ["--storage-root", store, "--game-id", probe.GAME,
                  "--build-sha256", build, "--selector-revision", "1"]
        for action, arguments in (
            ("save", []),
            ("save-calibration", ["--offset-world", "0.5,0.25,0.125", "--rotation-xyzw", "0,0,0,1"]),
        ):
            verify_deployment(deployment, hashes)
            subprocess.run(
                ["dotnet", cli, "attachment", action, *common,
                 "--expected-revision", "0", "--source", "Hmd", *arguments],
                check=True, timeout=15, stdout=subprocess.DEVNULL,
            )
        (work / "stored-context.txt").write_text(
            "\n".join([str(deployment), str(store), probe.GAME, build] +
                      [f"{digest} {name}" for name, digest in hashes.items()]) + "\n", encoding="utf-8",
        )
        for mode in ("--profile-startup", "--profile-startup-relaunch", "--profile-host"):
            subprocess.run(["dotnet", fixture, mode, work], check=True, timeout=90)
        verify_deployment(deployment, hashes)


if __name__ == "__main__":
    main()
