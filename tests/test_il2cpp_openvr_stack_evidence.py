import copy
import struct
import json
from pathlib import Path
from unittest.mock import patch
import unittest

from diagnostics import il2cpp_openvr_stack_evidence as evidence


NONCE = "15" * 16
ROWS = [f"host unity=2019.4.31f1 backend=IL2CPP pipeline=Built-in api=D3D11 runtime=OpenVR nonce={NONCE}"]
native_frame = frame = ticket = drain_revision = 0
for generation, warmup, elapsed, end_code in ((1, 48, 1900, 4), (2, 16, 410, 3)):
    native_frame += warmup
    ROWS.append(f"warmup generation={generation} pairs={warmup} nativeFrame={native_frame} elapsedMs={elapsed} "
                "focus=34 renderer=34 consecutive=8")
    revision = drain_revision + 1
    for code in range(1,end_code+1):
        frame += 1
        native_frame += 1
        revision += 1
        key=f"generation={generation} frame={frame} nativeFrame={native_frame}"
        pose = "wait" if code == 1 else "handoff"
        present = generation * 100 + 3 * code
        ROWS.append(f"pair {key} revision={revision} code={code} pose={pose} submitPresent={present-1} left=0 right=0")
        ROWS.extend([
            f"presentation {key} phase=submit elapsedMs=0 timing=1 pid=34 focus=34 renderer=34 canRender=1 "
            f"index={present-1} presents=1 grid=0 fade=0 gate=index",
            f"presentation {key} phase=yield elapsedMs=66 timing=1 pid=34 focus=34 renderer=34 canRender=1 "
            f"index={present-1} presents=1 grid=0 fade=0 gate=index",
            f"presentation {key} phase=ack elapsedMs=15 timing=1 pid=34 focus=34 renderer=34 canRender=1 "
            f"index={present} presents=1 grid=0 fade=0 gate=ready",
        ])
        if code <= 2:
            ROWS.append(f"continue generation={generation} frame={frame} code={code} reason=decoy")
            continue
        ticket += 1
        source = int((.1 + .14 * (code - 1))*255+.5)
        stale = code < end_code
        mirror = 25 if stale else source
        ROWS.append(f"observation {key} ticket={ticket} before={present} after={present} "
                    f"gpuComplete=1 sourceGreen={source},{source} mirrorGreen={mirror},{mirror} result={-33 if stale else 0}")
        if stale:
            ROWS.append(f"continue generation={generation} frame={frame} code={code} reason=mirror-refused")
        else:
            ROWS.append(f"mirror {key} revision={revision} ticket={ticket} present={present}")
    drain_revision = revision + 1
    ROWS.append(f"drain {key} revision={drain_revision}")
ROWS.append("closed restored=yes")


def trace(rows=ROWS):
    return "\n".join(evidence.PREFIX + row for row in rows)


