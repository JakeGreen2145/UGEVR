# Cooperative IL2CPP Built-in stereo (#41, #43)

This disposable Windows x64 Unity 2019.4.31f1 player combines the
[cooperative camera](../UnityIl2Cpp/README.md) with the production D3D11
OpenXR owner, prediction, scheduler, native host and transfer. Only the test
player gets the [scripted loader](../../docs/openxr-probe-loader.md).
No OpenVR, BepInEx, game installation or system runtime selection is involved.

The startup component still reports render=no for its camera-only role.
The separate scenario runs after its LateUpdate and consumes the actual
native sample. A stale sequence, destroyed object, wrong scene, camera ID
or world pose refuses stereo. The adapter binds the Built-in guard directly
to the 2019 graphics settings API. Include this adapter with the source list
in stereo.py only. It supplies the pipeline check in place of the Mono
viewmodel stack. The shared scheduler still resolves the exact methods via
reflection. A preserved method roots these call sites through stripping.

* CommandBuffer.IssuePluginEventAndData(IntPtr, Int32, IntPtr)
* Graphics.ExecuteCommandBuffer(CommandBuffer)

## Replacing the desktop camera

Call `TryReacquire(expected)` on the startup thread between pumps after
StartupCamera has published the new MainCamera. Pass the exact replacement
object. A reused instance ID alone cannot select it. Wait through an absent
camera or a destruction notification for a clean sample with a newer camera
generation and sequence. A refusal leaves the selection unchanged. A successful
handoff leaves that sample available for one pump. Never transfer during an
eye callback or reopen a stopping owner. Drain on failure.

The replacement fixture disables and untags its first camera after pair
four, keeps it alive for restoration checks and creates a second camera one
unit to the right. It rejects the unpublished replacement and the retired
selector, then moves the marker with the new camera. The remaining four
pairs must use camera generation 2 while host generation 1 continues through
frames 2 through 9. Both desktop states are checked through drain. The owner waits
for tick 10 before requesting cleanup of its private scripted session.

Offline controls exercise the real startup bridge with a simulated render
owner, including ID reuse, disappearance, destruction and reentrant changes.
Replay checks the ordered receipts against the scenario in the hashed inputs.
Older builds report `replacement=false`. Their steady-state results below
do not establish replacement, real pixels or drain for the new scenario.
A fresh authorized player run is still required for those claims.

## Scenario selection

Choose one scenario when preparing or building the fixture. The verified
inputs select the player arguments and the exact receipt sequence on replay.
Run and replay refuse a scenario override.

| `--scenario` | Camera | Expected projection frames | Drain tick |
| --- | --- | --- | --- |
| `replacement` (default) | Switch after four pairs | 2 through 9 | 10 |
| `steady` | Keep the first camera | 2 through 9 | 10 |
| `local` | Keep the first camera | 2, then 4 through 10 | 11 |
| `scene` | Replace the scene after four pairs | 2 through 9 | 10 |
| `prerender` | Probe two private cameras, then keep the first desktop | 2 through 9 | 10 |

## Pre-render delivery and unsubscribe

The [camera replay](../UnityIl2Cpp/README.md) observes LateUpdate readbacks.
A generated FireOnPreRender call site cannot establish callback delivery.
This separate scenario needs a rendering-enabled Built-in D3D11 player.
Select `--scenario prerender` at preparation or build time only. The
recorded `pre-render-v1` mode requires one `-ugevrPreRender` argument.

Before the first stereo pump the fixture explicitly subscribes to
`Camera.onPreRender`. Two disabled, untagged cameras render synchronously
to a private 16 by 16 texture. In one Unity frame the subscriber must see
the distractor once without accepting it, then accept the selected camera
exactly once. The callback checks object reference, instance ID and
`Time.frameCount` within the pending render. Removal runs in a finally block.

On each of the next two Unity frames the same selected camera renders
again. A separate witness must still fire once for each render while the
removed subscriber receives zero calls. Replay checks both camera IDs,
the consecutive frames and all four witness counts. The probe releases its
own texture and cameras before normal stereo. Eight valid pairs, desktop
restoration, tick 10 drain and successful camera cleanup remain mandatory.

The offline suite models wrong references with recycled IDs, frame drift,
duplicate or missing calls and late delivery. It tests altered receipts
independently. This scenario has no player result yet. The private cameras
exercise the event contract only. Their callbacks carry no evidence about
delivery to a shipped game or its rendering pipeline.

## Scene unload and delayed callbacks

Schedule a pump with the camera generation from the publication that selected
its desktop camera. Keep that generation with the callback. Reading the latest
generation inside an old callback would let it consume the new camera's sample.
The camera generation is independent of the OpenXR prediction generation.

