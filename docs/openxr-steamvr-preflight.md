# SteamVR OpenXR input preflight

The desktop SteamVR installation contains a Valve-signed loader candidate
reported as version 1.1.62.0. Its x64 manifest points to
`bin\vrclient_x64.dll`. The comparison archive used for the controlled color
matrix contains both injector binaries and passes the static package checks.
The repository's `unityvrtest` driver built with the local x64 tools.

| Input | Observed identity |
| --- | --- |
| Loader SHA256 | `6e3d17b5ae139b964612acfdc1a188fc8823539f8ba0de2bc6693206dfa8ae3c` |
| Loader signer thumbprint | `ECFF2F423B725E9F2C3BAEAAB28A13BE6A2FBCBF` |
| Manifest SHA256 | `10469bd078bff1b81e106de79d7fad3b4803a7a540997c59e576daec70a1f984` |
| Runtime client SHA256 | `d38e5417712412336e63205569811fd36af87a57b07e8a2882019c4beb738b67` |
| Comparison archive SHA256 | `8c7acf58a04b9b42239e25304cb3b82de5698d7654ff95190474001d77379ce9` |

Review loader provenance separately before authorizing use. Authenticode
identifies the Valve publisher. The version and signature alone do not
establish the loader source revision.

## Static verification

Build the diagnostic driver with `diagnostics/test-hmd-driver/build.ps1`.
Supply a separately reviewed JSON pin file with `loaderSigner` and a
`sha256` object containing `archive`, `manifest`, `loader`, `client`,
`server`, `monitor`, `compositor`, `driver`, `driverManifest` and
`driverSettings`. Pin the compiled driver for the exact worktree used for
validation. Its build embeds the worktree's pose-file path.

```powershell
./scripts/Test-SteamVROpenXRInputs.ps1 -RuntimeRoot $steamVR -Archive $zip -Pins $reviewedPins
```

The checker emits the resolved inputs and verified hashes as JSON. Keep that
receipt with the candidate inputs for a subsequent isolation review.

## Isolation gate

`Use-IsolatedTestHeadset.ps1` supplies a private driver registry and
configuration through `VR_PATHREG_OVERRIDE`, `VR_CONFIG_PATH`,
`VR_LOG_PATH` and `VR_OVERRIDE`, with `unityvrtest` as the forced driver.
The corresponding stop script verifies process provenance and simulator
serial before shutdown. Its OpenVR procedure does not establish that the
SteamVR OpenXR client uses those same process-local paths when it initializes.
The current test driver manifest also declares wildcard HMD presence.
Static verification cannot attest which drivers a brokered runtime would
activate. Do not execute the packaged OpenXR player on this basis.

The next prerequisite is an explicitly authorized, isolated runtime
bootstrap that establishes the exact server PID, private config and log
paths, loaded drivers and simulator serial before any player test. Require
proof that the runtime can stay bound to that server for the full run, with
no system registration changes or physical driver discovery. The proposed
player environment would select the pinned manifest via child-only
`XR_RUNTIME_JSON` and pass the absolute verified loader via `-ugevrOpenXR`.
There is no scripted fallback.

Once that gate is established, record successful projection submissions,
independent stereo pixel observations where the runtime exposes them, and
separate player and simulator cleanup. A successful submission establishes
the OpenXR layer result. Physical output requires separate evidence.

## External scene receipt contract (offline only)

[The reader](../diagnostics/steamxr_evidence.py) checks consistency of
retained records for one private server, one client session and one chosen
projection. It never starts a server, loads an XR DLL or queries registration.
A consistent receipt still returns `openXRBindingVerified=false`.
Do not admit a client on this result. No external session or independent
compositor capture has been demonstrated. The [synthetic tests](../tests/test_steamxr_evidence.py)
specify the exact JSON shape, including the two proposed scene command lines.

Use a fresh absolute local openvr-<32 lowercase hex> directory. Retain
pins.json with one lowercase SHA256 per file in the following table.
Authenticate its raw SHA256 outside the directory from original, independently
reviewed records, never from a candidate replay. Preserve the original process,
transport and compositor records alongside it. On Windows, replay with

    python -B diagnostics/steamxr_evidence.py <absolute-session-directory> <trusted-pins-sha256>

