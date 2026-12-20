# Unity command-buffer scheduler for OpenXR D3D11 (#43)

The standalone injector activates this scheduler through the Built-in owner.
Use a single Unity main-thread producer and the stable D3D11 owner stream
described in the [host contract](openxr-d3d11-host.md). Construct with a
trusted absolute loader path, a live Unity D3D11 bootstrap texture and the
matching explicit DXGI format. The scheduler binds the public instance
CommandBuffer.IssuePluginEventAndData(IntPtr, int, IntPtr) and static
Graphics.ExecuteCommandBuffer(CommandBuffer) before creating a host.
Missing methods raise NotSupportedException naming the required Unity API.
Older builds still need the base CommandBuffer and RenderTexture APIs.

The default constructor requires the requested format. A producer that
renders known scene values to two non-sRGB ARGB32 views can pass format 28 and
`allowSrgbFallback: true`. Only an active Linear or Gamma project enables the
[sRGB fallback](openxr-d3d11-host.md). The scheduler rechecks the color
space and both views before queueing that producer's pair.

Call Pump once per pass, including passes without camera work. Pass null to
skip or supply a RecordEyes callback. Only a taken prediction invokes it.
Record both eye writes into the supplied buffer and return true with two
distinct created RenderTextures matching the predicted dimensions and host
format. Never execute, dispose, retain or attach the buffer. Returning false
or supplying invalid dimensions or pointers discards partial commands and
queues a skip. A camera exception also attempts a skip and tick before
propagating. A refused completion leaves abandonment to the next tick.
Only one tick may be outstanding. Pump returns Pending without recording
or executing commands until the host acknowledges the previous tick.
This also covers the interval between the render thread completing a pair
and executing its subsequent tick. A missing callback requires the caller
to time out and drain. Never resubmit the buffer to force progress.
Pass results describe scheduling only. Inspect Read for native outcomes.

Keep the scheduler rooted. The caller owns all textures. Keep the bootstrap
alive through shutdown. Do not destroy, recycle, resize or overwrite the eye
pair before the next RecordEyes invocation or successful drain. Managed
references cannot prevent explicit Unity destruction. Native texture checks
and transfer remain in the host. The scheduler never destroys caller assets.

After a Pump exception or deliberate stop, call TryDrain on successive Unity
passes until true. Each retry uses a fresh buffer. Do not pump again, spin,
or unload the module while callbacks can still arrive. If execution fails
during shutdown, retain the scheduler and retry on the owner stream. Read
preserves the final cleanup snapshot after release. Fence outstanding
callbacks separately before unloading.

## Desktop checks

Run `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Test-OpenXRD3D11Scheduler.ps1`.
It runs the [host contract](openxr-d3d11-host.md) first and reuses its production DLL.
It compiles a controlled Unity surface with the production scheduler, host
and handoff, and exercises delayed events against scripted OpenXR dispatch
and CPU WARP. Two additional builds omit one required Unity method each.
Check actual game references separately with the production net35 project
and its GameManaged property. These checks do not demonstrate Unity runtime
ordering, camera correctness, physical GPU behavior or headset output.
