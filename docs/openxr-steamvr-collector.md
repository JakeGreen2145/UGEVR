# External OpenXR scene and stereo inventory

**Offline only.** No external runtime is admitted. The [session reader](openxr-steamvr-preflight.md)
checks retained records. The [collector](../diagnostics/steamxr_collector_evidence.py)
derives the scene timeline and both sets of samples from separate observer
events, log bytes and one presentation per witnessed frame. It never opens a device or
connects to SteamVR. Consistency still leaves `openXRBindingVerified=false`.

## What an independent observer must supply

| Boundary | Available source | Still required before external use |
| --- | --- | --- |
| Selection | [Valve static input checker](../scripts/Test-SteamVROpenXRInputs.ps1) | Reviewed origin and hashes, actual manifest read and module load identities, no layers or later substitutions, child-only overrides. No registration changes. |
| Server | [Completed inventory](../scripts/Assert-SteamVRDriverInventory.ps1) and [driver audit](driver-isolation-audit.md) | Enforced private bootstrap before any client call, original handles, no physical discovery, one server, one approved provider and serial throughout. A Background OpenVR probe cannot stand in for the Scene client. |
| Connection | SceneCollector checks one ordered connection interval and both PID clears | A separately trusted transport observer must identify the original client and server endpoints and stable channel, signal any gap or reconnect, and retain its raw evidence. PID snapshots alone cannot establish continuity. |
| D3D11 | [Session reader](../diagnostics/steamxr_evidence.py) proposes SteamXRSession.exe with the absolute loader | A reviewed external scene producing a complete successful frame trace, actual graphics requirements and device LUID, and shutdown through STOPPING. Scripted loader receipts are ineligible. |
| D3D12 | [V5 external scene](../diagnostics/UnityV5External/README.md) and [retired projection reader](../diagnostics/UnityV5External/receipt.py) | Independently pin the v5 stage, player log and adapter. Supply all 48 retired keys from `submitted` and check the result with `match_witness`. Keep its scripted Mono checks separate. |
| Stereo capture | [Diagnostic display](../diagnostics/test-hmd-driver/source/test_hmd.cpp) declares adjacent left and right viewports with identity distortion | The driver exposes IVRDisplayComponent only. The [vendored API](../diagnostics/test-hmd-driver/vendor/openvr_driver.h) describes IVRVirtualDisplay::Present with a final backbuffer and frame ID. [The WARP fixture](../diagnostics/SteamXRVirtualDisplay/Warp.md) exercises an owned synthetic image. A reviewed compositor producer, frame ownership, safe copy synchronization and format calibration are missing. Implementing a virtual display could change presentation timing and requires separate review. |
| Exit | Original connection closing, scene exit code, server log through graceful exit | Independent reconciliation of owned process identities and descendants. No shutdown or authorization follows from this collector. |

## Offline collection and reconstruction

The [synthetic contract](../tests/test_steamxr_evidence.py) supplies both
route shapes. Run `python -B -m unittest tests.test_steamxr_evidence -v` on
Windows. No captures from a real headset or runtime are included.

1. A trusted observer starting before bootstrap retains the original server
   and compositor identities and the private run name. Feed `SceneCollector`
   contiguous one-based sequence numbers and increasing UTC ticks in 100 ns
   units. Preserve the normalized events in `observer.json` under `events`
   alongside `run`, `server` and `compositor`. Authenticate its raw digest
   separately from the session pins. The observer must report event loss,
   competing servers, selection changes and disconnects even if transient.
2. Supply `before`, `spawn`, `connected`, `attached`, `present`, `submitted`,
   `disconnected`, `exit`, `after`, `complete` once each. These are observation
   boundaries. The submitted checkpoint occurs after the selected presentation
   and before destruction. The successful native end-frame call must precede
   presentation. For each of the four checkpoints and completion, retain the
   observed log length and digest as `bytes` and `sha256`. Pass the corresponding
   original bytes separately to `observe`. Checkpoints include the pinned file
   identities and private path hash. A failed collector cannot resume.
3. At the selected present, retain one immutable top-down BGRA8 final surface
   as `present.bgra` with its raw SHA256, byte pitch, presentation adapter
   LUID, original compositor identity, ticks and independent compositor frame
   ID. Only the default flat slot zero layout is considered, 2048 by 1024
   with two 1024-square eyes. No window capture, source render texture, separate
   eye acquisitions, guessed scaling or fallback to another presentation.
4. Call `finish(projections)` with the independently verified complete ordered
   frame list from one session. The collector derives the key from the grid
   pixels. Both eye codes must individually be unique across all frames and
   sides. Compositor frame ID and OpenXR frame number are separate. Preserve
   the derived lineage and visibility records with the original submission
   and session files. Never populate missing transport observations from a
   client's own log.
5. Replay with `verify_collection(base, pins_sha256, journal_sha256, projections)`
   from `diagnostics.steamxr_collector_evidence`. The comparison reconstructs
   exact prefixes from the final log, re-samples the pinned surface, compares
   the derived records and requires the full session reader. Treat absent
   evidence or a different log vocabulary as a refusal.

