# Manual prototype and tracking tests

Use this guide for a standalone test copy or an isolated tracking experiment.
For normal development sessions, start with the [development distribution](development-distribution.md)
and [reversible deployment](session-deployment.md). Run the commands below from the repository root.

A separate game copy may still use the same saves as your regular installation.
Keep personal saves out of automated tests. Follow the [simulator workflow](simulator-feedback.md)
for the disposable save checks used by automated gameplay.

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

## Base camera motion

Standalone OpenVR launches read the following optional settings from `BepInEx/config/dev.codex.unityvrinjector.cfg` at startup. Controller sessions ignore the BepInEx values and use [saved profile settings](profiles.md#base-camera-motion) instead. All four default to zero.

```ini
[Tracking]
BaseXHalfLifeMs = 0
BaseYHalfLifeMs = 100
BaseZHalfLifeMs = 0
BaseYawHalfLifeMs = 0
```

This example smooths only vertical game-camera motion. For each world position axis or heading, use 0 to follow immediately, -1 to freeze at the first sample, or 1 through 10000 for the time in milliseconds to cover half the remaining distance to a fixed target. Heading follows the shortest arc. The existing pitch and roll setting still applies.

The two eyes share a filtered base. Calibration, live head motion and eye separation are applied afterward. Camera replacement, tracking interruption or a new render generation resets the filter. A frozen camera can separate the viewpoint from the player as the game moves. Set the affected values to zero and restart to restore normal motion.

When enabled, capture records include `rawBasePosition` and `rawBaseRotation` alongside the filtered base used to compose the eyes. The camera restoration check uses the original transform. Known-transform checks exercise this order offline. Game-specific behavior and comfort remain unverified.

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

Use `--check-left-submission` for older captures containing only the left dump. The stereo check compares both Unity images with the native textures and decodes both asynchronous SteamVR mirrors. Add `--check-early-pose` for a continuous run with `[Rendering] EarlyPose = true`. The [regression notes](simulated-openvr-regression.md) describe the test settings and limits.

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

This diagnostic workaround sets `STEAMVR_DISABLE_THREAD_WATCHDOGS=1` only for the test monitor and its children. It can suppress thread hang detection throughout that runtime session. Keep it limited to attended simulator tests. The stop script retains an independent timeout and requires a graceful server log entry. A longer timeout alone cannot prevent a server watchdog abort. See the [shutdown measurements](simulated-openvr-regression.md#isolated-steamvr-shutdown).

For unattended tests, pass `-RecoverOrphanedMonitor` on the initial stop request to permit cleanup after a confirmed SteamVR quit watchdog failure. This can terminate the original test monitor only after the server exits and the compositor is gone. A warning and `GracefulExit=False` distinguish recovery from success. The default command leaves a stranded monitor untouched.

Rebuild the diagnostic driver after moving the repository because its pose-file path is generated at build time.
