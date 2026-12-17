param([Parameter(Mandatory)][string]$SessionDirectory)

# Run after Test-SimulatedInputResume on a fresh Outer Wilds title screen.
$ErrorActionPreference = 'Stop'
$session = (Resolve-Path -LiteralPath $SessionDirectory).ProviderPath
$images = Join-Path $session 'UnityVR-evidence'
$hands = Join-Path $PSScriptRoot 'Send-SimulatedHands.ps1'
$status = Get-Content -LiteralPath "$session/gesture-3.yaml" -Raw
foreach ($field in 'camera_shortcut_count: "4"', 'camera_offset: "1:0,50,0"',
                   'Tracking_UnitsPerMeter: "0.875"', 'render_scale: "0.75"') {
    if (($status -split '\r?\n') -notcontains $field) { throw "Expected $field" }
}
$active = Get-Content -LiteralPath "$session/session.yaml" -Raw
if ($active -notmatch '(?m)^profile_game_id: "steam:753640"\s*$' -or
    $active -notmatch '(?m)^process_id: "(\d+)"\s*$' -or
    (Get-Process -Id $Matches[1]).ProcessName -ne 'OuterWilds') {
    throw 'Expected the Outer Wilds test session.'
}
foreach ($label in 'down','confirm','modified','cancel','released','confirm2','modified2','cancel2') {
    if (Test-Path -LiteralPath "$session/$label.frame") { throw "Existing checkpoint $label" }
}

function Assert-MenuCheckpoint([string]$Label) {
    # Reuse the offline stereo and selection checks before sending another input.
    $check = @'
from pathlib import Path
import sys
sys.path.insert(0, sys.argv[1])
from diagnostics.verify_outer_menu import check_menu_frame
print(check_menu_frame(Path(sys.argv[2]), sys.argv[3], .875))
'@
    $check | python - (Split-Path $PSScriptRoot -Parent) $session $Label
    if ($LASTEXITCODE) { throw "Menu checkpoint failed at $Label" }
}

function Save-MenuCheckpoint([string]$Label) {
    Start-Sleep -Milliseconds 1000
    $prior = @(Get-ChildItem -LiteralPath $images -Filter 'capture-*.json').Name
    [IO.File]::Open("$images/capture-request", [IO.FileMode]::CreateNew).Dispose()
    $deadline = (Get-Date).AddSeconds(12)
    do {
        Start-Sleep -Milliseconds 250
        $new = @(Get-ChildItem -LiteralPath $images -Filter 'capture-*.json' |
            Where-Object { $_.Name -match '^capture-[0-9]+\.json$' -and $prior -notcontains $_.Name })
    } until ($new.Count -or (Get-Date) -gt $deadline)
    if ($new.Count -ne 1) { throw "Expected one capture for $Label" }
    $frame = Get-Content -LiteralPath $new[0].FullName -Raw | ConvertFrom-Json
    $frame.frame | Set-Content -LiteralPath "$session/$Label.frame" -Encoding ascii
    Assert-MenuCheckpoint $Label
}

& $hands -SessionDirectory $session -LeftY -1 -Milliseconds 190
Save-MenuCheckpoint down
& $hands -SessionDirectory $session -Trigger 1 -Milliseconds 280
Save-MenuCheckpoint confirm
& "$PSScriptRoot/Test-SimulatedBack.ps1" -SessionDirectory $session
Assert-MenuCheckpoint modified
Assert-MenuCheckpoint cancel
Save-MenuCheckpoint released
& $hands -SessionDirectory $session -Trigger 1 -Milliseconds 280
Save-MenuCheckpoint confirm2
& $hands -SessionDirectory $session -B -LeftTrigger 1 -Milliseconds 280
Save-MenuCheckpoint modified2
& $hands -SessionDirectory $session -LeftTrigger 1 -Milliseconds 280
Save-MenuCheckpoint cancel2
