# Authored local aim and movement consumer

The adapter uses the [movement reference conversion](../../docs/movement-reference.md) at the local recipient. Apply it after the upstream input owner has delivered filtered, exclusively paired input and resolved the actual recipient. Bind on the Unity thread to the stable recipient and paired source identities plus the current admission generation. A second binding to the same recipient is refused while the first is active. Pass the consumer's current tick independently of the sampled tick. Supply game muzzle and body heading from that recipient and tracked poses sampled for the same tick in common Unity world coordinates. Pass null for lost tracking. Retire this binding before a caller can deliver input from a revoked admission. The last admitted generation stays fenced for the lifetime of the recipient object. Every replacement must have a strictly newer upstream generation, even if the source also changes.

Game-relative movement and game muzzle aim are defaults. Select movement reference and aim independently. Head and selected hand aim use their tracked forward direction. Two-hand aim points from the designated primary hand toward the support hand and requires at least .05 world units of separation. An invalid, coincident or missing support pose falls back to the current primary hand. Loss of the primary hand or selected single pose uses the current game ray. The gameplay muzzle stays the ray origin in every mode. A missing selected movement heading neutralizes movement independently. Refusal yields no adaptation intent. The game owns normal menu input and any behavior outside the authored local binding.

The adapter resolves intent synchronously and leaves execution to the actual consumer. The fixture's recipient casts the delivered gameplay ray into a known physics scene, transforms the delivered stick using its body rotation, and calls `CharacterController.Move`. This is neither a visual weapon orientation nor a camera override. In the first case the same owner performs its separate [roomscale phase](../UnityRoomscale/Validation.md) after the ordinary movement call. The oracle checks the independently observed gameplay displacement before the roomscale sweep and the roomscale displacement separately.

Turning remains with the game in this slice. A controlled turn consumer needs a host-owned transaction that applies one yaw through the existing motor, exposes the accepted pivot compensation and updates the tracking anchor, then rebases roomscale on the same owning phase. The release gate for snap must observe neutral within the accepted admission, including after tracking loss or reassignment. This fixture does not write a second yaw to simulate that authority.

## Offline verification

Run `dotnet run --project tests/LocalGameplay -c Release` at the source root. It compiles the authored adapter, fixture and build method against installed Unity 2019.4.31f1 references and executes the engine-independent acceptance and intent checks. Set `-p:UnityEditorDir=<Editor path>` if needed. The Unity physics, actual recipients, and collision/query behavior require the controlled run below.

## Exclusive headless fixture

Run only at the reviewed exact source with separate authorization and the exclusive validation lease. Budget 120 seconds on the primary Windows desktop with Unity 2019.4.31f1 and Python 3. Use Built-in Windows x64 Mono with `-batchmode -nographics` for both editor and player. This fixture uses authored synthetic tracking and input. No SteamVR, OpenXR, graphical, physical-device or commercial game run is part of the request.

