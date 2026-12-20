# Controlled Unity local-player input

This standalone fixture exercises the production `PublicOwnedGamepad` layout, synthetic device, full-state queue and cleanup against Unity Input System 1.0.2. Two recipients have independent action assets and explicit `InputUser` pairings. The local recipient records performed actions by device ID and Dynamic input phase. Each performed delegate checks its live InputUser, paired gamepad, scheme, action instance and control before emitting a callback row. A failed or interrupted callback leaves a sticky fault even if Unity catches the delegate exception. Update consumes the captured user, device, frame, Dynamic update number and value and emits a separate receipt. Replay requires exact one-to-one correspondence within each batch while allowing different action order. The peer has its own synthetic gamepad, scheme and action asset.

The fixture compiles the backend against the package's public API shape. The fixture-only contracts leave the game-specific factory unavailable. Three scripted neutral samples gate each admission. After source loss the fixture disables delivery, unpairs the recipient and removes the device and layout before Unity can process an already queued release. A fresh device and user must pass the same admission sequence. A normal South release earlier in the run serves as the positive control for the release-only action.

The disposable player uses a supported-layout list that excludes native devices. The driver queues only its two synthetic devices and never samples physical controls. It allows its synthetic peer during fixture pairing. Shipped-game competing-device refusal and the Outer Wilds assembly pin are unchanged. This scope covers the fixture's Dynamic phase and cooperative cancellation. Commercial game consumers, physical sources, automatic handoff, Fixed and manual updates, and stereo cadence need separate evidence.

## Offline checks

Use the desktop's Unity 2019.4.31f1 reference assemblies, .NET SDK and cached Input System 1.0.2 archive. `Prepare.ps1` copies the archive into a new project directory, verifies the staged SHA-256 and extracts from that copy while holding it read-only. It omits the embedded package's top-level `Tests/` and `Tests.meta` so Unity imports the original runtime and editor assembly without compiling the package's NUnit suite. Supply `-Package` to use the same archive at a different local path.

```powershell
$project = Join-Path (Get-Location) "build/local-input-$([guid]::NewGuid().ToString('N'))"
./diagnostics/UnityLocalInput/Prepare.ps1 -Project $project
./diagnostics/UnityLocalInput/Compile-Offline.ps1 -Project $project
./diagnostics/UnityLocalInput/Test-Prepare.ps1 -Scratch "$project-preparation-checks"
python -B -m unittest diagnostics.UnityLocalInput.test_verify -v
dotnet run --project tests/ManagedBoundary -c Release -- --gamepad
```

The compile check uses the real package source, built-in Unity UI sources, and installed Unity references. It checks that the staged project selects the .NET 4.x API compatibility profile before compiling against the corresponding Mono references. It compiles the package and fixture with separate Windows player and editor defines, including the package's editor integrations. It supplies the UIElements reference when declared in the staged project manifest. The Unity build verifies the actual import and checks the effective API profile before building the player.

The first exclusive attempt at `d26b72e` stopped during editor import with CS1069 in `InputSettingsProvider.cs`. The package's settings UI requires `com.unity.modules.uielements`, which the original minimal manifest omitted. With that module pinned, the attempt at `473db55` reached the embedded package's own test assembly and stopped with CS0246 for NUnit in `Tests/TestFixture/InputTestFixture.cs`. After excluding that suite, the attempt at `d1206b2` reached the linked production feedback source and stopped with CS0246 for `DynamicMethod`. Unity 2019's default .NET Standard 2.0 profile lacks this type, so preparation now selects .NET 4.x before import. All three editor attempts exited 1 before building a player, and the validator reported zero remaining processes. Runtime evidence requires a separate exclusive attempt from fresh staging.

## Exclusive validation runbook

Prerequisites include review of the exact head, queue authorization for this fixture, and a desktop idle of games, VR sessions and competing validation. Leave physical input devices unused throughout. Prepare a new disposable project from the reviewed head. Use the installed Windows Mono build support. No SteamVR, OpenXR, commercial game, physical controller or GPU rendering is needed.

