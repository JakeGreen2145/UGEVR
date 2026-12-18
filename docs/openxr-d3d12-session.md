# OpenXR D3D12 session ownership for #44

`ugevr::openxr::D3D12Session` owns one session, identity LOCAL space and stereo color swapchain. The caller supplies a dedicated borrowed instance with XR_KHR_D3D12_enable enabled, its system and official function pointers, the producer device and direct queue, and a previously selected stereo extent and format. The caller must establish support for opaque primary stereo and maintain a monotonic generation counter across replacements. Serialize all calls on one thread without reentry.

## Startup and frames

`Create` checks the dispatch and parameters, queries the system's D3D12 requirements, compares both LUID halves and checks feature level, device health, single-node support and queue type and owning device. It retains the device and queue and binds those exact objects. The color array requests two slices, one mip and sample, and color attachment, sampled and transfer destination usage. The [frame adapter](openxr-d3d12-frame.md) documents the narrow typed RGBA8 and BGRA8 transfer subset.

Call `Poll` with a bounded event budget on each owner tick. READY begins primary stereo and initializes the image table before publishing a fresh nonzero generation. Pass that generation and increasing frame numbers to `Run`. The existing frame loop controls prediction, acquisition, bounded image wait, release and projection. A waited image can be released after queue submission. Destruction has a separate fence obligation.

STOPPING closes admission immediately. Once the copy drains, the owner ends the session once and can begin again after IDLE and READY. Loss, EXITING, missed events, LOCAL space changes, protocol teardown and explicit stop retire the owner. Check `Status()` for generation, restart scope, refusal and separate destruction results. Keep the returned frame report for raw frame errors. A failed session destruction requires instance recovery unless exiting.

## Retirement contract

`Poll` returns false on an empty queue, pending retirement or terminal state. Check `draining` and retry on a later tick. `Stop` requests permanent shutdown and returns false while a fence is pending or a signal remains unconfirmed. Polling retries the signal through Transfer. Device removal terminates the copy obligation and requires recovery. No CPU fence wait or time-based release occurs. Destruction attempts run once in swapchain, space, session order.

Prefer completing Stop before disposing the owner. If disposal happens first, the entire pending resource set stays on the owner thread's retirement list. Call `D3D12Session::Collect(instance, status)` on that thread until true, retaining the borrowed instance, dispatch, backing heaps and module throughout. A new owner on that thread refuses the same instance while collection is pending. Never exit the thread or unload with outstanding work. A permanently stalled queue retains resources indefinitely. Bound retries per tick and suspend replacement if progress stalls.

## Offline checks

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Test-OpenXRD3D12Session.ps1
```

Windows build 26300, CPU WARP 10.0.26100.10248, MSVC x64 14.29.30133, SDK 10.0.16299.0, C++17 /O2 /MD /W4 /WX. Scripted ABI callbacks check the binding, creation parameters, adapter and queue refusal, partial creation, begin and image enumeration failures, event gating, stale generations, failed image wait and independent cleanup outcomes. Queue gates hold actual WARP copies through STOPPING, loss, owner destruction and explicit stop. The test checks retained references, ordered destruction and both 13 by 7 RGBA8 eye patterns after unblocking.

No live loader or runtime, Unity handoff, game, hardware GPU or headset was exercised. Signal failure, device removal, cross-device queues, resize and other formats remain unverified here. This standalone source check changes no compatibility claim.
