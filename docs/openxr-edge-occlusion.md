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
observer reads three center scanlines from both distinct eye targets after the pair.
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
and the expected scanline in each target. Require at least two input states
in the captures. Require zero player exit, desktop restoration and all four
successful OpenXR destruction calls. Retain the result, build and player
logs, package manifest and recorded hashes. Report cleanup independently if
an assertion fails. The runner stages no OpenVR binaries.

To replay, verify the logs against the hashes in `result.json` and run both
readers with the recorded player exit code and final display time.

```powershell
./scripts/Read-UnityOpenXRProbe.ps1 -Log $log -ExitCode $receipt.exitCode -Injected
./scripts/Read-UnityOpenXREdgeOcclusion.ps1 -Log $log -LastDisplayTime $receipt.lastDisplayTime
```

This procedure covers a scripted game input consumer and pre-transfer eye
render targets alongside the loader's separate submitted-slice checks. URP
and HDRP are outside this fixture because the packaged OpenXR eye owner
requires Built-in. Shipped-game input and physics, lit or temporal effects,
external runtimes, and physical presentation require their own evidence.

The first authorized attempt used harness `66740a4` and package `9ea4534`.
The left eye read black at x=246 where the oracle expected the rear quad.
The player exited 1 and all four OpenXR destroy calls succeeded. The failed
attempt recorded the classified pixel alone, so its cause remains unresolved.
The dedicated shader and expanded readback remove implicit color conversions
and capture diagnostic RGB runs while preserving the horizontal edge checks.
