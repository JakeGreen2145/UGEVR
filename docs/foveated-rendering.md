# Foveated rendering

In the injector's BepInEx configuration, choose a preset and restart the player.

```ini
[Rendering]
FoveatedRendering = Balanced
```

The default is `Off`. `Conservative` preserves the largest full-resolution area, `Balanced` reduces the center radius, and `Performance` uses the smallest center. The scene uses fixed foveation at each eye's optical axis. The native eye input also accepts an OpenXR gaze orientation when a host has a valid sample. The stock camera routes currently supply only the projection.

The active backend's `UGEVR_D3D11_VRS` or `UGEVR_D3D12_VRS` environment variable takes precedence. Set it to `0` to disable, or `1` to keep the selected preset and use Balanced when the setting is Off. Leave both unset to use the configuration alone. An enabled adaptive SRP policy can change the tier. Set `UGEVR_SRP_DYNAMIC_VRS=0` to keep a fixed tier.

## Rendering paths

- D3D11 uses the standalone `UgevrD3D11NvapiVrs.dll` render callback in the OpenVR and Built-in OpenXR routes. The NVIDIA driver must advertise variable pixel shading. Built-in uses opaque or G-buffer camera events. The Unity 2019 URP 7 and HDRP 7 adapters bracket matching opaque `DrawRenderers` calls. Unsupported devices or missing libraries leave normal shading in place and report `D3D11_VRS_UNAVAILABLE`.
- D3D12 Tier 2 hosts can use `TryStartConfigured` with their device and the existing scene command list and fence API. Unity 2019.4.31f1 V5 can probe the device but exposes no current scene command list. It logs `unity_v5_scene_command_list_unavailable` on Tier 2 hardware and leaves rendering unchanged. A separate transfer command list cannot set shading rates for Unity's draws.

## Offline validation

Run `scripts/Test-D3D11NvapiVrs.ps1` for the mock driver and D3D11 WARP contract. Add `-Hardware` on a supported NVIDIA adapter for a real offscreen test. It verifies shaded blocks against the generated image, checks full-rate restoration and tears down VRS while the device is still live. These checks measure shading coverage. Game performance depends on the scene, pipeline and GPU workload.

The dynamic ABI follows NVIDIA's [public NVAPI declarations](https://github.com/NVIDIA/nvapi/blob/main/nvapi.h) and [interface IDs](https://github.com/NVIDIA/nvapi/blob/main/nvapi_interface.h).
