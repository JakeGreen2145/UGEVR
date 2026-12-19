# External D3D12 projection and delivery evidence

This opt-in scene uses the [standalone Mono route](../../docs/v5-mono.md).
It contains no loader and no launch command. No external observation is
claimed. The [private scripted fixture](../UnityV5Mono/Validation.md)
cannot supply compositor evidence.

## Offline preparation

From a reviewed clean checkout use a new directory with
`diagnostics/UnityV5External/Prepare.ps1 -Root <directory>` and run
`python -B -m unittest diagnostics.UnityV5External.test_receipt`.
Preparation compiles the scene references and stages the shipping overlay.
Keep the Project and Overlay directories separate. Retain the approved
archive digest and bind the editor, the real external loader and the
runtime installation to independently reviewed identities.

## Admission requirements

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
