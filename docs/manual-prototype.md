# Manual prototype for a standalone Mono game

Use this guide for a standalone test copy.
For normal development sessions, start with the [development distribution](development-distribution.md)
and [reversible deployment](session-deployment.md). Run the commands below from the repository root.

A separate game copy may still use the same saves as your regular installation.
Back up your saves before testing.

## Build

Requirements are a .NET SDK, Visual Studio C++ x64 build tools, a Windows 10 SDK, and the managed assemblies from a compatible Unity Mono game.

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
