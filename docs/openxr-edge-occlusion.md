# Built-in stereo edge occlusion and gameplay cadence

This opt-in check runs the packaged Mono injector in the Unity 2019.4.31f1
Built-in D3D11 probe with the private scripted OpenXR loader. It adds depth
occlusion and gameplay cadence coverage to the existing stack and temporal
checks. The foreground quad moves on a scripted input pulse consumed once in
each Unity Update. It passes in front of a stationary quad that crosses the
right border of the eye frusta. The left eye sees a clipped strip of the rear
quad. The right eye sees the foreground cover a moving region of the rear
quad. The fixture queues the foreground first so the later rear draw needs
the depth test to preserve it.

Independent pre-render and post-render callbacks verify that the two eye
draws observe the same game tick, input poll and foreground position. The
observer reads rows 120, 128 and 136 from both eye targets after the pair.
The edge check covers columns 192–255, including a black guard band before
the nearest quad at x=225. The native loader checks the moving white marker
in the middle of these rows on each submitted slice. The scanline oracle
projects authored world coordinates through the scripted eye origins and FOV,
then checks foreground, rear and background pixels away from raster edges.
It does not derive visibility from the rendered camera's matrices. The
fixture shader writes explicit low-valued UNORM codes so the scripted loader's
existing white-marker submission oracle still runs on both submitted slices.
The readback uses linear RGBA32 and a failed scanline logs raw RGB run starts.

## Offline checks

```powershell
./scripts/Test-UnityOpenXREdgeOcclusion.ps1
./scripts/Test-UnityOpenXRProbe.ps1
./scripts/Test-UnityOpenXRProbeReport.ps1
```

The controls reject swapped eyes, desktop frustum culling, depth overwrite,
stale movement, extra polls or gameplay ticks, malformed receipts, and runs
with no motion across their captured pairs. The second command compiles
against the pinned editor's assemblies without starting Unity.

## Exclusive validation procedure

Run only on the assigned validation worker after the exact harness commit has
passed review and the validation queue has authorized the attempt. Use a
disposable player workspace, Unity 2019.4.31f1, and the verified `9ea4534`
OpenXR archive from the LOCAL probe. Allow up to 240 seconds for the build
and 90 seconds for the player, plus packaging and evidence collection.

```powershell
$sha = '8c7acf58a04b9b42239e25304cb3b82de5698d7654ff95190474001d77379ce9'
./scripts/Test-UnityOpenXRProbe.ps1 -RunPlayer -EdgeOcclusion -InjectorArchive $zip -ArchiveSha256 $sha
```

Require eight numbered occlusion receipts and eight valid native swapchain
pairs, with strictly increasing frame identities and matching last display
time. Each pair must have two eye callbacks, the same game state in both eyes
and all three expected scanlines in each target. Require at least two input states
in the captures. Require zero player exit, desktop restoration and all four
successful OpenXR destruction calls. Retain the result, build and player
logs, package manifest and recorded hashes. Report cleanup independently if
an assertion fails. The runner stages no OpenVR binaries.

Verify the logs against the hashes in `result.json` and replay the native
reader with the recorded player exit code. Run the eight-pair reader only
when the receipt includes a final display time. A missing time leaves the
eight-pair check unverified.

```powershell
./scripts/Read-UnityOpenXRProbe.ps1 -Log $log -ExitCode $receipt.exitCode -Injected
if ($null -ne $receipt.lastDisplayTime) {
    ./scripts/Read-UnityOpenXREdgeOcclusion.ps1 -Log $log -LastDisplayTime $receipt.lastDisplayTime
}
```

This procedure covers a scripted game input consumer and pre-transfer eye
render targets alongside the loader's separate submitted-slice checks. URP
and HDRP are outside this fixture because the packaged OpenXR eye owner
requires Built-in. Shipped-game input and physics, lit or temporal effects,
external runtimes, and physical presentation require their own evidence.

## Controlled refusal at 66740a4

One run used the reviewed 66740a4 harness and the verified 9ea4534 package.
The player exited 1 after the first independent pixel refusal. Eye 0 at
input 2, column 246, expected the rear quad and read background. The
command took 32.31 s. The eight-pair occlusion and cadence gate remains
unverified.

The separate cleanup receipt shows tick 4 drained with a skipped frame
and four zero destroy results. No owned process remained. All four
recorded log hashes matched and offline replay reproduced the native
reader's refusal and cleanup fields. The eight-pair reader lacked a
completed pair sequence and final display time. The queue recorded
failure after cleanup.

Evidence is in `evidence/unity-openxr-0c80cc6498b94978a6f2630e64bb8dd6`
with replay at `X:\u43edge-66740a4-replay.json`.

| Artifact | SHA-256 |
| --- | --- |
| result.json | `42b7a2fc60b4897fa3dc4b581ba36081f6908a8aecfafb4726d1204bd962781f` |
| player.log | `c23b3bedd53ec99150a073750ef2b7dfe0455a45855c6458c14487d791d1a9bb` |
| Replay JSON | `1d9e740c1ec1da6f769463356a3a2c3d74a0c8ebd16d4dbbbb977c1c6bf1648d` |

That harness recorded only the pixel classification. The cause remains
unresolved. The dedicated shader, three-row readback and RGB diagnostics
described above were introduced after this attempt.

## Controlled pass at b358eba

One separately authorized run used harness b358eba and the same verified
9ea4534 package. It exited zero in 48.63 s. The scripted loader validated
eight submitted pairs. The independent scanline and cadence checks
validated all eight pairs, two eye callbacks per pair and four input
states. Both eyes observed the same input poll and update for each pair.
The final display time was 88888888 ns.

All four recorded log hashes matched and both offline readers reproduced
the result. The owner drained at tick 10 with a skipped frame and four
zero destroy results. No process remained and the queue recorded a pass.
The previous 66740a4 refusal remains recorded above.

Evidence is in evidence/unity-openxr-6a6fafac5d1641af91fc8beb9aa1cc54
with replay at X:\u43edge-b358eba-replay.json.

| Artifact | SHA-256 |
| --- | --- |
| result.json | e05df5bd6914796620cb0b6116e00d3425d4b08a8ab491ac29b618832e6ec987 |
| player.log | 764eb4f5bfaabb3a3145017e7ef208378a96e1374118352c26c67797e3801732 |
| Replay JSON | 187fa1525b8f552a3b8da92961be3cffaf140a75f86b9f247da91b453c23e09f |
