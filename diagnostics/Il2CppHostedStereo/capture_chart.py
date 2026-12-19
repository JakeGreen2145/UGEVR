"""Capture one explicit chart command. No discovery, retries or command sequencing."""
import json
from pathlib import Path
import subprocess
import sys


def capture(directory, cli, verb, *args):
    if verb not in ("desktop", "status", "wait-invitation", "attach", "restart-attach", "detach"):
        raise ValueError("Expected a hosted desktop command")
    command = ["dotnet", str(cli), "hosted-chart", verb, *args]
    directory.mkdir()
    (directory / "arguments.json").write_text(json.dumps(command), encoding="utf-8")
    with (directory / "stdout").open("xb") as out, (directory / "stderr").open("xb") as err:
        # Keep the original process handle through exit, including fast refusals.
        # Stream stderr directly so the foreground client can signal readiness.
        process = subprocess.Popen(command, stdout=out, stderr=err)
        code = process.wait()
    with (directory / "exit.json").open("x", encoding="utf-8") as receipt:
        json.dump({"pid": process.pid, "exit": code}, receipt)
    return code


if __name__ == "__main__":
    sys.exit(capture(Path(sys.argv[1]), *sys.argv[2:]))
