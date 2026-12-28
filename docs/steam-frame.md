# Steam Frame standalone preview

The Linux ARM64 controller starts the Windows x64 Mono player locally through Steam's ARM64 Proton, FEX and DXVK. It defaults to the headset's OpenVR runtime. No PC streaming or system .NET installation is required. For x86_64 desktop Linux, VKD3D-Proton (D3D12), Monado/WiVRn OpenXR, and full preflight options shared between `frame` and `linux-proton`, see [Linux and Steam Proton runtime layer](linux-proton.md).

## On SteamOS

Extract the archive in a private folder. Start SteamVR and use a terminal in the same SteamOS session. Choose the Windows depot of a compatible Mono game. The workspace must be new, with enough free space for a second copy and a Proton prefix.

```sh
tar -xzf ugevr-frame.tar.gz
./ugevr/UGEVR.Controller frame prepare --exe "$HOME/games/Firewatch/Firewatch.exe" --steam-app-id 383870 --workspace "$HOME/firewatch-vr"
./ugevr/UGEVR.Controller frame inspect --workspace "$HOME/firewatch-vr"
./ugevr/UGEVR.Controller frame run --workspace "$HOME/firewatch-vr"
```

Preparation checks the selected player, copies it to the workspace and adds the loader there. `frame inspect` runs read-only preflight diagnostics covering ARM64 Proton, `SteamLinuxRuntime_*-arm64`, Vulkan ICDs, DXVK/VKD3D-Proton libraries, prefix architecture, and VR runtime availability before launch. Repeat `frame run` to reuse the copy. The prefix is private to the workspace (override with `--compat-data DIR` when needed). Steam services, cloud saves and game-specific external paths can still reach personal data. Use a test account or disposable saves for validation.

Over SSH, launch from the extracted folder through the SteamOS user session so the game can reach Gamescope. Put the headset on and close the Steam dashboard. The injector waits up to 60 seconds for the first valid pose. After tracking begins, a loss lasting five seconds pauses VR until an explicit retry with F8.

```sh
systemd-run --user --wait --pipe --collect "$PWD/ugevr/UGEVR.Controller" frame run --workspace "$HOME/firewatch-vr"
```

If discovery is ambiguous, pass `--steam-root`, `--proton` and `--runtime` directories to `frame run`. Frame uses Proton 11.0 (ARM64) with SteamLinuxRuntime_4-arm64. The `WINEDLLOVERRIDES` composition (`dxgi=n;d3d11=n;winhttp=n,b` for DXVK, or `dxgi=n;d3d12=n;d3d12core=n;winhttp=n,b` for `--graphics-api d3d12` / VKD3D-Proton) is confined to the child process while preserving unrelated overrides and refusing unsafe overrides. Pass `--fex-tso-enabled false` to explicitly forward `STEAM_FEX_TSOENABLED=0` on ARM64 when benchmarking FEX. No Steam launch option or Wine registry edit is needed.

On OpenVR the default per-axis scale is 0.5. Adjust with `--render-scale`. Game input is opt-in. For the recognized Firewatch build, add `--game-preset firewatch-v1` to enable its paired input settings. Exit through the game. The controller waits for Proton and reports whether it observed active stereo. Each run records player.log and injector-status.yaml in a fresh sessions directory. Exit 3 means it could not verify rendering or the heartbeat failed validation. Stereo submission alone does not verify lens output or comfort.

## Optional OpenXR launch (D3D11 and D3D12)

Use a distribution built with `-IncludeOpenXRHost` (and `UgevrUnityD3D12.dll` in the payload for `--graphics-api d3d12`) and prepare a fresh workspace. Preparation records the hash of `UGEVR.OpenXR.dll` and moves `UgevrUnityD3D12.dll` into `<Game>_Data/Plugins/x86_64/` so Unity loads a single native plugin instance. Supply your own trusted Windows x64 `openxr_loader.dll` and a Proton installation with `wineopenxr` and a working OpenXR runtime (SteamVR OpenXR on Frame, Monado, or WiVRn).

```sh
./ugevr/UGEVR.Controller frame run --workspace "$HOME/valheim-vr" --vr-runtime openxr --openxr-loader "$HOME/xr/openxr_loader.dll"
./ugevr/UGEVR.Controller frame run --workspace "$HOME/valheim-vr" --vr-runtime openxr --openxr-loader "$HOME/xr/openxr_loader.dll" --graphics-api d3d12
```

