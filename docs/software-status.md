# UGEVR software status

**18 December 2026 · implementation branch through `22c5c9a`.** Firewatch and Outer Wilds have both reached simulated gameplay on Windows x64 with Unity Mono, D3D11 and OpenVR. Neither game has a complete five-profile gameplay result at this checkpoint. Sustained 90 Hz remains unproven.

The [capability target](https://github.com/JakeGreen2145/UGEVR/issues/24) covers more than this route. The [149 audit entries](wayfinder/spec-coverage.md) overlap. A commit, assertion count or passing driver probe alone cannot establish feature completion.

## Headset coverage

| Simulated profile | Driver readback | Firewatch gameplay | Outer Wilds gameplay |
|---|---|---|---|
| Meta Quest 3 | Passed | Pending | Pending |
| Oculus Quest 2 | Passed | Pending | Pending |
| Meta Quest 3S | Passed | Pending | Pending |
| Valve Index | Passed | Passed | Failed at shutdown |
| Valve Steam Frame | Passed | Pending | Pending |

The [driver matrix](simulator-feedback.md#five-simulated-headset-profiles) passed on one build. The [Index Firewatch run](simulator-feedback.md#named-headset-gameplay) passed five checkpoints with input release, save checks and deployment restoration. Pending means a passing named gameplay receipt has yet to be recorded here. Earlier [two-game results](simulated-openvr-regression.md) used a separate simulated configuration.

The first named Index expedition in Outer Wilds reached the campfire and preserved all six save hashes. A `QuantumMoon.OnDisable` exception appeared after the compatibility guard was removed. This invalidates the run even though the gameplay checks succeeded. The cause remains under investigation.

For [gameplay acceptance](https://github.com/JakeGreen2145/UGEVR/issues/61), replay five distinct successful runs per game with matching components, package, settings, common route and headset manifest. Use one isolated SteamVR session at a time. Keep the failed run when a guard refuses input. Recheck the affected route after a correction. Repeat the full matrix at major milestones.

The profiles exercise synthetic optics and diagnostic controller layouts. Physical verification is deferred throughout development. Record sensor behavior, vendor bindings, wireless transport, lens readability, comfort and actuator response separately when hardware testing resumes. Simulated results leave [physical gameplay](https://github.com/JakeGreen2145/UGEVR/issues/30) open.

## Evidence and next software work

| Area | Verified scope | Remaining work |
|---|---|---|
| Foundation | [Profile preview and apply](profiles.md), [console controls](console-frontend.md), [reversible installation](persistent-installation.md) and [bounded support export](support-bundle.md). The export fixture retained 128 of 4,098 events, disclosed loss and recovered after a failed write. | Extend build-specific capability reporting, readiness and recovery coverage. |
| S1 gameplay | Simulated tracking, movement, interaction, camera restoration and [mapped controls](gameplay-input.md) in two games. | Finish the named matrices, address remaining UI, clipping and focus issues, and report timing independently. |
| S2 engines and rendering | [Built-in, URP 7 and HDRP 7](simulator-feedback.md#standalone-built-in-camera-stack) exercised in controlled players. [OpenXR frame ordering](openxr-frame.md) used a scripted adapter. [D3D11 array copies](openxr-d3d11-transfer.md) used software rendering. | Connect OpenXR dispatch, resource handling and recovery. Verify additional shipped games, IL2CPP, late attachment, D3D12 and multiple runtime families. |
| S3 interaction | Game-specific input adapters and selected menu transitions. | General action ownership, binding, haptics, aim, locomotion, collision and pointer UI. |
| S4 adaptation | Saved settings and presets provide a starting point. | Reproducible profile packages, object inspection, tracked attachments, extensions and scripting. |
| S5 performance and release | [Controlled timing experiments](simulator-feedback.md#end-of-frame-pose-wait) measure both submission throughput and game-thread costs. | Establish sustained performance, depth and effect quality, spectator behavior and repeatable release builds. |

## Current work

- [#61](https://github.com/JakeGreen2145/UGEVR/issues/61) owns live game runs and profile receipts. Reuse the verified distribution while comparing headset profiles.
- [#43](https://github.com/JakeGreen2145/UGEVR/issues/43) connects OpenXR frame dispatch to stereo image transfer under controlled conditions.
- [#45](https://github.com/JakeGreen2145/UGEVR/issues/45) covers input ownership and neutral handoff.
- [#52](https://github.com/JakeGreen2145/UGEVR/issues/52) covers transactional profile packages and preservation of personal settings.

Update this checkpoint after integration. Cite the tested revision or distribution, link the evidence, and distinguish offline contracts, controlled players and shipped-game observations. Preserve failed and unavailable results when summarizing a newer pass.
