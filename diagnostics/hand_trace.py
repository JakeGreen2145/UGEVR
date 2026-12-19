"""Check one independent left/right/left stimulus against a simulated driver log."""
import argparse
import json
import math
from pathlib import Path

LEGACY = (("left", 1000, None, None), ("right", 3000, None, None), ("left", 2000, None, None))
ACTIONS = (("left", 100000, 80, .25), ("right", 100000, 160, .75), ("left", 100000, 80, .50))


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def fields(line, names):
    tokens = line.split()
    require(len(tokens) == len(names.split()), "Incomplete or extra fields")
    values = {}
    for token, name in zip(tokens, names.split()):
        key, sep, value = token.partition("=")
        require(key == name and sep and value, f"Expected {name}")
        values[key] = value
    return values


def number(value):
    require(value.isascii() and value.isdecimal() and len(value) <= 20 and int(value) < 2**64,
            "Invalid unsigned value")
    return int(value)


def inspect_trace(lines, *, actions=False):
    pattern = ACTIONS if actions else LEGACY
    hands = {}
    events = []
    ended = False
    for line in lines:
        if "TEST_HAPTIC" not in line:
            continue
        require(not ended, "More than one session or late event")
        _, _, row = line.partition("TEST_HAPTIC ")
        if row.startswith("bind="):
            b = fields(row, "bind hand index container component error")
            hand = b["hand"]
            require(not events and hand in ("left", "right") and hand not in hands and
                    b["bind"] == "active" and b["error"] == "0", "Invalid binding")
            identity = tuple(number(b[key]) for key in ("index", "container", "component"))
            require(0 < identity[0] < 64 and all(identity) and
                    all(all(a != b for a, b in zip(identity, other)) for other in hands.values()),
                    "Invalid or shared hand identity")
            hands[hand] = identity
        elif row.startswith("seq="):
            e = fields(row, "seq tick_ms result index container component age_s duration_s frequency_hz amplitude")
            require(len(hands) == 2 and len(events) < len(pattern) and
                    number(e["seq"]) == len(events) + 1, "Unexpected event sequence")
            hand, width, hz, level = pattern[len(events)]
            index, container, component = hands[hand]
            require(e["result"] == hand and number(e["index"]) in (index, 0xffffffff) and
                    number(e["container"]) == container and number(e["component"]) == component,
                    "Unexpected hand or handle")
            tick = number(e["tick_ms"])
            require(not events or tick >= events[-1]["tick_ms"], "Receipt clock regressed")
            age, duration, frequency, amplitude = (float(e[key]) for key in
                                                   ("age_s", "duration_s", "frequency_hz", "amplitude"))
            require(all(math.isfinite(x) and x >= 0 for x in (age, duration, frequency, amplitude))
                    and amplitude <= 1, "Invalid pulse")
            event = dict(hand=hand, width_us=width, duration_s=duration,
                         width_matches=abs(duration * 1e6 - width) < 0.5, tick_ms=tick,
                         frequency_hz=frequency, amplitude=amplitude, age_s=age)
            if actions:
                event.update(expected_hz=hz, expected_amplitude=level,
                             frequency_matches=frequency == hz,
                             amplitude_matches=abs(amplitude - level) <= 1e-6)
            events.append(event)
        elif row.startswith("end "):
            summary = fields(row[4:], "recorded dropped unrelated budget_hits bind_failures")
            counts = {k: number(v) for k, v in summary.items()}
            require(counts["recorded"] == len(events) == len(pattern) and
                    not counts["dropped"] and not counts["bind_failures"], "Incomplete trace")
            ended = True
        else:
            raise ValueError("Unrecognized haptic record")
    require(ended, "Missing driver cleanup")
    report = dict(evidence="simulated-driver-events", bindings=hands, events=events, counts=counts,
                  exact_widths=all(event["width_matches"] for event in events))
    if actions:
        report["action_pattern_matches"] = report["exact_widths"] and all(
            event["frequency_matches"] and event["amplitude_matches"] for event in events)
    return report


def mismatch(report):
    if not report["exact_widths"]:
        return "Invalid pulse duration"
    if not report.get("action_pattern_matches", True):
        return "Invalid action frequency or amplitude"
    return None


def verify(lines, *, actions=False):
    report = inspect_trace(lines, actions=actions)
    error = mismatch(report)
    if error:
        raise ValueError(error)
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("log", type=Path)
    parser.add_argument("--actions", action="store_true",
                        help="Require the explicit 100 ms action pattern including frequency and amplitude.")
    args = parser.parse_args()
    try:
        with args.log.open(encoding="utf-8", errors="replace") as stream:
            report = inspect_trace(stream, actions=args.actions)
            print(json.dumps(report, indent=2))
            error = mismatch(report)
            if error:
                parser.exit(2, error + "\n")
    except (OSError, ValueError) as exc:
        parser.error(str(exc))
