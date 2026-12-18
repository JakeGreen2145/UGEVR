# OpenXR D3D12 instance owner (#44)

Use one `D3D12Instance` per dedicated instance and session. Serialize calls on the same thread, outside DllMain. Keep the generation counter alive across replacements and deferred cleanup.

## Opening and running

* `Open` borrows the official loader's `xrGetInstanceProcAddr` and matching `xrDestroyInstance` export. The export covers failure to resolve instance destruction. Keep that code resident through cleanup, including any deferred collection or failed destruction.
* `Load` takes a trusted absolute drive path to `openxr_loader.dll`. The caller establishes trust. The shared D3D11/D3D12 loader code restricts dependency lookup to the DLL directory and System32. There is no automatic discovery.
* The D3D12 path requests OpenXR 1.0 with only `XR_KHR_D3D12_enable`. It requires an HMD, primary stereo with two valid views, and opaque blending. Use `Status().width` and `height` for eye textures. Each axis uses the smaller recommendation capped at the D3D12 texture limit.
* Call `CreateSession` once with the device, its direct queue and a typed RGBA8 or BGRA8 UNORM or sRGB format. The session validates graphics requirements, then checks the exact requested format against `xrEnumerateSwapchainFormats` before creating a space or swapchain. A refused format or invalid enumeration retires the session. The host chooses the format.
* `Poll` advances the existing session. Use its nonzero `Session()->generation` for `Run`. Instance readiness alone says nothing about frame readiness.

## Shutdown

Retry `Stop` on later owner ticks while it returns false. The session has disabled frame dispatch but still owns pending work. The instance and loader remain live. After drain, child destruction precedes instance destruction. Inspect session and instance status separately for cleanup errors. A completed stop can include a failed destroy, in which case the owned loader stays resident if instance destruction failed.

If the owner goes out of scope early, the entire chain moves to a thread-local list. Call `D3D12Instance::Collect()` on that same thread until true before unloading code or exiting the thread. This fallback reports drain completion only. Use explicit shutdown to retain individual cleanup results. A permanently unaccounted fence can retain resources indefinitely.

## Evidence boundary

Run `scripts/Test-OpenXRD3D12Session.ps1` with x64 MSVC and a Windows SDK. The contract uses scripted OpenXR ABI calls and CPU WARP. It exercises dispatch rollback, stereo and blend refusal, format enumeration, queue binding, stereo copy and readback, gated shutdown and deferred collection. The D3D11 instance and handoff scripts cover the shared negotiation regression.

No installed loader or runtime, Unity queue, game, hardware GPU, headset, packaging or compatibility cell was validated. Host activation remains separate.
