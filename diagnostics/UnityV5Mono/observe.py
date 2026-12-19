"""One authorized Mono overlay observation or offline receipt replay."""
import argparse
import json
import math
from pathlib import Path
import re
import shutil
import struct
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
from UnityV5Player.observe import capture, read_stage, read_bound, digest, load, save, require

PLUGIN = "V5Mono_Data/Plugins/x86_64/UgevrV5Transport.dll"
INJECTOR = "BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll"
LOADER = "Scripted/openxr_loader.dll"
PROOF = "Scripted/loader.receipt"
RESIZE = "v5-mono-resize"
SWITCH = "-v5FixtureResize"
LOSS = "v5-mono-target-loss"
LOSS_SWITCH = "-v5FixtureTargetLoss"
SESSION = "v5-mono-session-reset"
SESSION_SWITCH = "-v5FixtureSessionReset"
MSAA = "v5-mono-msaa4x"
MSAA_SWITCH = "-v5FixtureMSAA4x"
RECOVERY = "v5-mono-msaa4x-recovery"
RECOVERY_SWITCH = "-v5FixtureMSAA4xRecovery"
MSAA_OPTION = "-ugevrOpenXRV5MSAA4x"
SHADER = "Project/Assets/Resolve4x.shader"
OPTICS = "v5-mono-optics"
OPTICS_SWITCH = "-v5FixtureOptics"
UPRIGHT = "v5-mono-upright"
UPRIGHT_SWITCH = "-v5FixtureUpright"
GRIDS = {"v5-mono-scale75": (750, "-v5FixtureGrid75", "-ugevrV5EyeScale=0.75"),
         "v5-mono-scale125": (1250, "-v5FixtureGrid125", "-ugevrV5EyeScale=1.25")}
PROFILE_ARGS = {"v5-mono": [], OPTICS: [OPTICS_SWITCH], UPRIGHT: [UPRIGHT_SWITCH],
                RESIZE: [SWITCH], LOSS: [LOSS_SWITCH], SESSION: [SESSION_SWITCH],
                MSAA: [MSAA_SWITCH], RECOVERY: [RECOVERY_SWITCH]}
PROFILE_ARGS.update({key: [flag, option] for key, (_, flag, option) in GRIDS.items()})


def inventory(folder):
    return {p.relative_to(folder).as_posix(): digest(p) for p in folder.rglob("*") if p.is_file()}


def inputs(root, expected):
    info = load(root / "preflight.json", expected)
    files = info["files"]
    require(info["profile"] in PROFILE_ARGS and LOADER in files, "Wrong profile")
    require((SHADER in files) == (info["profile"] in (MSAA, RECOVERY)), "Wrong shader profile")
    if SHADER in files:
        require(digest(HERE / "Resolve4x.shader") == files[SHADER], "Shader drift")
    require({k for k in files if k.startswith("Scripted/")} == {LOADER}, "Unexpected loader inputs")
    for name in (PLUGIN, INJECTOR, "winhttp.dll", "doorstop_config.ini", "BepInEx/core/BepInEx.dll"):
        require("Overlay/" + name in files, "Missing packaged " + name)
    for key, sha in files.items():
        require(key.split("/")[0] in ("Project", "Overlay", "Scripted") and
                (root / key).resolve().is_relative_to(root) and digest(root / key) == sha, "Input drift " + key)
    return info


def preflight(root, expected, editor):
    info = inputs(root, expected)
    require(editor == Path(info["editor"]) and digest(editor) == info["editorHash"], "Editor drift")
    for folder in ("Project", "Overlay", "Scripted"):
        require(inventory(root / folder) == subset(info, folder), "Unexpected files " + folder)
    for name in ("Assets/Editor/BuildV5Player.cs", "Assets/V5PlayerProbe.cs"):
        require(digest(HERE / Path(name).name) == info["files"]["Project/" + name], "Scene drift")
    for path in ("Work", "build.json", "run.json", "editor.log", "player.log",
                 "editor-request.json", "editor-exit.json", "player-request.json", "player-exit.json"):
        require(not (root / path).exists(), "Already used")
    return info


