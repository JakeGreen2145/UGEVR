# Run in the same dedicated shell as Use-IsolatedTestHeadset, after game exit.
param([switch]$RecoverOrphanedMonitor,
      [ValidateRange(1,180)][int]$ServerTimeoutSeconds = 45)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (!$env:VR_PATHREG_OVERRIDE) { throw 'Missing isolated simulator environment.' }
$base = Split-Path (Resolve-Path -LiteralPath $env:VR_PATHREG_OVERRIDE).ProviderPath -Parent
if ((Split-Path $base -Parent) -ne (Join-Path $repo 'evidence') -or
    (Split-Path $base -Leaf) -notmatch '^openvr-[0-9a-f]{32}$' -or
    $env:VR_PATHREG_OVERRIDE -ne (Join-Path $base 'openvrpaths.vrpath') -or
    $env:VR_CONFIG_PATH -ne (Join-Path $base 'config') -or
    $env:VR_LOG_PATH -ne (Join-Path $base 'logs')) {
    throw 'Expected the process-local test headset paths.'
}
$settings = Get-Content -LiteralPath "$base/config/steamvr.vrsettings" -Raw | ConvertFrom-Json
if ($settings.steamvr.forcedDriver -ne 'unityvrtest' -or $settings.steamvr.neverKillProcesses -isnot [bool] -or
    !$settings.steamvr.neverKillProcesses) { throw 'Expected simulator settings with process termination disabled.' }
$server = Get-Process -Name vrserver
$monitor = Get-Process -Name vrmonitor
$bin = Join-Path $env:VR_OVERRIDE 'bin\win64'
$log = Join-Path $base 'logs\vrserver.txt'
$startup = "startup with PID=$($server.Id), config=$env:VR_CONFIG_PATH,"
if (@($server).Count -ne 1 -or @($monitor).Count -ne 1 -or
    $server.Path -ne "$bin\vrserver.exe" -or $monitor.Path -ne "$bin\vrmonitor.exe" -or
    !(Select-String -LiteralPath $log -SimpleMatch $startup -Quiet) -or
    !(Select-String -LiteralPath $log -Pattern "vrmonitor\.exe \(VRApplication_VRMonitor\).* $($monitor.Id)\s*$" -Quiet)) {
    throw 'Running SteamVR processes do not match this isolated session.'
}
$probe = & "$repo/diagnostics/VRProbe/bin/Release/net10.0/VRProbe.exe" | ConvertFrom-Json
if ($LASTEXITCODE -or !$probe.valid -or $probe.serial -ne 'unityvr-diagnostic-simulated-hmd-001' -or
    $probe.focusProcess -ne 0 -or $server.HasExited -or $monitor.HasExited) {
    throw 'Expected an idle simulated headset. Stop the game first.'
}
$timer = [Diagnostics.Stopwatch]::StartNew()
Start-Process -FilePath $monitor.Path -ArgumentList 'vrmonitor://quit' -WindowStyle Hidden
if (!$server.WaitForExit($ServerTimeoutSeconds * 1000)) { throw "SteamVR server still running. Inspect $log" }
$monitorExited = $monitor.WaitForExit(5000)
$events = @(Select-String -LiteralPath $log -Pattern 'startup with PID=|has initiated a quit all|Failed Watchdog timeout|\[vrserver\] Graceful exit' |
    Select-Object -ExpandProperty Line)
if ($events.Count -lt 3 -or !$events[-3].Contains($startup) -or
    !$events[-2].Contains("Process $($monitor.Id): vrmonitor has initiated a quit all")) {
    throw "Cannot attribute shutdown to this simulator. Inspect $log"
}
$recovered = $false
if ($events[-1] -match 'Failed Watchdog timeout in thread server_main quitall') {
    if (!$RecoverOrphanedMonitor -or $monitorExited -or $monitor.HasExited -or
        (Get-Process vrserver,vrcompositor -ErrorAction SilentlyContinue)) {
        throw "SteamVR quit watchdog fired. Inspect $log"
    }
    # Use the original Process object, never a name or a newly resolved PID.
    Stop-Process -InputObject $monitor
    if (!$monitor.WaitForExit(5000)) { throw "Test monitor still running. Inspect $log" }
    $recovered = $true
    Write-Warning "SteamVR quit watchdog fired. Closed the orphaned test monitor. Inspect $log"
}
elseif (!$monitorExited -or !$events[-1].Contains('[vrserver] Graceful exit')) {
    throw "No confirmed graceful SteamVR exit. Inspect $log"
}
# Helpers may still be exiting after both the server and monitor have closed.
# Observe only. Never terminate another process by name.
$drain = [Diagnostics.Stopwatch]::StartNew()
while (Get-Process vrserver,vrmonitor,vrcompositor,vrwebhelper -ErrorAction SilentlyContinue) {
    if ($drain.Elapsed.TotalSeconds -ge 5) { throw 'SteamVR processes still running after shutdown.' }
    Start-Sleep -Milliseconds 100
}
if (Test-Path -LiteralPath "$PSScriptRoot/Invoke-BitmapHousekeeping.ps1") { & "$PSScriptRoot/Invoke-BitmapHousekeeping.ps1" }
[pscustomobject]@{
    GracefulExit = !$recovered
    RecoveredMonitor = $recovered
    ElapsedSeconds = [math]::Round($timer.Elapsed.TotalSeconds,2)
    ServerLog = $log
}
