# Scripted paired actions in the standalone Mono player

This diagnostic exercises [the paired analog mapper](openxr-actions.md) with a
recording IOwnedDualGamepad. It creates no Unity input device and sends no game
input. It cannot establish physical tracking, game consumption or runtime
compatibility. Shipped input profiles and their identity requirements are unchanged.

## Ownership

Build the D3D11 host with IncludeActions and request -ugevrPairedActions exactly
once alongside -ugevrOpenXR and the trusted private loader path. The injector
refuses conflicting gameplay profiles and input diagnostics. The render owner
requires the preloaded scripted loader's ProbeReadActions export before loading
the instance. This marker detects a wrong fixture. Trust still depends on the
reviewed sources, private staging and archive digest.

The host attaches one set to the existing session before polling. During a
prediction it copies both hands under one generation, frame and display time.
The main thread takes that snapshot once inside the eye callback. The mapper
receives it only after successful scheduling. The graphics and pose contracts
retain their original structures. There is no second frame wait or event loop.

After four submitted pairs the script drops focus, stops and restarts the
session in one event batch. A revocation counter survives immediate refocus.
The old recording recipient must observe neutral and confirm removal before
another three neutral predictions can admit its successor. Disable seals the
route before host drain. A failed native action destroy blocks replacement.

## Offline checks

Run `scripts/Test-OpenXRActionHost.ps1` for the production host with pose and
action exports, private loader, CPU WARP and managed recording consumer. It
checks wrong and repeated reads, an unmarked module, a failing sync, cleanup
failure, altered traces and eight ordered stereo readbacks. Use
`scripts/Test-OpenXRActions.ps1` for the separate dispatch and mapping suite.
`scripts/Test-UnityOpenXRProbe.ps1` without switches compiles the observer
against editor references without starting Unity.

## Opt-in local component fixture

`-LocalActionClient` selects a separate recipient for the same private
scripted session. It excludes `-ActionClient` and all other probe variants.
The runner compiles [the observer](../diagnostics/UnityOpenXR/LocalActionObserver.cs)
against the packaged injector before starting Unity. A recording-only
archive cannot satisfy this reference check. The disposable player alone
gets `[Input] EnableOpenXRLocalPlayer = true`. The probe loads the observer
outside the plugin directory and binds a cooperating MonoBehaviour on the
same object as its OpenXRLocalInput. The peer lives on a separate object.
Neither a cross-object bind nor a second registration may succeed.

Each scheduled pair must match the two actual eye targets in left/right order
within one Unity frame. The selected component checks the held state before and
after each eye. The neutral admission follows pair three. The mapped sample
follows pair four. Both eyes of pair five still see the held state until the
commit observes scripted focus loss and restart. The revoked component must
receive exactly one neutral cancellation with the original held sample's
identity. No ordinary release, peer event or automatic rebind may occur.
The second generation stays unbound through pair eight. An unfocused player
must refuse the test. Do not override focus or simulate a physical device.

The offline host test first compiles the independent observer against a
private build of the current injector. It needs the Unity 2019.4.31f1 editor
reference assemblies and the distribution's pinned BepInEx 5.4.23.5 x64
`BepInEx.dll` and `0Harmony.dll` under `vendor/BepInEx/BepInEx/core`.
It runs this same observer with simulated Unity callbacks
and CPU WARP. It also challenges reversed eye targets, altered traces and mixed
options. These checks cannot establish Unity callback timing. A separate
authorized player run is required to establish component delivery in Unity.
Neither route establishes Input System, shipped game or hardware consumption.

### Retained failure and offline replay

Attempt 1 of `openxr-actions-4310366` remains **FAILED**. The harness at
`4310366` used the verified `627ce52` package. The editor and player each
exited with code 0. The frame reader observed eight pixel pairs and drain
at tick 10. The action reader rejected event 0 (frame 2, recipient 0)
because Unity appended one ASCII space. The runner exited with code 1.

For run `unity-openxr-6e5f5e8d05d8497da54e4f337a9b2b43`, the retained
`result.json` SHA-256 is
`aa8c51af231abcbe866c5a9f00ca0deecf6120b246b0fd52a2f0d43d1d91b41b`.
After verifying all four log and manifest hashes and six process receipts,
offline replay reproduced the original refusal. The reader at `6545265`
matched all 18 ordered events in the same `player.log`, including nine
syncs, Touch and Index writes, and two admissions, cancellations and
removals. It requires the same suffix throughout the trace, either one
ASCII space for Unity or none for the direct host. All 144 mutated traces
were rejected. This comparison validates the reader only. The original
result is unchanged and supplies no passing runtime evidence for a new build.

## Controlled result at 081df76