`--runtime` still selects the Steam Linux Runtime directory. `--vr-runtime` selects `openvr` or `openxr`, and `--graphics-api` selects `d3d11` (DXVK) or `d3d12` (VKD3D-Proton). Optionally pass `--openxr-runtime-json PATH` to validate and set `XR_RUNTIME_JSON`. The controller mounts the loader directory via `STEAM_COMPAT_MOUNTS`, exposes the native OpenXR runtime paths read-only via `PRESSURE_VESSEL_FILESYSTEMS_RO`, passes the loader's Wine path as one argument, and preserves the native runtime environment as well as explicit performance/ASW/VRS overrides (`UGEVR_OPENXR_SPACE_WARP`, `UGEVR_FOVEATED_MODE`, `UGEVR_FOVEATED_EYE_TRACKED`, `UGEVR_D3D12_VRS`). The loader runs inside the game. The archive includes neither a loader nor an OpenXR runtime.

OpenXR uses the runtime's eye dimensions at scale 1 (e.g. `1728x1728` per eye on Steam Frame). Omit `--game-preset` and `--render-scale`. The controller checks the runtime, reporting identity and eye dimensions in the heartbeat. The injector counts confirmed submissions and keeps the OpenVR command channel disabled. Both Built-in RP and Unity 6 HDRP run on D3D11 and D3D12 OpenXR, with automatic Built-in HUD capture falling back cleanly if a title rejects screen-canvas restoration.

### Automatic ASW and ETFR on Steam Frame OpenXR

Standalone ARM64 Steam Frame OpenXR sessions automatically enable hardware-backed reprojection and foveation where the runtime and graphics backend support them (all controls remain overridable via config or environment variables, and desktop x86_64 defaults are unchanged):

- **Application SpaceWarp (`OpenXrSpaceWarp = Auto`)**: automatically requests `XR_FB_space_warp` on ARM64 Steam Frame OpenXR across D3D11 and D3D12 (Built-in, URP, and HDRP), preserving HDRP motion vectors in `HdrpVrFrameProfile` while keeping its other VR speedups active, and degrading cleanly to normal stereo if the runtime does not advertise `XR_FB_space_warp`. Opt out with `OpenXrSpaceWarp = false` or `UGEVR_OPENXR_SPACE_WARP=0`. Check `OPENXR_SPACEWARP` in the session log.
- **Eye-Tracked Foveated Rendering (`PerformancePreset = Auto`, `FoveatedRendering/EyeTracked = auto`)**:
  - On **D3D12 (VKD3D-Proton → Turnip `VK_KHR_fragment_shading_rate` Tier 2 VRS)**, ARM64 Steam Frame automatically enables `FoveatedRendering = Balanced` with live OpenXR `XR_EXT_eye_gaze_interaction` foveation center tracking (ETFR), falling back seamlessly to centered fixed foveated rendering (FFR) whenever eye gaze is untracked and restoring `1x1` full-rate shading on UI and post-processing passes. Opt out with `UGEVR_D3D12_VRS=0`, `UGEVR_FOVEATED_MODE=Off`, or `UGEVR_FOVEATED_EYE_TRACKED=0`. Check `D3D12_OPENXR_VRS` in the session log.
  - On **D3D11 (DXVK)**, hardware VRS remains `Off` under `Auto` because DXVK does not expose NVAPI VRS on Adreno.

## Multi-pipeline 72 FPS tuning on Frame

On standalone ARM64 Steam Frame sessions (`frame run`), the controller detects heterogeneous big.LITTLE CPU topologies (such as Snapdragon 8 Gen 3) and pins the launched session's Unity main thread (matched by its per-session environment ID) to the prime core while placing worker and DXVK threads on the performance cores. On ARM64, it also applies FEX JIT and DXVK low-latency defaults unless overridden by explicit CLI flags (`--fex-tso-enabled true` preserves strict TSO) or caller-supplied environment variables; x86_64 desktop Linux launches are unaffected.

Standalone ARM64 Steam Frame sessions also enable two pipeline-agnostic 72 Hz safeguards by default (desktop PC and x86_64 Linux defaults are unchanged):

