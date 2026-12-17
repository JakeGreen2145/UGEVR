param([Parameter(Mandatory)][string]$SessionDirectory)

# Start at Outer Wilds Options with the Gameplay tab open and shortcuts enabled.
# Compare a continuous receiver to two new OpenVR clients during the same pulses.
$ErrorActionPreference = 'Stop'
$session = (Resolve-Path -LiteralPath $SessionDirectory).ProviderPath
$probe = Join-Path $PSScriptRoot '../diagnostics/VRProbe/bin/Release/net10.0/VRProbe.exe'
$hands = Join-Path $PSScriptRoot 'Send-SimulatedHands.ps1'
$window = Join-Path $session 'back-window.jsonl'
if (Test-Path -LiteralPath $window) { throw 'Use a fresh session for the receiver comparison.' }
$receipt = Get-Content -LiteralPath "$session/receipt.yaml" -Raw
if ($receipt -notmatch '(?m)^process_id: "([0-9]+)"\s*$') { throw 'Missing game PID' }
$gameId = $Matches[1]
if ($receipt -notmatch '(?m)^process_start_utc_ticks: "([0-9]+)"\s*$') { throw 'Missing game start time' }
$ticks = $Matches[1]
$game = Get-Process -Id $gameId
if ($game.ProcessName -ne 'OuterWilds' -or $game.StartTime.ToUniversalTime().Ticks -ne [long]$ticks) {
    throw 'Expected the owned Outer Wilds process.'
}
& $hands -SessionDirectory $session -Milliseconds 100
$receiver = Start-Process -FilePath $probe -WindowStyle Hidden -PassThru -RedirectStandardOutput $window -ArgumentList @(
    '--controller-window','--expected-scene-pid',$gameId,'--expected-process-start-utc-ticks',$ticks)
try {
    # Keep the process handle available for ExitCode on Windows PowerShell.
    $null = $receiver.Handle
    $deadline = (Get-Date).AddSeconds(4)
    do {
        Start-Sleep -Milliseconds 100
        $ready = Select-String -LiteralPath $window -Pattern '"type":"sample"' -Quiet
    } until ($ready -or $receiver.HasExited -or (Get-Date) -gt $deadline)
    if (!$ready) { throw 'No initial receiver samples.' }
    Start-Sleep -Milliseconds 650
    foreach ($label in 'modified','cancel') {
        & $hands -SessionDirectory $session -LeftTrigger 1 -B:($label -eq 'modified') -Milliseconds 1650
        $stamp = [DateTime]::UtcNow.ToString('o')
        $command = [IO.File]::ReadAllText("$env:VR_CONFIG_PATH/hands.txt")
        @{timestamp=$stamp; command=$command} | ConvertTo-Json | Set-Content "$session/$label-pulse.json" -Encoding utf8
        Start-Sleep -Milliseconds 400
        & $probe --controllers --expected-scene-pid $gameId | Set-Content "$session/$label-snapshot.json" -Encoding utf8
        if ($LASTEXITCODE) { throw "Snapshot failed for $label" }
        Start-Sleep -Milliseconds 1550
        $images = Join-Path $session 'UnityVR-evidence'
        $prior = @(Get-ChildItem -LiteralPath $images -Filter 'capture-*.json').Name
        [IO.File]::Open("$images/capture-request", [IO.FileMode]::CreateNew).Dispose()
        $deadline = (Get-Date).AddSeconds(3)
        do {
            Start-Sleep -Milliseconds 150
            $new = @(Get-ChildItem -LiteralPath $images -Filter 'capture-*.json' |
                Where-Object { $_.Name -match '^capture-[0-9]+\.json$' -and $prior -notcontains $_.Name })
        } until ($new.Count -or (Get-Date) -gt $deadline)
        if ($new.Count -ne 1) { throw "Expected one capture for $label" }
        $frame = Get-Content -LiteralPath $new[0].FullName -Raw | ConvertFrom-Json
        $frame.frame | Set-Content "$session/$label.frame" -Encoding ascii
        Write-Output "$label frame $($frame.frame)"
    }
} finally {
    $receiver.WaitForExit()
}
$end = Get-Content -LiteralPath $window -Tail 1 | ConvertFrom-Json
if ($end.type -ne 'end' -or !$end.shutdownConfirmed -or $end.samples -lt 1) {
    throw 'Receiver did not confirm completion.'
}
if ($null -ne $receiver.ExitCode -and $receiver.ExitCode -ne 0) {
    throw "Receiver exited with code $($receiver.ExitCode)"
}
Write-Output "Receiver confirmed shutdown after $($end.samples) samples"
