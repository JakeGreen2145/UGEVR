# Foveated rendering

In the injector's BepInEx configuration, choose a preset and restart the player.

```ini
[Rendering]
FoveatedRendering = Balanced

[FoveatedRendering]
EyeTracked = true
DirtyThreshold = 0.005
```

The per-key default for `FoveatedRendering` is `Off`, while `Rendering.PerformancePreset` defaults to `Auto`, which enables `Balanced` opaque-only VRS automatically on capable desktop D3D11 adapters (staying `Off` on non-D3D11 and ARM64 Steam Frame sessions). Set `PerformancePreset = Custom` (or `UGEVR_PERFORMANCE_PRESET=Custom`) for full manual per-key control, or choose `Quality` (`Conservative`, opaque-only), `Balanced` (`Balanced`, opaque-only), or `Performance` (`Performance`, extended transparent and post-processing passes via `FoveatedAlphaAndPostFx`). Explicit edits to `FoveatedRendering` or `FoveatedAlphaAndPostFx` override the unified preset.

`Conservative` preserves the largest full-resolution area, `Balanced` reduces the center radius, and `Performance` uses the smallest center. With a preset enabled, the OpenXR D3D11 host requests `XR_EXT_eye_gaze_interaction` if the runtime advertises it. Set `EyeTracked = false` to skip the request and use fixed foveation (FFR) at the midpoint of each texture. OpenVR also uses FFR.

The OpenXR host samples the gaze direction once per focused prediction. Each eye projects that direction through its own frustum. The filter suppresses jitter, follows large gaze shifts immediately and eases back to the midpoint when tracking is unavailable, invalid or more than 50 ms behind the predicted display time. `DirtyThreshold` sets the minimum movement from the last uploaded center in normalized texture coordinates. The default is 0.005 and the allowed range is 0 to 0.1. Changes to the preset or target dimensions also refresh the image.

Look for `OPENXR_VRS` at startup and `mode=ETFR firstValidSample=true` on the first tracked pair. The adaptive SRP diagnostics report `eyeTrackingActive`. The host does not log gaze coordinates.

The active backend's `UGEVR_D3D11_VRS` or `UGEVR_D3D12_VRS` environment variable takes precedence. Set it to `0` to disable, or `1` to keep the selected preset and use Balanced when the setting is Off. Leave both unset to use the configuration alone. An enabled adaptive SRP policy can change the tier. Set `UGEVR_SRP_DYNAMIC_VRS=0` to keep a fixed tier.

## Rendering paths

- D3D11 uses the standalone `UgevrD3D11NvapiVrs.dll` render callback in the OpenVR and Built-in OpenXR routes. The NVIDIA driver must advertise variable pixel shading. Built-in uses opaque or G-buffer camera events. URP and HDRP bracket matching opaque `DrawRenderers` and renderer-list draws. Set `Rendering.FoveatedAlphaAndPostFx` to extend D3D11 shading to transparent scene geometry, recognized fullscreen post effects and HDRP pixel deferred lighting. Performance enables this automatically. `UGEVR_VRS_EXTENDED_PASSES=0` or `1` overrides the setting. Separate overlay cameras stay at full rate. Unsupported devices or missing libraries leave normal shading in place and report `D3D11_VRS_UNAVAILABLE`.
- The [Unity D3D12 plugin](unity-d3d12-plugin.md#scene-shading-rate) supports opaque fixed foveation on Tier 2 hardware when Unity exposes its active scene command list. The plugin is a separate opt-in host component.
- D3D12 Tier 2 hosts can use `TryStartConfigured` with their device and the existing scene command list and fence API. For eye tracking, pass `eyeTracked: true` to `UnityD3D12Scheduler.StartXR` and `openXrEyeTracked: true` to `TryStartConfigured` after the OpenXR start event. Call `PrepareOpenXrEye` for each eye with the current prediction's generation, number and display time. Pass the eye-to-head rotation for canted optics. Unity 2019.4.31f1 V5 can probe the device but exposes no current scene command list. It logs `unity_v5_scene_command_list_unavailable` on Tier 2 hardware and leaves rendering unchanged. A separate transfer command list cannot set shading rates for Unity's draws.

## Offline validation

Run `scripts/Test-OpenXREyeGaze.ps1` for scripted OpenXR negotiation and D3D12 WARP uploads with simulated Tier 2 support. Run `dotnet run --project tests/ManagedBoundary -c Release` for projection, filtering, fallback and allocation checks. Physical tracking quality and latency require an eye-tracking headset.

Run `scripts/Test-D3D11NvapiVrs.ps1` for the mock driver and D3D11 WARP contract. Add `-Hardware` on a supported NVIDIA adapter for a real offscreen test. It verifies shaded blocks against the generated image, checks full-rate restoration and tears down VRS while the device is still live. These checks measure shading coverage. Game performance depends on the scene, pipeline and GPU workload.

The dynamic ABI follows NVIDIA's [public NVAPI declarations](https://github.com/NVIDIA/nvapi/blob/main/nvapi.h) and [interface IDs](https://github.com/NVIDIA/nvapi/blob/main/nvapi_interface.h).
