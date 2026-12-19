# Simulator inventory for smoke evidence

SteamVR experiments remain on hold. This change grants no runtime authorization.
Both runners use the [private boot controls](isolated-boot-check.md) from #206.
The stack wrapper in #199 has a separate shutdown path. A successful isolated
boot-only proof and fresh authorization are prerequisites for smoke runs.

Both runners capture the private monitor startup in UTF-8 and use
<code>scripts/SmokeDriverInventory.ps1</code>. Admission waits up to 35 seconds
for startup markers. It validates the isolated bootstrap policy, requested profile,
private paths, fresh process identities and the sole loaded driver before any
profile probe or save preparation. The worker checks the same admission immediately
before controller launch. Profile probes check before each attempt and after readback.
The runner keeps save restoration and shutdown independent of the proof verdict.

Each startup gets a fresh same-shell token. Admission checks its original monitor,
server, compositor and private policy. Before any probe or worker attempt, failure
routes exclusively to the one-use, no-probe shutdown in #206. The run still fails
after a graceful refusal shutdown. Missing or uncertain ownership leaves the session
for the exclusive validator. Never retry with ordinary shutdown.

Once a client may have started, ordinary shutdown can itself launch a probe.
It requires a fresh driver audit, the original admission and client checkpoint
as intact log prefixes, unchanged process identities and no active game or probe.
An uncertain or mixed session stays open for investigation. The shutdown audit
leaves the original prelaunch checkpoint intact for gameplay replay.

After graceful shutdown, completion checks the full server log through
<code>Assert-SteamVRDriverInventory.ps1 -RequireExit</code>. Both admitted snapshots
must be byte prefixes of that log. Gameplay also requires a single scene connection
after the final prelaunch snapshot matching the staged executable and owned PID.
The launch, injector status and clean stop must agree. The private local evidence
includes absolute paths. Keep these receipts with the run and pin their hashes
independently for queue admission. Local hashes alone do not establish provenance.

* Retain start.log, shutdown.json, driver-admission.json, driver-check.json and
  steamvr-inventory.json under each smoke run or profile probe. Keep report.json
  and session/{receipt.yaml,injector-status.yaml,stop.txt} for gameplay, or
  receipt.json and probe.json for a profile probe.
* Retain the matching openvr session with openvrpaths.vrpath, bootstrap-settings.json,
  config directory and logs/vrserver.txt at the original absolute paths.
* The stack wrapper uses the same phases with canted optics and no hands.
  Its helper receipt is driver-inventory.json so the stack-specific proof remains separate.

Offline gameplay replay exposes driverIsolation per run and keyed by profile in
the matrix. New reports set inventoryRequired before startup. Historical reports
return null only when both inventory fields and all inventory markers and files
are absent. They cannot qualify as simulator-only evidence. Missing or broken
proof on a marked run fails replay. For profile-only
replay, use the original profile and inventorySha256 from the pinned receipt.

~~~powershell
& ./scripts/Test-SmokeShutdown.ps1
& ./scripts/Test-RefusedHeadset.ps1
& ./scripts/SmokeDriverInventory.ps1 -Phase Replay -RunDirectory $folder -Headset $id -ExpectedHash $receipt.inventorySha256
python -m unittest tests.test_smoke_inventory tests.test_smoke_profile_matrix
~~~

The fixtures use temporary files and mock process objects. They start no runtime,
player or probe. Inventory evidence does not establish physical output or OpenXR binding.
