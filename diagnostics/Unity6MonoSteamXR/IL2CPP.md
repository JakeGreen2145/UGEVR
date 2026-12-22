# Unity 6 IL2CPP D3D12 SteamXR compound fixture

Use the same fixture entry and native SteamXR transport as the Mono
build. `Prepare.ps1` creates a fresh X: project and compiles the native
bridge against the Unity 6000.0.64f1 v7 headers. Use the private editor
with the Windows IL2CPP module, Win64 build target and Null graphics.
The IL2CPP Built-in build entry is `BuildSteamXRFixture.BuildIl2Cpp`.
It produces `Player/DirectIl2Cpp.exe`. In the SRP integration, stage
the same pinned local URP or HDRP package closure as the corresponding
Mono fixture and set `UGEVR_D3D12_SRP_PIPELINE` to `URP` or `HDRP`
for the private editor process. The scene build records the selected
pipeline and actual scripting backend. The same two typed cameras are
used by both backends.

The reverse P/Invoke roots are static and constrain both callbacks to
the original loader owner, queue and final scheduler token. The desktop
process uses the existing per-process Valve manifest and isolated
simulator inventory. Use `diagnostics.run_steamxr_player --graphics-api
d3d12 --pipeline Built-in` under the GPU owner's existing SteamVR scope.

The historical IL2CPP replay requires 90 ordered completed D3D12 transfers, the
original prediction identity, release and end success, tracked pose
movement, trigger recenter and release, and the normal graph-drain line.
The SRP replay also requires original per-eye typed callback records
that match the submitted prediction. Cadence is predicted display time.
Neither the live application trace nor synthetic tests establish
compositor mirror output or matrix qualification.

For a reviewed #983-compatible IL2CPP URP build, pass
`--graphics-api d3d12 --pipeline URP --allow-pipelined-transfers` to
`diagnostics.run_steamxr_player`. Keep the exact Player, native bridge and
original log pinned. This mode counts the original Queued, Pending and
Complete statuses. It permits Queued or Pending before frame 90 and
requires Complete on frame 90, followed by the final graph-drain record.
The producer protects reuse by checking the destination slot's fence before
recording into it. The final fence covers earlier submissions because
both slots signal increasing values on the same queue and the fixture
checks that fence before requesting session exit. The log records
application submissions and terminal drain, with no per-slot GPU timing.
