# Steam Frame standalone preview

The Linux ARM64 controller starts the Windows x64 Mono player locally through Steam's ARM64 Proton, FEX and DXVK. It uses the headset's OpenVR runtime. No PC streaming or system .NET installation is required.

## On SteamOS

Extract the archive in a private folder. Start SteamVR and use a terminal in the same SteamOS session. Choose the Windows depot of a compatible Mono game. The workspace must be new, with enough free space for a second copy and a Proton prefix.

```sh
tar -xzf ugevr-frame.tar.gz
./ugevr/UGEVR.Controller frame prepare --exe "$HOME/games/Firewatch/Firewatch.exe" --steam-app-id 383870 --workspace "$HOME/firewatch-vr"
./ugevr/UGEVR.Controller frame run --workspace "$HOME/firewatch-vr"
```

Preparation checks the selected player, copies it to the workspace and adds the loader there. Repeat `frame run` to reuse the copy. The prefix is private to the workspace. Steam services, cloud saves and game-specific external paths can still reach personal data. Use a test account or disposable saves for validation.

Over SSH, launch from the extracted folder through the SteamOS user session so the game can reach Gamescope. Put the headset on and close the Steam dashboard. The injector waits up to 60 seconds for the first valid pose. After tracking begins, a loss lasting five seconds pauses VR until an explicit retry with F8.

```sh
systemd-run --user --wait --pipe --collect "$PWD/ugevr/UGEVR.Controller" frame run --workspace "$HOME/firewatch-vr"
```

If discovery is ambiguous, pass `--steam-root`, `--proton` and `--runtime` directories to `frame run`. Frame uses Proton 11.0 (ARM64) with SteamLinuxRuntime_4-arm64. The override for winhttp is confined to the child process. No Steam launch option or Wine registry edit is needed.

The default per-axis scale is 0.5. Adjust with `--render-scale`. Game input is opt-in. For the recognized Firewatch build, add `--game-preset firewatch-v1` to enable its paired input settings. Exit through the game. The controller waits for Proton and reports whether it observed active stereo. Each run records player.log and injector-status.yaml in a fresh sessions directory. Exit 3 means it could not verify rendering or the heartbeat failed validation. Stereo submission alone does not verify lens output or comfort.

## Screen UI on Unity 6 HDRP

For a D3D11 game such as Escape Simulator 2, try the experimental compositor HUD. After the first run, exit the game and edit `game/BepInEx/config/dev.codex.unityvrinjector.cfg` in the prepared workspace. Set `FrameCompositorHud = true` under the existing `[UI]` section and restart. This option defaults to false and requires a standalone Frame session with Unity 6 HDRP.

The injector draws the screen overlay once at the game's desktop resolution and shows it on a head-relative SteamVR panel. The two eyes still render the 3D world separately. The panel replaces canvas borrowing and has no separate pointer input. Use the game's usual controls. OpenVR compositor captures include the panel, while raw eye textures omit it.

With `SuppressRedundantDesktopRender = true` under `[Rendering]`, the injector can also skip the selected HDRP camera's next automatic desktop draw after a successful stereo pair. The desktop image may freeze. Set this option to false if the game depends on that draw. To restore the original UI path, turn off `FrameCompositorHud` and restart.

For Escape Simulator 2, start with 1280×720, fixed 100% internal resolution, automatic quality reduction off and `--render-scale 0.45`. Turn off temporal anti-aliasing, motion blur, screen space reflections, ambient occlusion, shadows, bloom and volumetric effects. Increase the eye scale for sharper world detail. Check `FRAME_HUD` and `FRAME_TIME_BASELINE` in the session log after the scene has settled. Compare `vr_pairs_fps` over at least 512 pairs in the same scene, excluding loading screens.

## Package on the coding machine

Build the standard Mono development distribution using PowerShell 7, then run the bundler with Python 3.12 and the .NET 10 SDK.

```powershell
./scripts/Fetch-Dependencies.ps1
./scripts/Package-DevelopmentDistribution.ps1 -Destination ./dist/dev -GameManaged $env:UGEVR_GAME_MANAGED -DisableBepInExDiskLog
python scripts/package_frame.py dist/dev dist/ugevr-frame.tar.gz
```

Transfer only the resulting archive to the headset. It contains no games or Steam runtime files.

## Controlled test

On the coding machine, create an empty Unity 2019.4.31f1 project with Windows build support. Copy `diagnostics/SteamFrame/FrameScene.cs` into `Assets` and `BuildFrameScene.cs` into `Assets/Editor`. Run the editor in batch mode with `-projectPath` pointing to that project and `-executeMethod BuildFrameScene.Build -quit`. Transfer the resulting Player folder to the headset and prepare FrameScene.exe with a test app ID. The scene exits after 25 seconds. Check for active stereo submission and a successful exit.
