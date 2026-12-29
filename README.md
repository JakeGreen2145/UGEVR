# UGEVR

[![Download UGEVR for Windows x64 (ZIP)](https://img.shields.io/badge/Download-Windows%20x64-167447?style=for-the-badge&logo=github)](https://github.com/JakeGreen2145/UGEVR/releases/download/v0.1.0-preview.1/UGEVR-win-x64.zip)

UGEVR adds stereo rendering and head tracking to compatible Windows Unity games. It uses the game's camera to render a different view for each eye, restores the camera, and submits the eye textures to a VR runtime. The game can run without a Unity XR provider.

**Windows x64 &middot; Development preview.** Mono with Direct3D 11 and SteamVR is the most exercised route. Game compatibility varies by build. Physical headset gameplay and comfort remain unverified.

[Latest release](https://github.com/JakeGreen2145/UGEVR/releases/tag/v0.1.0-preview.1) &middot; [User guide](docs/user-guide.md) &middot; [Architecture](docs/architecture.md) &middot; [Developer guide](docs/README.md) &middot; [Test results](docs/software-status.md) &middot; [Roadmap](https://github.com/JakeGreen2145/UGEVR/issues/24) &middot; [MIT license](LICENSE)

![UGEVR Play screen with a sample game, launch profile and comfort settings](docs/images/desktop-play.png)

*Windows desktop app with a fictional game and sample inspection data.*

## Start a session

1. Prepare a compatible VR runtime and back up your saves. Download the Windows x64 ZIP from the [releases page](https://github.com/JakeGreen2145/UGEVR/releases/latest) and extract it outside the game folder.
2. Open `controller/UGEVR.Frontend.exe`. Select a game in **Library** or use **Add game** to pick the Unity player executable.
3. Check **Details** and the launch profile on **Play**. Choose **Launch in VR** to review the plan. Confirm only after checking the executable and proposed file changes.
4. Look for **VR rendering**, then check both eyes and tracking. Exit the game normally and wait for cleanup before moving the package.

The [illustrated guide](docs/user-guide.md) covers profile editing, live controls, preflight failures and recovery. For a read-only check, [inspect a game without launching it](#inspect-a-game-without-launching-it).

## Architecture

![The controller selects a Mono or native IL2CPP path. Graphics adapters transfer stereo frames to OpenVR or OpenXR.](docs/images/architecture.svg)

The [architecture guide](docs/architecture.md) follows a frame from profile selection to GPU retirement. Available combinations depend on the player and package.

## Where to start

| If you're interested in | Read first | Implementation |
| --- | --- | --- |
| Steam Frame standalone | [Prepare and launch a Windows Mono game on SteamOS](docs/steam-frame.md) | [ARM64 launcher](controller/UGEVR.Controller/Frame.cs) and [Proton integration](controller/UGEVR.Controller/FrameProton.cs) |
| OpenVR tracking and stereo submission | [Native frame contract](docs/native-frame-contract.md) | [Unity camera loop](src/Injector.cs) and [render bridge](src/RenderBridge.cpp) |
| Native Direct3D 12 | [Unity adapter](docs/unity-d3d12-adapter.md) and [texture transfer](docs/d3d12-transfer.md) | [GPU copies and fences](src/D3D12Transfer.cpp), [OpenVR](src/OpenVRD3D12Submission.cpp) and [OpenXR](src/UnityD3D12OpenXR.cpp) |
| Runtime object inspection | [Inspect a selected camera and its children](docs/object-authoring.md) | [Object browser](src/AuthoringBrowser.cs) and [desktop selection](frontend/UGEVR.Frontend/ObjectSelection.cs) |
| Lua scripting | [Offline Lua example](sdk/lua/Offline.md) and [injector integration](sdk/lua/Injector.md) | [Pose client](sdk/lua/LuaPose.cs) and [hand tracking example](sdk/examples/lua-hand/follow.lua) |
| Extension SDK | [Pose SDK](sdk/README.md) and [action examples](sdk/examples/actions/README.md) | [Native extension](sdk/examples/native-extension/README.md) and [managed client](sdk/managed/README.md) |

## What works today

- **Gameplay.** Firewatch and Outer Wilds reached gameplay with simulated headsets on specific builds. The [game input adapters](docs/gameplay-input.md) exercised movement, turning and selected interactions. Camera selection, menus and controls vary by game.
- **Rendering.** Controlled Unity players exercised 24 combinations of Mono and IL2CPP, Built-in, URP and HDRP, Direct3D 11 and 12, and OpenVR and OpenXR. Each result covers a particular test player and configuration.
- **Experimental game integrations.** The Ori and PowerWash Simulator probes each submitted 30 accepted stereo pairs. Both still have shutdown issues.
- **Modding.** Camera snapshots are scoped to a selected hierarchy. The [Lua pose example](sdk/examples/lua-hand/README.md) and [tracked attachments](docs/visual-attachment.md) used controlled players and synthetic poses. Integration with retail games is ongoing.

Physical headset gameplay, comfort and sustained 90 FPS remain unverified. A simulator accepting an eye pair does not establish that a headset displayed it. [Known limitations and test conditions](docs/software-status.md) include focus loss, body clipping and shutdown failures.

## Which Unity builds can I launch?

The controller inspects the executable, Unity files and installed loader. A compatible Mono game can use temporary setup or an existing supported installation. Eligible IL2CPP builds can use the [experimental native route](docs/installed-player-inspection.md#experimental-native-il2cpp-sessions) when the package includes `payload-il2cpp`. Desktop IL2CPP launch requests Direct3D 11. A candidate result still requires a successful launch review and runtime checks.

## Inspect a game without launching it

On Windows with the .NET 10 SDK, run these commands from the repository root. Replace the example path with the game's Unity player executable.

```powershell
dotnet build frontend/UGEVR.Frontend -c Release
$ui = '.\frontend\UGEVR.Frontend\bin\Release\net10.0\UGEVR.Frontend.exe'
& $ui inspect 'C:\Games\Example\Example.exe'
```

The [inspector](docs/installed-player-inspection.md) reads files without starting the game or a VR runtime. Check the adapter route, launch eligibility and loader state together. Startup, camera selection and stereo output still need a test run.

## Build and run from source

Use a clean test copy of a game you own. **A copied game can still write to your personal saves.** Back up personal saves and use a separate save profile for testing.

1. [Build a development package](docs/development-distribution.md#build-once-and-package) with PowerShell 7, the .NET 10 SDK, MSVC x64 tools, a Windows SDK and a compatible game's managed Unity assemblies. The repository does not distribute game files.
2. Configure SteamVR and start the game from the [desktop library](docs/console-frontend.md#windows-desktop-library) in the extracted package, the [console launch prompt](docs/console-frontend.md#launch-a-selected-player) or the [packaged controller](docs/development-distribution.md#extracted-session-operation). Choose a fresh session directory outside the game. [Per-launch deployment](docs/session-deployment.md) records which files it owns and restores unchanged files after exit.
3. Use the [console frontend](docs/console-frontend.md) to check readiness, [edit saved settings](docs/console-frontend.md#edit-saved-settings), review live changes, disable VR or request a graceful exit. See [game presets](docs/session-controller.md#test-game-presets) and [calibration](docs/session-controller.md#calibration) before changing rendering or tracking.

Where the game exposes Unity's legacy keyboard input, **F8** toggles VR rendering and **F9** requests recentering.

For longer-lived setups, the [installation manager](docs/persistent-installation.md) supports updates, rollback and removal. [Profiles](docs/profiles.md) store game settings. [Profile packages](docs/profile-packages.md) let you review build-specific settings before import and preserve personal calibration. You can [select resolution scale from a complete flat UEVR config](docs/uevr-profile-conversion.md) into a settings package. Follow the [reporting guide](CONTRIBUTING.md#report-a-compatibility-problem) when sharing results.

## Development and validation

See [Contributing](CONTRIBUTING.md) for checks you can run without a game, headset or SteamVR. The [developer guide](docs/README.md) groups the build instructions, architecture notes, SDK examples and test records by task.

## License

Jake Green's original UGEVR code and documentation are available under the [MIT license](LICENSE). Include the copyright and permission notice when redistributing copies or substantial portions. [Third-party components](THIRD_PARTY_NOTICES.md) retain their own terms.

## Prior work and dependencies

The project draws on [UUVR](https://github.com/Raicuparta/uuvr), [UnityVRMod](https://github.com/NewUnityModder/UnityVRMod), [VRGIN](https://github.com/Eusth/VRGIN) and [Valve's Unity rendering sample](https://github.com/ValveSoftware/openvr/blob/0924064316de3effbcd1acf1e309182a2deb1c05/samples/unity_teleport_sample/Assets/SteamVR/Scripts/SteamVR_Render.cs). See [source provenance](docs/wayfinder/source-provenance.md) for the UEVR research and [third-party notices](THIRD_PARTY_NOTICES.md) for dependencies and licenses.
