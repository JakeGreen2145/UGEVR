param([string]$Root)
$ErrorActionPreference = 'Stop'
$base = Join-Path $Root ('evidence/openvr-' + [guid]::NewGuid().ToString('N'))
$env:VR_PATHREG_OVERRIDE = Join-Path $base 'openvrpaths.vrpath'
$env:VR_CONFIG_PATH = Join-Path $base 'config'
$env:VR_LOG_PATH = Join-Path $base 'logs'
$env:VR_OVERRIDE = Join-Path $Root 'runtime'
$null = New-Item -ItemType Directory -Path $env:VR_CONFIG_PATH,$env:VR_LOG_PATH -Force
'{}' | Set-Content $env:VR_PATHREG_OVERRIDE
'{"steamvr":{"forcedDriver":"unityvrtest","neverKillProcesses":true}}' |
    Set-Content "$env:VR_CONFIG_PATH/steamvr.vrsettings"
$testLog = "$env:VR_LOG_PATH/vrserver.txt"
$testBin = Join-Path $env:VR_OVERRIDE 'bin\win64'
$testServer = [pscustomobject]@{Id=1;Path="$testBin\vrserver.exe";HasExited=$false}
$testMonitor = [pscustomobject]@{Id=2;Path="$testBin\vrmonitor.exe";HasExited=$false}
$testServer | Add-Member ScriptMethod WaitForExit {
    $calls.wait = $args[0]
    $this.HasExited = $case -ne 'busy'
    return $this.HasExited
}
$testMonitor | Add-Member ScriptMethod WaitForExit { return $this.HasExited }
function Get-Process($Name) {
    if ('vrserver' -in $Name -and !$testServer.HasExited) { $testServer }
    if ('vrmonitor' -in $Name -and !$testMonitor.HasExited) { $testMonitor }
    if ('vrcompositor' -in $Name -and $case -eq 'compositor') { 'busy' }
}
function Get-TestProbe {
    $serial = if ($case -eq 'foreign') { 'other' } else { 'unityvr-diagnostic-simulated-hmd-001' }
    @{valid=$true;serial=$serial;focusProcess=[int]($case -eq 'focused')} | ConvertTo-Json
}
function Start-Process($FilePath,$ArgumentList,$WindowStyle) {
    $calls.quit++
    if ($ArgumentList -ne 'vrmonitor://quit' -or $FilePath -ne $testMonitor.Path) { throw 'Unexpected launch' }
    $id = if ($case -eq 'wrong-quit') { 3 } else { 2 }
    "Process ${id}: vrmonitor has initiated a quit all" | Add-Content $testLog
    if ($case -in 'normal','slow') {
        $testMonitor.HasExited = $true
        '[vrserver] Graceful exit' | Add-Content $testLog
    } elseif ($case -ne 'unknown') {
        'Failed Watchdog timeout in thread server_main quitall' | Add-Content $testLog
    }
}
function Stop-Process($InputObject) {
    $calls.stop++
    if (![object]::ReferenceEquals($InputObject,$testMonitor)) { throw 'Wrong monitor' }
    $testMonitor.HasExited = $true
}
foreach ($case in 'normal','slow','foreign','focused','stale','busy','wrong-quit','compositor','unknown','strict','recover') {
    $testServer.HasExited = $testMonitor.HasExited = $false
    $calls = @{quit=0;stop=0}
    $id = if ($case -eq 'stale') { 4 } else { 1 }
    "startup with PID=$id, config=$env:VR_CONFIG_PATH," | Set-Content $testLog
    'vrmonitor.exe (VRApplication_VRMonitor) (Args: ) 2' | Add-Content $testLog
    $failed = $false
    $options = if ($case -eq 'slow') { @{ServerTimeoutSeconds=90} } else { @{} }
    try { $report = & "$Root/scripts/Stop-IsolatedTestHeadset.ps1" @options -RecoverOrphanedMonitor:($case -ne 'strict') }
    catch { $failed = $true; $reason = $_ }
    if ($failed -ne ($case -notin 'normal','slow','recover') -or
        ($case -eq 'slow' -and $calls.wait -ne 90000) -or
        ($case -in 'normal','busy' -and $calls.wait -ne 45000) -or
        $calls.quit -ne [int]($case -notin 'foreign','focused','stale') -or
        $calls.stop -ne [int]($case -eq 'recover') -or
        (!$failed -and ($report.GracefulExit -ne ($case -in 'normal','slow') -or
                        $report.RecoveredMonitor -ne ($case -eq 'recover')))) {
        throw "Unexpected result in $case ($($calls.quit) quits, $($calls.stop) stops) $reason"
    }
}
'Shutdown checks passed'
