# World fade and dedicated controls in paired eye targets

This fixture uses Unity 2019.4.31f1 Built-in Mono and the existing `HeadContact`, `HeadContactWorldFade`, `RecenterPanel`, `RecenterPanelStereo`, `RecenterPanelTexture`, and `PoseCommands`. It compiles the original sources into one managed assembly. A local managed callback table supplies synthetic asymmetric eye calibration to the production optics constructor. The fixture does not call a VR runtime and stages no XR native libraries, injector bootstrap, external game, or physical input.

The camera draws two known unlit world blocks into each 384 × 256 eye target. A collider in front of the head supplies clear, half-fade and full-contact samples while both controllers stay still. Each eye stores the raw world, the same world after the production fade shader, and the final image after the production panel renders on its own depth. The dedicated synthetic pointer supplies neutral, press and release to the real panel. The only accepted release applies a real `PoseCommands` recenter at full opacity. Duplicate and older pointer frames and loss of the local lease cancel held presses. Rejected or late releases never queue another command. The world returns after physical separation in the fixture or disabling its lease.

The independent replay checks both world colors, per-channel fade across every pixel, analytic per-eye panel bounds and disparity, button colors, and exact absence of additional pixels on hidden frames. It checks the applied origin and unchanged body positions, graphics-state restoration, and destruction of owned fixture resources. This proves the composed image and a synthetic pointer through the standalone controls component. The production injector session, physical controls, and compositor delivery have separate gates.

## Offline

From a source checkout, run the following commands. The reference build compiles the Unity runtime and editor sources into separate assemblies against the installed 2019.4.31f1 references. It does not start Unity. To override the installation path, pass `-p:UnityEditorDir=<Editor directory>` to the reference build.

```powershell
dotnet build tests/HeadContactGraphics/Editor -c Release
python -B diagnostics/UnityHeadContactGraphics/test_verify.py
dotnet run --project tests/RecenterPanelStereo -c Release
```

## Single graphical validation attempt

Only the exclusive validator may run this at the reviewed exact commit, with explicit authorization for both the disposable D3D11 editor build and standalone player on the approved adapter. The headless approval used for the earlier opacity-only test does not cover either graphics process. Budget 150 seconds. Use batchmode with D3D11 enabled for both processes. Unity's Null-device editor can strip required built-in shader passes. Keep SteamVR, OpenXR, headset and input stacks stopped. Preserve the existing graphical and SteamVR holds for all other work.

```powershell
$ErrorActionPreference = 'Stop'
if (git status --porcelain) { throw 'Expected a clean reviewed checkout.' }
$unity = 'C:/Program Files/Unity/Hub/Editor/2019.4.31f1/Editor/Unity.exe'
$run = Join-Path $env:TEMP ('ugevr-head-contact-graphics-' + [guid]::NewGuid().ToString('N'))
& diagnostics/UnityHeadContactGraphics/Stage.ps1 -Destination $run
$project = Join-Path $run 'Project'
$buildLog = Join-Path $run 'build.log'
$build = Start-Process -FilePath $unity -ArgumentList "-batchmode -force-d3d11 -quit -projectPath `"$project`" -buildTarget Win64 -executeMethod BuildHeadContactGraphics.Build -logFile `"$buildLog`"" -WindowStyle Hidden -PassThru
if (!$build.WaitForExit(110000)) { throw "Build timed out. Record refusal and recover owned PID $($build.Id)." }
if ($build.ExitCode -ne 0) { throw "Build failed. See $buildLog." }
$player = Join-Path $project 'Player/HeadContactGraphics.exe'
$assembly = Join-Path $project 'Player/HeadContactGraphics_Data/Managed/Assembly-CSharp.dll'
Get-FileHash -LiteralPath $player,$assembly | Format-List | Out-File (Join-Path $run 'player-hashes.txt')
$captures = Join-Path $run 'captures'
New-Item -ItemType Directory -Path $captures | Out-Null
$playerLog = Join-Path $run 'player.log'
$process = Start-Process -FilePath $player -ArgumentList "-batchmode -force-d3d11 -screen-fullscreen 0 -screen-width 640 -screen-height 480 -ugevr-head-contact-graphics `"$captures`" -logFile `"$playerLog`"" -WindowStyle Hidden -PassThru
if (!$process.WaitForExit(20000)) { throw "Player timed out. Record refusal and recover owned PID $($process.Id)." }
if ($process.ExitCode -ne 0) { throw "Player failed. See $playerLog." }
python -B diagnostics/UnityHeadContactGraphics/verify.py $captures
if ($LASTEXITCODE -ne 0) { throw "Paired pixel replay failed. Evidence is in $run." }
Write-Output $run
```

The editor requires D3D11. Both processes require supported shaders and at least one pass for `Unlit/Texture`, `Unlit/Color`, `Hidden/UGEVR/HeadContactWorldFade` and `Hidden/BlitCopy`. The player also refuses a non-Gamma project, active XR settings or loaded XR modules. Record the actual graphics adapters, exact source manifest and binary hashes, build and player exit codes and timings, logs, all 16 paired observations and 96 raw RGB24 captures, replay outcome, and owned-process cleanup. Raw captures are tightly packed bottom-up images with no headers. On refusal preserve the first failure and release the lease after cleanup.
