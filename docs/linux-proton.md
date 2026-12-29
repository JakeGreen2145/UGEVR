# Linux and Steam Proton runtime layer

UGEVR includes a **shared Windows and Linux desktop app** (`UGEVR.Frontend`) alongside the Linux controller CLI for launching Windows **x64 / x86 Unity Mono** and **x64 / x86 Unity IL2CPP** games under Steam Proton on **SteamOS / Steam Deck**, **x86_64 desktop Linux**, and **ARM64 Steam Frame**.

## SteamOS App (Recommended)

After extracting `ugevr-linux-arm64.tar.gz` (Steam Frame) or `ugevr-linux-x64.tar.gz` (Steam Deck / desktop Linux):

```sh
mkdir -p "$HOME/ugevr-linux"
tar -xzf dist/ugevr-linux-arm64.tar.gz -C "$HOME/ugevr-linux"
cd "$HOME/ugevr-linux/ugevr"
./install-steamos.sh   # Installs Desktop launcher & adds UGEVR to Steam Gaming Mode
./bin/ugevr-steamos-app.sh
```

The desktop app uses the same Library, Play and Profiles views on Windows and Linux. On Linux it includes **gamepad / controller navigation** for Gaming Mode and the following Proton features:

- **Automatic Steam Library Discovery**: finds installed Unity games across all Steam libraries (including microSD cards) with Steam cover art, and automatically identifies x64 and x86 Mono and IL2CPP builds.
- **One-Click Launch in VR**: deploys the matched payload safely with SHA-256 receipts, launches through Steam Linux Runtime + Proton with the right `WINEDLLOVERRIDES` (`winhttp=n,b` or `version=n,b`), monitors live VR stereo pairs, and restores the game directory cleanly on exit.
- **One-Click Enable / Remove VR in Steam**: installs the matched payload and updates Steam's `localconfig.vdf` Launch Options automatically (with `.ugevr.bak` backup and clean 1-click uninstall back to vanilla) so you can launch directly from Steam's Play button.
- **Profiles & Gaming Mode Integration**: edit per-game VR profiles (`Runtime & Graphics`, `Motion & Interaction`, `HUD & Tracking`), toggle Larger Text, and register UGEVR directly into Steam Gaming Mode (`shortcuts.vdf`).

## Build and extract a Linux package

From the repository root, use Python 3.11 or later and the .NET 10 SDK.

```sh
python scripts/package_linux_proton.py --rid linux-x64 --output dist/ugevr-linux-x64.tar.gz
python scripts/package_linux_proton.py --rid linux-arm64 --self-contained --output dist/ugevr-linux-arm64.tar.gz
```

Add `--self-contained` to either build to include the .NET runtime. A framework-dependent package requires the .NET 10 runtime for the target architecture, with `dotnet` on the Steam session's `PATH`. Both packages contain the Linux Controller and Frontend CLI, the Steam wrapper, documentation, licenses and `manifest.json`. The manifest lists the SHA-256 of each other archive file relative to the `ugevr/` directory. The packager also prints the archive's SHA-256.

