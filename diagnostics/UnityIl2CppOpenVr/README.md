# Authored IL2CPP OpenVR stereo fixture

This Win64 Unity 2019.4.31f1 fixture uses Built-in D3D11 and the native
OpenVR render bridge in an authored IL2CPP player. It expects one already
admitted private unityvrtest runtime with the parallel 64 mm stationary
profile and no simulated hands. The full executable path and AppKey
system.generated.il2cppopenvr.exe must match both the reviewed launch and
the original server connection. Admission requires independent live prefix
verification before the player starts. The player's serial and AppKey
checks corroborate that preflight after VR_Init.

Prepare.ps1 creates an X: project, compiles the bridge and compiles against
the editor/player references. It starts no Unity or OpenVR executable.
The validator builds once from the project cwd with -batchmode -force-d3d11
-quit -projectPath <project> -buildTarget Win64 -executeMethod
BuildOpenVrIl2Cpp.Build -logFile <project>/editor.log, with 1800 seconds
to natural root exit and 630 seconds for the private Job to drain.
The canonical player image is <project>/Player/Il2CppOpenVr.exe.

After distinct approval the GPU owner launches from Player with exactly
-force-d3d11 -screen-fullscreen 0 -screen-width 640 -screen-height 480
-logFile <audit>/player.log -ugevr-il2cpp-openvr -ugevr-openvr-nonce <32 lowercase hex>.
The private child environment must include the four VR path overrides and
UGEVR_OPENVR_FIXTURE_SCOPE, UGEVR_OPENVR_FIXTURE_RUNTIME and
UGEVR_OPENVR_FIXTURE_NONCE. Start with an empty <audit>/mirrors directory.
The order is three native pairs, mirror readback, bridge ref drain and
three pairs with new eye resources, mirror readback and final ref drain.
Both generations' textures stay live until the client clears its last
submission and shuts down OpenVR. The desktop camera is checked throughout.

Use python -B -m diagnostics.il2cpp_openvr_stack_evidence package <project>
<audit>/package.json after the editor. Use its compact <audit> <nonce>
command immediately after a player run. It reads the originals, checks
both per-eye frame codes and signed mirror geometry, writes compact metrics
and removes the consumed BMPs. For refusal, preserve small diagnostic
records and hashes and remove the owned raw images under the same budget.
Use replay <audit> <independently approved receipt SHA256> for retained
replay. The verifier consumes exact native phase receipts, raw pre-player
server prefix, independent process/Job identities, complete server log,
and original runtime and process-scope readback. A passing result is
limited to the parallel simulator, pipeline and native bridges it used.

No external OpenXR, physical headset, installed game, or other render
pipeline is qualified by this fixture.
