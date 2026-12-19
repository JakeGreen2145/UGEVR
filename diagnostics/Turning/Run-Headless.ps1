param(
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$ReviewedCommit,
    [string]$UnityEditorDir = 'C:/Program Files/Unity/Hub/Editor/2019.4.31f1/Editor'
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$actualCommit = git -C $root rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $actualCommit -ne $ReviewedCommit) { throw 'Reviewed checkout required.' }
$changes = git -C $root status --porcelain
if ($LASTEXITCODE -ne 0 -or $changes) { throw 'Use a clean reviewed checkout.' }
$unity = (Resolve-Path -LiteralPath (Join-Path $UnityEditorDir 'Unity.exe')).Path
$run = Join-Path ([IO.Path]::GetTempPath()) ('ugevr-turning-' + [guid]::NewGuid().ToString('N'))
$project = Join-Path $run 'Project'
$assets = Join-Path $project 'Assets'
$editor = Join-Path $assets 'Editor'
$settings = Join-Path $project 'ProjectSettings'
New-Item -ItemType Directory -Path $editor, $settings | Out-Null
Write-Output "Evidence directory $run"

$runtimeSources = @(
    'src/TrackingMath.cs', 'src/CameraOffset.cs', 'sdk/turning/LocalTurning.cs',
    'sdk/roomscale/CharacterControllerRoomscale.cs', 'sdk/roomscale/HorizontalRoomscale.cs',
    'sdk/roomscale/HeadContact.cs', 'diagnostics/Turning/TurningScenario.cs'
)
foreach ($source in $runtimeSources) {
    Copy-Item -LiteralPath (Join-Path $root $source) -Destination $assets
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'BuildTurning.cs') -Destination $editor
Set-Content -LiteralPath (Join-Path $settings 'ProjectVersion.txt') -Value 'm_EditorVersion: 2019.4.31f1' -Encoding ascii
Set-Content -LiteralPath (Join-Path $run 'source-commit.txt') -Value $actualCommit

function Invoke-OwnedStage($Stage, $Executable, $Arguments, $TimeoutMs) {
    $resultPath = Join-Path $run "$Stage-process.json"
    $process = Start-Process -FilePath $Executable -ArgumentList $Arguments -WorkingDirectory $project -WindowStyle Hidden -PassThru
    $completed = $process.WaitForExit($TimeoutMs)
    $process.Refresh()
    $exitCode = if ($process.HasExited) { $process.ExitCode } else { $null }
    [pscustomobject]@{ id = $process.Id; timedOut = !$completed; exited = $process.HasExited; exitCode = $exitCode } |
        ConvertTo-Json | Set-Content -LiteralPath $resultPath
    if (!$completed) { throw "$Stage timed out. Resolve owned process $($process.Id) through the queue." }
    if ($exitCode -ne 0) { throw "$Stage failed with exit code $exitCode. See retained logs." }
}

$buildLog = Join-Path $run 'build.log'
$buildArgs = '-batchmode -nographics -quit -projectPath "{0}" -buildTarget Win64 -executeMethod BuildTurning.Build -logFile "{1}"' -f $project, $buildLog
Invoke-OwnedStage 'build' $unity $buildArgs 120000
$player = Join-Path $project 'Player/Turning.exe'
$assembly = Join-Path $project 'Player/Turning_Data/Managed/Assembly-CSharp.dll'
Get-FileHash -LiteralPath $player, $assembly | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'player-hashes.json')
$receipt = Join-Path $run 'phases.jsonl'
$playerLog = Join-Path $run 'player.log'
$playerArgs = '-batchmode -nographics -ugevr-turning-receipt "{0}" -logFile "{1}"' -f $receipt, $playerLog
Invoke-OwnedStage 'player' $player $playerArgs 15000

$replay = python -B (Join-Path $PSScriptRoot 'verify.py') $receipt
$replayExit = $LASTEXITCODE
$replay | Set-Content -LiteralPath (Join-Path $run 'replay.txt')
if ($replayExit -ne 0) { throw "Independent replay failed with exit code $replayExit. See $run." }
Write-Output $replay
