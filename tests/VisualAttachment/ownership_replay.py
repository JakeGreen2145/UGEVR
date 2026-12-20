"""Verify retained cooperative ownership observations without loading Unity."""

from pathlib import Path
import sys


EXPECTED = (
    "OWNERSHIP_V1 before draws=7",
    "OWNERSHIP_V1 after_detach draws=4",
    "OWNERSHIP_V1 material draws=1 owned_restored=2 foreign_preserved=1 control_preserved=1",
    "OWNERSHIP_V1 partial receivers=1 owned_restored=2 foreign_preserved=1 control_preserved=1",
    "OWNERSHIP_V1 destroyed draws=2 owned_restored=1 foreign_preserved=1 control_preserved=1 "
    "fault_retained=1 retired=1 assets_unchanged=1",
    "OWNERSHIP_V1 complete",
)


def verify(path):
    index = 0
    with Path(path).open("rb") as stream:
        for _ in range(10000):
            line = stream.readline(4097)
            if not line:
                break
            if len(line) > 4096:
                raise ValueError("overlong trace line")
            if not line.startswith(b"OWNERSHIP_"):
                continue
            if index >= len(EXPECTED) or line.rstrip(b"\r\n") != EXPECTED[index].encode("ascii"):
                raise ValueError(f"unexpected ownership observation {index + 1}")
            index += 1
        else:
            if stream.read(1):
                raise ValueError("trace line budget exceeded")
    if index != len(EXPECTED):
        raise ValueError("incomplete ownership observations")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("usage: ownership_replay.py TRACE")
    try:
        verify(sys.argv[1])
    except (OSError, ValueError) as error:
        raise SystemExit(str(error)) from error
    print("Cooperative ownership replay passed.")
