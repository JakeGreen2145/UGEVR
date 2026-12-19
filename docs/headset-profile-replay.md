# Offline diagnostic headset matrix replay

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
    --driver $retainedDriver --probe-exe $retainedProbeExe --probe-dll $retainedProbeDll @runIds
```

The command reads artifacts only. It recomputes optics, controller roles and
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
