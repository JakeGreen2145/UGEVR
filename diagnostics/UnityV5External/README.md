# External D3D12 projection and delivery evidence

This opt-in scene uses the [standalone Mono route](../../docs/v5-mono.md).
It contains no loader and no launch command. No external observation is
claimed. The [private scripted fixture](../UnityV5Mono/Validation.md)
cannot supply compositor evidence.

## Staging decision

**Blocked for external delivery.** The shared driver and observation
inventory is in the [SteamXR collector plan](../../docs/openxr-steamvr-collector.md). This section
records the D3D12 inputs to that inventory. Neither staging nor replay
authorizes a player build, a driver change or an external session.

[The catalog at #567](../../tools/pr_readiness/catalog.json) covers the
17 changed paths in [#562](https://github.com/JakeGreen2145/UGEVR/pull/562).
The external scene uses `v5-external-offline` for reference compilation,
shader checks and receipt controls. The native session contract uses
`d3d12-session-warp`. Changes to the shared staged header also select
`v5-copy-warp`, `v5-mono-offline` and the private `v5-mono` player.

At `bb726e7` the private player rendered 48 single-sample RGBA8 pairs
in 96 draws. Replay verified 8,192 pixels per eye, stable bindings,
restoration, release and drain. The package excluded this external scene
and used the scripted loader. External shader import, runtime binding
and compositor delivery remain open.

## Controlled validation order

1. Run the offline checks below on the exact candidate. Preserve the
   package, compiled scene references and test outcomes. The shader
   still requires the controlled player build.
2. For a separately approved `v5-mono` regression, follow the
   [Mono runbook](../UnityV5Mono/Validation.md) with the **default**
   single-sample profile, its own private loader and a fresh stage.
   Require 48 ordered pairs, 96 draws, 8192 correct pixels per eye,
   restoration, release, ordered `CCLSI` closure, independent replay,
   zero numeric exits and no remaining owned processes. Keep this
   entire stage separate from the external overlay.
3. Keep the external attempt outside the runnable queue until the
   observer and isolation requirements below are demonstrated and a
   distinct grant covers the exact loader, runtime, driver, collector,
   client and cleanup plan. Require one exclusive lease throughout.
   Refuse any ambiguous session or adapter, lost events, changed
   selection, missing stereo witness or unconfirmed shutdown. Record
   a refusal even if the application itself exited successfully.

## Offline preparation

From a clean Windows checkout with Git, Python 3.10+, Windows PowerShell,
Unity 2019.4.31f1 Hub references, VS x64 build tools, the Windows 10 SDK
with x64 FXC, .NET SDK and cached net35 reference packages, place the
[pinned BepInEx archive](../../docs/contributor-build.md) in `downloads`
or the current user's `Downloads`. No prior build or unpacked vendor
directory is required. The isolated check uses tracked sources, checks
the ZIP digest and disables package feeds in its temporary workspace.

```powershell
python -I -S -B diagnostics/UnityV5External/check_offline.py
```

Require exit zero and exactly one of each marker, `PASS V5 external overlay and shader VS PS`
and `PASS V5 external receipt controls`. FXC checks the extracted shader
model 5 entry points. Unity shader import and rendering remain unverified.
Run `scripts/Test-OpenXRD3D12Session.ps1` and the existing Mono package
suite separately under their own CPU WARP checks.

For separately approved staging use `diagnostics/UnityV5External/Prepare.ps1 -Root <fresh-directory>`
with the pinned BepInEx references prepared. This creates a scene project
and the shipping overlay without a loader.
Keep the Project and Overlay directories separate. Retain the approved
archive digest and bind the editor, the real external loader and the
runtime installation to independently reviewed identities.

## Player file inventory

The offline check compares every regular file in the generated Overlay
directory with the corresponding ZIP entry. It also exercises the
following prelaunch check on a synthetic player. Neither check launches
Unity or authorizes a runtime.

For a separately approved build, record `receipt.file_inventory(player_dir)`
before applying the overlay. Save the resulting JSON object outside the
player directory and retain its byte digest independently. Keys are
case-preserving relative paths with forward slashes. Values are lowercase
SHA-256 file digests. Keep the reviewed ZIP and its approved digest separate
from the build. After applying it to the same private player, before first
launch and with writes stopped, call

```python
files = receipt.verify_player_files(
    player_dir, clean_manifest=manifest_path, clean_sha256=approved_build_pin,
    archive=overlay_zip, overlay_sha256=approved_zip_pin)
```

The file inventory must equal the exact union of both inputs. A path
collision fails even if the bytes match. The checker rejects redirected
or hard-linked files, extra plugin DLLs, bundled loaders and misplaced
transport, injector or bootstrap files. It checks ZIP members in memory
without extracting them. The ZIP limit is 64 MiB compressed and 128 MiB
expanded. The returned player, transport and injector hashes describe
files on disk. A separate observer must still bind the actual process
and loaded modules. This check cannot establish graphics pipeline
selection, runtime isolation or the origin of a presentation.

## Admission requirements

The simulated HMD in `diagnostics/test-hmd-driver/source/test_hmd.cpp`
exposes `IVRDisplayComponent`. Its default two 1024×1024 viewports describe
a 2048×1024 output. They do not expose the final pixels. There is no
`IVRVirtualDisplay::Present` producer here. Before any external attempt,
require an independently reviewed source for one complete, top-down BGRA8
compositor surface containing both eyes from the same presentation.
Require proof of runtime isolation before the first API call, observed
manifest selection and continuous client/server IPC identity through
teardown. Configuration files and a server log alone cannot establish
those facts. Keep the observation blocked while any source is missing.

Only the exclusive validator with a separate external runtime grant can
build or run the disposable player. Require an approved clean desktop,
exclusive runtime ownership, a compatible active runtime and a separate
collector with authenticated compositor and IPC lineage before admission.
Do not change the active runtime, device settings or display. Do not use a
scripted loader, test layer, loader override, preloaded OpenXR or OpenVR
module, native bridge or active Unity XR.

The build entry is `BuildExternal.Build` in the disposable copy of Project.
Only the generated Win64 Mono player receives Overlay. Verify its inventory
and exact plugin and injector paths against the approved overlay before
launch. Require an absolute local loader outside the player and observation
directory. Use the exact argument vector from `receipt.commands` and bind
the approved command, actual process image, module inventory, logs and
numeric exits. The command builder only checks paths, loader digest and
argument shape. It grants no authority. The scene has a 20-second deadline.
Stop at first failure. Retain custody and logs until every owned process is
reconciled. No automatic retry or process termination is provided.

## What a receipt establishes

The runtime must support LOCAL opaque stereo and the two-slice RGBA8
swapchain. The production session matches the Unity device to the required
OpenXR adapter LUID and minimum feature level, and creates a separate DIRECT
queue. The observer reads `V5BoundAdapter` after each private retirement.
Supply the independently expected adapter as 16 lowercase hexadecimal
digits, high part first. Never derive the expected value from the same log.

`receipt.submitted` checks the run, PID and UTC creation ticks against the
independent client record. Require 48 retired projections, 96 eye draws,
stable nonzero generation and epoch, revision one and increasing frame
numbers and predicted display times. Skipped predictions may leave gaps.
The binding increments Pairs only after OpenXR projection end succeeds
and the private transfer completes. Neither proves visible output.

The eye-only draw encodes the first 16 bits of SHA-256 over ASCII
`generation:frame:predictedDisplayTime:L` or the corresponding R text.
Use decimal integers. Read high bit first in row-major order from the top
left. Sample both axes at 0.35, 0.45, 0.55 and 0.65 of each eye. All RGB8
channels must be at most 32 for black or at least 223 for white. Reject
equal or uniform grids. The desktop does not draw this witness.

`receipt.match_witness` checks a submitted key and the two observed grids.
It accepts only a candidate pixel match. A delivery decision additionally
requires a separately pinned original visibility record from the compositor,
the same session, exact observer and server identities, a matching IPC
timeline, capture timestamp, clean shutdown and independent review. A
client screenshot, generated eye image or reconstructed grid is insufficient.

For a retained comparison use `receipt.compare_presentation`. Supply the
session directory and independently pinned `pins_sha256`, `journal_sha256`,
`player_sha256`, client process identity, adapter LUID and `expected_present`.
The last input must come from the original presentation producer separately
from the observer journal. It contains the compositor process identity,
`frameId`, `ticks`, `luid`, `format`, `width`, `height`, `pitch` and `sha256`
of the entire top-down BGRA8 surface including padding. Keep the compositor
frame ID distinct from the selected client frame number. Never reconstruct
this input from the observer, player or grid.

The comparison requires one matching journal event, then runs the shared
verifier against the same journal digest. It joins all 48 retired rows to
the independently sampled eyes, requires an unambiguous match across the
96 masks, and checks the selected projection against the native submission.
A changed corner pixel outside the grid must fail against the original
surface digest even if the observer digest is updated. The synthetic test
selects client frame 7 from presentation 1200 and checks that removing the
presentation also fails with the full client log intact.

Both `producerProvenanceVerified` and `openXRBindingVerified` remain false.
Matching files cannot establish who acquired the surface, when the writer
finished or when the reader released it for reuse. These are separate
[producer requirements](../../docs/openxr-final-surface-evidence.md).
Preserve the
raw player log, surface, observer timeline, process and driver inventories,
numeric exits and cleanup evidence. Report the selected frame only.
Consistency of a replay cannot authenticate how the pixels were collected
or prove that all 48 submissions were visible.

## Optional grid interior check

A match at the 32 cell centers can survive a partial image. The synthetic
center-only control matches frame 7 even though every other pixel is gray.
A producer and observer can agree on the digest of that same incomplete
surface.

For the flat, top-down 2048 by 1024 layout only, call
`receipt.compare_grid_interiors` with the same arguments as
`compare_presentation`. After the existing comparison succeeds, it reads
the surface again against the verified digest. Each 1024-square eye has
16 cells at 35%, 45%, 55% and 65% of each axis. Check the center and 16
pixels in each direction, a 33 by 33 square well inside each approximately
102-pixel cell. Require all three color channels at most 32 for black or
at least 223 for white, ignoring alpha and row padding. The selected
frame key determines the expected bits.

The offline test rasterizes the whole chart using the shader's pixel-center
rule. It checks 17,424 interior pixels per eye and refuses a single
out-of-range channel at either eye's tested corner even with the center
samples intact and both digests updated. This result covers those patches
only. It cannot establish edge placement, visibility outside the patches,
clock alignment, producer provenance or actual external delivery.

## Optional latest-return correlation

For a stronger timing question, call `receipt.correlate_latest` with the
same arguments as `compare_presentation` plus `trace_sha256`. It requires
a separately pinned `projection-returns.json` from an independent native
call observer. The trace has four fields.

| Field | Requirement |
| --- | --- |
| `clock` | `observer-ticks`, the same clock and epoch as the presentation and session observations |
| `journalSha256` | Digest of the original observer journal |
| `lostEvents` | Integer zero |
| `returns` | All 48 ordered projection returns, each with the complete `key`, integer `ticks` at return and integer `xrEndFrame` result zero |

Exclude zero-layer calls from this projection list. Never derive timestamps
from the client log, predicted display time, or a compositor frame counter.
Compare all keys to the retired sequence. Require strictly increasing
returns inside the native session lifetime. A tie with presentation leaves
the order unknown and fails the check. The last return before presentation
must match both the selected stereo key and its native submission tick.

In the synthetic control, frame 7 returns at tick 70, presentation 1200
occurs at 80 and frame 8 returns at 81. Moving frame 8 to 79 leaves the
pixel evidence intact but defeats the latest-return claim. A compositor
can legitimately present an older frame. This check cannot establish
latency, discard policy, writer completion or external delivery.
`clockProvenanceVerified` remains false. No independent clock collector
or live trace is supplied here.

## Optional module history replay

`receipt.verify_module_history` joins a separately pinned
`v5-modules.json` to the existing 48-pair presentation check. Supply
the arguments for `compare_presentation`, the four approved inputs
`clean_manifest`, `clean_sha256`, `archive` and `overlay_sha256` from
the [file check](#player-file-inventory), and the independent
`history_sha256`. Replay reads retained data only. It does not require
the original installation or rewrite the player directory.

The history binds the original client image, PID and creation ticks,
the session pins digest and both package digests. Require zero lost
events and no conflicts. An observer must report competing mappings,
premature unloads and replacements as conflicts even when the final
paths and hashes match. Preserve the raw observations separately.
The ten normalized events use the lineage clock and must lie strictly
between process start and exit. See `module_capture` in
[the tests](test_receipt.py) for exact fields.

* Observe the injected assembly and native transport in either order.
  Compare paths relative to the approved player and hashes from the ZIP.
  The assembly observation requires managed visibility.
* Before opening the loader, record the selected manifest, no active
  layers or preloaded XR modules, inactive Unity XR and Built-in linear
  D3D12. Reject URP and HDRP on this route.
* Match the loader image and DLL-directory plus System32 search flags.
  Record the first lookup of `xrEnumerateInstanceExtensionProperties`
  through that loader with a null instance. The runtime image must
  match the session record and precede the observed IPC connection.
* Require instance creation before the first system query. Match the
  same instance to session creation at the original tick and to successful
  destruction after session teardown. Require successful release of the
  original loader handle before process exit.

A successful replay reports `moduleProvenanceVerified=false`. Synthetic
records can test consistency but cannot establish an independent source
for managed loads, native calls or the pre-open state. A successful
`FreeLibrary` records release of a reference. Other references may keep
the module mapped.
Neither replay nor the file check authorizes external execution.

## Optional transfer replay

Run `receipt.verify_transfers` with the same arguments as
`compare_presentation`, an independent `transfer_sha256` for
`transfers.json` and an independently retained `expected_binding`.
The binding records the session handle and stable device, DIRECT queue,
Unity frame fence and private transfer fence identities. Use the same
object ID namespace as the graphics and color records. The session handle
has its own namespace. The [synthetic fixture](test_receipt.py) shows the
exact fields in `transfer_capture`.

The trace binds the observer and player digests, reports zero lost events
and provides 48 ordered pairs keyed exactly like the player log. Within
each pair the observer must record these operations in order.

1. Stage two distinct outputs on the original device. Neither may alias
   any swapchain texture. The Unity frame ticket must exceed the previous
   completion sampled immediately before submission.
2. Collect on the original Unity fence at or beyond the ticket. Allow
   unrelated Unity work to advance the fence, but reject reversal and the
   device removal sentinel.
3. Copy those outputs in eye order to slices 0 and 1 on the private queue.
   Check every destination against the texture inventory and the selected
   pair against its exact acquired image.
4. Signal the original private fence on that queue and observe completion
   before the next pair. This serial transfer starts at zero and signals
   once per pair. A skipped prediction does not increment the fence.

The private fence protects reuse and teardown. The runtime may release
the swapchain image in queue order before CPU observation of completion.
This transfer check uses an independent acquisition record for the selected pair only. The tests
use synthetic operations and cannot authenticate a collector, establish
actual device ownership or prove delivery. Existing receipts remain valid
for their original scope without this additional trace.

## Optional image lifetime replay

Use `receipt.verify_image_lifetimes` with the transfer replay arguments,
`trace_sha256` for the [projection returns](#optional-latest-return-correlation)
and an independent `lifetime_sha256` for `image-lifetimes.json`. This is
a stricter check for a complete serial trace. Earlier evidence keeps its
original scope.

The [synthetic example](test_receipt.py) in `image_capture` uses clock
`observer-ticks`, zero lost events and three input digests (`pinsSha256`,
`transfersSha256` and `projectionReturnsSha256`). Each of the 48 ordered
`images` rows contains the full frame key, four color events and a timed
retirement observation.

1. Acquire an index in the original swapchain and wait successfully. The
   acquired texture must equal the private queue's copy destination for
   this frame, even when another image from the same chain would be valid.
2. Record the stereo write to slices 0 and 1, then release before the
   corresponding successful projection return. Wait and release have no
   index argument. Only one acquisition can be outstanding. The selected
   frame must also reproduce the original four color events exactly.
3. Observe the original private fence retirement after the return, before
   the next acquisition and before exit or swapchain destruction. The
   recorded time is the CPU observation, not the GPU completion instant.
   For the selected frame the preceding lease must already have retired
   before its independently recorded frame wait.

A new digest for a changed history cannot repair a missing release,
overlapping leases, a stale completion or a different selected acquisition.
The check establishes consistency among supplied records. It does not
authenticate the observer, prove full capture or establish external delivery.

## Optional projection series replay

Use `receipt.verify_projection_series` with the [image lifetime replay](#optional-image-lifetime-replay)
arguments and an independent `series_sha256` for `projection-series.json`.
The record contains `clock` set to `observer-ticks`, `imageLifetimesSha256`,
zero `lostEvents` and 48 ordered `projections`. The [synthetic example](test_receipt.py)
in `projection_capture` varies poses and asymmetric frusta across frames.

Each row contains the native `frame` and `views` records, the submitted
`layer` summary and the color `projection` with both subimages. The replay
uses the same checks as the independently recorded selected frame.

1. Require the first frame wait after attachment and the active session
   transition. Each later wait must follow the preceding private retirement.
   Match the prediction and successful begin, locate and end calls to the
   original session, LOCAL space and independent projection return.
2. Require valid positions, unit quaternions and flat frusta for both
   located eyes. Their poses and frusta must reach projection unchanged
   in left/right order. Motion between frames is allowed.
3. Require location before color acquisition, release before frame end
   and the original opaque stereo layer with full-size subimages at zero
   offset on array slices 0 and 1. The selected row must also match the
   separate frame, view and projection records exactly.

This checks the 48 submitted pairs only. It cannot account for unrecorded
predictions, authenticate an observer or establish that the compositor
displayed any pair. Older histories retain their existing scope.

## Optional prediction history replay

For a fresh V5 process with one active session, call
`receipt.verify_prediction_history` with the [projection series](#optional-projection-series-replay)
arguments, an independently observed `expected_last_frame` (48 through 4096)
and `history_sha256` for `prediction-history.json` (at most 4 MiB).
Use the final native prediction number, including waits that produced no
projection. Polling yields before prediction consume no number.

The record binds `projectionSeriesSha256`, `clock` equal to `observer-ticks`,
zero `lostEvents` and ordered `zeroLayerFrames`. Supply one row for each gap
from prediction 1 through the last submitted pair. Each row carries the full
frame `key`, the private `fence`, its `completed` value at frame end and the
following normalized `events` with successful results on the original session.

* A false `shouldRender` requires wait, begin and end only.
* A true `shouldRender` additionally requires a successful stereo locate in
  the original LOCAL space with fewer than two views or invalid orientation
  or position. A failed locate or two usable views cannot justify this gap.
* Both paths end at the predicted display time with `layers=0`. No color
  operations belong in the gap. Completion stays at the count of previously
  retired pairs, including zero before the first transfer.

This strict profile starts after attachment and the active transition.
Waits must follow the prior zero-layer end or submitted pair's CPU retirement.
Display times increase across both paths. The final prediction submits pair
48 before exit. The [synthetic example](test_receipt.py) skips prediction 8,
loses position validity at 9 and resumes at 10 with transfer 8. This checks
consistency of supplied records only. Observer completeness and external
presentation require independent evidence.

## Optional D3D12 resource replay

Call `receipt.verify_resource_history` with the [projection series](#optional-projection-series-replay)
arguments, an independent `resource_sha256` for `resource-history.json` and
`expected_eyes`, the original ordered pair of Unity texture IDs. Obtain
those IDs separately from the trace. Use stable allocation identities in
the transfer record's object namespace. A recycled pointer cannot identify
a new allocation. The [synthetic example](test_receipt.py) is
`resource_capture`.

The history binds `projectionSeriesSha256`, zero `lostEvents`, the two
`eyes`, the complete ordered `swapchain` texture inventory and 48 `pairs`.
Each pair repeats the original frame key and records staging descriptors
and two ordered command streams.

* Both Unity eyes must be single-sample render targets on the original
  device at the negotiated extent. Both use the same RGBA8 storage
  (UNORM 28 or TYPELESS 27) with independently recorded linear UNORM
  views. Swapchain targets are typed two-slice render targets.
* [V5 staging](../UnityV5Copy/Copy.cpp) creates two fresh committed
  default-heap textures per submission. Match their identities to the
  Unity ticket. Check both input state declarations, full-resource copies
  and transitions from COPY_DEST to COPY_SOURCE in eye order.
* [The private transfer](../../src/D3D12Transfer.cpp) transitions the
  acquired target from RENDER_TARGET to COPY_DEST, copies full slices
  from the corresponding staging textures, then restores all subresources
  before the recorded private fence signal. Require the original queue,
  fence and value even on the last submission.

This profile checks recorded commands and descriptors. It cannot prove
that the observer captured every command, rule out overlapping physical
memory or establish external presentation. Earlier replay profiles do not
require this additional record.

## Optional callback and shutdown replay

Call `receipt.verify_callback_history` with the [resource replay](#optional-d3d12-resource-replay)
arguments, a separate `callback_sha256` for `callback-history.json` and
independently recorded `expected_dispatch`. This profile covers one fresh
Mono process with a stable device epoch, one eye binding and separate
issuer and renderer thread IDs. It excludes resets and thread handoffs.

The record contains `resourceHistorySha256`, zero `lostEvents`, `clock` set to
`observer-ticks`, the original `dispatch` (issuer, renderer and reserved
producer event ID), `boot`, 48 ordered `pairs` and `close`. Use the normalized
milestones in [callback_capture](test_receipt.py). Record successful
transitions once, omitting pending polls. Preserve duplicate deliveries
and failed transitions so replay refuses them.

* After client start and before session creation, the issuer posts boot
  with ID zero. The renderer reserves one event ID and the issuer confirms
  initialization in the same epoch.
* Between each stereo locate and color acquisition, bind the scheduled
  eyes and frame key to the GL serial, renderer delivery, producer token,
  Unity execution ticket and issuer collection of both staging textures.
  The GL serial and producer token each start at one in this profile.
  They advance per staged pair even when prediction numbers skip. The
  reserved producer event ID stays fixed. The synthetic example uses
  serial 8 on prediction 10. Its missing predictions require the separate
  [prediction replay](#optional-prediction-history-replay) to explain.
* Match each issuer retirement to the original private fence, value and
  CPU observation time. After session destruction the issuer posts a
  zero-ID marker. Require renderer drain and callback unregistration
  before successful close, native detachment and both managed texture
  releases in left/right order before process exit.

These synthetic records exercise the ordering checks. They cannot
authenticate the observer, establish quiescence after unregistration,
or demonstrate that a compositor presented an image.

## Shutdown and refusal

Only the issuer may call `V5ExitAfter`, using the final retired identity.
The first call requests exit once and suppresses further predictions.
Subsequent updates poll at most 16 events each. Require a matching
`STOPPING` event and successful `xrEndSession` within 90 updates and the
scene deadline before disabling the injector. Keep the original request
and transition rows even if an independent trace selects fewer calls.

An early failure attempts the same injector cleanup. If the owner cannot
confirm detachment and target release, the scene logs
`V5_EXTERNAL unresolved retirement` and deliberately does not request
process exit. Treat this as a failed observation with custody still held.
The validator must reconcile all processes before release. Never use a
timeout as proof that the device, runtime or marker has drained.

The CPU WARP Package test checks pending and stale exit refusal, then one
successful request, an empty poll, STOPPING, session end and teardown.
The direct D3D12 session test separately holds the private queue pending.
Neither is an external runtime result.