## D3D11 end-frame inventory

For a bounded D3D11 fixture, derive the candidate list from retained
`xrEndFrame` observations. Use the approved first and last frame numbers
and the independent raw file digests. Never infer either bound by looking
at which rows survived.

```python
from diagnostics.steamxr_collector_evidence import verify_d3d11_trace

result = verify_d3d11_trace(
    session_directory, pins_sha256=session_pin, journal_sha256=observer_pin,
    trace_sha256=end_frames_pin, first_frame=6, last_frame=10,
    recovery_sha256=recovery_pin,
)
```

The [synthetic example](../tests/test_steamxr_evidence.py) uses frames
6 through 10. Retain `end-frames.json` with `pinsSha256`, `journalSha256`,
`recoverySha256` (null for an ordinary run), integer `lostEvents` of zero,
the exact `begin` and `end` session call rows from the lifecycle history
and an ordered `calls` list. Require one successful end per frame, at most
4096 frames, during the visible interval. Each row contains the full
frame `key`, `session`, `call`, observer return `ticks`, `result`, OpenXR
`displayTime`, `blend` and `layers`. Both clocks must advance independently.

For this fixture each end uses OPAQUE blending and one PROJECTION layer
with the original `space`, `swapchain` and ordered `slices` of [0, 1].
With end-only evidence, only the pinned LOCAL boundary can have empty
layers. The stale request has
no end call. Match the selected, skipped and resumed keys and end times
to the original records. Keep every other projection in the grid search,
including frames before the first witness and after the second. A repeated
eye code in any of them can invalidate a match.

Replay returns `endFramesSha256`, `endFrameCount` and `projectionCount`.
The digest and bounds must come from a trusted source. This consistency
check cannot establish that a live observer recorded every call or that
unwitnessed frames were presented.

### Wait-to-end frame cycles

Pass `cycles_sha256` to `verify_d3d11_trace` to check each cycle in the
same bounded range, including frames without a compositor witness.
Pin the raw `frame-cycles.json` independently. Retain `endFramesSha256`,
integer `lostEvents` of zero and one ordered entry in `cycles` per end.
Every entry has the matching `key`, an `outcome` and ordered `events`.
The [frame loop](../src/OpenXRFrame.cpp) balances a successful wait and
begin with an end even when rendering is suppressed.

| Outcome | Runtime wait | Required remaining calls |
| --- | --- | --- |
| Submitted | `shouldRender=true` | Begin, valid stereo locate in the original space, end with both slices |
| Skipped by runtime | `shouldRender=false` | Begin and zero-layer end |
| Skipped at LOCAL boundary | `shouldRender=true` | Begin and zero-layer end matching the pinned boundary |

Both skip rows use `outcome="Skipped"`. Use the existing selected frame
and LOCAL boundary event schemas. This fixture accepts only numeric zero
results, strictly ordered calls and no state or origin notification during
a cycle. Match the selected, boundary and resumed cycles to the detailed
records. A stale request has no cycle. Only submitted frames enter the
eye-code search.

Replay adds `frameCyclesSha256` and `runtimeSkips`. The latter excludes
the LOCAL boundary. The [offline examples](../tests/test_steamxr_evidence.py)
exercise frames 7 through 10 with two runtime skips or one origin change
and one runtime skip. Cycle records alone cannot establish image ownership.

### D3D11 image series

Supply both `cycles_sha256` and `images_sha256` to `verify_d3d11_trace`
to check the color path on every cycle. Pin the raw `image-series.json`
independently. Its `frameCyclesSha256` must match the cycle file. Record
integer `lostEvents` of zero and one ordered row in `images` per cycle.

* For a skipped cycle retain only the full frame `key` and empty `events`.
  Neither a runtime skip nor a LOCAL boundary permits an acquisition.
