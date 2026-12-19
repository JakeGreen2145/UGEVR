"""Compile the private fixture, exercise CPU WARP and verify offline receipts."""
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(ROOT))
from diagnostics.UnityV7Queue import observe, test_observe

MODES = ("pass", "old", "missing", "type", "swap", "stale", "reset", "foreign",
         "register", "configure", "unregister")


def main():
    suite = unittest.defaultTestLoader.loadTestsFromModule(test_observe)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    if not result.wasSuccessful() or result.skipped or result.testsRun < 3:
        raise RuntimeError("Missing receipt coverage")
    print("PASS V7Queue receipt controls", flush=True)
    with tempfile.TemporaryDirectory(prefix="v7-") as work:
        stage = Path(work) / "stage"
        proc = subprocess.run(
            ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
             str(HERE / "Prepare.ps1"), "-Root", str(stage)], cwd=ROOT,
            env=dict(os.environ, MSBUILDDISABLENODEREUSE="1", UseSharedCompilation="false"),
            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL)
        output = proc.stdout.decode("utf-8", errors="replace")
        print(output, end="")
        proc.check_returncode()
        lines = output.splitlines()
        if [line for line in lines if line.startswith("PASS V7Queue ")] != [
                f"PASS V7Queue {mode} drained" for mode in MODES]:
            raise RuntimeError("Unexpected WARP coverage")
        hosts = [s for s in lines if s.startswith("V7_HOST")]
        if len(hosts) != 9 or hosts[0] != observe.HOST or not all(
                s.endswith(" accepted=False") for s in hosts[1:]):
            raise RuntimeError("Missing host controls")
        pin = observe.digest(stage / "preflight.json")
        if lines[-1] != "Prepared V7Queue offline " + pin.upper():
            raise RuntimeError("Wrong stage digest")
        plugin = observe.preflight(stage, pin)
        path = stage / "Project" / observe.PLUGIN
        if plugin != observe.digest(stage / "Offline" / path.name):
            raise RuntimeError("Different staged DLL")
        with path.open("ab") as stream:
            stream.write(b"drift")
        try:
            observe.preflight(stage, pin)
        except ValueError as exc:
            if str(exc) != "Project drift":
                raise
        else:
            raise RuntimeError("Accepted modified plugin")
    print("PASS V7Queue offline preflight and drift refusal")


if __name__ == "__main__":
    main()
