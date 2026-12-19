# UGEVR software status

18 December 2026. Two games reached simulated gameplay on Windows x64, Unity Mono, D3D11 and OpenVR. Each used a different pinned package. Current main requires fresh evidence before inheriting either result. Physical verification is deferred.

[Validation queue](../tools/validation_queue/USAGE.md) tracks reviewed commits, prerequisites, expected runtime, acceptance criteria, priority and results. Authors and reviewers coordinate directly. One validator runs controlled players and simulations. The [contributor build](contributor-build.md) reproduced 13 of 14 outputs across two desktop paths. The native PDB differed. The exporter separates public files from private symbols and verifies the matching manifests. The [ZIP readiness report](release-readiness.md) checks which stack results apply to a specific archive. Release qualification requires the player process to match the audited simulator session through shutdown. Historical pixel replay alone cannot qualify a build.

## Headset coverage

**SteamVR hold.** All ten gameplay runs loaded both unityvrtest and SlimeVR. Pass means the historical scenario checks succeeded. Zero runs establish driver isolation. On the subsequent panel attempt at `3b5b645`, the [driver audit](steamvr-driver-inventory.md) detected both providers before the VR probe or panel ran. A fresh startup must demonstrate simulator-only loading before further client tests. See [18 retained server logs](driver-isolation-audit.md) for the audit and revalidation requirements.