The exclusive validator must keep custody of the editor and player separately. Record the intended executable, arguments, project and log before each launch and the original process ID, start time and executable path immediately after. Use passive deadlines of 180 seconds for the editor and 30 seconds for the player. Stop on the first discrepancy. Timeout fails even if the process later exits successfully. Preserve the project and logs and retain the original process handle through natural exit on ownership uncertainty. Never force termination, apply an outer kill deadline or retry. Hold the lease until independent reconciliation of both original processes and their descendants.

Pass each element as one raw argument to the approved process owner's argument list. Let that owner escape paths. Build the player in batch mode with graphics disabled.

```powershell
$editor = 'C:/Program Files/Unity/Hub/Editor/2019.4.31f1/Editor/Unity.exe'
$buildLog = Join-Path $project 'build.log'
$buildArgs = @(
    '-batchmode', '-nographics', '-quit', '-buildTarget', 'Win64',
    '-projectPath', $project, '-executeMethod', 'BuildLocalInputPlayer.Build',
    '-logFile', $buildLog)
```

Require an on-time numeric zero editor exit and a successful build log. Pin the freshly built executable, UnityPlayer, Assembly-CSharp and Unity.InputSystem binaries before launching only this fixture. The `-ugevr-local-input` flag explicitly arms it.

```powershell
$playerLog = Join-Path $project 'local-input.log'
$player = Join-Path $project 'Player/LocalInput.exe'
$playerArgs = @(
    '-batchmode', '-nographics', '-ugevr-local-input', '-logFile', $playerLog)
```

Retain the exact head, archive and player hashes, build and player logs, and exit codes. Require two distinct local user/device pairings, one stable peer pairing, 17 callback rows, 16 local receipts and one peer receipt. A receipt-only historical log cannot qualify callback delivery. The player remains a single headless Mono input case using the standalone .NET 4.x profile. Preserve the original three editor refusals below. Each actuation batch must share its Dynamic phase and report the expected processed stick values, analog trigger and digital press exactly once. The ordinary release must perform once. The queued release at loss and idle frames after cleanup must perform zero actions. Require both owned cleanup receipts and the final `LOCAL_INPUT passed local=16 peer=1 dynamic=true` line. Preserve the first error and cleanup outcome for failures.

Replay the original player log against the digest and numeric exit from the independently retained outcome. Do not regenerate the expected digest from the file under review.

    python -B diagnostics/UnityLocalInput/verify.py $playerLog --sha256 $pinnedLogHash --exit-code $observedPlayerExit

The reader checks the held batches at phases 5, 8 and 14, ordinary release and the independent peer movement at phase 7, and both removals. Callback ordering within a single packet may vary. Extra or duplicate events, a changed peer, a reused pairing, split or compressed updates, wrong values and late actions invalidate the trace. Synthetic reader tests establish no player or Steam Input result.

## Headless editor build refusal

The single queued attempt at `d26b72e09bea0fc5bc5dfc1cd628c9461d650002` exited 1 after 32.375 seconds. Unity reported CS1069 in `InputSettingsProvider.cs:39` for `VisualElement`, forwarded to `UnityEngine.UIElementsModule`, followed by CS0115 for the override. The standalone offline compile passed but excludes package editor integrations. The player never launched and its synthetic input behavior remains unverified.

Postflight confirmed the exact clean source revision and zero remaining owned processes. The disposable project and logs were retained and the queue lease was released with a failed result.

Evidence retained at `X:\local-input-d26b72e`.

| Artifact | SHA-256 |
| --- | --- |
| build.log | `1d3f5bce9f1e1c8a81f65511142c142c8c2126ac5b6fa5e2d21bc4caca013955` |
| build-exit.json | `9a0d6ea1b1918901f4b9c742e16a935ca910cdfac61c7420a09d388e4cf40559` |
| cleanup.json | `d38372e846fbccd89aa64dcc833c9b890bb06196bbacd489e23d7450490723a5` |
| queue-receipt.json | `ea0d9041e3b74d6a28a4a32239f723ada90cd61718c5da81bf75c331f9557392` |

