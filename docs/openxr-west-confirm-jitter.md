# West and Confirm jitter fixture

The source-only fixture selects an explicit `RightPrimary → West` map and pressure-based Confirm on the same cooperative binding. Script one fresh pair per frame using Touch or Index. Use the same resolved trigger and primary channels as the player receives. The two outputs must remain independent when the trigger crosses its thresholds, and neither eye may cause another receipt.

| Frames | Source input |
| --- | --- |
| 1 | Hold right primary and set trigger to 0.900. No admission. |
| 2–4 | Release primary and set trigger to zero. Admit on frame 4. |
| 5–9 | Hold primary. Trigger levels are 0.790, 0.810, 0.799, 0.601, 0.599. Confirm starts at frame 6 and releases at frame 9 while West remains held. |
| 10–13 | Release primary. Trigger levels are 0.810, 0.021, 0.800, 0.019. The first three readings cannot rearm Confirm. The final reading reaches rest and the mapped pressure is zero. |
| 14–15 | Hold primary again. Trigger levels are 0.800 and 0.750. Both actions are held when the binding is revoked after frame 15. |
| 16–19 | Explicitly bind and configure the same recipient for generation 2. Frame 16 repeats the held inputs from frame 1. Frames 17–19 are neutral. The recipient must stay silent until frame 19. |
| 20–21 | Hold primary with trigger at 0.810, then release primary with trigger at 0.599. Both actions release on frame 21. Closing the binding yields a separate neutral cancellation. |

Keep the peer unbound and check its event count remains zero. No normal release may be inferred from either cancellation. Both cancellation receipts retain the preceding accepted frame and generation. The cancellation after frame 15 must clear held West and Confirm even though the raw inputs remain held at reconnect.

Emit each accepted snapshot once using invariant formatting and a three-decimal trigger value. For example:

~~~text
WEST_CONFIRM profile=1 generation=1 frame=6 phase=Sample source=OpenXR device=0 west=1 confirm=1 trigger=0.810
~~~

`tests/OpenXRBindings/ReadWestConfirmJitter.ps1 -Log <path> -Profile <1-or-2>` accepts one profile per log and compares the complete ordered sequence of 17 records, including the neutral cancellations. Keep independent player checks for eye pairing, peer isolation and disposal. The managed `Test-OpenXRActionHost.ps1 -ConfirmOnly` contract supplies the same input sequence and emits the two profile traces. Run `tests/OpenXRBindings/Test-WestConfirmJitter.ps1` to compare both traces with the oracle and verify it rejects missing and duplicate records, early Confirm re-press, cancellation presented as a release, held reconnect admission, and the wrong source. This prepares a software oracle and sequence for player integration. It establishes no player runtime result.

## Native handoff check

The offline action-host contract also runs each profile through the private
loader, WARP stereo submissions, injector and cooperative component using
Unity callback stand-ins. Each run has 22 pairs, 23 syncs and 92 locations.
The first idle tick offsets the host frame by one. Pair 16 belongs to the
new generation and cancels the held binding before explicit reselection.
It has no scenario sample. Steps 16 to 21 therefore occupy pairs 17 to 22.
The reader checks raw frame, epoch, time and event order alongside the
17 scenario rows. Both cancellations retain the preceding sample identity.
The remaining gap is actual callbacks in the packaged Unity player.

## Scripted player controls

The private packaged probe accepts one explicit `-JitterProfile Touch` or
`-JitterProfile Index` per separately authorized run. This selects the local
component, excludes other action recipients, and retains the pinned archive
and passive process custody requirements in [the action runbook](openxr-action-client.md).
Use a fresh distribution with the button mapping API. Recording, pose-only,
sleep and binding-editor receipts cannot qualify this mode.

Check the original player log with `Read-UnityOpenXRProbe.ps1 -Injected -Jitter`
and the actual numeric player exit, then with
`diagnostics/UnityOpenXR/ReadWestConfirmHost.ps1 -Profile 1` for Touch or
`-Profile 2` for Index. Require 22 stereo pairs ending at 244444442 ns,
tick 24 drain, 23 syncs, 92 pose locations, four released spaces and 17
ordered events. The host marker repeats every eight pairs. Reject a
neighboring stale pair by position and check every pair's own frame and
timestamp independently. Pair 16 carries restart cancellation and the
explicit rebind. It does not advance the scenario sample counter.

The offline host exercises the observer against simulated eye callbacks,
including disposal after a missing draw and a second disposal after drain.
These tests cannot establish Unity player scheduling, physical input or
commercial game behavior. No player success is claimed here.
