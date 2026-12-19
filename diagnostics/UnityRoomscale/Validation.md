# Controlled CharacterController roomscale

The extension binds an authored local Unity `CharacterController` and applies tracked horizontal deltas during its existing movement phase. This slice targets an upright Mono owner with a yaw-only view basis and a units-per-meter scale in the positive normal Unity float range. Requests, accepted displacement and view correction must fit in finite Unity coordinates. It has no injector hook and makes no changes to startup settings, player discovery, network ownership or input.

## Movement owner contract

1. After identifying the local player, create one `CharacterControllerRoomscale` on the Unity thread. The binding rejects a second lease for the same controller. The author is responsible for local-player identification and exclusive access during the sweep, including callbacks. The binding cannot arbitrate other scripts that bypass it and call `Move` directly.
2. Apply ordinary game movement before or after the roomscale phase. Call `Step` with one monotonically increasing token per movement phase and the current HMD position in Unity tracking-space meters. Pass null for invalid or unavailable tracking. Pass the same upright anchor/origin basis and scale used for composing the view. Use the HMD center before any eye offsets or tracking-origin translation.
3. Consume the returned world-space `ViewCorrection` once in view composition after the body move. Compensation uses only horizontal displacement observed during the synchronous collision sweep. Any vertical displacement reported from the sweep remains visible in `Accepted` for diagnosis. The correction is a current offset, so it also applies on subsequent draws or idle phases. Keep vertical tracked displacement in the view. Collision rejection can leave live head position beyond the body capsule.
4. Use `Transition.Rebase` on the phase containing a teleport, turn or platform attachment change. Ongoing movement of the same platform can occur outside the roomscale phase. A changed heading or scale also takes a baseline. Use `Transition.Recenter` when the view independently recenters its horizontal tracking origin. This clears the prior horizontal correction. On a respawn or loss of local ownership, dispose the old binding, establish the replacement view origin and bind the new local controller. Phase tokens are scoped to a binding. If a sweep faults, the binding retires and the author must establish a fresh baseline.

## Offline checks

From the repository root on Windows, run `dotnet run --project tests/Roomscale`. The check compiles the adapter, editor build method and player scenario against the real Unity 2019.4.31f1 editor assemblies and executes the engine-independent phase contract. Set `-p:UnityEditorDir=<path-to-Editor>` if Unity is installed elsewhere. It exercises baseline capture, stale and duplicate phases, partial acceptance, vertical view preservation, discarding blocked residual, invalid and recovered samples, explicit rebases, yaw and scale changes, and recentering. Unity is not started.

## Exclusive controlled-player validation

Run only for the reviewed exact commit under the exclusive validation queue with separate execution authorization. This is a standalone synthetic pose script in an empty scene. It uses no XR loader, SteamVR, physical device, or graphics device. Allow 120 seconds total including the Unity editor build and a player timeout of 15 seconds.

In PowerShell at the exact source root, stage the disposable project and keep the receipt directory for review.

```powershell
$unity = 'C:/Program Files/Unity/Hub/Editor/2019.4.31f1/Editor/Unity.exe'
$run = Join-Path $env:TEMP ('ugevr-roomscale-' + [guid]::NewGuid().ToString('N'))
$project = Join-Path $run 'Project'
$assets = Join-Path $project 'Assets'
$editor = Join-Path $assets 'Editor'
New-Item -ItemType Directory -Path $editor | Out-Null
Copy-Item sdk/roomscale/*.cs,src/TrackingMath.cs,src/CameraOffset.cs,diagnostics/UnityRoomscale/RoomscaleScenario.cs -Destination $assets
Copy-Item diagnostics/UnityRoomscale/BuildRoomscale.cs -Destination $editor
git rev-parse HEAD | Set-Content (Join-Path $run 'source-commit.txt')
$buildLog = Join-Path $run 'build.log'
$build = Start-Process -FilePath $unity -ArgumentList "-batchmode -nographics -quit -projectPath `"$project`" -buildTarget Win64 -executeMethod BuildRoomscale.Build -logFile `"$buildLog`"" -WindowStyle Hidden -PassThru
if (!$build.WaitForExit(95000)) { throw "Build timed out. Record the refusal and recover the owned PID $($build.Id)." }
if ($build.ExitCode -ne 0) { throw "Build failed. See $buildLog." }
$player = Join-Path $project 'Player/Roomscale.exe'
Get-FileHash $player, (Join-Path $project 'Player/Roomscale_Data/Managed/Assembly-CSharp.dll') |
    Format-List | Out-File (Join-Path $run 'player-hashes.txt')
$receipt = Join-Path $run 'phases.jsonl'
$playerLog = Join-Path $run 'player.log'
$process = Start-Process -FilePath $player -ArgumentList "-batchmode -nographics -ugevr-roomscale-receipt `"$receipt`" -logFile `"$playerLog`"" -WindowStyle Hidden -PassThru
if (!$process.WaitForExit(15000)) { throw "Player timed out. Record the refusal and recover the owned PID $($process.Id)." }
if ($process.ExitCode -ne 0) { throw "Player failed. See $playerLog." }
python -B diagnostics/UnityRoomscale/verify.py $receipt
if ($LASTEXITCODE -ne 0) { throw "Receipt failed verification. Evidence is in $run." }
Write-Output $run
```

The replay checks the actual before/after body and interaction positions against known geometry and scripted inputs. The entry face of the closed door is at X=1.5 and the capsule radius is .25. A partial sweep stops at the face within the skin tolerance. A second push stays blocked, and opening the door while the pose is held produces no replay. Reverse movement and fresh displacement still work. Gravity, parent translation and teleport appear before the roomscale sweep. View observations verify that accepted horizontal movement does not double the tracked camera displacement and vertical tracking survives. The other controller remains at its original position.

Retain the build and player logs, source commit, binary hashes, phase receipt, replay result and process cleanup result. Replay is available without launching Unity by passing a retained receipt to `verify.py`. This fixture covers the cooperative movement authority and collision response. Production session activation, other motors, independent head contact and fade, physical qualification and compatibility with commercial games require separate evidence.

## Controlled result at f2693d6

One claimed Unity 2019.4.31f1 x64 Mono fixture passed with the Null graphics
device. The editor built the fresh project in 84.09 s and the player ran
in 4.97 s. Both exited zero. Independent replay accepted all 20 phase
receipts, including the blocked sweep, fresh displacement after the door
opened, view correction and the unchanged second controller.

The queue recorded a pass. The checkout remained clean and no owned
process remained. The disposable project and receipts are retained in
`X:\roomscale-f2693d6`.

| Artifact | SHA-256 |
| --- | --- |
| phases.jsonl | `9c830ae545208ffd9da4e962aa43c2722726fdf07e3f23815b521a8e95fedf05` |
| player.log | `ac1a4a406f13ff34dec4d971da85f698244f7a4b99e3aa38f6459210feac948a` |
| player-hashes.json | `fb193d52e3e949f1d85a3286594c963a8711910f3b5c77a30489c674cc2ebeb8` |
| build.log | `afaef6622a12b894196087ea001eb1505845c550e0e39ec46e5e7f857a6965ad` |
