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

The original 16 external-scene paths in `61ce754...65f06f5` required **triage**
under the deployed `60a67865` catalog. This comparison includes the
optional physics reference from #557 in both trees. Recheck against
the actual merge base before admission. The
per-path rule in `routing._plan` rejects empty matches and matches limited
to syntax and integrity, even when other files select functional suites.

| Catalog match | Paths |
| --- | --- |
| None | `BuildExternal.cs`, `ExternalProbe.cs`, `FrameGrid.shader` in this directory |
| None | `diagnostics/UnityV5OpenXR/StagedD3D12OpenXR.h`, `tests/native/OpenXRD3D12SessionContract.cpp` |
| Syntax only | `Prepare.ps1`, `receipt.py`, `test_receipt.py` in this directory |

The other eight paths select `controller`, `integrity`, `links`, `syntax`,
`v5-mono-offline` and `v5-transport` plus exclusive `v5-mono` through
`diagnostics/UnityV5Mono/Loader.inl`. That private scripted regression
cannot exercise the external loader. Obtain trusted coverage for the
eight paths above and the new offline entry below. Recompute the exact plan before submission. Keep
external delivery a separate obligation even if the scripted check passes.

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

Pass the **entire** ordered result of `receipt.submitted` as `projections`
to `steamxr_collector_evidence.verify_collection(base, pins_sha256,
journal_sha256, projections)`. Pin the player log separately. The journal
binds `present.bgra` to one compositor frame ID and adapter LUID. Require
that LUID to equal the independently expected adapter and the submitted
key's LUID. Call `receipt.match_witness` on the same 48 keys and the
verified `visibility.json` object, not the collector's summary.
Require one unambiguous selected projection across all 96 eye masks,
the same key from `receipt.match_witness` and the shared SteamXR replay,
and both sampled eyes from the original compositor surface. Preserve the
raw player log, surface, observer timeline, process and driver inventories,
numeric exits and cleanup evidence. Report the selected frame only.
Consistency of a replay cannot authenticate how the pixels were collected
or prove that all 48 submissions were visible.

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
