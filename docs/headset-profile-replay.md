# Offline diagnostic headset matrix replay

## Acquisition handoff

The exclusive validator must verify current driver and SteamVR inventory
and obtain [separate authorization and a lease](software-status.md#headset-coverage)
for the five-profile acquisition. The boot decision alone grants no probe authority. Keep the source checkout clean, build the diagnostic driver
and VRProbe at the exact reviewed revision, and verify that the driver's generated
pose path points at the pinned checkout pose. Keep the driver, generated build,
probe dependency directory, pose and resources immutable during acquisition.

The staging command below reads inputs without starting any process and writes
their canonical manifest to a new private file. Verify the manifest and its
digest independently, retain the exact bytes and pass its lowercase digest
as `$inputSha`. Separately retain the installed SteamVR 2.19.7 executable and
manifest hashes, registered driver paths, exact provider inventory and app
manifest preflight for the authorized desktop.

```powershell
.\scripts\Get-HeadsetProfileInputPins.ps1 -ManifestPath $privateInputManifest | ConvertTo-Json -Depth 5
# Only the exclusive validator, after all gates and a successful claim.
powershell.exe -NoProfile -File scripts/Test-HeadsetProfiles.ps1 -ExpectedInputSha256 $inputSha
```

Run the default five profiles in order in one dedicated shell. Each startup
uses the same-shell no-probe refusal capability until a client is attempted.
During acquisition, automatic bitmap housekeeping is suppressed for this
process and its children. The workstation opt-in is untouched. The runner
rechecks the staged files and private chaperone at profile and probe
boundaries. It checks the stable persisted policy against the isolated
bootstrap, while SteamVR's allowed UI and machine observations may change.
Stop at the first discrepancy and retain any partial evidence. If cleanup
cannot be verified, keep the lease and escalate. Do not kill a timed-out
runtime or retry automatically. Budget 900 seconds for the five acquisitions,
including graceful shutdowns, and 60 seconds for independent offline replay.

## One named readback under Option A

The boot decision in [#522](https://github.com/JakeGreen2145/UGEVR/issues/522)
requires separate admission for this diagnostic. The example uses Quest 3
and requires a separately staged digest. Use a dedicated shell.

```powershell
powershell.exe -NoProfile -File scripts/Test-HeadsetProfiles.ps1 -Profile quest3 -OneShot -ExpectedInputSha256 $inputSha
```

After the independent inventory check, one-shot mode watches the private
server log for both simulator hand activation completions and waits for five
seconds after the later completion. This passive readiness phase has a
10-second deadline and opens no OpenVR client. If readiness times out, only
the original unattempted boot token can enter guarded pre-client shutdown,
after rechecking the staged inputs and inventory. Cleanup failure is reported
separately and preserves the readiness refusal. After a fresh strict ownership
and readiness check, it starts one background VRProbe with no arguments.
The process wait observes that original probe for at most 12 seconds. Timeout is terminal
even if the process exits later. On process timeout, ambiguous start or
unproven client ownership,
preserve the private session and evidence for the authorized operator. The
runner does not kill, retry, start a second client, or switch shutdown routes.

To request graceful shutdown through the original monitor, the runner must
prove that the probe exited, reported the simulator serial with zero scene
focus and renderer, and completed its exact background connection and
disconnect in the same private server log. The probe app assignment and both
app clearing records must name the exact probe PID. The monitor shutdown still needs
the independent before-stop inventory, strict process ownership and final log
checks, and zero residual runtime or diagnostic processes. Capture
housekeeping stays suppressed during startup and teardown without modifying
the workstation opt-in. No persistent settings or registered drivers may
change. The single acquisition does not satisfy the five-profile replay below.

Before admission, independently verify and retain each of these inputs.

- The exact reviewed clean commit and named profile. With build-server reuse
  disabled, keep the resulting driver and VRProbe outputs immutable. Verify
  the generated pose path resolves to the pinned checkout.
- The canonical 13-file manifest and lowercase SHA-256 from
  `Get-HeadsetProfileInputPins.ps1`. It covers the driver DLL and manifest,
  settings and input definitions, pose, profiles, private chaperone source,
  and the VRProbe executable, managed assembly, dependency manifest, runtime
  configuration and OpenVR DLL.
- The installed SteamVR 2.19.7 image and manifest hashes, complete installed,
  registered and effective driver inventories, exact private disabled sections
  and sole simulator provider. Retain process ownership and original
  PID/start-time records, isolated settings and registry pins, and independent
  pre/post evidence that shared settings, driver registration and captures
  were unchanged under the no-sweep controls in #284 and #303.
- The reviewed no-sweep boot scope and separate authority for the one simulated
  diagnostic and its original-monitor cleanup. Use the same private evidence
  directory throughout and retain startup, admission, inventory checkpoints,
  snapshot and client record, ownership or refusal record, shutdown receipt
  if available, and final server log.

The five diagnostic logs listed in the [driver isolation audit](driver-isolation-audit.md)
contain three no-argument background VRProbe connections each. The saved
sample falls inside the second connection in all five. The historical runner
at `5375f8e` could repeat acquisition if a probe exited nonzero or lacked a
valid HMD sample or both hands. Its ordinary shutdown also started an extra
probe. That flow accounts for the observed sequence. The first probe's
original output was overwritten, so its reason for retry is unknown.

To verify the retained lifecycle offline, point the command at the original
read-only evidence root. It rehashes each log against the audit, checks the
saved sample's position and replays the original second probe line bodies
and intervals against synthetic process ownership. Repeat and wrong-PID
controls must refuse.

```powershell
powershell.exe -NoProfile -File scripts/Test-RefusedHeadset.ps1 -RetainedEvidenceRoot $retainedEvidenceRoot
```

This establishes the historical app key and disconnect format. It does not
establish present-day clean isolation, startup readiness, successful one-shot
shutdown or the identity of the binaries for a new run. The historical mixed
driver inventories receive no simulator-only admission credit. A renderer
app assignment cleared by a different PID remains a strict refusal.

## Independent replay

Use the original private evidence directories from five separately completed
`Test-HeadsetProfiles.ps1` sessions. Supply one run for each of `quest3`,
`quest2`, `quest3s`, `index`, and `frame`. Retain the exact driver DLL,
VRProbe apphost and VRProbe assembly from the build used for all five runs.
Keep the raw snapshots, startup, admission, client checkpoint, shutdown and
inventory records, and finalized `logs/vrserver.txt` in each original
`evidence/openvr-*` directory. The inventory binds absolute paths from the
private server and currently requires them to resolve at the original location.
The three build files may be supplied from a separate retained copy.

On Windows, with the repository's existing Python evidence dependencies and
Windows PowerShell available, run this from the checkout. Set `$runIds` to the
five `openvr-*` directory names and the three path variables to the retained build files.

```powershell
python -B diagnostics/replay_headset_profiles.py --evidence-root ./evidence `
    --driver $retainedDriver --probe-exe $retainedProbeExe --probe-dll $retainedProbeDll `
    --input-manifest $privateInputManifest --expected-input-sha256 $inputSha @runIds
```

The command reads artifacts only. It checks the canonical staged manifest
against the independent expected digest and compares the retained binary
hashes, replay profile definition, and each private chaperone to its entries.
It recomputes optics, controller roles and
diagnostic layout from each raw probe snapshot. It replays the existing server
inventory audit for the exact log and verifies the successful background
client's path and PID between the admission and final client checkpoints.
Probe UTC time must fall within that process's lifetime. Replay converts the
server's local connection time using the Windows time zone recorded at
admission. It refuses unknown zones and ambiguous or nonexistent DST times.
The first tick of the logged connection millisecond must be at or after
the exact process start and at or before the snapshot sample. Replay refuses
the connection if its millisecond began before process start. The ordinary shutdown
probe runs after the client checkpoint and cannot satisfy this test. The
final log must show a graceful exit following a quit request by the admitted
monitor. Each result binds three binary hashes, the snapshot and its successful
client record, and the completed inventory. Retain the output with the input
hashes. The hashes check consistency with retained records and build bytes.

The command emits a JSON pass only for all five profiles. A refusal names the
run and stage or record that failed. Keep failed and historical receipts.
Older snapshots can still be checked individually with
`python -B diagnostics/hmd_profiles.py <profile> <probe.json>` for historical
optics and role observations. Older receipts without the isolated inventory or
successful-client binding cannot establish this matrix. A changed build or
profile table requires a new coherent set of receipts.

This is [#60](https://github.com/JakeGreen2145/UGEVR/issues/60) diagnostic
simulator evidence. It covers one build and five declared profiles. Gameplay,
physical devices, input delivery to games, and authorization to run SteamVR
have separate gates.
