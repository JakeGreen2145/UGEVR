"""Repeated v5 host transport, with a separate diagnostic readback per submission."""
import re


def verify_transport(lines, require):
    events = [line for line in lines if line.startswith(("UGEVR_TRANSPORT", "UGEVR_CAMERA", "UGEVR_V5"))]
    require(len(events) == 49, "Expected 48 transport pairs and cleanup")
    owner = None
    frames = []
    for index, event in enumerate(events):
        final = index == 48
        number = min(index + 1, 48)
        time = 123456789 + (number - 1) * 11111111
        prefix = "pass draws=96 restored=1" if final else "pair"
        suffix = "" if final else " managed=(?P=identity)"
        match = re.fullmatch(
            rf"UGEVR_TRANSPORT {prefix} issuer=(?P<issuer>\d+) boot=(?P<thread>\d+) "
            rf"render=(?P=thread) marker=(?P<marker>\d+) callbacks={number} "
            r"before=(?P<before>\d+) submitted=(?P<submitted>\d+) completed=(?P<completed>\d+) "
            rf"private=1 matched=8192,8192 native=(?P<identity>1,{number},{time},(?P<revision>\d+),(?P<epoch>\d+)) "
            rf"verified={number} closed={int(final)}{suffix}", event)
        require(match, event)
        values = {k: int(v) for k, v in match.groupdict().items() if k != "identity"}
        marker = values.pop("marker")
        fence = [values.pop(k) for k in ("before", "submitted", "completed")]
        if owner is None:
            owner = values
            require(0 < owner["issuer"] < 2**32 and 0 < owner["thread"] < 2**32 and
                    owner["issuer"] != owner["thread"] and 0 < owner["epoch"] < 2**64 and
                    0 < owner["revision"] < 2**64, "Invalid binding")
        require(owner == values and marker == (owner["thread"] if final else 0), "Owner changed")
        if final:
            require(fence == frames[-1]["fence"], "Cleanup differs from last submission")
        else:
            previous = frames[-1]["fence"][2] if frames else 0
            require(previous <= fence[0] < fence[1] <= fence[2] < 2**64 - 1, "Invalid fence")
            frames.append(dict(number=number, time=time, fence=fence))
    return dict(owner=owner, frames=frames, draws=96, restored=True, drained=True, xr="scripted")
