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

## Reproduction

Use the [private editor prerequisites](../../docs/windows-aot-toolchain.md)
and a fresh short local path. The first two commands run offline. The build
also repeats preflight. Reserve the editor and player for the exclusive
runtime worker. Use only a trusted local build directory.

~~~powershell
$probe = 'diagnostics/UnityIl2CppStereo/stereo.py'
$editor = "$env:LOCALAPPDATA\UGEVR\Tools\2019.4.31f1-AOT\Editor\Unity.exe"
$root = Join-Path $env:TEMP ("st-" + [guid]::NewGuid().ToString("N").Substring(0,8))
python -B diagnostics/UnityIl2CppStereo/test_stereo.py
python -B $probe offline --editor $editor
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
