# Controlled Lua pose validation on Unity Mono

This fixture checks the approved [Lua settings example](../../sdk/lua/Settings.md)
through the production UnityVRRenderBridge.dll. Host.dll compiles the shipping
OpenVrPoseHost and the independent [synthetic owner](../../tests/LuaBridge/Host/FrameOwner.cs).
LuaConsumer.dll compiles the trusted adapter separately against that host and
UGEVR.Pose.dll. Lua receives tracking poses only through its public v1 client.
The player and offline driver share LuaScenario.cs.

The fixture explicitly approves only the two reviewed LF and CRLF byte sequences
of adjusted-height.lua. Each approval is a SHA-256 of the exact component bytes.
No package selection, source normalization, automatic discovery or installation
takes place. A fresh private profile directory lives beside each test executable.

## Offline preflight

Use Windows x64, VS 2019 C++ build tools, the Windows SDK, .NET Framework 4,
.NET 10 SDK with net35 reference packages, Python 3.10+, and the installed
Unity 2019.4.31f1 editor with Windows standalone Mono support. Pre-cache
[the pinned archive](../../sdk/lua/Offline.md) in build/LuaPose for disconnected
builds. Use a clean local checkout with short paths and no concurrent build.

From the repository root run

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File diagnostics/UnityLuaPose/Test.ps1
```

This compiles against Unity references without launching Unity. It runs the
scenario on the x64 desktop CLR with a 20-second timeout, verifies the observed
events, and rejects altered replay inputs. Expect
`PASS offline callback, persistence, retirement, cleanup and replay controls`.
Offline success alone establishes no Unity result.

## Exclusive validator only

Require independent READY on the exact SHA, coordinator authorization within
existing limits and a positive exclusive [queue claim](../../tools/validation_queue/USAGE.md)
for that same SHA. Use a clean validation worktree at that commit. Confirm
a fresh build environment, no conflicting editor, player, game or VR processes,
and the prerequisites above. Budget about 90 seconds total. Never start a
game, VR service, headset or graphics workload. The private openvr_api.dll is
a native import only. No OpenVR initialization or physical input is requested.

Set `$sha` from the approved queue request. Run once from the repository root

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File diagnostics/UnityLuaPose/Test.ps1 -RunPlayer -ReviewedCommit $sha
```

This repeats preflight, builds one disposable Windows x64 Mono player, then
runs it once. Both Unity commands require batch mode and no graphics. Editor
and player timeouts are 240 and 60 seconds. The probe requires the Null graphics
device. Stop on any refusal, timeout, nonzero exit or differing dependency.
Retain failure logs and record the outcome before any retry decision.

## Acceptance and evidence

Keep the printed evidence/lua-* directory including stdout.txt, stderr.txt,
inputs.json, editor.log, player.log, hashes.json, run.json and result.json.
From the reviewed checkout replay with

```powershell
python -B diagnostics/UnityLuaPose/verify.py $evidenceFolder $sha
```

Require both exits zero, Unity 2019.4.31f1 Mono x64 Null, matching staged
dependencies and loaded native module hashes, rejected changed bytes and
the exact sequence below in both CLR and player logs.

| Generation/frame | Observation |
| --- | --- |
| 7/42 | Default height 1.5 m |
| 7/43 | Saved inversion, 150 percent gain and 250 mm offset yield -2 m. Check canonical YAML name and digest. |
| 7/44 | Reload returns Ok, retired save returns Stopped, output -2.75 m |
| 7/45 | Other profile retains default 2 m |
| 7/46 | Original profile restores -1.25 m |
| 8/1 | Generation refusal returns host -9, client -6 and attributed CallbackFailed. Saving is refused. |
| 8/2 | Stale cleanup leaves replacement active at -2 m |

Require host close, successful final release, Stopped on re-registration and
removal of the private settings file and directory. The runner removes its
disposable project. Record the exact request result and evidence through the
queue, then submit evidence for independent review. Timings describe synthetic
callbacks only. This covers neither injection nor live tracking or game performance.

## Controlled result at aa8c732

One claimed Windows x64 Unity 2019.4.31f1 Mono Null observation passed.
The editor and player exited zero in 24.06 s and 4.95 s respectively.
The full command, including the repeated offline build, took 48.97 s.

The desktop CLR and player receipts matched the required pose sequence,
saved settings digest, profile isolation, retired save and generation
refusals, replacement continuity and final release. The newly compiled
Lua adapter was pinned by the observation. Both runtime module receipts
matched those run-specific inputs. The private settings and disposable
project were removed. Independent replay passed and no owned process
remained.

Evidence is retained in
`evidence/lua-021c36ca08a64cde819ca6c8c64be99c`.

| Artifact | SHA-256 |
| --- | --- |
| player.log | `d743474cb31787685183d9154023b14f127926f0bbfaf62c57c9a93978b25629` |
| result.json | `18be1e87b708bb6091d5a63ad90b352a25296b93bce57c7e02610afa7e366e9e` |
| hashes.json | `db44a8ae4e43b837a832da164c6682ff990d82f7738760441e61519fc48290d2` |
