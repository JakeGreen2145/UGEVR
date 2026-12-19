"""Run directly for simulated receipts, or pass Package for offline Windows WARP."""
import configparser
import hashlib
import json
import os
import struct
import subprocess
import tempfile
import unittest
import zipfile
from pathlib import Path
from unittest.mock import patch

if __package__:
    from . import observe as o
else:
    import observe as o


def evidence(resize=False, msaa=False):
    lines = ["Initialize engine version: 2019.4.31f1 (bd5abf232a62)", "Version: Direct3D 12"]
    native = []
    for n in range(1, 64 if resize else 49):
        time = 123456789 + (n-1)*11111111
        if resize:
            generation, size = (1, "128x64") if n < 61 else (2, "256x128")
            lines.append(f"UGEVR_MONO pair {generation} {n} {time} {generation} 9 {size} serial={n}")
        elif msaa:
            lines.append(f"UGEVR_MONO pair 1 {n} {time} 1 9 128x64 serial={n} "
                         "view=R8G8B8A8_UNorm samples=4 bindMS=1 owner=1")
        else:
            lines.append(f"UGEVR_MONO pair 1 {n} {time} 42 1")
        pixels = "8192 8192" if n < 61 else "32768 32768"
        if msaa:
            pixels += " resolved=256,256 rgba=63,0,189,255"
        native.append(f"pair {n} {time} {pixels}")
    if resize:
        return ("\n".join(lines + ["UGEVR_MONO pass draws=126 restored=1 closed=1 stalePosted=60 staleRejected=1 released=1"]),
                "\n".join(native + ["close CCLSCLSI"]))
    return ("\n".join(lines + ["UGEVR_MONO pass draws=96 restored=1 closed=1" + (" released=1" if msaa else "")]),
            "\n".join(native + ["close CCLSI"]))


def optics_evidence(upright=False):
    lines = ["Initialize engine version: 2019.4.31f1 (bd5abf232a62)", "Version: Direct3D 12"]
    native = []
    # Freeze all four symmetric poses from #491 (33f2fd7) independently
    # of the replay implementation. They carry no orientation evidence.
    markers = [o.marker_receipt(i, True) for i in range(4)] if upright else [
        "3907:16 3854:16 3958:16 7490:16 322:16 3898:16 3847:16 3951:16 7611:16 187:16",
        "3909:16 3854:16 3958:16 7490:16 322:16 3896:16 3847:16 3951:16 7611:16 187:16",
        "3910:16 3858:16 3962:16 7492:16 324:16 3895:16 3843:16 3947:16 7609:16 185:16",
        "3911:16 3858:16 3963:16 7493:16 325:16 3894:16 3842:16 3947:16 7608:16 184:16",
    ]
    for n in range(1, 49):
        time, pose = 123456789 + (n-1)*11111111, (n-1) % 4
        lines.append(f"UGEVR_MONO pair 1 {n} {time} 1 9 128x64 serial={n} optics={pose} poses=2 frusta=2 owner=1")
        if upright:
            lines[-1] += " chart=upper-right gpuY=positive winding=restored"
        native.append(f"pair {n} {time} 8192 8192 optics={pose} {markers[pose]}")
    return ("\n".join(lines + ["UGEVR_MONO pass draws=96 restored=1 closed=1 released=1"]),
            "\n".join(native + ["close CCLSI"]))


def grid_evidence(milli):
    stages = {750: [("96x48", 4608, 2448), ("192x96", 18432, 9792)],
              1250: [("160x80", 12800, 6800), ("320x160", 51200, 27200)]}[milli]
    managed = ["Initialize engine version: 2019.4.31f1 (bd5abf232a62)", "Version: Direct3D 12"]
    proof = ["session created=1 retired=0"]
    for n in range(1, 64):
        generation = 1 if n <= 60 else 2
        size, pixels, white = stages[generation-1]
        common = "128x64" if n <= 60 else "256x128"
        time = 123456789 + (n-1)*11111111
        managed.append(f"UGEVR_MONO pair {generation} {n} {time} {generation} 5 {size} serial={n} "
                       f"recommended={common} allocated={size} scaleMilli={milli} aspect=2 frustum=1 owner=1")
        proof.append(f"pair {n} {time} {pixels} {pixels} grid={size} white={white},{white}")
        if n == 60:
            proof.extend([f"session retired=60 {size} CCLS", "session created=2 retired=60"])
    proof.extend([f"session retired=63 {size} CCLSCLS", "close CCLSCLSI"])
    managed.append("UGEVR_MONO pass draws=126 restored=1 closed=1 stalePosted=60 staleRejected=1 released=1")
    return "\n".join(managed), "\n".join(proof)


def odd_grid_rows():
    # Physical world coordinates in 1/32 units. Count illuminated columns
    # and rows separately instead of repeating the loader's texture lookup.
    yield "session created=1 retired=0"
    for n in range(1, 64):
        w, h = (97, 49) if n <= 60 else (101, 53)
        head = (0, 4, -4)[(n-1) % 3]
        rows = sum(any(t*h >= 16*(h-2*y-1) > (t-2)*h for t in range(16, -16, -6))
                   for y in range(h))
        areas, edges = [], []
        for side in (-1, 1):
            # Eye offset +/-1 and asymmetric frustum offset +/-2.
            columns = set()
            for x in range(w):
                world = (head + 3*side)*w + 32*(2*x+1-w)
                if any(a*w <= world < (a+2)*w for a in range(-39, 42, 8)):
                    columns.add(x)
            areas.append(str(rows*w + (h-rows)*len(columns)))
            edges.append(",".join(str(h if x in columns else rows) for x in (0, w-1)))
        yield (f"pair {n} {123456789+(n-1)*11111111} {w*h} {w*h} grid={w}x{h} "
               f"white={','.join(areas)} edges={'/'.join(edges)}")
        if n == 60:
            yield "session retired=60 97x49 CCLS"
            yield "session created=2 retired=60"
    yield "session retired=63 101x53 CCLSCLS"
    yield "close CCLSCLSI"