| Game and distribution | Quest 3 | Quest 2 | Quest 3S | Index | Steam Frame |
|---|---|---|---|---|---|
| [Firewatch, 795ad9e](simulator-feedback.md#firewatch-five-profile-software-matrix-2026-12-18) | Pass | Pass | Pass | Pass | Pass |
| [Outer Wilds, d0e1882](simulator-feedback.md#outer-wilds-ordered-shutdown-separate-package) | Pass | Pass | Pass | Pass | Pass |

Each row covers 25 correlated stereo checkpoints across five runs. Firewatch Index and Quest 2 used historical save hashes. The other eight runs used disposable copies. All new smoke runs require pinned fixtures, journaled restoration and a complete inventory check. Stop on any mismatch. [Run IDs, timings and failed attempts](software-evidence-2026-12-18.md#headset-coverage)

## Controlled compatibility evidence

| Rendering path | Strongest evidence | Next gate |
|---|---|---|
| Mono, OpenVR, D3D11 | Five-profile gameplay above. Separate [Unity 2019.4.31f1 inventory](compatibility-matrix.md) covers Built-in, URP 7 and HDRP 7, three of 24 combinations. | Revalidate changed builds and extend game coverage. |
| Mono, OpenXR, D3D11 | [Scripted Unity player](openxr-probe-loader.md) passed baseline, focus, restart and resize. The [packaged injector](openxr-d3d11-host.md#standalone-injector-startup) passed eight pairs in 11 passes with OpenVR absent. Build a85896f separately rendered before and after one scripted session loss, then drained on a second loss. The `9ea4534` color matrix passed four render cases and four expected refusals across Linear and Gamma builds. The [origin-change probe](openxr-local-probe.md) at `ade46cc` reused package `9ea4534`. One change produced eight pairs across two generations. Overlapping changes stopped after one pair with clean teardown. | Verify sleep recovery and qualify two runtime families. |
| IL2CPP, OpenXR, D3D11 | [Cooperative startup](../diagnostics/UnityIl2Cpp/README.md) passed eight camera samples and four generations. The [633b462 stereo player](../diagnostics/UnityIl2CppStereo/README.md) passed eight pairs in 18 passes with a scripted loader. | Verify camera replacement during stereo. |
| Hosted IL2CPP, Windows x64 | [BepInEx 6 on a staged player](../diagnostics/Il2CppHosted/validation.md#controlled-result-at-2e913cd) passed 40 camera readbacks, six frame checkpoints, four generations and clean drain. Pristine files stayed unchanged. The [graphics fixture](../diagnostics/Il2CppHostedStereo/fixture.md) passed pristine and inactive checks. The [hosted plugin](../diagnostics/Il2CppHostedStereo/active.md) at `ca06681` passed eight scripted OpenXR pairs in 11 passes on Linear D3D11. The chart stayed unchanged for 480 updates, and shutdown drained at tick 10. [Controller sessions](../diagnostics/Il2CppHostedStereo/session.md) at `644584a` completed eight pairs normally and stopped cooperatively after one pair in a separate run. Both preserved the original files. | Use [offline interop inspection](il2cpp-admission.md) to identify missing APIs and stubs before testing existing games. Native callability and external runtimes still need validation. |
| Mono, D3D12, Unity 2019 | [Player registry](../diagnostics/UnityD3D12/README.md) exposed v5 only. [Engine-scheduled stereo copies](../diagnostics/UnityV5Copy/README.md) passed second-queue readback and [private-queue OpenXR submission](unity-v5-openxr.md) on CPU WARP with scripted interfaces. The [first player attempt](../diagnostics/UnityV5Player/Validation.md) stopped before submission on a callback thread mismatch. The GL event route on `3459ff8` then matched 91 pixels per eye and drained. The [scripted player](../diagnostics/UnityV5Scripted/Validation.md) held one prediction through fence 591 and verified both solid-color slices. | Verify repeated camera-rendered pairs and external submission. |
| D3D12, OpenVR and OpenXR | [Unity v7 plugin](unity-d3d12-plugin.md) passed scripted OpenVR and [OpenXR](openxr-d3d12-session.md) submission with CPU WARP. | The direct path needs v7 and exclusive queue access. OpenVR also needs independent compositor and GPU release evidence. |

## Evidence and next software work

| Workflow | Current evidence | Remaining work |
|---|---|---|
| Install, configure, launch and recover | Integrated [desktop controls](console-frontend.md), [profiles](profiles.md), [rollback](profile-packages.md), [reversible installation](persistent-installation.md) and [support export](support-bundle.md). Import can preserve selected shared settings and roll back the result. | Extend [UEVR conversion](uevr-profile-conversion.md) beyond resolution scale. Disclose executable components and require approval per version. |
| Track, move and interact | Simulated gameplay in both titles. [Action haptics](../diagnostics/HandPulseProbe/README.md) refused missing vibration origins. [Recenter panel](recenter-panel.md) stereo drawing and recentering passed offline with a dedicated synthetic pointer. | Verify recipients, bindings, in-game panel presentation, pointer input and collision. |
| Select and adapt objects | [Desktop selection and camera edits](../diagnostics/UnityCameraSelection/README.md), [visual offsets](../diagnostics/UnityAttachment/README.md) and [pose callbacks](../diagnostics/UnityPoseHost/README.md) passed controlled players. [Stored rules](visual-attachment.md#resolve-an-offline-snapshot) resolve offline. | Connect approved targets, tracked poses and stored offsets in game. Extend the SDK beyond head poses. |
| Display and performance | [Spectator output](spectator.md) integrated. Earlier player verified 12 readbacks. [Timing studies](simulator-feedback.md#end-of-frame-pose-wait) cover selected configurations. | Verify desktop output in games, sustained 90 Hz, effect quality and repeatable release builds. |

## Current work

The [offline timeline](retained-timeline.md) supports reviewing retained evidence. [Manual Lua registration](../sdk/lua/Injector.md) passed on the compiled bridge with a controlled host. The same controlled host verified profile-local settings bound to the script digest. Unity delivery and settings panels remain open.

Current work includes [SteamVR OpenXR isolation](openxr-steamvr-preflight.md), repeated D3D12 eye rendering, [isolated panel controls](../diagnostics/RecenterPanelValidation/README.md) and controlled Unity validation of [Lua adaptations](../sdk/lua/Offline.md). One validation worker runs Unity, games and VR serially. Keep [controlled evidence](compatibility-matrix.md), named gameplay receipts and physical observations separate. See [#24](https://github.com/JakeGreen2145/UGEVR/issues/24) and the [coverage map](wayfinder/spec-coverage.md) for the full scope.
