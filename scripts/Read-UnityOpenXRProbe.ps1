# Pure postflight check. The caller supplies the observed process exit code.
param([Parameter(Mandatory)][string]$Log, [Parameter(Mandatory)][int]$ExitCode, [switch]$FocusCycle, [switch]$RestartCycle, [switch]$ResizeCycle, [switch]$Injected, [switch]$MatchedDepth)
$ErrorActionPreference = 'Stop'
$report = [ordered]@{
    passed=$false; exitCode=$ExitCode; failure=$null; beforeDrain=$null
    cleanup=$null; cleanupFailure=$null; drained=$false; tick=$null
    pairs=$null; lastDisplayTime=$null; passes=$null
}
if (($FocusCycle -and $RestartCycle) -or ($ResizeCycle -and ($FocusCycle -or $RestartCycle))) { throw 'Select a single probe cycle.' }
$retirements = 0
$resizeRecords = 0
if ($ResizeCycle) { $report.retired = $null; $report.resizeCycle = $null }
$restartRecords = 0
if ($RestartCycle) { $report.restartCycle = $null }
$focusRecords = 0
if ($FocusCycle) { $report.focusCycle = $null }
$injections = 0
$depthDevice = $null
$depthSource = $null
$depthPasses = @()
$depthResult = $null
$starts = 0
$hostCleanup = $null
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
    if ($Injected -and $line -cmatch '^\[Info\s*:Unity VR injector proof of concept\] OpenXR Built-in D3D11 selected\.') {
        ++$starts
    } elseif ($Injected -and $line -cmatch '^\[Info\s*:Unity VR injector proof of concept\] OpenXR cleanup (phase=.+)$') {
        if ($hostCleanup -or $starts -ne 1 -or $injections) { $report.cleanupFailure = 'Invalid injector cleanup order' }
        $hostCleanup = 'OPENXR_PROBE_CLEANUP ' + $Matches[1].TrimEnd()
    } elseif ($line -cmatch '^OPENXR_PROBE_DEPTH_DEVICE\b') {
        if (!$MatchedDepth -or $depthDevice -or $injections -or $hostCleanup -or
            $line -cnotmatch '^OPENXR_PROBE_DEPTH_DEVICE api=Direct3D11 vendor=1414 device=008c renderer=Microsoft Basic Render Driver[ ]*$') {
            $report.failure = 'Invalid or unexpected depth device'
        }
        $depthDevice = $line.TrimEnd()
    } elseif ($line -cmatch '^UGEVR OpenXR depth source\b') {
        if (!$MatchedDepth -or !$depthDevice -or $depthSource -or $hostCleanup -or $injections -or
            $line -cnotmatch '^UGEVR OpenXR depth source DXGI left=(19|20|39|40|44|45) right=\1 writeRefusal=none[ ]*$') {
            $report.failure = 'Invalid or refused depth source'
        }
        $depthSource = $line.TrimEnd()
    } elseif ($line -cmatch '^OPENXR_PROBE_DEPTH_PAIR\b') {
        $pair = $depthPasses.Count + 1
        if (!$MatchedDepth -or !$depthSource -or $hostCleanup -or $injections -or $cleanups -or $completed -or
            $line -cnotmatch '^OPENXR_PROBE_DEPTH_PAIR pair=([1-8]) frame=([2-9]) time=([1-9][0-9]{7}) pass=([1-9][0-9]{0,2})[ ]*$' -or
            [int]$Matches[1] -ne $pair -or [int]$Matches[2] -ne ($pair + 1) -or
            [long]$Matches[3] -ne ($period * $pair) -or [int]$Matches[4] -lt ($pair + 2) -or
            [int]$Matches[4] -gt 360 -or ($pair -gt 1 -and [int]$Matches[4] -le $depthPasses[-1])) {
            $report.failure = 'Invalid or unexpected depth completion'
        } else { $depthPasses += [int]$Matches[4] }
    } elseif ($line -cmatch '^OPENXR_PROBE_DEPTH\b') {
        if (!$MatchedDepth -or !$depthDevice -or !$report.injected -or $depthResult -or $cleanups -or $completed -or
            $line -cnotmatch '^OPENXR_PROBE_DEPTH d24=8 reversed=yes near=0\.05 far=10 drain=yes[ ]*$') {
            $report.failure = 'Invalid or unexpected matched depth observation'
        }
        $depthResult = $line.TrimEnd()
    } elseif ($line -cmatch '^OPENXR_PROBE_(COLOR|LOCAL)\b') {
        $report.failure = 'Use the dedicated probe evidence reader'
    } elseif ($line -cmatch '^OPENXR_PROBE_INJECTOR\b') {
        ++$injections
        if ($Injected -and !$cleanups -and !$completed -and
            $line -cmatch '^OPENXR_PROBE_INJECTOR camera=main pairs=8 openvr=absent stop=disable\s*$') {
            $report.injected = $true
        }
    } elseif ($line -cmatch '^OPENXR_PROBE_BEFORE_DRAIN\b' -and !$report.beforeDrain) {
        $report.beforeDrain = $line.TrimEnd()
    } elseif ($line -cmatch '^OPENXR_PROBE_RETIRED\b') {
        ++$retirements
        if ($ResizeCycle -and !$cleanups -and !$completed -and $retirements -eq 1 -and
            $line -cmatch $cleanupPattern.Replace('PROBE_CLEANUP','PROBE_RETIRED') -and
            $Matches[1] -eq '6' -and $Matches[2] -eq 'Skipped') {
            $report.retired = $line.TrimEnd()
        } else { $report.cleanupFailure = 'Unexpected or invalid first owner drain' }
    } elseif ($line -cmatch '^OPENXR_PROBE_RESIZE\b') {
        ++$resizeRecords
        if ($ResizeCycle -and $report.retired -and $cleanups -eq 1 -and !$completed -and
            $line.TrimEnd() -ceq 'OPENXR_PROBE_RESIZE first=256x256 second=256x320 generations=1,2 pairs=4,4') {
            $report.resizeCycle = [ordered]@{sizes=@('256x256','256x320'); generations=@(1,2); pairs=@(4,4)}
        }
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
if ($ResizeCycle -and !$report.cleanupFailure -and (!$report.retired -or $report.tick -ne 6 -or
    $report.cleanup -cnotmatch ' outcome=Skipped ')) { $report.cleanupFailure = 'Incomplete resize drains' }
$report.drained = !$report.cleanupFailure
if ($MatchedDepth) {
    $report.matchedDepth = [ordered]@{device=$depthDevice; source=$depthSource; marker=$depthResult; pairPasses=$depthPasses}
    if (!$report.failure -and (!$Injected -or !$depthResult -or !$depthDevice -or !$depthSource -or
        $depthPasses.Count -ne 8 -or $depthPasses[-1] -ne $report.passes)) {
        $report.failure = 'Missing matched depth evidence'
    }
}
# Frame numbers restart with each owner. The fixture display clock continues.
$totalTicks = $report.tick
if ($ResizeCycle -and $report.retired) { $totalTicks += 6 }
if (!$report.failure) {
    if ($ExitCode) { $report.failure = "Player exit $ExitCode" }
    elseif ($report.beforeDrain) { $report.failure = 'Unexpected pre-drain failure record' }
    elseif (!$report.drained) { $report.failure = $report.cleanupFailure }
    elseif ($injections -ne [int]$Injected.IsPresent -or ($Injected -and
            (!$report.injected -or $starts -ne 1 -or $hostCleanup -cne $report.cleanup -or
             $report.cleanup -cnotmatch ' outcome=Skipped ' -or $report.tick -ne 10 -or $report.lastDisplayTime -ne 8*$period))) {
        $report.failure = 'Unexpected or incomplete injector evidence'
    }
    elseif ($resizeRecords -ne [int]$ResizeCycle.IsPresent -or
            ($ResizeCycle -and (!$report.resizeCycle -or $report.lastDisplayTime -ne 9*$period))) {
        $report.failure = 'Unexpected or incomplete resize cycle'
    }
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
            $totalTicks -gt $report.passes -or $report.lastDisplayTime -gt $totalTicks*$period) {
        $report.failure = 'Invalid projection counts or display time'
    }
}
$report.passed = !$report.failure
$report