def recovery_evidence():
    log = ["Initialize engine version: 2019.4.31f1 (bd5abf232a62)", "Version: Direct3D 12"]
    rows = []
    for generation, start, end, extent, pixels, chart in (
            (1, 1, 60, "128x64", 8192, 256),
            (2, 61, 63, "256x128", 32768, 1024),
            (3, 64, 66, "256x128", 32768, 1024)):
        rows.append(f"session created={generation} retired={start-1}")
        if generation > 1:
            log.append(f"UGEVR_MONO rebound posted={start-1} stale=refused oldReset=refused released=1")
        for n in range(start, end+1):
            if n == 63:
                log.append("UGEVR_MONO reset pending=63 duplicate=refused")
            time = 123456789 + (n-1)*11111111
            log.append(f"UGEVR_MONO pair {generation} {n} {time} {generation} 9 {extent} serial={n} "
                       "view=R8G8B8A8_UNorm samples=4 bindMS=1 owner=1")
            rows.append(f"pair {n} {time} {pixels} {pixels} resolved={chart},{chart} rgba=63,0,189,255")
        if generation == 2:
            log.append("UGEVR_MONO reset retired=63 both=created")
        rows.append(f"session retired={end} {extent} C" + "CLS" * generation)
    log.append("UGEVR_MONO pass draws=132 restored=1 closed=1 stalePosted=63 staleRejected=1 released=1 oldReset=refused")
    rows.append("close CCLSCLSCLSI")
    return "\n".join(log), "\n".join(rows)


def loss_evidence(session=False):
    lines = ["Initialize engine version: 2019.4.31f1 (bd5abf232a62)", "Version: Direct3D 12"]
    proof = ["session created=1 retired=0"] if session else []
    for n, generation in enumerate((1, 1, 1, 2, 2, 2), 1):
        time = 123456789 + (n-1)*11111111
        if n == 3 and session:
            lines.append("UGEVR_MONO reset pending=3 duplicate=refused")
        lines.append(f"UGEVR_MONO pair {generation} {n} {time} {generation} 7 128x64 serial={n}")
        proof.append(f"pair {n} {time} 8192 8192")
        if n == 3:
            lines.append("UGEVR_MONO reset retired=3 both=created" if session else
                         "UGEVR_MONO loss retired=3 right=lost left=created")
            proof.append("session retired=3 128x64 CCLS")
            if session:
                proof.append("session created=2 retired=3")
    lines.append("UGEVR_MONO pass draws=12 restored=1 closed=1 stalePosted=3 staleRejected=1 released=1" +
                 (" oldReset=refused" if session else ""))
    proof.extend(["session retired=6 128x64 CCLSCLS", "close CCLSCLSI"])
    return "\n".join(lines), "\n".join(proof)


