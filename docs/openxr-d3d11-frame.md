# OpenXR D3D11 frame dispatch (#43)

Run the offline check from the repository root with x64 Visual Studio C++ tools and a Windows SDK.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Test-OpenXRD3D11Frame.ps1
```

## Session owner

Supply the eight OpenXR function pointers in Dispatch from the owning instance, for example via xrGetInstanceProcAddr. Supply a running primary stereo session using XR_KHR_D3D11_enable, its bound device, a live base space, a supported blend mode and one dynamic two-slice color swapchain created for color attachment and transfer destination use. Use opaque content. The projection uses no source alpha blending. The [transfer restrictions](openxr-d3d11-transfer.md) apply, including negotiated format checks, single sampling and no miscellaneous resource flags.

Construct one D3D11Frame per nonzero generation. Call Initialize and require XR_SUCCESS before Run. Initialization enumerates a stable table of borrowed texture pointers and checks the owning D3D11 device of every image before publishing the generation. A matching adapter LUID alone is insufficient. The owner keeps the loader, handles and device alive through the adapter's lifetime and handles teardown. Never release the runtime's COM references. Serialize all calls without reentry on the immediate-context owner.

Follow the [frame protocol](openxr-frame.md) for numbering, stop and recovery. StereoSource receives the frame identity and both located views only after a successful image wait. Produce matching left and right textures, ready for copy and alive through Run. Return an empty pair on refusal. The source must never render into runtime textures. The acquired index selects the destination texture. Composition uses full rectangles on slices zero and one, the same space, poses, fields of view and predicted display time.

Inspect StereoReport for the acquired index, optional transfer result and independent protocol results. Missing validity bits or a short pair skip acquisition. Refused copies still release and end empty. An invalid image index or detected device loss retires the generation after cleanup. Honor teardownRequired even when an earlier refusal is reported. A failed end gets no second end attempt.

## Evidence

The desktop check used Windows build 26300, D3D11 WARP 10.0.26100.10248, MSVC 14.29.30133 and Windows SDK 10.0.16299.0, x64 C++17 /O2 /MD /W4 /WX. Scripted OpenXR entry points inspect ABI structures, order, projection contents, empty ends, stale calls, timeout cleanup, session loss, invalid indices and independent release/end failures. WARP staging readback compares both slices of two synthetic images and checks refusal sentinels. No OpenXR loader or runtime is invoked.

Shipping integration still needs loader binding, graphics requirements and device selection, session and swapchain creation, events and replacement, synchronized Unity eye production and route diagnostics. Live runtime texture compatibility, physical GPU and headset behavior and two runtime families remain unverified.