def bitmap(code, side, size, center, generation=1):
    green = int(255 * (.1 + .14 * ((code - 1) % 6)) + .5)
    high = int(255 * (.78 if code <= 6 else .96) + .5)
    low = int(255 * (.04 if generation == 1 else .12) + .5)
    bgra = bytes((low,green,high,255) if side == "L" else (high,green,low,255))
    rgb = bytearray(bgra * (size * size))
    for y in range(size * 44 // 100, size * 56 // 100):
        for x in range(size * (center - 7) // 100, size * (center + 7) // 100):
            start = 4 * (y * size + x)
            rgb[start:start + 4] = b"\xff" * 4
    return (struct.pack("<2sIII", b"BM", 54 + len(rgb), 0, 54) +
            struct.pack("<IiiHHI", 40, size, -size, 1, 32, 0) + bytes(20) + rgb)


def sample(code, side, width, center=None, generation=1):
    return evidence.sample_bmp(bitmap(code, side, width, (53 if side == "L" else 47) if center is None else center, generation))


def fixture():
    expected = evidence.records(trace(), NONCE)
    captures = [dict(row, eyes={side: {"submitted": sample(row["code"], side, 100, generation=row["generation"]),
                                       "mirror": sample(row["code"], side, 200, generation=row["generation"])}
                               for side in ("L", "R")})
                for row in expected]
    return expected, captures


class Il2CppOpenVrEvidence(unittest.TestCase):
    def test_exact_two_generation_trace(self):
        expected, captures = fixture()
        self.assertEqual(evidence.pixels(captures, expected)["pairs"], 2)
        self.assertEqual([row["frame"] for row in expected], [4, 7])

    def mutated(self, prefix, old, new):
        rows = ROWS.copy()
        index = next(i for i,row in enumerate(rows) if row.startswith(prefix))
        self.assertIn(old,rows[index])
        rows[index] = rows[index].replace(old,new)
        return rows

    def test_missing_stale_reordered_and_scripted_trace(self):
        for rows in (ROWS[:-1], ROWS[:5]+ROWS[6:], ROWS[:2]+[ROWS[1]]+ROWS[3:],
                     self.mutated("host ", "OpenVR", "OpenXR"),
                     self.mutated("host ", "IL2CPP", "Mono"),
                     self.mutated("pair generation=1 frame=2 ", "revision=3", "revision=2"),
                     self.mutated("pair generation=1 frame=4 ", "code=4", "code=3")):
            with self.subTest(rows=rows), self.assertRaises(ValueError):
                evidence.records(trace(rows), NONCE)

    def test_requires_original_handoff_and_per_submit_timing(self):
        mutations = (
            ("warmup generation=1 ", "elapsedMs=1900", "elapsedMs=31"),
            ("warmup generation=1 ", "renderer=34", "renderer=87"),
            ("warmup generation=1 ", "consecutive=8", "consecutive=3"),
            ("presentation generation=1 frame=3 nativeFrame=51 phase=yield ", "elapsedMs=66", "elapsedMs=21"),
            ("presentation generation=1 frame=3 nativeFrame=51 phase=yield ", "elapsedMs=66", "elapsedMs=65"),
            ("pair generation=1 frame=2 ", "pose=handoff", "pose=wait"),
            ("pair generation=1 frame=4 ", "submitPresent=111", "submitPresent=100"),
            ("presentation generation=1 frame=3 nativeFrame=51 phase=ack ", "index=109", "index=108"),
            ("presentation generation=1 frame=3 nativeFrame=51 phase=ack ", "presents=1", "presents=0"),
            ("presentation generation=1 frame=3 nativeFrame=51 phase=ack ", "focus=34", "focus=0"),
            ("presentation generation=1 frame=3 nativeFrame=51 phase=ack ", "grid=0", "grid=0.1"),
            ("continue generation=1 frame=3 ", "reason=mirror-refused", "reason=decoy"),
        )
        for prefix,old,new in mutations:
            with self.subTest(old=old,new=new), self.assertRaises(ValueError):
                evidence.records(trace(self.mutated(prefix,old,new)), NONCE, player_pid=34)
        with self.assertRaises(ValueError):
            evidence.records(trace(), NONCE, player_pid=87)

    def test_distinct_presentation_refusals_then_fresh_candidate(self):
        phase = "presentation generation=1 frame=3 nativeFrame=51 phase=ack "
        phase_pos = next(i for i, row in enumerate(ROWS) if row.startswith(phase))
        for reason, field in (
            ("focus", "timing=1 pid=34 focus=0 renderer=34 canRender=1 index=109 presents=1 grid=0 fade=0"),
            ("fade", "timing=1 pid=34 focus=34 renderer=34 canRender=1 index=109 presents=1 grid=0 fade=0.1"),
            ("timing", "timing=0 pid=34 focus=34 renderer=34 canRender=1 index=0 presents=0 grid=0 fade=0"),
            ("index", "timing=1 pid=34 focus=34 renderer=34 canRender=1 index=108 presents=1 grid=0 fade=0"),
            ("count", "timing=1 pid=34 focus=34 renderer=34 canRender=1 index=109 presents=0 grid=0 fade=0"),
        ):
            with self.subTest(reason=reason):
                before = ROWS[:phase_pos]
                after = [row.replace("ticket=2", "ticket=1").replace("ticket=3", "ticket=2")
                         for row in ROWS[phase_pos + 3:]]
                continued = f"continue generation=1 frame=3 code=3 reason={reason}"
                ack = f"{phase}elapsedMs=125 {field} gate={reason}"
                result = evidence.records(trace(before + [ack, continued] + after), NONCE)
                self.assertEqual([row["frame"] for row in result], [4, 7])
                with self.assertRaises(ValueError):
                    evidence.records(trace(before + [ack.replace("elapsedMs=125", "elapsedMs=124"), continued] + after), NONCE)

    def test_rejects_stale_or_mixed_presentation_and_wrong_receipt(self):
        prefix = "observation generation=1 frame=4 "
        mutations = (
            (prefix,"before=112","before=109"), (prefix,"after=112","after=113"),
            (prefix,"gpuComplete=1","gpuComplete=0"), (prefix,"mirrorGreen=133,133","mirrorGreen=25,133"),
            ("mirror generation=1 frame=4 ","ticket=2","ticket=1"),
        )
        for row,old,new in mutations:
            with self.subTest(old=old,new=new), self.assertRaises(ValueError):
                evidence.records(trace(self.mutated(row,old,new)), NONCE, player_pid=34)
        expected,captures=fixture()
        expected[0]["sourceGreenL"] = 132
        captures[0]["sourceGreenL"] = 132
        with self.assertRaises(ValueError):
            evidence.pixels(captures, expected)

    def test_stale_swapped_intervening_flat_and_wrong_generation_mirrors(self):
        expected, captures = fixture()
        variants=((3,"L",53,1),(5,"L",53,1),(4,"R",53,1),(4,"L",47,1),(4,"L",53,2),(10,"L",53,1))
        for code,side,center,generation in variants:
            with self.subTest(code=code,side=side,center=center,generation=generation), self.assertRaises(ValueError):
                changed = copy.deepcopy(captures)
                changed[0]["eyes"]["L"]["mirror"] = sample(code, side, 200, center, generation)
                evidence.pixels(changed, expected)

    def test_malformed_and_absent_marker(self):
        valid = bitmap(3, "L", 100, 53)
        for raw in (valid[:-4], valid[:22] + struct.pack("<i", 100) + valid[26:],
                    valid[:54] + valid[54:58] * 10000):
            with self.subTest(length=len(raw)), self.assertRaises(ValueError):
                evidence.sample_bmp(raw)

    def test_exact_server_route(self):
        runtime = dict(provider="unityvrtest", serial=evidence.SERIAL, appKey=evidence.APP_KEY,
                       preLaunchInventory=True, runtimeStopped=True, scopeBefore=[], scopeAfter=[],
                       originalSteamUntouched=True, serverPid=12, compositorPid=23)
        exe = r"X:\project\Player\Il2CppOpenVr.exe"
        prefix = " [Info] - Active HMD set to unityvrtest." + evidence.SERIAL
        client = f" [Info] - AppInfoManager.ProcessConnected BEGIN 34 {exe} 1 {evidence.APP_KEY}"
        suffix = " [Info] - [vrserver] Graceful exit"
        def log(record):
            return ("\n".join((prefix, record, suffix)) + "\n").encode()
        evidence.verify_inventory(runtime, 34, exe, log(client))
        for wrong in (client.replace(" 34 ", " 35 "), client.replace(evidence.APP_KEY, "system.generated.stack.exe"),
                      client.replace(exe, r"X:\other\Il2CppOpenVr.exe"), client + "\n" + client):
            with self.subTest(wrong=wrong), self.assertRaises(ValueError):
                evidence.verify_inventory(runtime, 34, exe, log(wrong))


    def test_runtime_custody_uses_original_powershell_digest(self):
        def at(value):
            return f"2026-12-21T00:00:{value:02}+00:00"

        runtime_path = Path(r"X:\private\SteamVR")
        scope = Path(r"X:\audit\openvr-00000000000000000000000000000000")
        runtime = dict(serverPid=12, compositorPid=23, runtime=str(runtime_path),
                       config=str(scope / "config"), serverLog=str(scope / "logs" / "vrserver.txt"),
                       driver=r"X:\driver\bin\win64\driver_unityvrtest.dll", playerCreationUtc=at(9))
        prefix = (" [Info] - Active HMD set to unityvrtest." + evidence.SERIAL + "\n").encode()
        digest = evidence.sha(prefix).upper()
        image_digest = "a" * 64
        processes = {role: dict(pid=pid, image=str(runtime_path / "bin" / "win64" / f"vr{role}.exe"),
                                sha256=image_digest, inPrivateRuntimeJob=True, creationUtc=at(n))
                     for role, pid, n in (("monitor", 10, 1), ("server", 12, 2), ("compositor", 23, 3))}
        before = dict(observedUtc=at(4), processes=processes, runtimeCwd=str(runtime_path),
                      runtimeArgv=[processes["monitor"]["image"]], runtimeRootSeconds=150, runtimeDrainSeconds=25,
                      inventory=dict(logSha256=digest, logBytes=len(prefix), serial=evidence.SERIAL,
                                     loadedDrivers=["unityvrtest"], serverPid=12, runtime=runtime["runtime"],
                                     config=runtime["config"], log=runtime["serverLog"], driverPath=runtime["driver"],
                                     gracefulExit=False))
        terminal = dict(schema="ugevr.job_phase_receipt.v1", cwd=str(runtime_path), argv=before["runtimeArgv"],
                        root_pid=10, root_image=before["runtimeArgv"][0], root_in_private_job=True,
                        clean_pass=True, drained_cleanly=True, job_final=dict(active=0, total=3, terminated=0, pids=[]),
                        exit_code=0, timed_out=False, terminated_on_timeout=False, terminated_stragglers=False,
                        timeout_seconds=150.0, drain_grace_seconds=25.0, started_at=at(0), finished_at=at(20), root_created_utc=at(1))
        after = dict(samples=[dict(observedUtc=at(n), owned=[], runtimeOrServices=[]) for n in (21, 22)])
        settings = dict(steamvr=dict(forcedDriver="unityvrtest", enableHomeApp=False, activateMultipleDrivers=False),
                        driver_unityvrtest=dict(enable=True, simulateHands=False, cantedEyes=False,
                                                testTrackingLoss=False, testTrackingPause=False))
        player = dict(started_at=at(8), finished_at=at(15))
        encode = lambda value: json.dumps(value).encode()
        loaded = {"runtime-before.json": encode(before), "runtime-job.json": encode(terminal),
                  "runtime-after.json": encode(after), "bootstrap-settings.json": encode(settings),
                  "pose.txt": b"0 1.7 0 0 0 0\n", "server-prefix.log": prefix}
        with patch.object(evidence, "digest_file", return_value=image_digest):
            evidence.runtime_custody(loaded, runtime, player, 34, prefix + b"additional original rows\n")
            for value in ("B" * 64, digest[:-1], digest[:-1] + "\u212a", 64):
                changed = copy.deepcopy(before)
                changed["inventory"]["logSha256"] = value
                loaded["runtime-before.json"] = encode(changed)
                with self.subTest(digest=value), self.assertRaises(ValueError):
                    evidence.runtime_custody(loaded, runtime, player, 34, prefix)
            loaded["runtime-before.json"] = encode(before)
            with self.assertRaises(ValueError):
                evidence.runtime_custody(loaded, runtime, player, 34, b"another stream\n" + prefix)

    def test_identical_authentic_source_and_mirror_are_allowed(self):
        expected, captures = fixture()
        for capture in captures:
            for pair in capture["eyes"].values():
                pair["mirror"] = copy.deepcopy(pair["submitted"])
        self.assertEqual(evidence.pixels(captures, expected)["pairs"], 2)


    def test_original_player_identity_and_three_loaded_images(self):
        exe, *other = evidence.PLAYER_FILES
        player = Path(r"X:\project\Player") / exe
        runtime_root = Path(r"X:\runtime")
        phase = dict(root_pid=17, root_created_utc="2026-12-21T00:00:01+00:00")
        fingerprints = {name: f"{i:064x}" for i, name in enumerate([exe, *other], 1)}
        client = "a" * 64
        runtime = dict(runtime=str(runtime_root), playerPid=17, playerCreationUtc=phase["root_created_utc"],
                       playerSha256=fingerprints[exe], loadedOpenVrSha256=fingerprints[other[-1]],
                       loadedBridgeSha256=fingerprints[other[-2]], loadedVrClientSha256=client)
        observations = {
            "openvr_api.dll": dict(path=str(player.parent / other[-1]), sha256=fingerprints[other[-1]]),
            "unityvrrenderbridge.dll": dict(path=str(player.parent / other[-2]), sha256=fingerprints[other[-2]]),
            "vrclient_x64.dll": dict(path=str(runtime_root / "bin" / "vrclient_x64.dll"), sha256=client),
        }
        package = dict(player=fingerprints)
        with patch.object(evidence, "digest_file", return_value=client):
            evidence.player_binding(runtime, phase, observations, package, player, runtime_client_sha256=client)
            for change in (dict(phase, root_created_utc="2026-12-21T00:00:00+00:00"), dict(phase, root_pid=18)):
                with self.assertRaises(ValueError):
                    evidence.player_binding(runtime, change, observations, package, player, runtime_client_sha256=client)
            for name in observations:
                wrong = copy.deepcopy(observations)
                wrong[name]["path"] = r"C:\different\same-name.dll"
                with self.assertRaises(ValueError):
                    evidence.player_binding(runtime, phase, wrong, package, player, runtime_client_sha256=client)
            with self.assertRaises(ValueError):
                evidence.player_binding(runtime, phase, observations, package, player, runtime_client_sha256="b" * 64)


if __name__ == "__main__":
    unittest.main()
