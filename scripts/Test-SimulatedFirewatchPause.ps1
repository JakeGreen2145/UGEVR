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
$status=Get-Content -LiteralPath "$session/injector-status.yaml" -Raw
if ($game.ProcessName -ne 'Firewatch' -or $status -notmatch "(?m)^process_id: $($game.Id)\s*$" -or
    $status -notmatch "(?m)^gameplay_input_state: 'active'\s*$" -or
    $status -notmatch "(?m)^game_preset: '$preset'\s*$") { throw 'Input is not ready.' }
foreach ($file in "$Checkpoint-held.json","$Checkpoint-neutral.json","$Checkpoint.frame","$Checkpoint-input.txt") {
    if (Test-Path -LiteralPath "$session/$file") { throw "Existing evidence $file" }
}
$probe=Join-Path (Split-Path $PSScriptRoot -Parent) 'diagnostics/VRProbe/bin/Release/net10.0/VRProbe.exe'
$pulse=switch ($Checkpoint) {
    'menuDown' { @{LeftY=-0.95;Milliseconds=220} }
    'menuUp' { @{LeftY=0.95;Milliseconds=220} }
    'confirmResume' { @{A=$true;Milliseconds=400} }
    default { @{LeftA=$true;Milliseconds=1500} }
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
