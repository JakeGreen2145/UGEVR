# OpenXR D3D12 waited stereo transfer for #44

`ugevr::openxr::D3D12Frame` adapts a running primary stereo session to [FrameLoop](openxr-frame.md). Supply the owning instance's dispatch, space, blend mode, color swapchain and the exact `XrGraphicsBindingD3D12KHR` used to create the session. Use a fresh nonzero generation for each binding. The adapter borrows the OpenXR handles and enumerated images. [Transfer](d3d12-transfer.md) retains the single-node device and direct queue. The session owner must establish adapter compatibility and the actual queue identity.

## Frame ordering

Initialize once and serialize calls without reentry. Use `Run` or pass the exact prediction from `Predict` to `Finish` with a source or null to skip. Only a successfully waited, in-range image reaches the copy path. The source supplies two distinct eyes for that frame and those views, their actual uniform states and the queue on which both writes were submitted. Keep the pair alive through Finish and any backing heaps alive through completion. No enumerated image may be an eye.

If a focus or size change invalidates the producer after prediction, the
Unity scheduler accepts `AdvanceXR(XRStep.Skip, frame)` for that exact
non-Steam prediction. It ends the frame empty and returns to Ready after
the callback. A stale frame or repeated skip is refused.

The non-Steam Unity scheduler permits one replacement per activation on
explicit session loss or a valid changed runtime extent. It drains the queue,
checks destruction results and reopens on the same Unity binding. Continue
fence polling while Copying. After replacement, read the new dimensions and
generation before producing fresh eyes. Repeated loss, device changes and
unconfirmed cleanup cannot authorize another automatic start.

Request a two-slice color array with color attachment, sampled and transfer destination usage. The strict transfer subset accepts only the render-target resource flag, matching typed RGBA8 or BGRA8 UNORM including sRGB, one sample, one mip and identical dimensions. Additional runtime flags or typeless images can cause refusal.

[XR_KHR_D3D12_enable](https://registry.khronos.org/OpenXR/specs/1.1/html/xrspec.html#khr_d3d12_enable-state) specifies render-target state and availability on the binding queue at wait and release. Transfer transitions the eyes to COPY_SOURCE and the selected array to COPY_DEST as needed, copies left and right into slices 0 and 1 and restores all states on the same command list. The loop releases after submission on that queue. Only a queued pair and successful release allow projection. A copy refusal still releases the waited image and ends empty. The report separates transfer status, image index, protocol outcome and raw cleanup results.

## Opt-in SpaceWarp producer

Set both `UGEVR_OPENXR_DEPTH_HANDOFF=1` and `UGEVR_D3D12_DEPTH_CAPTURE_SUBMIT=1`
before starting the Unity D3D12 scheduler. The trusted producer supplies an
`XRSpaceWarpFrame` to `AdvanceXR(Finish, ...)` for the exact prediction.
Supply private, full-eye D32 depth snapshots in COPY_DEST and RGBA16F motion
in RENDER_TARGET, already ordered on the session queue. Keep all four immutable
until the fence retires. Supply finite metric clips, scene draw counts,
the app-space pose delta and verified same-surface RGB NDC deltas
(`Encoding=4`, `VerifiedHistory=1`). Raw Unity UV motion is ineligible.

The host requires both runtime extensions and matching auxiliary swapchains.
A rejected handoff never attaches stale layers. An issuer can skip the
prediction if it lacks valid motion, or use the ordinary color-only finish.
The scheduler does not infer motion from color or install scene capture hooks.
The V5 staged transport has a separate queue and remains color-only.

## Retirement

A queued copy can still be executing at release. A pending fence blocks further copies before calling the source. Stop on teardown requests and call `Stop()` before destroying the adapter. It closes an outstanding prediction and returns the transfer status. Keep the swapchain, session and backing storage alive while Pending or SignalFailed. Poll on the serialized owner with bounded retries. A failed signal can follow execution and polling retries only the signal. Ready or Complete clears the copy obligation. DeviceLost requires device recovery. Handle outstanding XR images and runtime teardown separately.

If the adapter must go away first, retain the parent handles and heaps and call `d3d12::Transfer::Collect()` until no retired work remains before destroying them or unloading. Stop creating generations if progress stalls. COM retention alone cannot keep an OpenXR handle valid.

## Offline evidence

Windows build 26300, CPU WARP 10.0.26100.10248, x64 MSVC 14.29.30133, SDK 10.0.16299.0, C++17 /O2 /MD /W4 /WX. Scripted official ABI callbacks check structure headers, prediction, call order, projection and cleanup. The release callback reads both 13 by 7 RGBA8 eye patterns on the binding queue. Checks cover untouched sentinel pixels, stale generation, wrong queue, alias and state refusals, timeout, invalid index, session loss and independent release/end errors. A gated queue exercises pending refusal, owner destruction, retained references and eventual stereo readback and collection.

No loader, live runtime, Unity, game, hardware GPU or headset was exercised. Session creation, real producer state and queue handoff, debug-layer validation, signal failure, device removal, resize, other formats and physical compatibility remain unverified. No compatibility cell changes status.
