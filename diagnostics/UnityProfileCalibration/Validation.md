# Controlled profile calibration

This game-free fixture stages an empty Windows x64 Unity Mono player. It uses the public controller and the production `InjectorSession`, `PoseCommands`, `CameraLifetime`, `TrackingMath` and `EyeTargetSize` code. The fixture supplies synthetic head samples and cameras it owns. It composes and records eye poses without rendering, connecting to SteamVR, loading the injector, or using a game installation or save. Heartbeat readiness and pair counts describe synthetic fixture work.

## Offline verification

```powershell
dotnet build frontend/UGEVR.Frontend -c Release
dotnet build tests/ManagedBoundary -c Release
dotnet build tests/CalibrationPlayer -c Release
python -B tests/test_session_calibration.py
```

The third command compiles the same runtime source and build entry point against Unity 2019.4.31f1 editor assemblies without running Unity. Set `-p:UnityEditorDir=PATH` for a different installation location of that release. The final command attaches the controller to the managed camera test surface. It uses the same scenario and assertions as the controlled player route. The exportable view receipt starts with the first pair composed before the first heartbeat. Scalar position and rotation checks use known offsets and trigonometry independent of the production quaternion implementation.

## Headless player procedure

The implementation worker runs the applicable self-contained repository checks above. Apply the [resource-based validation policy](../../docs/agents/pr-validation.md#resource-classification-and-exclusive-queue) before any headless run. The fixture uses Null graphics, synthetic inputs and a disposable project. Those facts alone establish no GPU or shared-resource requirement. If the editor installation, license or another resource is shared or its isolation is uncertain, stop for trusted classification. Only confirmed exclusive scope uses the queue.

This procedure grants no launch authorization. The recorded attempt below has no retry. Any later authorized run requires the reviewed exact source commit, a fresh run directory, the repository's reviewed .NET and Python toolchains with PyYAML, and a trusted Unity 2019.4.31f1 editor. Retain the reviewed 120-second editor and 60-second runner caps unless separately authorized. An editor timeout ends the attempt before the player starts, even if that editor later exits successfully. Firewatch, SteamVR, saves and existing holds remain separate.

From the reviewed repository root:

```powershell
$unity = 'C:/Program Files/Unity/Hub/Editor/2019.4.31f1/Editor/Unity.exe'
$run = Join-Path $env:TEMP ('ugevr-profile-calibration-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $run | Out-Null
$project = Join-Path $run 'Project'
python -B diagnostics/UnityProfileCalibration/stage.py $project
if ($LASTEXITCODE -ne 0) { throw 'Fixture staging failed' }
$buildLog = Join-Path $run 'build.log'
$build = Start-Process -FilePath $unity -ArgumentList "-batchmode -nographics -quit -projectPath `"$project`" -buildTarget Win64 -executeMethod BuildCalibrationPlayer.Build -logFile `"$buildLog`"" -WindowStyle Hidden -PassThru
if (!$build.WaitForExit(120000)) { throw "Record editor timeout and recover only owned PID $($build.Id)" }
if ($build.ExitCode -ne 0) { throw "Editor build failed. See $buildLog" }
$player = Join-Path $project 'Player/ProfileCalibration.exe'
Get-FileHash $player,(Join-Path $project 'Player/ProfileCalibration_Data/Managed/Assembly-CSharp.dll') |
    Format-List | Out-File (Join-Path $run 'player-hashes.txt')
$evidence = Join-Path $run 'Evidence'
$python = (Get-Command python -CommandType Application).Source
$runner = Start-Process -FilePath $python -ArgumentList "-B tests/test_session_calibration.py --unity-player `"$player`" --evidence `"$evidence`"" -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $run 'runner.stdout.txt') -RedirectStandardError (Join-Path $run 'runner.stderr.txt')
if (!$runner.WaitForExit(60000)) { throw "Record runner timeout and recover only the owned processes. Runner PID $($runner.Id). Retain $run" }
$runnerExit = $runner.ExitCode
@{ pid = $runner.Id; exit_code = $runnerExit } | ConvertTo-Json | Set-Content (Join-Path $run 'runner-exit.json')
if ($runnerExit -ne 0) { throw "Calibration validation failed. Retain $run" }
```

The runner uses `launch --prepared true` and passes `-batchmode -nographics` to the owned fixture. The player requires Unity's Null graphics device and creates its camera from `Update` after the fixture scene reports loaded. It publishes the first view and readiness only once the production camera predicate accepts that camera. The driver saves all three preset vectors and conflicting global/personal tracking scales through the public profile CLI, then confirms the initial effective settings and expected first-pair coordinates. It selects every preset through public configure, checks the distinct eye positions, and separately requests height, horizontal origin, yaw and horizon. It destroys and clears only its own cameras, requires zero selection while absent, and checks both translated and unchanged replacement anchors against the previous view. All calibration values and the last calibration revision survive these transitions.

A mismatched run ID must leave the existing command file byte-identical. Live preview must show the saved restart-only render scale and the still-applied render scale separately. Reviewed apply must leave both the render and tracking scales active at their previous values when the restart-only change is pending. Disable must publish zero camera selection without erasing calibration. A synthetic mismatched acknowledgment must be rejected by the controller.

Retain the staged source commit, build log, player hashes and log, separate runner streams and exit receipt, controller transcripts and exit statuses, session YAML and timeline, `fixture-completion.yaml` and `calibration-views.tsv`. If calibration has to wait for camera admission, retain `first-camera-wait.txt`. The fixture writes the completion record from `OnDestroy` after releasing its owned camera and callbacks on the requested quit path. The runner waits for terminal cleanup and compares the completion and terminal receipt to the launch run ID, PID and process start time. It requires the supervisor's recorded player exit code to be zero. A successful stop command alone is insufficient. The runner retains the first verification failure when cleanup also fails. Offline checks exercise an unavailable camera before the first pair, a nonzero exit after completion and a zero exit without completion.

The measured positions are synthetic pose compositions. The fixture leaves actual rendering, engine-injector startup, device pose delivery and Firewatch continuity to their own validation requests.

### Recorded refusal at `356741d`

Attempt 1 built the editor project successfully in 81.118 seconds. The Null-device player threw `Fixture camera selection failed` in `Awake` and exited 2, with launch exit 3, stop exit 0 and no completion record. The PowerShell wrapper surfaced Python stderr before recording its exit, so the runner exit is unknown. Cleanup left no owned processes. The retained evidence is at `X:\mono-profile-calibration-356741d`. The offline change above addresses startup ordering and preserves separate runner output and exit evidence. There has been no controlled retry.
