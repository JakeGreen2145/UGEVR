# Private simulator boot and refusal recovery

The [boot hold was lifted](software-status.md#headset-coverage). Only the exclusive validator may perform a
separately authorized, leased boot. No panel, probe, application, input or
gameplay work is part of this check.

The earlier c388151 and 3b5b645 attempts remain refusals. Both loaded
unityvrtest and SlimeVR. The second bootstrap disabled `driver_slimevr`.
At the time of both attempts the `slimevr` directory contained a manifest
declaring `SlimeVR` and `alwaysActivate=true`. The shared generator now
preserves manifest spelling and rejects ambiguous names. The earlier
logs do not establish why the provider loaded.


## Required pre-monitor confinement

The no-argument boot entrypoint requires an independently reviewed local binding
in `UGEVR_BOOT_CONFINEMENT_PATH` and its raw SHA-256 in
`UGEVR_BOOT_CONFINEMENT_SHA256`, set only in the authorized boot shell.
The JSON schema is `ugevr.private_boot.v1`. Its fields are `schema`, `runtime`,
`steamLibrarySha256`, `steamAppManifestSha256`, `driverManifestSha256`,
`driverSha256`, `images`, and `runtimeInventory`. The image map pins `bin\win64\vrmonitor.exe`,
`bin\win64\vrserver.exe`, `bin\win64\vrcompositor.exe`,
`bin\vrwebhelper\win64\vrwebhelper.exe`, and `bin\vrclient_x64.dll`
by exact relative path. Digests are lowercase SHA-256. The runtime inventory
lists every directory in `directories`, including empty directories, and
every regular file in `files` by case-exact slash-separated relative path.
Each file record contains an integer byte `size` and `sha256`. The
preflight compares the complete tree and refuses reparse points, file
hard links and additional file streams.

The pinned Steam library and app manifest must each be one complete
KeyValues document with quoted strings and balanced objects. The library
document must contain exactly one modern library record at index `0`, with the
exact approved Steam root and an app table containing SteamVR (app `250820`).
Duplicate keys, extra records, unsupported escapes, comments, directives and
other unsupported syntax fail preflight.

The validator must supply a separately owned, immutable private Valve tree
and Steam context. The preflight refuses inherited XR overrides, another
default OpenVR registry, additional Steam library roots, a mismatch between
the approved private runtime and the Steam or registered runtime paths,
nonlocal or linked paths, any built-in driver entries, and any unexpected
runtime or simulator driver manifest or binary. The isolated boot generates
one private path registry with the single reviewed unityvrtest provider.
It validates that registry and the private settings and repeats the input
checks immediately before monitor dispatch. Ordinary simulator callers
retain their existing driver-inventory rules. No system registry, installed
runtime or driver is modified.

The inventory verifies the paths and bytes inspected before dispatch.
Keep the approved runtime readable and immutable to every other actor
from preflight through shutdown. Hashing does not prevent a replacement
between validation and load. The closed-source Steam broker also needs
an independently enforced boundary in a segregated Windows and Steam
context with no shared host Steam/OpenVR state, alternate runtime paths
or physical device passthrough. If the boundary cannot prevent fallback
by construction, stop before any runtime starts.

Qualify the boundary separately with an inert stand-in under the same
identity, environment, launch path and process custody. Check that the
stand-in can read the approved runtime sources and cannot read planted
alternate runtime or driver paths or modify pinned files. An ambiguous
library document, mismatched tree or linked path must refuse before the
stand-in starts. Verify graceful exit and an empty owned process scope.
This exercise uses no real Valve runtime or provider.
No provider-free Valve tree is established by the offline test. Boot-only
approval does not cover an OpenXR client, headset probe, or game. Use the
existing ownership, graceful quit and independent final inventory checks.

The path registry overrides and driver manifest paths follow the public
[OpenVR path-registry implementation](https://github.com/ValveSoftware/openvr/blob/master/src/vrcore/vrpathregistry_public.cpp)
and [Valve driver manifest documentation](https://github.com/ValveSoftware/openvr/blob/master/docs/Driver_API_Documentation.md#driver-files).


## Offline checks

Run in Windows PowerShell from the pinned checkout.

```powershell
& ./scripts/Test-PrivateBootConfinement.ps1
& ./diagnostics/RecenterPanelValidation/Test-Preflight.ps1
& ./scripts/Test-SteamVRDriverInventory.ps1
& ./scripts/Test-RefusedHeadset.ps1
& ./scripts/Test-BootOwnership.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/Test-BootBitmapIsolation.ps1
if ($LASTEXITCODE) { throw 'Boot housekeeping isolation failed' }
```

These exercise the policy, inventory parser and synthetic cleanup decisions.
No actual monitor quit, process discovery or installed SteamVR is needed.
The bitmap isolation test uses an opted-in synthetic store and a fake
launcher in a disposable directory. It exercises the shared helper during
startup and simulated teardown. The actual refusal stop has no housekeeping
call. Require zero lookups, launches and stamp writes in scope, one simulated
sweep outside scope, and restoration of inherited process values on success
and all four failure paths. It must pass on the exact checkout before staging.

## First proof, after separate authorization only

Require the exact reviewed checkout, clean tree, independently pinned diagnostic
DLL and pose, installed SteamVR 2.19.7 and hashes of its runtime images and
manifests. Confirm the existing Steam session belongs to the validator, the
desktop is reserved and no game, Unity, VR client or SteamVR is running.
Keep the prior refusal evidence. Record a fresh offline inventory of driver
directories, manifest identities and hashes before the boot. If the installed
set has changed since staging, stop and repeat preflight against the new
inventory before requesting authorization. Do not change installed drivers
or global settings as part of this check.

- If SlimeVR is present, require the exact `driver_SlimeVR` section for
  that manifest. Retain the effective policy and the complete server log.
- If SlimeVR has been removed, verify its absence from the installed and
  registered driver paths. Stop on partial removal or inconsistent evidence.
  A successful boot in this state establishes isolation only for the recorded
  inventory. It cannot show whether the corrected setting suppresses an
  installed SlimeVR provider. Keep the mixed-case fixture as offline evidence.

Both cases require the same single-provider admission and shutdown checks.

The boot runner sets `UGEVR_SKIP_BITMAP_HOUSEKEEPING=1` in its dedicated
process before startup and restores the previous value on success or
failure. This requires the matching shared housekeeping guard. The earlier
`5db5e8d` pin lacks that guard and stays suspended. Do not edit workstation
preferences or rely on a recent sweep timestamp. Keep any profile acquisition
separate from this boot-only lease.

In one fresh dedicated shell on the leased desktop, capture stdout, stderr,
exit status and elapsed time for this single command.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/Invoke-IsolatedBootCheck.ps1
```

Allow 240 seconds for planning. Never time out by killing a process. Retain
the complete new evidence/openvr-* directory including start.log, path
registry, bootstrap, persisted policy, logs/vrserver.txt, boot-inventory.json,
boot-ownership.json, boot-shutdown.json and boot-complete.json, or
boot-refusal.txt for admission failure and boot-cleanup-refusal.json for
cleanup failure. The ownership receipts are private diagnostic evidence.
They include user SID, Windows session, exact process times, parent PIDs,
paths and hashes. Keep them local and redact before sharing. The cleanup
receipt includes the latest available process snapshot and log digest.
Neither receipt grants authority to retry or reconstruct the one-use token.
Pin the final log independently. Verify the registered paths and exact
disabled sections, one simulator provider, exact activation and serial at
both audits, unchanged startup identity, monitor-attributed quit, graceful
exit, zero remaining runtime processes, unchanged pose and clean checkout.
No success claim follows from cleanup alone. On any discrepancy preserve
the evidence and stop. Keep the lease and escalate if cleanup is uncertain.
Never retry or fall back to the ordinary stop helper.

## Consumer contract

Pass a fresh empty hashtable via `-RefusalBoot` to
`Use-IsolatedTestHeadset.ps1 -StartMonitorWithSlowShutdown`. Only if the
initial inventory is refused **before any client work**, invoke
`& ./scripts/Stop-RefusedTestHeadset.ps1 -Boot $token` in that shell and
propagate the original failure. The boot-only diagnostic also uses this
path after successful inventory because it never starts a client. Once
a probe or player can have run, this path is forbidden. Keep ordinary
admitted shutdown and its idle checks unchanged.

The one-use token expires after two minutes. Recovery requires the original
monitor and initial server/compositor pair, exact process times, paths, user
and Windows session, stable bootstrap and registry, and matching private
startup and connection records. Only the installed monitor, compositor,
VR web helpers and preexisting same-user Steam and Steam web helpers may
connect. Each New Connect record must match one completed ProcessConnected
pair by PID, executable, numeric role and application key. The live client's
creation time must be at or before the start of the logged connection
millisecond. A later start within that millisecond is ambiguous and prevents
quit. Startup, connection and lifecycle times must be valid, unambiguous
local dates in nondecreasing order through the snapshot. A disconnect before
quit prevents the request. A new connection during shutdown or a missing,
unknown or repeated disconnect invalidates the final evidence.
The original 084d8b4 boot failed automatic cleanup. The retained recovery
ownership record identified a new unconnected steamwebhelper (31848) under
the original web helper (48164) and Steam (17340). Only the latter two
connected. Separately authorized recovery does not turn this into a pass.

One preexisting Steam process is required. A new steamwebhelper can coexist
with cleanup only if it started after the monitor and never connected.
Its exact installed image, SID and session must match. Every ancestor back
to Steam must still match its preboot PID, parent, image, start time, SID
and session, with strictly increasing creation times toward the child.
Missing ownership records, changes between cleanup snapshots, a changing log or unknown
clients prevent quit. Incomplete driver activation may still permit cleanup
when all ownership evidence is intact. A missing server or compositor does
not. The helper requests one graceful quit through the installed monitor.
It never force-closes or retries. Process and log checks cannot atomically
exclude a concurrent external launch, so desktop exclusivity is required.

## Controlled boot and cleanup refusal at 084d8b4

One leased boot used the case-exact private driver policy. SlimeVR
remained installed. The initial audit recorded SteamVR 2.19.7, only
unityvrtest and the expected simulated serial. The reviewed same-shell
cleanup refused a new Steam client. The command exited 1 after
30.03 s. No panel, probe, player or game ran.

A separately authorized no-probe recovery verified the original runtime
processes and the later Steam web helper's lineage to the existing
Steam session. That helper did not appear in the private server's
connection records. One quit through the matched monitor took 41.56 s.
The server recorded graceful exit, the full log audit still found only
unityvrtest, and no owned runtime process remained. Global settings,
pose and checkout matched their original state. The queue recorded the
original attempt as failed and released its lease after recovery.

The full log is retained in evidence/openvr-78e03b337f654cf9b955f65d3e65dc88.
Recovery receipts are under X:\isolated-boot-084d8b4-offline.

| Artifact | SHA-256 |
| --- | --- |
| Full vrserver.txt | f55da520ec3f244adc2b78f49a6359c8c9bb4c7a489177783b43e2bb2df6896c |
| recovery-ownership.json | c0edc17682a45e5c842cc118e7e4822cd760ff2b49310ebe048830f35a1ba45f |
| recovery-complete.json | 3ea33b87f2bba557e4a94e7e7a51d06b622038e4bdedbb2ff0f078537c34efc5 |
| recovery-final-audit.json | 3873470c3cc1624d2cf01f1edf68c324f0101d649376b5baad5e62382b6e0333 |

The observed loaded-driver inventory applies to this private boot.
The reviewed same-shell cleanup path remains unverified for the observed
helper churn. This evidence conveys no authorization for another boot
or any simulator client.

## Controlled boot and cleanup refusal at c25dfda

The automatic stop refused with “Missing runtime client proof” for
session openvr-178bfeaf25854ef3824d7fec31fb140d. The original attempt
remains failed. In separately authorized recovery the monitor issued
one graceful quit, all nine connected clients disconnected, and all
owned processes exited. Four unconnected vrwebhelper processes were
direct children of the connected browser beneath the original monitor.
Their recorded roles were GPU, audio, storage and network. Recovery
reconciled the controller binding and system UI shutdown aliases with
their exact assignments in the pre-quit log.

The full retained log has SHA-256
92857a8e2367b3b3ee15131d6c6db21854f7336d8cd7227c93cb08c3d9df1bde.
The validator retained recovery-preflight.json and
recovery-alias-reconciliation.json under X:\isolated-boot-c25dfda-refresh.

The revised offline checks require the exact runtime image, same user
and session, an observed browser subprocess role and strictly ordered
creation times through the connected parent to the pinned monitor.
Every recorded connection still requires a full lifecycle. The two
observed shutdown aliases require an exact pre-quit assignment to the
disconnecting browser client. The hold remained in force at that point.

## Isolated boot at c4a0fc3

The 19 December boot of SteamVR 2.19.7 loaded only `unityvrtest` with
the expected simulator identity. The automatic stop compared two process
and client-log snapshots and refused before requesting quit. The runner
exited 1 after 28.141 seconds. Only the second snapshot survived, so the
original difference cannot be attributed to a specific line or process.

During a separate ownership check, both process inventories matched the
refusal snapshot. The server log retained the complete refusal prefix
and grew by five Steam binding-load messages and one rate-limit error
between fresh snapshots. The full client check accounted for eight
connections. These observations explain how an unchanged set of clients
can coincide with a changing log.

The original session is `openvr-159070374a9a4bb49b8323dbacc10b93`.
The refusal receipt SHA-256 is
`a35fd08814087812b0935c884ae3fdd3079b9109f72da703b02a0b10dd935929`.
The corresponding server log prefix SHA-256 is
`d907732d62d2f4a8d771f0ba87f07442d1438891d736b14c095df7afe1509608`.

Separately authorized recovery checked the complete client log and the
original process identities again. One graceful quit through the original
monitor closed all eight connections. No owned processes remained. Global
settings, pose, shared capture controls and metadata for all 7,668 entries
stayed unchanged. The Steam manifest changed twice. Both byte comparisons
found only a change to the LastPlayed timestamp. No
probe ran. The failed automatic stop remains the result of this attempt.

| Retained evidence | SHA-256 |
| --- | --- |
| Final server log | effe2da9514304273dbc9ca322ecf0bfa2b95425957822cf61999009a9a8830b |
| Recovery completion | c5aa5cae22e6d42b2829dfa5916e3412cfb043d575e2161092e7a9a477d4d505 |

## Isolated boot at 7798e8c

The [shutdown reader update](https://github.com/JakeGreen2145/UGEVR/pull/364)
reached the automatic quit step. Both pre-quit process snapshots contained
22 rows. Both log snapshots and the final pre-quit prefix matched byte for
byte over 49,021 bytes. This attempt did not exercise the exception for
additional Steam binding messages.

The original monitor requested one quit and the server logged a graceful
exit. The runner exited 1 after 71.407 seconds with
`Unmatched application cleanup.` The log assigned
`system.vrwebhelper.controllerbinding` to PID 68620 before quit. Both
cleanup records for that alias named PID 53420. The server's quit messages
identify 68620 as `vrwebhelper_controllerbinding` and 53420 as
`vrwebhelper_pairing`. The verifier requires the
assignment and cleanup to identify the same process. A graceful server exit
alone cannot establish that match.

The two renderers had the same private browser parent and executable,
but different creation times. Both connected and disconnected. The
validator accounted for all nine client lifecycles and confirmed that
only unityvrtest loaded. No owned process remained. Global settings,
registry, pose, driver and all 7,668 shared capture entries and controls
were unchanged. Only LastPlayed changed in the Steam manifest.

The verifier result remains failed. The [admission decision](software-status.md#headset-coverage) accepts the independent cleanup evidence for lifting the boot hold.
No second quit or recovery launch was needed.

The shutdown reader now reports the assigned and cleared PIDs when an
exact browser alias names a different connected renderer during cleanup.
The offline regression covers both cleanup formats and accepts the matching
PID in each. It leaves the original refusal and the same-process requirement
intact.

| Retained evidence | SHA-256 |
| --- | --- |
| Pre-quit log prefix | 6c8bf73784e60e83860af1eebfb99462fb982b5d0615f48859c1f29434a839c0 |
| Final server log | 31b9f583a555514aff336e49f999b76014e9bd65af4d2f4584b8900b719e9081 |
