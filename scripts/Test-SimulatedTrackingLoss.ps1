param([Parameter(Mandatory)][string]$SessionDirectory, [switch]$ExpectPause, [string]$Controller)
$ErrorActionPreference='Stop'
if ($ExpectPause -and !$Controller) { throw 'Tracking pause requires a session controller' }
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
if ([bool]$driver.testTrackingPause -ne $ExpectPause.IsPresent) { throw 'Unexpected tracking loss duration' }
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
    if ($lost -and $ExpectPause -and $state.Contains('tracking: VR paused') -and
        $state -match "(?m)^gameplay_input_state: 'disabled'\s*$") {
        $state | Set-Content -LiteralPath "$session/tracking-paused.yaml" -Encoding utf8
        while ($watch.Elapsed.TotalMilliseconds -lt 7200) { Start-Sleep -Milliseconds 100 }
        $returned=& "$repo/diagnostics/VRProbe/bin/Release/net10.0/VRProbe.exe"
        if ($LASTEXITCODE -or !($returned | ConvertFrom-Json).valid) { throw 'Pose did not recover after timeout' }
        $returned | Set-Content -LiteralPath "$session/tracking-probe.json" -Encoding utf8
        Start-Sleep -Milliseconds 1200
        $state=[IO.File]::ReadAllText("$session/injector-status.yaml")
        if (!$state.Contains('tracking: VR paused')) { throw 'VR restarted without an enable command' }
        $state | Set-Content -LiteralPath "$session/tracking-returned.yaml" -Encoding utf8
        return
    }
    if ($state -notmatch "(?m)^gameplay_input_state: 'stopped'\s*$") { continue }
    if (!$lost -and $state -match '(?m)^rendering_active: false\s*$' -and $state.Contains('tracking: HMD pose')) {
        $state | Set-Content -LiteralPath "$session/tracking-lost.yaml" -Encoding utf8
        $lost=$true
        if ($ExpectPause) {
            # A fresh five-second deadline here would outlast the 6.5 s dropout.
            Start-Sleep -Milliseconds 1800
            $request=& $Controller configure --session-dir $session --enabled true --recenter position --timeout-seconds 1
            if ($LASTEXITCODE -ne 4 -or $request -notcontains 'operation_result: "pending"') {
                throw 'Expected recenter to wait for tracking'
            }
            $request | Set-Content -LiteralPath "$session/tracking-request.txt" -Encoding utf8
        }
    } elseif ($lost -and $state -match '(?m)^rendering_active: true\s*$') {
        if ($ExpectPause) { throw 'Rendering resumed before the tracking timeout' }
        $state | Set-Content -LiteralPath "$session/tracking-returned.yaml" -Encoding utf8
        break
    }
} while ($watch.Elapsed.TotalSeconds -lt 10)
if (!(Test-Path -LiteralPath "$session/tracking-returned.yaml")) { throw 'Expected tracking loss and rendering recovery with input still stopped' }