For a separately authorized proof, append `--scenario scene` to the build
command only. Verify `scene-unload-v1`, the two serialized scenes and the
`-ugevrSceneChange` player argument. Keep the same private host and loader.
The fixture keeps the scenario and marker alive, then loads the empty second
scene in Single mode. It leaves the old camera in the first scene.

1. After pair four require one matching unload notification, a different
   loaded scene, Unity's destroyed-object state and an empty native sample.
   Reject a callback holding the first camera generation.
2. Create the offset camera only after that gap. Refuse early reacquisition.
   Require its fresh generation-2 publication, then retry the old callback
   before pumping the fresh sample. Refusal must yield an empty frame.
3. Verify the last four moving pairs on camera 2, host generation 1 throughout,
   desktop restoration and tick 10 drain. Reject the old callback again after
   drain. Require `scene_change=true` on replay.

Offline controls use the real native snapshot bridge with simulated scene
lifetime, recycled camera ID and render owner. Actual Unity unload ordering,
eye recreation, pixel output and render-thread drain need a fresh player run.
Prior steady, replacement and LOCAL captures cannot establish this result.

## Timed LOCAL reference-space change

The LOCAL case reuses the [Mono scripted change](../../scripts/Read-UnityOpenXRLocal.ps1).
The private loader issues one event after the first projection. At 22222222 ns
frame 3 must end without a layer. The next prediction has generation 2 and both
eyes move 125 mm along X. The fixture checks the calibrated origin and the
left and right offsets of -32 and +32 mm before submission. While the host
holds frame 4 it tries a skip with the old generation, keeping the live
frame number and time. Any returned ticket fails the test. The original
generation-2 frame must still submit and both eyes must pass the moving
marker readback. The last projection time is 99999999 ns. After drain the
loader must report exactly one event and one empty boundary frame.

The offline suite feeds scripted predictions through the actual managed
stereo conversion and fixture checks with a simulated host. It tests stale
acceptance, missed recalibration, asymmetric eye shifts and incomplete drain.
It cannot demonstrate native ticket refusal, Unity pixels or render-thread
cleanup. Those require a separately authorized build and player run. Historic
steady-state logs lack camera fields and are accepted only for their old
manifest format.

## Reproduction

Use the [private editor prerequisites](../../docs/windows-aot-toolchain.md)
and a fresh short local path. The first Python command runs the receipt
tests and prepares a temporary fixture using the private editor references
without starting Unity. Omit `--offline` for receipt tests alone. The build
repeats preflight. For the LOCAL case append `--scenario local` to the
build command only. Reserve the editor and player for the exclusive
runtime worker. Use only a trusted local build directory.

~~~powershell
$probe = 'diagnostics/UnityIl2CppStereo/stereo.py'
$editor = "$env:LOCALAPPDATA\UGEVR\Tools\2019.4.31f1-AOT\Editor\Unity.exe"
$root = Join-Path $env:TEMP ("st-" + [guid]::NewGuid().ToString("N").Substring(0,8))
python -B diagnostics/UnityIl2CppStereo/test_stereo.py --offline
if ($LASTEXITCODE) { throw 'Offline checks failed' }
python -B $probe build --root $root --editor $editor
if ($LASTEXITCODE) { throw 'Inspect the build before proceeding' }
python -B $probe run --root $root
if ($LASTEXITCODE) { throw 'Preserve first failure' }
python -B $probe replay --root $root
~~~

Build and player limits are 30 minutes and 90 seconds. A run directory
blocks repeat launches. Replay reads the retained inputs, module and build
manifests, scene assets, player inventory, editor and player logs, arguments
and exit receipt. Hashes detect drift within the retained evidence. They
do not authenticate an arbitrary player. Keep the project and run together.

## Observations on e33e4e6 with this fixture

The first build inherited the camera editor's -nographics option. The
editor recorded NullGfxDevice and 1.0 KB of shaders. The player initialized
D3D11 and native camera startup, reported all Unlit/Color passes removed,
then refused the precondition before ProbeBind. Native camera cleanup
returned Ok and the player exited 1. Build manifest SHA256 was
168b694c3b4679d69f306840387177e22e6fe68be3966cb22f46389c18f82751.

The corrected build used D3D11 editor graphics and a serialized marker
material on a scene mesh. The editor connected to UnityShaderCompiler
and emitted 10.3 KB of shaders. These two changes were tested together.
Both builds contained the same D3D11 host and loader bytes. Generated
Assembly-CSharp.cpp contained calls to both exact overloads in each build
and generated UnityEngine.CoreModule sources contained the implementations.
The second run additionally exercised the real delegates on the render path.

