import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from hand_trace import verify

log = sys.stdin.read()
receipt = verify(log.splitlines())
assert receipt["counts"]["recorded"] == 3
for original, changed in (
    ("result=left", "result=right"),
    ("component=102", "component=101"),
    ("index=4294967295", "index=1"),
    ("seq=3", "seq=2"),
    ("duration_s=0.003", "duration_s=0.004"),
    ("amplitude=0.25", "amplitude=nan"),
    ("dropped=0", "dropped=1"),
    ("bind_failures=0", "bind_failures=1"),
):
    if original not in log:
        raise AssertionError(original)
    try:
        verify(log.replace(original, changed, 1).splitlines())
    except ValueError:
        continue
    raise AssertionError(changed)
for incomplete in (log.splitlines()[:-1], log.splitlines() * 2):
    try:
        verify(incomplete)
    except ValueError:
        continue
    raise AssertionError("missing cleanup or mixed sessions")
print("Offline hand haptics and recorder replay passed")
