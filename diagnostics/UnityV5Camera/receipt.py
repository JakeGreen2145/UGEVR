"""Receipt contract for three predicted camera pairs and the final release."""
import re

SOURCES = ("V5StereoCamera", "OpenXRD3D11Handoff", "OpenXRStereo", "CameraOffset",
           "TrackingMath", "EyeProjection", "CameraCurrentScope", "UnityValue")


def verify_camera(lines, require):
    events = [line for line in lines if line.startswith(("UGEVR_CAMERA", "UGEVR_V5"))]
    require(len(events) == 4, "Expected three camera pairs and cleanup")
    owner = None
    frames = []
    previous = 0
    for index, event in enumerate(events):
        final = index == 3
        number = min(index + 1, 3)
        time = 123456789 + (number - 1) * 11111111
        prefix = "pass draws=6 restored=1" if final else "pair"
        suffix = "" if final else rf" managed=1,{number},{time},(?P=revision),(?P=epoch)"
        match = re.fullmatch(
            rf"UGEVR_CAMERA {prefix} route=GL issuer=(?P<issuer>\d+) epoch=(?P<epoch>\d+) "
            rf"boot=(?P<thread>\d+) render=(?P=thread) marker=(?P<marker>\d+) callbacks={number} invalid=0 "
            r"left=128x64,(?P<format>27|28),1 right=128x64,(?P=format),1 "
            r"before=(?P<before>\d+) submitted=(?P<submitted>\d+) completed=(?P<completed>\d+) "
            rf"take=3 privateFence=1 matched=8192,8192 drained={int(final)} xr=scripted generation=1 "
            rf"number={number} time={time} revision=(?P<revision>\d+) epochXR=(?P=epoch) "
            rf"phase=7 projection=1 closed={int(final)}{suffix}", event)
        require(match, event)
        values = {key: int(value) for key, value in match.groupdict().items()}
        marker = values.pop("marker")
        fence = [values.pop(key) for key in ("before", "submitted", "completed")]
        require(0 < values["issuer"] < 2**32 and 0 < values["thread"] < 2**32 and
                values["issuer"] != values["thread"] and 0 < values["epoch"] < 2**64 and
                0 < values["revision"] < 2**64, "Invalid camera binding")
        if owner is None:
            owner = values
        require(owner == values and marker == (owner["thread"] if final else 0), "Camera owner changed")
        if final:
            require(fence == frames[-1]["fence"], "Cleanup names a different copy")
        else:
            before, submitted, completed = fence
            require(previous <= before < submitted <= completed < 2**64 - 1, "Camera fence regression")
            previous = completed
            frames.append(dict(number=number, time=time, fence=fence))
    return dict(owner=owner, frames=frames, draws=6, restored=True, drained=True, xr="scripted")
