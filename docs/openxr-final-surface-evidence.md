# Final stereo surface and two-family OpenXR evidence

**Neither family currently qualifies.** The shipping simulator lacks a final
image source. The project also lacks a pinned, isolated Monado build with a
working software graphics path. The following analysis assumes no change
to drivers, runtime registration or the desktop environment.

## Where the final image could come from

| Family | Candidate observation point | Decisive constraint |
| --- | --- | --- |
| SteamVR | [Valve's virtual display interface](https://github.com/ValveSoftware/openvr/blob/master/docs/Driver_API_Documentation.md#ivrvirtualdisplay) hands a final composited backbuffer to `Present` with a compositor frame ID. | Valve requires a DisplayRedirect tracked device and a manifest declaring `redirectsDisplay`. The [current provider](../diagnostics/test-hmd-driver/source/test_hmd.cpp) registers an HMD and optional hands. Its [manifest](../diagnostics/test-hmd-driver/driver/driver.vrdrivermanifest) lacks that flag. An additional device serial would also fail the [inventory audit](../scripts/Assert-SteamVRDriverInventory.ps1). Keep that refusal. |
| Monado | The main compositor's [comp_target](https://monado.pages.freedesktop.org/monado/structcomp__target.html) presents the acquired target image by index and carries synchronization information. | A simulated-only build would need a target that actually renders, exposes both final eye regions and supports a synchronized software readback before reuse. The [null compositor](https://monado.pages.freedesktop.org/monado/group__comp__null.html) supplies no qualifying stereo image here. An index can be recycled across frames. |

In SteamVR, a shared texture handle does not establish copy completion.
Valve recommends queuing work in `Present` and deferring blocking work to
`WaitForPresent`. The adapter, texture type, synchronization protocol,
virtual vsync owner and timing impact would all need independent review.
Two separate mirror reads cannot establish a single presentation here.
Neither a desktop screenshot nor an application's submitted texture is an
acceptable substitute.

In Monado, verify the target's acquire and present pair and its actual
render-complete synchronization, including the timeline value if used.
Require a software graphics implementation compatible with the application's
D3D resources and the compositor. A [simulated HMD](https://monado.pages.freedesktop.org/monado/simulated__interface_8h.html)
only addresses tracking. A [service-disabled build](https://monado.freedesktop.org/getting-started.html)
would still need an audited device list excluding physical discovery.
An in-process compositor requires independent target instrumentation, not
SteamVR server events. There is no demonstrated Windows software-only
provider for either final surface in this checkout.

## What the CPU experiment establishes

[FinalSurfaceCopy](../diagnostics/openxr_surface_evidence.py) consumes a
single already-completed, exclusively held CPU map. The producer must supply
the observed process identity, adapter LUID, compositor frame ID, presentation
ticks, format and dimensions independently of the selection. The read lease
must exclude mutation through context exit and report failure by raising.
Mapping before completion or modifying the buffer during the copy violates
that contract. This helper cannot detect either violation.

Only a top-down, 2048 by 1024 BGRA8 side-by-side image qualifies. The helper
copies both eyes together, discards alignment bytes, releases the map and
hashes the immutable raster. The retained `present.bgra` therefore has an
8192-byte pitch even for a padded input. Keep the source pitch and original
completion evidence separately. An independent observer adds the event
sequence number. Failed acquisition, mismatched identity and failed release
consume the selection. Never substitute the next frame.

Run `python -B -m unittest tests.test_openxr_surface_evidence -v` for the
[device-free tests](../tests/test_openxr_surface_evidence.py). Synthetic
memory establishes copy and refusal behavior only. The output still needs
the [external session checks](openxr-steamvr-preflight.md), an authenticated
observer and the complete submitted-frame list. A different layout or
compositor requires its own reviewed geometry and provenance.

## R05 decision record for future evidence

[R05](wayfinder/spec-coverage.md) requires two runtime families and recovery.
Keep two separate records, one per independently verified implementation.
D3D11 and D3D12 on one runtime count as one family. Retain failed attempts.

1. **Identity and isolation.** Pin the client, loader, manifest, loaded
   runtime image and approved simulated devices. Verify selection throughout
   the client lifetime. For Valve, retain the sole private server and
   compositor identities, full transport history and final driver inventory.
   For Monado, retain the audited build configuration and loaded modules,
   active simulated driver and compositor target. Reject fallback, process
   replacement, layer insertion and observation gaps.
2. **Frame sequence.** Retain call order, numeric results and object identities
   for creation, graphics requirements, session state, spaces and swapchains.
   Follow one renderable wait/begin, predicted-time stereo locate, image
   acquire/wait, render completion, release and projection end. Record skipped
   frames separately. Correlate the observed final image with a unique pair
   of grid codes across all submitted frames, preserving the compositor ID
   separately. The v5 experiment requires its full 48-key trace.
3. **Loss and restart.** Require a runtime-originated session loss, old
   generation delivery cutoff, orderly retirement and a new session with
   fresh spaces, swapchains and calibration. Record the first successful
   replacement frame and its own presentation. Reject stale callbacks,
   handles or old frame matches. A normal request to exit is not loss.
   Keep [scripted recovery](../tests/OpenXRInjectorRecoveryContract.cs)
   as a separate regression.
4. **Feature scope.** Record action attachment, predicted-time hand poses,
   one sync per intended frame and neutral cancellation/re-admission only
   when independently observed. For depth require the negotiated extension,
   matching color/depth view indices, clip metadata, release and an independent
   depth-sensitive result. Color output alone grants neither feature.
5. **Closure.** Retain original API traces, process and observer receipts,
   output digests and verified cleanup. Separate a normal STOPPING/end path
   from the loss path. Missing evidence leaves that row open for that
   family. No runtime experiment is authorized by this plan.
