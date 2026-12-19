# UGEVR

UGEVR adds stereoscopic rendering and head tracking to flat-screen Unity games. It renders a view for each eye using the game's own camera. The game does not need a Unity XR provider.

**Development preview for Windows x64.** The working game path uses Unity Mono, Direct3D 11 and OpenVR through SteamVR. Firewatch and Outer Wilds have reached gameplay with simulated headsets. Physical gameplay, comfort and sustained 90 Hz remain unverified.

[Software status](docs/software-status.md) · [Feature evidence](docs/software-coverage.md) · [Contributor build](docs/contributor-build.md) · [Validation queue](tools/validation_queue/USAGE.md) · [Build and package](docs/development-distribution.md) · [Session controller](docs/session-controller.md) · [Roadmap](https://github.com/JakeGreen2145/UGEVR/issues/24)

## What works today

**The simulated gameplay passes below still count for the tested builds.** The [driver audit](docs/driver-isolation-audit.md) found both the simulator and SlimeVR in all ten sessions. The audit alone does not require a repeat matrix. Retest affected scenarios when the software changes. Simulated SteamVR clients are [eligible for individual admission](docs/software-status.md#headset-coverage). The [latest boot](docs/isolated-boot-check.md#isolated-boot-at-7798e8c) shut down gracefully, but the controller-binding process IDs disagreed during cleanup.

The five simulation profiles are Quest 3, Quest 2, Quest 3S, Valve Index and Steam Frame. Each result applies to the tested game build, injector package and scripted route. It does not qualify a newer package or the corresponding physical headset.

| Game and Unity version | Historical gameplay checks | Evidence |
| --- | --- | --- |
| Firewatch · 2017.4.40f1 | **5 of 5** profiles | [Package `795ad9e`](docs/simulator-feedback.md#firewatch-five-profile-software-matrix-2026-12-18) passed 25 stereo checkpoints across the five runs. |
| Outer Wilds · 2019.4.39f1 | **5 of 5** profiles | [Package `d0e1882`](docs/simulator-feedback.md#outer-wilds-ordered-shutdown-separate-package) passed [25 stereo checkpoints](docs/software-status.md#headset-coverage) with ordered shutdown enabled and disposable saves on every run. |

The injector combines tracked poses with the selected game camera, applies per-eye offsets and asymmetric projections, and restores the camera after rendering. A [native render bridge](docs/native-frame-contract.md) coordinates pose waits and texture submission with Unity's render thread.

[Optional input adapters](docs/gameplay-input.md) have exercised movement, turning and selected interactions in both games. In a separate [headless Unity roomscale test](diagnostics/UnityRoomscale/Validation.md#controlled-result-at-f2693d6), the local character stopped at a closed door and stayed put when it opened. A [second headless test](diagnostics/UnityHeadContact/Validation.md#controlled-result-at-1abfc85) verified head contact and the requested fade opacity. Visible fading and roomscale in either game remain unverified. Controls, menus and effects still depend on the game. Known issues include Firewatch body clipping, intermittent focus loss and SteamVR shutdown timeouts. See the [earlier OpenVR experiments](docs/openvr-experiments.md) for tracking, input and wireless transport results.

## Inspect a game without launching it

On Windows with the .NET 10 SDK, run these commands from the repository root. Replace the example path with the game's Unity player executable.

```powershell
dotnet build frontend/UGEVR.Frontend -c Release
$ui = '.\frontend\UGEVR.Frontend\bin\Release\net10.0\UGEVR.Frontend.exe'
& $ui inspect 'C:\Games\Example\Example.exe'
```

The [inspector](docs/installed-player-inspection.md) reads files without starting the game or a VR runtime. `mono_candidate` means the player meets the file checks for the current route. Startup, camera selection and stereo output still need a test run.

## Run a development session

Use a clean test copy of a game you own. **A copied game can still write to your personal saves.** Keep personal saves separate and use the [disposable save workflow](docs/simulator-feedback.md#named-headset-gameplay) for automated gameplay.

1. [Build a development package](docs/development-distribution.md#build-once-and-package) with PowerShell 7, the .NET 10 SDK, MSVC x64 tools, a Windows SDK and a compatible game's managed Unity assemblies. The repository does not distribute game files.
2. Configure SteamVR and start the game through the [console launch prompt](docs/console-frontend.md#launch-a-selected-player) or [packaged controller](docs/development-distribution.md#extracted-session-operation). Choose a fresh session directory outside the game. [Per-launch deployment](docs/session-deployment.md) records which files it owns and restores unchanged files after exit.
3. Use the [console frontend](docs/console-frontend.md) to check readiness, [edit saved settings](docs/console-frontend.md#edit-saved-settings), review live changes, disable VR or request a graceful exit. See [game presets](docs/session-controller.md#test-game-presets) and [calibration](docs/session-controller.md#calibration) before changing rendering or tracking.

Where the game exposes Unity's legacy keyboard input, **F8** toggles VR rendering and **F9** requests recentering.

For longer-lived setups, the [installation manager](docs/persistent-installation.md) supports updates, rollback and removal. [Profiles](docs/profiles.md) store game settings. [Profile packages](docs/profile-packages.md) let you review build-specific settings before import and preserve personal calibration. You can [select resolution scale from a complete flat UEVR config](docs/uevr-profile-conversion.md) into a settings package. [Support bundles](docs/support-bundle.md) let you preview diagnostic summaries before exporting a local ZIP.

## Experimental work

| Area | Current evidence | Remaining work |
| --- | --- | --- |
| Unity rendering | [Controlled Unity 2019 players](docs/compatibility-matrix.md) exercised Built-in, URP 7 and HDRP 7 with Mono, D3D11 and OpenVR. | Verify additional games, engine versions and render pipelines. |
| Windows IL2CPP | [Offline inspection](docs/il2cpp-admission.md) checks 21 interop signatures for missing methods and throwing stubs. A [BepInEx 6 plugin](diagnostics/Il2CppHosted/validation.md#controlled-result-at-2e913cd) read 40 consecutive camera samples from a copy of a prebuilt test player. A [separate cooperative player](diagnostics/UnityIl2CppStereo/README.md) rendered eight D3D11 pairs with a scripted OpenXR loader. A [staged BepInEx 6 stereo plugin](diagnostics/Il2CppHostedStereo/active.md) also rendered eight verified pairs on a prebuilt chart fixture and restored the desktop camera. [Controller-managed sessions](diagnostics/Il2CppHostedStereo/session.md) passed both normal completion and an early stop. With the [receiver](diagnostics/Il2CppHostedStereo/receiver.md) enabled at startup, the controller also attached to the running chart and detached after one verified pair without closing it. | Qualify existing games and external runtimes. |
| OpenXR | A [Unity 2019 D3D11 player](docs/openxr-probe-loader.md) passed baseline rendering, focus loss, session restart and eye target replacement with a scripted loader. The [packaged Mono injector](docs/openxr-d3d11-host.md#standalone-injector-startup) selected the main camera and verified eight stereo pairs through shutdown. A [scripted origin change](tests/OpenXRPose/Validation.md#controlled-result-at-10975de) produced one SDK pose callback per pair across two generations. In a separate scripted run, it replaced a lost session once and stopped on the second loss. The [sRGB conversion](docs/openxr-d3d11-transfer.md#linear-scene-to-srgb) fixture passed all eight expected Linear and Gamma outcomes on a scripted loader. | Verify game integration and at least two real OpenXR runtime families. |
| Desktop spectator | [Left or right eye output](docs/spectator.md) is opt-in through the plugin or a [saved profile](docs/profiles.md#saved-spectator-output). An [earlier controlled Unity build](diagnostics/UnitySpectator/README.md) passed 12 backbuffer readbacks. | Verify color, orientation and usable desktop controls in game. |
| Object browsing | The [desktop selector](docs/object-authoring.md#select-a-camera-object-from-the-desktop) saved a unique [Unity camera selection](diagnostics/UnityCameraSelection/README.md) and refused duplicates. The controller [resolves stored rules and calibration](docs/visual-attachment.md#resolve-an-offline-snapshot) against a pinned selector. A [Unity fixture](diagnostics/UnityAttachment/README.md) verified motion and restoration on an approved mesh using directly supplied offsets. The path from saved offsets to rendering has passed offline checks. [One-shot camera operations](docs/authoring-operations.md) passed in a controlled Unity player and remain inactive in games. | Verify camera snapshots in game and extend approved scene coverage. |
| Extension SDK | The [opt-in OpenVR pose host](sdk/README.md#opt-in-openvr-publication) delivered four synthetic callbacks through the shipping DLL in a [Unity Mono player](diagnostics/UnityPoseHost/README.md). An [approved Lua client](diagnostics/UnityLuaPose/Validation.md) processed synthetic poses in a headless Mono player. The run verified profile-local settings, rejection of stale approvals and cleanup. | Verify pose delivery in games. |
| Action SDK | The [desktop example](sdk/examples/actions/README.md) delivered synthetic gameplay input to native and managed clients. It checks the selected binding, expires reads when the callback returns and reports cancellation separately. The [Lua example](sdk/lua/Actions.md) rechecks approval before every callback. The [feedback host](docs/openxr-local-player.md#consume-feedback-with-a-software-host) uses simulated outputs only. | Verify the [cooperative OpenXR bridge](sdk/local/README.md) in a running player. |
| Direct3D 12 | A [Unity 2019 player](diagnostics/UnityV5Camera/Validation.md) rendered three camera pairs with scripted OpenXR. All 8,192 pixels per eye matched on each pair. A [separate scripted run](diagnostics/UnityV5Transport/Validation.md#controlled-issuer-result-at-746c820) completed 48 stereo pairs, restored the desktop camera and drained the session. | Verify sustained game rendering and submission to an external compositor. |

OpenXR and D3D12 are outside the default game path. The [Unity 2019 registry](diagnostics/UnityD3D12/README.md) exposed only the v5 graphics interface. The separate [v7 plugin](docs/unity-d3d12-plugin.md) has scripted OpenVR and OpenXR coverage on CPU WARP. OpenVR compositor release remains unverified.

The [compatibility matrix](docs/compatibility-matrix.md) tracks 24 combinations of scripting backend, pipeline, graphics API and VR runtime. Three have controlled player evidence. The [ZIP readiness report](docs/release-readiness.md) checks an exact archive against supplied stack replays and explains where evidence is missing or no longer applies.

## Development and validation

To build without a game installation, [package a private release candidate](docs/release-candidate.md) from the contributor build. Use `-IncludeFrontend` on the contributor build to bundle the console with its matching controller. The detached check inspects a synthetic player, deploys the package and verifies that rollback restores every original file. It never launches the player. See [PR validation](docs/agents/pr-validation.md) for review roles and evidence requirements.

Start with [offline replay and focused checks](docs/simulator-feedback.md#incremental-edits). Use a single-game smoke test for a changed route and the [full simulated regression](docs/simulated-openvr-regression.md) for release candidates or substantial shared runtime changes. The [manual prototype guide](docs/manual-prototype.md) covers direct installation, isolated SteamVR setup, pose sweeps, image comparison and shutdown.

[Issue #24](https://github.com/JakeGreen2145/UGEVR/issues/24) defines the staged goal of bringing UEVR-style capabilities to Unity. The [implementation map](docs/wayfinder/decomposition.md) covers gameplay, engine and runtime compatibility, controller interaction, UI, object inspection, attachments, scripting and release performance. The [feature target](docs/wayfinder/feature-target.md) describes expected behavior and acceptance criteria. The [coverage audit](docs/wayfinder/spec-coverage.md) maps requirements to that work. Physical acceptance is deferred and tracked [separately](docs/physical-probes.md).

## Prior work and dependencies

The project draws on [UUVR](https://github.com/Raicuparta/uuvr), [UnityVRMod](https://github.com/NewUnityModder/UnityVRMod), [VRGIN](https://github.com/Eusth/VRGIN) and [Valve's Unity rendering sample](https://github.com/ValveSoftware/openvr/blob/0924064316de3effbcd1acf1e309182a2deb1c05/samples/unity_teleport_sample/Assets/SteamVR/Scripts/SteamVR_Render.cs). See [source provenance](docs/wayfinder/source-provenance.md) for the UEVR research and [third-party notices](THIRD_PARTY_NOTICES.md) for dependencies and licenses.
