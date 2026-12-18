# OpenXR D3D11 handoff (#43)

This opt-in source boundary has no injector or package wiring. Build the native
handoff and the existing instance, session, frame, frame loop and transfer
sources together in the x64 UGEVR.OpenXR.dll host. Compile
OpenXRD3D11Handoff.cs into its managed client. No loader runs on DLL import.

## One VR frame

1. Construct D3D11Handoff on the Unity D3D11 immediate-context thread with a
   generation counter that survives owner replacement. Follow the
   [instance setup](openxr-d3d11-instance.md) through Open or Load and
   CreateSession. Keep the object at a stable address. Give managed code that
   address as an opaque IntPtr. Serialize owner operations without reentry.
2. Between frames, Poll one event per call within the host budget. Inspect
   Instance().Session() for a running generation and recovery status. Call
   Predict(generation, number) on the owner before requesting camera work.
   Use increasing positive numbers. Only Outcome::Predicted leaves a begun
   frame open. All other results are immediate reports. Poll and a second
   prediction are refused while a frame is pending.
3. On the managed thread, Take(host, out prediction) returns 1 once. A miss
   returns 0. Never reuse a previous prediction. The 120-byte sequential
   record contains the generation, number, signed predicted XrTime, common
   width and height, then left and right views. Each view carries LOCAL-space
   quaternion XYZW and position XYZ in metres followed by signed left, right,
   up and down angles in radians. These are raw OpenXR coordinates. Convert
   handedness and construct each asymmetric camera projection in the adapter.
4. Render sequential stereo from one gameplay state. Call Submit with the
   original Id and two distinct live ID3D11Texture2D pointers, or Skip with
   that Id. Both validate all three identity fields. Zero means refusal.
   A positive return is a single-use event ID. Enqueue
   `commandBuffer.IssuePluginEventAndData(OpenXRD3D11Handoff.RenderEvent(), ticket, host)`
   after the two writes on the same graphics stream, or immediately for skip.
   The native queue retains COM references. Keep Unity targets allocated
   and their contents unchanged through consumption. A reference alone cannot
   prevent reuse, or prove which camera produced the pixels.
5. The matching owner callback acquires and waits for an image only for
   submission. It uses the existing [transfer checks](openxr-d3d11-transfer.md)
   and the original located views for composition. Skip ends with zero layers.
   Read Last() on the owner after completion for the protocol and copy results.
   A ticket only acknowledges queuing. Stale, duplicate and off-thread events
   do nothing. Tickets never wrap. Replace the host at INT_MAX queued frames.

## Deadline and shutdown

Schedule an independent owner checkpoint after the expected completion event.
Call Abandon there if the frame is still pending, including if managed code
never took it, failed to enqueue, or missed the host deadline. Abandon is
safe when empty. It consumes any pending pair without acquiring an image,
ends once with zero layers and drops references. Stop does this before terminal
instance teardown. Neither waits for managed work. Existing image waits have
one bounded cleanup retry. The host must continue pumping the owner thread.
There is no watchdog or cancellation of blocking runtime calls such as xrWaitFrame.

Stop admission, call Stop on the owner, and drain managed users and all queued
events before deleting the object on the owner thread or unloading code.
A delayed callback still carries a raw address. If drain cannot be confirmed,
keep the stopped object and module resident. Preserve the generation counter
and observe restart and cleanup results before replacing the host.

## Offline check and remaining work

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Test-OpenXRD3D11Handoff.ps1
```

The script uses x64 MSVC, the Windows SDK and .NET Framework csc. It builds a
temporary DLL with scripted dispatch and invokes its exports and render
callback from C#. CPU WARP readback checks distinct eye pixels. The fixture
also checks 64-bit identity, asymmetry, single consumption, delayed callbacks,
owner affinity, skip, abandonment, reference release and stop ordering.

Unity host creation, trusted loader and format selection, event scheduling,
deadline policy, camera transforms, texture lifetime fencing, device changes
and recovery integration remain open. Validate actual image and pose timing,
restoration and physical output separately on each runtime. No live runtime,
Unity, GPU or headset compatibility is established by this check.
