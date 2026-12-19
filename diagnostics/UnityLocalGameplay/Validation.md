# Authored local aim and movement consumer

The adapter uses the [movement reference conversion](../../docs/movement-reference.md) at the local recipient. Apply it after the upstream input owner has delivered filtered, exclusively paired input and resolved the actual recipient. Bind on the Unity thread to the stable recipient and paired source identities plus the current admission generation. A second binding to the same recipient is refused while the first is active. Pass the consumer's current tick independently of the sampled tick. Supply game muzzle and body heading from that recipient and tracked poses sampled for the same tick in common Unity world coordinates. Pass null for lost tracking. Retire this binding before a caller can deliver input from a revoked admission. The last admitted generation stays fenced for the lifetime of the recipient object. Every replacement must have a strictly newer upstream generation, even if the source also changes.

Game-relative movement and game muzzle aim are defaults. Select movement reference and aim independently. Head and selected hand aim use their tracked forward direction. Loss of the primary hand or selected single pose uses the current game ray. The gameplay muzzle stays the ray origin in every mode. A missing selected movement heading neutralizes movement independently. Refusal yields no adaptation intent. The game owns normal menu input and any behavior outside the authored local binding.

## Passing the support hand across the primary

With either primary selected, the two-hand target points toward the support
hand at separations of 0.15 world units or more. At 0.05 or less it uses
primary-hand forward and reports that single hand as the effective aim.
Between these distances a smoothstep weight blends the angle along the
shorter arc, with a special case near the backward direction. At 0.10 the
target is halfway around the turn. Within about 2.5 degrees of directly
backward the blend holds the previous turning plane in controller space.
Without a previous plane it turns toward local right. The allowed turn
per sample widens until the shortest arc applies again at a forward dot
product of -0.98. Reaching either distance limit, losing tracking or
cancelling clears this memory.

An active tracked toggle stays selected during a close pass with two valid
poses. The optional time filter follows the blended target through contact.
An invalid or missing support pose immediately falls back to the primary
hand for direct aim or to Game for toggled aim. Restoring tracking after
actual loss still requires a fresh toggle press in toggle mode.

The offline contract sweeps from +0.20 to -0.20 and back in 0.001-unit
steps, with a fixed primary and both choices of hand. It checks transverse
and axial motion, full re-entry, unit length, unchanged muzzle and movement,
and a filtered transverse pass with the toggle active. Its peak step
measurements describe those paths only. A separate unsmoothed sweep at
0.10 crosses the backward direction from both sides, verifies the turn
stays on the chosen side and checks reset after contact and loss. The
archived player checks cover coincidence and loss. Only the offline
contract exercises these sweeps.

The adapter resolves intent synchronously and leaves execution to the actual consumer. The fixture's recipient casts the delivered gameplay ray into a known physics scene, transforms the delivered stick using its body rotation, and calls `CharacterController.Move`. This is neither a visual weapon orientation nor a camera override. In the first case the same owner performs its separate [roomscale phase](../UnityRoomscale/Validation.md) after the ordinary movement call. The oracle checks the independently observed gameplay displacement before the roomscale sweep and the roomscale displacement separately.

## Opt-in aim response

For a tracked aim method, choose a response speed by passing a half-life in
seconds. With smoothing enabled, supply the same monotonic timestamp in
seconds for the consumer tick and sample tick. Frame numbers are unsuitable.

```csharp
var input = new LocalGameplayInput(recipient, pairedSource, generation,
    GameplayAim.RightHand, GameplayMovement.Game, enableAimToggle: false,
    aimHalfLifeSeconds: 0.1, controllerPitchDegrees: 12);
```

Each half-life closes half the remaining angle along the shorter arc. A
90° step reaches 45° at 100 ms and 67.5° at 200 ms in this example. A
shorter half-life turns faster. Zero bypasses smoothing. The legacy overloads
use zero half-life and zero pitch. Pitch in [-90°, 90°] tilts local forward
toward controller up for positive values, including on a primary-hand
fallback. Head aim, the line between two hands, movement and the game
muzzle receive no controller pitch correction.

The first tracked sample takes effect immediately. Game aim always bypasses
interpolation. Loss, interrupted local
input and a new generation discard prior direction. Call `CancelAimToggle()`
when delivery stops, even for a direct binding with smoothing enabled.
The offline checks measure direction only. The archived Unity player runs
did not use these options.

## Opt-in aim toggle

To start in Game and switch to a configured tracked method, pass
`enableAimToggle: true` to the constructor overload with a non-Game aim.
The local recipient reserves a separate toggle action in its upstream input
owner and copies its absolute level into `OwnedGameplayTick.AimToggleDown`.
The adapter does not bind, consume or forward a game action. Without the
opt-in, the original direct aim selection and fallbacks still apply.

A valid neutral sample arms one press. Turning tracked aim off uses the
current game muzzle and forward direction. Losing any pose required by the
configured tracked method immediately returns to Game, even if one hand could
still supply an aim ray. Tracking recovery requires another valid neutral
sample and an explicit press. Call `CancelAimToggle()` when the source stops
delivering ticks, and dispose the binding when its admission ends. The
recipient must use ordinary game aim on a refused or missing tick and must
discard any previous intent.

An accepted intent reports its active `EffectiveAim` and a one-tick
`AimChange` for tracked selection, game selection, tracking loss or resumed
delivery after an interruption that reset tracked aim. Use the change to
update the recipient's own notification, and clear its tracked indicator
when the host stops consuming inputs. The managed fixture asserts these
notifications and the resulting rays. The archived player cases below
exercise the earlier direct aim modes.

