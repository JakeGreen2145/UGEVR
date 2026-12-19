import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from hand_trace import inspect_trace, verify

log, actions = sys.stdin.read().split("---")
assert verify(actions.splitlines(), actions=True)["action_pattern_matches"]
for source, mode in ((log, True), (actions, False),
                     (actions.replace("frequency_hz=160", "frequency_hz=80"), True),
                     (actions.replace("amplitude=0.75", "amplitude=0.5"), True)):
    try:
        verify(source.splitlines(), actions=mode)
    except ValueError:
        continue
    raise AssertionError("Incorrect stimulus or action values accepted")
receipt = verify(log.splitlines())
assert receipt["counts"]["recorded"] == 3 and receipt["exact_widths"]
translated = log.replace("duration_s=0.003", "duration_s=0.005", 1)
observed = inspect_trace(translated.splitlines())
assert not observed["exact_widths"] and not observed["events"][1]["width_matches"]
assert observed["events"][1]["width_us"] == 3000 and observed["events"][1]["duration_s"] > .0049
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
