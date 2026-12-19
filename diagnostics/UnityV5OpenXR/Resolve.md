# Four-sample stereo resolve on the V5 native route

The standalone [V5 copy DLL](../UnityV5Copy/README.md) exports `V5Resolve4x`
with the same signature as `V5Stage`. A native host opts in by selecting that
function for the `stage` member of [Producer](StagedD3D12OpenXR.h). Keep the
producer, take and cancel functions bound to one DLL for the entire session.
Refuse a missing export or a rejected ticket. Never fall back to copying a
multisampled surface.

Use two distinct, nonaliasing 2D render targets on the same single-node device.
Both eyes and the requested output must use the same typed linear format,
`DXGI_FORMAT_R8G8B8A8_UNORM` or `DXGI_FORMAT_B8G8R8A8_UNORM`. The OpenXR
runtime must advertise that exact format. Both inputs need equal extents,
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
back in memory order as follows. The BGRA shader also varies green and alpha
between eyes to detect channel substitution.

| Typed format | Left bytes | Right bytes |
| --- | --- | --- |
| RGBA8 | 63, 0, 189, 255 | 189, 0, 63, 255 |
| BGRA8 | 189, 32, 63, 128 | 63, 160, 189, 240 |

A separate spatial pattern checks bounds and slice order for both single-sample
copy and resolve. An RGBA-only runtime must reject BGRA session setup before
creating a swapchain. Resolve rejects single-sample or mixed pairs, aliasing,
extent mismatch, typeless inputs, sRGB and mismatched format requests.
Both formats exercise delayed fences and teardown on CPU WARP.

The player builds exclude this export. The existing `V5Stage` and default
Mono camera continue to require single-sample eyes. The separate
[Mono opt-in](../../docs/v5-mono.md) uses an instance-bound internal stage.
It remains RGBA8-only and accepts matching typeless textures only with an
explicit linear RGBA8 view and direct multisample binding from the managed
owner.

BGRA8 coverage is limited to the standalone WARP checks. The packaged RGBA8
route passed a [controlled Unity player observation](../UnityV5Mono/Validation.md#controlled-resolve-at-66cb621)
at `66cb621`. Each eye resolved one red and three blue samples to the
expected RGBA value across 256 chart pixels per pair. The private loader
verified the output without connecting to an external compositor.

## Single-sample sRGB copy on CPU WARP

The same linked test runs `srgb-rgba` and `srgb-bgra` through `V5Stage`.
The source render-target view encodes linear RGB once. The left clear uses
(0.5, 0.25, 0.125) with alpha 0.2 and the right uses (0.25, 0.125, 0.5)
with alpha 0.8. Readback checks every pixel of the two 13×7 slices after
the private queue retires. Midtones reveal an extra color conversion and
distinct linear alpha values identify the eyes.

| Typed format | Left bytes | Right bytes |
| --- | --- | --- |
| `R8G8B8A8_UNORM_SRGB` | 188, 137, 99, 51 | 137, 99, 188, 204 |
| `B8G8R8A8_UNORM_SRGB` | 99, 137, 188, 51 | 188, 99, 137, 204 |

The test requires the matching scripted swapchain. A linear-only runtime
fails session setup. A linear destination, swapped channel order or mixed
linear and sRGB inputs must fail before scheduling. This coverage applies
only to typed standalone copies. Four-sample sRGB resolve remains refused.

## Reusing typeless eyes across sessions

The `views-rgba` and `views-bgra` cases each keep the same two single-sample
typeless textures on CPU WARP across three private scripted sessions.
The host explicitly selects matching render-target views and swapchain
formats in linear, sRGB, then linear order. The producer cannot infer the
view from typeless storage. It rejects typeless output, a different channel
family or a mixed typed and typeless pair.

The same clears used above must yield linear RGBA bytes (128, 64, 32, 51)
and (64, 32, 128, 204) in the first and third sessions. BGRA reverses red
and blue. The middle session must yield the sRGB table above. Each session
uses frame number one with a fresh generation and revision. The check
rejects stale identities and delivers the preceding callback while the
replacement ticket is armed. Both inputs stay retained behind the producer
fence and both staged outputs behind the private queue fence. The host
finishes readback and stops the session before changing views.

This exercises the standalone native copy contract on one healthy device.
The Mono player still requires a linear RGBA8 view.