class Checks(unittest.TestCase):
    def setUp(self):
        self.new_fixture()

    def new_fixture(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.editor = self.root / "editor.exe"
        self.editor.write_bytes(b"editor")
        files = {}
        for name in [o.LOADER, "Overlay/" + o.PLUGIN, "Overlay/" + o.INJECTOR, "Overlay/winhttp.dll",
                     "Overlay/BepInEx/core/BepInEx.dll", "Overlay/doorstop_config.ini",
                     "Project/Assets/V5PlayerProbe.cs", "Project/Assets/Editor/BuildV5Player.cs"]:
            file = self.root / name
            file.parent.mkdir(parents=True, exist_ok=True)
            file.write_bytes((o.HERE / file.name).read_bytes() if name.endswith(".cs") else b"data")
            files[name] = o.digest(file)
        self.sha = o.save(self.root / "preflight.json", dict(profile="v5-mono", files=files,
                          editor=str(self.editor), editorHash=o.digest(self.editor)))
        self.code = 0
        self.shadow = False

    def simulate(self, args, cwd, timeout):
        log = Path(args[-1])
        if log.name == "editor.log":
            for key in ["V5Mono.exe", "UnityPlayer.dll", "V5Mono_Data/Managed/Assembly-CSharp.dll"]:
                file = cwd / "Player" / key
                file.parent.mkdir(parents=True, exist_ok=True)
                file.write_bytes(b"binary")
            if self.shadow:
                (cwd / "Player/UGEVRV5TRANSPORT.dll").write_bytes(b"wrong")
            log.write_text("build")
            return subprocess.CompletedProcess(args, 0)
        recovery = "-v5FixtureMSAA4xRecovery" in args
        msaa = recovery or "-v5FixtureMSAA4x" in args
        self.assertEqual(args[-4:-2], ["-ugevrOpenXRV5MSAA4x" if msaa else "-ugevrOpenXRV5", str(self.root / o.LOADER)])
        if "-v5FixtureGrid75" in args or "-v5FixtureGrid125" in args:
            small = "-v5FixtureGrid75" in args
            self.assertEqual(args[-5], "-ugevrV5EyeScale=" + ("0.75" if small else "1.25"))
            managed, proof = grid_evidence(750 if small else 1250)
        elif "-v5FixtureUpright" in args:
            managed, proof = optics_evidence(True)
        elif "-v5FixtureOptics" in args:
            managed, proof = optics_evidence()
        elif recovery:
            managed, proof = recovery_evidence()
        elif "-v5FixtureSessionReset" in args:
            managed, proof = loss_evidence(session=True)
        else:
            managed, proof = loss_evidence() if "-v5FixtureTargetLoss" in args else evidence("-v5FixtureResize" in args, msaa)
        if self.code:
            log.write_text("UGEVR_MONO refused=boot")
        else:
            log.write_text(managed)
            (self.root / o.PROOF).write_text(proof)
        return subprocess.CompletedProcess(args, self.code)

    def capture(self):
        with patch("subprocess.run", side_effect=self.simulate):
            o.observe(self.root, self.sha, self.editor)
        return o.replay(self.root, self.sha)

    def test_bound(self):
        self.assertEqual(self.capture()["pairs"], 48)
        with self.assertRaises(ValueError):
            self.capture()
        (self.root / o.PROOF).write_text("close CCLSI")
        with self.assertRaises(ValueError):
            o.replay(self.root, self.sha)

    def test_optics_commands_and_replay(self):
        manifest = self.root / "preflight.json"
        info = json.loads(manifest.read_bytes())
        info["profile"] = "v5-mono-optics"
        manifest.unlink()
        self.sha = o.save(manifest, info)
        args = o.commands(self.root, info)
        for command in args.values():
            self.assertEqual([s for s in command if s.startswith("-v5Fixture")], ["-v5FixtureOptics"])
        self.assertEqual(args["player"][-2], "-ugevrOpenXRV5")
        result = self.capture()
        self.assertEqual((result["pairs"], result["poses"], result["markersPerEye"]), (48, 4, 5))
        self.assertTrue(result["released"])

    def test_upright_profile_and_legacy_replay_are_distinct(self):
        manifest = self.root / "preflight.json"
        info = json.loads(manifest.read_bytes())
        info["profile"] = "v5-mono-upright"
        manifest.unlink()
        self.sha = o.save(manifest, info)
        for command in o.commands(self.root, info).values():
            self.assertEqual([s for s in command if s.startswith("-v5Fixture")], ["-v5FixtureUpright"])
        outcome = self.capture()
        self.assertEqual((outcome["profile"], outcome["rowZero"]), ("v5-mono-upright", "positiveY"))
        log, proof = optics_evidence(True)
        old_log, old_proof = optics_evidence()
        self.assertNotIn("rowZero", o.verify(old_log, old_proof, optics=True))
        for args, flags in (((log, proof), dict(optics=True)), ((old_log, old_proof), dict(upright=True)),
                            ((log, proof), dict(optics=True, upright=True)),
                            ((old_log, proof), dict(upright=True)), ((log, old_proof), dict(upright=True))):
            with self.assertRaises(ValueError):
                o.verify(*args, **flags)

    def test_upright_requires_top_marker_and_reverse_difference_in_each_eye(self):
        log, proof = optics_evidence(True)
        # Positive Y at x=.1875 maps to row 2 column 78, row 1 column 71.
        first = proof.splitlines()[0].split()
        self.assertEqual((first[10], first[15], first[16]), ("334:16", "199:16", "reverseDiff=64,64"))
        for token in ("gpuY=positive", "winding=restored"):
            with self.subTest(token=token), self.assertRaises(ValueError):
                o.verify(log.replace(token, "", 1), proof, upright=True)
        for before, after in (("334:16", "7502:16"), ("199:16", "7623:16"),
                              ("64,64", "64,0"), ("64,64", "0,64"), ("64,64", "63,64")):
            with self.subTest(after=after), self.assertRaises(ValueError):
                o.verify(log, proof.replace(before, after, 1), upright=True)

    def test_optics_rejects_stale_swapped_or_missing_markers(self):
        log, proof = optics_evidence()
        rows = proof.splitlines()
        first = rows[0].split()
        # At 54 mm the near centers are at columns 69.456 and 59.544.
        self.assertEqual((first[6], first[11]), ("3907:16", "3898:16"))
        self.assertEqual(len({tuple(row.split()[6:]) for row in rows[:4]}), 4)
        for bad in (first[:6] + first[11:] + first[6:11], first[:-1],
                    first[:6] + rows[2].split()[6:], first[:7] + ["0:0"] + first[8:]):
            with self.assertRaises(ValueError):
                o.verify(log, "\n".join([" ".join(bad)] + rows[1:]), optics=True)
        for token in ("frusta=2", "poses=2", "optics=2", "serial=48", "owner=1", "released=1"):
            with self.assertRaises(ValueError):
                o.verify(log.replace(token, "wrong", 1), proof, optics=True)
        with self.assertRaises(ValueError):
            o.verify(log, proof)
        with self.assertRaises(ValueError):
            o.verify(log, proof, optics=True, grid=750)

    def test_sample_command_and_replay(self):
        manifest = self.root / "preflight.json"
        info = json.loads(manifest.read_bytes())
        def write_manifest():
            manifest.write_text(json.dumps(info))
            return o.digest(manifest)

        info["profile"] = "v5-mono-msaa4x"
        with self.assertRaisesRegex(ValueError, "shader profile"):
            o.preflight(self.root, write_manifest(), self.editor)
        shader = self.root / o.SHADER
        shader.write_bytes(b"flat")
        info["files"][o.SHADER] = o.digest(shader)
        with self.assertRaisesRegex(ValueError, "Shader drift"):
            o.preflight(self.root, write_manifest(), self.editor)
        shader.write_bytes((o.HERE / "Resolve4x.shader").read_bytes())
        info["files"][o.SHADER] = o.digest(shader)
        self.sha = write_manifest()
        args = o.commands(self.root, info)
        for stage in ("editor", "player"):
            self.assertEqual(args[stage].count("-v5FixtureMSAA4x"), 1)
            self.assertNotIn("-ugevrOpenXRV5", args[stage])
        result = self.capture()
        self.assertEqual((result["pairs"], result["draws"], result["resolvedPerEye"], result["samples"]),
                         (48, 96, 256, 4))
        info["profile"] = "v5-mono"
        with self.assertRaisesRegex(ValueError, "shader profile"):
            o.inputs(self.root, write_manifest())

    def test_recovery_launch(self):
        manifest = self.root / "preflight.json"
        info = json.loads(manifest.read_bytes())
        info["profile"] = "v5-mono-msaa4x-recovery"
        shader = self.root / o.SHADER
        shader.write_bytes((o.HERE / shader.name).read_bytes())
        info["files"][o.SHADER] = o.digest(shader)
        manifest.write_text(json.dumps(info))
        self.sha = o.digest(manifest)
        for args in o.commands(self.root, info).values():
            self.assertEqual([a for a in args if a.startswith("-v5Fixture")], ["-v5FixtureMSAA4xRecovery"])
        result = self.capture()
        self.assertEqual((result["pairs"], result["draws"], result["replacement"], result["stalePosted"]),
                         (66, 132, [3, 9], [60, 63]))

    def test_recovery_oracle(self):
        log, proof = recovery_evidence()
        with self.assertRaises(ValueError):
            o.verify(log, proof, msaa=True)
        with self.assertRaises(ValueError):
            o.verify(log, proof, recovery=True, resize=True)
        for old in ("posted=60", "posted=63", "duplicate=refused", "both=created", "pair 3 64",
                    "3 9 256x128", "samples=4", "bindMS=1", "owner=1", "released=1", "oldReset=refused"):
            with self.subTest(old=old), self.assertRaises(ValueError):
                o.verify(log.replace(old, "wrong", 1), proof, recovery=True)
        for old, new in (("3 9 256x128", "3 10 256x128"), ("serial=64", "serial=63"),
                         ("3 9 256x128", "3 9 128x64"), ("3 9 256x128", "2 9 256x128")):
            with self.subTest(new=new), self.assertRaises(ValueError):
                o.verify(log.replace(old, new, 1), proof, recovery=True)
        for old in ("created=3", "retired=60 128x64", "retired=63 256x128", "32768 32768",
                    "1024,1024", "63,0,189,255", "close CCLSCLSCLSI"):
            with self.subTest(old=old), self.assertRaises(ValueError):
                o.verify(log, proof.replace(old, "wrong", 1), recovery=True)

    def test_sample_oracle(self):
        log, proof = evidence(msaa=True)
        with self.assertRaises(ValueError):
            o.verify(log, proof)
        with self.assertRaises(ValueError):
            o.verify(*evidence(), msaa=True)
        with self.assertRaises(ValueError):
            o.verify(log, proof, msaa=True, session=True)
        for part in ("serial=48", "R8G8B8A8_UNorm", "samples=4", "bindMS=1", "owner=1", "released=1"):
            with self.subTest(part=part), self.assertRaises(ValueError):
                o.verify(log.replace(part, "wrong", 1), proof, msaa=True)
        for color in ("252,0,0,255", "0,0,252,255", "255,255,255,255", "63,0,189,254"):
            with self.subTest(color=color), self.assertRaises(ValueError):
                o.verify(log, proof.replace("63,0,189,255", color, 1), msaa=True)
        with self.assertRaises(ValueError):
            o.verify(log, proof.replace("256,256", "256,255", 1), msaa=True)

    def grid_run(self, scale, changed=None, mutate=None):
        self.new_fixture()
        manifest = self.root / "preflight.json"
        info = json.loads(manifest.read_bytes())
        info["profile"] = f"v5-mono-scale{scale}"
        if changed:
            path = self.root / changed
            path.write_bytes(b"different binary")
            info["files"][changed] = o.digest(path)
        manifest.unlink()
        self.sha = o.save(manifest, info)
        rows = grid_evidence(scale*10)
        if mutate:
            rows = tuple(part.replace(*mutate, 1) for part in rows)
        with patch(__name__ + ".grid_evidence", return_value=rows):
            result = self.capture()
        self.assertEqual(result["status"], "failed" if mutate else "passed")
        return self.root, self.sha, o.digest(self.root / "run.json")

    def test_paired_grids(self):
        low, high = self.grid_run(75), self.grid_run(125)
        comparison = o.compare_scales(low, high)
        self.assertEqual(comparison["framesCompared"], 63)
        self.assertEqual([p["whitePerEye"] for p in comparison["phases"]], [[2448, 6800], [9792, 27200]])
        self.assertEqual(comparison["phases"][1]["blackPerEye"], [8640, 24000])
        for a, b in ((high, low), (low, low), (low, (high[0], low[1], high[2])),
                     (low, (high[0], high[1], low[2]))):
            with self.assertRaises(ValueError):
                o.compare_scales(a, b)

    def test_paired_input_drift(self):
        low = self.grid_run(75)
        for key in ("Overlay/" + o.PLUGIN, "Overlay/" + o.INJECTOR, "Overlay/doorstop_config.ini"):
            high = self.grid_run(125, changed=key)
            with self.assertRaisesRegex(ValueError, "Different fixture input"):
                o.compare_scales(low, high)

    def test_paired_measurement_drift(self):
        low = self.grid_run(75)
        for change in (("recommended=256x128", "recommended=320x160"), ("frustum=1", "frustum=0"),
                       ("white=6800,6800", "white=6800,6799"), ("aspect=2", "aspect=1"),
                       ("released=1", "released=0"), ("restored=1", "restored=0"),
                       ("owner=1", "owner=0"), ("staleRejected=1", "staleRejected=0")):
            high = self.grid_run(125, mutate=change)
            with self.assertRaisesRegex(ValueError, "Failed scale replay"):
                o.compare_scales(low, high)

    def test_loader_build_time_only(self):
        def image(stamp):
            data = bytearray(1024)
            data[:2] = b"MZ"
            struct.pack_into("<I", data, 60, 64)
            struct.pack_into("<4sHHI", data, 64, b"PE", 0x8664, 1, stamp)
            struct.pack_into("<H", data, 84, 240)
            struct.pack_into("<H", data, 88, 0x20b)
            struct.pack_into("<II", data, 88 + 112 + 48, 4096, 28)
            struct.pack_into("<III", data, 88 + 240 + 12, 4096, 512, 512)
            struct.pack_into("<I", data, 516, stamp)
            return data
        first, other = image(1), image(2)
        self.assertEqual(o.loader_image(first), o.loader_image(other))
        other[600] = 1
        self.assertNotEqual(o.loader_image(first), o.loader_image(other))
        other[516] = 3
        with self.assertRaises(ValueError):
            o.loader_image(other)

    def test_implicit_scale_absent(self):
        for profile in o.PROFILE_ARGS.keys() - o.GRIDS.keys():
            commands = o.commands(self.root, dict(profile=profile, editor="editor"))
            for args in commands.values():
                self.assertFalse(any(arg.lower().startswith("-ugevrv5eyescale") for arg in args))

    def test_grid_downscale(self):
        self.check_grid_command(75, ["96x48", "192x96"])

    def test_grid_supersample(self):
        self.check_grid_command(125, ["160x80", "320x160"])

    def check_grid_command(self, scale, expected):
        flag = f"-v5FixtureGrid{scale}"
        profile = f"v5-mono-scale{scale}"
        path = self.root / "preflight.json"
        info = json.loads(path.read_bytes())
        info["profile"] = profile
        path.unlink()
        self.sha = o.save(path, info)
        result = self.capture()
        self.assertEqual(result["allocated"], expected)
        self.assertEqual(result["replacement"], [2, 5])
        self.assertTrue(result["released"])
        self.assertIn(flag, json.loads((self.root / "editor-request.json").read_bytes()))
        request, receipt, run = [self.root / name for name in ("player-request.json", "player-exit.json", "run.json")]
        args, ended, record = (json.loads(p.read_bytes()) for p in (request, receipt, run))
        args[args.index(flag)+1] = "-ugevrV5EyeScale=1"
        request.write_text(json.dumps(args))
        ended["request"] = o.digest(request)
        receipt.write_text(json.dumps(ended))
        record["player"] = o.digest(receipt)
        run.write_text(json.dumps(record))
        with self.assertRaisesRegex(ValueError, "Unexpected player arguments"):
            o.replay(self.root, self.sha)

    def test_grid_oracle(self):
        log, proof = grid_evidence(750)
        for options in ({}, dict(grid=1250), dict(grid=750, resize=True), dict(grid=1000)):
            with self.assertRaises(ValueError):
                o.verify(log, proof, **options)
        for token in ("recommended=128x64", "allocated=192x96", "serial=61", "scaleMilli=750", "aspect=2",
                      "frustum=1", "owner=1", "2 5 192x96", "staleRejected=1", "released=1"):
            with self.assertRaises(ValueError, msg=token):
                o.verify(log.replace(token, "wrong", 1), proof, grid=750)
        for token in ("white=2448,2448", "white=9792,9792", "grid=96x48", "grid=192x96",
                      "retired=60 96x48", "created=2", "retired=63", "CCLSCLSI"):
            with self.assertRaises(ValueError, msg=token):
                o.verify(log, proof.replace(token, "wrong", 1), grid=750)

    def test_resize_command_and_replay(self):
        result = self.bound_recovery("v5-mono-resize", "-v5FixtureResize")
        self.assertEqual((result["pairs"], result["draws"], result["binding"], result["replacement"]),
                         (63, 126, [1, 9], [2, 9]))

    def test_target_loss_command_and_replay(self):
        result = self.bound_recovery("v5-mono-target-loss", "-v5FixtureTargetLoss")
        self.assertEqual((result["pairs"], result["draws"], result["binding"], result["replacement"]),
                         (6, 12, [1, 7], [2, 7]))
        self.assertEqual((result["lostEye"], result["firstReplacedPair"], result["stalePosted"]), ("right", 4, 3))

    def test_session_reset_command_and_replay(self):
        result = self.bound_recovery("v5-mono-session-reset", "-v5FixtureSessionReset")
        self.assertEqual((result["pairs"], result["draws"], result["binding"], result["replacement"]),
                         (6, 12, [1, 7], [2, 7]))
        self.assertTrue(result["oldResetRejected"])
        self.assertNotIn("lostEye", result)

    def test_session_reset_boundaries(self):
        managed, proof = loss_evidence(session=True)
        with self.assertRaises(ValueError):
            o.verify(managed, proof, loss=True)
        with self.assertRaises(ValueError):
            o.verify(*loss_evidence(), session=True)
        with self.assertRaises(ValueError):
            o.verify(managed, proof, resize=True, session=True)
        for old, new in [("pending=3", "pending=2"), ("duplicate=refused", "duplicate=accepted"),
                         ("both=created", "right=lost"), ("oldReset=refused", "oldReset=accepted"),
                         ("pair 2 4", "pair 1 4"), ("2 7 128", "2 8 128"), ("2 7 128", "1 7 128"),
                         ("serial=4", "serial=3"), ("staleRejected=1", "staleRejected=0"),
                         ("released=1", "released=0"), ("restored=1", "restored=0")]:
            with self.subTest(old=old, new=new), self.assertRaises(ValueError):
                o.verify(managed.replace(old, new, 1), proof, session=True)
        for old, new in [("created=1", "created=0"), ("created=2", "created=1"),
                         ("created=2 retired=3", "created=2 retired=2"), ("retired=6", "retired=5"),
                         ("8192 8192", "8191 8192"), ("close CCLSCLSI", "close CCLSI")]:
            with self.subTest(old=old), self.assertRaises(ValueError):
                o.verify(managed, proof.replace(old, new, 1), session=True)

    def bound_recovery(self, profile, flag):
        path = self.root / "preflight.json"
        info = json.loads(path.read_bytes())
        info["profile"] = profile
        path.unlink()
        self.sha = o.save(path, info)
        result = self.capture()
        request, receipt, run = [self.root / name for name in ("player-request.json", "player-exit.json", "run.json")]
        args, ended, record = (json.loads(p.read_bytes()) for p in (request, receipt, run))
        self.assertEqual([a for a in args if a.startswith("-v5Fixture")], [flag])
        args.remove(flag)
        request.write_text(json.dumps(args))
        ended["request"] = o.digest(request)
        receipt.write_text(json.dumps(ended))
        record["player"] = o.digest(receipt)
        run.write_text(json.dumps(record))
        with self.assertRaisesRegex(ValueError, "Unexpected player arguments"):
            o.replay(self.root, self.sha)
        return result

    def test_target_loss_boundaries(self):
        managed, proof = loss_evidence()
        for resize in (False, True):
            with self.assertRaises(ValueError):
                o.verify(managed, proof, resize)
            with self.assertRaises(ValueError):
                o.verify(*evidence(resize), loss=True)
        with self.assertRaises(ValueError):
            o.verify(managed, proof, resize=True, loss=True)
        for old, new in [("right=lost", "right=created"), ("left=created", "left=lost"),
                         ("retired=3", "retired=2"), ("pair 2 4", "pair 1 4"), ("2 7 128", "1 7 128"),
                         ("2 7 128", "2 8 128"), ("serial=4", "serial=3"), ("128x64", "256x128"),
                         ("stalePosted=3", "stalePosted=4"), ("staleRejected=1", "staleRejected=0"),
                         ("restored=1", "restored=0"), ("released=1", "released=0"), ("closed=1", "closed=0")]:
            with self.subTest(old=old, new=new), self.assertRaises(ValueError):
                o.verify(managed.replace(old, new, 1), proof, loss=True)
        for old, new in [("8192 8192", "8192 8191"), ("retired=3", "retired=2"),
                         ("retired=6", "retired=5"), ("128x64", "256x128"),
                         ("pair 4", "cancel 4"), ("close CCLSCLSI", "close CCLSI")]:
            with self.subTest(old=old, new=new), self.assertRaises(ValueError):
                o.verify(managed, proof.replace(old, new, 1), loss=True)

    def test_resize_boundaries(self):
        managed, proof = evidence(True)
        with self.assertRaises(ValueError):
            o.verify(managed, proof)
        with self.assertRaises(ValueError):
            o.verify(*evidence(), resize=True)
        for old, new in [("pair 2 61", "pair 1 61"), ("2 9 256", "1 9 256"), ("2 9 256", "2 10 256"),
                         ("128x64 serial=60", "256x128 serial=60"), ("256x128", "128x64"),
                         ("serial=61", "serial=60"), ("stalePosted=60", "stalePosted=61"),
                         ("staleRejected=1", "staleRejected=0"), ("released=1", "released=0"),
                         ("restored=1", "restored=0"), ("draws=126", "draws=124")]:
            with self.subTest(old=old, new=new), self.assertRaises(ValueError):
                o.verify(managed.replace(old, new, 1), proof, True)
        for old, new in [("32768 32768", "8192 32768"), ("32768 32768", "32768 8192"),
                         ("8192 8192", "32768 32768"), ("790123449", "790123448"),
                         ("close CCLSCLSI", "close CCLSI")]:
            with self.subTest(old=old, new=new), self.assertRaises(ValueError):
                o.verify(managed, proof.replace(old, new, 1), True)

    def test_failed(self):
        self.code = 1
        self.assertEqual(self.capture()["observations"], ["UGEVR_MONO refused=boot"])

    def test_loader(self):
        (self.root / o.LOADER).write_bytes(b"other")
        with patch("subprocess.run") as run, self.assertRaises(ValueError):
            o.observe(self.root, self.sha, self.editor)
        run.assert_not_called()

    def test_shadow(self):
        self.shadow = True
        with self.assertRaises(ValueError):
            self.capture()
        self.assertFalse((self.root / "player-request.json").exists())

    def test_exact_launch(self):
        self.capture()
        work = self.root / "Work"
        for stage, command in (
            ("editor", [str(self.editor), "-batchmode", "-quit", "-projectPath", str(work),
                        "-buildTarget", "Win64", "-executeMethod", "BuildV5Player.Build"]),
            ("player", [str(work / "Player/V5Mono.exe"), "-force-d3d12", "-screen-fullscreen", "0",
                        "-screen-width", "640", "-screen-height", "480", "-ugevrOpenXRV5",
                        str(self.root / "Scripted/openxr_loader.dll")]),
        ):
            request = json.loads((self.root / (stage + "-request.json")).read_bytes())
            self.assertEqual(request, command + ["-logFile", str(self.root / (stage + ".log"))])

    def test_rebound_request_cannot_substitute_runtime(self):
        self.capture()
        # Recompute every enclosing hash. Only the expected command can catch this.
        request = self.root / "player-request.json"
        exit_file = self.root / "player-exit.json"
        run = self.root / "run.json"
        args, receipt, record = (json.loads(p.read_bytes()) for p in (request, exit_file, run))
        for old, new in (("-force-d3d12", "-force-d3d11"),
                         (str(self.root / o.LOADER), str(self.root / "other/openxr_loader.dll")),
                         ("-ugevrOpenXRV5", "-ugevrOpenXR")):
            with self.subTest(old=old):
                request.write_text(json.dumps([new if arg == old else arg for arg in args]))
                receipt["request"] = o.digest(request)
                exit_file.write_text(json.dumps(receipt))
                record["player"] = o.digest(exit_file)
                run.write_text(json.dumps(record))
                with self.assertRaisesRegex(ValueError, "Unexpected player arguments"):
                    o.replay(self.root, self.sha)

    def test_scene_substitution_even_with_new_manifest(self):
        manifest = self.root / "preflight.json"
        info = json.loads(manifest.read_bytes())
        for key in ("Project/Assets/Editor/BuildV5Player.cs", "Project/Assets/V5PlayerProbe.cs"):
            with self.subTest(key=key), patch("subprocess.run") as run:
                path = self.root / key
                original = path.read_bytes()
                path.write_bytes(b"class Other {}")
                info["files"][key] = o.digest(path)
                manifest.write_text(json.dumps(info))
                with self.assertRaisesRegex(ValueError, "Scene drift"):
                    o.observe(self.root, o.digest(manifest), self.editor)
                run.assert_not_called()
                path.write_bytes(original)
                info["files"][key] = o.digest(path)

    def test_replay_requires_same_player_and_exclusive_plugins(self):
        self.capture()
        player = self.root / "Work/Player"
        for name in (o.PLUGIN, o.INJECTOR, "doorstop_config.ini", "V5Mono_Data/Managed/Assembly-CSharp.dll",
                     "UgevrV5Transport.DLL", "other/UNITYVRINJECTOR.dll", "openxr_loader.dll",
                     "BepInEx/plugins/WarpHost.dll", "V5Mono_Data/Plugins/extra.dll"):
            with self.subTest(name=name):
                path = player / name
                path.parent.mkdir(parents=True, exist_ok=True)
                previous = path.read_bytes() if path.exists() else None
                path.write_bytes(b"other")
                with self.assertRaises(ValueError):
                    o.replay(self.root, self.sha)
                if previous is None:
                    path.unlink()
                else:
                    path.write_bytes(previous)
        self.assertEqual(o.replay(self.root, self.sha)["status"], "passed")

    def test_pairs(self):
        managed, native = evidence()
        for old, new in [("8192", "8191"), ("close CCLSI", "close CICLS"), ("123456789", "23"),
                         ("pair 2 ", "pair 1 ")]:
            with self.assertRaises(ValueError):
                o.verify(managed, native.replace(old, new, 1))
        for old, new in [("draws=96", "draws=94"), ("42 1", "43 1"), ("1 48 ", "1 47 "),
                         ("restored=1", "restored=0"), ("Direct3D 12", "Direct3D 11")]:
            with self.assertRaises(ValueError):
                o.verify(managed.replace(old, new, 1), native)


class Package(unittest.TestCase):
    """Exercise the shipping overlay with CPU WARP. Never run the editor or player."""

    def archive_files(self, path):
        with zipfile.ZipFile(path) as archive:
            entries = [e for e in archive.infolist() if not e.is_dir()]
            names = [e.filename.replace("\\", "/") for e in entries]
            self.assertEqual(len(names), len({n.casefold() for n in names}))
            return {n: hashlib.sha256(archive.read(e)).hexdigest() for n, e in zip(names, entries)}

    def test_package_and_private_queue(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp).resolve() / "stage"
            result = subprocess.run(
                ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                 str(o.HERE / "Prepare.ps1"), "-Root", str(root), "-MSAA4xRecovery"],
                capture_output=True, text=True, timeout=240)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            modes = ("no-v5", "missing", "bad-luid", "xr-loss", "graphics-loss", "format-loss", "pass",
                     "reset", "texture", "timeout", "resize", "private", "limit", "invalid",
                     "target-loss", "target-producer", "format-producer", "target-private", "format-private",
                     "session-reset", "session-timeout", "default-4x", "msaa-single", "msaa-mixed",
                     "msaa-srgb", "msaa-unbound", "msaa-deferred", "msaa-pass", "msaa-reset")
            self.assertEqual([s for s in result.stdout.splitlines() if s.startswith("PASS V5 Mono")],
                             ["PASS V5 Mono " + mode for mode in modes])
            sha = o.digest(root / "preflight.json")
            info = o.preflight(root, sha, Path(r"C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe"))
            self.assertEqual(info["profile"], "v5-mono-msaa4x-recovery")
            self.assertEqual(o.commands(root, info)["player"].count("-v5FixtureMSAA4xRecovery"), 1)
            self.assertEqual(o.subset(info, "Project").keys(), {
                "Assets/Editor/BuildV5Player.cs", "Assets/V5PlayerProbe.cs", "Assets/Resolve4x.shader",
                "Packages/manifest.json", "ProjectSettings/ProjectVersion.txt"})
            self.assertEqual(json.loads((root / "Project/Packages/manifest.json").read_bytes()),
                             {"dependencies": {}})
            self.assertEqual((root / "Project/ProjectSettings/ProjectVersion.txt").read_text().strip(),
                             "m_EditorVersion: 2019.4.31f1")

            # The distributable ZIP must match the entire staged tree, including Doorstop.
            overlay = o.subset(info, "Overlay")
            self.assertEqual(self.archive_files(root / "Overlay.zip"), overlay)
            archive = o.HERE.parents[1] / "downloads/BepInEx_win_x64_5.4.23.5.zip"
            self.assertEqual(o.digest(archive), "82f9878551030f54657792c0740d9d51a09500eeae1fba21106b0c441e6732c4")
            original = self.archive_files(archive)
            self.assertEqual({n: overlay[n] for n in original}, original)
            self.assertEqual(overlay.keys() - original.keys(), {
                o.PLUGIN, o.INJECTOR, "BepInEx-LICENSE", "Valve-OpenVR-LICENSE",
                "THIRD_PARTY_NOTICES.md", "v5-mono.md"})
            ini = configparser.ConfigParser()
            ini.read(root / "Overlay/doorstop_config.ini", encoding="utf-8-sig")
            self.assertTrue(ini.getboolean("General", "enabled"))
            target = ini["General"]["target_assembly"].replace("\\", "/")
            self.assertEqual(target, "BepInEx/core/BepInEx.Preloader.dll")
            self.assertIn(target, overlay)
            tests = root / "Tests"
            self.assertEqual(o.digest(tests / "UgevrV5Transport.dll"), overlay[o.PLUGIN])
            loader = o.digest(root / o.LOADER)
            self.assertNotIn(loader, overlay.values())
            self.check_display_recovery(tests)
            self.check_optics(tests)
            exit_dir = tests / "exit"
            exit_dir.mkdir()
            exit_loader = exit_dir / "openxr_loader.dll"
            exit_loader.write_bytes((tests / exit_loader.name).read_bytes())
            result = subprocess.run([str(tests / "ManagedChecks.exe"), str(exit_loader), "exit", "-warpExit"],
                                    cwd=tests, capture_output=True, text=True, timeout=60)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            self.assertEqual((exit_dir / "loader.receipt").read_text().splitlines(), [
                "pair 1 123456789 8192 8192", "request exit", "stopping", "end session", "close CCLSI"])
            self.check_scaled_grid(tests)
            self.check_debug_lifetime(tests)
            self.check_sample_recovery(tests)
            for mode in modes:
                folder = tests / mode
                if mode == "missing":
                    self.assertFalse((folder / "openxr_loader.dll").exists())
                else:
                    self.assertEqual(o.digest(folder / "openxr_loader.dll"), loader)
                proof = folder / "loader.receipt"
                if mode in ("no-v5", "missing"):
                    self.assertFalse(proof.exists())
                elif mode in ("bad-luid", "default-4x", "msaa-single", "msaa-mixed", "msaa-srgb"):
                    self.assertEqual(proof.read_text().splitlines(), ["close CI"])
                elif mode in ("xr-loss", "graphics-loss", "format-loss", "timeout", "invalid", "session-timeout",
                              "msaa-unbound", "msaa-deferred"):
                    self.assertEqual(proof.read_text().splitlines(), ["cancel 123456789", "close CCLSI"])
                elif mode in ("reset", "texture", "target-producer", "format-producer"):
                    self.assertEqual(proof.read_text().splitlines(), [
                        "cancel 123456789", "pair 1 134567900 8192 8192",
                        "close CCLSCLSCLSI" if mode == "reset" else "close CCLSCLSI"])
                elif mode == "resize":
                    self.assertEqual(proof.read_text().splitlines(), evidence(True)[1].splitlines())
                elif mode in ("target-loss", "session-reset", "msaa-reset"):
                    session = mode != "target-loss"
                    managed, expected = loss_evidence(session)
                    self.assertEqual(proof.read_text().splitlines(), expected.splitlines())
                    self.assertTrue(o.verify(managed, proof.read_text(), loss=not session, session=session)["staleRejected"])
                elif mode in ("private", "target-private", "format-private"):
                    self.assertEqual(proof.read_text().splitlines(), ["pair 1 123456789 8192 8192", "close CCLSCLSI"])
                elif mode == "limit":
                    self.assertEqual(proof.read_text().splitlines(), ["close C" + "CLS" * 4 + "I"])
                else:
                    rows = evidence(msaa=mode == "msaa-pass")[1].splitlines()
                    rows.insert(-1, "cancel 656790117")
                    self.assertEqual(proof.read_text().splitlines(), rows)

    def check_display_recovery(self, tests):
        for mode in ("lost-fence", "fullscreen-producer", "fullscreen-private", "fullscreen-render"):
            folder = tests / mode
            folder.mkdir()
            loader = folder / "openxr_loader.dll"
            loader.write_bytes((tests / loader.name).read_bytes())
            env = dict(os.environ)
            if mode == "fullscreen-private":
                env["UGEVR_TEST_PRIVATE"] = "1"
            check = subprocess.run([str(tests / "ManagedChecks.exe"), str(loader), mode],
                                   cwd=tests, capture_output=True, text=True, timeout=60, env=env)
            self.assertEqual(check.returncode, 0, check.stdout + check.stderr)
            expected = (["cancel 123456789", "close CCLSI"] if mode == "fullscreen-render" else
                        ["pair 1 123456789 8192 8192", "close CCLSCLSI"] if mode == "fullscreen-private" else
                        ["cancel 123456789", "pair 1 134567900 8192 8192",
                         "close CCLSCLSCLSI" if mode == "lost-fence" else "close CCLSCLSI"])
            self.assertEqual((folder / "loader.receipt").read_text().splitlines(), expected)

    def check_optics(self, tests):
        for case in ("markers", "upright", "bias", "flip-right", "flip-both", "winding-loss", "winding-throw",
                     "msaa-upright", "msaa-bias", "msaa-flip-right", "msaa-flip-both"):
            folder = tests / case
            folder.mkdir()
            loader = folder / "openxr_loader.dll"
            loader.write_bytes((tests / loader.name).read_bytes())
            mode = case.removeprefix("msaa-")
            upright = mode != "markers"
            flag = "-v5FixtureUpright" if upright else "-v5FixtureOptics"
            command = [str(tests / "ManagedChecks.exe"), str(loader), case.replace("bias", "upright"), flag]
            if mode == "bias":
                command.append("-warpBias")
            check = subprocess.run(command,
                                   cwd=tests, capture_output=True, text=True, timeout=60)
            self.assertEqual(check.returncode, 0, check.stdout + check.stderr)
            if case in ("msaa-upright", "msaa-bias"):
                self.assertIn("PASS WARP upright 48 four-sample pairs, canceled 49 before submission",
                              check.stdout.splitlines())
            elif case.startswith("msaa-flip-"):
                count = 1 if mode == "flip-both" else 3
                self.assertIn(f"WARP four-sample submissions before refusal: {count}", check.stdout.splitlines())
            expected = optics_evidence(upright)[1].splitlines()
            if mode == "bias":
                # All ten markers translate exactly one row, with opposing
                # signs. Dropping the vertical principal point fails here.
                actual = (folder / "loader.receipt").read_text().splitlines()
                self.assertEqual(len(actual), 50)
                self.assertEqual(actual[-2:], ["cancel 656790117", "close CCLSI"])
                for row, original in zip(actual[:48], expected):
                    tokens = original.split()
                    for j in range(6, 16):
                        first, count = tokens[j].split(":")
                        tokens[j] = f"{int(first) + (128 if j < 11 else -128)}:{count}"
                    self.assertEqual(row.split()[:-1], tokens[:-1])
                    self.assertRegex(row.split()[-1], r"^reverseDiff=[1-9]\d*,[1-9]\d*$")
                continue
            if mode in ("winding-loss", "winding-throw"):
                expected = ["cancel 123456789", "close CCLSI"]
            elif mode == "flip-both":
                self.assertIn("PASS WARP both inverted eyes refused on pair 1 and drained", check.stdout.splitlines())
                expected = ["refused upright pair=1 matched=8128,8128 reverseDiff=0,0", "close CCLSI"]
            elif mode == "flip-right":
                self.assertIn("PASS WARP inverted right eye refused on pair 3 and drained", check.stdout.splitlines())
                left, right = map(int, expected[2].split("reverseDiff=")[1].split(","))
                # Only the right view should agree with the reversed reference.
                expected = expected[:2] + [
                    f"refused upright pair=3 matched=8192,{8192-right} reverseDiff={left},0", "close CCLSI"]
            else:
                expected.insert(-1, "cancel 656790117")  # managed harness alone cancels frame 49
            self.assertEqual((folder / "loader.receipt").read_text().splitlines(), expected)

    def check_scaled_grid(self, tests):
        # The omitted option and an explicit 1 must produce identical pixels
        # through the same resize, callback replay and two-session retirement.
        unit = tests / "scale-unit"
        unit.mkdir()
        dll = unit / "openxr_loader.dll"
        dll.write_bytes((tests / dll.name).read_bytes())
        subprocess.run([str(tests / "ManagedChecks.exe"), str(dll), "scale-unit", "-v5FixtureResize"],
                       cwd=tests, timeout=60, check=True)
        self.assertEqual((unit / "loader.receipt").read_bytes(), (tests / "resize/loader.receipt").read_bytes())

        for mode, flag, initial in (("scale75", "-v5FixtureGrid75", 96),
                                    ("scale-odd", "-warpOddGrid", 97),
                                    ("scale125", "-v5FixtureGrid125", 160),
                                    ("msaa-scale125", "-v5FixtureGrid125", 160),
                                    ("scale-limit", "-v5FixtureGrid125", 0),
                                    ("scale-round", "-warpGridRound", 0),
                                    ("scale-zero", "-warpGridZero", 0),
                                    ("scale-huge", "-warpGridHuge", 0)):
            folder = tests / mode
            folder.mkdir()
            loader = folder / "openxr_loader.dll"
            loader.write_bytes((tests / "openxr_loader.dll").read_bytes())
            command = [str(tests / "ManagedChecks.exe"), str(loader), mode, flag]
            if mode == "scale-limit":
                command.append("-warpTightLimit")
            check = subprocess.run(command, cwd=tests, capture_output=True, text=True, timeout=60)
            self.assertEqual(check.returncode, 0, mode + check.stdout + check.stderr)
            proof = (folder / "loader.receipt").read_text()
            if mode == "scale-odd":
                self.assertEqual(proof.splitlines(), list(odd_grid_rows()))
            elif initial:
                milli = 750 if initial == 96 else 1250
                managed, expected = grid_evidence(milli)
                self.assertEqual(proof.splitlines(), expected.splitlines())
                self.assertTrue(o.verify(managed, proof, grid=milli)["grid"])
            else:
                self.assertEqual(proof.splitlines(), ["close CI"])

    def check_sample_recovery(self, tests):
        folder = tests / "msaa-recovery"
        folder.mkdir()
        loader = folder / "openxr_loader.dll"
        loader.write_bytes((tests / "openxr_loader.dll").read_bytes())
        check = subprocess.run([str(tests / "ManagedChecks.exe"), str(loader),
                                "msaa-recovery", "-v5FixtureMSAA4xRecovery"],
                               cwd=tests, capture_output=True, text=True, timeout=60,
                               env=dict(os.environ, UGEVR_TEST_PRIVATE="1", UGEVR_TEST_MSAA_CHART="1"))
        self.assertEqual(check.returncode, 0, check.stdout + check.stderr)
        managed, expected = recovery_evidence()
        proof = (folder / "loader.receipt").read_text()
        self.assertEqual(proof.splitlines(), expected.splitlines())
        self.assertEqual(o.verify(managed, proof, recovery=True)["resolvedPerEye"], [256, 1024, 1024])

    def check_debug_lifetime(self, tests):
        # Extra WARP-only stress case. Keep it out of the player profiles.
        folder = tests / "msaa-lifetime"
        folder.mkdir()
        loader = folder / "openxr_loader.dll"
        loader.write_bytes((tests / "openxr_loader.dll").read_bytes())
        check = subprocess.run([str(tests / "ManagedChecks.exe"), str(loader),
                                "msaa-lifetime", "-v5FixtureResize"],
                               cwd=tests, capture_output=True, text=True, timeout=60)
        self.assertEqual(check.returncode, 0, check.stdout + check.stderr)
        self.assertIn("PASS WARP debug retirement", check.stdout.splitlines())
        rows = []
        for frame in range(1, 182):
            time = 123456789 + (frame - 1) * 11111111
            if frame == 121:
                rows.append(f"cancel {time}")
                continue
            pixels = 8192 if frame <= 60 else 32768
            pair = frame if frame < 121 else frame - 1
            rows.append(f"pair {pair} {time} {pixels} {pixels}")
        rows.append("close CCLSCLSCLSI")
        self.assertEqual((folder / "loader.receipt").read_text().splitlines(), rows)


if __name__ == "__main__":
    unittest.main(defaultTest="Checks")
