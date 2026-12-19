# D3D12 shared texture retirement on CPU WARP

Run `./diagnostics/UnityV5Shared/Test.ps1` on Windows with x64 MSVC, the
Windows SDK and Unity 2019.4.31f1 plugin headers. The command creates a
private output directory under `build`. No editor, player, registered
driver, runtime or external handle is needed.

The fixture explicitly selects WARP. Two DIRECT queues on the same
device exchange one 2048×1024 BGRA8 surface. The fixture creates unnamed
NT handles for its committed texture and writer fence, reopens both with
`OpenSharedHandle` and closes the handles immediately. The reader retains
the imported COM references. No caller can supply a handle.

1. Delay the writer behind a gate. Refuse access before its queue
   signals 17 after returning the texture to COMMON. Require the current
   generation, presentation ID, exact completion value and importing
   device LUID. An already advanced fence cannot qualify an old record.
2. Copy the imported surface to a padded readback footprint and split
   both viewports into private COPY_SOURCE textures. Wait for the split
   fence before passing either texture to
   [Transfer::CopyStaged](../../src/D3D12Transfer.cpp). Check its stale
   generation refusal independently. Delay the transfer and require
   Pending before lifting its gate and observing Complete.
3. Hold the [V5 readback](../UnityV5Player/Readback.inl) behind a second
   reader gate. Compare every pixel of both slices and every packed row.
   Refuse early retirement. A generation change while work is pending
   permanently suppresses output. A denied retirement keeps the import
   pinned until explicit reconciliation and still produces no output.
4. After both readbacks complete, present otherwise positive acknowledgements
   with a different generation, adapter LUID, frame ID or writer fence value.
   Each must leave both imported references held. Only the original key
   can release them, and that late reconciliation cannot publish a raster.

The positive case retains `retirement.json` separately from `warp.json`
and `warp.bgra`. The upload and packed rows use 8192 bytes, the mapped
side-by-side footprint uses 8448, and each V5 slice uses 4096. The test
checks the complete raster against the independent D3D11 WARP pattern.
The two 4×4 words are 9e07 and fc5c. They identify synthetic application
frame 7 of 48 at 77777777 ns. Presentation ID 1200 and tick 80 are fixed
fixture values. The [V5 evidence reader](../v5_projection_evidence.py)
can check this synthetic correlation through the shared collector.

This proves local D3D12 import and retirement only. The fixture owns the
writer, device and synchronization protocol. It cannot authenticate a
compositor, infer readiness from a foreign handle, or establish external
delivery. The [observer and isolation prerequisites](../../docs/openxr-steamvr-collector.md)
still apply.