The scripted loader validated eight moving stereo pairs in 18 observer
passes. Generation 1 frames 2 through 9 had display times 11111111 through
88888888 ns. Desktop pose, projection, view, culling matrix, viewport,
mask, clear settings, clip distances and target remained unchanged. The
active render texture was restored after each pump. Final tick 10 skipped
the unconsumed prediction. All four destruction results were zero, native
camera cleanup returned Ok and the player exited zero. Replay passed with
build manifest SHA256
8e0861ba339eb6e1bb5e6c5631aa66b4bbd6a24a43f8b57f80dacae5a169e15f.

Coverage is limited to this cooperative AOT build with synthetic input.
Existing-game loading, runtime families, device recovery, optical output
and hardware remain separate acceptance work.

## Follow-up lifetime controls

The subsequent adapter revision pins the cooperative camera reference,
scene and native generation for one owner lifetime. A replacement needs
a new owner after drain. A new sample can move the same camera. Wrong-thread
access fails before Unity camera lookup or stop state changes. The route
predicate rechecks the camera and publication after the eye callbacks
and before submission. A nested stop cancels submission and defers drain
until the outer pump returns.

The offline command compiles StereoOffline.cs outside Assets. It uses
StartupCamera and the native camera DLL with a simulated Unity surface and
a stand-in for the render owner. The fault cases cover stale publications,
wrong threads, same-ID replacements, generation changes, destroyed cameras,
pose mutation, publication during rendering, disable and nested stop.
Construction binds the exact camera wrapper retained at publication. A same-ID replacement before construction fails even if scene and pose match. Replay hashes the same bytes it parses for the build, inputs, module and logs.
The retained 18-pass player above predates this follow-up. Its replay does
not establish engine behavior for the new lifetime checks.

## Supplemental generated-code inspection

For the two retained projects, run the following from the repository root
with the project path as $root. No player or native DLL is loaded.

~~~powershell
python -B diagnostics/UnityIl2CppStereo/inspect_aot.py $root
python -B diagnostics/UnityIl2CppStereo/check_aot_faults.py $root
~~~

This optional audit requires the local aot-receipt copies of Assembly-CSharp.cpp
and UnityEngine.CoreModule*.cpp collected from Temp/StagingArea/Data/il2cppOutput
during compilation. Unity removes these temporary files on exit. Keep generated
sources local. The audit checks both scheduler declarations, retained calls,
matching generated bodies and engine dispatch, then matches generated P/Invoke
names to the three staged DLLs with MSVC dumpbin. It reports source hashes at
inspection time. These supplemental copies were collected manually and lack
a build-time manifest association. They cannot prove final binary execution.
Both builds passed this inspection, including the failed shader build.
Only the D3D11 build with the serialized marker passed runtime replay.

## Merged ownership and event handling on 633b462

A separate controlled Unity 2019.4.31f1 Windows x64 IL2CPP build included
the retained startup camera identity check and the OpenXR LOCAL-space
event handling from #134. The preflight refused an initial same-ID
replacement as well as changes during rendering. The generated application
C++ contained the StartupCamera.ReadSource call. Both scheduler signatures,
their generated bodies and all twelve required native bindings passed the
supplemental inspection before player startup.

One D3D11 player run and offline replay verified eight moving stereo pairs
in 18 passes, generation 1 frames 2 through 9. The final unconsumed
prediction was skipped and tick 10 drained. All four teardown results
were zero. Camera restoration, native camera cleanup and exit succeeded.
This verifies the integrated steady-state route. Camera replacement and
LOCAL-space changes were not induced in this player.

| Artifact | SHA256 |
| --- | --- |
| Build manifest | 1da5d5bcad4afc87b1f1ff913526f86623b0ae64416d19aaf8fa5b7738e41d53 |
| GameAssembly.dll | 2c22dfaf7fd6181c12bc0d93cca876d18a874e37aab0ec666ee8b3d71eb05137 |
| UGEVR.OpenXR.dll | 0036de4dbb55f71503c6ae9785f62f4ca489ef5a78c657bb59a650e7ed991b29 |
| Scripted loader | ca660da2d69b171f9caa48d661b809308b5a83ca0ab8c2e6278e6677c4d05bd7 |
| UgevrCamera.dll | 18bdf05e0ef646bea0c5921919430d0b09f0c142f9d58bac85b848fda3081ed0 |
| Player log | 4aee0d951c028f1b2cc9f66cb34380f77d377a504fe9627d03c3eec409646992 |