def subset(info, folder):
    return {k[len(folder)+1:]: v for k, v in info["files"].items() if k.startswith(folder + "/")}


def check_player(player, info, before=None):
    files = inventory(player)
    for name in ("V5Mono.exe", "UnityPlayer.dll", "V5Mono_Data/Managed/Assembly-CSharp.dll"):
        require(name in files and (player / name).stat().st_size, "Missing " + name)
    for key, sha in subset(info, "Overlay").items():
        require(files.get(key) == sha, "Overlay mismatch " + key)
    for key in (PLUGIN, INJECTOR, "winhttp.dll"):
        require([k for k in files if Path(k).name.casefold() == Path(key).name.casefold()] == [key], "Shadow " + key)
    for name in files:
        lower = name.casefold()
        require(Path(lower).name not in {"openxr_loader.dll", "openvr_api.dll", "unityvrrenderbridge.dll",
                "ugevr.openxr.dll", "warphost.dll"}, "Unexpected runtime")
        if lower.endswith(".dll") and ("plugins" in lower.split("/") or lower.startswith("bepinex/")):
            require("Overlay/" + name in info["files"], "Unexpected plugin " + name)
    if before is not None:
        require(all(files.get(k) == v for k, v in before.items()), "Player drift")
        require(all(k.startswith("BepInEx/") and not k.lower().endswith((".dll", ".exe"))
                    for k in files.keys() - before.keys()), "Unexpected output")
    return files


def commands(root, info):
    project = root / "Work"
    msaa = info["profile"] in (MSAA, RECOVERY)
    options = PROFILE_ARGS[info["profile"]]
    scene = options[:1] if msaa or info["profile"] in (OPTICS, UPRIGHT) or info["profile"] in GRIDS else []
    return dict(editor=[info["editor"], "-batchmode", "-quit", "-projectPath", str(project), "-buildTarget",
                        "Win64", "-executeMethod", "BuildV5Player.Build", *scene],
                player=[str(project / "Player/V5Mono.exe"), "-force-d3d12", "-screen-fullscreen", "0",
                        "-screen-width", "640", "-screen-height", "480",
                        *options, MSAA_OPTION if msaa else "-ugevrOpenXRV5", str(root / LOADER)])


