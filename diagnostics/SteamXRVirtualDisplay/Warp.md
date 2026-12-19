# Private WARP presentation fixture

Run `./diagnostics/SteamXRVirtualDisplay/Test.ps1 -Warp` on Windows with the
MSVC x64 and Windows SDK inputs used by the [callback prototype](Prototype.md).
Only the new executable links D3D11. It requires an explicit WARP device and
checks the software flag on that device's adapter. There is no adapter search
or alternative device path. Keep the generated files in the private build folder.

## What the fixture exercises

1. [Warp.cpp](Warp.cpp) creates all textures in this process. Callback token
   1234 selects one fixture-owned texture and is never converted to a handle.
   The source is a generated 2048 by 1024 BGRA8 raster. Its nonuniform rows,
   channels and eyes make incorrect offsets visible across the entire copy.
2. The normal transfer uses CopyResource. A second case copies that same
   extent to the left edge of a staging texture 64 pixels wider. This forces
   actual extra bytes between mapped rows even if the normal transfer is
   tightly packed. It does not assume that WARP naturally pads a 2048-pixel
   row. The capture copies 8192 bytes per row using the actual mapped pitch.
3. While the presentation owns the texture the fixture refuses overwrite and
   repeat submission. After successful unmap and retirement it refuses the
   stale lease, overwrites the source and independently reads back every
   replacement byte before taking the original snapshot. Both layouts must
   reproduce every original byte and permit exactly one take.
4. A different local token or adapter fails before acquisition. A deliberate
   owner retirement refusal after unmap leaves the transfer quarantined.
   No result, overwrite or second queue is permitted. Only the private fixture
   can discard these objects together because it owns the entire completed
   transfer and has no external writer.
5. [CheckWarp.py](CheckWarp.py) reads the padded case's packed `warp.bgra`
   and measured metadata in `warp.json`. It reuses the synthetic scene setup
   from the [#563 tests](../../tests/test_steamxr_evidence.py), discards the
   placeholder surface and supplies the WARP pixels to the unchanged
   [v5 reader](../../diagnostics/v5_projection_evidence.py). The expected eye
   colors and 48 submitted rows are calculated independently of the C++
   texture. Client frame 7 at 77777777 ns must match presentation 1200.
   A different expected LUID, 48 rows missing frame 7 and a re-pinned eye
   swap must all fail.

## Limits

The device LUID, staging pitch, copied raster and overwrite are actual software
D3D11 observations. The scene, process identity, timestamps, server history,
presentation ID and v5 projection trace are synthetic. The reader must leave
`openXRBindingVerified=false`. This does not exercise a D3D12 client.

External evidence still requires an approved final-display source, an
authenticated same-adapter texture import protocol, a writer-completion
signal and an exclusive lifetime through copy and release. Independent
compositor timing, client and server lineage, loader and runtime selection,
the original complete frame trace, sole-driver isolation and cleanup all
remain prerequisites under the [shared inventory](../../docs/openxr-steamvr-collector.md).
No driver, device registration, runtime or external texture is involved here.
