# Linux and Steam Proton runtime layer

The Linux controller (`linux-proton`, with full CLI parity under `frame`) prepares and launches Windows x64 Unity Mono players under Steam Proton on both **x86_64 desktop Linux** (SteamOS and Linux PC) and **ARM64 Steam Frame**.

## Supported hosts and runtime discovery

The controller detects the host architecture (`x64` or `arm64`) and refuses 32-bit hosts, 32-bit Wine/Proton prefixes (`#arch=win32`), and 32-bit Windows players (`x86` PE binaries) before launch.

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

`--vr-runtime openvr` discovers SteamVR through `$XDG_CONFIG_HOME/openvr/openvrpaths.vrpath` (or `--openvr-paths PATH`, falling back to `<steam-root>/steamapps/common/SteamVR` in diagnostics) and checks for a Linux `vrcompositor` and `vrclient_x64.dll` bridge.

```sh
./UGEVR.Controller linux-proton prepare --exe "$HOME/games/Firewatch/Firewatch.exe" --steam-app-id 383870 --workspace "$HOME/firewatch-vr"
./UGEVR.Controller linux-proton run --workspace "$HOME/firewatch-vr" --vr-runtime openvr
```

### OpenXR via `wineopenxr` (SteamVR OpenXR, Monado, WiVRn)

`--vr-runtime openxr` requires a workspace prepared with `-IncludeOpenXRHost` and a trusted Windows x64 `openxr_loader.dll` (`--openxr-loader PATH`). The controller:

- Resolves the native Linux OpenXR manifest from `--openxr-runtime-json PATH`, `XR_RUNTIME_JSON`, `$XDG_CONFIG_HOME/openxr/1/active_runtime.json`, or `/etc/xdg/openxr/1/active_runtime.json`.
- Classifies SteamVR (`steamvr`), Monado (`monado`), WiVRn (`wivrn`), or custom runtimes and checks that the referenced native `.so` library and Proton's `wineopenxr` bridge exist.
- Exposes the OpenXR manifest and runtime library directories read-only inside pressure-vessel via `PRESSURE_VESSEL_FILESYSTEMS_RO` without clobbering existing entries, mounts the Windows loader directory via `STEAM_COMPAT_MOUNTS`, and preserves `XR_RUNTIME_JSON`.
- Enforces strict OpenXR identity (`UGEVR_FRAME_OPENXR_ID`, omitting `UGEVR_SESSION_ID`) and **never silently falls back to OpenVR**.

```sh
./UGEVR.Controller linux-proton run \
  --workspace "$HOME/firewatch-vr" \
  --vr-runtime openxr \
  --openxr-loader "$HOME/xr/openxr_loader.dll" \
  --openxr-runtime-json /usr/share/openxr/1/openxr_monado.json
```

## Graphics translation layer and environment composition

Select the Direct3D translation mode with `--graphics-api`:

- **`d3d11` (default, DXVK)**: passes `-force-d3d11` to Unity and composes `dxgi=n;d3d11=n;winhttp=n,b` in `WINEDLLOVERRIDES`.
- **`d3d12` (VKD3D-Proton)**: passes `-force-d3d12` to Unity and composes `dxgi=n;d3d12=n;d3d12core=n;winhttp=n,b` in `WINEDLLOVERRIDES`.

Environment rules:

- Unrelated user `WINEDLLOVERRIDES` entries are preserved; conflicting `winhttp` entries are replaced by `winhttp=n,b` for Doorstop; malformed modes or conflicting overrides that disable or force builtin WineD3D/VR bridges (such as `d3d11=b`, `d3d12=`, `dxgi=b`, `wineopenxr=`, `vrclient_x64=`) are refused.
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

Offline checks verify host/architecture detection, Proton and Steam Linux Runtime resolution, `openvrpaths.vrpath` and OpenXR manifest parsing, `PRESSURE_VESSEL_FILESYSTEMS_RO` and `WINEDLLOVERRIDES` composition, prefix and 32-bit player refusal, and heartbeat identity contracts. Live Vulkan/DXVK/VKD3D-Proton rendering, `wineopenxr` compositor handoff under SteamVR/Monado/WiVRn, Gamescope display routing, and real headset optics require validation on physical Linux x64 and ARM64 Steam Frame hardware.