| File | Required source |
| --- | --- |
| inputs.json | Exact static preflight above, with the approved archive and driver. |
| openvrpaths.vrpath | Private path file, one config, log and runtime root, one external driver. |
| logs\vrserver.txt | Final complete byte stream through graceful exit, checked again with Assert-SteamVRDriverInventory -RequireExit. |
| lineage.json | Independent observer of original process handles, module and manifest identities, child selection, path hashes, IPC connection lifetime and log prefixes. |
| support.json | System selection, stereo enumeration, both eyes' limits and opaque blend support before the graphics query. |
| graphics.json | Separately observed graphics requirements and actual device binding for the same client, runtime and session generation. |
| submission.json | Native API trace for one successful session and selected visible projection, bound to the client, runtime, adapter and predicted frame. |
| space.json | LOCAL creation pose, space and session IDs, pending origin changes and destruction. |
| lifecycle.json | Ordered session state changes and begin, exit request (V5) and end results around the selected frame. |
| formats.json | Returned DXGI formats, selected swapchain format and storage used for the stereo transfer. |
| color.json | Color swapchain lifetime, enumerated textures, selected image operations and both submitted subimages. |
| views.json | Located and submitted per-eye poses and fields of view for that frame. |
| frame.json | Observed wait, begin, stereo locate and end calls for the selected frame, including their session identities and return times. |
| visibility.json | Independent compositor capture for that exact frame and both eyes. |

### Default stereo support

For the unscaled D3D11 and V5 fixtures, pin `support.json` with the selected
frame `key` and six ordered `events`. Each row records the call, integer
result, system ID and observer return ticks. The calls must succeed on
the graphics query's system, after connection and before that query.

1. Record `xrGetSystem` for HEAD_MOUNTED_DISPLAY.
2. Retain both calls to `xrEnumerateViewConfigurations`. The returned
   values must include PRIMARY_STEREO.
3. Record the two PRIMARY_STEREO eyes returned by
   `xrEnumerateViewConfigurationViews`. Keep each eye's recommended and
   maximum width, height and sample count as ordered triples. All three
   recommendations must be positive and within that eye's limits.
4. Retain both calls to `xrEnumerateEnvironmentBlendModes` for PRIMARY_STEREO.
   Require OPAQUE in the returned values and in `submission.json` at
   `projection.blend`.

For each two-call enumeration, record the initial zero capacity and
returned count (1 to 65,536). Use that count as the second capacity.
The second count can shrink. Save only the returned entries, excluding
unused slots. [InstanceCore](../src/OpenXRInstance.h) takes the smaller
recommendation on each axis, capped at 16,384. Replay compares that
extent with the color chain independently of compositor output size.

[Offline tests](../tests/test_steamxr_evidence.py) pin both API examples.
Replay returns `supportSha256` and rejects older bundles missing these
observations. A match cannot establish live runtime support or qualify
a scaled swapchain.

### Graphics evidence before session creation

Record the successful `xrGetD3D11GraphicsRequirementsKHR` or
`xrGetD3D12GraphicsRequirementsKHR` call between `xrGetSystem` and
`xrCreateSession` in the submission trace. Keep the returned nonzero
`systemId` in the submission and in both observations. The requirements
return must follow connection and precede inspection of the binding passed
to session creation. Use the same clock throughout.

Compare the returned adapter LUID with the device LUID and frame key.
Record feature levels as numeric D3D constants. The observed level must
meet the minimum. For D3D11 use the device level and a null queue. For
D3D12 retain the supported level from the feature query, one node, a
healthy device and a DIRECT queue whose owning device matches the bound
device by a session-local identity token. Preserve original query and
device observations independently of the submitted frame.

Older bundles without these observations fail replay. Never reconstruct
them from the frame key. The [offline cases](../tests/test_steamxr_evidence.py)
check consistency even when altered files have new hashes. Original
observation and authentication remain prerequisites for external evidence.

### LOCAL reference space

Record the selected frame `key` in `space.json`. Its `create` and `destroy`
rows identify the actual session and space, observer return ticks and
integer results of `xrCreateReferenceSpace` and `xrDestroySpace`. Both
calls must succeed. Use the identity LOCAL pose, encoded as integer
`position` [0, 0, 0] and XYZW `orientation` [0, 0, 0, 1]. The same space
must serve both view location and projection. Both hosts create the
space before the color swapchain and poll session events only after
setup. After session end they destroy the color chain, then the space,
then the session.

Retain every LOCAL change notification in `changes`, including the
owning `session`, `type`, observer poll `ticks` and OpenXR `changeTime`.
An empty array explicitly records no changes. This fixture accepts only
one uninterrupted interval. It excludes overlapping changes, events
during or after the selected frame, and any automatic recovery claim.

* [D3D11](../src/OpenXRD3D11Frame.cpp) permits one pending change observed
  before the wait if the predicted display time is strictly earlier than
  the change. At equality the host suppresses rendering.
