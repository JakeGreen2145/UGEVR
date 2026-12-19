"""Only a prepared receipt is needed. Never starts a desktop or sends a command to a receiver."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile


def check(cli, session):
    fields = dict(line.split(": ", 1) for line in (session / "chart.yaml").read_text().splitlines())
    if fields["state"] != '"prepared"' or fields["process_id"] != '"0"':
        raise ValueError("Expected an unused prepared receiver")
    run = json.loads(fields["run_id"])
    with tempfile.TemporaryDirectory(prefix="chart capture ") as temp:
        def command(label, code, marker, *args):
            dest = Path(temp) / label
            result = subprocess.run([sys.executable, "-B", Path(__file__).with_name("capture_chart.py"),
                                     dest, cli, *args, "--session-dir", session], timeout=10)
            receipt = json.loads((dest / "exit.json").read_text())
            output = (dest / "stdout").read_text(encoding="utf-8")
            if (receipt["pid"] <= 0 or receipt["exit"] != code or result.returncode != code
                    or marker not in output or (dest / "stderr").read_bytes()):
                raise AssertionError((label, receipt, result.returncode, output))

        command("snapshot", 0, 'state: "prepared"', "status")
        command("stale", 2, "Stale or replaced", "wait-invitation", "--expected-run-id", "0" * 32)
        command("timeout", 2, "before startup", "wait-invitation", "--expected-run-id", run,
                "--timeout-seconds", "1")
        print("Redirected prepared, stale and timeout receipts passed.")


if __name__ == "__main__":
    check(Path(sys.argv[1]), Path(sys.argv[2]))
