param(
    [Parameter(Mandatory)][string]$Controller,
    [Parameter(Mandatory)][string]$SessionDirectory
)
# Run once on a fresh, isolated simulated session. The caller owns launch and stop.
$ErrorActionPreference = 'Stop'
$session = (Resolve-Path -LiteralPath $SessionDirectory).ProviderPath
$controllerPath = (Resolve-Path -LiteralPath $Controller).ProviderPath
$evidence = Join-Path $session 'UnityVR-evidence'
$probePath = Join-Path $PSScriptRoot '../diagnostics/VRProbe/bin/Release/net10.0/VRProbe.exe'

function Read-TrackingField($Lines, $Name) {
    $match = [regex]::Match(($Lines -join "`n"), '(?m)^' + [regex]::Escape($Name) + ': "([^"]*)"$')
    if (!$match.Success) { throw "Missing controller field $Name" }
    return $match.Groups[1].Value
}

function Save-TrackingFrame($Label) {
    $prior = @(Get-ChildItem -LiteralPath $evidence -Filter 'capture-*.json').Name
    $request = Join-Path $evidence 'capture-request'
    [IO.File]::Open($request, [IO.FileMode]::CreateNew).Dispose()
    $deadline = (Get-Date).AddSeconds(15)
    do {
        Start-Sleep -Milliseconds 250
        $files = @(Get-ChildItem -LiteralPath $evidence -Filter 'capture-*.json' |
            Where-Object { $_.Name -match '^capture-[0-9]+\.json$' -and $prior -notcontains $_.Name })
    } until ($files.Count -gt 0 -or (Get-Date) -gt $deadline)
    if ($files.Count -ne 1) { throw "Expected one new capture for $Label" }
    $frame = (Get-Content -LiteralPath $files[0].FullName -Raw | ConvertFrom-Json).frame
    $frame | Set-Content -LiteralPath "$session/$Label.frame" -Encoding ascii
    Write-Output "$Label frame $frame"
}

function Invoke-TrackingEdit($Label, $Options) {
    $result = & $controllerPath configure --session-dir $session --enabled true @Options --timeout-seconds 10
    $result | Set-Content -LiteralPath "$session/$Label.yaml" -Encoding utf8
    if ($LASTEXITCODE -or (Read-TrackingField $result operation_result) -ne 'acknowledged') {
        throw "Unacknowledged edit $Label"
    }
    Save-TrackingFrame $Label
}

$receipt = Get-Content -LiteralPath "$session/receipt.yaml"
$status = & $controllerPath status --session-dir $session
$probe = & $probePath | ConvertFrom-Json
if (!$probe.valid -or $probe.serial -ne 'unityvr-diagnostic-simulated-hmd-001' -or
    $probe.focusProcess -ne [int](Read-TrackingField $status process_id) -or
    $probe.lastRenderer -ne $probe.focusProcess -or
    (Read-TrackingField $status run_id) -ne (Read-TrackingField $receipt run_id) -or
    (Read-TrackingField $status injector_status) -ne 'fresh' -or
    (Read-TrackingField $status rendering_active) -ne 'true' -or
    (Read-TrackingField $status acknowledged_revision) -ne '0' -or
    (Read-TrackingField $status Tracking_RetainGamePitchAndRoll) -ne 'true' -or
    (Read-TrackingField $status camera_offset) -ne '2:40,0,-80' -or
    (Read-TrackingField $status requested_Tracking_CameraPreset1) -ne '0,50,0' -or
    (Test-Path -LiteralPath "$session/command.txt") -or (Test-Path -LiteralPath "$session/baseline.frame")) {
    throw 'Expected a fresh, focused simulator session with the live tracking test profile.'
}
$initial = Read-TrackingField $status Tracking_UnitsPerMeter
Save-TrackingFrame baseline
Invoke-TrackingEdit combined @('--units-per-meter','1.5','--retain-game-tilt','false','--camera-preset','1','--recenter','yaw')
Invoke-TrackingEdit scale @('--units-per-meter','0.625')
Invoke-TrackingEdit tilt @('--retain-game-tilt','true')
$before = (Get-FileHash -LiteralPath "$session/command.txt").Hash
& $controllerPath configure --session-dir $session --enabled true --units-per-meter NaN --retain-game-tilt false 2>$null
if ($LASTEXITCODE -ne 2 -or (Get-FileHash -LiteralPath "$session/command.txt").Hash -ne $before) {
    throw 'Invalid tracking edit was not rejected cleanly.'
}
$off = & $controllerPath disable --session-dir $session --timeout-seconds 10
if ($LASTEXITCODE) { throw 'Disable failed.' }
$off | Set-Content -LiteralPath "$session/disabled.txt" -Encoding utf8
Invoke-TrackingEdit resumed @('--recenter','yaw')
Copy-Item -LiteralPath "$session/resumed.yaml" -Destination "$session/enabled.txt"
$deadline = (Get-Date).AddSeconds(15)
do {
    Start-Sleep -Milliseconds 550
    $current = & $controllerPath status --session-dir $session
    $ready = (Read-TrackingField $current injector_status) -eq 'fresh' -and
        (Read-TrackingField $current rendering_active) -eq 'true' -and
        [long](Read-TrackingField $current submitted_pairs) -gt [long](Read-TrackingField $off submitted_pairs)
} until ($ready -or (Get-Date) -gt $deadline)
if (!$ready) { throw 'No confirmed pair advancement after resume.' }
$current | Set-Content -LiteralPath "$session/resumed.txt" -Encoding utf8
Invoke-TrackingEdit restore @('--units-per-meter',$initial,'--camera-preset','2')
