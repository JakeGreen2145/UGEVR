"""Offline V1 desktop acceptance checks using only temporary files and synthetic children."""
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

from check_frontend_launch import Launch
from check_frontend_profile import ProfileReview

ROOT = Path(__file__).resolve().parents[1]
CONTROLLER = ROOT / "frontend/UGEVR.Frontend/bin/Release/net10.0/UGEVR.Controller.dll"
FRONTEND = "frontend/UGEVR.Frontend"
CHECKS = "controller/checks/UGEVR.Controller.Checks"
LIBRARY = "tests/DesktopLaunchVerification"
BUILD_FLAGS = ["-c", "Release", "--disable-build-servers", "-p:UseSharedCompilation=false"]


def run(*command):
    subprocess.run(command, cwd=ROOT, check=True, timeout=120)


def main():
    # Apphosts installed outside the system .NET directories need the same SDK root as dotnet on PATH.
    if os.name != "nt" and (dotnet := shutil.which("dotnet")):
        os.environ.setdefault("DOTNET_ROOT", str(Path(dotnet).resolve().parent))
    run("dotnet", "run", "--project", "tests/DesktopSmoke", *BUILD_FLAGS)
    with tempfile.TemporaryDirectory(prefix="ugevr-v1-frontend-") as folder:
        os.environ["UGEVR_FRONTEND_HOME"] = folder
        run("dotnet", "build", FRONTEND, *BUILD_FLAGS)
        run("dotnet", "run", "--project", LIBRARY, *BUILD_FLAGS)
        if os.name == "nt":
            run("dotnet", "build", CHECKS, *BUILD_FLAGS)
            run("dotnet", "run", "--project", CHECKS, "--no-build", "-c", "Release",
                "--", str(CONTROLLER), "--desktop-session-only")
        else:
            run("dotnet", "run", "--project", "tests/SteamFrame", *BUILD_FLAGS)
        suite = unittest.TestSuite(
            unittest.defaultTestLoader.loadTestsFromTestCase(case)
            for case in (Launch, ProfileReview)
        )
        return 0 if unittest.TextTestRunner(verbosity=2).run(suite).wasSuccessful() else 1


if __name__ == "__main__":
    sys.exit(main())