* [D3D12](../src/OpenXRD3D12Session.cpp) retires on the notification even
  when its effective time is still in the future.

Replay returns `spaceSha256`. Older bundles without this observation
cannot qualify. The [synthetic controls](../tests/test_steamxr_evidence.py)
check the boundary in OpenXR time independently of observer ticks. They
do not establish tracking accuracy.

### LOCAL recovery replay

For the D3D11 same-session case, supply a separate trusted digest of
the raw `recovery.json` bytes alongside the trusted base digest.
Ordinary replay ignores this file.

```text
python -B diagnostics/steamxr_evidence.py <session-directory> <pins-sha256> --recovery-sha256 <recovery-sha256>
```

Bind `pinsSha256` to the original bundle and require `lostEvents` to be
zero. Record the following observations after the selected compositor
witness and before the submitted checkpoint, in one visible interval.

1. At `boundary`, the very next frame still uses the old generation.
   Its successful wait reports a renderable prediction at or beyond
   `changeTime`. The [host](../src/OpenXRD3D11Frame.cpp) suppresses
   rendering. Record only wait, begin and a successful zero-layer end
   with the same display time and outcome `Skipped`.
2. At `stale`, request the following frame under the old generation.
   Require `Stale` and an empty runtime event list.
3. At `resumed`, use that same unconsumed frame number with the
   [generation advanced once](../src/OpenXRD3D11Session.cpp) and a later
   prediction. Retain `submitted`, `projection`, `frame`, `views`,
   `color` and `formats` using the selected frame schemas. Check the
   fresh eye poses and acquired texture through release and projection
   on the original session, space, device, swapchain and format.

The D3D11 host [keeps its frame loop](../src/OpenXRD3D11Session.cpp)
when focus changes between VISIBLE and FOCUSED. If this happens between
the first witness and the boundary wait, include the exact same
`focusChange` row (`session`, `ticks`, `state`) in the recovery record and
the session history. Allow one transition in either direction, strictly
inside that gap. The resumed projection must carry the new state and
preserve the other projection fields. A newly focused session must return
through VISIBLE after recovery before shutdown. Omit the field when focus
stays unchanged. A transition through SYNCHRONIZED loses visibility and
cannot qualify. These observations give no evidence of action delivery.