def marker_receipt(pose, upright=False):
    # Project the physical quad boundaries forward. Each token is the
    # first covered pixel in row-major order and the measured white area.
    tokens = []
    differences = []
    upper_x = .1875 if upright else 0
    for side, principal, focal in ((-1, 66, 64), (1, 63, 2048 / 31)):
        slope = side * .04 if pose >= 2 else 0
        origin = side * (.036 if pose % 2 else .027)
        mask = set()
        for x, y, z in ((0, 0, .5), (-.8125, 0, 1), (.8125, 0, 1),
                        (0, -.4375, 1), (upper_x, .4375, 1)):
            def column(offset):
                a = (x - origin) / z + offset
                return principal + 64 * (a - slope) / (1 + a * slope)
            covered = []
            for u in range(128):
                if not column(-1/32) < u + .5 < column(1/32):
                    continue
                scale = focal * (1 - slope * (u + .5 - principal) / 64) / math.sqrt(1 + slope**2)
                covered.extend(v * 128 + u for v in range(64)
                               if abs((32 - v - .5) / scale - y / z) < 1/32)
            require(covered, "Invisible optics marker")
            tokens.append(f"{min(covered)}:{len(covered)}")
            if upright:
                mask.update(covered)
        if upright:
            flipped = {(63 - p // 128) * 128 + p % 128 for p in mask}
            differences.append(len(mask ^ flipped))
    if upright:
        require(all(differences), "Ambiguous vertical orientation")
        tokens.append(f"reverseDiff={differences[0]},{differences[1]}")
    return " ".join(tokens)


def verify(log, proof, resize=False, loss=False, session=False, msaa=False, recovery=False, grid=0,
           optics=False, upright=False):
    require(grid in (0, 750, 1250), "Unexpected grid scale")
    require(sum((resize, loss, session, msaa, recovery, bool(grid), optics, upright)) <= 1, "Mixed profiles")
    optics = optics or upright
    lines = [s.strip() for s in log.splitlines()]
    require(lines.count("Initialize engine version: 2019.4.31f1 (bd5abf232a62)") == 1, "Version")
    versions = [s for s in lines if s.startswith("Version:") and "Direct3D" in s]
    require(len(versions) == 1 and re.match(r"Version:\s+Direct3D 12\b", versions[0]), "Renderer")
    require(not any(re.search(r"^\S*Exception:|^Shader error|^Crash!!!|D3D12.*(?:error|device removed)|"
                              r"UGEVR_V5_MONO (?:refused|failed|retained|retirement)", s, re.I)
                    for s in lines), "Player error")
    pairs = [s for s in lines if s.startswith("UGEVR_MONO")]
    native = proof.splitlines()
    boundary = 3 if loss or session else 60 if resize or grid else 0
    count = 66 if recovery else boundary + 3 if boundary else 48
    if recovery or grid:
        # Positions are expressed in completed pairs, before the next pair.
        def extract(rows, events):
            output = []
            index = 0
            for completed in range(count + 1):
                markers = events.get(completed, [])
                require(rows[index:index+len(markers)] == markers, f"Recovery order after {completed}")
                index += len(markers)
                require(index < len(rows), "Incomplete recovery")
                output.append(rows[index])
                index += 1
            require(index == len(rows), "Unexpected recovery rows")
            return output

    if grid:
        sizes = ("96x48", "192x96") if grid == 750 else ("160x80", "320x160")
        native = extract(native, {
            0: ["session created=1 retired=0"],
            60: [f"session retired=60 {sizes[0]} CCLS", "session created=2 retired=60"],
            63: [f"session retired=63 {sizes[1]} CCLSCLS"]})
    if recovery:
        pairs = extract(pairs, {
            60: ["UGEVR_MONO rebound posted=60 stale=refused oldReset=refused released=1"],
            62: ["UGEVR_MONO reset pending=63 duplicate=refused"],
            63: ["UGEVR_MONO reset retired=63 both=created",
                 "UGEVR_MONO rebound posted=63 stale=refused oldReset=refused released=1"]})
        native = extract(native, {
            0: ["session created=1 retired=0"],
            60: ["session retired=60 128x64 CCLS", "session created=2 retired=60"],
            63: ["session retired=63 256x128 CCLSCLS", "session created=3 retired=63"],
            66: ["session retired=66 256x128 CCLSCLSCLS"]})
    if loss:
        require(len(pairs) == 8 and pairs[3] == "UGEVR_MONO loss retired=3 right=lost left=created",
                "Missing isolated target loss")
        pairs = pairs[:3] + pairs[4:]
    if session:
        require(len(pairs) == 9 and pairs[2] == "UGEVR_MONO reset pending=3 duplicate=refused" and
                pairs[4] == "UGEVR_MONO reset retired=3 both=created", "Wrong session reset order")
        require(len(native) == 11 and native[0] == "session created=1 retired=0" and
                native[5] == "session created=2 retired=3", "Wrong session creation")
        pairs = pairs[:2] + [pairs[3]] + pairs[5:]
        native = native[1:5] + native[6:]
    if loss or session:
        require(len(native) == 9 and native[3] == "session retired=3 128x64 CCLS" and
                native[7] == "session retired=6 128x64 CCLSCLS", "Wrong session retirement")
        native = native[:3] + native[4:7] + native[8:]
    end = f"UGEVR_MONO pass draws={count*2} restored=1 closed=1"
    if msaa or optics:
        end += " released=1"
    if boundary:
        end += f" stalePosted={boundary} staleRejected=1 released=1"
    if session:
        end += " oldReset=refused"
    close = "close CCLSCLSI" if boundary else "close CCLSI"
    if recovery:
        end += " stalePosted=63 staleRejected=1 released=1 oldReset=refused"
        close = "close CCLSCLSCLSI"
    require(len(pairs) == len(native) == count+1 and pairs[-1] == end and
            native[-1] == close, "Missing ordered shutdown")
    binding = None
    markers = [marker_receipt(i, upright) for i in range(4)] if optics else []
    for n in range(1, count+1):
        time = 123456789 + (n - 1) * 11111111
        generation = 2 if boundary and n > boundary else 1
        if recovery:
            generation = 1 if n <= 60 else 2 if n <= 63 else 3
        large = (resize or recovery or grid) and n > 60
        pixels, size = (32768, "256x128") if large else (8192, "128x64")
        suffix = f" {size} serial={n}" if boundary else ""
        row = f"pair {n} {time} {pixels} {pixels}"
        if grid:
            allocated = sizes[int(large)]
            suffix = (f" {allocated} serial={n} recommended={size} allocated={allocated}"
                      f" scaleMilli={grid} aspect=2 frustum=1 owner=1")
            width, height = map(int, allocated.split("x"))
            total = width * height
            # Eight vertical strips occupy 1/4, six horizontal bands 3/8.
            white = total * 17 // 32
            row = f"pair {n} {time} {total} {total} grid={allocated} white={white},{white}"
        if optics:
            pose = (n - 1) % 4
            suffix = f" 128x64 serial={n} optics={pose} poses=2 frusta=2 owner=1"
            if upright:
                suffix += " chart=upper-right gpuY=positive winding=restored"
            row += f" optics={pose} {markers[pose]}"
        if msaa or recovery:
            mixed = 1024 if large else 256
            suffix = f" {size} serial={n} view=R8G8B8A8_UNorm samples=4 bindMS=1 owner=1"
            row += f" resolved={mixed},{mixed} rgba=63,0,189,255"
        match = re.fullmatch(rf"UGEVR_MONO pair {generation} {n} {time} (\d+) (\d+){suffix}", pairs[n-1])
        require(match and native[n-1] == row, "Stereo mismatch " + str(n))
        values = [int(v) for v in match.groups()]
        if not binding:
            binding = values
        expected = [generation, binding[1]] if boundary or msaa or recovery or optics else binding
        require(values == expected and all(0 < v < 2**64 for v in values), "Binding drift")
    result = dict(status="passed", pairs=count, draws=count*2, binding=binding, restored=True, drained=True, dispatch="scripted")
    if optics:
        result.update(profile=UPRIGHT if upright else OPTICS, samples=1, poses=4, markersPerEye=5, released=True)
        if upright:
            result.update(upperMarker="right", rowZero="positiveY")
    if recovery:
        result.update(profile=RECOVERY, samples=4, view="R8G8B8A8_UNorm", resolvedPerEye=[256, 1024, 1024],
                      firstResizedPair=61, firstRecreatedPair=64, replacement=values, stalePosted=[60, 63],
                      staleRejected=True, oldResetRejected=True, released=True)
    if msaa:
        result.update(profile=MSAA, samples=4, view="R8G8B8A8_UNorm", resolvedPerEye=256, released=True)
    if grid:
        result.update(profile="v5-mono-scale75" if grid == 750 else "v5-mono-scale125",
                      scaleMilli=grid, recommended=["128x64", "256x128"], allocated=list(sizes),
                      aspect=2, frustum=True, grid=True, replacement=values, firstResizedPair=61,
                      stalePosted=60, staleRejected=True, released=True)
    if resize:
        result.update(profile=RESIZE, replacement=values, firstResizedPair=61, stalePosted=60, staleRejected=True)
    if loss:
        result.update(profile=LOSS, replacement=values, lostEye="right", firstReplacedPair=4,
                      stalePosted=3, staleRejected=True, released=True)
    if session:
        result.update(profile=SESSION, replacement=values, firstReplacedPair=4, oldResetRejected=True,
                      stalePosted=3, staleRejected=True, released=True)
    return result


def outcome(root, stage, identity, args):
    receipt, log = read_stage(root, stage, identity, args[stage])
    result = dict(status="failed", stage=stage, exit=receipt.get("exit"), timeout=receipt.get("timeout", False),
                  observations=[s.strip() for s in log.splitlines() if "UGEVR_" in s])
    if result["exit"] != 0 or not log:
        return result
    if stage == "editor":
        return None
    try:
        require((root / PROOF).is_file(), "Missing loader receipt")
        player = args["player"]
        grid = next((milli for milli, flag, option in GRIDS.values() if flag in player and option in player), 0)
        return verify(log, (root / PROOF).read_text(), resize=SWITCH in player, loss=LOSS_SWITCH in player,
                      session=SESSION_SWITCH in player, msaa=MSAA_SWITCH in player, recovery=RECOVERY_SWITCH in player,
                      grid=grid, optics=OPTICS_SWITCH in player, upright=UPRIGHT_SWITCH in player)
    except ValueError as error:
        return dict(result, reason=str(error))


def observe(root, expected, editor):
    info = preflight(root, expected, editor)
    args = commands(root, info)
    project = root / "Work"
    shutil.copytree(root / "Project", project)
    editor_id = capture(root, "editor", args["editor"], project, 240)
    failure = outcome(root, "editor", editor_id, args)
    run = dict(preflight=expected.lower(), editor=editor_id, outcome=failure)
    if failure is None:
        player = project / "Player"
        for key in subset(info, "Overlay"):
            target = player / key
            require(not target.exists(), "Overlay collision " + key)
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(root / "Overlay" / key, target)
        files = check_player(player, info)
        require(inventory(root / "Scripted") == subset(info, "Scripted"), "Loader drift")
        run["build"] = save(root / "build.json", dict(editor=editor_id, files=files, preflight=expected.lower()))
        run["player"] = capture(root, "player", args["player"], player, 60)
        run["proof"] = digest(root / PROOF) if (root / PROOF).exists() else None
        run["outcome"] = outcome(root, "player", run["player"], args)
    save(root / "run.json", run)


def replay(root, expected):
    info = inputs(root, expected)
    args = commands(root, info)
    run = json.loads((root / "run.json").read_bytes())
    require(run["preflight"] == expected.lower(), "Preflight mismatch")
    result = outcome(root, "editor", run["editor"], args)
    if result is None:
        build = load(root / "build.json", run["build"])
        require(build["preflight"] == run["preflight"] and build["editor"] == run["editor"], "Build drift")
        check_player(root / "Work/Player", info, build["files"])
        proof = digest(root / PROOF) if (root / PROOF).exists() else None
        require(proof == run["proof"], "Proof drift")
        result = outcome(root, "player", run["player"], args)
    require(result == run["outcome"], "Outcome drift")
    return result


def loader_image(data):
    """Ignore only the two linker timestamps in the x64 scripted loader."""
    def word(offset):
        return struct.unpack_from("<I", data, offset)[0]

    pe = word(60)
    opt = pe + 24
    require(data[:2] == b"MZ" and data[pe:pe+6] == b"PE\0\0\x64\x86" and
            data[opt:opt+2] == b"\x0b\x02", "Expected x64 loader")
    directory = opt + 112 + 6 * 8  # PE32+ debug data directory
    rva = word(directory)
    require(rva and word(directory + 4) >= 28, "Missing linker debug entry")
    sections = opt + struct.unpack_from("<H", data, pe + 20)[0]
    for i in range(struct.unpack_from("<H", data, pe + 6)[0]):
        section = sections + i * 40
        offset = rva - word(section + 12)
        if 0 <= offset <= word(section + 16) - 28:
            debug = word(section + 20) + offset
            require(debug + 28 <= len(data) and word(debug + 4) == word(pe + 8), "Loader timestamp drift")
            normalized = bytearray(data)
            for stamp in (pe + 8, debug + 4):
                normalized[stamp:stamp+4] = bytes(4)
            return normalized
    raise ValueError("Missing linker debug section")


def grid_capture(root, preflight_sha, run_sha, milli):
    root = Path(root).resolve()
    run = load(root / "run.json", run_sha)
    info = inputs(root, preflight_sha)
    require(info["profile"] == f"v5-mono-scale{milli//10}", "Wrong scale profile")
    result = replay(root, preflight_sha)
    require(result["status"] == "passed" and result["scaleMilli"] == milli, "Failed scale replay")
    # Replay checks exact commands, every pose/frustum assertion, target lifetime,
    # the full pixel oracle and session ordering. Keep the original measured counts.
    proof = read_bound(root / PROOF, run["proof"]).decode("ascii")
    rows = []
    for line in proof.splitlines():
        if line.startswith("pair "):
            _, number, time, left, right, extent, white = line.split()
            w, h = map(int, extent.removeprefix("grid=").split("x"))
            counts = list(map(int, white.removeprefix("white=").split(",")))
            require(int(left) == int(right) == w*h and counts[0] == counts[1], "Eye disagreement")
            rows.append((int(number), int(time), w, h, counts[0]))
    require(len(rows) == 63 and run == load(root / "run.json", run_sha), "Scale capture drift")
    return info, result, rows


def compare_scales(small, large):
    """Compare two externally pinned, independently replayed player captures."""
    a, low, before = grid_capture(*small, 750)
    b, high, after = grid_capture(*large, 1250)
    require(a["editorHash"] == b["editorHash"] and a["files"].keys() == b["files"].keys(),
            "Different editor or fixture inventory")
    for key, sha in a["files"].items():
        if sha == b["files"][key] or key == "Overlay/v5-mono.md":
            continue
        require(key == LOADER, "Different fixture input " + key)
        images = [loader_image(read_bound(Path(args[0]) / key, info["files"][key]))
                  for args, info in ((small, a), (large, b))]
        require(images[0] == images[1], "Different grid loader")
    for key in ("recommended", "aspect", "frustum", "firstResizedPair", "stalePosted",
                "staleRejected", "restored", "released", "drained"):
        require(low[key] == high[key], "Scale mismatch " + key)
    phases = []
    for (n, time, w, h, white), (m, stamp, x, y, lit) in zip(before, after):
        rw, rh = map(int, low["recommended"][int(n > 60)].split("x"))
        require((n, time) == (m, stamp) and 4*w == 3*rw and 4*h == 3*rh and
                4*x == 5*rw and 4*y == 5*rh and white*x*y == lit*w*h, "Grid mismatch " + str(n))
        if n in (1, 61):
            phases.append(dict(firstPair=n, recommended=[rw, rh], allocated=[[w, h], [x, y]],
                               whitePerEye=[white, lit], blackPerEye=[w*h-white, x*y-lit]))
    return dict(status="passed", profiles=[low["profile"], high["profile"]], phases=phases,
                runHashes=[small[2], large[2]], framesCompared=len(before), aspect=low["aspect"],
                frustum=low["frustum"], restored=True, released=True, drained=True, staleRejected=True)


if __name__ == "__main__":
    if sys.argv[1:2] == ["compare-scales"]:
        compare = argparse.ArgumentParser(allow_abbrev=False)
        compare.add_argument("action", choices=["compare-scales"])
        for flag in ("--down", "--up"):
            compare.add_argument(flag, nargs=3, required=True, metavar=("ROOT", "PREFLIGHT_SHA256", "RUN_SHA256"))
        options = compare.parse_args()
        print(json.dumps(compare_scales(options.down, options.up)))
        sys.exit(0)

    parser = argparse.ArgumentParser()
    parser.add_argument("action", choices=("observe", "replay", "preflight"))
    parser.add_argument("root", type=Path)
    parser.add_argument("--preflight-sha256", required=True)
    parser.add_argument("--editor", type=Path)
    options = parser.parse_args()
    folder = options.root.resolve()
    if options.action != "replay":
        require(options.editor, "Editor required")
        if options.action == "preflight":
            preflight(folder, options.preflight_sha256, options.editor.resolve())
            print("PASS V5 Mono offline preflight")
            sys.exit(0)
        observe(folder, options.preflight_sha256, options.editor.resolve())
    result = replay(folder, options.preflight_sha256)
    print(json.dumps(result))
    sys.exit(0 if result["status"] == "passed" else 1)