Add `--windows-payload dist/dev` to include the Windows payloads from a release or development distribution (if `payload-x86/`, `payload-il2cpp/` or `payload-il2cpp-x86/` sit beside `payload/`, they are bundled automatically, or supply them separately with `--mono-x86-payload` / `--il2cpp-payload` / `--il2cpp-x86-payload`). See [Package on the coding machine](steam-frame.md#package-on-the-coding-machine) for the distribution build. For OpenXR, build the distribution with `-IncludeOpenXRHost`.

Extract the archive for your host to a stable directory accessible to Steam. For example, on Steam Deck or x64 desktop Linux:

```sh
mkdir -p "$HOME/ugevr-linux"
tar -xzf dist/ugevr-linux-x64.tar.gz -C "$HOME/ugevr-linux"
cd "$HOME/ugevr-linux/ugevr"
./UGEVR.Controller linux-proton help
./UGEVR.Frontend preferences show
```

On Steam Frame, use `ugevr-linux-arm64.tar.gz` in the extraction command. When using a bundled payload with `linux-proton prepare`, the controller inspects the target player executable and selects `payload/` (x64 Mono), `payload-x86/` (x86 Mono), `payload-il2cpp/` (x64 IL2CPP), or `payload-il2cpp-x86/` (x86 IL2CPP) automatically.

### Experimental x86 Mono support

For a 32-bit Mono game such as DREDGE, use **OpenVR and D3D11**. UGEVR disables hidden-area mesh queries on this route because the 32-bit Proton OpenVR bridge can abort during the query. The app selects `payload-x86/` and checks the pinned x86 BepInEx 5.4.23.5 loader, managed injector and 32-bit OpenVR and render bridge DLLs. For CLI launch options, supply `--exe /path/to/DREDGE.exe` or `--backend mono --player-arch x86`. Preflight checks for 32-bit DXVK and `vrclient.dll` and sets `winhttp=n,b`.

On Windows, pass `-IncludeMonoX86` to `scripts/Package-Release.ps1` to build and bundle the x86 Mono payload.

To add this payload to an extracted Windows release under `dist/preview1`, install Debian’s `g++-mingw-w64-i686-posix`, the .NET 10 SDK and Python 3.11 or newer. Run from the repository root with network access for dependency downloads.

```sh
python3 scripts/build_linux_mono_x86.py --output dist/preview1/payload-x86
python3 scripts/package_linux_proton.py --rid linux-x64 --self-contained --windows-payload dist/preview1 --output dist/ugevr-linux-x64.tar.gz
```

### Stereo portal on Linux

Select **Stereo portal** and use **Launch in VR**. The desktop launcher forwards window geometry and captured menu placement to both Mono and IL2CPP on OpenVR and OpenXR. The same architecture and graphics restrictions as regular launch apply. A perspective camera provides two views through the window. An orthographic-only view retains its original projection inside the window. Games that strip required Unity rendering methods may fail to initialize the portal.

Proton portal launches pass `-vrmode none` to prevent legacy Unity VR from taking over the headset and moving the tracking origin. Ordinary launches leave the game’s native VR choice unchanged.

To rebuild the x64 IL2CPP player from Linux, install Clang and Debian’s `g++-mingw-w64-x86-64-posix`. Use an extracted Windows distribution containing the matching stereo runtime and OpenVR libraries. Run this before packaging the Linux archive.

```sh
python3 scripts/build_linux_il2cpp_player.py dist/preview1/payload-il2cpp dist/preview1/payload-il2cpp/UGEVR
```

### Steam Frame controllers in a portal

Start with **Use Gamepad Inputs** in Steam’s controller settings for the game. If the game still gets no input, turn that setting off before trying **Map Frame controllers to a gamepad for this launch** under **Proton & VR Setup**. Using both can send duplicate actions. The optional Linux x64 helper reads separate Frame D-pad and gamepad actions through SteamVR. It creates a virtual controller for the current Steam game, releases controls when SteamVR displays its dashboard or changes scene applications, and exits with the launch session. It requires OpenVR, SteamVR in the main Steam library, and write access to `/dev/uinput`.

To include the helper in a Linux x64 build, set `STEAMVR` to the SteamVR installation directory. Compile it from the repository root, then add `--frame-gamepad dist/ugevr-frame-gamepad` to the Linux package command.

```sh
g++ -std=c++17 -O2 -Ivendor src/SteamFrameGamepad.cpp -L"$STEAMVR/bin/linux64" -lopenvr_api -o dist/ugevr-frame-gamepad
```

For Mono and IL2CPP portal launches on OpenVR, the desktop app defaults to the headset’s recommended output resolution. Adjust **Rendering.RenderScale** to trade detail for speed. The game view inside the window uses a separate resolution based on the window’s size and distance.

### Desktop runtime selection

When multiple x64 Steam Linux Runtimes are installed, UGEVR checks the selected Proton build’s `require_tool_appid` in `toolmanifest.vdf` and matches its Steam app manifest to an installed runtime. This lets Proton Experimental select Runtime 4 even when Sniper is also installed. If the choice is still ambiguous, select **Steam Linux Runtime** in the app or pass `--runtime DIR` on the CLI. An explicit selection takes priority.

## Generate Steam Launch Options

1. Install the matching UGEVR Windows payload in a compatible game's directory. Enable Proton in the game's **Properties → Compatibility** and select the Proton version you intend to use. Start the game once to initialize its prefix, then exit. For OpenVR, start SteamVR in the same Linux or SteamOS session.
2. From the extracted UGEVR directory, generate the line for your game's Steam app ID. Add `--steam-root DIR` if autodetection misses Steam. If Steam uses a secondary library, pass its actual prefix directory with `--compat-data "/path/to/SteamLibrary/steamapps/compatdata/383870"`. When multiple Proton or Steam Linux Runtime versions are installed, use `--proton DIR` and `--runtime DIR` to match the tools Steam uses for this game.

   ```sh
   ./UGEVR.Controller linux-proton launch-options --steam-app-id 383870 --vr-runtime openvr --graphics-api d3d11
   ```

   For an IL2CPP game (64-bit x64 or 32-bit x86), pass `--exe "/path/to/Game.exe"` (or `--backend il2cpp --player-arch x86`) so the launch options compose `version=n,b`, `UGEVR_IL2CPP_STEREO=1`, and the matching 32-bit or 64-bit VR bridge checks:

   ```sh
   ./UGEVR.Controller linux-proton launch-options --steam-app-id 123456 \
     --exe "$HOME/.local/share/Steam/steamapps/common/Game/Game.exe" \
     --vr-runtime openvr --graphics-api d3d11
   ```

   For VKD3D-Proton and OpenXR, supply the trusted Windows loader and the native Linux OpenXR manifest:

   ```sh
   ./UGEVR.Controller linux-proton launch-options --steam-app-id 383870 \
     --graphics-api d3d12 --vr-runtime openxr \
     --openxr-loader "$HOME/xr/openxr_loader.dll" \
     --openxr-runtime-json /usr/share/openxr/1/openxr_monado.json
   ```

3. Paste the entire output line into **Properties → General → Launch Options**, including `%command%`, then start the game from Steam. Leave the archive extracted at the path shown in the line. The bundled wrapper reruns preflight with Steam's environment and forwards Steam's command and arguments. For a controller published on its own, the generated line sets the environment inline.

Use `--format json` for automation. On success, `launch_options` contains the same line as plain text. A preflight refusal exits with code `2`, reports `preflight.blocking_issues` and `preflight.next_steps`, and leaves `launch_options` null. For a controller-managed game copy with session logs and heartbeat verification, use `linux-proton prepare` followed by `linux-proton run`.

## Supported hosts and runtime discovery

The controller detects the host architecture (`x64` or `arm64`) and refuses 32-bit hosts and 32-bit Wine/Proton prefixes (`#arch=win32`). Use a 64-bit WoW64 Proton prefix (`#arch=win64`) for x64 and x86 players.

| Host profile | Architecture | Proton expectation | Steam Linux Runtime | Optional host flags |
| --- | --- | --- | --- | --- |
| `linux-x64-desktop` | `x64` (`x86_64`) | `Proton - Experimental`, `Proton 9+`, or explicit `--proton DIR` | `SteamLinuxRuntime_sniper` (pressure-vessel) or explicit `--runtime DIR` | `--proton-enable-nvapi true\|false` |
| `linux-arm64-steam-frame` | `arm64` (`aarch64`) | ARM64 Proton (`files/bin-arm64`) | `SteamLinuxRuntime_*-arm64` | `--fex-tso-enabled true\|false` |

Discovery rules are deterministic:

- On ARM64, the controller never silently falls back to x86_64 Proton or x86_64 Steam Linux Runtime installations.
- On x64, if `SteamLinuxRuntime_sniper` coexists only with legacy `soldier` or `scout` containers, Sniper is selected automatically.
- If multiple matching Proton versions (for example `Proton - Experimental` and `Proton 9.0`) or multiple matching runtimes exist, the controller refuses ambiguity and requires explicit `--proton DIR` or `--runtime DIR`.

## Preflight diagnostics (`inspect`)

Run read-only preflight checks before launching a game. `inspect` writes no files and works on Linux or Windows (use `--host-arch x64|arm64` to preview either host profile offline). Exit code `0` means all static prerequisites passed (`ready: true`); exit code `2` reports exact `blocking_issues` and `next_steps`.

```sh
./UGEVR.Controller linux-proton inspect \
  --steam-root "$HOME/.local/share/Steam" \
  --workspace "$HOME/firewatch-vr" \
  --vr-runtime openvr \
  --graphics-api d3d11 \
  --format yaml
```

`inspect` verifies:

- Host architecture, Steam root, Proton family/version, and Steam Linux Runtime (`_v2-entry-point`).
- Compatibility data prefix (`--compat-data DIR`, `<workspace>/compatdata`, or `<steam-root>/steamapps/compatdata/<appId>`) safety (rejecting symlinked prefix roots, regular files at `pfx`, and 32-bit `#arch=win32` prefixes while permitting Wine `dosdevices` symlinks inside a real prefix).
- Vulkan ICD availability (`VK_DRIVER_FILES`, `VK_ICD_FILENAMES`, `/usr/share/vulkan/icd.d`, `/etc/vulkan/icd.d`, `$HOME/.local/share/vulkan/icd.d`).
- Graphics translation libraries (`d3d11.dll`/`dxgi.dll` for DXVK; `d3d12.dll`/`d3d12core.dll` for VKD3D-Proton) and `WINEDLLOVERRIDES` safety.
- VR runtime prerequisites for the requested runtime (`openvr` or `openxr`).
- Optional Windows player executable (`--exe PATH` or prepared `--workspace DIR`) PE architecture and adapter preflight.

## VR runtime selection

### OpenVR via SteamVR Linux (default)

`--vr-runtime openvr` discovers SteamVR through `$XDG_CONFIG_HOME/openvr/openvrpaths.vrpath` (or `--openvr-paths PATH`, falling back to `<steam-root>/steamapps/common/SteamVR` in diagnostics) and checks for a Linux `vrcompositor` and Proton's `vrclient_x64.dll` (x64 players) or `vrclient.dll` (32-bit x86 players) bridge.

```sh
./UGEVR.Controller linux-proton prepare --exe "$HOME/games/Firewatch/Firewatch.exe" --steam-app-id 383870 --workspace "$HOME/firewatch-vr"
./UGEVR.Controller linux-proton run --workspace "$HOME/firewatch-vr" --vr-runtime openvr
```

### OpenXR via `wineopenxr` (SteamVR OpenXR, Monado, WiVRn)

`--vr-runtime openxr` requires the OpenXR host built with `-IncludeOpenXRHost` and a trusted Windows x64 `openxr_loader.dll` (`--openxr-loader PATH`). The controller:

- Resolves the native Linux OpenXR manifest from `--openxr-runtime-json PATH`, `XR_RUNTIME_JSON`, `$XDG_CONFIG_HOME/openxr/1/active_runtime.json`, or `/etc/xdg/openxr/1/active_runtime.json`.
- Classifies SteamVR (`steamvr`), Monado (`monado`), WiVRn (`wivrn`), or custom runtimes and checks that the referenced native `.so` library and Proton's `wineopenxr` bridge exist.
- Exposes the OpenXR manifest and runtime library directories read-only inside pressure-vessel via `PRESSURE_VESSEL_FILESYSTEMS_RO` without clobbering existing entries, mounts the Windows loader directory via `STEAM_COMPAT_MOUNTS`, and preserves `XR_RUNTIME_JSON`.
- Passes the loader explicitly and **never silently falls back to OpenVR**. Controller-managed `run` sessions use `UGEVR_FRAME_OPENXR_ID` for heartbeat reporting.

```sh
./UGEVR.Controller linux-proton run \
  --workspace "$HOME/firewatch-vr" \
  --vr-runtime openxr \
  --openxr-loader "$HOME/xr/openxr_loader.dll" \
  --openxr-runtime-json /usr/share/openxr/1/openxr_monado.json
```

## Graphics translation layer and environment composition

Select the Direct3D translation mode with `--graphics-api`:

- **`d3d11` (default, DXVK)**: passes `-force-d3d11` to Unity and composes `dxgi=n;d3d11=n;winhttp=n,b` (Mono) or `dxgi=n;d3d11=n;version=n,b` (IL2CPP) in `WINEDLLOVERRIDES`.
- **`d3d12` (VKD3D-Proton)**: passes `-force-d3d12` to Unity and composes `dxgi=n;d3d12=n;d3d12core=n;winhttp=n,b` (Mono) or `dxgi=n;d3d12=n;d3d12core=n;version=n,b` (IL2CPP) in `WINEDLLOVERRIDES`.

Environment rules:

- Unrelated user `WINEDLLOVERRIDES` entries are preserved; conflicting `winhttp` (Mono) or `version` (IL2CPP) entries are replaced by `=n,b`; malformed modes or conflicting overrides that disable or force builtin WineD3D/VR bridges (such as `d3d11=b`, `d3d12=`, `dxgi=b`, `wineopenxr=`, `vrclient_x64=`, `vrclient=`) are refused.
- Ambient `PROTON_USE_WINED3D`, `WINEPREFIX`, `DOORSTOP_DISABLE`, `PROTON_ENABLE_NVAPI`, `VKD3D_CONFIG`, and `STEAM_FEX_TSOENABLED` are stripped from the child environment unless explicitly opted in through CLI flags:
  - `--proton-enable-nvapi true|false` (x64 only; sets `PROTON_ENABLE_NVAPI=1` when `true`).
  - `--vkd3d-config FLAGS` (D3D12/VKD3D-Proton only; validated comma-separated option tokens forwarded to `VKD3D_CONFIG`).
  - `--fex-tso-enabled true|false` (ARM64 Steam Frame only; sets `STEAM_FEX_TSOENABLED=1` or `0`).

## Build and offline verification

Build and publish the controller for Linux targets without a headset:

```sh
dotnet build controller/UGEVR.Controller -c Release -warnaserror
dotnet publish controller/UGEVR.Controller -c Release -r linux-x64 --self-contained false
dotnet publish controller/UGEVR.Controller -c Release -r linux-arm64 --self-contained false
dotnet run --project tests/SteamFrame -c Release
```

For ARM64 standalone packaging and headset session details, see [Steam Frame standalone preview](steam-frame.md).

## Validation limits

Offline checks verify host/architecture detection, Proton and Steam Linux Runtime resolution, `openvrpaths.vrpath` and OpenXR manifest parsing, `PRESSURE_VESSEL_FILESYSTEMS_RO` and `WINEDLLOVERRIDES` composition, prefix and player architecture checks, and heartbeat identity contracts. Live Vulkan/DXVK/VKD3D-Proton rendering, `wineopenxr` compositor handoff under SteamVR/Monado/WiVRn, Gamescope display routing, and real headset optics require validation on physical Linux x64 and ARM64 Steam Frame hardware.
