# D3D11 stereo transfer for #43

Run from the repository root with Visual Studio x64 C++ tools and a Windows SDK.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Test-OpenXRD3D11Transfer.ps1
```

## Adapter contract

Inside `Adapter::WriteStereo`, pass the session's D3D11 device, the current frame's left and right textures and the array texture selected by the successfully waited image index to `ugevr::openxr::CopyStereoD3D11`. Return true only for `TransferResult::CopiesIssued`. The acquired image index selects the texture. Its slices 0 and 1 always receive left and right respectively.

The caller owns frame and generation checks, acquire/wait/release, resource lifetime and synchronization. Supply live borrowed COM pointers on the serialized immediate-context owner after eye rendering, with resources unmapped and ready for copy. The transfer retains no references across calls. It cannot inspect wait status or infer view encoding, alpha semantics or orientation. Use only when those already agree.

All three resources must be distinct, on that device, equally sized, single mip, default usage, render-target bindable, with zero CPU access and miscellaneous flags. Eyes have one slice each and the target has two. Sample count must be one with quality zero. By default all formats must match exactly and be one of these DXGI formats.

- `R8G8B8A8_UNORM`
- `R8G8B8A8_UNORM_SRGB`
- `B8G8R8A8_UNORM`
- `B8G8R8A8_UNORM_SRGB`

The default queue rejects typeless storage. Unity 2019.4 can allocate
`R8G8B8A8_TYPELESS` storage for a linear ARGB32 RenderTexture. When both
eye views are ARGB32 with sRGB disabled, the scheduler uses the explicit
`UgevrXr11QueueLinearRGBA8` entry point. This declaration travels with the
frame ticket. Only matching RGBA8 sources (both typeless or both UNORM)
can use that entry point, with a typed `R8G8B8A8_UNORM` destination.
Typeless runtime images remain unsupported.

Both whole-slice copies preserve bytes and row order. There is no scaling, UV flip, gamma conversion, alpha processing or MSAA resolve.

Input refusals precede both writes. The two D3D11 copy calls return void. Success means both commands were issued with no device removal observed. It cannot guarantee completion. Device loss detected after submission can leave partial work and requires owner recovery.

## Evidence

The standalone executable requests only D3D11 WARP. It reads staging rows for both destination slices and the original eyes, checks texture reference counts, and checks refusals with sentinel pixels where a target exists. MSAA target readback uses a test-only resolve. The desktop run used Windows build 26300, WARP 10.0.26100.10248, MSVC tools 14.29.30133 and SDK 10.0.16299.0, x64 C++17 /O2 /MD /W4 /WX.

This isolated check covers synthetic textures. Device removal, actual Unity and runtime resources, synchronization, display orientation, physical GPUs and headset presentation remain unverified. There is no shipping integration or runtime compatibility claim.
