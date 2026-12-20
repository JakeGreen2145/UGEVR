# D3D12 shared texture retirement on CPU WARP

Run `./diagnostics/UnityV5Shared/Test.ps1` on Windows with x64 MSVC, the
Windows 10 SDK with `OneCore.lib` and Unity 2019.4.31f1 plugin headers. The command creates a
private output directory under `build`. No editor, player, registered
driver, runtime or external handle is needed.

The fixture explicitly selects WARP. Two DIRECT queues on the same
device exchange one 2048×1024 BGRA8 surface. The fixture creates unnamed
NT handles for its committed texture and writer fence. It checks duplicates
against both live originals before reopening them with `OpenSharedHandle`,
then closes the original and duplicate handles. The reader retains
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

## Writer identity

In `writer-binding`, an unrelated shared fence already reports 17 while the
real writer is still pending. Both offers have the same key and describe
identically shaped textures on the same device. The reader requires
`CompareObjectHandles` to match each duplicate to its corresponding live
export. Substituting either object or both, reversing the handle types or
changing the presentation ID fails before import. The correct pair still
imports once. Fresh duplicates cannot consume that offer again.

The imported reader must still wait for the original writer, verify both
full slices and retire normally. This checks one serialized, fixture-owned
offer. It cannot establish who exported a foreign handle or whether an
external compositor has finished writing.

## Surface reuse across offers

The owner keeps one slot for its allocation and shared fence. Creating a
new offer cannot bypass a pending lease. The fixture requests another
offer before the upload, after acquisition, during transfer and readback,
and after the pixel check but before acknowledgement. In `reuse`, the
reader drops its strong reference while readback is blocked. The slot
retains the same lease until the reader can resume. A failed lease stays
ineligible even after its references are released for cleanup.

After successful retirement, the slot accepts only increasing frame IDs
and writer tickets on the same generation and adapter. The writer fence
must still report the retired value. In `slot-rewind` and `slot-advance`,
the writer signals 16 or 18 after retiring 17. The next offer fails, and
restoring 17 cannot undo the observed discontinuity. Neither case exports
a raster. This serialized check cannot detect changes between observations
or enforce the behavior of an external writer.

## Fence continuity and reuse

The fixture tests two distinct outcomes on a private WARP device.

* In `rewind` and `poll-rewind`, the split has completed and the private
  readback is still blocked. The writer queue advances the shared fence
  from 17 to 18 without changing the image. A retirement request or a
  readback poll observes 18. The writer then restores 17. The first
  mismatch permanently disqualifies the raster. The original references
  remain held until the readback completes and the owner acknowledges
  the matching key. Cleanup returns no pixels and creates no output files.
* In `reuse`, the owner waits for successful retirement of presentation
  1200 before overwriting the same texture for 1201. The same writer
  fence still reads 17 when the second import first tries to acquire it.
  That is a wait for 18, not a grant to read. Both transfers check all
  1,048,576 pixels per eye. Compare every byte after the second readback.
  The first 8,388,608 bytes must still match the original pattern, and
  the second image must invert each RGB channel while preserving alpha.

Sampling can detect an observed mismatch only. A change and reversal
between samples may escape detection. This test cannot replace a producer
guarantee against reuse or supply a compositor synchronization contract.

## Reader identity and pixel refusal

Each lease owns a single readback and records its completion and pixel
counts. The fixture calls the V5 pixel checker serially because its counters
are shared scratch space. Retirement rechecks the original reader fence
alongside the shared writer fence and the owner's acknowledgement.

* `foreign-read` completes a second copy of the same target on the same
  DIRECT queue first. Its own fence reads 1 and both eyes match while
  the original readback is gated at 0. The imported references stay held.
  Once the original reaches 1, advancing the unrelated fence to 2 leaves
  the original result eligible for retirement.
* `reader-rewind` advances the original reader fence from 1 to 2 after
  both eyes matched. Retirement refuses and retains both imports.
  Restoring 1 and acknowledging the original key permits cleanup only.
* `wrong-right` copies the left viewport into both eyes. The independent
  packed readback still matches the source. The left slice matches all
  1,048,576 pixels, while only eight coincident marker bits match on the
  right. The completed pixel comparison returns `-3`. This allows release
  after acknowledgement but permanently disqualifies the image.

None of these controls writes a raster or metadata. Only the ordinary
success case exports files. The experiment exercises local software
queues with fixture-owned synchronization and no external handles.

## Stereo agreement across readbacks

The lease keeps the padded side-by-side buffer and the fence for the
original split. Even after the V5 slice comparison completes, an early
acknowledgement cannot release the import until the packed comparison
also finishes. Retirement rechecks both original completion fences.

* `stale-left` and `stale-right` retire presentation 1200 normally. For
  1201 the writer uploads inverted RGB to only one viewport and signals
  18. Both readbacks match all 1,048,576 pixels on the updated side and
  zero on the stale side. The retained first image stays intact.
* `packed-row` copies the penultimate row twice in the packed buffer only.
  Both slices match fully, but each packed half loses 1,024 matches.
* `split-rewind` advances the split fence to 2 after both comparisons
  succeed. Restoring 1 after the rejected acknowledgement allows cleanup
  only.

All four cases drain without exporting files or reopening the slot.
These checks use known synthetic images. A fence value alone cannot
establish that an external writer refreshed both eyes.

## Retained single-frame control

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
