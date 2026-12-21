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
