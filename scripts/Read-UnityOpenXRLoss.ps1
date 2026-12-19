# Standalone packaged Mono injector, scripted post-submit LOSS_PENDING only.
param([Parameter(Mandatory)][string]$Log, [Parameter(Mandatory)][int]$ExitCode)
$ErrorActionPreference = 'Stop'
$report = [ordered]@{
    passed=$false; exitCode=$ExitCode; failure=$null; observed=0
    pairs=0; drains=0; replacements=0; terminal=$false; passes=$null
}
$details = ' tick=3 failedCall=none loaderError=0 failure=-2147483648 restart=Session reason=9 outcome=Submitted finished=2'
$failed = "phase=Failed$details"
$clean = "phase=Drained$details color=0 space=0 session=0 instance=0"
$expected = @(
    'OpenXR Built-in D3D11 selected. Automatic desktop camera, one unit per metre.'
    'OPENXR_PROBE_LOSS_PAIR generation=1 frame=2 time=11111111 fresh=yes camera=main'
    "OpenXR session lost. Attempting one replacement. $failed"
    "OpenXR cleanup $clean"
    "OPENXR_PROBE_LOSS_DRAIN owner=1 created=1 lost=1 retired=1 valid=1 time=11111111 $clean"
    'OPENXR_PROBE_LOSS_PAIR generation=2 frame=2 time=22222222 fresh=yes camera=main'
    "OpenXR stopped. System.InvalidOperationException: OpenXR restart refused. Restart the player. $failed"
    "OpenXR cleanup $clean"
    "OPENXR_PROBE_LOSS_DRAIN owner=2 created=2 lost=2 retired=2 valid=2 time=22222222 $clean"
    'OPENXR_PROBE_LOSS_STOP replacements=1 terminalPasses=3 openvr=absent'
    "OPENXR_PROBE_CLEANUP $clean"
)
if (!(Test-Path -LiteralPath $Log -PathType Leaf)) {
    $report.failure = 'Missing player log'
    return $report
}
foreach ($raw in [IO.File]::ReadAllLines((Resolve-Path -LiteralPath $Log).ProviderPath)) {
    $line = $raw.TrimEnd()
    if ($line -cmatch '^\[(Info|Error)\s*:Unity VR injector proof of concept\] (.+)$') {
        $line = $Matches[2]
        if ($Matches[1] -ceq 'Error' -and !$line.StartsWith('OpenXR stopped.')) {
            $report.failure = $line
            break
        }
    } elseif ($line -cnotmatch '^(OPENXR_PROBE_|Shader error|\S*Exception:)') {
        continue
    }
    $index = $report.observed
    if ($index -lt $expected.Count -and $line -ceq $expected[$index]) {
        if ($index -eq 4 -or $index -eq 8) { ++$report.drains; ++$report.pairs }
        if ($index -eq 5) { ++$report.replacements }
        if ($index -eq 9) { $report.terminal = $true }
    } elseif ($index -eq $expected.Count -and
              $line -cmatch '^OPENXR_PROBE_OK pairs=2 time=22222222 passes=([1-9][0-9]{0,2})$' -and
              [int]$Matches[1] -ge 10 -and [int]$Matches[1] -le 360) {
        $report.passes = [int]$Matches[1]
    } else {
        $report.failure = "Unexpected loss event $index. $line"
        break
    }
    ++$report.observed
}
if (!$report.failure -and $report.observed -ne $expected.Count + 1) {
    $report.failure = "Incomplete loss evidence after $($report.observed) events"
}
if (!$report.failure -and $ExitCode) { $report.failure = "Player exit $ExitCode" }
$report.passed = !$report.failure
$report
