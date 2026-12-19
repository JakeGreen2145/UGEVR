# OpenXR D3D11 instance owner (#43)

Run the offline contract with x64 MSVC and a Windows SDK.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Test-OpenXRD3D11Instance.ps1
```

## Ownership

Use one D3D11Instance per dedicated instance and session on the serialized immediate-context thread. Keep the generation counter alive across replacements. Do not reenter from callbacks or load or unload from DllMain.

* Open borrows xrGetInstanceProcAddr and the matching xrDestroyInstance export through Stop. The latter provides cleanup even if the first instance lookup fails. Keep injected code resident if destruction fails.
* Load is an explicit alternative for a future host. Supply a trusted, fully qualified drive path ending in openxr_loader.dll from a controlled installation directory. The caller establishes trust in the file and directory. Path checks do not verify signatures or resolve links. LoadLibraryExW restricts dependency search to the DLL directory and System32. No automatic discovery or fallback runs.
* Both paths request OpenXR 1.0 with XR_KHR_D3D11_enable, an HMD system, primary stereo with two valid views and opaque blending. The shared single-sample array uses the smaller recommendation per axis capped at the D3D11 texture limit. Enumeration failures including list growth retire the owner. Status records the failing operation and result, including local validation errors.
* After successful initialization, call CreateSession once with the selected device and a supported typed format. The [session owner](openxr-d3d11-session.md) checks graphics requirements and creates the swapchain. The default requires the exact typed format. The [linear scene host](openxr-d3d11-host.md) also permits conversion from 28 to an advertised 29 or 91. If no permitted format is available, the owner reports `Stage::Formats` and destroys the session before allocating a reference space or swapchain. Creation can still fail for other swapchain constraints. Use Status().width and height for source textures. Poll and Run forward to the child. Session() exposes its status once creation is attempted. Instance readiness alone does not imply a running session.
* Stop is terminal and idempotent. It stops the child before destroying the instance and releasing the owned loader reference. Inspect child and instance cleanup results separately. A failed instance destroy deliberately retains the loader reference for process lifetime. Replace the entire owner for recovery, preserving the counter and honoring runtime exit.

## Evidence limits

The contract uses injected ABI functions and a CPU WARP device. It checks lookup scope, all 26 missing entry points, negotiation refusals, partial creation, READY through a skipped frame, and cleanup ordering. Only invalid paths reach Load in tests and are rejected before loading. Live loader behavior, runtime compatibility, rendered projection, hardware, host integration and recovery remain unverified here. The focused script builds the new sources independently of shared build targets.
