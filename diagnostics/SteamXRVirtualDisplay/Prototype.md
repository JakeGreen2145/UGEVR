# Single-presentation prototype

This private experiment stops at the [Valve virtual-display callback](https://github.com/ValveSoftware/openvr/blob/master/docs/Driver_API_Documentation.md#ivrvirtualdisplay)
and its copy boundary. It provides no display registration, driver entry point,
runtime client, shared-handle importer or device factory. It does not change
the diagnostic provider or the [server inventory](../../scripts/Assert-SteamVRDriverInventory.ps1).

Run `./diagnostics/SteamXRVirtualDisplay/Test.ps1` for an isolated x64 build.
Each invocation uses a fresh directory under `build`. Keep the outputs private.
The default stays CPU-only. The separate [WARP fixture](Warp.md) requires
an explicit `-Warp` and runs only against generated software textures.

| Part | How it is checked |
| --- | --- |
| [SelectedPresent](SelectedPresent.h) | Implements the vendored IVRVirtualDisplay_002. The CPU test calls through the actual interface. |
| [D3D11 transfer](Staging.h) | MSVC compiles one [unlinked object](CompileOnly.cpp). The script verifies that the readback method was emitted. The default check executes no D3D11 operations. |
| [Stand-in](StandIn.cpp) | Only this translation unit is linked. The script checks the direct dependencies before running it. A memory buffer models the completed texture. |
| [Synthetic reader](CheckSynthetic.py) | Decodes the packed raster against 48 synthetic projection keys using the [scene collector](../steamxr_collector_evidence.py). It refuses swapped eyes and a missing selected projection. |

## Ownership and timing

An independent owner selects one compositor frame ID, a nonzero adapter LUID
and a UTC observation window before the callback. The prototype accepts
only the no-wait-render mode. It copies the identity and queues one transfer
in Present. No pointer into the callback survives it. WaitForPresent handles
completion and copies both eyes together. Duplicate calls poison publication
but leave the first queued copy drainable. Take is single-use after callbacks
return. The vsync clock belongs to the owner. Its counter, compositor ID and
application frame number are distinct.

The D3D11 path requires a preallocated staging texture on a dedicated
immediate context. The borrowed texture must belong to that device, with
one 2048 by 1024 BGRA8 UNORM surface, one sample and one mip. This is a
specific hypothesis for the default flat layout. No format conversion,
resampling or view inference is attempted. A successful read map is unmapped
even if validation fails. Only the visible 8192 bytes of each row survive.

The [nonblocking Map](https://learn.microsoft.com/en-us/windows/win32/api/d3d11/nf-d3d11-id3d11devicecontext-map)
loop retries only a still-drawing result during a 50 ms polling budget.
This does not bound driver call latency. A failed map or uncertain retirement
leaves the original owner responsible for the source, context and staging
object. Keep them alive for reconciliation while NeedsReconciliation is true.
Never retry with a different frame or infer successful cleanup from refusal.

## Remaining producer dependency

The callback's shared handle alone does not establish a compatible import
protocol, writer completion or a guarantee against reuse. The missing Owner
must authenticate the original compositor, supply the approved adapter and
clock, resolve that exact frame and handle under a nonblocking exclusive
read lease, and confirm retirement. No such implementation is supplied.
The synthetic callback uses compositor ID 1200, vsync counter 97 and client
frame 48. None is an observation of a real compositor.

Valve documents a DisplayRedirect device and a manifest redirect flag for
this interface. The [existing HMD](../test-hmd-driver/source/test_hmd.cpp)
and [manifest](../test-hmd-driver/driver/driver.vrdrivermanifest) do not
provide them. An unexpected activation must still fail inventory. Attaching
this class to the HMD alone cannot establish a presentation source.

The next noninvasive check is replay of an independently authenticated
retained final-surface capture with its original synchronization and process
records, if one becomes available. It must still pass the [external evidence
requirements](../../docs/openxr-steamvr-collector.md). An application texture,
two separate mirror reads or this synthetic raster cannot substitute for it.
