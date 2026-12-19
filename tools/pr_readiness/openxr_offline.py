"""Protected worker helper for independently reviewed, unprivileged checkouts."""
from pathlib import Path
import shutil
import subprocess
import sys


# No caller arguments reach PowerShell. In particular the default probe mode
# compiles references and runs the refusal contract, never -RunPlayer.
CHECKS = {
    "depth-evidence": ("Test-UnityMatchedDepthEvidence", (b"Matched depth evidence controls passed.",)),
    "depth-warp": ("Test-OpenXRDepth", (b"OpenXR matched D24 stereo passed through the packaged host on CPU WARP.",
                                        b"cascade", b"color-fault", b"session-fault")),
    "probe-compile": ("Test-UnityOpenXRProbe", (b"Editor and player references compiled. No Unity execution.",)),
    "probe-loader": ("Test-OpenXRProbeLoader", (b"valid: submitted=",)),
    "probe-report": ("Test-UnityOpenXRProbeReport", (b"Probe report passed projection, timing, exit, cleanup and first-failure checks.",)),
}


def run(name):
    script, markers = CHECKS[name]
    if name == "probe-loader" and Path("tests/native/OpenXRDepthProbe.h").is_file():
        markers += tuple(b"depth-" + case + b": valid=" for case in
                         (b"valid", b"float", b"refused", b"swapped", b"forward", b"expired"))
    shell = shutil.which("powershell.exe")
    if not shell or not Path(shell).is_absolute() or Path(shell).resolve().is_relative_to(Path.cwd()):
        raise ValueError("missing or checkout-local PowerShell")
    output = subprocess.check_output(
        [shell, "-NoProfile", "-NonInteractive", "-File", f"scripts/{script}.ps1"],
        stdin=subprocess.DEVNULL, stderr=subprocess.STDOUT)
    lines = output.splitlines()
    if not all(any(line.startswith(marker) for line in lines) for marker in markers):
        raise ValueError("missing offline contract output")
    return output


if __name__ == "__main__":
    name, = sys.argv[1:]
    sys.stdout.buffer.write(run(name))
