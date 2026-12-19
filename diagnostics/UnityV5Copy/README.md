# Unity 2019.4.31f1 v5 stereo copy experiment (#44)

Run from the repository root on Windows x64 with MSVC, a Windows SDK and the installed editor files.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\diagnostics\UnityV5Copy\Test.ps1
```

The script checks the editor file version (2019.4.31f1_bd5abf232a62) and three PluginAPI SHA-256 pins. It builds a temporary standalone DLL and executable, runs the scripted registry on CPU WARP and removes the build. It never launches Unity. Nothing installs this DLL or changes production routing.

## Native host contract

Use [Copy.h](Copy.h) with the same MSVC x64 ABI. The host must establish all of the following before any live experiment.

1. Serialize load, device notifications and unload on Unity's rendering/submission thread. Late initialization during UnityPluginLoad also requires that thread. Keep the registry valid through unregistration. Prevent synchronous reentry from Unity calls. Ensure the render callback runs on a v5-permitted thread. Use one serialized frame owner and coordinate reset with acquisition, handoff and subsequent consumer work.
2. Capture a nonzero V5Generation with the original stereo frame identity and texture revision. Pass V5Stage two distinct, live, nonaliasing Unity-tracked ID3D12Resource pointers on that single-node device. Both must be matching 2D render targets with only ALLOW_RENDER_TARGET, default layout, one slice, one mip and one sample. Request typed RGBA8 or BGRA8 UNORM or UNORM_SRGB. Each source must match the requested type or both must use its typeless family. Supply the actual view interpretation for typeless data. Copying performs no color conversion. A null callback means refusal. Never relabel old resources after reset.
3. Keep Unity objects, backing heaps, residency, contents and exclusive use leased until terminal collection. COM references alone cannot guarantee this. Order both eye writes and cross-queue dependencies before exactly one IssuePluginEventAndData with the returned callback, eventId and opaque token. The DLL rechecks registry, device and fence in the callback. It declares COPY_SOURCE as both expected and current for each input. Unity must establish the expected states and track the post states. Only plugin-owned outputs receive explicit barriers, from COPY_DEST to COPY_SOURCE.
4. Poll V5Take with that token and fresh output storage under a bounded host deadline. Scheduled awaits delivery. Pending awaits the captured frame fence reaching the ExecuteCommandList return value. Unknown proves nothing. Failed and Canceled retire without eyes. Ready consumes the ticket and transfers one COM reference per eye exactly once. Attach each to a ComPtr. Keep the original frame association and reject any stale generation or revision before use. Supply a separate plugin-owned DIRECT queue on the same device, with both eyes in COPY_SOURCE. Retain them independently through consumer GPU completion and any runtime release, including across reset. Drain covers only this DLL's copy.
5. V5Cancel(token, false) suppresses handoff. Use true only with independent proof the callback was never issued or definitively discarded. Reset cancels the old job. Collect with V5Take or V5Drain(false) before staging again. An outstanding ticket still needs delivery or proven discard. Submitted work still needs its original fence. A new generation's fence cannot retire it.
6. Stop producers and call V5Drain(true) to seal staging and cancel remaining work. Retry within a deadline. Join callbacks independently before unload and guarantee notification quiescence at unregister. On timeout or Uncertain retain the module and leases. An invalid or already completed pre-submit fence value returned by ExecuteCommandList, changed binding during submission, removal sentinel or observed loss during polling quarantines the slot. No later fence guess releases it. Unsafe unload deliberately retains a loader reference and refuses reload.

## Evidence boundary

MSVC 14.29.30133 and SDK 10.0.16299.0 passed the x64 /W4 /WX check. The fixture resolves DLL exports, leaves queue access and next-frame prediction absent, delays worker access to the list and state array, and models two distinct incoming states. It checks withholding at one below the returned fence, asymmetric 13 by 7 RGBA8 byte readback on a second DIRECT queue after repainting the inputs, and typeless RGBA8 to typed output. It also covers invalid descriptors, stale and duplicate tickets, discard, cancellation, reset before and after execution, changed fence identity, zero return and unsafe unload.

The installed header describes expected and post states and a returned fence value. It does not establish actual player registration, thread placement, state tracking for specific native pointers, worker quiescence, or that a player signals this exact frame fence after all relevant work. These are prerequisites for live use. The fixture models those guarantees. It does not exercise a second device, actual device removal, BGRA or sRGB readback, the production plugin, Unity scheduling, hardware or either VR runtime. No compatibility cell is claimed.