* For a submission retain the same `key`, [color events and projection](openxr-steamvr-preflight.md#color-image-ownership)
  plus the [transfer and resources](openxr-steamvr-preflight.md#d3d11-eye-textures)
  from that write. Use the session's original array swapchain and format.
  Acquire, wait, write both slices and release strictly between locate and
  end. The captured frames must also agree with their detailed records.

A released index can appear again after a fresh acquisition. Keep a
stable identity for each live texture and use a new identity for a
replacement, even if a pointer is recycled. The reader checks that each
repeated identity retains its full description, including bind flags and
storage. The [synthetic tests](../tests/test_steamxr_evidence.py) accept
a new target with a different compatible storage format and reject that
same change on a reused texture.

The result adds `imageSeriesSha256`, `stereoWrites` and `distinctTargets`.
These checks cover the serial call records. They cannot establish GPU
completion, pixel contents or compositor visibility for uncaptured frames.

### Stereo render callbacks

For the flat D3D11 fixture, pass `renders_sha256` together with the cycle
and image digests to `verify_d3d11_trace`. Pin the raw `render-series.json`
separately. Its `imageSeriesSha256` must bind the image file, `lostEvents`
must be integer zero and `renders` must contain one row per cycle.

The [D3D11 frame owner](../src/OpenXRD3D11Frame.cpp) calls
[`StereoSource::Render`](../src/OpenXRD3D11Frame.h) with a frame and two
views. Record the arguments at entry and the ordered texture identities
at return. Use the same texture lifetime identities as the write trace.

* A skipped row contains just its `key` and empty `calls`.
* For a submission retain the full `key`, [located and projected views](openxr-steamvr-preflight.md#stereo-projection-views)
  and a single entry in `calls`. Set `call` to `StereoSource::Render` and
  record the return `ticks` strictly after the image wait and before the
  stereo write. Retain `frame` with `generation`, `number` and `displayTime`,
  the ordered input `views` and returned texture pair `eyes`.

The reader compares each eye's pose and frustum across locate, render and
projection. It checks the returned pair against the producer and actual
write arguments, and compares witnessed frames with the original view
records. Replay adds `renderSeriesSha256` and `stereoRenders`. The
[offline tests](../tests/test_steamxr_evidence.py) cover both ordinary and
recovery intervals. Matching arguments cannot establish which pixels the
renderer drew or whether the GPU finished.

## D3D11 recovery witness

To check a second presentation after a [LOCAL origin change](openxr-steamvr-preflight.md#local-recovery-replay),
supply the independent recovery digest to the collector.

```python
verify_collection(base, pins_sha256, journal_sha256, projections,
                  recovery_sha256=recovery_sha256)
```

Keep one authenticated journal and IPC connection. Insert a `recovered`
event between `present` and `submitted`, with consecutive sequence numbers.
Use the same event fields as `present` and pin the complete `recovered.bgra`
separately in that event. The compositor and adapter must match. The
compositor frame ID must increase, though intervening presentations are
allowed. Capture after the resumed submission, before the submitted
checkpoint and before any subsequent session state transition. A single
pinned focus change between the first capture and boundary wait is
allowed. Both captures must precede any loss of visibility.

Supply the complete independently checked projection list across both
generations. Only the original and resumed keys may straddle the change
as adjacent submissions. The skipped frame has no projection. Both eyes
of each surface must identify the expected key uniquely across the entire
list. Splitting the list by generation would hide cross-generation grid
collisions. The [synthetic controls](../tests/test_steamxr_evidence.py)
include a collision between an earlier left eye and the resumed right eye.

Successful replay adds `recoveredCompositorFrameId` and
`recoveredPresentationTicks` alongside `recoveredSubmission`. This
checks consistency of retained samples. Producer authentication, safe
capture and independent trace completeness remain external requirements.
Default collection and V5 still require a single presentation.

## Retained V5 presentation

For D3D12 use [verify_presentation](../diagnostics/v5_projection_evidence.py)
instead of supplying a hand-selected list of projections. The caller must
obtain the exact client image path, SHA-256, PID, UTC creation ticks and
adapter LUID independently. Pin the complete player log separately from
the session and observer manifests.

```python
from diagnostics.v5_projection_evidence import verify_presentation

result = verify_presentation(
    session_directory, pins_sha256=session_pin, journal_sha256=observer_pin,
    player_sha256=player_log_pin, client=observed_client, luid=expected_luid,
)
```

The reader checks all 48 ordered retirement rows and 96 draws, including
the request to exit, STOPPING, session end and closure. It joins one
presentation to those keys using the original surface and checks the
pinned visibility record again. Keep the returned projection list digest,
selected key and compositor frame ID distinct. The two frame numbers
belong to different producers.

The synthetic test uses frame 7 and compositor ID 1200. Passing it proves
only that the records agree. The reader leaves `openXRBindingVerified`
false. External acceptance still requires the independent sources in the
inventory above, trusted capture provenance, verified isolation before
the first client call and reconciliation of every owned process.

## Second family feasibility

Monado provides a [simulated HMD and controller interface](https://monado.pages.freedesktop.org/monado/simulated__interface_8h.html).
Its [build guide](https://monado.freedesktop.org/getting-started.html) documents
disabling the service with `XRT_FEATURE_SERVICE=OFF`. Its [changelog](https://monado.pages.freedesktop.org/monado/_c_h_a_n_g_e_l_o_g.html)
describes initial Windows D3D clients and a null compositor for software
Vulkan CI. Those separate capabilities do not establish an interoperable
software-only Windows graphics stack.

No reviewed Monado build or manifest was found in the repository or the
local project tool cache. A simulated-only, in-process build is a candidate
for lifecycle work. Require a pinned source and build manifest excluding
physical drivers and discovery, plus an independently pinned loader and
software graphics implementation. A null compositor cannot demonstrate the
required final stereo image. For M4, first establish D3D texture sharing and
adapter compatibility with a software compositor that actually produces
observable stereo frames. Use a separate family-specific lifecycle reader.
Only the marker pattern and frame matching can be reused without assuming
Valve-specific process topology.
