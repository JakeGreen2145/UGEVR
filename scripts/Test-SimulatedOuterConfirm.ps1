param(
    [Parameter(Mandatory)][string]$SessionDirectory,
    [ValidateSet('pause','resume','pauseAfterRestart')][string]$PauseCheckpoint
)
# By default, run at the title with New Expedition selected. With -PauseCheckpoint,
# send Start during gameplay or while paused. The caller owns
# the scene transition and must verify the resulting player camera separately.
$ErrorActionPreference = 'Stop'
$session = (Resolve-Path -LiteralPath $SessionDirectory).ProviderPath
$record = Get-Content -LiteralPath "$session/session.yaml" -Raw
if ($record -notmatch '(?m)^requested_game_preset: "outer-wilds-right-confirm-v1"\s*$' -or
    $record -notmatch '(?m)^process_id: "([0-9]+)"\s*$') { throw 'Expected the right-hand Confirm preset.' }
$game = Get-Process -Id $Matches[1]
$status = Get-Content -LiteralPath "$session/injector-status.yaml" -Raw
if ($game.ProcessName -ne 'OuterWilds' -or $status -notmatch "(?m)^process_id: $($game.Id)\s*$" -or
    $status -notmatch "(?m)^gameplay_input_state: 'active'\s*$" -or
    $status -notmatch "(?m)^game_preset: 'outer-wilds-right-confirm-v1'\s*$") { throw 'Input is not ready.' }
$label = if ($PauseCheckpoint) { $PauseCheckpoint } else { 'loading' }
$files = @("$label-held.json","$label-neutral.json")
if (!$PauseCheckpoint) { $files += 'pulses.txt' }
foreach ($file in $files) {
    if (Test-Path -LiteralPath "$session/$file") { throw "Existing evidence $file" }
}
$probe = Join-Path (Split-Path $PSScriptRoot -Parent) 'diagnostics/VRProbe/bin/Release/net10.0/VRProbe.exe'
$pull = if ($PauseCheckpoint) { @{LeftTrigger=1} } else { @{Trigger=1} }
& "$PSScriptRoot/Send-SimulatedHands.ps1" -SessionDirectory $session -B @pull -Milliseconds 2000
$state = [IO.File]::ReadAllText((Join-Path $env:VR_CONFIG_PATH 'hands.txt'))
"$([DateTime]::UtcNow.ToString('o')) $label $state" | Add-Content -LiteralPath "$session/pulses.txt" -Encoding ascii
foreach ($phase in 'held','neutral') {
    if ($phase -eq 'neutral') { Start-Sleep -Milliseconds 2000 }
    elseif ($PauseCheckpoint) { Start-Sleep -Milliseconds 1100 }
    else { Start-Sleep -Milliseconds 250 }
    $raw = & $probe --controllers --expected-scene-pid $game.Id
    if ($LASTEXITCODE -or $game.HasExited) { throw "Probe failed while $phase" }
    $raw | Set-Content -LiteralPath "$session/$label-$phase.json" -Encoding utf8
}
