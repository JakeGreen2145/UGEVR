# Controlled Unity local-player input

This standalone fixture exercises the production `PublicOwnedGamepad` layout, synthetic device, full-state queue and cleanup against Unity Input System 1.0.2. Two recipients have independent action assets and explicit `InputUser` pairings. The local recipient records performed actions by device ID and Dynamic input phase. The peer has its own synthetic gamepad, scheme and action asset.

The fixture compiles the backend against the package's public API shape. The fixture-only contracts leave the game-specific factory unavailable. Three scripted neutral samples gate each admission. After source loss the fixture disables delivery, unpairs the recipient and removes the device and layout before Unity can process an already queued release. A fresh device and user must pass the same admission sequence. A normal South release earlier in the run serves as the positive control for the release-only action.

The disposable player uses a supported-layout list that excludes native devices. The driver queues only its two synthetic devices and never samples physical controls. It allows its synthetic peer during fixture pairing. Shipped-game competing-device refusal and the Outer Wilds assembly pin are unchanged. This scope covers the fixture's Dynamic phase and cooperative cancellation. Commercial game consumers, physical sources, automatic handoff, Fixed and manual updates, and stereo cadence need separate evidence.

## Offline checks

Use the desktop's Unity 2019.4.31f1 reference assemblies, .NET SDK and cached Input System 1.0.2 archive. `Prepare.ps1` copies the archive into a new project directory, verifies the staged SHA-256 and extracts from that copy while holding it read-only. It omits the embedded package's top-level `Tests/` and `Tests.meta` so Unity imports the original runtime and editor assembly without compiling the package's NUnit suite. Supply `-Package` to use the same archive at a different local path.

```powershell
$project = Join-Path (Get-Location) "build/local-input-$([guid]::NewGuid().ToString('N'))"
./diagnostics/UnityLocalInput/Prepare.ps1 -Project $project
./diagnostics/UnityLocalInput/Compile-Offline.ps1 -Project $project
./diagnostics/UnityLocalInput/Test-Prepare.ps1 -Scratch "$project-preparation-checks"
dotnet run --project tests/ManagedBoundary -c Release -- --gamepad
```

The compile check uses the real package source, built-in Unity UI sources, and installed Unity references. It compiles the package and fixture with separate Windows player and editor defines, including the package's editor integrations. It supplies the UIElements reference when declared in the staged project manifest. The build step below verifies Unity's actual package import and player configuration.

The first exclusive attempt at `d26b72e` stopped during editor import with CS1069 in `InputSettingsProvider.cs`. The package's settings UI requires `com.unity.modules.uielements`, which the original minimal manifest omitted. With that module pinned, the attempt at `473db55` reached the embedded package's own test assembly and stopped with CS0246 for NUnit in `Tests/TestFixture/InputTestFixture.cs`. Both editor attempts exited 1 before building a player and the validator reported zero remaining processes. Runtime evidence requires a separate exclusive attempt from fresh staging.

## Exclusive validation runbook

Prerequisites include review of the exact head, queue authorization for this fixture, and a desktop idle of games, VR sessions and competing validation. Leave physical input devices unused throughout. Prepare a new disposable project from the reviewed head. Use the installed Windows Mono build support. No SteamVR, OpenXR, commercial game, physical controller or GPU rendering is needed.

In the exclusive validation window, build the player with the Unity editor in batch mode and with graphics disabled.

```powershell
$editor = 'C:/Program Files/Unity/Hub/Editor/2019.4.31f1/Editor/Unity.exe'
$buildLog = Join-Path $project 'build.log'
$build = Start-Process -FilePath $editor -WindowStyle Hidden -PassThru -ArgumentList @(
    '-batchmode', '-nographics', '-quit', '-buildTarget', 'Win64',
    '-projectPath', "`"$project`"", '-executeMethod', 'BuildLocalInputPlayer.Build',
    '-logFile', "`"$buildLog`"")
if (-not $build.WaitForExit(180000)) { $build.Kill(); throw 'Fixture build timed out' }
if ($build.ExitCode -ne 0) { throw 'Fixture build failed' }
```

Launch only the newly built fixture. The `-ugevr-local-input` flag explicitly arms it.

```powershell
$playerLog = Join-Path $project 'local-input.log'
$player = Start-Process -FilePath "$project/Player/LocalInput.exe" -WindowStyle Hidden -PassThru -ArgumentList @(
    '-batchmode', '-nographics', '-ugevr-local-input', '-logFile', "`"$playerLog`"")
if (-not $player.WaitForExit(30000)) { $player.Kill(); throw 'Fixture player timed out' }
if ($player.ExitCode -ne 0) { throw 'Fixture player failed' }
Select-String -LiteralPath $playerLog -Pattern 'LOCAL_INPUT'
```

Retain the exact head, archive and player hashes, build and player logs, and exit codes. Require two distinct local user/device pairings, one stable peer pairing, 16 local receipts and one peer receipt. Each actuation batch must share its Dynamic phase and report the expected processed stick values, analog trigger and digital press exactly once. The ordinary release must perform once. The queued release at loss and idle frames after cleanup must perform zero actions. Require both owned cleanup receipts and the final `LOCAL_INPUT passed local=16 peer=1 dynamic=true` line. Preserve the first error and cleanup outcome for failures.