On 19 December 2026, [#291](https://github.com/JakeGreen2145/UGEVR/pull/291)
passed on a disposable Unity 2019.4.31f1 Mono D3D11 player with a private
scripted loader. The previous `4310366` failure remains recorded above.
This new attempt used a fresh package and the corrected action reader.

Both readers accepted the same log. The graphics reader verified eight
stereo pairs through 88,888,888 ns. The action reader matched 18 ordered
records across the scripted Touch and Index phases. Each phase admitted
one recording recipient, wrote the mapped input and ended with a neutral
cancellation and removal. Nine synchronizations produced 36 pose locations.
The host released four action spaces, drained at tick 10 with `Skipped`
and returned zero from all four graphics destruction calls.

The editor, player and runner exited zero. Replay verified four logs and
six process receipts. Independent cleanup found no owned processes.
The recording recipient establishes scripted delivery only. A real game,
physical controllers, haptic output and an external runtime remain untested
by this fixture.

| Retained artifact | SHA-256 |
| --- | --- |
| Distribution archive | `09e4a43895cb99d3433d766156d234b9acc32c0b42a1714b432fbabc6944b61d` |
| Result | `634f3ff845f04d466985f26e0ec1e420f36168886928b6a4c92b17adddd0757b` |
| Validator record | `f7502359642df70cc41ca9a2115e28a142501a2bd8611b303519c410b59017c6` |

## Exclusive validator only

Requires exact review, queue authorization and the exclusive lease. Use one
clean checkout with the pinned BepInEx archive and prepared references. Build
a fresh distribution for this revision. Do not reuse a depth or pose package.
Use PowerShell 7 with a fresh destination and the controlled Unity 2019.4.31f1
Mono reference directory.

~~~powershell
& ./scripts/Package-DevelopmentDistribution.ps1 -Destination $out -GameManaged $managed -IncludeOpenXRHost -IncludeOpenXRActions
$archive = "$out.zip"
& ./scripts/Test-DevelopmentDistribution.ps1 -Archive $archive
$pin = (Get-FileHash -LiteralPath $archive).Hash
& ./scripts/Test-UnityOpenXRProbe.ps1 -RunPlayer -InjectorArchive $archive -ArchiveSha256 $pin -ActionClient
~~~

For an independently authorized local component run, replace the final
`-ActionClient` switch with `-LocalActionClient`. Run only the approved mode.
Retain the observer DLL, source, builder, reader and initial private config
hashes in `result.json`. All custody and cleanup requirements below apply.

For the separately authorized per-game recording proof replace only
`-ActionClient` with `-BindingClient`. The .NET 10 fixture references the
extracted controller and compares its loaded assembly hash before writing
disposable profiles. It requires built-in 0/0 before editing, personal
5/a for steam:1001, unchanged built-in 0/0 for steam:1002, and refusal
when the first store is asked for the second identity. The player's
private config supplies the selected ID independently. No profile or
controller session is installed in the player.

The observer reads the injector's selection and the scripted loader's
24 recorded suggestion paths after drain. The independent path reader
expects Touch left Y and Index right B with those hands' scalar pairs
exchanged. It also checks the unchanged hands, sticks and poses. The
scripted samples remain fixed to test the same action delivery sequence.
This checks the submitted suggestions, not runtime remapping of hardware.
Default recording and local component runs cannot supply this evidence.

Use only the disposable Built-in D3D11 scene. No other cycle, controller
session, installation, SteamVR, runtime registration or hardware is required.
Stop on first refusal and retain the evidence directory. Confirm zero residual
processes. Preserve the independently recorded archive and result.json hashes.

For this mode the editor (240 seconds) and player (90 seconds) have passive
timeouts. Retain and hash the process receipts alongside the logs. For each
of `editor.log` and `player.log`, the runner writes `.intent.json` before
launch, then `.owned.json` with the PID and UTC creation time from the new
process handle before waiting. Both identify the exact executable, run,
project and log. Require matching `.outcome.json` records with status
`exited` and numeric exit code zero for both processes on success.

On timeout the runner records `timeout`, retains the project and fails.
Do not launch another process, force termination or retry. Keep the lease
while reconciling the PID, UTC creation time and executable against the
owned record and the project and log arguments against the launch intent.
Check descendants and independent cleanup before release. Missing receipts,
PID reuse or uncertain ownership require escalation with the lease held.
A later natural exit does not turn a timeout into a pass.

If recording ownership fails after launch, the runner attempts to write
`.failure.json` and waits on the original handle until natural exit. Keep
the lease and the runner alive throughout that wait. Escalate immediately
if blocked. This failure requires independent reconciliation even after
the runner returns. Never infer cleanup from a partial ownership record.

For offline replay set $dir to the retained evidence directory, $pin and
$resultPin to the respective independent hashes. Set $recipient from the
approved request to `recording`, `bindings` or `component`.

~~~powershell
$ErrorActionPreference = 'Stop'
if ((Get-FileHash "$dir/result.json").Hash -ne $resultPin) { throw 'Changed result' }
$r = Get-Content "$dir/result.json" -Raw | ConvertFrom-Json
if (!$r.passed -or $r.archiveSha256 -ne $pin -or $r.run -ne (Split-Path $dir -Leaf)) { throw 'Wrong run' }
if ($recipient -cne 'bindings' -and $r.bindings) { throw 'Unexpected binding selection' }
if ($recipient -ceq 'bindings') {
    if (!$r.actions -or !$r.bindings -or $r.localActions) { throw 'Wrong binding receipt' }
    foreach ($file in 'Bindings/Program.cs','Bindings/Selection.csproj','ReadBindings.ps1','SelectBindings.ps1') {
        $name = Split-Path $file -Leaf
        if ((Get-FileHash "./diagnostics/UnityOpenXR/$file").Hash -ne $r.binaries.$name) { throw "Changed $file" }
    }
    foreach ($name in 'UGEVR.Controller.dll','Selection.dll','dev.codex.unityvrinjector.cfg') {
        if ($r.binaries.$name -notmatch '^[a-f0-9]{64}$') { throw "Missing $name" }
    }
} elseif ($recipient -ceq 'component') {
    if (!$r.localActions -or $r.actions) { throw 'Wrong component receipt' }
    foreach ($name in 'LocalActionObserver.dll','dev.codex.unityvrinjector.cfg','LocalActionObserver.cs','BuildLocalActionObserver.ps1','ReadLocalActions.ps1') {
        if ($r.binaries.$name -notmatch '^[a-f0-9]{64}$') { throw "Missing $name" }
        if ($name -match '\.(cs|ps1)$' -and (Get-FileHash "./diagnostics/UnityOpenXR/$name").Hash -ne $r.binaries.$name) { throw "Changed $name" }
    }
} elseif ($recipient -cne 'recording' -or !$r.actions -or $r.localActions) { throw 'Wrong recording receipt' }
foreach ($name in 'editor.log','player.log','LogOutput.log','distribution.yaml') {
    if ((Get-FileHash "$dir/$name").Hash -ne $r.logs.$name) { throw "Changed $name" }
}
foreach ($phase in 'editor','player') {
    foreach ($part in 'intent','owned','outcome') {
        $name = "$phase.log.$part.json"
        if ((Get-FileHash "$dir/$name").Hash -ne $r.logs.$name) { throw "Changed $name" }
    }
    $intent = Get-Content "$dir/$phase.log.intent.json" -Raw | ConvertFrom-Json
    $owned = Get-Content "$dir/$phase.log.owned.json" -Raw | ConvertFrom-Json
    $end = Get-Content "$dir/$phase.log.outcome.json" -Raw | ConvertFrom-Json
    foreach ($key in 'run','path','project','log','seconds') {
        if (!$intent.$key -or $intent.$key -ne $owned.$key -or $owned.$key -ne $end.$key) { throw "Changed $key" }
    }
    if ($end.run -ne $r.run -or $owned.pid -le 0 -or $end.pid -ne $owned.pid -or
        !$owned.startUtc -or $end.startUtc -ne $owned.startUtc -or $end.status -ne 'exited' -or
        ($end.exitCode -isnot [int] -and $end.exitCode -isnot [long]) -or $end.exitCode -ne 0) { throw "Invalid $phase" }
}
$frames = & ./scripts/Read-UnityOpenXRProbe.ps1 -Injected -Log "$dir/player.log" -ExitCode $r.exitCode
if (!$frames.passed) { throw $frames.failure }
if ($recipient -ceq 'component') {
    $actual = & ./diagnostics/UnityOpenXR/ReadLocalActions.ps1 -Log "$dir/player.log"
    foreach ($key in $actual.Keys) { if ($actual[$key] -ne $r.localActions.$key) { throw "Changed $key" } }
    $actual
} else {
    & ./scripts/Read-UnityOpenXRActions.ps1 -Log "$dir/player.log" -BindingClient:($recipient -ceq 'bindings')
    if ($recipient -ceq 'bindings') {
        $actual = & ./diagnostics/UnityOpenXR/ReadBindings.ps1 -Log "$dir/player.log"
        foreach ($key in $actual.Keys) { if ($actual[$key] -cne $r.bindings.$key) { throw "Changed $key" } }
        $actual
    }
}
~~~

Require exit zero, eight pixel-verified pairs ending at 88888888 ns, tick 10
drained, four zero graphics destroys, one set attached and destroyed, nine syncs
including the abandoned final prediction, 36 pose locations and four released
action spaces. The component reader checks 14 ordered markers including
the binding, three deliveries, eight pairs, drain and native counts.
The recording reader checks the ordered Touch and Index
samples, two distinct recipient admissions, exact mapped writes and one
neutral cancellation and removal per recipient.
