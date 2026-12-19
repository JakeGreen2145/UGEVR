param([Parameter(Mandatory)][string]$Log, [Parameter(Mandatory)][int]$ExitCode,
    [Parameter(Mandatory)][ValidateSet('change','overlap')][string]$Mode)
$ErrorActionPreference = 'Stop'
$report = [ordered]@{passed=$false; mode=$Mode; exitCode=$ExitCode; failure=$null; pairs=0}
$route = $null
$expected = @(
    'Info OpenXR Built-in D3D11 selected. Automatic desktop camera, one unit per metre.'
    'OPENXR_PROBE_LOCAL_PAIR generation=1 frame=2 time=11111111'
)
if ($Mode -eq 'change') {
    $pairs = 8
    $time = 99999999
    foreach ($period in 3..9) {
        $expected += "OPENXR_PROBE_LOCAL_PAIR generation=2 frame=$($period+1) time=$($period*11111111)"
    }
    $status = 'tick=11 failedCall=none loaderError=0 failure=-2147483648 restart=None reason=0 outcome=Skipped finished=11'
    $route = 'OPENXR_PROBE_INJECTOR camera=main pairs=8 openvr=absent stop=disable'
    $boundary = 'OPENXR_PROBE_LOCAL events=1 empty=1 pairs=8'
} else {
    $pairs = 1
    $time = 11111111
    $status = 'tick=3 failedCall=none loaderError=0 failure=-2147483648 restart=Session reason=13 outcome=Submitted finished=2'
    $expected += "Error OpenXR stopped. System.InvalidOperationException: OpenXR restart refused. Restart the player. phase=Failed $status"
    $boundary = 'OPENXR_PROBE_LOCAL events=2 empty=0 pairs=1'
}
$drain = "phase=Drained $status color=0 space=0 session=0 instance=0"
$expected += "Info OpenXR cleanup $drain"
if ($route) { $expected += $route }
$expected += "OPENXR_PROBE_CLEANUP $drain", $boundary
$index = 0
try {
    foreach ($raw in [IO.File]::ReadAllLines((Resolve-Path -LiteralPath $Log).ProviderPath)) {
        $line = $raw.TrimEnd()
        if ($line -cmatch '^\[(Info|Error)\s*:Unity VR injector proof of concept\] (.+)$') {
            $line = $Matches[1] + ' ' + $Matches[2]
        } elseif ($line -cnotmatch '^(OPENXR_PROBE_|Shader error|\S*Exception:)') { continue }
        if ($index -lt $expected.Count -and $line -ceq $expected[$index]) {
            ++$index
        } elseif ($index -eq $expected.Count -and
            $line -cmatch "^OPENXR_PROBE_OK pairs=$pairs time=$time passes=([1-9][0-9]{0,2})$" -and
            [int]$Matches[1] -ge ($pairs+2) -and [int]$Matches[1] -le 360) {
            ++$index
        } else { throw "Unexpected LOCAL event $index. $line" }
    }
    if ($index -ne $expected.Count + 1 -or $ExitCode) { throw "Incomplete LOCAL evidence or exit $ExitCode" }
    $report.passed = $true
    $report.pairs = $pairs
} catch { $report.failure = $_.Exception.Message }
$report
