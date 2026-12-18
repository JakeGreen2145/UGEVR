param([Parameter(Mandatory)][string]$SessionDirectory, [switch]$ExpectPause, [switch]$TestTrackingF8,
      [string]$Controller, [switch]$TestTrackingDisable, [string]$GameLog)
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
$expected='tracking: VR paused'
if ($TestTrackingDisable) {
    if (!$ExpectPause -or $TestTrackingF8 -or $game.ProcessName -ne 'Firewatch' -or !$GameLog) {
        throw 'Expected the Firewatch controller interruption route'
    }
    $expected='acknowledged_revision: 2'
}
if ($TestTrackingF8) {
    if (!$ExpectPause -or $game.ProcessName -ne 'Firewatch' -or
        $game.Path -ne (Join-Path (Split-Path $session -Parent) 'Firewatch\Firewatch.exe')) { throw 'Expected staged Firewatch' }
    $expected='command: F8 cancelled'
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TrackingWindow {
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr window, uint msg, IntPtr key, IntPtr flags);
    public static void Key(IntPtr window, uint process, bool down) {
        uint pid;
        if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out pid) == 0 || pid != process ||
            !PostMessageW(window, down ? 0x100u : 0x101u, (IntPtr)0x77,
                (IntPtr)(down ? 0x00420001 : unchecked((int)0xc0420001))))
            throw new InvalidOperationException("Cannot target Firewatch window");
    }
}
'@
}
$null=New-Item -ItemType File -Path "$env:VR_CONFIG_PATH/tracking-loss.once"
$watch=[Diagnostics.Stopwatch]::StartNew()
$lost=$false
do {
    Start-Sleep -Milliseconds 80
    try { $state=[IO.File]::ReadAllText("$session/injector-status.yaml") }
    catch [IO.IOException] { continue }
    if ($lost -and $ExpectPause -and $state.Contains($expected) -and
        $state -match "(?m)^gameplay_input_state: 'disabled'\s*$") {
        $state | Set-Content -LiteralPath "$session/tracking-paused.yaml" -Encoding utf8
        while ($watch.Elapsed.TotalMilliseconds -lt 7200) { Start-Sleep -Milliseconds 100 }
        $returned=& "$repo/diagnostics/VRProbe/bin/Release/net10.0/VRProbe.exe"
        if ($LASTEXITCODE -or !($returned | ConvertFrom-Json).valid) { throw 'Pose did not recover after timeout' }
        $returned | Set-Content -LiteralPath "$session/tracking-probe.json" -Encoding utf8
        Start-Sleep -Milliseconds 1200
        $state=[IO.File]::ReadAllText("$session/injector-status.yaml")
        if (!$state.Contains($expected)) { throw 'VR restarted without an enable command' }
        $state | Set-Content -LiteralPath "$session/tracking-returned.yaml" -Encoding utf8
        return
    }
    if ($state -notmatch "(?m)^gameplay_input_state: 'stopped'\s*$") { continue }
    if (!$lost -and $state -match '(?m)^rendering_active: false\s*$' -and $state.Contains('tracking: HMD pose')) {
        $state | Set-Content -LiteralPath "$session/tracking-lost.yaml" -Encoding utf8
        $lost=$true
        if ($TestTrackingDisable) {
            $request=Start-Process -FilePath $Controller -ArgumentList @('configure','--session-dir',('"'+$session+'"'),
                '--enabled','true','--recenter','position','--wait-for-render','true','--timeout-seconds','8') `
                -WindowStyle Hidden -PassThru -RedirectStandardOutput "$session/tracking-request.txt"
            try {
                $null=$request.Handle
                # Wait for the actual Unity update, not just publication of command.txt.
                while (!(Select-String -LiteralPath $GameLog -SimpleMatch 'TRACKING_WAIT revision=1 recenter=position' -Quiet)) {
                    if ($request.HasExited -or $watch.Elapsed.TotalSeconds -gt 3) { throw 'Recenter did not reach the injector during loss' }
                    Start-Sleep -Milliseconds 60
                }
                if ($request.HasExited) { throw 'Recenter exited before disable' }
                $off=& $Controller disable --session-dir $session --timeout-seconds 2
                if ($LASTEXITCODE -or $off -notcontains 'operation_result: "acknowledged"' -or
                    $off -notcontains 'acknowledged_revision: "2"') { throw 'Disable did not drain during recenter' }
                $off | Set-Content -LiteralPath "$session/tracking-disable.txt" -Encoding utf8
                if (!$request.WaitForExit(2000)) { throw 'Recenter did not exit after disable' }
                $request.Refresh()
                if ($request.ExitCode -ne 3) { throw 'Expected superseded recenter' }
            } finally {
                if (!$request.HasExited) { $request.Kill(); $request.WaitForExit() }
                $request.Dispose()
            }
        } elseif ($ExpectPause) {
            # A fresh five-second deadline here would outlast the 6.5 s dropout.
            if (!$TestTrackingF8) { Start-Sleep -Milliseconds 1800 }
            $request=& $Controller configure --session-dir $session --enabled true --recenter position --timeout-seconds 1
            if ($LASTEXITCODE -ne 4 -or $request -notcontains 'operation_result: "pending"') {
                throw 'Expected recenter to wait for tracking'
            }
            $request | Set-Content -LiteralPath "$session/tracking-request.txt" -Encoding utf8
            if ($TestTrackingF8) {
                $game.Refresh()
                if ($game.HasExited) { throw 'Firewatch exited' }
                $window=$game.MainWindowHandle
                [TrackingWindow]::Key($window,$game.Id,$true)
                try { Start-Sleep -Milliseconds 120 }
                finally { [TrackingWindow]::Key($window,$game.Id,$false) }
            }
        }
    } elseif ($lost -and $state -match '(?m)^rendering_active: true\s*$') {
        if ($ExpectPause) { throw 'Rendering resumed before the tracking timeout' }
        $state | Set-Content -LiteralPath "$session/tracking-returned.yaml" -Encoding utf8
        break
    }
} while ($watch.Elapsed.TotalSeconds -lt 10)
if (!(Test-Path -LiteralPath "$session/tracking-returned.yaml")) { throw 'Expected tracking loss and rendering recovery with input still stopped' }
