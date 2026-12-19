# Four-sample stereo resolve on the V5 native route

The standalone [V5 copy DLL](../UnityV5Copy/README.md) exports `V5Resolve4x`
with the same signature as `V5Stage`. A native host opts in by selecting that
function for the `stage` member of [Producer](StagedD3D12OpenXR.h). Keep the
producer, take and cancel functions bound to one DLL for the entire session.
Refuse a missing export or a rejected ticket. Never fall back to copying a
multisampled surface.

Use two distinct, nonaliasing 2D render targets on the same single-node device.
Both eyes must have the same extent, typed `DXGI_FORMAT_R8G8B8A8_UNORM`,
four samples at quality zero, one mip, one slice, default layout and only
`ALLOW_RENDER_TARGET`. The device must report support for multisample rendering,
four-sample quality zero and resolving that format. There is no view inference,
gamma conversion or channel swizzle.

Apply the original producer's callback, thread, device and lease requirements.
For this operation Unity must track both inputs as `RESOLVE_SOURCE` on entry
and return. The engine-scheduled command list resolves each eye into its own
single-sample texture and transitions only those outputs from `RESOLVE_DEST`
to `COPY_SOURCE`. Wait for the captured producer fence before consumption.
The private queue retains its sources through its own fence. Cancellation
and reset do not shorten either lease.

## Offline verification

Run on Windows x64 from the repository root with the pinned editor headers,
MSVC and the Windows SDK.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File diagnostics/UnityV5Copy/Test.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File diagnostics/UnityV5OpenXR/Test.ps1
```

The linked WARP check draws into both 13×7 eyes using `SV_SampleIndex`.
One left sample and three right samples carry red 252. The remaining samples
carry blue 252. Every pixel of the two scripted OpenXR array slices must read
back as RGBA (63, 0, 189, 255) and (189, 0, 63, 255) respectively. A separate
spatial pattern checks the texture bounds and slice order. The checks also
cover single-sample and mixed pairs, aliasing, extent mismatch, typeless,
sRGB and BGRA refusals, delayed fences and teardown.

The player builds exclude this export. The existing `V5Stage` and default
Mono camera continue to require single-sample eyes. The separate
[Mono opt-in](../../docs/v5-mono.md) uses an instance-bound internal stage.
It additionally accepts matching RGBA8 typeless textures only with an
explicit linear RGBA8 view and direct multisample binding from the managed
owner.

The standalone export above was tested on CPU WARP. The packaged internal
route also passed a [controlled Unity player observation](../UnityV5Mono/Validation.md#controlled-resolve-at-66cb621)
at `66cb621`. Each eye resolved one red and three blue samples to the
expected RGBA value across 256 chart pixels per pair. The private loader
verified the output without connecting to an external compositor.
