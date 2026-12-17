param([string]$Root)
$ErrorActionPreference = 'Stop'
$runtime = Join-Path $Root 'runtime'
$env:STEAMVR_DISABLE_THREAD_WATCHDOGS = $null
$calls = @{starts=0;busy=$false}
function Get-Process($Name) { if ($calls.busy) { 'busy' } }
function Start-TestMonitor($Info) {
    $calls.starts++
    if ($Info.FileName -ne (Join-Path $runtime 'bin/win64/vrmonitor.exe') -or
        $Info.UseShellExecute -or !$Info.CreateNoWindow -or $Info.WindowStyle -ne 'Hidden' -or
        $Info.EnvironmentVariables['STEAMVR_DISABLE_THREAD_WATCHDOGS'] -ne '1' -or
        $Info.EnvironmentVariables['VR_PATHREG_OVERRIDE'] -ne $env:VR_PATHREG_OVERRIDE -or
        !(Test-Path -LiteralPath $env:VR_PATHREG_OVERRIDE)) { throw 'Incorrect child environment' }
    $monitor = [pscustomobject]@{Id=123}
    $monitor | Add-Member ScriptMethod Dispose {}
    return $monitor
}
$setup = Join-Path $Root 'scripts/Use-IsolatedTestHeadset.ps1'
& $setup -Runtime $runtime
if ($calls.starts -or $env:STEAMVR_DISABLE_THREAD_WATCHDOGS) { throw 'Unexpected startup or environment override' }
& $setup -Runtime $runtime -StartMonitorWithSlowShutdown
if ($calls.starts -ne 1 -or $env:STEAMVR_DISABLE_THREAD_WATCHDOGS) { throw 'Missing launch or leaked override' }
$calls.busy = $true
try {
    & $setup -Runtime $runtime -StartMonitorWithSlowShutdown
    throw 'Expected busy runtime rejection'
} catch {
    if ($_.Exception.Message -notmatch 'Close SteamVR before') { throw }
}
if ($calls.starts -ne 1) { throw 'Started twice' }
'Startup checks passed'
