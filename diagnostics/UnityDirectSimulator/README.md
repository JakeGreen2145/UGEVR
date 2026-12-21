# Direct software OpenXR fixture

This opt-in Unity 2019.4.31f1 Mono Built-in D3D11 player exercises the private v3 software simulator. It negotiates the exact x64 runtime DLL directly. The regular OpenXR loader and game startup paths are unchanged.

The Unity render callback owns the D3D11 immediate context, OpenXR instance and session, and simulator window. The fixture projects two world-space fiducials through the located eye poses and FOV. It paints separate typed BGRA8 GPU eye textures, submits both slices of one OpenXR color swapchain, and consumes the simulator's complete BGRA8 presentation using the original session, display time, swapchain and acquired image index. The fixture checks eye and frame colors, marker centroids and signed near/far disparity. It also verifies that a stale time cannot consume a presented frame, a size query preserves it, and the consumed receipt cannot be replayed.

The fixture runs five projections per generation. It requests exit, drains session events, destroys the swapchain, space, session and instance, and requires the runtime graph to be empty before starting the second generation on the same thread and module. It retains numeric evidence in the player log. The complete backbuffer remains in memory.

'Prepare.ps1' stages source and compiles the plugin in a fresh X: project. The packaged build and player require separate authority. Bind the exact runtime and package, fresh local-only simulator configuration, X-only writable roots, original private process Job, and the terminal cleanup and loaded-module evidence in the launch envelope. A held or refused fixture yields no qualification. Evidence is specific to this direct software runtime and its preview.

## IL2CPP Built-in build

Use the private 2019.4.31f1 Win64 AOT editor and the matching SDK. Set
`TEMP` and `TMP` to X:. The following stage command creates a fresh
project and runs native projection controls plus separate Unity-reference
compiles. It does not start the editor.

```powershell
./diagnostics/UnityDirectSimulator/Prepare.ps1 -Root <fresh X project> -Il2Cpp -EditorPath <private Unity.exe> -SdkVersion 10.0.16299.0
```

The separately scheduled build uses the staged `BuildDirectIl2Cpp.Build`
entry with `-batchmode -nographics -quit -buildTarget Win64 -projectPath
<project> -executeMethod BuildDirectIl2Cpp.Build -logFile <original X editor
log>`. It builds `Player/DirectIl2Cpp.exe`. Retain the staged hashes,
original phased profile readbacks, packaged IL2CPP files and clean Job
receipt.

The IL2CPP entry accepts exactly `-force-d3d11 -screen-fullscreen 0
-screen-width 640 -screen-height 480 -logFile <original X player log>
-ugevr-aot-direct-simulator <reviewed absolute X runtime DLL>` in that
order. A separate launch contract must bind the original package, PID,
module, fresh configuration, window and Job custody. Replay scored log
rows using `python -B -m diagnostics.UnityDirectSimulator.verify_direct
<original player log> <sha256>`. The replay covers the runtime's v3
in-process joint output. A matrix claim requires independently collected
presentation evidence.

The Mono diagnostic uses the same argument order with
`-ugevr-direct-simulator` as its opt-in flag.

## IL2CPP URP and HDRP

Use a separate fresh project per pipeline. Add `-Srp` to the IL2CPP
prepare invocation, then stage the exact local SRP 7.7.1 closure with
`diagnostics/UnityIl2CppOpenVr/srp_inputs.py <local cache> URP --project
<prepared project> --approved <closure inventory> --direct`. Select
`HDRP` instead for that pipeline. The editor entry is
`BuildOpenVrUniversal.Build` for URP or
`BuildOpenVrHighDefinition.Build` for HDRP. These entries share the
authored asset and phased package readbacks with the OpenVR fixture.
The Direct fixture uses the Null editor route and the same bounded
window and player arguments as the Built-in build.

The render owner predicts a frame and retains its native key. The
managed owner renders two private cameras using the located eye poses
and asymmetric projections. Each camera must emit its typed begin and
end callbacks and detach its target before the original frame key and
two BGRA8 textures can be queued to the native finish callback. The
native D3D11 transfer validates both surfaces before copying either one.
Every joint output is checked against the analytic per-eye projection.
On a camera failure the owner attempts a zero-layer frame and retains
the camera targets for reconciliation. Positive graph retirement needs
the expected EXITING state and original runtime drain.

Pass `--pipeline URP` or `--pipeline HDRP` to the log replay. Preserve
the original stage inventory, successful build boundary, both phases
of package rows and the original package lock as separate build
evidence. A reference compile cannot establish actual eye texture
formats, camera callbacks, runtime presentation or independent observer
custody.

## Independent observer mode

Use the opt-in runtime DLL and observer script from the direct joint observer
runtime. Start the built player through `run_observed.py` under `tools/gpu_run.py`.
The launcher starts two separate observers, one for each instance, and
atomically publishes both original observer identities before the first
render callback. The player waits for each exact frame acknowledgment on
its render issuer, then consumes that frame and checks its projection.
After each generation it destroys that session, closes and joins the
observer transport, and destroys the instance. The independent observer
transcripts and original player log remain available for replay.

To stage without using a shared compiler server, pass the Unity 2019.4.31f1
Editor directory to `Prepare.ps1 -EditorRoot`. This compiles both managed
assemblies directly with the shipped compiler before the Null graphics editor
build. Build method and player path remain `BuildDirectSimulator.Build` and
`Player/DirectSimulator.exe`.

Example launch under the GPU runner, using fresh X-drive evidence paths.

```powershell
python tools/gpu_run.py --repo <checkout> --kind simulated --game-dir <Player-directory> --artifact-dir <runner-evidence> --metrics-json <observer-audit>/metrics.json --timeout 75 -- python -I -B diagnostics/UnityDirectSimulator/run_observed.py --player <DirectSimulator.exe> --runtime <openxr_simulator.dll> --runtime-sha256 <SHA256> --observer <joint_observer.py> --audit <fresh-observer-audit>
```

Metrics join ten original frame keys across both processes and require both
drains. The player checks stereoscopic geometry and the observer checks
distinct full-eye bytes. The replay reports component evidence only.

## Standard SteamXR Built-in fixture

The Mono Built-in player accepts the explicit `-ugevr-steamxr-compound`
entry followed by an absolute X-drive copy of Valve's `openxr_loader.dll`.
It validates the loader bytes, exact child-only installed SteamVR manifest,
and private `VR_*` simulator scope. The host opens the standard loader entry
points and submits swapchain projections. The player uses runtime-located
views to project world-anchored fiducials and the recenter HUD, and records
frame-matched right-hand actions. Its bounded pose and hand commands require
a fresh simulator scope with private pose commands and simulated hands.

The final metrics use deltas between OpenXR predicted display times. They
describe predicted display cadence. The player reports native graph cleanup
and sets `stereoMirrorVerified=false`. A matrix pass requires compositor
pixels joined to the original SteamXR projection and separate runtime Job
cleanup. The fixture has no collector for that join yet.
