# Steam Frame standalone preview

The Linux ARM64 controller starts the Windows x64 Mono player locally through Steam's ARM64 Proton, FEX and DXVK. It uses the headset's OpenVR runtime. No PC streaming or system .NET installation is required.

## On SteamOS

Extract the archive in a private folder. Start SteamVR and use a terminal in the same SteamOS session. Choose the Windows depot of a compatible Mono game. The workspace must be new, with enough free space for a second copy and a Proton prefix.

```sh
tar -xzf ugevr-frame.tar.gz
./ugevr/UGEVR.Controller frame prepare --exe "$HOME/games/Firewatch/Firewatch.exe" --steam-app-id 383870 --workspace "$HOME/firewatch-vr"
./ugevr/UGEVR.Controller frame run --workspace "$HOME/firewatch-vr"
```

Preparation checks the selected player, copies it to the workspace and adds the loader there. Run the second command again to reuse the copy. The prefix is private to the workspace. Steam services, cloud saves and game-specific external paths can still reach personal data. Use a test account or disposable saves for validation.

If discovery is ambiguous, pass `--steam-root`, `--proton` and `--runtime` directories to `frame run`. Frame uses Proton 11.0 (ARM64) with SteamLinuxRuntime_4-arm64. The override for winhttp is confined to the child process. No Steam launch option or Wine registry edit is needed.

The default per-axis scale is 0.5. Adjust with `--render-scale`. Game input is opt-in. For the recognized Firewatch build, add `--game-preset firewatch-v1` to enable its paired input settings. Exit through the game. The controller waits for Proton and reports whether it observed active stereo. Each run records player.log and injector-status.yaml in a fresh sessions directory. Exit 3 means it could not verify rendering or the heartbeat failed validation. Stereo submission alone does not verify lens output or comfort.

## Package on the coding machine

Build the standard Mono development distribution using PowerShell 7, then run the bundler with Python 3.12 and the .NET 10 SDK.

```powershell
./scripts/Fetch-Dependencies.ps1
./scripts/Package-DevelopmentDistribution.ps1 -Destination ./dist/dev -GameManaged $env:UGEVR_GAME_MANAGED -DisableBepInExDiskLog
python tools/package_frame.py dist/dev dist/ugevr-frame.tar.gz
```

Transfer only the resulting archive to the headset. It contains no games or Steam runtime files.
