# UGEVR

A proof-of-concept VR injector for Unity games. UGEVR renders the game's camera once per eye, applies headset tracking, and submits the resulting D3D11 textures directly to SteamVR.

The prototype uses Unity's ordinary camera and texture APIs without requiring Unity XR providers. Selected game presets enable compatibility behavior for the tested builds.

The [console frontend](docs/console-frontend.md) inspects a player, displays session readiness and offers confirmed disable, graceful exit and [explicit launch retry](docs/console-frontend.md#retry-a-completed-launch). Use [frontend profile review](docs/console-frontend.md#review-saved-settings) or the [controller commands](docs/profiles.md#review-and-apply-saved-changes) to review saved changes against a running session. [Profile packages](docs/profile-packages.md) transfer build-specific shared settings between stores. [Local support exports](docs/support-bundle.md) let you review selected diagnostic summaries before writing a ZIP.

See [gameplay input](docs/gameplay-input.md) for optional paired controller mappings without a diagnostic time limit.

## Validation

See the [software status and remaining work](docs/software-status.md) for the current evidence by game, simulated headset and runtime. Software development continues with simulated validation. Physical acceptance is deferred.

The development package includes the console frontend and a separate [persistent installation manager](docs/persistent-installation.md). Per-launch deployment remains the default.

For development, start with [offline failure replay and single-game smoke tests](docs/simulator-feedback.md). Reserve the full six-launch regression for release candidates and significant changes to shared runtime behavior.

Firewatch passed the [five-profile simulated gameplay matrix](docs/simulator-feedback.md#firewatch-five-profile-software-matrix-2026-12-18) on distribution `795ad9e`. Outer Wilds passed [simulated Index gameplay and shutdown](docs/simulator-feedback.md#outer-wilds-ordered-shutdown-separate-package) on a separate `d0e1882` package with ordered shutdown enabled. Four profiles remain pending. See [software status](docs/software-status.md) for current coverage and limits.

The [shared-package smoke checks](docs/simulated-openvr-regression.md#firewatch-renderer-restoration-and-pause-2026-12-17) verified all 26 deployed files in both running games against the same archive. Firewatch passed seven stereo checkpoints including pause and resume. Outer Wilds passed five including tracking recovery and campfire interaction. These simulator results leave the [physical gameplay gate](https://github.com/JakeGreen2145/UGEVR/issues/30) open.

The [December 2026 simulated OpenVR regression](docs/simulated-openvr-regression.md#overlay-position-reads-2026-12-17) verified 220 stereo pairs across three fresh launches each of Firewatch and Outer Wilds on the same development archive. The [simulated hands](docs/simulated-openvr-regression.md#simulated-hands) use SteamVR with a local test driver. Outer Wilds used the [full-view fade setting](docs/session-controller.md#experimental-rendering-presets) and an [opt-in workaround](docs/session-controller.md#test-game-presets) for a game exception on return to title. Firewatch body clipping, intermittent focus loss and SteamVR shutdown timeouts remain open. Neither game sustained 90 Hz. Physical gameplay remains unverified.

The same plugin binary rendered the 3D title scenes of two originally non-VR games:

| Game | Unity version | Runtime |
| --- | --- | --- |
| Firewatch | 2017.4.40f1 | Mono CLR 2 |
| Outer Wilds | 2019.4.39f1 | Mono CLR 4 |

Both final runs exceeded 16,000 successful paired eye submissions. Fourteen tracking checks passed across the two games, covering translation, yaw, pitch, roll and reset. The checks compared an independent OpenVR client's pose matrices against the injected eye transforms, verified 64 mm eye separation, and checked that the game camera was restored after rendering. Outer Wilds' title camera also moved independently while the injected views followed it.

**These tests used a simulated SteamVR headset.** They establish a working software path and promise for generalization, not universal compatibility. [Validation metrics](docs/validation.json) contain the recorded checks. Raw captures and machine-specific evidence are kept outside the public repository.

An additional Steam Frame transport probe streamed Firewatch and Outer Wilds using the same development distribution. Both games reached paired eye submission, Windows SteamVR identified the launched game as its renderer, and headset runtime screenshots showed game scenes. A distinctive synthetic pose applied on the headset reached Windows with matching pose matrices. This validates the wireless runtime path; it does not validate physical sensor tracking, lens output, comfort or sustained gameplay.

Later automated probes used explicitly enabled owned public InputSystem and Rewired controllers. Outer Wilds responded to ordinary Wake, movement, look, marshmallow roasting and B/Cancel exit. Firewatch responded to movement, turning, pitch and backpack pickup, which opened the elevator doors. Public movement/look readbacks matched the owned controller to original game actions. An opt-in local-pose restoration experiment passed three previously failing roasting-state comparisons in a fresh Outer Wilds run. Its default remains unchanged. Headset UI readability, broader restoration coverage and the accepted three-to-five-minute gameplay gate remain open. No physical gameplay run has qualified. See the [physical probe results](docs/physical-probes.md).

## Current scope

- Windows x64, Unity Mono, Direct3D 11 and OpenVR through SteamVR.
- Separate eye render textures, runtime eye offsets and asymmetric projection bounds.
- Tracking relative to the game's camera, with camera state restored after rendering.
- F8 toggles rendering and F9 recenters when the game's legacy keyboard API is available.

[Controlled Unity players](docs/simulator-feedback.md#standalone-built-in-camera-stack) exercise selected Built-in and URP camera stacks and HDRP eye histories. These results apply to those fixtures. The [OpenXR frame controller](docs/openxr-frame.md) and [D3D11 transfer](docs/openxr-d3d11-transfer.md) run together under [scripted OpenXR dispatch](docs/openxr-d3d11-frame.md). [OpenXR session events](docs/openxr-d3d11-session.md) and [D3D12 transfers](docs/d3d12-transfer.md) have separate offline checks. The [managed OpenXR handoff](docs/openxr-d3d11-handoff.md) and [OpenVR D3D12 submission adapter](docs/openvr-d3d12-submission.md) have passed scripted tests with CPU rendering. The [OpenXR host](docs/openxr-d3d11-host.md) is an optional development artifact outside the game payload. The shipping route still uses D3D11 and OpenVR.

IL2CPP injection, D3D12, Vulkan and general motion-controller support remain outside the verified game path. The opt-in input and screen UI adapters are experimental. Rendering the desktop view and both eyes adds cost. Temporal effects and game callbacks may require adaptation.

## Wayfinder

The next target is UEVR-equivalent capabilities for Unity, delivered in stages. The [feature target](docs/wayfinder/feature-target.md) indexes 149 source-audited entries with Unity outcomes, existing gaps, acceptance criteria and decision links. Entries include overlapping facets and documented claims; they are not 149 independently runtime-validated features.

The published [UGEVR: full Unity VR injector capability target with staged delivery](https://github.com/JakeGreen2145/UGEVR/issues/24) guides implementation. It contains the accepted subsystem contracts, 98 user stories, staged gates and confirmed testing boundaries. The [coverage appendix](docs/wayfinder/spec-coverage.md) accounts for every audited target.

The [decomposition](docs/wayfinder/decomposition.md) groups the target into subsystems and delivery stages. The completed [Wayfinder map](https://github.com/JakeGreen2145/UGEVR/issues/1) indexes the decisions behind the specification. [Source provenance](docs/wayfinder/source-provenance.md) records the pinned UEVR revisions and SDK evidence limits. Publication completes the plan; physical gameplay and the later capability target remain implementation work.

## Implementation progress

The first S1 wave adds a [standalone session controller](docs/session-controller.md), [reversible deployment](docs/session-deployment.md), a [checked native frame contract](docs/native-frame-contract.md) and [managed tracking/session state](docs/injector-session-protocol.md). These changes have controlled tests and clean builds against Firewatch and Outer Wilds assemblies. The updated code has not yet passed same-binary physical gameplay in those games.

To try the [experimental rendering presets](docs/session-controller.md#experimental-rendering-presets), append `--render-preset slice-copy-tilt-fov-v1 --render-scale 1.25` for Firewatch or `--render-preset slice-flush-tilt-v1 --render-scale 0.75` for Outer Wilds. Both retain game pitch and roll. Omit the preset to use the normal plugin settings. Neither preset enables input experiments or image capture.

The [root-panel clipping experiment](docs/ui-panel-clipping-experiment.md) adds explicit clipping around an isolated UI render for inspected standard Unity UI components. It is disabled by default. Managed admission and cleanup checks pass, but native cropping, retained HUD content and restored desktop pixels remain unvalidated.

[Development distribution packaging](docs/development-distribution.md) builds one injector and native bridge with the controller, deployment scripts and YAML provenance. Frame Testbench remains separate; its [Add separate UGEVR session client and bounded streamed-test orchestration](https://github.com/JakeGreen2145/frame-testbench/pull/1) draft contains the external test client and an experimental Steam CEF connection provider. Owned stream connection, dashboard dismissal and disconnection have been exercised on the physical headset. Gameplay input and the full physical gate remain incomplete.

## Build

Requirements are a .NET SDK, Visual Studio C++ x64 build tools, a Windows 10 SDK, and the managed assemblies from a compatible Unity Mono game. The independent pose reader targets .NET 10.

```powershell
.\scripts\Fetch-Dependencies.ps1
.\scripts\Build-Prototype.ps1 -GameManaged 'C:\Games\Game\Game_Data\Managed'
```

The script discovers MSVC and the Windows SDK. Optional `-CompilerRoot`, `-SdkRoot` and `-SdkVersion` parameters select a specific toolchain. The managed plugin targets .NET 3.5 and compiles against the game's Unity assemblies. Those game assemblies are not distributed here.

## Install and launch

Install into an unmodded test copy of a supported game:

```powershell
.\scripts\Install-Prototype.ps1 -GameRoot 'C:\Games\Game-Test'
.\scripts\Launch-Prototype.ps1 -GameExe 'C:\Games\Game-Test\Game.exe'
```

Start the headset's normal SteamVR PC connection before launching. The launcher requests D3D11. For a Steam copy that needs its application ID, pass `-SteamAppId` to the launcher. The tested Outer Wilds copy needed `-SteamAppId 753640`.

The installer refuses an existing `winhttp.dll` loader. It sets BepInEx's `HideManagerGameObject` option to true, which fixed an observed failure where Outer Wilds initialized plugins but never ticked them. Existing game controls remain available. Use the desktop window for menus when the UI does not appear in VR.

The installer adds BepInEx, Doorstop and the injector files to the test copy. Keeping a separate copy makes removal straightforward.

## How rendering works

BepInEx loads the managed plugin. For each frame, the plugin selects the game camera, samples the headset pose, combines it with the game camera's transform, and renders both eyes. A native bridge uses Unity render-thread callbacks for OpenVR's GPU-touching frame wait and texture submission.

The current producer waits for explicit native callback acknowledgments before consuming a pose or reusing frame state. It retains eye targets on disable because a CPU reference-drain acknowledgment does not prove GPU completion. The initial conservative flow spans engine frames and needs runtime latency/performance measurement. The earlier baseline used native texture queries for synchronization; acquiring current textures after rendering fixed black output during that development. Vertical texture bounds correct the intended D3D11 orientation, which still needs validation in the updated physical path. The bridge leaves frame handoff to the next `WaitGetPoses` call rather than handing off before Unity's desktop `Present`.

## Repeat the simulated tracking test

The diagnostic driver publishes file-controlled poses through SteamVR's server-driver API. It is a simulated HMD, not a physical tracker.

```powershell
dotnet build .\diagnostics\VRProbe\VRProbe.csproj -c Release
.\diagnostics\test-hmd-driver\build.ps1
# With SteamVR closed, in a dedicated PowerShell window
.\scripts\Use-IsolatedTestHeadset.ps1
Start-Process "$env:VR_OVERRIDE\bin\win64\vrmonitor.exe" -WindowStyle Hidden
# Once SteamVR starts, verify valid tracking and serial unityvr-diagnostic-simulated-hmd-001
.\diagnostics\VRProbe\bin\Release\net10.0\VRProbe.exe
```

Set `Diagnostics.CaptureImages=true` explicitly in the plugin configuration before launching. If using the session controller, pass its session directory to the tracking script. Capture records now include the applied eye transforms, scale, origin and frame identity; the independent runtime probe records full eye transforms. Image statistics alone do not establish valid stereo.

Launch the controller or prepared game from that same shell so it inherits the isolated OpenVR paths. Once the scene is visible, run the following commands.

```powershell
.\scripts\Test-SimulatedTracking.ps1 -GameRoot 'C:\Games\Game-Test' -OutputName 'game-test' -RequireStereoDumps
python .\diagnostics\verify_captures.py game-test
# For a separate controller run with --render-scale 0.75 and native dumps enabled
$session = '.\evidence\example-session'
.\scripts\Test-SimulatedTracking.ps1 -GameRoot 'C:\Games\Game-Test' -OutputName 'session-sweep' -SessionDirectory $session -RequireStereoDumps
python .\diagnostics\verify_captures.py session-sweep --session-dir $session --render-scale 0.75 --check-stereo-submission
```

For `--session-dir`, save the controller's active launch output as `receipt.yaml` in the session directory. The verifier requires PyYAML, checks the focus and renderer process IDs from each probe against that receipt, compares the numeric capture JSON files byte for byte and reads the original images from the session. Add `--check-render-view` when `[Rendering] RefineEyeView = true` to check the pre-render view and transform separately.

The tracking script restores the original pose file on exit. With a session directory it also requires SteamVR focus and renderer IDs to match the injector process before each request. The verifier checks the requested pose against OpenVR before comparing the injected eyes. It requires Python assertions enabled, NumPy and Pillow. Results and settings backups go into the ignored `evidence` folder.

To request another capture, create an empty `capture-request` file in the session's `UnityVR-evidence` directory (under the game directory for standalone runs). While the background PNG writer is busy, one request can remain pending. Wait for a new `capture-<frame>.json` with a numeric frame before reading the PNGs. The diagnostics JSON can appear earlier. A write failure logs `CAPTURE_WRITE_FAILED` and leaves no completion receipt. Wait separately for compositor dumps when comparing submissions.

Use `--check-left-submission` for older captures containing only the left dump. The stereo check compares both Unity images with the native textures and decodes both asynchronous SteamVR mirrors. Add `--check-early-pose` for a continuous run with `[Rendering] EarlyPose = true`. The [regression notes](docs/simulated-openvr-regression.md) describe the test settings and limits.

After stopping the game through the controller, quit the simulator from the same dedicated shell. The isolated setup writes its own registry and settings under `evidence` and makes no persistent driver registration. It sets `steamvr.neverKillProcesses` so SteamVR leaves game shutdown to the controller.

```powershell
.\scripts\Stop-IsolatedTestHeadset.ps1
```

The script checks the server and monitor against the isolated logs, verifies simulator identity and requires zero scene focus. It waits for a graceful exit and reports any remaining SteamVR processes. The default wait allows 45 seconds for the server and five more for the monitor. If it fails, inspect the test logs before switching to a physical headset. Close the dedicated shell when finished.

If the isolated server log shows repeated `Failed Watchdog timeout in thread server_main quitall` failures, use these commands in a fresh dedicated shell. The first command also launches the monitor. Skip the separate `Start-Process` step above.

```powershell
.\scripts\Use-IsolatedTestHeadset.ps1 -SimulateHands -StartMonitorWithSlowShutdown
# Verify the simulated headset, run the game, then stop it through the controller.
.\scripts\Stop-IsolatedTestHeadset.ps1 -ServerTimeoutSeconds 90
```

This diagnostic workaround sets `STEAMVR_DISABLE_THREAD_WATCHDOGS=1` only for the test monitor and its children. It can suppress thread hang detection throughout that runtime session. Keep it limited to attended simulator tests. The stop script retains an independent timeout and requires a graceful server log entry. A longer timeout alone cannot prevent a server watchdog abort. See the [shutdown measurements](docs/simulated-openvr-regression.md#isolated-steamvr-shutdown).

For unattended tests, pass `-RecoverOrphanedMonitor` on the initial stop request to permit cleanup after a confirmed SteamVR quit watchdog failure. This can terminate the original test monitor only after the server exits and the compositor is gone. A warning and `GracefulExit=False` distinguish recovery from success. The default command leaves a stranded monitor untouched.

Rebuild the diagnostic driver after moving the repository because its pose-file path is generated at build time.

## Prior work and dependencies

Research included [UUVR](https://github.com/Raicuparta/uuvr), [UnityVRMod](https://github.com/NewUnityModder/UnityVRMod) and [VRGIN](https://github.com/Eusth/VRGIN). Their source helped identify possible mechanisms and failure modes. The local tests above establish this prototype's result. Their project implementations are not included in this repository.

The rendering synchronization follows [Valve's Unity sample](https://github.com/ValveSoftware/openvr/blob/0924064316de3effbcd1acf1e309182a2deb1c05/samples/unity_teleport_sample/Assets/SteamVR/Scripts/SteamVR_Render.cs). BepInEx's manager behavior is discussed in [issue 1393](https://github.com/BepInEx/BepInEx/issues/1393). The suggested `MonoBehaviour..cctor` workaround crashed in the tested Outer Wilds build; the prototype uses manager hiding instead.

OpenVR SDK files are pinned to the commit in `vendor/OpenVR-commit.txt`. BepInEx is pinned to 5.4.23.5. See [third-party notices](THIRD_PARTY_NOTICES.md) for sources and upstream licenses.
