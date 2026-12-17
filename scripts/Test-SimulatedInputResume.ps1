param(
    [Parameter(Mandatory)][string]$Controller,
    [Parameter(Mandatory)][string]$SessionDirectory,
    [switch]$LockCaptureRequest,
    [switch]$WithoutCaptures,
    [switch]$RequireGameplayInputState
)
# Exercises a fresh profiled session with ResumeGameplayInput and CameraShortcuts.
# The caller owns launch and stop. Leave the simulated pose at its neutral value.
$ErrorActionPreference = 'Stop'
if ($WithoutCaptures -and $LockCaptureRequest) { throw 'Capture locking requires image capture.' }
$session = (Resolve-Path -LiteralPath $SessionDirectory).ProviderPath
$images = Join-Path $session 'UnityVR-evidence'
$hands = Join-Path $PSScriptRoot 'Send-SimulatedHands.ps1'
function Read-SessionField($Lines, $Name) {
    $match = [regex]::Match(($Lines -join "`n"), '(?m)^' + [regex]::Escape($Name) + ': "([^"]*)"$')
    if (!$match.Success) { throw "Missing controller field $Name" }
    return $match.Groups[1].Value
}
function Assert-GameplayInput($Lines, [string[]]$Expected, $Checkpoint) {
    if (!$RequireGameplayInputState) { return }
    $state = Read-SessionField $Lines gameplay_input_state
    if ((Read-SessionField $Lines injector_status) -ne 'fresh' -or $state -notin $Expected) {
        throw "Unexpected gameplay input state '$state' at $Checkpoint"
    }
}
function Save-InputSample([int]$Cycle, [int]$Slot, $Options) {
    # A consumed gesture proves this admission sampled both validated hands.
    & $hands -SessionDirectory $session -B -Milliseconds 650 @Options
    Start-Sleep -Milliseconds 1100
    $status = & $Controller status --session-dir $session
    $status | Set-Content -LiteralPath "$session/gesture-$Cycle.yaml" -Encoding utf8
    if ($LASTEXITCODE -or (Read-SessionField $status injector_status) -ne 'fresh' -or
        (Read-SessionField $status camera_shortcut_count) -ne [string]($Cycle+1) -or
        (Read-SessionField $status acknowledged_revision) -ne [string](2*$Cycle) -or
        (Read-SessionField $status camera_offset) -ne ("${Slot}:" + (Read-SessionField $status "requested_Tracking_CameraPreset$Slot"))) {
        throw "Unexpected shortcut or revision on cycle $Cycle"
    }
    Assert-GameplayInput $status active "gesture $Cycle"
    if ($WithoutCaptures) {
        Write-Output "Cycle $Cycle selected slot $Slot (status only)"
        return
    }
    $prior = @(Get-ChildItem -LiteralPath $images -Filter 'capture-*.json').Name
    $marker = [IO.File]::Open("$images/capture-request", [IO.FileMode]::CreateNew)
    try {
        if ($LockCaptureRequest) {
            Start-Sleep -Milliseconds 1200
            $held = & $Controller status --session-dir $session
            $held | Set-Content -LiteralPath "$session/locked-$Cycle.yaml" -Encoding utf8
            if ($LASTEXITCODE -or (Read-SessionField $held injector_status) -ne 'fresh' -or
                (Read-SessionField $held rendering_active) -ne 'true' -or
                (Read-SessionField $held injector_error) -ne '' -or
                [long](Read-SessionField $held submitted_pairs) -le [long](Read-SessionField $status submitted_pairs)) {
                throw "Stereo submission stalled during marker contention on cycle $Cycle"
            }
            Assert-GameplayInput $held active "capture lock $Cycle"
        }
    } finally {
        $marker.Dispose()
    }
    $deadline = (Get-Date).AddSeconds(12)
    do {
        Start-Sleep -Milliseconds 250
        $new = @(Get-ChildItem -LiteralPath $images -Filter 'capture-*.json' |
            Where-Object { $_.Name -match '^capture-[0-9]+\.json$' -and $prior -notcontains $_.Name })
    } until ($new.Count -gt 0 -or (Get-Date) -gt $deadline)
    if ($new.Count -ne 1) { throw "Expected one capture for cycle $Cycle" }
    $frame = Get-Content -LiteralPath $new[0].FullName -Raw | ConvertFrom-Json
    if ($frame.cameraSlot -ne [string]$Slot -or !$frame.gameCameraRestored) { throw "Wrong camera on cycle $Cycle" }
    $frame.frame | Set-Content -LiteralPath "$session/gesture-$Cycle.frame" -Encoding ascii
    Write-Output "Cycle $Cycle selected slot $Slot at frame $($frame.frame)"
}

if ((Test-Path -LiteralPath "$session/command.txt") -or (Test-Path -LiteralPath "$session/gesture-0.yaml")) {
    throw 'Expected a fresh session.'
}
& $hands -SessionDirectory $session -Milliseconds 100
Start-Sleep -Seconds 5
Save-InputSample 0 1 @{RightY=1}
for ($cycle=1; $cycle -le 3; $cycle++) {
    $off = & $Controller disable --session-dir $session --timeout-seconds 10
    $off | Set-Content -LiteralPath "$session/disabled-$cycle.txt" -Encoding utf8
    if ($LASTEXITCODE -or (Read-SessionField $off operation_result) -ne 'acknowledged' -or
        (Read-SessionField $off rendering_active) -ne 'false') { throw "Disable failed on cycle $cycle" }
    Assert-GameplayInput $off @('releasing','disabled') "disable $cycle"
    $on = & $Controller configure --session-dir $session --enabled true --timeout-seconds 10
    $on | Set-Content -LiteralPath "$session/enabled-$cycle.txt" -Encoding utf8
    if ($LASTEXITCODE -or (Read-SessionField $on operation_result) -ne 'acknowledged') { throw "Enable failed on cycle $cycle" }
    Assert-GameplayInput $on @('releasing','waiting','active') "enable $cycle"
    Start-Sleep -Seconds 5
    $active = & $Controller status --session-dir $session
    $active | Set-Content -LiteralPath "$session/resumed-$cycle.txt" -Encoding utf8
    if ($LASTEXITCODE -or (Read-SessionField $active rendering_active) -ne 'true' -or
        [long](Read-SessionField $active submitted_pairs) -le [long](Read-SessionField $off submitted_pairs)) {
        throw "No confirmed stereo recovery on cycle $cycle"
    }
    Assert-GameplayInput $active active "resume $cycle"
    if ($cycle -eq 1) {
        foreach ($name in "disabled","enabled","resumed") {
            Copy-Item -LiteralPath "$session/$name-1.txt" -Destination "$session/$name.txt"
        }
    }
    if ($cycle -eq 1) { Save-InputSample $cycle 3 @{RightY=-1} }
    if ($cycle -eq 2) { Save-InputSample $cycle 2 @{RightX=1} }
    if ($cycle -eq 3) { Save-InputSample $cycle 1 @{RightY=1} }
}
