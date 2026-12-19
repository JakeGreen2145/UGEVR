# UGEVR software status

18 December 2026. Two games passed simulated gameplay on Windows x64, Unity Mono, D3D11 and OpenVR. Each used a different pinned package. Current main requires fresh evidence before inheriting either result. Physical verification is deferred.

## Headset coverage

| Game and distribution | Quest 3 | Quest 2 | Quest 3S | Index | Steam Frame |
|---|---|---|---|---|---|
| [Firewatch, 795ad9e](simulator-feedback.md#firewatch-five-profile-software-matrix-2026-12-18) | Pass | Pass | Pass | Pass | Pass |
| [Outer Wilds, d0e1882](simulator-feedback.md#outer-wilds-ordered-shutdown-separate-package) | Pass | Pass | Pass | Pass | Pass |

Each row covers 25 correlated stereo checkpoints across five runs. Firewatch Index and Quest 2 used historical save hashes. The other eight runs used disposable copies. All new smoke runs require pinned fixtures, journaled restoration and a complete inventory check. Stop on any mismatch. [Run IDs, timings and failed attempts](software-evidence-2026-12-18.md#headset-coverage)

## Controlled compatibility evidence

| Rendering path | Strongest evidence | Next gate |
|---|---|---|
| Mono, OpenVR, D3D11 | Five-profile gameplay above. Separate [Unity 2019.4.31f1 inventory](compatibility-matrix.md) covers Built-in, URP 7 and HDRP 7, three of 24 combinations. | Revalidate changed builds and extend game coverage. |
| Mono, OpenXR, D3D11 | [Controlled Unity player](openxr-probe-loader.md) with scripted loader. Eight validated pairs per scenario across baseline, focus, restart and target replacement. | The [opt-in packaged injector](openxr-d3d11-host.md#standalone-injector-startup) passed eight pairs in 11 passes with OpenVR absent. [Timed tracking-origin recovery](openxr-d3d11-session.md#timed-local-space-changes) passed scripted checks. One automatic session-loss replacement passed offline checks. Verify it in a player, then qualify runtimes and games. |
| D3D12, OpenVR and OpenXR | The [Unity plugin](unity-d3d12-plugin.md) submitted stereo through scripted OpenVR and [OpenXR](openxr-d3d12-session.md) with CPU WARP readback and managed scheduling. | Verify Unity queue access and resource states. OpenVR also needs independent compositor and GPU release evidence. |
| Windows x64 IL2CPP | [Cooperative Unity 2019.4.31f1 AOT player](../diagnostics/UnityIl2Cpp/README.md) passed startup, eight native camera samples, four generations and clean drain. | A [cooperative D3D11 stereo player](../diagnostics/UnityIl2CppStereo/README.md) passed eight pairs in 18 passes with scripted OpenXR. Build 633b462 included the ownership guards. Verify replacement and LOCAL changes in player, then existing games. |

## Evidence and next software work

| Workflow | Current evidence | Remaining work |
|---|---|---|
| Install, configure, launch and recover | Integrated [desktop controls](console-frontend.md), [profiles](profiles.md), [rollback](profile-packages.md), [reversible installation](persistent-installation.md) and [support export](support-bundle.md). | Broaden build-specific readiness and interrupted recovery. |
| Track, move and interact | Simulated gameplay in both titles. [Action haptics](../diagnostics/HandPulseProbe/README.md) refused missing vibration origins. [Recenter panel](recenter-panel.md) input and texture passed offline. | Verify recipients, bindings, in-game panel presentation, pointer input and collision. |
| Select and adapt objects | [Desktop selection and camera edits](../diagnostics/UnityCameraSelection/README.md), [visual offsets](../diagnostics/UnityAttachment/README.md) and [pose callbacks](../diagnostics/UnityPoseHost/README.md) passed controlled players. [Stored rules](visual-attachment.md#resolve-an-offline-snapshot) resolve offline. | Connect approved targets, tracked poses and stored offsets in game. Extend the SDK beyond head poses. |
| Display and performance | [Spectator output](spectator.md) integrated. Earlier player verified 12 readbacks. [Timing studies](simulator-feedback.md#end-of-frame-pose-wait) cover selected configurations. | Verify desktop output in games, sustained 90 Hz, effect quality and repeatable release builds. |

## Current work

Prioritize existing-player IL2CPP access, OpenXR runtime qualification and Unity D3D12 queue ownership. A [controlled Unity 2019 D3D12 player](../diagnostics/UnityD3D12/README.md) registered v5 only. The current direct queue plugin requires v7. [Engine-scheduled v5 stereo copies](../diagnostics/UnityV5Copy/README.md) passed scripted CPU WARP readback on a second queue. Verify Unity worker and fence behavior before live use. Dedicated IL2CPP, OpenXR and D3D12 workers own implementation. A separate validation worker exclusively runs Unity, games and VR on the desktop. Keep synthetic checks, controlled players, named simulation receipts and physical observations separate. Follow [#24](https://github.com/JakeGreen2145/UGEVR/issues/24) and the [coverage map](wayfinder/spec-coverage.md) for the full scope.