- **Bounded `RuntimePacing` re-acquisition**: absorbs startup graphics-preset writes (such as a desktop 60 FPS cap or `vSyncCount = 1` applied after initial splash poses) while recording the game's new desktop values for clean restoration on disable or exit, yielding cleanly if a game continuously overrides pacing.
- **`PerformancePreset = Auto` with `DynamicResolution = Auto`** (under `[Rendering]`, `DynamicResolutionMinScale = Auto` → `0.7`, `DynamicResolutionMaxScale = 1.0`, `DynamicResolutionUpscaler = Auto`, auto-targeting the headset's 72 Hz refresh rate): leaves NVAPI VRS off on ARM64, enables dynamic eye resolution scaling on Steam Frame ARM64 (keeping lightweight scenes at 100% of `--render-scale` and smoothly scaling down within 70%–100% on heavy GPU scenes instead of dropping to 36 Hz reprojection), preserves `HdrpVrPerformanceMode = PerformanceLite`, and automatically skips the SRP coordinator/reuse Harmony hooks whenever `HdrpSinglePassStereo` or `HdrpSharedStereoCull` is active so Harmony hooks are never double-patched. Look for the `PERFORMANCE_PRESET ... frameArm64=true` startup line in the session log.

### Unity 2022.3 and Unity 6 HDRP

For Unity 2022.3 and Unity 6 (6000.0–6000.3) HDRP D3D11 games, standalone Frame sessions automatically enable:

- `FrameCompositorHud = true` (under `[UI]`, default redraw interval `FrameCompositorHudInterval = 6`): draws the screen UI once at desktop resolution on a head-relative SteamVR compositor overlay while bypassing redundant desktop HDRP scene renders (`SuppressRedundantDesktopRender = true`). OpenVR compositor captures include the panel, while raw eye textures omit it.
- `HdrpSharedStereoCull = true` (under `[Rendering]`): general Multi-Pass `XRLayout` default for supported HDRP builds with shared stereo culling and the lens occlusion mesh (`HiddenAreaMesh = true`), compatible with standard flat-screen shaders.
- `HdrpSinglePassStereo = true` (under `[Rendering]`): opportunistic Single-Pass Instanced (`XRPass` `Texture2DArray`) fast path. Admission pre-filters on `STEREO_INSTANCING_ON` keyword-space membership on both HDRP's default shader and loaded scene shaders, verifies `XRPass.enabled` and layout registration, and checks live right-eye slice rendering at startup (with an unpatched reference check so genuinely black splash/loading screens do not trigger false fallbacks)—failing closed automatically to Multi-Pass `XRLayout` if compiled stereo variants were stripped or a pass faults.
- `HdrpVrPerformanceMode = Auto` → `PerformanceLite` (under `[Rendering]`): applies a reversible HDRP `FrameSettings` and session `QualitySettings` VR profile (disabling heavy deferred passes, shadows, and probes while keeping exposure and tonemapping active) that restores original settings on tracking pause, drain, or exit.

### Built-in Render Pipeline (Unity 2017.4 through Unity 6)

For Built-in RP D3D11 games across Unity 2017.4–6000.x, standalone Frame sessions automatically enable:

- `BuiltInVrPerformanceMode = PerformanceLite` (under `[Rendering]`): applies reversible Built-in `QualitySettings` caps (hard shadows, low shadow resolution, single shadow cascade, bounded shadow distance/LOD bias/pixel lights, disabled MSAA/soft particles/realtime probes) and reversibly neutralizes VR-hazardous and mobile-GPU-heavy post-processing strictly during stereo eye rendering across Post-Processing Stack v1 (`PostProcessingBehaviour`), Post-Processing Stack v2 (`PostProcessLayer`/`PostProcessVolume`, discovered across custom assembly definitions), and camera image-effect `MonoBehaviour`s (such as SSAO, SunShafts, DepthOfField, Bloom, Vignette, and ChromaticAberration).
- `BuiltInFrameCompositorHud = true` (under `[UI]`, sharing `FrameCompositorHudInterval = 6`): renders active `ScreenSpaceOverlay` canvases once every N frames into a resolution-independent head-relative OpenVR compositor overlay (up to 1280×720), eliminating per-eye HUD render passes and per-frame `OverlayCanvasScope` CPU overhead on non-redraw frames while keeping 72 Hz head-tracked reprojection.

All options can be overridden or turned off in `game/BepInEx/config/dev.codex.unityvrinjector.cfg` (desktop PC and x86_64 Linux builds retain their original defaults, and `PerformancePreset = Custom` or `DynamicResolution = false` restores full manual per-key control).

Check `FRAME_HUD`, `BUILTIN_FRAME_HUD`, `BUILTIN_VR_PROFILE`, `HDRP_SPI_ACTIVE`, and `FRAME_TIME_BASELINE` in the session log after the scene has settled. Compare `vr_pairs_fps` over at least 512 pairs in the same scene, excluding loading screens.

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
