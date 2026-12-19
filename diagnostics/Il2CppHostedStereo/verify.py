"""Check separate Unity and BepInEx logs from one fresh chart run."""
from pathlib import Path
import re
import sys


def verify(player, loader):
    chart = [line.strip() for line in player.splitlines() if line.startswith("CHART ")]
    if chart != ["CHART start 2019.4.31f1 Linear Direct3D11", "CHART unchanged=480"]:
        raise ValueError(f"desktop guard: {chart}")
    if re.search(r"(?im)^(?:\S*Exception:|Shader error|Shader Unsupported: 'Unlit/Color'|\[Error\s*:)", player + "\n" + loader):
        raise ValueError("player or loader error")
    camera = [line.split("UGEVR_HOST ", 1)[1].strip() for line in loader.splitlines() if "UGEVR_HOST " in line]
    if camera != ["inactive=opt_in_required"]:
        raise ValueError(f"camera plugin conflict: {camera}")
    trace = [line.split("HOST_STEREO ", 1)[1].strip() for line in loader.splitlines() if "HOST_STEREO " in line]
    expected = ["bound=Linear D3D11 Built-in format=28 openvr=absent"]
    expected.extend(f"pair={i} generation=1 frame={i+1} time={11111111*i} restored=yes" for i in range(1, 9))
    expected.extend(["cleanup phase=Drained tick=10 failedCall=none loaderError=0 failure=-2147483648 "
                     "restart=None reason=0 outcome=Skipped finished=10 color=0 space=0 session=0 instance=0",
                     "submitted=8 valid=8 time=88888888 error=0"])
    for index, event in enumerate(expected):
        if trace[index:index+1] != [event]:
            raise ValueError(f"expected {event}, got {trace[index:index+1]}")
    if len(trace) != len(expected) + 1:
        raise ValueError("missing or duplicate completion")
    match = re.fullmatch(r"restored=yes drained=yes openvr=absent passes=(\d+)", trace[-1])
    if not match or not 10 <= int(match[1]) <= 320:
        raise ValueError(f"completion: {trace[-1]}")
    return int(match[1])


if __name__ == "__main__":
    passes = verify(*(Path(p).read_text(encoding="utf-8-sig") for p in sys.argv[1:]))
    print(f"8 scripted stereo pairs in {passes} passes, desktop restored, host drained")
