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
         "register", "configure", "unregister",
         "target-pass", "target-thread", "target-format", "target-fence", "target-reset",
         "target-stale", "target-queue", "target-old", "target-pixels", "series", "series-late", "series-pixels")


def main():
    suite = unittest.defaultTestLoader.loadTestsFromModule(test_observe)
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    if not result.wasSuccessful() or result.skipped or result.testsRun < 9:
        raise RuntimeError("Missing receipt coverage")
    print("PASS V7Queue receipt controls", flush=True)
    with tempfile.TemporaryDirectory(prefix="v7-") as work:
        stage = Path(work) / "stage"
        proc = subprocess.run(
            ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
             str(HERE / "Prepare.ps1"), "-Root", str(stage), "-Series"], cwd=ROOT,
            env=dict(os.environ, MSBUILDDISABLENODEREUSE="1", UseSharedCompilation="false"),
            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL)
        output = proc.stdout.decode("utf-8", errors="replace")
        print(output, end="")
        proc.check_returncode()
        lines = output.splitlines()
        if [line for line in lines if line.startswith("PASS V7Queue ")] != [
                f"PASS V7Queue {mode} drained" for mode in MODES]:
            raise RuntimeError("Unexpected WARP coverage")
        stress = subprocess.run([str(stage / "Offline" / "Checks.exe"), "sustain"],
                                cwd=stage / "Offline", check=True, capture_output=True, text=True)
        expected = ("PASS V7 sustained pairs=180 generations=3 retired=180 "
                    "offerRefusals=360 previousRejected=180 pixels=32760")
        if stress.stdout.splitlines() != [expected] or stress.stderr:
            raise RuntimeError("Unexpected sustained handoff result")
        print(expected, flush=True)
        hosts = [s for s in lines if s.startswith("V7_HOST")]
        if len(hosts) != 9 or hosts[0] != observe.HOST or not all(
                s.endswith(" accepted=False") for s in hosts[1:]):
            raise RuntimeError("Missing host controls")
        pin = observe.digest(stage / "preflight.json")
        if lines[-1] != "Prepared V7Queue offline " + pin.upper():
            raise RuntimeError("Wrong stage digest")
        plugin = observe.preflight(stage, pin)
        if observe.inputs(stage, pin)[2] != "series":
            raise RuntimeError("Missing Unity target profile")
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
