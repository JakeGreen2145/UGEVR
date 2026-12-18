# D3D12 stereo transfer for #44

Run the standalone x64 check from the repository root with Visual Studio C++ tools and a Windows SDK.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Test-D3D12Transfer.ps1
```

## Ownership and ordering

Create one `ugevr::d3d12::Transfer` per serialized owner and nonzero generation. Supply a single-node device and its direct queue. Check for `Ready` with `Poll()`. A failed binding or initialization returns `InvalidBinding`. Pass that same queue pointer and generation to `Copy` after both eye writes have been ordered on it. The frame owner must reject stale frame identities and associate every pointer with the generation. A raw resource cannot identify its originating frame or prove which queue rendered it.

The transfer reuses its command list and allocator after the fence completes. A failed command list reset or close discards the list before the next recording attempt.

Supply two distinct single-slice eyes and either a two-slice target (left at 0, right at 1) or two single-slice targets in eye order. All textures must be distinct, resident, backed by nonoverlapping memory and on the bound device. Keep any underlying placed heaps alive. Use matching 2D sizes and exact formats, one mip, one sample with quality zero, unknown layout and only the allow-render-target flag. Accepted formats are RGBA8 and BGRA8 UNORM including their sRGB variants. The copy preserves bytes with no resolve, scaling, color conversion or flip.

Declare the actual state of each texture, uniform across its slices. The accepted states are COMMON, RENDER_TARGET, PIXEL_SHADER_RESOURCE, COPY_SOURCE and COPY_DEST. D3D12 exposes no current-state query here. The caller must account for prior transitions, implicit decay and any external synchronization. The helper validates the whole pair, transitions to copy states as needed and restores the declared states on the same command list.

- `Queued` means the queue accepted the fence signal after execution was requested. Only `Poll() == Complete` confirms the copy fence. A new copy can reuse a completed slot. `Pending` refuses new work while a pair remains in flight.
- `SignalFailed` can follow execution. Stop submitting frames. Polling retries the fence signal without replaying copies. Treat a later completion as safe retirement only. `DeviceLost` requires owner recovery.
- Destroying a busy transfer moves its queue, fence, allocator, list and textures to a retirement list without waiting. Call `Transfer::Collect()` periodically and before unloading. It returns the outstanding count. Bound retries and stop creating generations if cleanup stalls. Unfinished work remains retained until collection observes completion or device loss. There is no automatic cleanup thread.

## Evidence and remaining integration

The desktop check used Windows build 26300, WARP 10.0.26100.10248, MSVC 14.29.30133 and SDK 10.0.16299.0, x64 C++17 /O2 /MD /W4 /WX. It explicitly requests the software adapter. It checks asymmetric RGBA8 UNORM patterns row by row in both layouts and the sources, sentinel preservation on refusal, queue identity, stale generations, invalid states and textures, mixed states, reuse and gated teardown after dropping caller eye references. Readback waits have a five-second deadline and the script bounds the executable to 30 seconds.

This isolated test does not establish barrier correctness under a debug layer, cross-device rejection on separate adapters, signal failure, device removal or other formats. Actual Unity device and queue discovery, resource state handoff, resize/fullscreen recovery, MSAA resolve and runtime format negotiation remain open.

Keep OpenVR submission, frame identity and compositor texture lifetime with the existing frame owner. For OpenXR, use the successfully waited image selected by the adapter inside `WriteStereo`. Leave acquire, wait, release and end-frame with the existing frame loop. Both integrations still need to establish runtime-specific queue ordering and safe release on failure. Copy completion alone cannot authorize runtime texture reuse. No Unity build, game, hardware GPU, runtime or headset was exercised. No compatibility cell changes status.
