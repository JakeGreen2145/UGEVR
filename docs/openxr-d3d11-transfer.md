# D3D11 stereo transfer for #43

Run from the repository root with Visual Studio x64 C++ tools and a Windows SDK.

## Adapter contract

Inside `Adapter::WriteStereo`, pass the session's D3D11 device, the current frame's left and right textures and the array texture selected by the successfully waited image index to `ugevr::openxr::CopyStereoD3D11`. Return true only for `TransferResult::CopiesIssued`. The acquired image index selects the texture. Its slices 0 and 1 always receive left and right respectively.

The caller owns frame and generation checks, acquire/wait/release, resource lifetime and synchronization. Supply live borrowed COM pointers on the serialized immediate-context owner after eye rendering, with resources unmapped and ready for copy. The transfer retains no borrowed references across calls. It cannot inspect wait status or infer view encoding, alpha semantics or orientation. Native producers can declare bottom-up color with `EyeOrientation::BottomUp`. Unity already handles orientation in its projection and uses the top-down default. Depth submissions require aligned top-down color.

Direct copies require three distinct resources on that device, equally sized, single mip, default usage, render-target bindable, with zero CPU access and miscellaneous flags. Eyes have one slice each and the target has two. Sample count must be one with quality zero. By default all formats must match exactly and be one of these DXGI formats.

- `R8G8B8A8_UNORM`
- `R8G8B8A8_UNORM_SRGB`
- `B8G8R8A8_UNORM`
- `B8G8R8A8_UNORM_SRGB`

The default queue rejects typeless eyes. Unity 2019.4 can allocate
`R8G8B8A8_TYPELESS` storage for a linear ARGB32 RenderTexture. When both
eye views are ARGB32 with sRGB disabled, the scheduler uses the explicit
`UgevrXr11QueueLinearRGBA8` entry point. This declaration travels with the
frame ticket. Only matching RGBA8 sources (both typeless or both UNORM)
can use that entry point. The session validates the entire runtime image
table against its negotiated typed format before publishing a generation.
Matching typeless runtime storage is accepted only with that explicit
format. A differently typed image, even in the same family, is refused.

The exact path preserves bytes and row order. Both eyes pass validation before
either copy. Matching typed eyes can use this path even in a session set up for
sRGB conversion. The verified shared-image route also accepts producer-verified
typeless eyes and runtime sharing flags. It only copies and creates no views.

For negotiated render targets the eyes must agree with each other. A different
target extent uses nearest-neighbor scaling. A row flip or typed format change
also uses a shader. Matching MSAA inputs resolve directly to the two slices
when possible, otherwise each resolves into a reusable single-eye texture
before drawing. A draw also uses this texture for eyes lacking shader-resource
binding. Unnegotiated copies retain their strict layout and format checks.

### Gamma scene to sRGB

The Unity view is non-sRGB in both scene modes. In Gamma its bytes already
represent display codes. For 29, direct subresource copies preserve them.
For 91, the shader loads the RGBA8 UNORM views without decoding and writes
two BGRA8 UNORM slices in a generation-owned intermediate. The command
list unbinds the views and copies the array to the compatible waited BGRA
image. No UNORM alias of a typed sRGB target is required. The consumer's
sRGB read decodes RGB once. Alpha is always an ordinary UNORM channel.
When both sRGB formats are available, Gamma selects 29 even if 91 appears first.
At 2528 × 2704 per eye this avoids two repack draws, one full stereo
`CopyResource` and a 52.15 MiB packed array. Two eye-to-slice copies remain.

### Linear scene to sRGB

The [Built-in route](openxr-d3d11-host.md) permits conversion only when
28 is absent and the producer explicitly allows it in a Linear project.
The frame owner prepares
shaders and a deferred context once per running generation. After a successful
wait it validates both eyes and creates all four views before recording any
draw. Two full-screen triangles load unfiltered UNORM texels by pixel index.
The negotiated sRGB render target views encode RGB and pack RGBA or BGRA,
preserving linear alpha. Executing the command list restores immediate
context state. Failed setup never falls back to reinterpreting linear bytes.

If command-list completion fails, the owner discards the recording and
attempts to create a clean deferred context. The failed frame releases its
image and ends empty. A successful replacement lets the next pair proceed.
If no context remains, the generation retires after frame cleanup. Ordinary
input refusals leave the context intact. The scripted D3D11 frame contract
injects a failed finish and checks both images after retry on another index.

Input refusals precede both writes. The two D3D11 copy calls return void. Success means both commands were issued with no device removal observed. It cannot guarantee completion. Device loss detected after submission can leave partial work and requires owner recovery.

### Depth and OpenVR

Float depth still needs D24 conversion. Sampling a shader-readable typeless
depth plane directly saves one full-eye copy per eligible eye. When both eyes
qualify, a fresh generation needs no depth scratch texture. DSV-only sources
share a single scratch texture. Optional depth verification and motion history
have separate lifetime requirements and retain their copies.

OpenVR submits both original eye pointers with orientation in the UV bounds.
Staging is confined to capture requests. The pre-submit flush dispatches Unity
writes and the post-submit flush dispatches work queued by the compositor or
overlay before the next wait or handoff. Both remain, along with the separate
drain and fixture completion fences.

## Evidence

Run `scripts/Test-OpenXRSpaceWarp.ps1` for the direct transfer WARP contract.
Set `UGEVR_BENCH_TRANSFER=1` to compare Gamma repacking and direct transfer at
2528 × 2704 per eye. It reports the median time per pair over nine fenced
five-pair batches after two warmups. WARP measures software rendering only.

The standalone executable requests only D3D11 WARP. It reads staging rows for both destination slices and the original eyes, checks texture reference counts, and checks refusals with sentinel pixels where a target exists. MSAA target readback uses a test-only resolve. The desktop run used Windows build 26300, WARP 10.0.26100.10248, MSVC tools 14.29.30133 and SDK 10.0.16299.0, x64 C++17 /O2 /MD /W4 /WX.

The scheduler contract additionally drives the production host through a
scripted loader. It compares every output pixel to a CPU sRGB calculation
within one code value for Linear RGB. Gamma and alpha must match exactly. It checks the original
eyes, restored topology, refusal sentinels and release/end order. These
synthetic checks do not establish external runtime or headset presentation.
