# Same-session OpenXR sleep and wake

This diagnostic models a running session that stops rendering while the
headset is inactive. The private loader advances its prediction clock
without sleeping the computer. The [focus and restart probes](openxr-probe-loader.md)
remain separate. No operating-system suspend, physical headset, external
runtime, device removal or new session is involved.

| Host ticks | Expected observation |
| --- | --- |
| 1–6 | Idle, then five moving stereo pairs in generation 1. The last pair is visible without focus. |
| 7–10 | Stay synchronized. Four wait/begin/empty-end cycles with rendering suppressed. No repeated state event, locate, acquisition or available prediction. |
| 11 | Advance the predicted clock by an extra five seconds. Return to visible with invalid position. Locate once, submit no layers and acquire no image. |
| 12–14 | Recover in visible, then focused. Use fresh stereo poses translated 25 mm right. The known marker moves eight pixels left relative to its original trajectory in both eyes. |
| 15 | Disable the injector after the eighth pair. End the outstanding prediction empty, restore the desktop camera and drain all four graphics resources. |

The generation stays at one because the runtime preserves both session
and LOCAL space. The native receipt requires one session begin and zero
session ends. The fixture never sends STOPPING. Destruction on explicit
disable is recorded separately. The last submitted display time is
5,144,444,443 ns.

## Eye-camera observation

The sleep player alone includes [an eye observer](../diagnostics/UnityOpenXR/Sleep/OpenXRSleepEyes.cs).
It counts pre-render and post-render callbacks on the disabled manual eye
camera. Each scheduled pair must use the injector's exact left and right
targets in order in the same Unity frame. Four empty periods and one
invalid locate separate pairs five and six, so the Unity frame number
must advance by at least six. Pending render work may increase that gap.
An extra eye during inactivity or drain fails the observation.

The eight pair records include the Unity frame, signed target instance IDs
and cumulative eye count. The final count must be 16. Replay requires the
same observer source bytes as the staged player and compares all eight
rows with the saved result. Instance IDs are local to that player process.
The offline tests use synthetic callbacks. They do not establish that
Unity invoked either callback in a packaged player.

## Offline checks

Run these from the checkout root in Windows PowerShell with compiler
server reuse disabled. No Unity editor or player is started.

    ./scripts/Test-OpenXRProbeLoader.ps1
    ./scripts/Test-UnityOpenXRProbe.ps1
    ./scripts/Test-UnityOpenXRProbeReport.ps1
    ./diagnostics/UnityOpenXR/Sleep/TestSleepEyes.ps1
    ./scripts/Test-OpenXRActionHost.ps1

The CPU WARP contract checks expired frame rejection during sleep and on
wake, explicit stop halfway through sleep, replayed pre-sleep eyes and a
new marker rendered from the old pose. Both pixel faults must leave seven
valid pairs and preserve the first error despite later good submissions.
The managed controls check timing, receipt order, mixed modes, passive
timeout custody and missing process evidence.

## Separate controlled player check

Only the exclusive validator with a fresh approved package, command,
lease and scope may run the following once. Use an independently pinned
development distribution built with the OpenXR host. Require a clean
disposable stage and the private scripted loader. Do not run another mode.

    ./scripts/Test-UnityOpenXRProbe.ps1 -RunPlayer -SleepCycle -InjectorArchive $archive -ArchiveSha256 $sha256

Stop on the first discrepancy. Timeouts at 240 seconds for the editor or
90 seconds for the player fail passively. Never force termination or add
an outer kill deadline. Preserve project, evidence and original process
custody through natural exit on ownership faults. Hold the lease until
the validator reconciles all owned processes and descendants.

Independently pin the original result and compare run ID, archive and
staged binary hashes. Rehash editor and player logs, injector log,
distribution manifest and all six process receipts. Require matching
intent, ownership and outcome for each child and numeric zero exits for
both children and the runner. For replay supply the independently retained
result and archive digests, keeping the original run directory name.

    ./scripts/Read-UnityOpenXRProbe.ps1 -SleepResult $result -ResultSha256 $resultPin -ArchiveSha256 $sha256

The reader locks the result and ten evidence files across hash verification
and reads the JSON and player lines from those same handles. It checks original project and log paths, deadlines, process
identity, start order and exits before replaying the ordered projection
records and comparing them with the saved outcome. It cannot establish
who launched the processes or whether any descendants survived.
Require eight ordered pair records, the exact gap and recovery sequence,
matched injector and observer drains, zero destruction errors and a
separate zero-residual cleanup check. The offline fixtures alone confer
no packaged-player result.
