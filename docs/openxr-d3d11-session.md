# OpenXR D3D11 session owner (#43)

Run the offline contract with x64 Visual Studio C++ tools and a Windows SDK.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Test-OpenXRD3D11Session.ps1
```

## Calling contract

Use D3D11Session on the serialized immediate-context thread, without reentry, including from StereoSource. Keep the injected dispatch, dedicated instance and system valid through cleanup. The caller enables XR_KHR_D3D11_enable and selects a supported primary stereo configuration, opaque blend mode, size and typed format under the [frame adapter restrictions](openxr-d3d11-frame.md). Supply a uint64_t counter initially zero by reference. Keep it alive and monotonic across all replacement owners on this route.

1. Call Create once. It queries graphics requirements, checks feature level, device health and adapter LUID, retains the device, and creates a session, identity LOCAL space and single-sample two-slice color swapchain. A successful Create still has generation zero.
2. Pump Poll between frames. Each call consumes at most one event. False means the queue was empty or the owner retired. Check Status before continuing. This owner consumes the instance queue, ignoring unrelated events. Bound calls per tick and defer frame work if the queue has yet to drain.
3. READY begins primary stereo and initializes the borrowed runtime image table. Only then does Status expose a fresh nonzero generation. Pass the generation captured with the work and increasing frame numbers starting at one to Run. Inspect the returned StereoReport for all frame results. Keep pacing across synchronization, visibility and focus changes. The runtime's shouldRender controls rendering. Gate application input separately on FOCUSED.
4. STOPPING drops the adapter before ending the session. Continue polling for IDLE and READY. Resume uses a new image table and generation. Calls with an old generation cannot touch the replacement. Stop between calls to cancel any resume and release resources immediately. Stop is terminal and idempotent. Direct destruction does not manufacture a STOPPING event or call xrEndSession outside STOPPING.

## Retirement

Status records the reason, optional result and separate destroy results. Inspect these before discarding the owner. Frame failures retain their detailed results in StereoReport. Cleanup drops the adapter before destroying color, space and session in order, then releases the retained device. Runtime image pointers remain borrowed. A failed session destroy requires instance replacement before reuse.

| Restart | Caller action |
| --- | --- |
| None | Continue normal event processing if active. |
| Session | Correct the reported refusal or refresh configuration, then create a new owner. Includes lost events, session loss and pending LOCAL changes. |
| Device | Supply a healthy device matching the runtime requirements and rebuild the session. |
| Instance | Replace the instance, dispatch and system before rebuilding. |
| Exit | Honor runtime exit without automatic restart. |

A stopped owner never retries, even when a restart requirement remains recorded. No background recovery runs. A LOCAL change retires immediately without applying a timed pose correction. For planned resize, stop and explicitly replace the owner with a newly negotiated size. A source size mismatch remains a per-frame copy refusal.

## Evidence limits

The focused script compiles the session, frame and transfer sources with MSVC C++17 /W4 /WX /O2 /MD. Scripted ABI calls check binding, creation, partial failure, event gating, frame skipping, loss, resume, stale generations and cleanup against a CPU WARP device. The separate [frame check](openxr-d3d11-frame.md) exercises projection and pixel readback. No loader or runtime is used. Loader integration, capability negotiation, Unity production, automatic resize or sleep recovery, hardware device loss, physical observations and qualification on two runtime families remain open.
