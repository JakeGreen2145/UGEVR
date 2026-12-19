# Packaged Mono OpenXR LOCAL change probe

The private loader queues VISIBLE and an effective LOCAL change in the same
poll batch after the first validated pair. Period 2 must end empty before
acquire or locate. The next prediction uses generation 2 and both view
positions move by 0.125 m. The observer checks calibration generation and the
loader checks original poses, FOV, slice order and eight moving marker pairs.
Reusing the previous calibration would shift the markers and fail readback.

The overlap case queues two changes before the boundary. It requires stage
13, retired generation, one validated pair and all four cleanup results zero.

Only the exclusive validation worker may run the player. Use a verified
archive built with `-IncludeOpenXRHost`. Stop at the first unexpected result.

```powershell
./scripts/Test-UnityOpenXRProbe.ps1 -RunPlayer -InjectorArchive $zip -ArchiveSha256 $sha -LocalSpace change
./scripts/Test-UnityOpenXRProbe.ps1 -RunPlayer -InjectorArchive $zip -ArchiveSha256 $sha -LocalSpace overlap
```

Retain both evidence directories. To replay a retained receipt, first check
the player log against its recorded hash, then use its mode and exit code.

```powershell
$receipt = Get-Content -LiteralPath $resultJson -Raw | ConvertFrom-Json
$log = Join-Path (Split-Path $resultJson -Parent) 'player.log'
if ((Get-FileHash -LiteralPath $log).Hash -ne $receipt.logs.'player.log') { throw 'Changed player log' }
./scripts/Read-UnityOpenXRLocal.ps1 -Log $log -Mode $receipt.mode -ExitCode $receipt.exitCode
```

Offline loader checks use synthetic eye images. The controlled player is
needed to verify actual camera recalibration and desktop restoration.

## Controlled result at ade46cc

The ade46cc harness used the verified 9ea4534 package. The same archive
SHA-256 `8c7acf58a04b9b42239e25304cb3b82de5698d7654ff95190474001d77379ce9`
bound both scripted observations. The change run passed in 38.37 s with
eight pairs and generation 2 after the effective boundary. The overlap
run passed in 33.74 s with one pair, the expected stage 13 refusal and
four zero destroy results. Both players exited zero.

The retained receipts and their recorded log hashes passed offline
verification and replay. The queue recorded completion, and no owned
process remained.

| Receipt directory under evidence/ | result.json SHA-256 |
| --- | --- |
| unity-openxr-e440843fe41545be95311675c5db87f6 | `7d0419b5d28483bf4d3439e3c0a29a468bf9028639f33b1ae87fb4658a0d035f` |
| unity-openxr-6402160129be4ca59d39236057fd911e | `2925429c53cbf63034a3db86c6ccab9cac3302c6930289765998fe9dc91d3ecc` |

Replay output is retained in `X:\u43local-ade46cc-change-replay.json`
and `X:\u43local-ade46cc-overlap-replay.json`. This covers the packaged
Mono path with the private scripted loader. External runtime and
physical headset verification remain deferred.
