# Cooperative IL2CPP startup camera (#41)

This fixture builds its own non-VR Windows x64 player. Including the startup
component and DLL in that project opts the player in. The adapter lives under
`adapters/Il2Cpp` outside the Mono plugin's compilation tree. It has no loader
for existing games, late attachment, controller integration, rendering, XR,
camera writes or module unload. Installed-player inspection stays unchanged.

## Offline desktop checks

Run from the repository root in PowerShell with 64-bit Python 3.11+, Windows
PowerShell, .NET Framework 4.x, VS C++ x64 tools with vswhere and a Windows
10 SDK. The default editor is Unity Hub's 2019.4.31f1 installation under
Program Files. Supply `--editor` with the full Unity.exe path for another
installation of the same revision, 2019.4.31f1_bd5abf232a62.

```powershell
python -B diagnostics/UnityIl2Cpp/probe.py
python -B diagnostics/UnityIl2Cpp/test_probe.py
```

The default action writes a fresh temporary project, compiles the MSVC DLL
and checks both player and editor source against the installed assemblies.
The separate CLR executable substitutes Offline.cs for the engine, runs the
actual startup, scenario, callback and disable methods, and calls the real
DLL. It exercises reused IDs, both destruction timings, duplicate ownership,
invalid samples, missing library, wrong version/thread/size and terminal drain.
The second command tests build and run guards with inert files and mocked
process creation. Neither command starts Unity. All simulated output is marked
and rejected by the player verifier. No AOT or engine execution follows from
these checks.

## Worker 1 controlled run

Use a licensed editor with matching Windows Build Support (IL2CPP), including
`Data/PlaybackEngines/windowsstandalonesupport/Variations/win64_nondevelopment_il2cpp/UnityPlayer.dll`
and `Data/il2cpp/build/deploy/net471/il2cpp.exe`. The compiler alone is
insufficient. VS 2019 C++ tools and a Windows 10 SDK are the desktop baseline.
Use a short, new, writable local project path with space for the IL2CPP cache.
Run these separate stages only when editor and player runs are authorized.

```powershell
$root = Join-Path $env:TEMP ("ic-" + [guid]::NewGuid().ToString("N").Substring(0,8))
python -B diagnostics/UnityIl2Cpp/probe.py build --root $root
if ($LASTEXITCODE) { throw "Check build output in $root" }
python -B diagnostics/UnityIl2Cpp/probe.py run --root $root
```

Build repeats offline checks, then launches batch Unity with a 30-minute
limit. It creates two scenes, selects StandaloneWindows64 IL2CPP, Low managed
stripping and engine stripping, and imports the DLL for the player only.
The runtime initialization attribute, Preserve, link.xml and concrete calls
root the owner, snapshot and P/Invoke path. Offline.cs never enters Assets.
Use a fresh root for each build. No dependency download or module installation
step is provided.

Run accepts only a trusted local build directory. Hashes detect drift and
do not authenticate arbitrary executables. Each run uses a new log directory,
batch mode, no graphics and a 60-second timeout. Retain the following together.

* inputs.json records SHA-256 for the source assets, native DLL, bridge source,
  runner, editor, references and compilers, plus SDK and toolset versions.
* module.json inventories the player variation and IL2CPP backend. build.json
  binds those manifests to the editor log, command, generated project settings,
  scenes, imported assets, packages, cached C++ if retained and the full player
  tree including GameAssembly.dll and global-metadata.dat. Unity may discard
  intermediate C++ files. Preserve the project for any further investigation.
* Each run directory contains player.log and run.json with the build manifest
  digest and process outcome. On early failures inspect the first refusal or
  compiler error and retain partial logs. A timeout or missing cleanup is
  inconclusive for teardown.

## Offline replay

Run `python -B diagnostics/UnityIl2Cpp/replay.py <absolute-run-directory>` with
the original project and player retained in place. This checks the pre-launch
manifest fingerprint, toolchain records, player inventory, exit and logs, then
reconstructs all eight observed camera identities, positions along X, generations
and destruction flags. The in-player checks also compare Y, Z and rotation.
Both valid destruction timings must match the complete preceding or next state.
Use the [pinned editor preflight](../../docs/windows-aot-toolchain.md) before
building with the private editor via `--editor`.

### Optional callback and teardown evidence

For the original, stationary fixture project, run
`python -B diagnostics/UnityIl2Cpp/replay.py <absolute-run-directory> --adapter`.
This includes the normal replay. It additionally checks the recorded
stripping settings, UnityLinker invocation and preservation of StartupCamera
and Snapshot in the hash-bound link.xml. Keep the original project path,
settings, assets and player backup. The reader expects the Unity 2019
single-file Assembly-CSharp.cpp layout.

