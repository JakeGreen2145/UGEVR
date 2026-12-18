param(
    [Parameter(Mandatory)][string]$Controller,
    [Parameter(Mandatory)][string]$SessionDirectory
)
# Use a fresh disposable simulator session. The caller owns disable, resume and stop.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$pose = Join-Path $root 'diagnostics/test-hmd-driver/pose.txt'
$session = (Resolve-Path -LiteralPath $SessionDirectory).ProviderPath
$images = Join-Path $session 'UnityVR-evidence'
$original = [IO.File]::ReadAllBytes($pose)
if ([Text.Encoding]::ASCII.GetString($original).Trim() -ne '0 1.7 0 0 0 0' -or
    (Test-Path -LiteralPath "$session/baseline.frame") -or (Test-Path -LiteralPath "$session/command.txt")) {
    throw 'Expected the neutral simulator pose and a fresh session.'
}

function Set-TestHeadPose([byte[]]$Bytes) {
    $deadline = (Get-Date).AddSeconds(4)
    while ($true) {
        try { [IO.File]::WriteAllBytes($pose, $Bytes); return }
        catch [IO.IOException] {
            if ((Get-Date) -ge $deadline) { throw }
            Start-Sleep -Milliseconds 50
        }
    }
}

function Save-RecenterSample($Label, $ExpectedCount) {
    Start-Sleep -Milliseconds 450
    $prior = @(Get-ChildItem -LiteralPath $images -Filter 'capture-*.json').Name
    [IO.File]::Open("$images/capture-request", [IO.FileMode]::CreateNew).Dispose()
    $deadline = (Get-Date).AddSeconds(12)
    do {
        Start-Sleep -Milliseconds 250
        $new = @(Get-ChildItem -LiteralPath $images -Filter 'capture-*.json' |
            Where-Object { $_.Name -match '^capture-[0-9]+\.json$' -and $prior -notcontains $_.Name })
    } until ($new.Count -gt 0 -or (Get-Date) -gt $deadline)
    if ($new.Count -ne 1) { throw "Expected one new capture for $Label" }
    $frame = (Get-Content -LiteralPath $new[0].FullName -Raw | ConvertFrom-Json).frame
    $frame | Set-Content -LiteralPath "$session/$Label.frame" -Encoding ascii
    $status = & $Controller status --session-dir $session
    $status | Set-Content -LiteralPath "$session/$Label.yaml" -Encoding utf8
    if ($LASTEXITCODE -or !($status -match '^injector_status: "fresh"$') -or
        !($status -match '^acknowledged_revision: "0"$') -or
        !($status -match ('^camera_shortcut_count: "' + $ExpectedCount + '"$'))) {
        throw "Unexpected recenter state at $Label"
    }
    Write-Output "$Label frame $frame"
}

function Send-RecenterHold([int]$Duration) {
    & "$PSScriptRoot/Send-SimulatedHands.ps1" -SessionDirectory $session -A -B -Milliseconds $Duration
    Start-Sleep -Milliseconds ($Duration + 400)
}

# The neutral pulse validates game identity, focus, HMD and both simulated hands.
& "$PSScriptRoot/Send-SimulatedHands.ps1" -SessionDirectory $session -Milliseconds 100
Save-RecenterSample baseline 0
try {
    Set-TestHeadPose ([Text.Encoding]::ASCII.GetBytes('0.2 1.88 -0.12 30 0 0'))
    Start-Sleep -Milliseconds 450
    Send-RecenterHold 360
    Save-RecenterSample short 0
    Send-RecenterHold 1650
    Save-RecenterSample held 1
}
finally { Set-TestHeadPose $original }
Save-RecenterSample returned 1
Send-RecenterHold 1400
Save-RecenterSample reset 2
