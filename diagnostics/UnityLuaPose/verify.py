"""Replay Lua pose evidence independently of the managed scenario assertions."""
import hashlib
import json
from pathlib import Path
import re
import sys

NATIVE = ("openvr_api.dll", "UnityVRRenderBridge.dll", "UGEVRLuaPose.dll")
SCRIPT = "adjusted-height.lua"
INPUTS = {*NATIVE, SCRIPT, "Host.dll", "LuaConsumer.dll", "UGEVR.Pose.dll"}
OUTPUTS = INPUTS | {"LuaProbe.exe", "Assembly-CSharp.dll", "BuildLuaProbe.cs", "LuaProbe.cs", "LuaScenario.cs"}
PINS = {
    "0541358cc117cbc47fd36fc27ee0c6598aadc60570fe27671bdd7bf5670cb3c5",
    "10fc9b46b3d7fbe2479d0f0e95424badecaa02c4f04c9abcd224cb577cfeef68",
}


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def digest(text):
    return hashlib.sha256(text.encode("ascii")).hexdigest()


def fingerprints(data, names):
    require(set(data) == names and all(re.fullmatch("[0-9A-F]{64}", v) for v in data.values()),
            "missing or invalid build fingerprints")


def inspect(rows, inputs):
    fingerprints(inputs, INPUTS)
    pin = inputs[SCRIPT].lower()
    require(pin in PINS, "unapproved source")
    name = "demo/" + SCRIPT
    yaml = (f'schema_version: 1\nadaptation: "{name}"\nsource_sha256: "{pin.upper()}"\n'
            'invert: true\ngain_percent: 150\noffset_mm: 250\n')
    expected = [f"module {dll} {inputs[dll].lower()}" for dll in NATIVE] + [
        "approved " + pin, "changed=Invalid",
        (7, 42, "1.5"), (7, 43, "-2"),
        f"saved {digest(name).upper()}.yaml {digest(yaml)}",
        "reload=Ok retired=Stopped", (7, 44, "-2.75"), (7, 45, "2"), (7, 46, "-1.25"),
        "generation=8 frame=1 host=-9 client=-6 read=CallbackFailed save=CallbackFailed",
        "oldStop=Ok", (8, 2, "-2"), "closed stop=Ok restart=Stopped", "cleanup ok"]
    require(len(rows) == len(expected), "wrong event count")
    times = []
    for row, event in zip(rows, expected):
        if isinstance(event, str):
            require(row == event, f"expected {event}, got {row}")
        else:
            generation, frame, value = event
            prefix = f"sample {generation} {frame} {value} ns="
            require(row.startswith(prefix) and re.fullmatch("[0-9]+", row[len(prefix):]),
                    "unexpected callback " + row)
            times.append(int(row[len(prefix):]))
    return times


def player(rows, inputs, hashes, run, commit):
    fingerprints(hashes, OUTPUTS)
    require(all(hashes[k] == v for k, v in inputs.items()), "player dependency changed")
    require(re.fullmatch("[0-9a-f]{40}", commit) and run["commit"] == commit, "unexpected commit")
    require(all(type(run[k]) is int for k in ("editorExit", "exit", "buildMs", "playerMs")) and
            run["editorExit"] == run["exit"] == 0 and run["buildMs"] > 0 and run["playerMs"] > 0,
            "failed or incomplete run")
    require(rows and rows[0] == "unity 2019.4.31f1 Mono x64 Null" and rows[-1] == "exit 0",
            "unexpected runtime or shutdown")
    return inspect(rows[1:-1], inputs)


def reject(check, *args):
    try:
        check(*args)
    except ValueError:
        return
    raise AssertionError("accepted invalid receipt")


def controls(rows, inputs):
    for i in range(len(rows)):
        changed = rows.copy()
        changed[i] += "!"
        reject(inspect, changed, inputs)
    reject(inspect, rows[:-1], inputs)
    reject(inspect, rows + rows[-1:], inputs)
    reject(inspect, rows, dict(inputs, **{SCRIPT: "A" * 64}))
    # Synthetic player envelopes exercise replay only. They are never stored.
    hashes = {**inputs, **{k: "B" * 64 for k in OUTPUTS - INPUTS}}
    run = dict(commit="c" * 40, editorExit=0, exit=0, buildMs=1, playerMs=1)
    events = ["unity 2019.4.31f1 Mono x64 Null", *rows, "exit 0"]
    player(events, inputs, hashes, run, run["commit"])
    for key in INPUTS:
        reject(player, events, inputs, {**hashes, key: "F" * 64}, run, run["commit"])
    for bad in (dict(run, editorExit=1), dict(run, exit=1), dict(run, commit="d" * 40)):
        reject(player, events, inputs, hashes, bad, run["commit"])
    reject(player, events[1:], inputs, hashes, run, run["commit"])


def main():
    offline = sys.argv[1] == "--offline"
    folder = Path(sys.argv[2] if offline else sys.argv[1])
    inputs = json.loads((folder / "inputs.json").read_text())
    rows = (folder / "stdout.txt").read_text().splitlines()
    require(not (folder / "stderr.txt").read_bytes(), "unexpected offline error")
    clr = inspect(rows, inputs)
    if offline:
        controls(rows, inputs)
        print("PASS offline callback, persistence, retirement, cleanup and replay controls")
        return
    run = json.loads((folder / "run.json").read_text())
    hashes = json.loads((folder / "hashes.json").read_text())
    require((folder / "editor.log").stat().st_size > 0, "missing build log")
    log = (folder / "player.log").read_text(encoding="utf-8-sig", errors="replace")
    events = [line[4:].strip() for line in log.splitlines() if line.startswith("LUA ")]
    times = player(events, inputs, hashes, run, sys.argv[2])
    result = dict(passed=True, scope="headless Unity Mono synthetic Lua poses", run=run,
                  hashes=hashes, clrCallbackNs=clr, playerCallbackNs=times)
    (folder / "result.json").write_text(json.dumps(result, indent=2))
    print("PASS", result["scope"], run["commit"])


if __name__ == "__main__":
    main()
