"""Replay the controlled 1.0.2 recipient log. No Unity or device access."""

import argparse
from hashlib import sha256
import json
from pathlib import Path
import re


PAIR = re.compile(r"LOCAL_INPUT paired user=([1-9][0-9]*) device=([1-9][0-9]*) "
                  r"peerUser=([1-9][0-9]*) peerDevice=([1-9][0-9]*) scheme=OwnedGamepad")
RECEIPT = re.compile(r"LOCAL_INPUT receipt user=([1-9][0-9]*) device=([1-9][0-9]*) "
                     r"phase=([0-9]+) frame=([0-9]+) update=Dynamic updateCount=([0-9]+) "
                     r"action=([A-Za-z]+) x=(-?[0-9]+(?:\.[0-9]+)?) y=(-?[0-9]+(?:\.[0-9]+)?)")
CALLBACK = re.compile(RECEIPT.pattern.replace(" receipt ", " callback "))
CLEAN = re.compile(r"LOCAL_INPUT revoked owned_device_and_layout_removed;current=(prior_restored|not_required)"
                   r";addFailures=0;removeFailures=0;layoutRegisters=1;layoutRemoves=1")
HELD = {"Move": (.5, 0), "Look": (0, -.5), "Throttle": (.4, 0), "Interact": (1, 0)}
RELEASE = dict.fromkeys(("Move", "Look", "Throttle", "Release"), (0, 0))


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def verify(data, expected_sha256, exit_code):
    require(type(exit_code) is int and exit_code == 0, "player exit")
    require(sha256(data).hexdigest() == expected_sha256, "player log digest")
    lines = data.decode("utf-8-sig").splitlines()
    for line in lines:
        require(not re.search(r"LOCAL_FEEDBACK|\b\w*Exception:|error CS[0-9]+", line), "fixture error or mixed mode")
    rows = iter(line.removesuffix(" ") for line in lines if "LOCAL_INPUT" in line)

    def take(pattern):
        row = next(rows, "")
        match = pattern.fullmatch(row)
        require(match, f"missing or unexpected record {row!r}")
        return match.groups()

    local_users, local_devices, batches = [], [], []
    peer = None
    for phases in ((5, 7, 8), (14,)):
        user, device, peer_user, peer_device = map(int, take(PAIR))
        require(user != peer_user and device != peer_device, "peer collision")
        require(user not in local_users and device not in local_devices, "reused pairing")
        require(peer is None or peer == (peer_user, peer_device), "peer changed")
        peer = (peer_user, peer_device)
        local_users.append(user)
        local_devices.append(device)
        for phase in phases:
            expected = {(user, device, name): value for name, value in
                        (RELEASE if phase == 7 else HELD).items()}
            if phase == 7:
                expected[(*peer, "Move")] = (1, 0)
            # Callback order can differ across actions and recipients. Match the
            # original fields, including update identity and value, once each.
            callbacks = [take(CALLBACK) for _ in expected]
            stamp = None
            # Unity may order callbacks within a packet differently.
            while expected:
                receipt = take(RECEIPT)
                require(receipt in callbacks, "recipient without matching callback")
                callbacks.remove(receipt)
                owner, pad, step, frame, update, action, x, y = receipt
                require(int(step) == phase, "wrong phase")
                key = int(owner), int(pad), action
                require(key in expected, "duplicate, foreign or unexpected action")
                target = expected.pop(key)
                require(all(abs(float(v) - t) < .001 for v, t in zip((x, y), target)), "wrong action value")
                current = int(frame), int(update)
                require(stamp is None or current == stamp, "split Dynamic packet")
                stamp = current
            if batches:
                previous = batches[-1]
                elapsed = phase - previous["phase"]
                require(stamp[0] - previous["frame"] >= elapsed and
                        stamp[1] - previous["update"] >= elapsed, "stale or compressed Dynamic packet")
            batches.append(dict(phase=phase, frame=stamp[0], update=stamp[1]))
        take(CLEAN)
    require(next(rows, "") == "LOCAL_INPUT passed local=16 peer=1 dynamic=true", "missing final result")
    require(next(rows, None) is None, "late receipt")
    return dict(logSha256=expected_sha256, exitCode=exit_code, localUsers=local_users,
                localDevices=local_devices, peerUser=peer[0], peerDevice=peer[1], callbacks=17, batches=batches)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("log", type=Path)
    parser.add_argument("--sha256", required=True)
    parser.add_argument("--exit-code", required=True, type=int)
    args = parser.parse_args()
    print(json.dumps(verify(args.log.read_bytes(), args.sha256.lower(), args.exit_code)))
