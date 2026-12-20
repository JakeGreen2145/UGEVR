"""Offline replay for the packaged conditional-vector scenario."""
import argparse
from collections import Counter
from hashlib import sha256
import json
from pathlib import Path
import re

if __package__:
    from .verify import CALLBACK, CLEAN, PAIR, RECEIPT, require
else:
    from verify import CALLBACK, CLEAN, PAIR, RECEIPT, require


ROUTE = re.compile(r"LOCAL_VECTOR route frame=(\d+) phase=(Admitted|Sample|Cancelled) "
                   r"x=([0-9.]+) west=(True|False) confirm=(True|False) shifted=(True|False)")
EXPECTED = {(8, "Interact", False): (1, 0), (10, "Release", False): (0, 0),
            (10, "Move", True): (1, 0), (13, "Move", False): (.5, 0),
            (14, "Move", False): (0, 0), (15, "Interact", False): (1, 0)}


def verify_vector(data, digest, exit_code):
    require(type(exit_code) is int and exit_code == 0, "player exit")
    require(sha256(data).hexdigest() == digest, "player log digest")
    rows = [s.removesuffix(" ") for s in data.decode("utf-8-sig").splitlines()]
    require(not any(re.search(r"LOCAL_FEEDBACK|\b\w*Exception:|error CS[0-9]+", s) for s in rows),
            "fixture error or mixed mode")
    rows = [s for s in rows if "LOCAL_INPUT" in s or "LOCAL_VECTOR" in s]
    pair = PAIR.fullmatch(rows[0]) if rows else None
    require(pair, "missing pair identities")
    user, device, peer_user, peer_device = map(int, pair.groups())
    require(user != peer_user and device != peer_device, "peer identity collision")
    expected = dict(EXPECTED)
    waiting = Counter()
    stamps = {}
    routes = 0
    cleaned = False
    for row in rows[1:-1]:
        route = ROUTE.fullmatch(row)
        callback = CALLBACK.fullmatch(row)
        receipt = RECEIPT.fullmatch(row)
        if route:
            require(not cleaned and not waiting, "route before callback reconciliation")
            routes += 1
            frame, phase, x, west, confirm, shifted = route.groups()
            require(int(frame) == min(routes, 12) and routes <= 13, "route order")
            require(phase == ("Admitted" if routes == 1 else "Cancelled" if routes == 13 else "Sample")
                    and float(x) == (.5 if routes == 10 else 0)
                    and west == "False"
                    and (confirm == "True") == (routes in (5, 6, 12))
                    and (shifted == "True") == (2 <= routes <= 9 or routes == 12),
                    "vector association, suppression or cancellation changed")
        elif callback:
            require(not cleaned and routes < 13, "late callback")
            waiting[callback.groups()] += 1
        elif receipt:
            fields = receipt.groups()
            require(not cleaned and waiting[fields] == 1, "receipt without unique callback")
            del waiting[fields]
            owner, pad, step, frame, update, action, x, y = fields
            identity = int(owner), int(pad)
            require(identity in ((user, device), (peer_user, peer_device)), "foreign identity")
            step = int(step)
            require(step == routes+3, "callback delivered in wrong Dynamic phase")
            key = step, action, identity == (peer_user, peer_device)
            require(key in expected, "unexpected or duplicate action")
            target = expected.pop(key)
            require(all(abs(float(value)-goal)<.001 for value, goal in zip((x, y), target)), "action value")
            stamp = int(frame), int(update)
            require(stamps.setdefault(step,stamp) == stamp, "split Dynamic packet")
        elif CLEAN.fullmatch(row):
            require(not cleaned and routes == 13 and not waiting, "cleanup out of order")
            cleaned = True
        else:
            raise ValueError("unexpected vector record: "+row)
    require(routes == 13 and cleaned and not expected and not waiting
            and rows[-1] == "LOCAL_VECTOR passed", "incomplete vector replay")
    for (prior, a), (step, b) in zip(sorted(stamps.items()), sorted(stamps.items())[1:]):
        require(all(end-start >= step-prior for start,end in zip(a,b)), "stale Dynamic stamp")
    return dict(logSha256=digest, exitCode=exit_code, localCallbacks=5, peerCallbacks=1, routeRecords=13)


if __name__ == "__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("log", type=Path)
    parser.add_argument("--sha256", required=True)
    parser.add_argument("--exit-code", required=True, type=int)
    args=parser.parse_args()
    print(json.dumps(verify_vector(args.log.read_bytes(), args.sha256.lower(), args.exit_code)))
