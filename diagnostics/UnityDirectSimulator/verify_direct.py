"""Replay the direct v3 in-process diagnostic log bound to an independently pinned digest."""
import argparse
from decimal import Decimal
import hashlib
import json
from pathlib import Path
import re

PREFIX = "UGEVR_DIRECT_SIMULATOR "
HOST = "host=Unity2019.4.31f1 backend=IL2CPP pipeline={} api=D3D11"
PIPELINES = ("Built-in", "URP", "HDRP")
JOINT = re.compile(
    r"joint generation=([12]) seq=([1-5]) session=([0-9]+) swapchain=([0-9]+) "
    r"image=([0-9]+) display=([0-9]+) width=([0-9]+) height=([0-9]+) "
    r"near=([0-9]+\.[0-9]{3}) far=([0-9]+\.[0-9]{3}) samples=([0-9]+),([0-9]+),([0-9]+),([0-9]+)"
)
PASS = "PASS two drained generations; ten stereo projections"


def replay(raw, expected_sha256, pipeline="Built-in"):
    if not re.fullmatch(r"[0-9a-f]{64}", expected_sha256) or hashlib.sha256(raw).hexdigest() != expected_sha256:
        raise ValueError("Original player log digest mismatch")
    rows = [line.removeprefix(PREFIX) for line in raw.decode("utf-8", errors="strict").splitlines()
            if line.startswith(PREFIX)]
    stride = 1 if pipeline == "Built-in" else 3
    if pipeline not in PIPELINES or len(rows) != 4 + 10 * stride or rows[0] != HOST.format(pipeline) or rows[-1] != PASS:
        raise ValueError("Expected one exact host, ten joints, two drains and one final pass")

    prior = 0
    sessions = []
    swapchains = []
    for generation in (1, 2):
        start = 1 + (generation - 1) * (5 * stride + 1)
        identity = None
        for sequence in range(1, 6):
            row = start + (sequence - 1) * stride
            match = JOINT.fullmatch(rows[row + stride - 1])
            if not match:
                raise ValueError("Malformed joint")
            gen, seq, session, swapchain, image, display, width, height = map(int, match.groups()[:8])
            near, far = map(Decimal, match.groups()[8:10])
            counts = tuple(map(int, match.groups()[10:]))
            if ((gen, seq) != (generation, sequence) or display <= prior or not 0 < session < 2**64
                    or not 0 < swapchain < 2**64 or not 0 <= image < 2**32
                    or not 8 <= width <= 4096 or not 4 <= height <= 2048
                    or not 0 < far < near - 1 or near > width or not all(4 <= n <= width * height for n in counts)):
                raise ValueError("Invalid joint identity, order or projection")
            if pipeline != "Built-in":
                for eye in (0, 1):
                    expected = (f"eye pipeline={pipeline} generation={gen} seq={seq} display={display} "
                                f"eye={eye} detached=yes")
                    if rows[row + eye] != expected:
                        raise ValueError("Missing exact ordered SRP eye callback and restoration")
            if identity is None:
                identity = (session, swapchain, width, height)
            if identity != (session, swapchain, width, height):
                raise ValueError("Joint identity changed inside generation")
            prior = display
        drain = f"drained generation={generation} state=EXITING color=0 space=0 session=0 instance=0 runtime=1"
        if rows[start + 5 * stride] != drain:
            raise ValueError("Missing exact ordered session drain")
        sessions.append(identity[0])
        swapchains.append(identity[1])
    if len(set(sessions)) != 2 or len(set(swapchains)) != 2:
        raise ValueError("Restart reused a session or swapchain")
    return {"scope": "direct-v3-in-process-projection", "backend": "IL2CPP", "pipeline": pipeline,
            "api": "D3D11", "joints": 10, "drainedGenerations": 2, "matrixQualified": False}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("player_log", type=Path)
    parser.add_argument("sha256")
    parser.add_argument("--pipeline", choices=PIPELINES, default="Built-in")
    args = parser.parse_args()
    with args.player_log.open("rb") as original:
        raw = original.read(8 * 1024 * 1024 + 1)
    if len(raw) > 8 * 1024 * 1024:
        parser.error("Player log exceeds diagnostic bound")
    try:
        print(json.dumps(replay(raw, args.sha256, args.pipeline), sort_keys=True))
    except ValueError as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
