# Independent tracked-head contact

An authored local player can opt in by creating a `HeadContact` from its existing `CharacterControllerRoomscale` lease. Bind one probe per lease and declare the blocking layer mask and the contact and proximity radii in Unity world units. The probe uses the local player's loaded scene and excludes the owner's transform subtree, triggers, and colliders from other scenes. Supported blockers are box, sphere, capsule, and convex mesh colliders. An unsupported hit or a full query buffer reports Unavailable and clears the fade. Keep proxy colliders owned by this player under the controller's transform.

After the game and roomscale movement phases, synchronize physics at the host's normal boundary and pass the current composed HMD center to `Sample`, before applying eye offsets. Null means tracking is unavailable. Use a monotonically increasing render frame and the caller's scene. On teleport, recenter or explicit scene handoff, call `Invalidate` before composing a replacement pose. Sample the replacement pose even when the body has no movement request. A stale read cannot reuse an earlier frame's fade. The probe never moves either controller or changes the pose, including head height. Disposing the probe or local lease clears its result.

The output opacity is zero in clear space, ramps linearly through the configured proximity band, and reaches one at contact. To present it on a supported Unity renderer, supply the dedicated shader to `HeadContactWorldFade`. For each eye, composite between two distinct world-image render targets using the same frame and scene. Invoke this before the [fixed recenter panel](../../docs/recenter-panel.md) or any equivalent dedicated injector-control pass. Pass only the world image into the fade. A later control pass uses its existing depth and trusted pointer contract. The fade owns no camera, canvas, control events or input grabs. Dispose the optional compositor to release its material. Disabled or unavailable contact leaves subsequent world images unfaded. The standalone fixture exercises the opacity readout. It has no automatic render hook or production panel activation.

## Offline checks

From the source root, run `dotnet build tests/HeadContact -c Release` to compile the real Unity 2019.4.31f1 adapter and fixture methods. Use `-p:UnityEditorDir=<path-to-Editor>` for another install location. Run `dotnet run --project tests/Roomscale -c Release` for the existing owner-phase checks, and `dotnet run --project tests/RecenterPanelStereo -c Release` for the separate control pass contract.

## Exclusive Null-device validation

The reviewed exact commit requires a separate authorization and the exclusive runtime lease for the headless fixture. Budget 120 seconds total. No SteamVR, OpenXR, hardware device, display or graphical pass. Use a clean checkout on the primary Windows desktop with Unity 2019.4.31f1 and Python 3.

```powershell
$unity = 'C:/Program Files/Unity/Hub/Editor/2019.4.31f1/Editor/Unity.exe'
$run = Join-Path $env:TEMP ('ugevr-head-contact-' + [guid]::NewGuid().ToString('N'))
$project = Join-Path $run 'Project'
$assets = Join-Path $project 'Assets'
$editor = Join-Path $assets 'Editor'
New-Item -ItemType Directory -Path $editor | Out-Null
Copy-Item sdk/roomscale/*.cs,sdk/roomscale/*.shader,src/TrackingMath.cs,src/CameraOffset.cs,diagnostics/UnityHeadContact/HeadContactScenario.cs -Destination $assets
Copy-Item diagnostics/UnityHeadContact/BuildHeadContact.cs -Destination $editor
git rev-parse HEAD | Set-Content (Join-Path $run 'source-commit.txt')
$buildLog = Join-Path $run 'build.log'
$build = Start-Process -FilePath $unity -ArgumentList "-batchmode -nographics -quit -projectPath `"$project`" -buildTarget Win64 -executeMethod BuildHeadContact.Build -logFile `"$buildLog`"" -WindowStyle Hidden -PassThru
if (!$build.WaitForExit(95000)) { throw "Build timed out. Record the refusal and recover the owned PID $($build.Id)." }
if ($build.ExitCode -ne 0) { throw "Build failed. See $buildLog." }
$player = Join-Path $project 'Player/HeadContact.exe'
Get-FileHash $player, (Join-Path $project 'Player/HeadContact_Data/Managed/Assembly-CSharp.dll') |
    Format-List | Out-File (Join-Path $run 'player-hashes.txt')
$receipt = Join-Path $run 'head-contact.jsonl'
$playerLog = Join-Path $run 'player.log'
$process = Start-Process -FilePath $player -ArgumentList "-batchmode -nographics -ugevr-head-contact-receipt `"$receipt`" -logFile `"$playerLog`"" -WindowStyle Hidden -PassThru
if (!$process.WaitForExit(15000)) { throw "Player timed out. Record the refusal and recover the owned PID $($process.Id)." }
if ($process.ExitCode -ne 0) { throw "Player failed. See $playerLog." }
python -B diagnostics/UnityHeadContact/verify.py $receipt
if ($LASTEXITCODE -ne 0) { throw "Receipt failed verification. Evidence is in $run." }
Write-Output $run
```

The box starts at X=1 and Y=2.3. With both bodies stationary, the independent replay requires half opacity at X=.7, full opacity near the face and inside the box, and clear output when the head ducks under it. It also checks local proxy and trigger exclusion, obsolete frames, tracking loss and recovery, teleport invalidation and same-frame resampling, saturation, scene transfer, and disposal of the body lease. Retain the source and binary identities, logs, exit codes, raw receipt, replay verdict and cleanup outcome.

Null-device results establish contact queries and opacity commands. A separately authorized graphical test would need both eye images at clear, half, and full opacity with independently checked world pixels, a later dedicated panel that remains visible and responds to its trusted pointer, and a post-disable frame with restored world pixels. This run does not establish stereo pixels, live injector integration, or physical protection.

## Controlled result at 1abfc85

One claimed Unity 2019.4.31f1 x64 Mono fixture passed with the Null graphics
device. The editor built the disposable project in 89.63 s and the player
ran in 3.33 s. Both exited zero. The independent reader accepted all 20
head-contact and fade-opacity observations, including stationary body
contact, ducking, invalidation, saturation, scene transfer and lease
disposal.

The queue recorded a pass. The checkout remained clean and no owned
process remained. The disposable project and receipts are retained in
`X:\head-contact-1abfc85`.

| Artifact | SHA-256 |
| --- | --- |
| head-contact.jsonl | `dc53afbf3519ad5e275eecd9c2fb9cb4e4390f51c36a3969a7678ec5d70de706` |
| player.log | `d10f9d835262f6d08f3ba26b167812b46e1a033a02e7cfa65a1b8fa9b16992e8` |
| player-hashes.json | `2d6f58aa8fec92d61dd040d0ace3741687ecc4cf091aa07ef47dd17e5dba3e82` |
| build.log | `5378bb6e489dd2799360f6e6e653fae37be79539f709d08629f7008578739c1c` |
