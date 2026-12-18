param([Parameter(Mandatory)][string]$SessionDirectory)
$ErrorActionPreference='Stop'
$session=(Resolve-Path -LiteralPath $SessionDirectory).ProviderPath
$config=Get-Item -LiteralPath $env:VR_CONFIG_PATH
$repo=Split-Path $PSScriptRoot -Parent
if ($config.Name -ne 'config' -or $config.Parent.Parent.FullName -ne (Join-Path $repo 'evidence') -or
    $config.Parent.Name -notmatch '^openvr-[a-f0-9]{32}$') { throw 'Expected an isolated test directory' }
foreach ($phase in 'lost','returned') {
    if (Test-Path -LiteralPath "$session/tracking-$phase.yaml") { throw 'Existing tracking evidence' }
}
$driver=(Get-Content -LiteralPath "$env:VR_CONFIG_PATH/steamvr.vrsettings" -Raw | ConvertFrom-Json).driver_unityvrtest
if (!$driver.testTrackingLoss -or !$driver.simulateHands) { throw 'Expected isolated tracking loss driver' }
$receipt=Get-Content -LiteralPath "$session/session.yaml" -Raw
if ($receipt -notmatch '(?m)^state: "active"\s*$' -or $receipt -notmatch '(?m)^owned_process: "true"\s*$' -or
    $receipt -notmatch '(?m)^process_id: "([0-9]+)"\s*$') { throw 'Expected active owned game' }
$game=Get-Process -Id $Matches[1]
if ($receipt -notmatch '(?m)^process_start_utc_ticks: "([0-9]+)"\s*$' -or
    $game.StartTime.ToUniversalTime().Ticks -ne [long]$Matches[1]) { throw 'Game process changed' }
$runtime=& "$repo/diagnostics/VRProbe/bin/Release/net10.0/VRProbe.exe" | ConvertFrom-Json
if ($LASTEXITCODE -or !$runtime.valid -or $runtime.serial -ne 'unityvr-diagnostic-simulated-hmd-001' -or
    $runtime.focusProcess -ne $game.Id -or $runtime.lastRenderer -ne $game.Id -or $game.HasExited) {
    throw 'Expected simulated HMD and focused session renderer'
}
$null=New-Item -ItemType File -Path "$env:VR_CONFIG_PATH/tracking-loss.once"
$watch=[Diagnostics.Stopwatch]::StartNew()
$lost=$false
do {
    Start-Sleep -Milliseconds 80
    try { $state=[IO.File]::ReadAllText("$session/injector-status.yaml") }
    catch [IO.IOException] { continue }
    if ($state -notmatch "(?m)^gameplay_input_state: 'stopped'\s*$") { continue }
    if (!$lost -and $state -match '(?m)^rendering_active: false\s*$' -and $state.Contains('tracking: HMD pose')) {
        $state | Set-Content -LiteralPath "$session/tracking-lost.yaml" -Encoding utf8
        $lost=$true
    } elseif ($lost -and $state -match '(?m)^rendering_active: true\s*$') {
        $state | Set-Content -LiteralPath "$session/tracking-returned.yaml" -Encoding utf8
        break
    }
} while ($watch.Elapsed.TotalSeconds -lt 10)
if (!(Test-Path -LiteralPath "$session/tracking-returned.yaml")) { throw 'Expected tracking loss and rendering recovery with input still stopped' }
