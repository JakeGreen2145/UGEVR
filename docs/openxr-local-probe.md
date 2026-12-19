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