Turning remains with the game in this slice. A controlled turn consumer needs a host-owned transaction that applies one yaw through the existing motor, exposes the accepted pivot compensation and updates the tracking anchor, then rebases roomscale on the same owning phase. The release gate for snap must observe neutral within the accepted admission, including after tracking loss or reassignment. This fixture does not write a second yaw to simulate that authority.

## Offline verification

Run `dotnet run --project tests/LocalGameplay -c Release` at the source root. It compiles the authored adapter, fixture and build method against installed Unity 2019.4.31f1 references and executes the engine-independent acceptance and intent checks. Set `-p:UnityEditorDir=<Editor path>` if needed. The Unity physics, actual recipients, and collision/query behavior require the controlled run below.

## Exclusive headless fixture

Run once at the reviewed exact source with new, separate authorization and the exclusive validation lease. Reserve 240 seconds on the primary Windows desktop with Unity 2019.4.31f1 and Python 3. Allow 180 seconds for the fresh editor build, 15 seconds for the player, and up to 15 seconds to observe the owned process after a timeout. The remaining time covers staging, replay and cleanup. Use Built-in Windows x64 Mono with `-batchmode -nographics` for both stages. This fixture uses authored synthetic tracking and input. No SteamVR, OpenXR, graphical, physical-device or commercial game run is part of the request.

The original request at `7afd220` failed at 95.406 seconds while building. The editor later exited without intervention and its final log reports code zero. There is no precise observed exit timestamp. Unity's shutdown report attributes 125.9 seconds to project initialization, including 80.35 seconds of initial script refresh and 18.45 seconds of asset database refresh. These nested timings explain why a fresh project needs more than the earlier editor cap. The original request remains failed and produced no player receipt.

Before each launch, the phase helper refuses conflicting Unity, fixture or SteamVR processes and reserves the phase in the evidence directory. Immediately after launch it writes the owned PID, executable and start time to a separate start receipt before waiting. An editor timeout or wait failure permanently bars the player in that attempt, even if the same PID later exits successfully. The helper writes the first timeout and the later exit observation separately. If a process survives the observation window or the phase is interrupted, retain the lease and recover only the PID from the start receipt after verifying its executable and start time. Do not rerun either phase or reuse that evidence directory.

```powershell
$ErrorActionPreference = 'Stop'
if (git status --porcelain) { throw 'Expected a clean reviewed checkout.' }
. ./diagnostics/UnityLocalGameplay/Invoke-OwnedPhase.ps1
$unity = 'C:/Program Files/Unity/Hub/Editor/2019.4.31f1/Editor/Unity.exe'
$run = Join-Path $env:TEMP ('ugevr-local-gameplay-' + [guid]::NewGuid().ToString('N'))
$project = Join-Path $run 'Project'
$assets = Join-Path $project 'Assets'
$editor = Join-Path $assets 'Editor'
New-Item -ItemType Directory -Path $editor | Out-Null
Copy-Item sdk/gameplay/LocalGameplayInput.cs,sdk/roomscale/*.cs,src/MovementConversion.cs,src/TrackingMath.cs,src/CameraOffset.cs,diagnostics/UnityLocalGameplay/LocalGameplayScenario.cs -Destination $assets
Copy-Item diagnostics/UnityLocalGameplay/BuildLocalGameplay.cs -Destination $editor
git rev-parse HEAD | Set-Content (Join-Path $run 'source-commit.txt')
Get-ChildItem -LiteralPath $assets -File -Recurse | Get-FileHash |
    ConvertTo-Json | Set-Content -Encoding utf8 (Join-Path $run 'stage-hashes.json')
$buildLog = Join-Path $run 'build.log'
Invoke-OwnedPhase -Phase build -RunDirectory $run -Executable $unity -Arguments "-batchmode -nographics -quit -projectPath `"$project`" -buildTarget Win64 -executeMethod BuildLocalGameplay.Build -logFile `"$buildLog`""
$player = Join-Path $project 'Player/LocalGameplay.exe'
$assembly = Join-Path $project 'Player/LocalGameplay_Data/Managed/Assembly-CSharp.dll'
Get-FileHash -LiteralPath $player,$assembly | Format-List | Out-File (Join-Path $run 'player-hashes.txt')
$receipt = Join-Path $run 'gameplay.jsonl'
$playerLog = Join-Path $run 'player.log'
Invoke-OwnedPhase -Phase player -RunDirectory $run -Executable $player -Arguments "-batchmode -nographics -ugevr-local-gameplay-receipt `"$receipt`" -logFile `"$playerLog`""
python -B diagnostics/UnityLocalGameplay/verify.py $receipt
if ($LASTEXITCODE -ne 0) { throw "Receipt replay failed. Evidence is in $run." }
Write-Output $run
```

Pass requires on-time successful editor and player exits, 20 independent recipient observations, invariant remote recipient, and matching authoritative request, accepted body movement, muzzle origin and hit on the known targets. Rejected inputs must cause zero gameplay calls. Retain the exact source archive and staged-input pins, binary identities, tool versions, logs, phase receipts, any timeout cleanup records, raw player receipt, replay verdict and a final owned-process cleanup check. This run covers the authored synthetic consumer. It does not establish any shipped game's receiver or an automatic profile route.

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
