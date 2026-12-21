"""Offline V1 desktop acceptance checks using only temporary files and synthetic children."""
import argparse
import os
from pathlib import Path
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
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--winforms", action="store_true", help="Run the STA forms smoke on an interactive Windows desktop.")
    options = parser.parse_args()
    if options.winforms:
        run("dotnet", "run", "--project", "tests/DesktopFormsSmoke", *BUILD_FLAGS)
    with tempfile.TemporaryDirectory(prefix="ugevr-v1-frontend-") as folder:
        os.environ["UGEVR_FRONTEND_HOME"] = folder
        run("dotnet", "build", FRONTEND, *BUILD_FLAGS)
        run("dotnet", "build", CHECKS, *BUILD_FLAGS)
        run("dotnet", "run", "--project", LIBRARY, *BUILD_FLAGS)
        run("dotnet", "run", "--project", CHECKS, "--no-build", "-c", "Release",
            "--", str(CONTROLLER), "--desktop-session-only")
        suite = unittest.TestSuite(
            unittest.defaultTestLoader.loadTestsFromTestCase(case)
            for case in (Launch, ProfileReview)
        )
        return 0 if unittest.TextTestRunner(verbosity=2).run(suite).wasSuccessful() else 1


if __name__ == "__main__":
    sys.exit(main())
