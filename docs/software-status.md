# UGEVR software status

**18 December 2026 · software checkpoint after `0820f87`.** Firewatch and Outer Wilds have both reached simulated gameplay on Windows x64 with Unity Mono, D3D11 and OpenVR. Firewatch passed [all five simulated profiles](simulator-feedback.md#firewatch-five-profile-software-matrix-2026-12-18) on distribution `795ad9e`. Outer Wilds passed Index and Quest 2 on package `d0e1882`. Sustained 90 Hz remains unproven.

The [capability target](https://github.com/JakeGreen2145/UGEVR/issues/24) covers more than this route. The [149 audit entries](wayfinder/spec-coverage.md) overlap. A commit, assertion count or passing driver probe alone cannot establish feature completion.

## Headset coverage

| Simulated profile | Driver readback | Firewatch gameplay | Outer Wilds gameplay |
|---|---|---|---|
| Meta Quest 3 | Passed | Passed | Pending |
| Oculus Quest 2 | Passed | Passed | Passed |
| Meta Quest 3S | Passed | Passed | Pending |
| Valve Index | Passed | Passed | Passed |
| Valve Steam Frame | Passed | Passed | Pending |

Combined Firewatch replay verified 25 stereo checkpoints with the same game components, package, settings and standard route. Quest 3, Quest 3S and Steam Frame have disposable save receipts. Index and Quest 2 used earlier save hash checks. These runs predate the OpenXR host and do not qualify a new build.

The [driver matrix](simulator-feedback.md#five-simulated-headset-profiles) passed on one build. The [Index Firewatch run](simulator-feedback.md#named-headset-gameplay) passed five checkpoints with input release, save checks and deployment restoration. Pending means a passing named gameplay receipt has yet to be recorded here. Earlier [two-game results](simulated-openvr-regression.md) used a separate simulated configuration.

The first Quest 2 Firewatch run failed the input audit after the same camera was selected twice. The revised audit in `cea71cd` passed replay with input released through the interruption. Fresh simulated run `smoke-f776e9b60d21423fa59013ae5babeead` passed with package revision `795ad9e`, five submitted checkpoints, released input, three verified save hashes, restored deployment, stopped runtime and removed staging copy.

The Index and Quest 2 Firewatch runs predate disposable save isolation. They verified existing save hashes. Their retained poses passed the revised movement replay, and their settings hashes match their receipts. New smoke runs require a pinned disposable copy and journaled restoration. Replay checks the runner, worker and recovery receipts against the same run and fixture. Historical evidence reports `saveIsolationVerified: false`. The first Quest 3S attempt stopped before confirmation. The subsequent Firewatch run `smoke-fe94a20b608b42a1992678687667e4f3` passed on the same `795ad9e` distribution. Replay verified isolation and restoration receipts, three save hashes, 9.34 degrees of turn, 0.957 units of travel, runtime shutdown and staging cleanup.

The [Outer Wilds Index rerun](simulator-feedback.md#outer-wilds-ordered-shutdown-separate-package) on `d0e1882` passed with ordered shutdown enabled. Run `smoke-6dd209aa3fde40bab8913a477343fe1d` matched five captures to the timeline, verified six isolated saves, restored the original directory and shut down cleanly. The simulation took 291.608 seconds and replay took 2.022 seconds. This result applies to that package and configuration only.

The initial Quest 2, Quest 3S, Quest 3 and Steam Frame runs stopped before confirmation for title layout review. All four verified six save hashes and restored the original directory. The retained stereo images passed offline layout checks. The Quest 2 gameplay rerun `smoke-5b5fef0bfe8c45b4855db5db0d991e10` passed in 293.265 seconds on the same distribution as Index. It recorded five submitted pairs, 5.5 pixels of disparity change, input release, ordered shutdown, six verified saves, restoration and cleanup. Quest 3, Quest 3S and Steam Frame gameplay remain pending.

The first named Index expedition in Outer Wilds reached the campfire and preserved all six save hashes. A `QuantumMoon.OnDisable` exception appeared after the compatibility guard was removed. This invalidates the run even though the gameplay checks succeeded. The [shutdown audit](simulator-feedback.md#named-headset-gameplay) now rejects the retained run. A control without UGEVR or SteamVR also exhibited this callback failure. That control used BepInEx and a keyboard helper.

For [gameplay acceptance](https://github.com/JakeGreen2145/UGEVR/issues/61), replay five distinct successful runs per game with matching components, package, settings, common route and headset manifest. Use one isolated SteamVR session at a time. Keep the failed run when a guard refuses input. Recheck the affected route after a correction. Repeat the full matrix at major milestones.

The profiles exercise synthetic optics and diagnostic controller layouts. Physical verification is deferred throughout development. Record sensor behavior, vendor bindings, wireless transport, lens readability, comfort and actuator response separately when hardware testing resumes. Simulated results leave [physical gameplay](https://github.com/JakeGreen2145/UGEVR/issues/30) open.

## Evidence and next software work

| Area | Verified scope | Remaining work |
|---|---|---|
| Foundation | [Profile preview and apply](profiles.md), [console controls](console-frontend.md), [reversible installation](persistent-installation.md) and [bounded support export](support-bundle.md). The export fixture retained 128 of 4,098 events, disclosed loss and recovered after a failed write. | Extend build-specific capability reporting, readiness and recovery coverage. |
| S1 gameplay | Simulated tracking, movement, interaction, camera restoration and [mapped controls](gameplay-input.md) in two games. | Complete the Outer Wilds matrix, address remaining UI, clipping and focus issues, and report timing independently. |
| S2 engines and rendering | [Built-in, URP 7 and HDRP 7](simulator-feedback.md#standalone-built-in-camera-stack) exercised in controlled players. [OpenXR frame ordering](openxr-frame.md) used a scripted adapter. [D3D11 array copies](openxr-d3d11-transfer.md) used software rendering. | Activate the OpenXR eye producer in a controlled Unity player and verify render ordering, loader, session and recovery behavior. Verify additional shipped games, IL2CPP, late attachment, D3D12 and multiple runtime families. |
| S3 interaction | Game-specific input adapters and selected menu transitions. | General action ownership, binding, haptics, aim, locomotion, collision and pointer UI. |
| S4 adaptation | Build-pinned [settings packages](profile-packages.md) support export, import and local rollback. | Profile migration, object inspection, tracked attachments, extensions and scripting. |
| S5 performance and release | [Controlled timing experiments](simulator-feedback.md#end-of-frame-pose-wait) measure both submission throughput and game-thread costs. | Establish sustained performance, depth and effect quality, spectator behavior and repeatable release builds. |

## Controlled compatibility evidence

The [compatibility inventory](compatibility-matrix.md) replayed six packaged runs across three of the 24 S2 combinations. All three used Unity 2019.4.31f1, Mono, D3D11 and OpenVR. The [combined OpenXR dispatch test](openxr-d3d11-frame.md) exercised scripted entry points and D3D11 software rendering. OpenXR runtime coverage remains unverified.

## Current work

- [#38](https://github.com/JakeGreen2145/UGEVR/issues/38) supports [desktop profile comparison and confirmed live apply](console-frontend.md#review-saved-settings). A controlled child verified acknowledgement and rejection of stale or mixed restart plans. In-headset review remains open.
- [#39](https://github.com/JakeGreen2145/UGEVR/issues/39) adds [frontend launch retry](console-frontend.md#retry-a-completed-launch) with explicit confirmation and a linked new receipt. Verification uses a disposable process. Live provider retry remains unverified.
- [#61](https://github.com/JakeGreen2145/UGEVR/issues/61) owns live game runs and profile receipts. Reuse the verified distribution while comparing headset profiles.
- [#40](https://github.com/JakeGreen2145/UGEVR/issues/40) adds [capture correlation](injector-session-protocol.md#stereo-capture-correlation-v1) with offline verification. The existing gameplay distribution predates this metadata.
- [#43](https://github.com/JakeGreen2145/UGEVR/issues/43) has a [D3D11 session owner](openxr-d3d11-session.md) tested with scripted events and WARP. [Loader binding and instance negotiation](openxr-d3d11-instance.md) passed injected dispatch checks. The [managed eye handoff](openxr-d3d11-handoff.md) passed scripted prediction and CPU pixel readback. The [managed render host](openxr-d3d11-host.md) supports optional development packaging outside the game payload. The production DLL passed absolute-path binding and module lifetime checks with a temporary scripted loader on CPU WARP. The [stereo conversion](openxr-stereo.md) passed known-transform checks with all five profile fixtures. Calibration uses the stereo midpoint. D3D11 and D3D12 now require an exact runtime swapchain format before allocation. The [Unity command-buffer scheduler](openxr-d3d11-scheduler.md) passed scripted checks. [Read-only inspection](installed-player-inspection.md) found both scheduling declarations in the Firewatch and Outer Wilds reference players. The [Built-in eye producer](openxr-built-in-eyes.md) passed controlled camera and scheduler checks, including an interrupted right draw and texture replacement between eyes. The controlled owner now allocates targets from the first usable prediction, calibrates and reserves the same Unity domain marker as OpenVR through verified drain. Both reference builds compile it. The [controlled Unity probe](openxr-probe-loader.md) compiled against Unity 2019 references. Its scripted loader rejected stale, swapped, blank and duplicate image fixtures on CPU WARP. Actual Unity execution, render ordering and runtime qualification remain open.
- [#44](https://github.com/JakeGreen2145/UGEVR/issues/44) has [D3D12 transfer and fence lifetime checks](d3d12-transfer.md) under WARP. The [OpenVR submission adapter](openvr-d3d12-submission.md) passed scripted compositor checks. The [OpenXR D3D12 frame adapter](openxr-d3d12-frame.md) passed scripted release and delayed retirement checks. The [D3D12 session owner](openxr-d3d12-session.md) passed event, restart and deferred resource retirement tests. The [D3D12 instance owner](openxr-d3d12-instance.md) retained the loader through deferred fence cleanup in scripted WARP tests. The [Unity D3D12 v7 adapter](unity-d3d12-adapter.md) validated device and direct queue identity, reset and stereo copies with a scripted Unity registry and CPU WARP. The standalone [Unity D3D12 plugin](unity-d3d12-plugin.md) passed scripted DLL load, render callback, reset and retirement checks. The managed scheduler passed production DLL interop, cancellation and stereo readback checks with a scripted Unity surface. Forced unload with pending work retains the module for process lifetime. Live event registration, callback quiescence, resource state synchronization and compositor release remain open.
- [#45](https://github.com/JakeGreen2145/UGEVR/issues/45) rejects stale packets during [paired input admission](gameplay-input.md). Paired gameplay refuses competing Input System gamepads. Automatic handoff and game consumption still need evidence.
- [#52](https://github.com/JakeGreen2145/UGEVR/issues/52) supports [settings ZIP import and export](profile-packages.md) with build matching and separate personal settings. A local rollback receipt restores the previous shared settings after a replacement. Migration and executable activation remain open.

Update this checkpoint after integration. Cite the tested revision or distribution, link the evidence, and distinguish offline contracts, controlled players and shipped-game observations. Preserve failed and unavailable results when summarizing a newer pass.