The result adds `recoverySha256` and `recoveredSubmission`. In this reader only the
original `key` has a compositor witness. The [two-surface collector](openxr-steamvr-collector.md#d3d11-recovery-witness)
can check a separate capture for the resumed submission. The synthetic controls exercise
evidence consistency only. A second presentation, tracking accuracy and
session restart still need independent observations.

### Session history

For this single-session fixture, retain `lifecycle.json` with the selected
frame `key`, integer `lostEvents` of zero and ordered `events`. Include every
session state change observed from creation through the return of
`xrEndSession`. Keep the original trace separately. Each row carries the
session lifetime ID and strictly increasing observer `ticks` at poll or
call return. Use the same clock as the frame trace. Never substitute
predicted display time for a return tick.

1. After session creation and before the selected wait, require IDLE,
   READY, successful `xrBeginSession` for PRIMARY_STEREO, SYNCHRONIZED and
   VISIBLE. A FOCUSED projection also requires a FOCUSED event here.
2. Keep that state through the selected presentation, including the gap
   after the end frame. A loss and return within the interval fails even
   if the final state matches.
3. After the witness, V5 requires successful `xrRequestExitSession` in both
   this history and the submission call list. The D3D11 fixture instead
   observes the runtime initiating shutdown. A focused session must pass
   back through VISIBLE. Both paths require SYNCHRONIZED, STOPPING and
   successful `xrEndSession` before destruction.

The [fixed examples](../tests/test_steamxr_evidence.py) cover one
uninterrupted visible interval, including the optional D3D11 focus
transition described above. The reader returns `lifecycleSha256` and rejects
older packets without this trace. Extra transitions, lost events, restarts
and session loss need separate evidence. Matching observations cannot
establish trace completeness or compositor visibility by themselves.

### Color format selection

For the two RGBA8 fixtures, include both successful
`xrEnumerateSwapchainFormats` calls between session creation and begin
in the submission. Retain the selected frame `key` in `formats.json`.
Record the same session ID in each observation.

* `query` records zero capacity, integer result and returned count
  (1 to 65,536). In `data`, use that count as capacity and retain only
  the actual returned count of signed 64-bit DXGI values, in order.
* `create` records the negotiated format, swapchain ID, creation tick
  and result. `transfer` records the bound device, write tick, selected
  texture, destination storage format, ordered left and right source
  storage formats and observed operation.
* Record the [D3D11 scheduler's](../src/OpenXRD3D11Scheduler.cs) linear
  scene selection as `linearScene` and use null for V5. Both paths
  prefer an exact RGBA8 UNORM (28) copy anywhere in the returned list.
  An ordinary 28 copy uses `copy`. When 28 is absent, [D3D11](../src/OpenXRD3D11Session.cpp)
  chooses the first 29 or 91 for a known scene. Linear uses `linear-to-srgb`.
  Only an observed Gamma route adds `gammaScene: true` alongside
  `linearScene: false`, fixed across recovery. Expect `gamma-rgba-copy`
  for 29 or `gamma-bgra-pack` for 91. The latter needs both source SRVs.
  A false Linear flag alone does not establish Gamma.
* Both source textures must agree. For the linear RGBA8 eye textures,
  [D3D11](../src/OpenXRD3D11Transfer.cpp) also accepts typeless RGBA8
  storage (27). A typeless destination must match the selected family
  (27 for RGBA8 or 90 for BGRA8). [V5](../src/V5MonoHost.inl) requires
  typed RGBA8 UNORM throughout the copy.

Replay returns `formatsSha256` and rejects older packets missing these
observations. The [synthetic examples](../tests/test_steamxr_evidence.py)
check selection and storage consistency. Pixel conversion accuracy, GPU
completion and compositor output require separate evidence.

### D3D11 eye textures

For the linear RGBA8 eye fixture, retain two independent observations
under `resources` in `formats.json`. Use stable, nonzero 64-bit texture
lifetime IDs across both observations and the color swapchain inventory.

* At the producer, record the original frame key, session, `LinearRGBA8`
  encoding and ordered left and right texture IDs in `producer.eyes`.
  Neither can be a runtime image, even one the frame did not acquire.
* At [the stereo transfer](../src/OpenXRD3D11Transfer.cpp), record
  `write.session`, the selected write tick, the device removal result and
  the actual `left`, `right` and `target` arguments. Read each texture's
  device and descriptor separately. Do not populate these fields from
  the expected producer pair. Require the session device, matching extent
  and storage, one mip, default usage, one sample with quality zero, and
  zero CPU access and miscellaneous flags. The eyes have one slice each
  and the acquired target has two.
* Preserve the raw bind flags. Require the render target bit (0x20) on
  all three textures. For conversion, both eyes also need shader resource
  access (0x08). A direct copy can proceed without that bit.

The [offline controls](../tests/test_steamxr_evidence.py) reject missing
D3D11 observations, swapped arguments and a reused adapter with a different
device. They cannot prove GPU completion or independently authenticate
the source. V5 keeps its separate staged transfer evidence.

### Color image ownership

The flat fixture uses one two-slice color swapchain. Include its nonzero
lifetime ID in `submission.json` as `projection.swapchain`. In `color.json`,
record the selected frame `key` and the following independent observations.

* `chain` records the owning session and graphics device, swapchain ID,
  creation and destruction ticks, positive pixel extent [width, height],
  array size and ordered texture IDs from image enumeration. Assign
  distinct nonzero IDs by resource lifetime, even when handles are reused.
* `events` spans the interval between locate and end frame. Retain acquire
  with its returned image index, successful wait, the destination texture
  and slices of the successful stereo write, then successful release.
  Attribute each event to its observed session and swapchain. This narrow
  trace requires serial ownership, no outstanding acquisition on entry
  and no intervening operations. A timeout followed by a cleanup wait
  cannot qualify the frame.
* `projection` records the session, end-frame tick and actual layer
  subimages. Both must cover the full extent at offset zero, using array
  slices 0 and 1 of the released chain. The acquired image index selects
  a texture, independently of these two slice indices.

[Offline tests](../tests/test_steamxr_evidence.py) pin both API examples.
The reader rejects older packets missing these observations. A consistent
trace cannot establish producer authenticity, GPU completion, or what the
compositor displayed. Keep the original trace and independent pixel witness.

### Stereo projection views

For the flat fixture, retain a separate `views.json` with the frame `key` and
two observations. Capture `located` from the returned stereo views and
`projected` from the actual projection layer passed to end frame. Each
records the corresponding call?s `session`, `space`, `displayTime`, return
`ticks` and ordered `views`. Each view contains `eye` (L then R), `position`
(XYZ metres), `orientation` (XYZW quaternion, squared norm within 0.0001
of one) and `fov` (left, right, up, down in radians). Use identical numeric
encoding for unchanged geometry. This fixture requires ordered angles
strictly inside ??/2 and unchanged poses and frusta. It excludes flipped
projections and late pose adjustments. A missing observation fails replay.
Even a match cannot prove that a producer independently captured both calls.

### Selected frame and session

Assign a nonzero 64-bit observation ID to each successful session creation.
Record it as `session` in `graphics.json` and `submission.json`. Never reuse
it, even if the runtime recycles a handle. Attribute each call to the
observed lifetime of its own session handle. Record the projection reference
space as a nonzero `space` ID in the submission. Keep the full original
trace and authenticate the pins outside the candidate directory.

The selected `frame.json` carries the exact frame key and four successful
events in order. Their return ticks must advance after the attached
checkpoint and end at the recorded submission tick. Keep observer ticks
separate from OpenXR display time in nanoseconds.

1. `xrWaitFrame` requests rendering and returns the selected predicted time.
2. `xrBeginFrame` succeeds for the same session.
3. `xrLocateViews` at that time in the projection space returns two primary
   stereo views with valid orientation and position.
4. `xrEndFrame` submits the same time and space with left and right array
   slices 0 and 1. Independent compositor samples remain required.

The [synthetic frame tests](../tests/test_steamxr_evidence.py) pin frame 7
at 77777777 ns separately for D3D11 and D3D12. Substituting session 82
for session 81 fails even with fresh hashes and identical pixels.
A successful replay reports the session ID and raw frame SHA256. Bundles
without the observations fail closed. This check cannot establish observer
authenticity, swapchain synchronization or external presentation on its own.

### Smallest proposed proof for exclusive review

1. Before any launch, require separately approved no-sweep private bootstrap,
   exact loader provenance, single-server enforcement and owned cleanup. The
   isolation guard must prevent another broker or physical driver from being
   selected before any XR call. Retrospective rejection is insufficient.
   Never use an OpenVR probe as the OpenXR client or change registration.
2. Start independent observation before bootstrap. Use one clock for process
   start and observation ticks (UTC 100 ns). Retain original PID, start ticks,
   executable path and SHA256 for each role. Hold the original handles through
   exit. Observe the exact manifest read and loaded image paths and digests.
   Restrict the selection environment to the five child overrides above and
   record the complete API layer list. Reject missing events, replacement,
   extra peers, reconnects or transient input changes even if restored.
3. Retain newline-aligned log lengths and prefix digests after sole simulator
   activation before the client, during the created session, after the
   observed submission before teardown and after client exit before server
   shutdown. Require the same uninterrupted client-to-server connection
   spanning session creation through destruction. The log grammar is
   provisional, based on historical OpenVR scene records. Require one Scene
   connect, matching BEGIN, both assignments and END, then matching disconnect
   and both PID clears. Any different OpenXR vocabulary needs new review.
4. Select one successful visible or focused frame after warm-up. Normalize
   the API calls to session setup, that frame and teardown only. Retain
   original call order, numeric results, graphics requirements and the bound
   device adapter separately. Use the same run, client PID/start, generation,
   revision, epoch, frame, predicted display time in ns and high/low adapter
   LUID (16 lowercase hex digits) in the independent visibility record.
   The proposed D3D11 scene and D3D12 V5 scene use distinct executables and
   flags. Neither adapter is authorized here.
5. Render a 4 by 4 grid per eye spanning normalized 0.30 to 0.70 on both
   axes. Take the first 16 bits of SHA256 of ASCII decimal
   generation:frame:predictedDisplayTime:L (or R), MSB first, row-major from
   the top left. One is white. Read compositor-side RGB8 at centers 0.35,
   0.45, 0.55 and 0.65. All channels must be within 32 of their intended
   endpoint. Reject uniform or identical grids. This is a stimulus check,
   not a unique frame identifier. Never substitute a submitted texture,
   desktop window, API success or session state for independent eye samples.
6. Independently reconcile all owned processes, client and server cleanup
   before releasing custody. Retain the first discrepancy. No retries.

The blockers are reviewed peer tracing with complete lifetime coverage,
a source of independently frame-associated compositor stereo samples, and
evidence of pre-call isolation for the external client. An app log or four
snapshots alone cannot supply those guarantees. No registration or settings
change is part of this design. Physical visibility, action delivery and depth
interpretation each require separate evidence.

### Second family

Evaluate a separately pinned Monado software-only build offline next.
First establish compatible graphics binding, process-local runtime selection,
simulated-only device enumeration and independent compositor observation.
If any prerequisite is unavailable, record that limitation. Reuse only the
frame key and grid contract. Valve manifest pins, server grammar and private
driver receipts cannot qualify a different runtime family.