The `adapter` section separates generated call markers from observed
events. The reader follows the fixture's emitted symbols for startup,
capture, publication, readback and drain. It checks that OnDisable clears
the running flag and both references before requesting drain, and that the
scenario calls Disable twice and compares the native read result with
Drained. Replay requires all eight samples between the first callback
marker and the single successful cleanup, followed by final verification.

For the retained 2019 build, replay also pairs the eight generated
CameraScenario.Read call sites before disable with the ordered sample
sequences. It checks that the reader guards the returned snapshot and
compares its sequence with the incremented counter before logging. Keep
the Unity stack lines and generated CoreModule fragments with the run.
The first callback marker has a StartupCamera.LateUpdate stack. Each
sample has its own CameraScenario.Read and Update stack. This identifies
the consumer of each snapshot. Only the first LateUpdate logged a stack.

On the retained run below, `adapter.generated_pre_render` reports
`callback_dispatch_marker` while `adapter.runtime.pre_render_delivery`
remains `unknown`. The graphics-free run cannot demonstrate invocation
of Camera.onPreRender. A separate rendering-enabled cooperative test
would need to subscribe for an explicit camera, record matching camera
and frame IDs inside the callback, unsubscribe and verify silence on
later renders. This reader neither prepares nor starts that test.

Missing, changed or ambiguous evidence fails this optional check. It cannot
establish why a definition is absent. Source markers alone cannot prove
execution or control flow. The managed backup is identified by hash and
never loaded. Use trusted retained fixture inputs only. This comparison
does not inspect a game, generate wrappers or authorize launch.

## Reading the result

The persistent BeforeSceneLoad owner samples Camera.main in LateUpdate on
the startup thread. Unity null semantics distinguish a destroyed retained
wrapper from a missing selection. Reference, active scene and camera scene
changes invalidate continuity. Generation advances on acquisition. Sequence
advances even for an absent camera, which has zero identity and pose.
StartupCamera.Read returns availability of a sample. Check camera != 0 for
a usable world-space position and quaternion. Read and Disable are main-thread
operations. The native V1 entry copies a 48-byte sequential value under a lock.
Disable stops publication, drops the reference, drains synchronous calls,
clears the snapshot and retires the owner for this process.

Only the scenario changes the cameras. Its next Update reads back the native
copy against known parented world coordinates, motion, live replacement,
destruction, an empty interval, reacquisition and single-scene replacement.
UGEVR_SAMPLE records sequence, generation, instance ID, scene handle, destroyed
flag and world X. Three subsequent Updates check the terminal native state.
A pass requires eight ordered samples, both invalidations, startup and
world-pose capability events, successful drain, scenario completion, and exit
zero. Refusals separate platform/backend, missing wrapper, AOT execution
exception, native library/export, ABI, ownership, thread and sample errors.
A failure before startup can leave all runtime capabilities unobserved.
Only a successful controlled player run establishes evidence for that exact
build. It says nothing about other versions or stripped third-party players.

## Controlled AOT evidence

On 18 December 2026 the [private toolchain](../../docs/windows-aot-toolchain.md)
built the c5cb74e fixture once. Windows x64 run `u41c5cb74e/run-eoonr60p`
exited zero. Eight native snapshots reported X positions 11, 12, 23, absent,
absent, 12, 12 and 37. The two destruction flags appeared on samples 4 and 8.
The owner drained with cleanup Ok. Independent replay matched the retained
inventory and these SHA-256 fingerprints.

- build.json `9c59e39e58c2dde1f494eb473d5e146c1cb93eaf0035885106b67c1b92d374a1`
- GameAssembly.dll `f5963000600d561713737d8ff45f6e841c2d514fc7e17ba44b3b21614da9a598`

The optional callback replay also passed on that same retained run.
The managed backup Assembly-CSharp.dll had SHA-256
`ba252bb9fe015fb8a238c9a73bdca3cc780ea370c61112ef2451559a17bfb78f`
and the generated Assembly-CSharp.cpp had SHA-256
`f31c4f4ecec78c552559faee8054dcafd19d381a6cfab09d744a897a712716df`.
The fixture deliberately preserved the adapter types while stripping was
enabled. The retained log reports one successful cleanup. The generated
OnDisable method has one drain call site. Replay follows its returned
status through boxing and concatenation to the adapter's Report call.
After two Disable calls, a successful managed read takes the failure
branch. The other branch checks the native read on the same buffer
against Drained and passes the result to CameraScenario.Require.
These are checks of this compiler's emitted statements. The log captures
the final scenario verification without individual post-disable read counts.

This was a graphics-free cooperative player. No third-party title, stereo
submission, late attachment or headset profile was exercised.