```powershell
$ErrorActionPreference = 'Stop'
if (git status --porcelain) { throw 'Expected a clean reviewed checkout.' }
$unity = 'C:/Program Files/Unity/Hub/Editor/2019.4.31f1/Editor/Unity.exe'
$run = Join-Path $env:TEMP ('ugevr-local-gameplay-' + [guid]::NewGuid().ToString('N'))
$project = Join-Path $run 'Project'
$assets = Join-Path $project 'Assets'
$editor = Join-Path $assets 'Editor'
New-Item -ItemType Directory -Path $editor | Out-Null
Copy-Item sdk/gameplay/LocalGameplayInput.cs,sdk/roomscale/*.cs,src/MovementConversion.cs,src/TrackingMath.cs,src/CameraOffset.cs,diagnostics/UnityLocalGameplay/LocalGameplayScenario.cs -Destination $assets
Copy-Item diagnostics/UnityLocalGameplay/BuildLocalGameplay.cs -Destination $editor
git rev-parse HEAD | Set-Content (Join-Path $run 'source-commit.txt')
$buildLog = Join-Path $run 'build.log'
$build = Start-Process -FilePath $unity -ArgumentList "-batchmode -nographics -quit -projectPath `"$project`" -buildTarget Win64 -executeMethod BuildLocalGameplay.Build -logFile `"$buildLog`"" -WindowStyle Hidden -PassThru
if (!$build.WaitForExit(95000)) { throw "Build timed out. Record the refusal and recover owned PID $($build.Id)." }
if ($build.ExitCode -ne 0) { throw "Build failed. See $buildLog." }
$player = Join-Path $project 'Player/LocalGameplay.exe'
$assembly = Join-Path $project 'Player/LocalGameplay_Data/Managed/Assembly-CSharp.dll'
Get-FileHash -LiteralPath $player,$assembly | Format-List | Out-File (Join-Path $run 'player-hashes.txt')
$receipt = Join-Path $run 'gameplay.jsonl'
$playerLog = Join-Path $run 'player.log'
$process = Start-Process -FilePath $player -ArgumentList "-batchmode -nographics -ugevr-local-gameplay-receipt `"$receipt`" -logFile `"$playerLog`"" -WindowStyle Hidden -PassThru
if (!$process.WaitForExit(15000)) { throw "Player timed out. Record the refusal and recover owned PID $($process.Id)." }
if ($process.ExitCode -ne 0) { throw "Player failed. See $playerLog." }
python -B diagnostics/UnityLocalGameplay/verify.py $receipt
if ($LASTEXITCODE -ne 0) { throw "Receipt replay failed. Evidence is in $run." }
Write-Output $run
```

Pass requires successful editor and player exits, 20 independent recipient observations, invariant remote recipient, and matching authoritative request, accepted body movement, muzzle origin and hit on the known targets. Rejected inputs must cause zero gameplay calls. Retain the source and binary identities, tool versions, logs, raw receipt, replay verdict and owned process cleanup. This run covers the authored synthetic consumer. It does not establish any shipped game's receiver or an automatic profile route.

## First headless attempt

The queue recorded one failed attempt at `7afd220b2fa99106b2e2d6a8e3b62a2729b9caf9`. The Unity editor exceeded its 95-second deadline at 95.406 seconds. The player never launched, so the 20-phase replay remains unverified.

The timed-out editor (PID 30056) subsequently exited. Its log reports return code 0. Postflight found no remaining editor or player process, confirmed the exact clean checkout, retained the disposable project, and released the queue lease with the original failure.

Evidence retained at `X:\local-gameplay-7afd220`.

| Artifact | SHA-256 |
| --- | --- |
| build-exit.json | `608502c557c5177f670bb02dcf14d0f607430cdb870d6d224aa3f4b2d20a2844` |
| build.log | `70b2fd484746fe08682946018aef40b42a9d191ec6f3851ada85a761c15022ef` |
| cleanup.json | `efae6e7720b27e1e4d616c61e8019e4e396d442f4cef78682e33fccab924003e` |
| queue-receipt.json | `638824d4765b5042150a58a37516c546f8850e50c9a6bee49e63824471a42811` |

## Completed headless gameplay validation

The separate queued attempt at `9b5eb0ae476688e242c3ffb4fde9c08c9a91ebbb` completed within both runbook limits. The editor exited zero in 88.257 seconds and the player exited zero in 5.161 seconds. The exact replay passed all 20 authored observations, including accepted movement, authoritative aim and target hits, refused input and remote-recipient preservation.

The start and phase receipts bind the owned editor and player identities. Postflight confirmed zero remaining owned processes and the exact clean checkout. The disposable project was retained and the passing queue result released the lease. The earlier `7afd220` deadline failure remains a separate outcome.

Evidence retained at `X:\local-gameplay-budget-9b5eb0a`.

| Artifact | SHA-256 |
| --- | --- |
| build-phase.json | `95c6548f4d51e833a905a675279742cd8141e29a888392b77f68e6796a8f083d` |
| player-phase.json | `c12265ec1a7f4fbdb5265f7562c26e5036f122332c88fb5d7e13f9458423fdc5` |
| gameplay.jsonl | `3ca5aa429ccf7005ed2ffdd281bffcb223dbd976f800fbab9e0d60e6a7b07cda` |
| replay.txt | `c98cfbbe0df8c29352d1df4b6bbf9adf22ec97c890659c997c5e07f164752236` |
| cleanup.json | `bd57bb9c0c7c0b189858eb5c884baa116c5102898aaaf7f1c9226ffbcdfccbc6` |
| queue-receipt.json | `a682facaa836e90e8ac617fdf5295fa9883e84f15ad6a5fbecab932e5f8d19fb` |