## Corrected fixture editor build refusal

The single headless attempt at `473db551c40689b54690bd752a9332f3bc129957` exited 1 after 29.977 seconds. The first compiler error was CS0246 for `NUnit` in the staged Input System package at `Tests/TestFixture/InputTestFixture.cs:5`. The player never launched, so input behavior and the prerequisite for the separate feedback run remain unverified.

Postflight confirmed the exact clean source revision and zero remaining owned processes. The disposable project and logs were retained. The failed result released the queue lease.

Evidence retained at `X:\local-input-473db55`.

| Artifact | SHA-256 |
| --- | --- |
| build.log | `03a195c769e97df2bf466869c2e18bfeeab16aa271d9abe6696f21bd4c1378b9` |
| build-exit.json | `e110682d106d378c9745059d2256919c8aab5b11cff7faaf0b765511e4a6141d` |
| cleanup.json | `10c5e2dc3201220a1f4dedc3d6bb8b7c51b8afda8083dbf92e7d58cad4497612` |
| queue-receipt.json | `acc85e28e750948d54ad14eaf6130c5e213cb34eaa62494ef2519a43ea0e188f` |

## Editor DynamicMethod compilation refusal

The single headless input attempt at `d1206b225f056e6852e4e95a613f8e6e2cd43317` exited 1 after 29.473 seconds. The first compiler error was CS0246 for `DynamicMethod` in `Assets/PublicOwnedGamepadFeedback.cs:116`. Preflight verified the pinned archive and all 1,279 retained files, with the embedded NUnit suite omitted. The player never launched and the separate feedback prerequisite remains unmet.

Postflight confirmed the exact clean checkout and zero remaining owned processes. The retained project and logs accompany the failed queue result. The lease was released.

Evidence retained at `X:\local-input-d1206b2`.

| Artifact | SHA-256 |
| --- | --- |
| build.log | `0aaa6943469be9b4e10356d1612d5b08d8fe094c14418b91dfefad0a8c133cc0` |
| build-exit.json | `30c18438034e90d8c822bb815145a1378a6203dd4095ea180ba9d556b79a6f54` |
| cleanup.json | `a88ca15798cf2b09436e4a7cb6ec93d61223f3810757e72e35aaab9534cb365f` |
| queue-receipt.json | `3aeb5f1dc13c77e4f4e99ed5e7b1037ace94cfbad4e1b5b777e1105ad0a7e5a7` |

## Input System 1.0.2 device naming

The #624 j2 player exited 1 in `StringHelpers.MakeUniqueName` during the
owned add. Its log did not record the generated name. With a peer present,
`InputManager` checks uniqueness even for unrelated names. The description
overload supplies no explicit device name, so the builder uses the matched
layout name. A long decimal tail on the random token can overflow the
Int32 parser before any comparison.

The layout now ends in `Pad`. The synthetic interface and serial retain the
original token. The managed gamepad checks exercise a twelve-digit tail,
the fixture matcher and restoration of the peer. A fresh player run is
still needed to verify callback delivery. Both earlier attempts remain failed.

## Conditional vector association

The finite player accepts `-ugevr-local-input -ugevr-local-vector` for a
separate I16 scenario. It feeds authored normalized samples through the
production local delivery binding, maps West + Move right to Confirm, and
offers that output to one owned public Input System gamepad. This is a
synthetic source downstream of native action discovery. The peer has its own
paired device and receives one positive control packet.

Replay the retained player log with `verify_vector.py LOG --sha256 HASH
--exit-code 0`. Require 12 numbered route samples and one cancellation,
five local callbacks and one peer callback, each with an exact recipient
receipt and Dynamic update stamp. Wrong direction and reversal stay
suppressed, modifier release clears Confirm without leaking movement, and
movement resumes after center. Revocation during the second Confirm
discards the queued release. The existing input-only replay is separate.
Reference compilation and synthetic replay controls are offline evidence.
