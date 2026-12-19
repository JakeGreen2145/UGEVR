# Pure postflight check. The caller supplies the observed process exit code.
param([Parameter(Mandatory)][string]$Log, [Parameter(Mandatory)][int]$ExitCode, [switch]$FocusCycle, [switch]$RestartCycle)
$ErrorActionPreference = 'Stop'
$report = [ordered]@{
    passed=$false; exitCode=$ExitCode; failure=$null; beforeDrain=$null
    cleanup=$null; cleanupFailure=$null; drained=$false; tick=$null
    pairs=$null; lastDisplayTime=$null; passes=$null
}
if ($FocusCycle -and $RestartCycle) { throw 'Select a single probe cycle.' }
$restartRecords = 0
if ($RestartCycle) { $report.restartCycle = $null }
$focusRecords = 0
if ($FocusCycle) { $report.focusCycle = $null }
$completed = 0
$cleanups = 0
$period = 11111111L # Scripted loader xrWaitFrame, nanoseconds
$cleanupPattern = '^OPENXR_PROBE_CLEANUP phase=Drained tick=([1-9][0-9]{0,2}) failedCall=none loaderError=0 ' +
    'failure=-2147483648 restart=None reason=0 outcome=(Skipped|Submitted) finished=\1 ' +
    'color=0 space=0 session=0 instance=0\s*$'
if (!(Test-Path -LiteralPath $Log -PathType Leaf)) {
    $report.failure = 'Missing player log'
    $report.cleanupFailure = 'Missing cleanup'
    return $report
}
foreach ($line in [IO.File]::ReadLines((Resolve-Path -LiteralPath $Log).ProviderPath)) {
    if ($line -cmatch '^OPENXR_PROBE_BEFORE_DRAIN\b' -and !$report.beforeDrain) {
        $report.beforeDrain = $line.TrimEnd()
    } elseif ($line -cmatch '^OPENXR_PROBE_CLEANUP_FAILED\b' -and !$report.cleanupFailure) {
        $report.cleanupFailure = $line.TrimEnd()
    } elseif ($line -cmatch '^OPENXR_PROBE_CLEANUP\b') {
        ++$cleanups
        if (!$report.cleanup) { $report.cleanup = $line.TrimEnd() }
        if ($cleanups -eq 1 -and !$completed -and $line -cmatch $cleanupPattern) {
            $report.tick = [int]$Matches[1]
        } else {
            if (!$report.cleanupFailure) { $report.cleanupFailure = 'Invalid, duplicate or late cleanup' }
        }
    } elseif ($line -cmatch '^OPENXR_PROBE_RESTART\b') {
        ++$restartRecords
        if ($RestartCycle -and $cleanups -eq 1 -and !$completed -and
            $line -cmatch '^OPENXR_PROBE_RESTART visible=2 empty=3 resumed=2 generation=1 next=2 begins=2 ends=1\s*$') {
            $report.restartCycle = [ordered]@{visible=2; empty=3; resumed=2; generation=1; next=2; begins=2; ends=1}
        }
    } elseif ($line -cmatch '^OPENXR_PROBE_FOCUS\b') {
        ++$focusRecords
        if ($FocusCycle -and $cleanups -eq 1 -and !$completed -and
            $line -cmatch '^OPENXR_PROBE_FOCUS visible=2 empty=1 resumed=2 generation=([1-9][0-9]{0,18})\s*$') {
            $report.focusCycle = [ordered]@{visible=2; empty=1; resumed=2; generation=[uint64]$Matches[1]}
        }
    } elseif ($line -cmatch '^OPENXR_PROBE_OK\b') {
        ++$completed
        if ($line -cmatch '^OPENXR_PROBE_OK pairs=([0-9]{1,3}) time=([0-9]{1,12}) passes=([0-9]{1,3})\s*$') {
            $report.pairs = [int]$Matches[1]
            $report.lastDisplayTime = [long]$Matches[2]
            $report.passes = [int]$Matches[3]
        }
    } elseif ($line -match '^OPENXR_PROBE_FAILED|^\S*Exception:|^Shader error') {
        if (!$report.failure) { $report.failure = $line.TrimEnd() }
    }
}
if (!$cleanups -and !$report.cleanupFailure) { $report.cleanupFailure = 'Missing cleanup' }
$report.drained = !$report.cleanupFailure
if (!$report.failure) {
    if ($ExitCode) { $report.failure = "Player exit $ExitCode" }
    elseif ($report.beforeDrain) { $report.failure = 'Unexpected pre-drain failure record' }
    elseif (!$report.drained) { $report.failure = $report.cleanupFailure }
    elseif ($restartRecords -ne [int]$RestartCycle.IsPresent -or
            ($RestartCycle -and (!$report.restartCycle -or $report.lastDisplayTime -ne 11*$period -or $report.tick -ne 15))) {
        $report.failure = 'Unexpected or incomplete restart cycle'
    }
    elseif ($focusRecords -ne [int]$FocusCycle.IsPresent -or
            ($FocusCycle -and (!$report.focusCycle -or $report.lastDisplayTime -ne 9*$period -or $report.tick -ne 11))) {
        $report.failure = 'Unexpected or incomplete focus cycle'
    }
    elseif ($completed -ne 1 -or $report.pairs -ne 8 -or $report.passes -lt 8 -or $report.passes -gt 360 -or
            $report.lastDisplayTime % $period -ne 0 -or $report.lastDisplayTime -lt 8*$period -or
            $report.tick -gt $report.passes -or $report.lastDisplayTime -gt $report.tick*$period) {
        $report.failure = 'Invalid projection counts or display time'
    }
}
$report.passed = !$report.failure
$report
