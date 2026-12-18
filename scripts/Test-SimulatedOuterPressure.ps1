param(
    [Parameter(Mandatory)][string]$SessionDirectory,
    [ValidateSet('Before','After','BeforeWake')][Parameter(Mandatory)][string]$Restart,
    [switch]$RepeatAfter
)
# Run in roasting mode on the simulated Outer Wilds profile, once on each
# side of the controller restart. The caller owns disable, resume and stop.
$ErrorActionPreference = 'Stop'
$session = (Resolve-Path -LiteralPath $SessionDirectory).ProviderPath
$images = Join-Path $session 'UnityVR-evidence'
$root = Split-Path $PSScriptRoot -Parent
$probe = Join-Path $root 'diagnostics/VRProbe/bin/Release/net10.0/VRProbe.exe'
$active = Get-Content -LiteralPath "$session/session.yaml" -Raw
if ($active -notmatch '(?m)^profile_game_id: "steam:753640"\s*$' -or
    $active -notmatch '(?m)^process_id: "(\d+)"\s*$') { throw 'Expected Outer Wilds' }
$game = Get-Process -Id $Matches[1]
if ($game.ProcessName -ne 'OuterWilds') { throw 'Unexpected game process' }
$before = $Restart -eq 'Before'
if ($RepeatAfter -and ($Restart -ne 'After' -or !(Test-Path -LiteralPath "$session/full.frame"))) { throw 'Expected completed post-restart samples' }
if ((Test-Path -LiteralPath "$session/resumed.txt") -eq $before) { throw 'Unexpected restart stage' }
if ($Restart -eq 'BeforeWake' -and (!(Test-Path -LiteralPath "$session/tracking-returned.yaml") -or
    (Test-Path -LiteralPath "$session/resumed.frame"))) { throw 'Expected tracking restart before Wake' }
$checkpoint = if ($Restart -eq 'After') { 'resumed' } else { 'roast' }
$frame = [int](Get-Content -LiteralPath "$session/$checkpoint.frame")
$details = Get-Content -LiteralPath "$images/capture-diagnostics-$frame.json" -Raw | ConvertFrom-Json
if ($details.selectedCamera -ne 'PlayerCamera' -or !$details.applicationFocused) { throw 'Expected focused player camera' }

function Save-PressureProbe([string]$Name) {
    $raw = & $probe --controllers --expected-scene-pid $game.Id
    if ($LASTEXITCODE) { throw "Probe failed at $Name" }
    $raw | Set-Content -LiteralPath "$session/$Name.json" -Encoding utf8
    $sample = $raw | ConvertFrom-Json
    if ($sample.status -ne 'observed' -or !$sample.inputAvailable -or
        $sample.focusProcessBefore -ne $game.Id -or $sample.focusProcessAfter -ne $game.Id -or
        $sample.expectedScenePid -ne $game.Id -or $game.HasExited) {
        throw "Lost simulator focus at $Name"
    }
}

foreach ($level in 'partial','full') {
    $label = if ($before) { $level + 'Before' } elseif ($RepeatAfter) { $level + 'Repeat' } else { $level }
    $value = if ($level -eq 'partial') { 0.4 } else { 1.0 }
    foreach ($file in "$label-held.json","$label-neutral.json","$label.frame") {
        if (Test-Path -LiteralPath "$session/$file") { throw "Existing evidence $file" }
    }
    $prior = @(Get-ChildItem -LiteralPath $images -Filter 'capture-*.json').Name
    & "$PSScriptRoot/Send-SimulatedHands.ps1" -SessionDirectory $session -Trigger $value -Milliseconds 2000
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $state = [IO.File]::ReadAllText((Join-Path $env:VR_CONFIG_PATH 'hands.txt'))
    "$([DateTime]::UtcNow.ToString('o')) $label $state" | Add-Content -LiteralPath "$session/pulses.txt" -Encoding ascii
    Start-Sleep -Milliseconds 230
    Save-PressureProbe "$label-held"
    # Account for variable probe startup time inside the two-second pulse.
    $remaining = 1500 - $clock.ElapsedMilliseconds
    if ($remaining -gt 0) { Start-Sleep -Milliseconds $remaining }
    if ($clock.ElapsedMilliseconds -ge 1800) { throw 'Missed trigger capture window' }
    [IO.File]::Open("$images/capture-request", [IO.FileMode]::CreateNew).Dispose()
    do {
        Start-Sleep -Milliseconds 150
        $new = @(Get-ChildItem -LiteralPath $images -Filter 'capture-*.json' |
            Where-Object { $_.Name -match '^capture-[0-9]+\.json$' -and $prior -notcontains $_.Name })
    } until ($new.Count -gt 0 -or $clock.ElapsedMilliseconds -gt 8000)
    if ($new.Count -ne 1) { throw "Expected one capture at $label" }
    $capture = Get-Content -LiteralPath $new[0].FullName -Raw | ConvertFrom-Json
    $capture.frame | Set-Content -LiteralPath "$session/$label.frame" -Encoding ascii
    Start-Sleep -Milliseconds 950
    Save-PressureProbe "$label-neutral"
    Write-Output "$label frame $($capture.frame)"
}
