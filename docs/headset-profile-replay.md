# Offline diagnostic headset matrix replay

## Single-profile replay

Replay one completed one-shot acquisition with its original evidence
directory, exact stationary checkout and independently verified staging
manifest. Pass absolute paths to the retained checkout's `evidence`
directory and three build files. The execution checkout stays at its pinned
location so the logged probe path and the driver's compiled pose path can
be verified.

```powershell
python -B diagnostics/replay_headset_profiles.py --single-profile quest3 --evidence-root $originalEvidence --driver $driver --probe-exe $probeExe --probe-dll $probeDll --input-manifest $privateInputManifest --expected-input-sha256 $inputSha $runId
```

This read-only entry rehashes all 13 stationary inputs before and after
replay, checks the exact named profile and admitted driver and probe paths,
and reuses the inventory, lifetime, profile and same-monitor shutdown
checks from matrix replay. It refuses extra VRProbe connections and a
nonzero scene focus or renderer. Its result has scope `single-profile`;
the five-profile command below still requires five distinct runs. Replay
does not start a runtime or authorize acquisition.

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
