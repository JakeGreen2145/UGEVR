param(
    [Parameter(Mandatory)][string]$SessionDirectory,
    [Parameter(Mandatory)][ValidateSet('pause','unpause','menuDown','menuUp','confirmResume')][string]$Checkpoint
)
# One pulse per call. Inspect both eyes and confirm Resume is selected before confirmResume.
$ErrorActionPreference='Stop'
$session=(Resolve-Path -LiteralPath $SessionDirectory).ProviderPath
$record=Get-Content -LiteralPath "$session/session.yaml" -Raw
if ($record -notmatch '(?m)^requested_game_preset: "(firewatch-observed-(?:pause|menu)-v1)"\s*$') {
    throw 'Expected the Firewatch pause or menu preset.'
}
$preset=$Matches[1]
if ($Checkpoint -notin 'pause','unpause' -and $preset -ne 'firewatch-observed-menu-v1') {
    throw 'Navigation requires the Firewatch menu preset.'
}
if ($record -notmatch '(?m)^process_id: "([0-9]+)"\s*$') { throw 'Missing process ID.' }
$game=Get-Process -Id $Matches[1]
# The game replaces this file while rendering. Only retry the read, never a pulse.
for ($attempt=0; ; $attempt++) {
    try {
        $status=[IO.File]::ReadAllText("$session/injector-status.yaml")
        break
    } catch [System.IO.IOException] {
        if ($attempt -ge 5 -or ($_.Exception.GetBaseException().HResult -band 0xffff) -notin 2,32,33) { throw }
        Start-Sleep -Milliseconds 40
    }
}
if ($game.ProcessName -ne 'Firewatch' -or $status -notmatch "(?m)^process_id: $($game.Id)\s*$" -or
    $status -notmatch "(?m)^gameplay_input_state: 'active'\s*$" -or
    $status -notmatch "(?m)^game_preset: '$preset'\s*$") { throw 'Input is not ready.' }
foreach ($file in "$Checkpoint-window.jsonl","$Checkpoint-origin.txt","$Checkpoint-held.json","$Checkpoint-neutral.json","$Checkpoint.frame","$Checkpoint-input.txt") {
    if (Test-Path -LiteralPath "$session/$file") { throw "Existing evidence $file" }
}
$probe=Join-Path (Split-Path $PSScriptRoot -Parent) 'diagnostics/VRProbe/bin/Release/net10.0/VRProbe.exe'
$pulse=switch ($Checkpoint) {
    # Sample more frequently without extending the tap into menu repeat.
    'menuDown' { @{LeftY=-0.95;Milliseconds=160} }
    'menuUp' { @{LeftY=0.95;Milliseconds=160} }
    'confirmResume' { @{A=$true;Milliseconds=400} }
    default { @{LeftA=$true;Milliseconds=1500} }
}
if ($Checkpoint -in 'menuDown','menuUp','confirmResume') {
    $window="$session/$Checkpoint-window.jsonl"
    $ticks=$game.StartTime.ToUniversalTime().Ticks
    $receiver=Start-Process -FilePath $probe -WindowStyle Hidden -PassThru -RedirectStandardOutput $window -ArgumentList @(
        '--controller-window','--short-pulse','--expected-scene-pid',$game.Id,'--expected-process-start-utc-ticks',$ticks)
    try {
        $null=$receiver.Handle
        $deadline=[datetime]::UtcNow.AddSeconds(4)
        do {
            Start-Sleep -Milliseconds 100
            $ready=Select-String -LiteralPath $window -Pattern '"type":"sample"' -Quiet
        } until ($ready -or $receiver.HasExited -or [datetime]::UtcNow -gt $deadline)
        if (!$ready -or $receiver.HasExited) { throw 'No live receiver.' }
        & "$PSScriptRoot/Send-SimulatedHands.ps1" -SessionDirectory $session @pulse
        $command=[IO.File]::ReadAllText((Join-Path $env:VR_CONFIG_PATH 'hands.txt'))
        # The simulator starts the deadline at the command tick, before file I/O.
        $age=[long][UgevrDiagnosticClock]::GetTickCount64() - [long]($command.Split(' ')[0])
        [datetime]::UtcNow.AddMilliseconds(-$age).ToString('o') | Set-Content "$session/$Checkpoint-origin.txt" -Encoding ascii
        $command | Set-Content "$session/$Checkpoint-input.txt" -Encoding ascii
    } finally {
        $receiver.WaitForExit()
    }
    if ($receiver.ExitCode -or $game.HasExited) { throw 'Receiver or game exited unexpectedly.' }
    & python "$PSScriptRoot/../diagnostics/verify_firewatch_pulse.py" $session $Checkpoint $game.Id $ticks
    if ($LASTEXITCODE) { throw 'Menu pulse was not verified. Inspect both eyes before further input.' }
    return
}
& "$PSScriptRoot/Send-SimulatedHands.ps1" -SessionDirectory $session @pulse
[IO.File]::ReadAllText((Join-Path $env:VR_CONFIG_PATH 'hands.txt')) | Set-Content -LiteralPath "$session/$Checkpoint-input.txt" -Encoding ascii
foreach ($phase in 'held','neutral') {
    if ($phase -eq 'neutral') { Start-Sleep -Milliseconds 1600 }
    else { Start-Sleep -Milliseconds 45 }
    $raw=& $probe --controllers --expected-scene-pid $game.Id
    if ($LASTEXITCODE -or $game.HasExited) { throw "Probe failed while $phase" }
    $raw | Set-Content -LiteralPath "$session/$Checkpoint-$phase.json" -Encoding utf8
}
